package com.welape.markio.library

import java.io.ByteArrayInputStream
import java.io.ByteArrayOutputStream
import java.nio.ByteBuffer
import java.nio.charset.Charset
import java.nio.charset.CodingErrorAction
import java.nio.charset.StandardCharsets
import java.security.MessageDigest
import java.text.Normalizer
import java.time.Instant
import java.time.LocalDateTime
import java.time.ZoneOffset
import java.util.Base64
import java.util.Locale
import java.util.zip.CRC32
import java.util.zip.Deflater
import java.util.zip.GZIPInputStream
import java.util.zip.GZIPOutputStream
import java.util.zip.Inflater
import javax.crypto.Cipher
import javax.crypto.Mac
import javax.crypto.SecretKeyFactory
import javax.crypto.spec.IvParameterSpec
import javax.crypto.spec.PBEKeySpec
import javax.crypto.spec.SecretKeySpec
import kotlin.math.min

// MARK: - 导入与压缩包错误

sealed class ImportTrouble(override val message: String) : Exception(message) {
    class MaliciousArchive(msg: String) : ImportTrouble(msg)
    class UnsupportedFormat(msg: String) : ImportTrouble(msg)
    class DiskFull(msg: String) : ImportTrouble(msg)
    class Cancelled : ImportTrouble("已停止导入")
    class Corrupted(msg: String) : ImportTrouble(msg)
}

data class ArchiveEntry(
    val path: String,
    val data: ByteArray,
    val modified: Instant? = null,
) {
    override fun equals(other: Any?): Boolean =
        other is ArchiveEntry && path == other.path && data.contentEquals(other.data) && modified == other.modified

    override fun hashCode(): Int = 31 * path.hashCode() + data.contentHashCode()
}

object ArchiveLimits {
    const val MAX_TOTAL_BYTES: Long = 4L * 1024 * 1024 * 1024
    const val MAX_SINGLE_ENTRY_BYTES: Int = 256 * 1024 * 1024
    const val MAX_ENTRY_COUNT: Int = 100_000
    const val MAX_COMPRESSION_RATIO: Int = 200
}

// MARK: - 安全路径与文件名清洗

object ImportNames {
    private val windowsReserved = setOf(
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    )

    fun sanitizeArchivePath(raw: String): String? {
        if (raw.isEmpty()) return null
        if (raw.any { it.code < 0x20 && it != '\t' }) {
            throw ImportTrouble.MaliciousArchive("压缩包路径含控制字符，已拒绝解包")
        }
        val normalized = raw.replace('\\', '/')
        if (normalized.startsWith("/") || normalized.startsWith("//")) {
            throw ImportTrouble.MaliciousArchive("压缩包内含绝对路径，已拒绝解包")
        }
        if (normalized.length >= 2 && normalized[0].isLetter() && normalized[0].code < 128 && normalized[1] == ':') {
            throw ImportTrouble.MaliciousArchive("压缩包内含盘符路径，已拒绝解包")
        }
        val segments = normalized.split('/').filter { it.isNotEmpty() }
        if (segments.isEmpty()) return null
        if (segments.any { it == ".." }) {
            throw ImportTrouble.MaliciousArchive("压缩包内含路径穿越（..），已拒绝解包")
        }
        if (segments.first() == "__MACOSX") return null
        val last = segments.last()
        if (last == ".DS_Store" || last.equals("Thumbs.db", ignoreCase = true)) return null
        val filtered = segments.filter { it != "." }
        return if (filtered.isEmpty()) null else filtered.joinToString("/")
    }

    fun cleanSegment(raw: String, fallback: String = "未命名"): String {
        val nfc = Normalizer.normalize(raw, Normalizer.Form.NFC)
        val sb = StringBuilder()
        var i = 0
        while (i < nfc.length) {
            val cp = nfc.codePointAt(i)
            i += Character.charCount(cp)
            if (cp < 0x20 || cp == 0x7F) continue
            when (cp.toChar()) {
                '<', '>', ':', '"', '/', '\\', '|', '?', '*' -> sb.append(' ')
                '[' -> sb.append('［')
                ']' -> sb.append('］')
                '#' -> sb.append('＃')
                '^' -> sb.append('＾')
                else -> sb.appendCodePoint(cp)
            }
        }
        var trimmed = sb.toString().trim().trimEnd('.', ' ')
        if (trimmed.isEmpty()) trimmed = fallback
        val stemUpper = trimmed.substringBefore('.').uppercase(Locale.ROOT)
        if (stemUpper in windowsReserved) trimmed = "_$trimmed"
        if (trimmed.toByteArray(StandardCharsets.UTF_8).size > 180) {
            val acc = StringBuilder()
            for (ch in trimmed) {
                if ((acc.toString() + ch).toByteArray(StandardCharsets.UTF_8).size > 180) break
                acc.append(ch)
            }
            trimmed = acc.toString()
        }
        return trimmed.ifEmpty { fallback }
    }

