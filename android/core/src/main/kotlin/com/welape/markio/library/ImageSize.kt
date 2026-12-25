package com.welape.markio.library

import kotlin.math.abs

/**
 * 只读图片头部字节算出像素宽高（不整张解码）：
 * 支持 PNG、GIF、BMP、WebP（VP8 / VP8L / VP8X）、JPEG（含 EXIF Orientation 5..8 宽高互换）与 SVG（width/height 或 viewBox）。
 */
object ImageSize {
    fun of(bytes: ByteArray): Pair<Int, Int>? {
        if (bytes.size < 10) return null
        return png(bytes)
            ?: gif(bytes)
            ?: bmp(bytes)
            ?: webp(bytes)
            ?: jpeg(bytes)
            ?: svg(bytes)
    }

    private fun u8(b: ByteArray, i: Int): Int = b[i].toInt() and 0xFF
    private fun u16be(b: ByteArray, i: Int): Int = (u8(b, i) shl 8) or u8(b, i + 1)
    private fun u16le(b: ByteArray, i: Int): Int = u8(b, i) or (u8(b, i + 1) shl 8)
    private fun u24le(b: ByteArray, i: Int): Int = u8(b, i) or (u8(b, i + 1) shl 8) or (u8(b, i + 2) shl 16)
    private fun i32be(b: ByteArray, i: Int): Int =
        (u8(b, i) shl 24) or (u8(b, i + 1) shl 16) or (u8(b, i + 2) shl 8) or u8(b, i + 3)
    private fun i32le(b: ByteArray, i: Int): Int =
        u8(b, i) or (u8(b, i + 1) shl 8) or (u8(b, i + 2) shl 16) or (u8(b, i + 3) shl 24)

    private fun valid(w: Int, h: Int): Pair<Int, Int>? =
        if (w in 1..65535 && h in 1..65535) w to h else null

    private fun png(b: ByteArray): Pair<Int, Int>? {
        if (b.size < 24) return null
        if (u8(b, 0) != 0x89 || b[1] != 'P'.code.toByte() || b[2] != 'N'.code.toByte() || b[3] != 'G'.code.toByte()) return null
        if (b[12] != 'I'.code.toByte() || b[13] != 'H'.code.toByte() || b[14] != 'D'.code.toByte() || b[15] != 'R'.code.toByte()) return null
        return valid(i32be(b, 16), i32be(b, 20))
    }

    private fun gif(b: ByteArray): Pair<Int, Int>? {
        if (b.size < 10) return null
        if (b[0] != 'G'.code.toByte() || b[1] != 'I'.code.toByte() || b[2] != 'F'.code.toByte() || b[3] != '8'.code.toByte()) return null
        return valid(u16le(b, 6), u16le(b, 8))
    }

    private fun bmp(b: ByteArray): Pair<Int, Int>? {
        if (b.size < 26 || b[0] != 'B'.code.toByte() || b[1] != 'M'.code.toByte()) return null
        val w = i32le(b, 18)
        val rawH = i32le(b, 22)
        if (rawH == Int.MIN_VALUE) return null
        return valid(w, abs(rawH))
    }

    private fun webp(b: ByteArray): Pair<Int, Int>? {
        if (b.size < 30) return null
        if (b[0] != 'R'.code.toByte() || b[1] != 'I'.code.toByte() || b[2] != 'F'.code.toByte() || b[3] != 'F'.code.toByte()) return null
        if (b[8] != 'W'.code.toByte() || b[9] != 'E'.code.toByte() || b[10] != 'B'.code.toByte() || b[11] != 'P'.code.toByte()) return null
        if (b[12] != 'V'.code.toByte() || b[13] != 'P'.code.toByte() || b[14] != '8'.code.toByte()) return null
        return when (b[15].toInt().toChar()) {
            ' ' -> {
                if (u8(b, 23) != 0x9D || u8(b, 24) != 0x01 || u8(b, 25) != 0x2A) return null
                valid(u16le(b, 26) and 0x3FFF, u16le(b, 28) and 0x3FFF)
            }
            'L' -> {
                if (b.size < 25 || u8(b, 20) != 0x2F) return null
                val bits = i32le(b, 21)
                val w = (bits and 0x3FFF) + 1
                val h = ((bits ushr 14) and 0x3FFF) + 1
                valid(w, h)
            }
            'X' -> valid(u24le(b, 24) + 1, u24le(b, 27) + 1)
            else -> null
        }
    }