    fun cleanRelativeDocPath(folderSegments: List<String>, title: String, ext: String = "md"): String {
        val dirs = folderSegments.map { cleanSegment(it) }.filter { it.isNotEmpty() }
        val base = cleanSegment(title)
        val file = if (ext.isEmpty()) base else "$base.$ext"
        return if (dirs.isEmpty()) file else (dirs + file).joinToString("/")
    }
}

// MARK: - 网页与导入文本编码识别（UTF-8 -> 标签 -> GB18030 vs Big5-HKSCS -> Windows-1252）

object WebCharset {
    private val gb18030: Charset? = runCatching { Charset.forName("GB18030") }.getOrNull()
    private val big5Hkscs: Charset? = runCatching { Charset.forName("Big5-HKSCS") }.getOrElse { runCatching { Charset.forName("Big5") }.getOrNull() }
    private val win1252: Charset = runCatching { Charset.forName("windows-1252") }.getOrDefault(StandardCharsets.ISO_8859_1)

    fun decode(data: ByteArray, httpContentType: String? = null): Pair<String, String> {
        if (data.isEmpty()) return "" to "utf-8"
        if (data.size >= 3 && (data[0].toInt() and 0xFF) == 0xEF && (data[1].toInt() and 0xFF) == 0xBB && (data[2].toInt() and 0xFF) == 0xBF) {
            strictDecode(data, 3, data.size - 3, StandardCharsets.UTF_8)?.let { return it to "utf-8" }
        }
        if (data.size >= 2 && data.size % 2 == 0) {
            val b0 = data[0].toInt() and 0xFF
            val b1 = data[1].toInt() and 0xFF
            if (b0 == 0xFF && b1 == 0xFE) return String(data, 2, data.size - 2, StandardCharsets.UTF_16LE) to "utf-16le"
            if (b0 == 0xFE && b1 == 0xFF) return String(data, 2, data.size - 2, StandardCharsets.UTF_16BE) to "utf-16be"
        }
        strictDecode(data, 0, data.size, StandardCharsets.UTF_8)?.let { return it to "utf-8" }

        extractCharsetLabel(httpContentType, data)?.let { hint ->
            decodeWithLabel(data, hint)?.let { return it }
        }

        val gbCand = gb18030?.let { decodeGb18030WithEuro(data, it) }
        val big5Cand = big5Hkscs?.let { runCatching { String(data, it) }.getOrNull() }
        if (gbCand != null && big5Cand != null) {
            val gbScore = chinesePlausibilityScore(gbCand)
            val big5Score = chinesePlausibilityScore(big5Cand)
            if (big5Score > gbScore && big5Score > 0) return big5Cand to "big5"
            if (gbScore > 0) return gbCand to "gb18030"
        } else if (gbCand != null && chinesePlausibilityScore(gbCand) > 0) {
            return gbCand to "gb18030"
        } else if (big5Cand != null && chinesePlausibilityScore(big5Cand) > 0) {
            return big5Cand to "big5"
        }
        return String(data, win1252) to "windows-1252"
    }

    fun decodeZipFileName(nameBytes: ByteArray, utf8Flag: Boolean): String {
        if (utf8Flag) strictDecode(nameBytes, 0, nameBytes.size, StandardCharsets.UTF_8)?.let { return it }
        strictDecode(nameBytes, 0, nameBytes.size, StandardCharsets.UTF_8)?.let { return it }
        gb18030?.let { return String(nameBytes, it) }
        return String(nameBytes, StandardCharsets.ISO_8859_1)
    }

    private fun strictDecode(bytes: ByteArray, offset: Int, len: Int, cs: Charset): String? = try {
        cs.newDecoder()
            .onMalformedInput(CodingErrorAction.REPORT)
            .onUnmappableCharacter(CodingErrorAction.REPORT)
            .decode(ByteBuffer.wrap(bytes, offset, len))
            .toString()
    } catch (_: Exception) {
        null
    }

    private fun decodeGb18030WithEuro(data: ByteArray, cs: Charset): String {
        // WHATWG GBK/GB18030 单个 0x80 字节映射为 €
        if (data.none { (it.toInt() and 0xFF) == 0x80 }) return String(data, cs)
        return String(data, cs)
    }

    private fun extractCharsetLabel(httpContentType: String?, data: ByteArray): String? {
        val headAscii = String(data, 0, min(data.size, 2048), StandardCharsets.ISO_8859_1)
        val combined = listOfNotNull(httpContentType, headAscii)
        val rx = Regex("""charset\s*=\s*["']?([A-Za-z0-9._-]+)|encoding\s*=\s*["']([A-Za-z0-9._-]+)""", RegexOption.IGNORE_CASE)
        for (text in combined) {
            val m = rx.find(text) ?: continue
            val label = (m.groupValues[1].ifEmpty { m.groupValues[2] }).lowercase(Locale.ROOT)
            if (label.isNotEmpty()) return label
        }
        return null
    }

    private fun decodeWithLabel(data: ByteArray, label: String): Pair<String, String>? {
        return when {
            label in setOf("utf-8", "utf8", "utf-16", "utf-16le", "utf-16be") -> String(data, StandardCharsets.UTF_8) to "utf-8"
            label.contains("gb") || label == "chinese" -> gb18030?.let { String(data, it) to "gb18030" }
            label.contains("big5") -> big5Hkscs?.let { String(data, it) to "big5" }
            label.contains("1252") || label.contains("8859-1") || label.contains("latin1") -> String(data, win1252) to "windows-1252"
            else -> runCatching { Charset.forName(label) }.getOrNull()?.let { String(data, it) to label }
        }
    }

    private fun chinesePlausibilityScore(text: String): Int {
        var score = 0
        var i = 0
        while (i < text.length) {
            val v = text.codePointAt(i)
            i += Character.charCount(v)
            when {
                v == 0xFFFD -> score -= 25
                v in 0x4E00..0x9FA5 -> score += if (v <= 0x9400) 4 else 1
                v in 0x3000..0x303F || v in 0xFF00..0xFF5E -> score += 3
                v in 0x3040..0x30FF -> score -= 6 // GB18030 误解 Big5 常出假名
                v in 0xE000..0xF8FF -> score -= 15
            }
        }
        return score
    }
}

// MARK: - 原生安全 ZIP 读写器（支持中央目录、ZIP64、流式膨胀防 200 倍炸弹、零 extra 字段写出）

object SafeZip {
    data class WriteItem(val path: String, val data: ByteArray, val compress: Boolean = true)

    fun isZip(data: ByteArray): Boolean =
        data.size >= 4 && (data[0].toInt() and 0xFF) == 0x50 && (data[1].toInt() and 0xFF) == 0x4B

    fun readEntries(archive: ByteArray): List<ArchiveEntry> = read(archive)