    private fun jpeg(b: ByteArray): Pair<Int, Int>? {
        if (b.size < 4 || u8(b, 0) != 0xFF || u8(b, 1) != 0xD8) return null
        var orientation = 1
        var i = 2
        while (i + 3 < b.size) {
            if (u8(b, i) != 0xFF) {
                i++
                continue
            }
            while (i < b.size && u8(b, i) == 0xFF) i++
            if (i >= b.size) break
            val marker = u8(b, i)
            i++
            if (marker == 0xD8 || marker == 0xD9 || marker in 0xD0..0xD7 || marker == 0x01) continue
            if (i + 1 >= b.size) break
            val segLen = u16be(b, i)
            if (segLen < 2 || i + segLen > b.size) break
            if (marker == 0xE1 && segLen >= 14) {
                exifOrientation(b, i + 2, segLen - 2)?.let { orientation = it }
            }
            val isSOF = marker in 0xC0..0xCF && marker != 0xC4 && marker != 0xC8 && marker != 0xCC
            if (isSOF && i + 7 <= b.size) {
                val h = u16be(b, i + 3)
                val w = u16be(b, i + 5)
                return if (orientation >= 5) valid(h, w) else valid(w, h)
            }
            i += segLen
        }
        return null
    }

    private fun exifOrientation(b: ByteArray, start: Int, len: Int): Int? {
        if (len < 14 || start + len > b.size) return null
        if (b[start] != 'E'.code.toByte() || b[start + 1] != 'x'.code.toByte() || b[start + 2] != 'i'.code.toByte() || b[start + 3] != 'f'.code.toByte()) return null
        val tiff = start + 6
        val end = start + len
        if (tiff + 8 > end) return null
        val little = when {
            b[tiff] == 'I'.code.toByte() && b[tiff + 1] == 'I'.code.toByte() -> true
            b[tiff] == 'M'.code.toByte() && b[tiff + 1] == 'M'.code.toByte() -> false
            else -> return null
        }
        fun r16(at: Int) = if (little) u16le(b, at) else u16be(b, at)
        fun r32(at: Int) = if (little) i32le(b, at) else i32be(b, at)
        if (r16(tiff + 2) != 0x002A) return null
        val ifdOffset = r32(tiff + 4)
        if (ifdOffset < 8) return null
        val ifd = tiff + ifdOffset
        if (ifd + 2 > end) return null
        val count = r16(ifd)
        for (idx in 0 until count) {
            val entry = ifd + 2 + idx * 12
            if (entry + 12 > end) break
            if (r16(entry) == 0x0112) {
                val v = r16(entry + 8)
                return if (v in 1..8) v else null
            }
        }
        return null
    }

    private fun svg(b: ByteArray): Pair<Int, Int>? {
        val sampleLen = minOf(b.size, 4096)
        val head = String(b, 0, sampleLen, Charsets.UTF_8)
        val tagStart = head.indexOf("<svg", ignoreCase = true)
        if (tagStart < 0) return null
        val tagEnd = head.indexOf('>', tagStart)
        val tag = head.substring(tagStart, if (tagEnd > tagStart) tagEnd else head.length)
        val w = svgNumber(tag, "width")
        val h = svgNumber(tag, "height")
        if (w != null && h != null) return valid(w, h)
        val vb = Regex("""viewBox\s*=\s*["']([^"']+)["']""", RegexOption.IGNORE_CASE).find(tag)?.groupValues?.get(1) ?: return null
        val nums = vb.trim().split(Regex("""[\s,]+""")).mapNotNull { it.toDoubleOrNull() }
        if (nums.size == 4) return valid(nums[2].toInt(), nums[3].toInt())
        return null
    }

    private fun svgNumber(tag: String, attr: String): Int? {
        val raw = Regex("""\b$attr\s*=\s*["']([^"']+)["']""", RegexOption.IGNORE_CASE).find(tag)?.groupValues?.get(1)?.trim() ?: return null
        if (raw.endsWith("%")) return null
        val num = raw.takeWhile { it.isDigit() || it == '.' }.toDoubleOrNull() ?: return null
        return num.toInt()
    }
}