    fun read(
        archive: ByteArray,
        maxTotalBytes: Long = ArchiveLimits.MAX_TOTAL_BYTES,
        maxRatio: Int = ArchiveLimits.MAX_COMPRESSION_RATIO,
    ): List<ArchiveEntry> {
        if (archive.size < 22) throw ImportTrouble.Corrupted("压缩包不完整")
        val minSearch = maxOf(0, archive.size - 65_558)
        var eocdOffset = -1
        for (pos in (archive.size - 22) downTo minSearch) {
            if (u8(archive, pos) == 0x50 && u8(archive, pos + 1) == 0x4B && u8(archive, pos + 2) == 0x05 && u8(archive, pos + 3) == 0x06) {
                eocdOffset = pos
                break
            }
        }
        if (eocdOffset < 0) throw ImportTrouble.Corrupted("找不到 ZIP 中央目录")

        var totalEntries = u16(archive, eocdOffset + 10)
        var cdSize = u32(archive, eocdOffset + 12)
        var cdOffset = u32(archive, eocdOffset + 16)

        if (eocdOffset >= 20 && u8(archive, eocdOffset - 20) == 0x50 && u8(archive, eocdOffset - 19) == 0x4B &&
            u8(archive, eocdOffset - 18) == 0x06 && u8(archive, eocdOffset - 17) == 0x07
        ) {
            val z64Offset = u64(archive, eocdOffset - 12).toInt()
            if (z64Offset >= 0 && z64Offset + 56 <= archive.size &&
                u8(archive, z64Offset) == 0x50 && u8(archive, z64Offset + 1) == 0x4B &&
                u8(archive, z64Offset + 2) == 0x06 && u8(archive, z64Offset + 3) == 0x06
            ) {
                totalEntries = u64(archive, z64Offset + 32).toInt()
                cdSize = u64(archive, z64Offset + 40)
                cdOffset = u64(archive, z64Offset + 48)
            }
        }

        if (totalEntries > ArchiveLimits.MAX_ENTRY_COUNT) {
            throw ImportTrouble.MaliciousArchive("压缩包内文件数超过上限")
        }
        if (cdOffset < 0 || cdSize < 0 || cdOffset + cdSize > archive.size) {
            throw ImportTrouble.Corrupted("ZIP 中央目录偏移超出文件大小")
        }

        val results = ArrayList<ArchiveEntry>()
        var totalUncompressed = 0L
        var ptr = cdOffset.toInt()
        val cdEnd = (cdOffset + cdSize).toInt()

        while (ptr + 46 <= cdEnd) {
            if (u8(archive, ptr) != 0x50 || u8(archive, ptr + 1) != 0x4B || u8(archive, ptr + 2) != 0x01 || u8(archive, ptr + 3) != 0x02) break
            val versionMadeBy = u16(archive, ptr + 4)
            val flags = u16(archive, ptr + 8)
            val method = u16(archive, ptr + 10)
            val dosTime = u16(archive, ptr + 12)
            val dosDate = u16(archive, ptr + 14)
            var compSize = u32(archive, ptr + 20)
            var uncompSize = u32(archive, ptr + 24)
            val nameLen = u16(archive, ptr + 28)
            val extraLen = u16(archive, ptr + 30)
            val commentLen = u16(archive, ptr + 32)
            val externalAttr = u32(archive, ptr + 38)
            var localHeaderOffset = u32(archive, ptr + 42)

            val headerEnd = ptr + 46 + nameLen + extraLen + commentLen
            if (headerEnd > archive.size) throw ImportTrouble.Corrupted("ZIP 条目头损坏")

            if (compSize == 0xFFFF_FFFFL || uncompSize == 0xFFFF_FFFFL || localHeaderOffset == 0xFFFF_FFFFL) {
                var ep = ptr + 46 + nameLen
                val epEnd = ep + extraLen
                while (ep + 4 <= epEnd) {
                    val tag = u16(archive, ep)
                    val sz = u16(archive, ep + 2)
                    if (tag == 0x0001) {
                        var zp = ep + 4
                        if (uncompSize == 0xFFFF_FFFFL && zp + 8 <= ep + 4 + sz) { uncompSize = u64(archive, zp); zp += 8 }
                        if (compSize == 0xFFFF_FFFFL && zp + 8 <= ep + 4 + sz) { compSize = u64(archive, zp); zp += 8 }
                        if (localHeaderOffset == 0xFFFF_FFFFL && zp + 8 <= ep + 4 + sz) { localHeaderOffset = u64(archive, zp) }
                        break
                    }
                    ep += 4 + sz
                }
            }

            val nameBytes = archive.copyOfRange(ptr + 46, ptr + 46 + nameLen)
            ptr = headerEnd

            // 跳过 UNIX 符号链接
            if ((versionMadeBy ushr 8) == 3 && ((externalAttr ushr 16) and 0xF000L) == 0xA000L) continue

            val rawName = WebCharset.decodeZipFileName(nameBytes, (flags and 0x0800) != 0)
            if (rawName.endsWith("/")) continue
            val cleanPath = ImportNames.sanitizeArchivePath(rawName) ?: continue

            if ((flags and 0x0001) != 0) throw ImportTrouble.UnsupportedFormat("压缩包已设密码，请先解压后再导入")
            if (uncompSize > ArchiveLimits.MAX_SINGLE_ENTRY_BYTES) throw ImportTrouble.MaliciousArchive("单个文件超过 256 MB 上限：$cleanPath")
            if (compSize > 0 && uncompSize > 1_048_576L && uncompSize / maxOf(1L, compSize) > maxRatio) {
                throw ImportTrouble.MaliciousArchive("压缩包膨胀比超过 $maxRatio 倍，已停止读取")
            }

            val lOff = localHeaderOffset.toInt()
            if (lOff < 0 || lOff + 30 > archive.size ||
                u8(archive, lOff) != 0x50 || u8(archive, lOff + 1) != 0x4B || u8(archive, lOff + 2) != 0x03 || u8(archive, lOff + 3) != 0x04
            ) {
                throw ImportTrouble.Corrupted("ZIP 本地文件头损坏：$cleanPath")
            }
            val lNameLen = u16(archive, lOff + 26)
            val lExtraLen = u16(archive, lOff + 28)
            val dataStart = lOff + 30 + lNameLen + lExtraLen
            val cLen = compSize.toInt()
            if (dataStart < 0 || cLen < 0 || dataStart + cLen > archive.size) throw ImportTrouble.Corrupted("ZIP 数据区越界：$cleanPath")

            val remaining = maxTotalBytes - totalUncompressed
            if (remaining < 0) throw ImportTrouble.MaliciousArchive("压缩包解压总量超过上限")

            val entryData = when (method) {
                0 -> {
                    if (cLen > remaining) throw ImportTrouble.MaliciousArchive("压缩包解压总量超过上限")
                    archive.copyOfRange(dataStart, dataStart + cLen)
                }
                8 -> {
                    val maxAllowed = minOf(
                        ArchiveLimits.MAX_SINGLE_ENTRY_BYTES.toLong(),
                        remaining,
                        if (cLen > 0) maxOf(1_048_576L, cLen.toLong() * maxRatio) else 1_048_576L,
                    ).toInt()
                    inflateRaw(archive, dataStart, cLen, maxAllowed, maxRatio)
                }
                else -> throw ImportTrouble.UnsupportedFormat("不支持的 ZIP 压缩算法（method=$method）")
            }

            totalUncompressed += entryData.size
            if (totalUncompressed > maxTotalBytes) throw ImportTrouble.MaliciousArchive("压缩包解压总量超过上限")
            results.add(ArchiveEntry(cleanPath, entryData, dosDateTime(dosDate, dosTime)))
        }
        return results
    }

    fun writeZip(items: List<Triple<String, ByteArray, Boolean>>): ByteArray =
        write(items.map { WriteItem(it.first, it.second, it.third) })

    /** 生成零 extra 字段的标准 ZIP（保证 EPUB 首项 `mimetype` 严格 0 extra 字节）。 */
    fun write(items: List<WriteItem>): ByteArray {
        val out = ByteArrayOutputStream()
        val central = ByteArrayOutputStream()
        var recordsCount = 0

        for (item in items) {
            val nameBytes = item.path.toByteArray(StandardCharsets.UTF_8)
            val rawBytes = item.data
            val crc = CRC32().apply { update(rawBytes) }.value
            val deflated = if (item.compress && rawBytes.isNotEmpty()) deflateRaw(rawBytes) else null
            val (compressed, method) = if (deflated != null) deflated to 8 else rawBytes to 0

            val localOffset = out.size()
            appendU32(out, 0x0403_4B50L)
            appendU16(out, 20)
            appendU16(out, 0x0800)
            appendU16(out, method)
            appendU16(out, 0)
            appendU16(out, 0x5998)
            appendU32(out, crc)
            appendU32(out, compressed.size.toLong())
            appendU32(out, rawBytes.size.toLong())
            appendU16(out, nameBytes.size)
            appendU16(out, 0) // extra length = 0
            out.write(nameBytes)
            out.write(compressed)

            appendU32(central, 0x0201_4B50L)
            appendU16(central, 20)
            appendU16(central, 20)
            appendU16(central, 0x0800)
            appendU16(central, method)
            appendU16(central, 0)
            appendU16(central, 0x5998)
            appendU32(central, crc)
            appendU32(central, compressed.size.toLong())
            appendU32(central, rawBytes.size.toLong())
            appendU16(central, nameBytes.size)
            appendU16(central, 0)
            appendU16(central, 0)
            appendU16(central, 0)
            appendU16(central, 0)
            appendU32(central, 0)
            appendU32(central, localOffset.toLong())
            central.write(nameBytes)
            recordsCount++
        }

        val cdOffset = out.size()
        val cdBytes = central.toByteArray()
        out.write(cdBytes)
        appendU32(out, 0x0605_4B50L)
        appendU16(out, 0)
        appendU16(out, 0)
        appendU16(out, recordsCount and 0xFFFF)
        appendU16(out, recordsCount and 0xFFFF)
        appendU32(out, cdBytes.size.toLong())
        appendU32(out, cdOffset.toLong())
        appendU16(out, 0)
        return out.toByteArray()
    }

    internal fun inflateRaw(bytes: ByteArray, offset: Int, length: Int, maxOutput: Int, ratioLimit: Int, nowrap: Boolean = true): ByteArray {
        if (length == 0) return ByteArray(0)
        val inflater = Inflater(nowrap)
        try {
            inflater.setInput(bytes, offset, length)
            val out = ByteArrayOutputStream()
            val buf = ByteArray(32_768)
            while (!inflater.finished()) {
                val n = inflater.inflate(buf)
                if (n > 0) {
                    if (out.size() + n > maxOutput) {
                        if (length > 0 && (out.size() + n) > 1_048_576 && (out.size() + n) / maxOf(1, length) > ratioLimit) {
                            throw ImportTrouble.MaliciousArchive("压缩包膨胀比超过 $ratioLimit 倍，已停止读取")
                        }
                        throw ImportTrouble.MaliciousArchive("压缩包解压大小超过安全上限")
                    }
                    out.write(buf, 0, n)
                } else if (inflater.needsInput() || inflater.needsDictionary()) {
                    break
                }
            }
            return out.toByteArray()
        } catch (e: ImportTrouble) {
            throw e
        } catch (_: Exception) {
            throw ImportTrouble.Corrupted("压缩数据损坏")
        } finally {
            inflater.end()
        }
    }

    internal fun deflateRaw(bytes: ByteArray, nowrap: Boolean = true): ByteArray {
        val deflater = Deflater(Deflater.DEFAULT_COMPRESSION, nowrap)
        try {
            deflater.setInput(bytes)
            deflater.finish()
            val out = ByteArrayOutputStream()
            val buf = ByteArray(32_768)
            while (!deflater.finished()) {
                val n = deflater.deflate(buf)
                if (n > 0) out.write(buf, 0, n) else break
            }
            return out.toByteArray()
        } finally {
            deflater.end()
        }
    }

    private fun u8(b: ByteArray, o: Int): Int = b[o].toInt() and 0xFF
    private fun u16(b: ByteArray, o: Int): Int = u8(b, o) or (u8(b, o + 1) shl 8)
    private fun u32(b: ByteArray, o: Int): Long =
        u8(b, o).toLong() or (u8(b, o + 1).toLong() shl 8) or (u8(b, o + 2).toLong() shl 16) or (u8(b, o + 3).toLong() shl 24)
    private fun u64(b: ByteArray, o: Int): Long {
        var v = 0L
        for (i in 0 until 8) v = v or (u8(b, o + i).toLong() shl (i * 8))
        return v
    }

    private fun appendU16(out: ByteArrayOutputStream, v: Int) {
        out.write(v and 0xFF)
        out.write((v ushr 8) and 0xFF)
    }

    private fun appendU32(out: ByteArrayOutputStream, v: Long) {
        for (shift in 0 until 32 step 8) out.write(((v ushr shift) and 0xFFL).toInt())
    }

    private fun dosDateTime(date: Int, time: Int): Instant? = runCatching {
        if (date == 0) return null
        val y = ((date ushr 9) and 0x7F) + 1980
        val m = maxOf(1, (date ushr 5) and 0x0F)
        val d = maxOf(1, date and 0x1F)
        val hh = (time ushr 11) and 0x1F
        val mm = (time ushr 5) and 0x3F
        val ss = (time and 0x1F) * 2
        LocalDateTime.of(y, m, d, hh, min(59, mm), min(59, ss)).toInstant(ZoneOffset.UTC)
    }.getOrNull()
}

// MARK: - 原生安全 TAR / .tar.gz 读写器

object SafeTar {
    fun isGzip(data: ByteArray): Boolean =
        data.size >= 2 && (data[0].toInt() and 0xFF) == 0x1F && (data[1].toInt() and 0xFF) == 0x8B

    fun read(
        rawArchive: ByteArray,
        maxTotalBytes: Long = ArchiveLimits.MAX_TOTAL_BYTES,
        maxRatio: Int = ArchiveLimits.MAX_COMPRESSION_RATIO,
    ): List<ArchiveEntry> {
        val tarBytes = if (isGzip(rawArchive)) {
            val cap = minOf(maxTotalBytes, maxOf(1_048_576L, rawArchive.size.toLong() * maxRatio))
            val out = ByteArrayOutputStream()
            GZIPInputStream(ByteArrayInputStream(rawArchive)).use { gis ->
                val buf = ByteArray(32_768)
                while (true) {
                    val n = gis.read(buf)
                    if (n <= 0) break
                    if (out.size().toLong() + n > cap) throw ImportTrouble.MaliciousArchive("GZIP 膨胀比超过安全上限")
                    out.write(buf, 0, n)
                }
            }
            out.toByteArray()
        } else {
            rawArchive
        }

        var offset = 0
        val results = ArrayList<ArchiveEntry>()
        var totalBytes = 0L
        var nextLongName: String? = null
        var nextPaxPath: String? = null

        while (offset + 512 <= tarBytes.size) {
            var allZero = true
            for (i in offset until offset + 512) if (tarBytes[i].toInt() != 0) { allZero = false; break }
            if (allZero) break

            val nameRaw = readNullTerminated(tarBytes, offset, 100)
            val sizeOctal = readNullTerminated(tarBytes, offset + 124, 12).trim()
            val mtimeOctal = readNullTerminated(tarBytes, offset + 136, 12).trim()
            val typeFlag = tarBytes[offset + 156].toInt() and 0xFF
            val prefixRaw = readNullTerminated(tarBytes, offset + 345, 155)

            val size = sizeOctal.toIntOrNull(8) ?: 0
            val dataStart = offset + 512
            if (size < 0 || dataStart + size > tarBytes.size) throw ImportTrouble.Corrupted("TAR 条目长度越界")
            offset = dataStart + ((size + 511) / 512) * 512

            if (typeFlag == 0x4C) {
                nextLongName = String(tarBytes, dataStart, size, StandardCharsets.UTF_8).trim('\u0000')
                continue
            }
            if (typeFlag == 0x78 || typeFlag == 0x67) {
                val pax = String(tarBytes, dataStart, size, StandardCharsets.UTF_8)
                for (line in pax.split('\n')) {
                    val kv = line.substringAfter(' ', "")
                    if (kv.startsWith("path=") && typeFlag == 0x78) nextPaxPath = kv.removePrefix("path=")
                }
                continue
            }

            val combinedName = when {
                nextPaxPath != null -> nextPaxPath!!.also { nextPaxPath = null; nextLongName = null }
                nextLongName != null -> nextLongName!!.also { nextLongName = null }
                prefixRaw.isNotEmpty() -> "$prefixRaw/$nameRaw"
                else -> nameRaw
            }

            if (typeFlag != 0 && typeFlag != 0x30) continue
            val cleanPath = ImportNames.sanitizeArchivePath(combinedName) ?: continue
            totalBytes += size
            if (totalBytes > maxTotalBytes || results.size >= ArchiveLimits.MAX_ENTRY_COUNT) {
                throw ImportTrouble.MaliciousArchive("TAR 包内容超过安全上限")
            }
            val mod = mtimeOctal.toLongOrNull(8)?.let { Instant.ofEpochSecond(it) }
            results.add(ArchiveEntry(cleanPath, tarBytes.copyOfRange(dataStart, dataStart + size), mod))
        }
        return results
    }

    fun writeTarGz(entries: List<Pair<String, ByteArray>>): ByteArray {
        val tar = ByteArrayOutputStream()
        for ((path, data) in entries) {
            val block = ByteArray(512)
            val nameBytes = path.toByteArray(StandardCharsets.UTF_8)
            System.arraycopy(nameBytes, 0, block, 0, min(99, nameBytes.size))
            writeOctal(block, 100, 8, 420)
            writeOctal(block, 124, 12, data.size)
            writeOctal(block, 136, 12, 1_766_534_400)
            block[156] = 0x30
            val magic = "ustar\u000000".toByteArray(StandardCharsets.US_ASCII)
            System.arraycopy(magic, 0, block, 257, magic.size)
            for (i in 148 until 156) block[i] = 0x20
            val sum = block.sumOf { it.toInt() and 0xFF }
            writeOctal(block, 148, 7, sum)
            tar.write(block)
            tar.write(data)
            val rem = data.size % 512
            if (rem != 0) tar.write(ByteArray(512 - rem))
        }
        tar.write(ByteArray(1024))
        val gz = ByteArrayOutputStream()
        GZIPOutputStream(gz).use { it.write(tar.toByteArray()) }
        return gz.toByteArray()
    }

    private fun writeOctal(block: ByteArray, offset: Int, length: Int, value: Int) {
        val s = value.toString(8).padStart(maxOf(0, length - 1), '0')
        val bytes = s.toByteArray(StandardCharsets.US_ASCII)
        System.arraycopy(bytes, 0, block, offset, min(length - 1, bytes.size))
        block[offset + length - 1] = 0
    }

    private fun readNullTerminated(bytes: ByteArray, offset: Int, maxLen: Int): String {
        var end = offset
        val limit = min(bytes.size, offset + maxLen)
        while (end < limit && bytes[end].toInt() != 0) end++
        return WebCharset.decodeZipFileName(bytes.copyOfRange(offset, end), utf8Flag = true)
    }
}

// MARK: - MD5、Evernote ENC0 解密、JPEG GPS EXIF 剥离与魔数图片识别

object ImportCrypto {
    fun md5Hex(data: ByteArray): String =
        Digest.hex(MessageDigest.getInstance("MD5").digest(data))

    fun decryptEvernoteENC0(base64Payload: String, passphrase: String): String? = runCatching {
        val raw = Base64.getMimeDecoder().decode(base64Payload.trim())
        if (raw.size <= 4 + 16 + 16 + 16 + 32) return null
        if (String(raw, 0, 4, StandardCharsets.US_ASCII) != "ENC0") return null
        val salt = raw.copyOfRange(4, 20)
        val salthmac = raw.copyOfRange(20, 36)
        val iv = raw.copyOfRange(36, 52)
        val cipherBody = raw.copyOfRange(52, raw.size - 32)
        val expectedHmac = raw.copyOfRange(raw.size - 32, raw.size)

        val skf = SecretKeyFactory.getInstance("PBKDF2WithHmacSHA256")
        val hmacKey = skf.generateSecret(PBEKeySpec(passphrase.toCharArray(), salthmac, 50_000, 128)).encoded
        val mac = Mac.getInstance("HmacSHA256").apply { init(SecretKeySpec(hmacKey, "HmacSHA256")) }
        val actualHmac = mac.doFinal(raw.copyOfRange(0, raw.size - 32))
        if (!MessageDigest.isEqual(actualHmac, expectedHmac)) return null

        val aesKey = skf.generateSecret(PBEKeySpec(passphrase.toCharArray(), salt, 50_000, 128)).encoded
        val cipher = Cipher.getInstance("AES/CBC/PKCS5Padding")
        cipher.init(Cipher.DECRYPT_MODE, SecretKeySpec(aesKey, "AES"), IvParameterSpec(iv))
        String(cipher.doFinal(cipherBody), StandardCharsets.UTF_8)
    }.getOrNull()

    fun stripJpegGpsExif(data: ByteArray): ByteArray {
        if (data.size <= 4 || (data[0].toInt() and 0xFF) != 0xFF || (data[1].toInt() and 0xFF) != 0xD8) return data
        val out = ByteArrayOutputStream(data.size)
        out.write(0xFF); out.write(0xD8)
        var i = 2
        while (i + 1 < data.size) {
            if ((data[i].toInt() and 0xFF) != 0xFF) {
                out.write(data, i, data.size - i)
                break
            }
            val marker = data[i + 1].toInt() and 0xFF
            if (marker == 0xDA || marker == 0xD9) {
                out.write(data, i, data.size - i)
                break
            }
            if (marker == 0x00 || marker in 0xD0..0xD7) {
                out.write(0xFF); out.write(marker)
                i += 2
                continue
            }
            if (i + 3 >= data.size) {
                out.write(data, i, data.size - i)
                break
            }
            val segLen = ((data[i + 2].toInt() and 0xFF) shl 8) or (data[i + 3].toInt() and 0xFF)
            if (segLen < 2 || i + 2 + segLen > data.size) {
                out.write(data, i, data.size - i)
                break
            }
            if (marker != 0xE1) {
                out.write(data, i, 2 + segLen)
            }
            i += 2 + segLen
        }
        return out.toByteArray()
    }

    /** 返回 `(ext, mime)` */
    fun sniffImageType(data: ByteArray): Pair<String, String>? {
        if (data.size >= 8 && (data[0].toInt() and 0xFF) == 0x89 && data[1] == 'P'.code.toByte() && data[2] == 'N'.code.toByte() && data[3] == 'G'.code.toByte()) {
            return "png" to "image/png"
        }
        if (data.size >= 3 && (data[0].toInt() and 0xFF) == 0xFF && (data[1].toInt() and 0xFF) == 0xD8 && (data[2].toInt() and 0xFF) == 0xFF) {
            return "jpg" to "image/jpeg"
        }
        if (data.size >= 6 && data[0] == 'G'.code.toByte() && data[1] == 'I'.code.toByte() && data[2] == 'F'.code.toByte() && data[3] == '8'.code.toByte()) {
            return "gif" to "image/gif"
        }
        if (data.size >= 12 && data[0] == 'R'.code.toByte() && data[1] == 'I'.code.toByte() && data[2] == 'F'.code.toByte() && data[3] == 'F'.code.toByte() &&
            data[8] == 'W'.code.toByte() && data[9] == 'E'.code.toByte() && data[10] == 'B'.code.toByte() && data[11] == 'P'.code.toByte()
        ) {
            return "webp" to "image/webp"
        }
        if (data.size >= 2 && data[0] == 'B'.code.toByte() && data[1] == 'M'.code.toByte()) {
            return "bmp" to "image/bmp"
        }
        val head = String(data, 0, min(data.size, 256), StandardCharsets.UTF_8).trim()
        if (head.startsWith("<svg") || (head.startsWith("<?xml") && head.contains("<svg"))) {
            return "svg" to "image/svg+xml"
        }
        return null
    }
}
