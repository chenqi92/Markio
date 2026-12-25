package com.welape.markio.library

import com.welape.markio.text.HtmlPaste
import com.welape.markio.text.MiniDom
import com.welape.markio.text.webSafe
import java.io.File
import java.net.URLDecoder
import java.nio.charset.StandardCharsets
import java.time.Instant
import java.time.ZoneOffset
import java.time.format.DateTimeFormatter
import java.util.Base64
import java.util.Locale
import kotlin.math.max
import kotlin.math.min

enum class ImportSourceKind(val wire: String) {
    AUTO("auto"),
    FOLDER("folder"),
    BEAR("bear"),
    OBSIDIAN("obsidian"),
    DOCX("docx"),
    LAKEBOOK("lakebook"),
    NOTION("notion"),
    ENEX("enex"),
    SIYUAN("siyuan"),
    FLOMO("flomo"),
    WEREAD("weread"),
    LOGSEQ("logseq"),
    ROAM("roam");

    companion object {
        fun fromWire(w: String): ImportSourceKind? = entries.firstOrNull { it.wire == w }
    }
}

data class ImportWarning(val docTitle: String, val detail: String)

class ImportAttachmentDraft(val relativePath: String, val data: ByteArray) {
    val contentHash: String = Digest.version(data)
}

data class ImportDocDraft(
    val sourceId: String,
    val sourceHash: String,
    val relativePath: String,
    val title: String,
    val markdown: String,
    val modified: Instant? = null,
)

data class ImportPlan(
    val kind: ImportSourceKind,
    val targetFolder: String = "",
    val docs: List<ImportDocDraft> = emptyList(),
    val attachments: List<ImportAttachmentDraft> = emptyList(),
    val warnings: List<ImportWarning> = emptyList(),
    val detectedOpml: String? = null,
    val rejectedReason: String? = null,
)

data class ImportLedgerEntry(val key: String, val path: String, val sourceHash: String, val writtenHash: String)

class ImportLedger(private val file: File? = null) {
    private val lock = Any()
    private val entries = LinkedHashMap<String, ImportLedgerEntry>()

    init {
        val f = file
        if (f != null && f.isFile) {
            val map = runCatching { Json.read(f.readText(StandardCharsets.UTF_8)) as? Map<*, *> }.getOrNull()
            map?.forEach { (k, v) ->
                val obj = v as? Map<*, *> ?: return@forEach
                val key = k as? String ?: return@forEach
                val path = obj["path"] as? String ?: return@forEach
                val sh = obj["sourceHash"] as? String ?: return@forEach
                val wh = obj["writtenHash"] as? String ?: return@forEach
                entries[key] = ImportLedgerEntry(key, path, sh, wh)
            }
        }
    }

    fun lookup(kind: ImportSourceKind, sourceId: String): ImportLedgerEntry? =
        synchronized(lock) { entries[makeKey(kind, sourceId)] }

    fun allEntries(kind: ImportSourceKind): List<ImportLedgerEntry> {
        val prefix = "${kind.wire}|"
        return synchronized(lock) { entries.values.filter { it.key.startsWith(prefix) } }
    }

    fun record(kind: ImportSourceKind, sourceId: String, path: String, sourceHash: String, writtenHash: String) {
        val k = makeKey(kind, sourceId)
        synchronized(lock) { entries[k] = ImportLedgerEntry(k, path, sourceHash, writtenHash) }
    }

    fun save() {
        val f = file ?: return
        val snapshot = synchronized(lock) {
            entries.mapValues { (_, e) ->
                mapOf("key" to e.key, "path" to e.path, "sourceHash" to e.sourceHash, "writtenHash" to e.writtenHash)
            }
        }
        runCatching {
            f.parentFile?.mkdirs()
            f.writeText(Json.write(snapshot), StandardCharsets.UTF_8)
        }
    }

    companion object {
        fun makeKey(kind: ImportSourceKind, sourceId: String): String = "${kind.wire}|$sourceId"
    }
}

data class ImportOutcome(
    var writtenCount: Int = 0,
    var updatedCount: Int = 0,
    var skippedUnchangedCount: Int = 0,
    var conflictBesideCount: Int = 0,
    var attachmentsWrittenCount: Int = 0,
    var reportPath: String? = null,
    val batchCreatedPaths: MutableList<String> = ArrayList(),
    var wasCancelled: Boolean = false,
    var stoppedError: String? = null,
)

interface ImportSink {
    fun readExisting(path: String): ByteArray?
    fun write(data: ByteArray, path: String, isUpdate: Boolean)
    fun deleteHalfWritten(path: String)
}

class MemoryImportSink(
    initial: Map<String, ByteArray> = emptyMap(),
    var failAfterWrites: Int? = null,
) : ImportSink {
    val files = LinkedHashMap<String, ByteArray>(initial)
    val historySnapshots = LinkedHashMap<String, MutableList<ByteArray>>()
    private var writesSoFar = 0

    override fun readExisting(path: String): ByteArray? = files[path]

    override fun write(data: ByteArray, path: String, isUpdate: Boolean) {
        val limit = failAfterWrites
        if (limit != null && writesSoFar >= limit) throw ImportTrouble.DiskFull("磁盘空间不足")
        writesSoFar++
        if (isUpdate) {
            files[path]?.let { prev -> historySnapshots.getOrPut(path) { ArrayList() }.add(prev) }
        }
        files[path] = data
    }

    override fun deleteHalfWritten(path: String) {
        files.remove(path)
    }
}

object NoteImporter {
    data class Input(
        val kind: ImportSourceKind = ImportSourceKind.AUTO,
        val targetFolder: String = "",
        val fileName: String = "",
        val rawData: ByteArray? = null,
        val entries: List<ArchiveEntry>? = null,
        val enexPassphrase: String? = null,
        val includeBearTrashed: Boolean = false,
    )

    fun preview(input: Input): ImportPlan {
        val lowerName = input.fileName.lowercase(Locale.ROOT)
        val data = input.rawData
        if (data != null) {
            if (data.size >= 4 && (data[0].toInt() and 0xFF) == 0xD0 && (data[1].toInt() and 0xFF) == 0xCF &&
                (data[2].toInt() and 0xFF) == 0x11 && (data[3].toInt() and 0xFF) == 0xE0
            ) {
                return ImportPlan(ImportSourceKind.DOCX, input.targetFolder, rejectedReason = "这是旧版 .doc / .wps 或加密文档，请先在原软件里另存为 .docx 再导入。")
            }
            if (lowerName.endsWith(".one") || lowerName.endsWith(".onepkg")) {
                return ImportPlan(ImportSourceKind.FOLDER, input.targetFolder, rejectedReason = "暂不直接读取 OneNote .one 文件，请在 OneNote 里导出为 .docx 后再导入。")
            }
            if (lowerName.endsWith(".notes")) {
                return ImportPlan(ImportSourceKind.ENEX, input.targetFolder, rejectedReason = "印象笔记 .notes 备份含专有加密正文，请在印象笔记里改选导出为 .enex 格式再导入。")
            }
        }

        val unpacked: List<ArchiveEntry> = when {
            input.entries != null -> input.entries.mapNotNull { e ->
                ImportNames.sanitizeArchivePath(e.path)?.let { ArchiveEntry(it, e.data, e.modified) }
            }
            data != null && SafeZip.isZip(data) -> SafeZip.read(data)
            data != null && (SafeTar.isGzip(data) || lowerName.endsWith(".lakebook") || lowerName.endsWith(".tar") || lowerName.endsWith(".tgz") || lowerName.endsWith(".tar.gz")) -> SafeTar.read(data)
            else -> emptyList()
        }

        if (unpacked.any { it.path.lowercase(Locale.ROOT).endsWith("db.sqlite") } &&
            unpacked.none { it.path.lowercase(Locale.ROOT).endsWith(".md") }
        ) {
            return ImportPlan(ImportSourceKind.LOGSEQ, input.targetFolder, rejectedReason = "这是 Logseq 数据库版目录（db.sqlite），请先在 Logseq 中导出为标准 Markdown 文件夹后再导入。")
        }

        val resolved = resolveKind(input.kind, lowerName, data, unpacked)
        return when (resolved) {
            ImportSourceKind.BEAR -> parseBearAndTextBundle(unpacked, input.targetFolder, input.includeBearTrashed)
            ImportSourceKind.OBSIDIAN -> parseObsidian(unpacked, input.targetFolder)
            ImportSourceKind.DOCX -> parseDocx(unpacked, input.fileName, input.targetFolder)
            ImportSourceKind.LAKEBOOK -> parseLakebook(unpacked, input.targetFolder)
            ImportSourceKind.NOTION -> parseNotion(unpacked, input.targetFolder)
            ImportSourceKind.ENEX -> {
                val xml = data?.let { WebCharset.decode(it).first }
                    ?: unpacked.firstOrNull { it.path.lowercase(Locale.ROOT).endsWith(".enex") }?.let { WebCharset.decode(it.data).first }
                    .orEmpty()
                if (xml.contains("<yinxiang-export") || xml.contains("encoding=\"base64:aes\"")) {
                    ImportPlan(ImportSourceKind.ENEX, input.targetFolder, rejectedReason = "印象笔记 .notes 含加密内容，请改选导出 .enex。")
                } else parseEnex(xml, input.enexPassphrase, input.targetFolder)
            }
            ImportSourceKind.SIYUAN -> parseSiYuan(unpacked, input.targetFolder)
            ImportSourceKind.FLOMO -> parseFlomo(unpacked, input.targetFolder)
            ImportSourceKind.WEREAD -> {
                val txt = data?.let { WebCharset.decode(it).first } ?: unpacked.firstOrNull()?.let { WebCharset.decode(it.data).first }.orEmpty()
                parseWeRead(txt, input.targetFolder)
            }
            ImportSourceKind.LOGSEQ -> parseLogseq(unpacked, input.targetFolder)
            ImportSourceKind.ROAM -> {
                val jsonBytes = unpacked.firstOrNull { it.path.lowercase(Locale.ROOT).endsWith(".json") }?.data ?: data ?: ByteArray(0)
                parseRoam(jsonBytes, input.targetFolder)
            }
            ImportSourceKind.FOLDER, ImportSourceKind.AUTO -> {
                if (unpacked.isEmpty() && data != null) {
                    val single = input.fileName.ifEmpty { "导入笔记.md" }
                    if (single.lowercase(Locale.ROOT).endsWith(".opml")) {
                        val opml = WebCharset.decode(data).first
                        if (opml.lowercase(Locale.ROOT).contains("xmlurl")) {
                            return ImportPlan(ImportSourceKind.FOLDER, input.targetFolder, detectedOpml = opml)
                        }
                    }
                    parseGenericEntries(listOf(ArchiveEntry(single, data)), input.targetFolder)
                } else parseGenericEntries(unpacked, input.targetFolder)
            }
        }
    }

    fun execute(
        plan: ImportPlan,
        sink: ImportSink,
        ledger: ImportLedger,
        isCancelled: () -> Boolean = { false },
    ): ImportOutcome {
        val outcome = ImportOutcome()
        if (plan.rejectedReason != null) {
            outcome.stoppedError = plan.rejectedReason
            return outcome
        }
        val baseFolder = plan.targetFolder.trim('/')
        fun fullPath(rel: String): String {
            val clean = rel.trim('/')
            return if (baseFolder.isEmpty()) clean else "$baseFolder/$clean"
        }

        val runtimeWarnings = plan.warnings.toMutableList()
        val seenKeys = plan.docs.map { ImportLedger.makeKey(plan.kind, it.sourceId) }.toSet()
        val disappeared = ledger.allEntries(plan.kind).count { it.key !in seenKeys }
        if (disappeared > 0) runtimeWarnings.add(ImportWarning("来源变更", "原来源里少了 $disappeared 篇，本地已保留未删"))

        for (att in plan.attachments) {
            if (isCancelled()) { outcome.wasCancelled = true; return outcome }
            val dest = fullPath(att.relativePath)
            val existing = sink.readExisting(dest)
            if (existing != null && Digest.version(existing) == att.contentHash) continue
            try {
                sink.write(att.data, dest, isUpdate = false)
                outcome.attachmentsWrittenCount++
                outcome.batchCreatedPaths.add(dest)
            } catch (e: Exception) {
                sink.deleteHalfWritten(dest)
                outcome.stoppedError = "${e.message}：停在附件 $dest，前面写好的已保留"
                return outcome
            }
        }

        val allocatedPaths = HashSet<String>()
        for (doc in plan.docs) {
            if (isCancelled()) { outcome.wasCancelled = true; break }
            val prev = ledger.lookup(plan.kind, doc.sourceId)
            val desiredPath = fullPath(doc.relativePath)

            if (prev != null) {
                if (prev.sourceHash == doc.sourceHash && sink.readExisting(prev.path) != null) {
                    outcome.skippedUnchangedCount++
                    allocatedPaths.add(prev.path.lowercase(Locale.ROOT))
                    continue
                }
                val curBytes = sink.readExisting(prev.path)
                if (curBytes != null) {
                    val curLocalHash = Digest.version(curBytes)
                    val outBytes = doc.markdown.toByteArray(StandardCharsets.UTF_8)
                    if (curLocalHash == prev.writtenHash) {
                        try {
                            sink.write(outBytes, prev.path, isUpdate = true)
                            if (isCancelled()) {
                                runCatching { sink.write(curBytes, prev.path, isUpdate = false) }
                                outcome.wasCancelled = true
                                break
                            }
                            ledger.record(plan.kind, doc.sourceId, prev.path, doc.sourceHash, Digest.version(outBytes))
                            outcome.updatedCount++
                            allocatedPaths.add(prev.path.lowercase(Locale.ROOT))
                            continue
                        } catch (e: Exception) {
                            outcome.stoppedError = "写入 ${prev.path} 时出错（${e.message}），前面写好的已保留"
                            break
                        }
                    } else {
                        val dir = prev.path.substringBeforeLast('/', "")
                        val stem = prev.path.substringAfterLast('/').substringBeforeLast('.')
                        val besideWanted = if (dir.isEmpty()) "$stem（重新导入）.md" else "$dir/$stem（重新导入）.md"
                        val beside = uniqueNonCollidingPath(besideWanted, sink, allocatedPaths)
                        try {
                            sink.write(outBytes, beside, isUpdate = false)
                            if (isCancelled()) {
                                sink.deleteHalfWritten(beside)
                                outcome.wasCancelled = true
                                break
                            }
                            ledger.record(plan.kind, doc.sourceId, beside, doc.sourceHash, Digest.version(outBytes))
                            outcome.conflictBesideCount++
                            outcome.batchCreatedPaths.add(beside)
                            runtimeWarnings.add(ImportWarning(doc.title, "来源与本地都改过，已另存为 $beside"))
                            continue
                        } catch (e: Exception) {
                            sink.deleteHalfWritten(beside)
                            outcome.stoppedError = "写入 $beside 时出错（${e.message}），前面写好的已保留"
                            break
                        }
                    }
                }
            }

            val finalPath = uniqueNonCollidingPath(desiredPath, sink, allocatedPaths)
            val outBytes = doc.markdown.toByteArray(StandardCharsets.UTF_8)
            try {
                sink.write(outBytes, finalPath, isUpdate = false)
                if (isCancelled()) {
                    sink.deleteHalfWritten(finalPath)
                    outcome.wasCancelled = true
                    break
                }
                ledger.record(plan.kind, doc.sourceId, finalPath, doc.sourceHash, Digest.version(outBytes))
                outcome.writtenCount++
                outcome.batchCreatedPaths.add(finalPath)
            } catch (e: Exception) {
                sink.deleteHalfWritten(finalPath)
                outcome.stoppedError = "磁盘满或写入失败（${e.message}），停在 $finalPath，前面写好的已保留"
                break
            }
        }

        if (runtimeWarnings.isNotEmpty() || outcome.conflictBesideCount > 0) {
            val reportDest = uniqueNonCollidingPath(fullPath("导入记录.md"), sink, allocatedPaths)
            val reportMd = buildReport(plan.kind, outcome, runtimeWarnings)
            runCatching {
                sink.write(reportMd.toByteArray(StandardCharsets.UTF_8), reportDest, isUpdate = false)
                outcome.reportPath = reportDest
                outcome.batchCreatedPaths.add(reportDest)
            }
        }
        ledger.save()
        return outcome
    }

    private fun uniqueNonCollidingPath(desired: String, sink: ImportSink, allocated: MutableSet<String>): String {
        val dir = if ('/' in desired) desired.substringBeforeLast('/') else ""
        val name = desired.substringAfterLast('/')
        val dot = name.lastIndexOf('.')
        val stem = if (dot >= 0) name.substring(0, dot) else name
        val ext = if (dot >= 0) name.substring(dot) else ""
        var candidate = desired
        var n = 2
        while (candidate.lowercase(Locale.ROOT) in allocated || sink.readExisting(candidate) != null) {
            val numbered = "$stem $n$ext"
            candidate = if (dir.isEmpty()) numbered else "$dir/$numbered"
            n++
        }
        allocated.add(candidate.lowercase(Locale.ROOT))
        return candidate
    }

    private fun buildReport(kind: ImportSourceKind, outcome: ImportOutcome, warnings: List<ImportWarning>): String {
        val sb = StringBuilder("# 导入记录\n\n")
        sb.append("- 来源类型：${kind.wire}\n")
        sb.append("- 新增文档：${outcome.writtenCount} 篇，更新：${outcome.updatedCount} 篇，未变跳过：${outcome.skippedUnchangedCount} 篇，双边改动另存：${outcome.conflictBesideCount} 篇，附件：${outcome.attachmentsWrittenCount} 个\n\n")
        sb.append("## 未能原样带入或需留意的项目\n\n")
        val grouped = LinkedHashMap<String, MutableList<String>>()
        for (w in warnings) {
            val list = grouped.getOrPut(w.docTitle) { ArrayList() }
            if (w.detail !in list) list.add(w.detail)
        }
        for ((title, details) in grouped) {
            sb.append("- [[${ImportNames.cleanSegment(title)}|$title]]：${details.joinToString("；")}\n")
        }
        return sb.toString()
    }

    private fun folderOf(path: String): String = if ('/' in path) path.substringBeforeLast('/') else ""
    private fun nameOf(path: String): String = path.substringAfterLast('/')
    private fun stemOf(path: String): String = nameOf(path).let { n -> if ('.' in n) n.substringBeforeLast('.') else n }
    private fun extOf(path: String): String = nameOf(path).let { n -> if ('.' in n) n.substringAfterLast('.') else "" }

    private fun resolveKind(requested: ImportSourceKind, fileName: String, rawData: ByteArray?, entries: List<ArchiveEntry>): ImportSourceKind {
        if (requested != ImportSourceKind.AUTO) return requested
        if (fileName.endsWith(".docx") || entries.any { it.path == "word/document.xml" }) return ImportSourceKind.DOCX
        if (fileName.endsWith(".bear2bk") || fileName.endsWith(".bearnote") || fileName.endsWith(".textpack") ||
            entries.any { it.path.lowercase(Locale.ROOT).contains(".textbundle/info.json") || it.path.equals("info.json", ignoreCase = true) }
        ) return ImportSourceKind.BEAR
        if (fileName.endsWith(".lakebook") || entries.any { it.path.endsWith("\$meta.json") }) return ImportSourceKind.LAKEBOOK
        if (fileName.endsWith(".enex") || fileName.endsWith(".notes")) return ImportSourceKind.ENEX
        if (fileName.endsWith(".sy.zip") || entries.any { it.path.lowercase(Locale.ROOT).endsWith(".sy") }) return ImportSourceKind.SIYUAN
        if (entries.any { it.path.startsWith("logseq/") || it.path.contains("___") }) return ImportSourceKind.LOGSEQ
        if (entries.any { it.path.startsWith(".obsidian/") || it.path.lowercase(Locale.ROOT).endsWith(".canvas") }) return ImportSourceKind.OBSIDIAN
        if (entries.any { it.path.startsWith("Export-") || notionUuidSplit(nameOf(it.path)) != null }) return ImportSourceKind.NOTION
        if (entries.any { it.path.lowercase(Locale.ROOT).contains("flomo") && it.path.lowercase(Locale.ROOT).endsWith(".html") }) return ImportSourceKind.FLOMO
        val sampleBytes = entries.firstOrNull()?.data ?: rawData
        if (sampleBytes != null && (fileName.endsWith(".json") || (entries.size == 1 && entries[0].path.lowercase(Locale.ROOT).endsWith(".json")))) {
            val head = String(sampleBytes, 0, min(sampleBytes.size, 512), StandardCharsets.UTF_8)
            if (head.contains("\"children\"") && (head.contains("\"uid\"") || head.contains("\"create-time\""))) return ImportSourceKind.ROAM
        }
        if (rawData != null) {
            val head = WebCharset.decode(rawData.copyOfRange(0, min(rawData.size, 1024))).first
            if (head.contains("<en-export")) return ImportSourceKind.ENEX
            if (head.contains("◆ ") && head.contains(">>")) return ImportSourceKind.WEREAD
        }
        return ImportSourceKind.FOLDER
    }

    // 1. 通用文件夹 / 飞书编码链接 / FreeMind .mm / HTML

    private fun parseGenericEntries(entries: List<ArchiveEntry>, targetFolder: String): ImportPlan {
        val docs = ArrayList<ImportDocDraft>()
        val attachments = ArrayList<ImportAttachmentDraft>()
        val warnings = ArrayList<ImportWarning>()
        val attachmentMap = HashMap<String, String>()
        val hashToAtt = HashMap<String, String>()
        val docExts = setOf("md", "markdown", "txt", "html", "htm", "mm", "opml")

        for (entry in entries) {
            val ext = extOf(entry.path).lowercase(Locale.ROOT)
            if (ext !in docExts) {
                val hash = Digest.version(entry.data)
                val parentParts = folderOf(entry.path).split('/').filter { it.isNotEmpty() }.let { parts ->
                    if (parts.lastOrNull()?.lowercase(Locale.ROOT) in setOf("attachments", "assets", "media", "files")) parts.dropLast(1) else parts
                }
                val parentDir = parentParts.joinToString("/")
                val attRel = hashToAtt.getOrPut(hash) {
                    val cleanName = ImportNames.cleanSegment(stemOf(entry.path)) + if (ext.isEmpty()) "" else ".$ext"
                    val rel = if (parentDir.isEmpty()) "附件/$cleanName" else "$parentDir/附件/$cleanName"
                    attachments.add(ImportAttachmentDraft(rel, entry.data))
                    rel
                }
                attachmentMap[entry.path] = attRel
            }
        }

        val feishuRx = Regex("""\]\((https?%3A%2F%2F[^)\s]+)""", RegexOption.IGNORE_CASE)
        for (entry in entries) {
            val ext = extOf(entry.path).lowercase(Locale.ROOT)
            if (ext !in setOf("md", "markdown", "txt", "html", "htm", "mm")) continue
            val rawText = WebCharset.decode(entry.data).first
            val folderParts = folderOf(entry.path).split('/').filter { it.isNotEmpty() }
            val title = stemOf(entry.path)
            val relPath = ImportNames.cleanRelativeDocPath(folderParts, title)

            var md = when (ext) {
                "html", "htm" -> {
                    val conv = HtmlPaste.convert(rawText)
                    if (conv.mergedCells > 0) warnings.add(ImportWarning(title, "表格含 ${conv.mergedCells} 处合并单元格，值已放左上格"))
                    conv.markdown
                }
                "mm" -> convertFreeMindXml(rawText, title)
                else -> feishuRx.replace(rawText) { m ->
                    "](" + runCatching { URLDecoder.decode(m.groupValues[1], StandardCharsets.UTF_8) }.getOrDefault(m.groupValues[1])
                }
            }
            val docFolder = folderOf(entry.path)
            for ((orig, newPath) in attachmentMap) {
                val relFromDoc = if (docFolder.isNotEmpty() && orig.startsWith("$docFolder/")) orig.removePrefix("$docFolder/") else orig
                val newRel = if (docFolder.isNotEmpty() && newPath.startsWith("$docFolder/")) newPath.removePrefix("$docFolder/") else newPath
                md = md.replace("]($relFromDoc)", "]($newRel)")
            }
            docs.add(ImportDocDraft(entry.path, Digest.version(entry.data), relPath, title, md, entry.modified))
        }
        return ImportPlan(ImportSourceKind.FOLDER, targetFolder, docs, attachments, warnings)
    }

    private fun convertFreeMindXml(xml: String, fallbackTitle: String): String {
        val lines = ArrayList<String>()
        var depth = 0
        var i = 0
        while (i < xml.length) {
            val lt = xml.indexOf('<', i)
            if (lt < 0) break
            val gt = xml.indexOf('>', lt + 1)
            if (gt < 0) break
            val tagBody = xml.substring(lt + 1, gt).trim()
            i = gt + 1
            if (tagBody.lowercase(Locale.ROOT).startsWith("/node")) {
                depth = max(0, depth - 1)
                continue
            }
            if (tagBody.lowercase(Locale.ROOT).startsWith("node")) {
                val selfClose = tagBody.endsWith("/")
                val text = decodeXmlEntities(extractXmlAttr(tagBody, "TEXT").orEmpty()).trim()
                if (text.isNotEmpty()) {
                    when (depth) {
                        0 -> { lines.add("# $text"); lines.add("") }
                        1 -> { lines.add("## $text"); lines.add("") }
                        else -> lines.add("  ".repeat(depth - 2) + "- $text")
                    }
                }
                if (!selfClose) depth++
            }
        }
        return if (lines.isEmpty()) "# $fallbackTitle\n" else lines.joinToString("\n").trim() + "\n"
    }

    // 2. Bear & TextBundle

    private fun parseBearAndTextBundle(entries: List<ArchiveEntry>, targetFolder: String, includeTrashed: Boolean): ImportPlan {
        val bundles = LinkedHashMap<String, MutableMap<String, ArchiveEntry>>()
        for (entry in entries) {
            val idx = entry.path.lowercase(Locale.ROOT).indexOf(".textbundle/")
            if (idx >= 0) {
                val prefix = entry.path.substring(0, idx)
                val inner = entry.path.substring(idx + ".textbundle/".length)
                bundles.getOrPut(prefix) { LinkedHashMap() }[inner] = entry
            } else if (!entry.path.endsWith("tags.json")) {
                bundles.getOrPut("笔记") { LinkedHashMap() }[entry.path] = entry
            }
        }
        val docs = ArrayList<ImportDocDraft>()
        val attachments = ArrayList<ImportAttachmentDraft>()
        val warnings = ArrayList<ImportWarning>()
        val hashToAtt = HashMap<String, String>()
        var trashedSkipped = 0

        for (bundleKey in bundles.keys.sorted()) {
            val files = bundles[bundleKey]!!
            val bundleTitle = nameOf(bundleKey)
            val infoJson = files["info.json"]?.let { Json.read(String(it.data, StandardCharsets.UTF_8)) as? Map<*, *> }
            val bearMeta = infoJson?.get("net.shinyfrog.bear") as? Map<*, *>
            fun flag(k: String): Boolean = when (val v = bearMeta?.get(k)) {
                is Boolean -> v
                is Number -> v.toInt() != 0
                else -> false
            }
            val uniqueId = (bearMeta?.get("uniqueIdentifier") as? String) ?: bundleKey
            val isPinned = flag("pinned")
            val isArchived = flag("archived")
            val isTrashed = flag("trashed")
            val isEncrypted = flag("encrypted")
            val created = bearMeta?.get("creationDate") as? String
            val updated = bearMeta?.get("modificationDate") as? String
            val bearTags = (bearMeta?.get("tags") as? List<*>)?.mapNotNull { it as? String }.orEmpty()

            if (isTrashed && !includeTrashed) { trashedSkipped++; continue }
            val textEntry = files.entries.firstOrNull { (k, _) -> k.lowercase(Locale.ROOT).startsWith("text.") && '/' !in k }?.value
            val rawBytes = textEntry?.data ?: ByteArray(0)
            if (isEncrypted && rawBytes.isEmpty()) {
                warnings.add(ImportWarning(bundleTitle, "在 Bear 中已加密（备份里正文为 0 字节），请先在 Bear 解锁后再备份导入"))
                continue
            }

            var md = WebCharset.decode(rawBytes).first
            val subFolders = if (isArchived) listOf("归档") else emptyList()
            val attFolderPrefix = if (isArchived) "归档/附件" else "附件"

            for ((innerPath, attEntry) in files) {
                if (!innerPath.lowercase(Locale.ROOT).startsWith("assets/")) continue
                val ext = extOf(innerPath)
                val fileName = ImportNames.cleanSegment(stemOf(innerPath)) + if (ext.isEmpty()) "" else ".$ext"
                val hash = Digest.version(attEntry.data)
                val savedRel = hashToAtt.getOrPut(hash) {
                    val rel = "$attFolderPrefix/$fileName"
                    attachments.add(ImportAttachmentDraft(rel, attEntry.data))
                    rel
                }
                val localRef = if (isArchived) "附件/${nameOf(savedRel)}" else savedRel
                val widthRx = Regex("""!\[([^\]]*)]\(""" + Regex.escape(innerPath) + """\)\s*<!--\s*\{\s*"width"\s*:\s*(\d+)[^}]*}\s*-->""")
                md = widthRx.replace(md) { m -> "![${m.groupValues[1]}|${m.groupValues[2]}]($localRef)" }
                md = md.replace("]($innerPath)", "]($localRef)")
            }

            md = Regex("""(?<!\S)#([^\s#][^#\n]*?\s+[^#\n]*?)#""").replace(md) { m ->
                "#" + m.groupValues[1].trim().split(Regex("\\s+")).joinToString("-")
            }
            md = Regex("""(?<!~)~([^~\n]+)~(?!~)""").replace(md, "<u>$1</u>")
            val fixedLines = ArrayList<String>()
            val srcLines = md.split('\n')
            for ((idx, line) in srcLines.withIndex()) {
                if (line.trim().startsWith("|") && idx > 0) {
                    val prev = srcLines[idx - 1].trim()
                    if (prev.isNotEmpty() && !prev.startsWith("|")) fixedLines.add("")
                }
                fixedLines.add(line)
            }
            md = attachFrontMatter(fixedLines.joinToString("\n"), isPinned, created, updated, bearTags)
            docs.add(ImportDocDraft(uniqueId, Digest.version(rawBytes), ImportNames.cleanRelativeDocPath(subFolders, bundleTitle), bundleTitle, md))
        }
        if (trashedSkipped > 0) warnings.add(ImportWarning("Bear 回收站", "已默认跳过回收站里的 $trashedSkipped 篇笔记"))
        return ImportPlan(ImportSourceKind.BEAR, targetFolder, docs, attachments, warnings)
    }

    // 3. Obsidian

    private fun parseObsidian(entries: List<ArchiveEntry>, targetFolder: String): ImportPlan {
        val docs = ArrayList<ImportDocDraft>()
        val attachments = ArrayList<ImportAttachmentDraft>()
        val warnings = ArrayList<ImportWarning>()

        for (entry in entries) {
            if (entry.path.startsWith(".obsidian/")) continue
            val ext = extOf(entry.path).lowercase(Locale.ROOT)
            val folderParts = folderOf(entry.path).split('/').filter { it.isNotEmpty() }
            val stem = stemOf(entry.path)
            when (ext) {
                "canvas" -> {
                    val md = convertJsonCanvas(WebCharset.decode(entry.data).first, stem)
                    warnings.add(ImportWarning(entry.path, "JSON Canvas 画布坐标无法保留，已转为分组小节与连线表"))
                    docs.add(ImportDocDraft(entry.path, Digest.version(entry.data), ImportNames.cleanRelativeDocPath(folderParts, stem), stem, md))
                }
                "md", "markdown" -> {
                    var md = WebCharset.decode(entry.data).first
                    if (md.lowercase(Locale.ROOT).contains("```dataview")) warnings.add(ImportWarning(stem, "包含 dataview 动态查询代码块（已保留原代码）"))
                    md = Regex("""\[\[([^\]|#]+)#(?:[^\]|#]+#)+([^\]|]+)(\|[^\]]+)?]]""").replace(md, "[[$1#$2$3]]")
                    val fnMatches = Regex("""\^\[([^\]]+)]""").findAll(md).toList()
                    if (fnMatches.isNotEmpty()) {
                        val defs = ArrayList<String>()
                        for ((idx, m) in fnMatches.withIndex().reversed()) {
                            val num = idx + 1
                            defs.add(0, "[^$num]: ${m.groupValues[1]}")
                            md = md.replaceRange(m.range, "[^$num]")
                        }
                        md = md.trim() + "\n\n" + defs.joinToString("\n") + "\n"
                    }
                    docs.add(ImportDocDraft(entry.path, Digest.version(entry.data), ImportNames.cleanRelativeDocPath(folderParts, stem), stem, md))
                }
                else -> attachments.add(ImportAttachmentDraft(entry.path, entry.data))
            }
        }
        return ImportPlan(ImportSourceKind.OBSIDIAN, targetFolder, docs, attachments, warnings)
    }

    private fun convertJsonCanvas(jsonText: String, title: String): String {
        val root = Json.read(jsonText) as? Map<*, *> ?: return "# $title\n"
        val nodes = (root["nodes"] as? List<*>)?.mapNotNull { it as? Map<*, *> }.orEmpty()
        val edges = (root["edges"] as? List<*>)?.mapNotNull { it as? Map<*, *> }.orEmpty()
        data class CNode(val id: String, val type: String, val label: String, val text: String, val file: String, val url: String, val x: Double, val y: Double, val w: Double, val h: Double)
        val parsed = nodes.map { d ->
            CNode(
                d["id"] as? String ?: "", d["type"] as? String ?: "text", d["label"] as? String ?: "",
                d["text"] as? String ?: "", d["file"] as? String ?: "", d["url"] as? String ?: "",
                (d["x"] as? Number)?.toDouble() ?: 0.0, (d["y"] as? Number)?.toDouble() ?: 0.0,
                (d["width"] as? Number)?.toDouble() ?: 0.0, (d["height"] as? Number)?.toDouble() ?: 0.0,
            )
        }
        val groups = parsed.filter { it.type == "group" }.sortedWith(compareBy({ it.y }, { it.x }))
        val items = parsed.filter { it.type != "group" }.sortedWith(compareBy({ it.y }, { it.x }))
        val idToDisplay = parsed.associate { n ->
            val disp = n.label.ifEmpty { n.file.ifEmpty { n.text.take(24).replace("\n", " ").ifEmpty { n.url } } }
            n.id to disp.ifEmpty { n.id }
        }
        fun renderItem(n: CNode) = when (n.type) { "file" -> "![[${n.file}]]"; "link" -> "<${n.url}>"; else -> n.text }

        val out = ArrayList<String>().apply { add("# $title"); add("") }
        val placed = HashSet<String>()
        for (g in groups) {
            out.add("## ${g.label.ifEmpty { "分组" }}"); out.add("")
            for (item in items) if (item.id !in placed && item.x >= g.x && item.x <= g.x + g.w && item.y >= g.y && item.y <= g.y + g.h) {
                placed.add(item.id); out.add(renderItem(item)); out.add("")
            }
        }
        for (item in items) if (item.id !in placed) { out.add(renderItem(item)); out.add("") }
        if (edges.isNotEmpty()) {
            out.add("| 从 | 到 | 说明 |"); out.add("| --- | --- | --- |")
            for (e in edges) {
                val fn = (idToDisplay[e["fromNode"] as? String ?: ""] ?: "").replace("|", "\\|")
                val tn = (idToDisplay[e["toNode"] as? String ?: ""] ?: "").replace("|", "\\|")
                val lb = (e["label"] as? String ?: "").replace("|", "\\|")
                out.add("| $fn | $tn | $lb |")
            }
            out.add("")
        }
        return out.joinToString("\n")
    }

    // 4. Word .docx

    private fun parseDocx(entries: List<ArchiveEntry>, fileName: String, targetFolder: String): ImportPlan {
        val map = entries.associate { it.path to it.data }
        var mainDocPath = "word/document.xml"
        map["_rels/.rels"]?.let { relsData ->
            val rels = parseRelsXml(WebCharset.decode(relsData).first)
            rels.values.firstOrNull { it.first.lowercase(Locale.ROOT).contains("officedocument") }?.let { mainDocPath = it.second.trim('/') }
        }
        val docXmlData = map[mainDocPath] ?: throw ImportTrouble.Corrupted("不是有效的 .docx 文档")
        val wordDir = folderOf(mainDocPath)
        val docRelsPath = if (wordDir.isEmpty()) "_rels/${nameOf(mainDocPath)}.rels" else "$wordDir/_rels/${nameOf(mainDocPath)}.rels"
        val docRels = map[docRelsPath]?.let { parseRelsXml(WebCharset.decode(it).first) }.orEmpty()

        fun resolvePart(relType: String, fallback: String): String? {
            val hit = docRels.values.firstOrNull { it.first.lowercase(Locale.ROOT).contains(relType) }?.second
            if (hit != null) return if (hit.startsWith("/")) hit.drop(1) else if (wordDir.isEmpty()) hit else "$wordDir/$hit"
            return fallback.takeIf { it in map }
        }

        val styles = resolvePart("styles", "word/styles.xml")?.let { map[it] }?.let { parseDocxStyles(WebCharset.decode(it).first) }.orEmpty()
        val numbering = resolvePart("numbering", "word/numbering.xml")?.let { map[it] }?.let { parseDocxNumbering(WebCharset.decode(it).first) } ?: DocxNumbering()
        val footnotes = resolvePart("footnotes", "word/footnotes.xml")?.let { map[it] }?.let { parseDocxFootnotes(WebCharset.decode(it).first) }.orEmpty()

        val attachments = ArrayList<ImportAttachmentDraft>()
        val rIdToAtt = HashMap<String, String>()
        val hashToAtt = HashMap<String, String>()
        for ((rId, pair) in docRels) if (pair.first.lowercase(Locale.ROOT).contains("/image")) {
            val mediaPath = if (pair.second.startsWith("/")) pair.second.drop(1) else if (wordDir.isEmpty()) pair.second else "$wordDir/${pair.second}"
            val imgData = map[mediaPath] ?: continue
            val saved = hashToAtt.getOrPut(Digest.version(imgData)) {
                val ext = extOf(mediaPath).ifEmpty { "png" }
                val rel = "附件/${ImportNames.cleanSegment(stemOf(mediaPath))}.$ext"
                attachments.add(ImportAttachmentDraft(rel, imgData))
                rel
            }
            rIdToAtt[rId] = saved
        }

        val docTitle = stemOf(fileName.ifEmpty { "导入文档.docx" })
        val warnings = ArrayList<ImportWarning>()
        val md = renderDocxBody(WebCharset.decode(docXmlData).first, styles, numbering, footnotes, rIdToAtt, docRels, docTitle, warnings)
        val draft = ImportDocDraft(fileName.ifEmpty { mainDocPath }, Digest.version(docXmlData), ImportNames.cleanRelativeDocPath(emptyList(), docTitle), docTitle, md)
        return ImportPlan(ImportSourceKind.DOCX, targetFolder, listOf(draft), attachments, warnings)
    }

    private fun parseRelsXml(xml: String): Map<String, Pair<String, String>> {
        val out = HashMap<String, Pair<String, String>>()
        fun walk(nodes: List<MiniDom.Node>) {
            for (n in nodes) if (n is MiniDom.Node.Elem) {
                val el = n.el
                if (el.tag.endsWith("relationship")) {
                    val id = el.attrs["id"]
                    val target = el.attrs["target"]
                    if (id != null && target != null) out[id] = (el.attrs["type"].orEmpty() to target)
                }
                walk(el.children)
            }
        }
        walk(MiniDom.parse(xml).children)
        return out
    }

    private fun parseDocxStyles(xml: String): Map<String, Int> {
        val rawLevels = HashMap<String, Int>()
        val basedOn = HashMap<String, String>()
        fun lvFromName(name: String): Int? {
            val low = name.trim().lowercase(Locale.ROOT)
            for (p in listOf("heading ", "heading", "标题 ", "标题")) {
                if (low.startsWith(p)) return low.removePrefix(p).trim().toIntOrNull()?.takeIf { it in 1..6 }
            }
            return null
        }
        fun walk(nodes: List<MiniDom.Node>) {
            for (n in nodes) if (n is MiniDom.Node.Elem) {
                val el = n.el
                if (el.tag == "w:style" || el.tag == "style") {
                    val sid = el.attrs["w:styleid"] ?: el.attrs["styleid"] ?: ""
                    if (sid.isNotEmpty()) {
                        for (c in el.children) if (c is MiniDom.Node.Elem) {
                            val sub = c.el
                            val v = sub.attrs["w:val"] ?: sub.attrs["val"] ?: ""
                            if (sub.tag.endsWith("name")) lvFromName(v)?.let { rawLevels[sid] = it }
                            else if (sub.tag.endsWith("basedon") && v.isNotEmpty()) basedOn[sid] = v
                            else if (sub.tag.endsWith("ppr")) {
                                for (pc in sub.children) if (pc is MiniDom.Node.Elem && pc.el.tag.endsWith("outlinelvl")) {
                                    val ol = (pc.el.attrs["w:val"] ?: pc.el.attrs["val"])?.toIntOrNull()
                                    if (ol != null && ol in 0..5 && sid !in rawLevels) rawLevels[sid] = ol + 1
                                }
                            }
                        }
                    }
                } else walk(el.children)
            }
        }
        walk(MiniDom.parse(xml).children)
        val resolved = HashMap(rawLevels)
        for (sid in basedOn.keys) if (sid !in resolved) {
            var cur: String? = sid; var hops = 0
            while (cur != null && hops++ < 8) {
                resolved[cur]?.let { resolved[sid] = it; return@let }
                if (sid in resolved) break
                cur = basedOn[cur]
            }
        }
        return resolved
    }

    private class DocxNumbering {
        data class LevelFmt(var start: Int = 1, var numFmt: String = "decimal", var lvlText: String = "%1.")
        val abstractLevels = HashMap<String, MutableMap<Int, LevelFmt>>()
        val numToAbstract = HashMap<String, String>()
    }

    private fun parseDocxNumbering(xml: String): DocxNumbering {
        val out = DocxNumbering()
        fun walk(nodes: List<MiniDom.Node>) {
            for (n in nodes) if (n is MiniDom.Node.Elem) {
                val el = n.el
                if (el.tag.endsWith("abstractnum")) {
                    val aid = el.attrs["w:abstractnumid"] ?: el.attrs["abstractnumid"] ?: ""
                    val lvls = HashMap<Int, DocxNumbering.LevelFmt>()
                    for (c in el.children) if (c is MiniDom.Node.Elem && c.el.tag.endsWith("lvl")) {
                        val ilvl = (c.el.attrs["w:ilvl"] ?: c.el.attrs["ilvl"])?.toIntOrNull() ?: 0
                        val fmt = DocxNumbering.LevelFmt()
                        for (sc in c.el.children) if (sc is MiniDom.Node.Elem) {
                            val v = sc.el.attrs["w:val"] ?: sc.el.attrs["val"] ?: ""
                            when {
                                sc.el.tag.endsWith("start") -> fmt.start = v.toIntOrNull() ?: 1
                                sc.el.tag.endsWith("numfmt") -> fmt.numFmt = v
                                sc.el.tag.endsWith("lvltext") -> fmt.lvlText = v
                            }
                        }
                        lvls[ilvl] = fmt
                    }
                    if (aid.isNotEmpty()) out.abstractLevels[aid] = lvls
                } else if (el.tag == "w:num" || el.tag == "num") {
                    val nid = el.attrs["w:numid"] ?: el.attrs["numid"] ?: ""
                    for (c in el.children) if (c is MiniDom.Node.Elem && c.el.tag.endsWith("abstractnumid")) {
                        val aid = c.el.attrs["w:val"] ?: c.el.attrs["val"] ?: ""
                        if (nid.isNotEmpty() && aid.isNotEmpty()) out.numToAbstract[nid] = aid
                    }
                } else walk(el.children)
            }
        }
        walk(MiniDom.parse(xml).children)
        return out
    }

    private fun parseDocxFootnotes(xml: String): Map<String, String> {
        val out = HashMap<String, String>()
        fun collectText(nodes: List<MiniDom.Node>): String = buildString {
            for (n in nodes) when (n) {
                is MiniDom.Node.Text -> append(n.text)
                is MiniDom.Node.Elem -> append(collectText(n.el.children))
            }
        }
        fun walk(nodes: List<MiniDom.Node>) {
            for (n in nodes) if (n is MiniDom.Node.Elem) {
                val el = n.el
                if (el.tag == "w:footnote" || el.tag == "footnote") {
                    val id = el.attrs["w:id"] ?: el.attrs["id"] ?: ""
                    if (id.isNotEmpty() && id != "0" && id != "-1") {
                        val txt = collectText(el.children).trim()
                        if (txt.isNotEmpty()) out[id] = txt
                    }
                } else walk(el.children)
            }
        }
        walk(MiniDom.parse(xml).children)
        return out
    }

    private fun findFirstTagSuffix(el: MiniDom.Element, suffix: String): MiniDom.Element? {
        for (c in el.children) if (c is MiniDom.Node.Elem) {
            if (c.el.tag == suffix || c.el.tag.endsWith(":$suffix")) return c.el
            findFirstTagSuffix(c.el, suffix)?.let { return it }
        }
        return null
    }

    private fun renderDocxBody(
        xml: String,
        styles: Map<String, Int>,
        numbering: DocxNumbering,
        footnotes: Map<String, String>,
        rIdImages: Map<String, String>,
        rels: Map<String, Pair<String, String>>,
        docTitle: String,
        warnings: MutableList<ImportWarning>,
    ): String {
        val bodyEl = findFirstTagSuffix(MiniDom.parse(xml), "body") ?: return ""
        data class ParsedPara(val explicitHeading: Int?, val maxFontHalfPt: Int, val text: String, val isTable: Boolean)
        val rawItems = ArrayList<ParsedPara>()
        val usedFootnotes = ArrayList<String>()
        val counters = HashMap<String, Int>()

        fun renderPara(pEl: MiniDom.Element): ParsedPara {
            var headingLv: Int? = null
            var numId: String? = null
            var ilvl = 0
            var checkbox: Boolean? = null
            for (c in pEl.children) if (c is MiniDom.Node.Elem && c.el.tag.endsWith("ppr")) {
                for (ps in c.el.children) if (ps is MiniDom.Node.Elem) {
                    val v = ps.el.attrs["w:val"] ?: ps.el.attrs["val"] ?: ""
                    if (ps.el.tag.endsWith("pstyle")) styles[v]?.let { headingLv = it }
                    else if (ps.el.tag.endsWith("outlinelvl")) v.toIntOrNull()?.takeIf { it in 0..5 }?.let { if (headingLv == null) headingLv = it + 1 }
                    else if (ps.el.tag.endsWith("numpr")) {
                        for (nc in ps.el.children) if (nc is MiniDom.Node.Elem) {
                            val nv = nc.el.attrs["w:val"] ?: nc.el.attrs["val"] ?: ""
                            if (nc.el.tag.endsWith("ilvl")) ilvl = nv.toIntOrNull() ?: 0
                            else if (nc.el.tag.endsWith("numid")) numId = nv
                        }
                    }
                }
            }
            data class SRun(var text: String, val b: Boolean = false, val i: Boolean = false, val s: Boolean = false, val h: Boolean = false, val raw: Boolean = false, val sz: Int = 0)
            val runs = ArrayList<SRun>()
            var maxSz = 0
            fun fmtRuns(list: List<SRun>): String = buildString {
                for (r in list) {
                    if (r.raw) { append(r.text); continue }
                    var t = r.text
                    if (t == "☐" || t == "□") { if (checkbox == null) checkbox = false; continue }
                    if (t == "☑" || t == "☒") { if (checkbox == null) checkbox = true; continue }
                    if (r.h) t = "==$t=="
                    if (r.s) t = "~~$t~~"
                    if (r.i) t = "*$t*"
                    if (r.b) t = "**$t**"
                    append(t)
                }
            }
            fun collect(nodes: List<MiniDom.Node>) {
                for (node in nodes) if (node is MiniDom.Node.Elem) {
                    val el = node.el
                    when {
                        el.tag.endsWith("sdt") -> {
                            if (findFirstTagSuffix(el, "checkbox") != null) {
                                val ce = findFirstTagSuffix(el, "checked")
                                val v = ce?.attrs?.get("w:val") ?: ce?.attrs?.get("w14:val") ?: ce?.attrs?.get("val") ?: "0"
                                checkbox = v == "1" || v.equals("true", ignoreCase = true)
                            }
                            findFirstTagSuffix(el, "sdtcontent")?.let { collect(it.children) }
                        }
                        el.tag.endsWith("hyperlink") -> {
                            val rid = el.attrs["r:id"] ?: el.attrs["id"] ?: ""
                            val href = rels[rid]?.second
                            val before = runs.size
                            collect(el.children)
                            val sub = runs.subList(before, runs.size).toList()
                            while (runs.size > before) runs.removeAt(runs.lastIndex)
                            val lb = fmtRuns(sub)
                            if (!href.isNullOrEmpty()) runs.add(SRun("[$lb]($href)", raw = true))
                            else if (lb.isNotEmpty()) runs.add(SRun(lb, raw = true))
                        }
                        el.tag.endsWith("omathpara") -> {
                            val tex = convertOmmlToTex(el).trim()
                            if (tex.isNotEmpty()) runs.add(SRun("$$$tex$$", raw = true))
                        }
                        el.tag.endsWith("omath") -> {
                            val tex = convertOmmlToTex(el).trim()
                            if (tex.isNotEmpty()) runs.add(SRun("$$tex$", raw = true))
                        }
                        el.tag.endsWith("footnotereference") -> {
                            val fid = el.attrs["w:id"] ?: el.attrs["id"] ?: ""
                            if (fid.isNotEmpty() && fid != "0" && fid != "-1") {
                                if (fid !in usedFootnotes) usedFootnotes.add(fid)
                                runs.add(SRun("[^$fid]", raw = true))
                            }
                        }
                        el.tag == "r" || el.tag.endsWith(":r") -> {
                            var (b, itl, st, hl) = listOf(false, false, false, false)
                            var sz = 0
                            val rt = StringBuilder()
                            for (rc in el.children) if (rc is MiniDom.Node.Elem) {
                                val sub = rc.el
                                when {
                                    sub.tag.endsWith("rpr") -> for (rp in sub.children) if (rp is MiniDom.Node.Elem) {
                                        val v = (rp.el.attrs["w:val"] ?: rp.el.attrs["val"]).orEmpty().lowercase(Locale.ROOT)
                                        when {
                                            (rp.el.tag == "w:b" || rp.el.tag == "b") && v != "0" && v != "false" -> b = true
                                            (rp.el.tag == "w:i" || rp.el.tag == "i") && v != "0" && v != "false" -> itl = true
                                            rp.el.tag.endsWith("strike") && v != "0" && v != "false" -> st = true
                                            rp.el.tag.endsWith("highlight") && v.isNotEmpty() && v != "none" -> hl = true
                                            rp.el.tag.endsWith("shd") -> {
                                                val fill = (rp.el.attrs["w:fill"] ?: rp.el.attrs["fill"]).orEmpty().lowercase(Locale.ROOT)
                                                if (fill.isNotEmpty() && fill !in setOf("auto", "ffffff", "none")) hl = true
                                            }
                                            rp.el.tag == "w:sz" || rp.el.tag == "sz" -> sz = max(sz, v.toIntOrNull() ?: 0)
                                        }
                                    }
                                    sub.tag == "w:t" || sub.tag == "t" -> for (tn in sub.children) if (tn is MiniDom.Node.Text) rt.append(tn.text)
                                    sub.tag.endsWith("tab") -> rt.append('\t')
                                    sub.tag.endsWith("br") -> rt.append('\n')
                                    sub.tag.endsWith("footnotereference") -> {
                                        val fid = sub.attrs["w:id"] ?: sub.attrs["id"] ?: ""
                                        if (fid.isNotEmpty() && fid != "0" && fid != "-1") {
                                            if (fid !in usedFootnotes) usedFootnotes.add(fid)
                                            if (rt.isNotEmpty()) { runs.add(SRun(rt.toString(), b, itl, st, hl, false, sz)); rt.clear() }
                                            runs.add(SRun("[^$fid]", raw = true))
                                        }
                                    }
                                    sub.tag.endsWith("drawing") || sub.tag.endsWith("pict") -> {
                                        val blip = findFirstTagSuffix(sub, "blip")
                                        val embed = blip?.attrs?.get("r:embed") ?: blip?.attrs?.get("embed")
                                        val imgPath = embed?.let { rIdImages[it] }
                                        if (imgPath != null) {
                                            if (rt.isNotEmpty()) { runs.add(SRun(rt.toString(), b, itl, st, hl, false, sz)); rt.clear() }
                                            runs.add(SRun("![]($imgPath)", raw = true))
                                        }
                                    }
                                }
                            }
                            maxSz = max(maxSz, sz)
                            if (rt.isNotEmpty()) {
                                val last = runs.lastOrNull()
                                if (last != null && !last.raw && last.b == b && last.i == itl && last.s == st && last.h == hl) {
                                    last.text += rt.toString()
                                } else runs.add(SRun(rt.toString(), b, itl, st, hl, false, sz))
                            }
                        }
                    }
                }
            }
            collect(pEl.children)
            var text = fmtRuns(runs).trim()
            if (text.isEmpty()) return ParsedPara(headingLv, maxSz, "", false)
            val indent = "  ".repeat(ilvl.coerceIn(0, 8))
            if (checkbox != null) {
                text = "$indent- [${if (checkbox == true) "x" else " "}] $text"
            } else if (numId != null && numId != "0" && headingLv == null) {
                val aid = numbering.numToAbstract[numId]
                val fmt = aid?.let { numbering.abstractLevels[it]?.get(ilvl) }
                if (fmt != null) {
                    val key = "$numId:$ilvl"
                    val seq = (counters[key] ?: (fmt.start - 1)) + 1
                    counters[key] = seq
                    text = when {
                        fmt.numFmt == "bullet" -> "$indent- $text"
                        fmt.numFmt.lowercase(Locale.ROOT).contains("chinese") -> {
                            val cn = chineseNumeral(seq)
                            "$indent${fmt.lvlText.replace("%${ilvl + 1}", cn).replace("%1", cn)}$text"
                        }
                        else -> "$indent$seq. $text"
                    }
                } else text = "$indent- $text"
            }
            return ParsedPara(headingLv, maxSz, text, false)
        }

        for (child in bodyEl.children) if (child is MiniDom.Node.Elem) {
            val el = child.el
            if (el.tag == "p" || el.tag.endsWith(":p")) {
                val p = renderPara(el)
                if (p.text.isNotEmpty()) rawItems.add(p)
            } else if (el.tag == "tbl" || el.tag.endsWith(":tbl")) {
                val grid = ArrayList<List<String>>()
                var merged = 0
                var maxCols = 0
                for (trN in el.children) if (trN is MiniDom.Node.Elem && (trN.el.tag == "tr" || trN.el.tag.endsWith(":tr"))) {
                    val rowVals = ArrayList<String>()
                    for (tcN in trN.el.children) if (tcN is MiniDom.Node.Elem && (tcN.el.tag == "tc" || tcN.el.tag.endsWith(":tc"))) {
                        var span = 1
                        var vCont = false
                        findFirstTagSuffix(tcN.el, "tcpr")?.let { tcPr ->
                            findFirstTagSuffix(tcPr, "gridspan")?.let { gs -> span = max(1, (gs.attrs["w:val"] ?: gs.attrs["val"])?.toIntOrNull() ?: 1) }
                            findFirstTagSuffix(tcPr, "vmerge")?.let { vm -> if ((vm.attrs["w:val"] ?: vm.attrs["val"]).orEmpty().lowercase(Locale.ROOT) != "restart") vCont = true }
                        }
                        if (span > 1 || vCont) merged++
                        val paras = tcN.el.children.mapNotNull { pn ->
                            if (pn is MiniDom.Node.Elem && (pn.el.tag == "p" || pn.el.tag.endsWith(":p"))) renderPara(pn.el).text.takeIf { it.isNotEmpty() } else null
                        }
                        rowVals.add(if (vCont) "" else paras.joinToString(" ").replace("|", "\\|"))
                        repeat(span - 1) { rowVals.add("") }
                    }
                    maxCols = max(maxCols, rowVals.size)
                    if (rowVals.isNotEmpty()) grid.add(rowVals)
                }
                if (merged > 0) warnings.add(ImportWarning(docTitle, "Word 表格含 $merged 处合并单元格，值已放左上格"))
                if (maxCols > 0 && grid.isNotEmpty()) {
                    fun fmtRow(r: List<String>) = "|" + (0 until maxCols).joinToString("|") { " ${r.getOrElse(it) { "" }} " } + "|"
                    val sep = "|" + List(maxCols) { " --- " }.joinToString("|") + "|"
                    val tblMd = (listOf(fmtRow(grid[0]), sep) + grid.drop(1).map(::fmtRow)).joinToString("\n")
                    rawItems.add(ParsedPara(null, 0, tblMd, true))
                }
            }
        }

        val inferredSizes = HashMap<Int, Int>()
        if (rawItems.none { it.explicitHeading != null }) {
            val large = rawItems.filter { !it.isTable && it.maxFontHalfPt >= 28 && it.text.length <= 80 }.map { it.maxFontHalfPt }.distinct().sortedDescending()
            for ((idx, sz) in large.take(4).withIndex()) if (sz > 26) inferredSizes[sz] = idx + 1
        }
        val blocks = ArrayList<String>()
        for (item in rawItems) {
            if (item.isTable) { blocks.add(item.text); continue }
            val lv = item.explicitHeading ?: inferredSizes[item.maxFontHalfPt]
            if (lv != null) blocks.add("#".repeat(lv.coerceIn(1, 6)) + " " + item.text.replace("**", "").trim())
            else blocks.add(item.text)
        }
        for (fid in usedFootnotes) footnotes[fid]?.let { blocks.add("[^$fid]: $it") }
        return if (blocks.isEmpty()) "" else blocks.joinToString("\n\n") + "\n"
    }

    private fun chineseNumeral(n: Int): String {
        val digits = listOf("零", "一", "二", "三", "四", "五", "六", "七", "八", "九")
        return when {
            n <= 0 -> "零"
            n < 10 -> digits[n]
            n == 10 -> "十"
            n < 20 -> "十${digits[n % 10]}"
            n < 100 -> "${digits[n / 10]}十" + if (n % 10 == 0) "" else digits[n % 10]
            else -> "$n"
        }
    }

    private fun convertOmmlToTex(el: MiniDom.Element): String {
        val local = el.tag.substringAfterLast(':')
        fun child(name: String): MiniDom.Element? = el.children.firstNotNullOfOrNull {
            if (it is MiniDom.Node.Elem && it.el.tag.substringAfterLast(':') == name) it.el else null
        }
        fun renderChildren(t: MiniDom.Element): String = buildString {
            for (c in t.children) when (c) {
                is MiniDom.Node.Text -> append(c.text)
                is MiniDom.Node.Elem -> append(convertOmmlToTex(c.el))
            }
        }
        return when (local) {
            "t" -> el.children.filterIsInstance<MiniDom.Node.Text>().joinToString("") { it.text }
            "f" -> "\\frac{${child("num")?.let(::renderChildren).orEmpty()}}{${child("den")?.let(::renderChildren).orEmpty()}}"
            "rad" -> {
                val deg = child("deg")?.let(::renderChildren)?.trim().orEmpty()
                val base = child("e")?.let(::renderChildren).orEmpty()
                if (deg.isEmpty()) "\\sqrt{$base}" else "\\sqrt[$deg]{$base}"
            }
            "ssup" -> "{${child("e")?.let(::renderChildren).orEmpty()}}^{${child("sup")?.let(::renderChildren).orEmpty()}}"
            "ssub" -> "{${child("e")?.let(::renderChildren).orEmpty()}}_{${child("sub")?.let(::renderChildren).orEmpty()}}"
            "ssubsup" -> "{${child("e")?.let(::renderChildren).orEmpty()}}_{${child("sub")?.let(::renderChildren).orEmpty()}}^{${child("sup")?.let(::renderChildren).orEmpty()}}"
            "fpr", "rpr", "ctrlpr", "narypr", "radpr", "dpr", "mpr", "eqarrpr" -> ""
            else -> renderChildren(el)
        }
    }

    // 5. 语雀 .lakebook

    private fun parseLakebook(entries: List<ArchiveEntry>, targetFolder: String): ImportPlan {
        val tocParents = HashMap<String, String>()
        val uuidTitle = HashMap<String, String>()
        val slugToFolders = HashMap<String, List<String>>()

        entries.firstOrNull { it.path.endsWith("\$meta.json") }?.let { metaEntry ->
            val outer = Json.read(String(metaEntry.data, StandardCharsets.UTF_8)) as? Map<*, *>
            val metaObj = (outer?.get("meta") as? String)?.let { Json.read(it) as? Map<*, *> } ?: (outer?.get("meta") as? Map<*, *>)
            val tocYml = ((metaObj?.get("book") as? Map<*, *>)?.get("tocYml") as? String).orEmpty()
            var cur = HashMap<String, String>()
            val items = ArrayList<Map<String, String>>()
            for (rawLine in tocYml.split('\n')) {
                val tr = rawLine.trim()
                if (tr.startsWith("- ")) {
                    if (cur.isNotEmpty()) items.add(HashMap(cur))
                    cur = HashMap()
                    val kv = tr.drop(2).split(':', limit = 2)
                    if (kv.size == 2) cur[kv[0].trim()] = kv[1].trim().trim('"', '\'')
                } else if (':' in tr) {
                    val kv = tr.split(':', limit = 2)
                    cur[kv[0].trim()] = kv[1].trim().trim('"', '\'')
                }
            }
            if (cur.isNotEmpty()) items.add(cur)
            for (it in items) {
                val u = it["uuid"].orEmpty()
                uuidTitle[u] = it["title"].orEmpty()
                val p = it["parent_uuid"].orEmpty()
                if (p.isNotEmpty()) tocParents[u] = p
            }
            for (it in items) {
                val url = it["url"].orEmpty()
                if (url.isEmpty()) continue
                val chain = ArrayList<String>()
                var p = tocParents[it["uuid"].orEmpty()]
                var g = 0
                while (!p.isNullOrEmpty() && g++ < 16) {
                    uuidTitle[p]?.takeIf { it.isNotEmpty() }?.let { chain.add(0, it) }
                    p = tocParents[p]
                }
                slugToFolders[url] = chain
            }
        }

        data class RawDoc(val slug: String, val title: String, val created: String?, val updated: String?, val asl: String, val hash: String)
        val rawDocs = ArrayList<RawDoc>()
        val slugToTitle = HashMap<String, String>()
        for (entry in entries) {
            if (!entry.path.lowercase(Locale.ROOT).endsWith(".json") || entry.path.endsWith("\$meta.json")) continue
            val root = Json.read(String(entry.data, StandardCharsets.UTF_8)) as? Map<*, *> ?: continue
            val doc = (root["doc"] as? Map<*, *>) ?: root
            val slug = (doc["slug"] as? String) ?: stemOf(entry.path)
            val title = (doc["title"] as? String)?.trim() ?: slug
            val bodyAsl = (doc["body_asl"] as? String) ?: (doc["body_draft_asl"] as? String) ?: (doc["body"] as? String) ?: ""
            slugToTitle[slug] = title
            rawDocs.add(RawDoc(slug, title, doc["created_at"] as? String, doc["updated_at"] as? String, bodyAsl, Digest.version(entry.data)))
        }

        val cardRx = Regex("""<card\b([^>]*?)(?:></card>|/>)""", RegexOption.IGNORE_CASE)
        val yuqueLinkRx = Regex("""\[([^\]]+)]\(https?://(?:www\.)?yuque\.com/[^)\s]+/([A-Za-z0-9._-]+)\)""")
        val docs = ArrayList<ImportDocDraft>()
        val warnings = ArrayList<ImportWarning>()

        for (item in rawDocs) {
            var src = item.asl.replace(Regex("<!doctype lake>", RegexOption.IGNORE_CASE), "")
            src = cardRx.replace(src) { m ->
                val attrStr = m.groupValues[1]
                val name = extractXmlAttr(attrStr, "name").orEmpty().lowercase(Locale.ROOT)
                val rawVal = extractXmlAttr(attrStr, "value").orEmpty()
                val jsonStr = if (rawVal.startsWith("data:")) runCatching { URLDecoder.decode(rawVal.drop(5), StandardCharsets.UTF_8) }.getOrDefault("") else ""
                val dict = (Json.read(jsonStr) as? Map<*, *>).orEmpty()
                when (name) {
                    "checkbox" -> "<input type=\"checkbox\"${if (dict["checked"] == true) " checked" else ""}> "
                    "math" -> "<span data-latex=\"${(dict["code"] as? String).orEmpty().webSafe}\"></span>"
                    "codeblock" -> "<pre data-lang=\"${(dict["mode"] as? String).orEmpty().webSafe}\"><code>${(dict["code"] as? String).orEmpty().webSafe}</code></pre>"
                    "hr" -> "<hr>"
                    else -> ""
                }
            }
            var md = HtmlPaste.convert(src).markdown
            md = yuqueLinkRx.replace(md) { m ->
                val label = m.groupValues[1]
                val slug = m.groupValues[2]
                val targetTitle = slugToTitle[slug]
                if (targetTitle != null) {
                    val cleanT = ImportNames.cleanSegment(targetTitle)
                    if (cleanT == label) "[[$cleanT]]" else "[[$cleanT|$label]]"
                } else m.value
            }
            md = attachFrontMatter(md, false, item.created, item.updated, emptyList())
            docs.add(ImportDocDraft(item.slug, item.hash, ImportNames.cleanRelativeDocPath(slugToFolders[item.slug].orEmpty(), item.title), item.title, md))
        }
        return ImportPlan(ImportSourceKind.LAKEBOOK, targetFolder, docs, emptyList(), warnings)
    }

    // 6. Notion

    private val notionUuidRx = Regex("""^(.*?)\s*([0-9a-fA-F]{32})(?:_all)?(?:\.([A-Za-z0-9]+))?$""")

    private fun notionUuidSplit(name: String): Triple<String, String, String>? {
        val m = notionUuidRx.matchEntire(name) ?: return null
        return Triple(m.groupValues[1].trim(), m.groupValues[2].lowercase(Locale.ROOT), m.groupValues[3])
    }

    private fun parseNotion(outerEntries: List<ArchiveEntry>, targetFolder: String): ImportPlan {
        val allEntries = ArrayList<ArchiveEntry>()
        for (e in outerEntries) {
            if ('/' !in e.path && e.path.startsWith("Export-") && e.path.lowercase(Locale.ROOT).endsWith(".zip") && SafeZip.isZip(e.data)) {
                allEntries.addAll(SafeZip.read(e.data))
            } else allEntries.add(e)
        }
        val rootRx = Regex("""^Export-[0-9a-fA-F-]{32,36}/""")
        val stripped = allEntries.map { e -> e.copy(path = rootRx.replace(e.path, "")) }.filter { it.path.isNotEmpty() && it.path != "index.html" }

        val uuidToTrueTitle = HashMap<String, String>()
        val uuidHasHtml = HashSet<String>()
        for (entry in stripped) {
            val fn = nameOf(entry.path)
            val ext = extOf(fn).lowercase(Locale.ROOT)
            if (ext !in setOf("html", "htm", "md", "markdown")) continue
            val split = notionUuidSplit(fn) ?: continue
            val isHtml = ext == "html" || ext == "htm"
            if (!isHtml && split.second in uuidHasHtml) continue
            if (isHtml) uuidHasHtml.add(split.second)
            val text = WebCharset.decode(entry.data).first
            extractNotionTrueTitle(text, isHtml)?.takeIf { it.isNotEmpty() }?.let { uuidToTrueTitle[split.second] = it }
        }

        data class NPage(val uuid: String, val cleanFolders: List<String>, val title: String, val cleanRel: String, val entry: ArchiveEntry, val isHtml: Boolean)
        val pagesByUuid = LinkedHashMap<String, NPage>()
        val dbProps = HashMap<String, Map<String, Map<String, String>>>()
        val dbFolders = ArrayList<Triple<List<String>, String, String>>()
        val rawAtts = ArrayList<Triple<List<String>, String, ArchiveEntry>>()

        for (entry in stripped) {
            val segs = entry.path.split('/')
            val fn = segs.last()
            val folderClean = segs.dropLast(1).map { seg ->
                val sp = notionUuidSplit(seg)
                if (sp != null) ImportNames.cleanSegment(uuidToTrueTitle[sp.second] ?: sp.first.ifEmpty { "未命名" })
                else ImportNames.cleanSegment(seg)
            }
            val ext = extOf(fn).lowercase(Locale.ROOT)
            if (ext == "csv") {
                val sp = notionUuidSplit(fn)
                if (sp != null) {
                    val isAll = fn.lowercase(Locale.ROOT).endsWith("_all.csv")
                    val dbTitle = ImportNames.cleanSegment(sp.first.ifEmpty { "数据库" })
                    val dbKey = (folderClean + dbTitle).joinToString("/")
                    if (isAll || dbKey !in dbProps) dbProps[dbKey] = parseNotionCsv(WebCharset.decode(entry.data).first)
                    if (dbFolders.none { it.third == sp.second }) dbFolders.add(Triple(folderClean, dbTitle, sp.second))
                }
                continue
            }
            if (ext in setOf("html", "htm", "md", "markdown")) {
                val sp = notionUuidSplit(fn)
                val uuid = sp?.second ?: entry.path
                val isHtml = ext == "html" || ext == "htm"
                if (pagesByUuid[uuid]?.isHtml == true && !isHtml) continue
                val text = WebCharset.decode(entry.data).first
                val title = (extractNotionTrueTitle(text, isHtml) ?: sp?.first ?: stemOf(fn)).ifEmpty { "未命名" }
                pagesByUuid[uuid] = NPage(uuid, folderClean, title, ImportNames.cleanRelativeDocPath(folderClean, title), entry, isHtml)
            } else rawAtts.add(Triple(folderClean, entry.path, entry))
        }

        val attachments = ArrayList<ImportAttachmentDraft>()
        val origAttToClean = HashMap<String, String>()
        val hashToAtt = HashMap<String, String>()
        for ((cleanFolders, origPath, attEntry) in rawAtts) {
            val rawFn = nameOf(origPath)
            val ext = extOf(rawFn)
            val stem = notionUuidSplit(rawFn)?.first ?: stemOf(rawFn)
            val cleanName = ImportNames.cleanSegment(stem) + if (ext.isEmpty()) "" else ".$ext"
            val pfx = if (cleanFolders.isEmpty()) "附件" else "${cleanFolders.joinToString("/")}/附件"
            val dest = hashToAtt.getOrPut(Digest.version(attEntry.data)) {
                val rel = "$pfx/$cleanName"
                attachments.add(ImportAttachmentDraft(rel, attEntry.data))
                rel
            }
            origAttToClean[origPath] = dest
            runCatching { URLDecoder.decode(origPath, StandardCharsets.UTF_8) }.getOrNull()?.let { origAttToClean[it] = dest }
        }

        val docs = ArrayList<ImportDocDraft>()
        val warnings = ArrayList<ImportWarning>()
        for ((folders, dbName, uuid) in dbFolders) if (uuid !in pagesByUuid) {
            val dbPath = (folders + dbName).joinToString("/")
            docs.add(ImportDocDraft("notion-db-$uuid", Digest.version(dbPath.toByteArray()), ImportNames.cleanRelativeDocPath(folders, dbName), dbName, "# $dbName\n\n```查询\n来自 $dbPath\n```\n"))
        }

        val linkRx = Regex("""(!?)\[([^\]]*)]\(([^)\s]+)\)""")
        for (uuid in pagesByUuid.keys.sorted()) {
            val page = pagesByUuid[uuid]!!
            val rawText = WebCharset.decode(page.entry.data).first
            var md = if (page.isHtml) {
                val aStart = rawText.lowercase(Locale.ROOT).indexOf("<article")
                val aEnd = if (aStart >= 0) rawText.lowercase(Locale.ROOT).indexOf("</article>", aStart) else -1
                val slice = if (aStart >= 0 && aEnd >= 0) rawText.substring(aStart, aEnd + "</article>".length) else rawText
                HtmlPaste.convert(slice).markdown
            } else rawText

            val curOrigFolder = folderOf(page.entry.path)
            val curCleanFolder = page.cleanFolders.joinToString("/")
            md = linkRx.replace(md) { m ->
                val isImg = m.groupValues[1].isNotEmpty()
                val label = m.groupValues[2]
                val rawHref = m.groupValues[3]
                if ("://" in rawHref || rawHref.startsWith("#") || rawHref.startsWith("mailto:")) return@replace m.value
                val dec1 = runCatching { URLDecoder.decode(rawHref, StandardCharsets.UTF_8) }.getOrDefault(rawHref)
                val dec2 = runCatching { URLDecoder.decode(dec1, StandardCharsets.UTF_8) }.getOrDefault(dec1)
                val filePart = nameOf(dec2.substringBefore('#'))
                val sp = notionUuidSplit(filePart)
                if (!isImg && sp != null) {
                    val targetDoc = pagesByUuid[sp.second]?.cleanRel
                    if (targetDoc != null) {
                        val targetStem = stemOf(targetDoc)
                        val noExt = targetDoc.removeSuffix(".md")
                        return@replace if (label.isEmpty() || label == targetStem) "[[$noExt]]" else "[[$noExt|$label]]"
                    }
                }
                for (cand in listOf(dec1, dec2, rawHref)) {
                    val joined = if (curOrigFolder.isEmpty()) cand else "$curOrigFolder/$cand"
                    val cleanAtt = origAttToClean[joined] ?: origAttToClean[cand]
                    if (cleanAtt != null) {
                        val rel = relativePathBetween(curCleanFolder, cleanAtt)
                        return@replace "${if (isImg) "!" else ""}[$label]($rel)"
                    }
                }
                m.value
            }

            val parentDbKey = page.cleanFolders.joinToString("/")
            dbProps[parentDbKey]?.get(page.title)?.takeIf { it.isNotEmpty() }?.let { props ->
                md = prependCustomYamlFields(md, props)
            }
            docs.add(ImportDocDraft(uuid, Digest.version(page.entry.data), page.cleanRel, page.title, md))
        }
        return ImportPlan(ImportSourceKind.NOTION, targetFolder, docs, attachments, warnings)
    }

    private fun extractNotionTrueTitle(text: String, isHtml: Boolean): String? {
        if (isHtml) {
            val m = Regex("""<title>([\s\S]*?)</title>""", RegexOption.IGNORE_CASE).find(text)
            if (m != null) return decodeXmlEntities(m.groupValues[1]).trim().takeIf { it.isNotEmpty() }
        } else {
            for (line in text.split('\n').take(5)) {
                val tr = line.trim()
                if (tr.startsWith("# ")) return tr.drop(2).trim().takeIf { it.isNotEmpty() }
            }
        }
        return null
    }

    private fun parseNotionCsv(csv: String): Map<String, Map<String, String>> {
        val normalized = csv.removePrefix("\uFEFF").replace("\r\n", "\n").replace("\r", "\n")
        val rows = ArrayList<List<String>>()
        var row = ArrayList<String>()
        val cell = StringBuilder()
        var inQuotes = false
        var i = 0
        while (i < normalized.length) {
            val c = normalized[i]
            if (inQuotes) {
                if (c == '"') {
                    if (i + 1 < normalized.length && normalized[i + 1] == '"') { cell.append('"'); i += 2; continue }
                    inQuotes = false
                } else cell.append(c)
            } else {
                when (c) {
                    '"' -> inQuotes = true
                    ',' -> { row.add(cell.toString()); cell.clear() }
                    '\n' -> { row.add(cell.toString()); rows.add(row); row = ArrayList(); cell.clear() }
                    else -> cell.append(c)
                }
            }
            i++
        }
        if (cell.isNotEmpty() || row.isNotEmpty()) { row.add(cell.toString()); rows.add(row) }
        if (rows.size < 2) return emptyMap()
        val headers = rows[0]
        val reserved = setOf("color", "order", "pinned", "title")
        val out = HashMap<String, Map<String, String>>()
        for (r in rows.drop(1)) {
            val rowTitle = r.firstOrNull()?.trim().orEmpty()
            if (rowTitle.isEmpty()) continue
            val props = LinkedHashMap<String, String>()
            for (col in 1 until min(headers.size, r.size)) {
                val v = r[col].trim()
                if (v.isEmpty()) continue
                var k = headers[col].trim()
                if (k.lowercase(Locale.ROOT) in reserved) k = "notion_${k.lowercase(Locale.ROOT)}"
                props[k] = v
            }
            out[rowTitle] = props
        }
        return out
    }

    // 7. Evernote .enex

    private fun parseEnex(xml: String, passphrase: String?, targetFolder: String): ImportPlan {
        val docs = ArrayList<ImportDocDraft>()
        val attachments = ArrayList<ImportAttachmentDraft>()
        val warnings = ArrayList<ImportWarning>()
        val hashToAtt = HashMap<String, String>()
        val noteRx = Regex("""<note\b[^>]*>([\s\S]*?)</note>""", RegexOption.IGNORE_CASE)

        for ((idx, m) in noteRx.findAll(xml).withIndex()) {
            val noteXml = m.value
            val title = decodeXmlEntities(extractSimpleTag("title", noteXml) ?: "笔记 ${idx + 1}").trim()
            val created = normalizeEnexTs(extractSimpleTag("created", noteXml))
            val updated = normalizeEnexTs(extractSimpleTag("updated", noteXml))
            val tags = extractAllSimpleTags("tag", noteXml).map { decodeXmlEntities(it).trim() }

            val md5ToRel = HashMap<String, Pair<String, Boolean>>()
            for (resXml in extractAllSimpleTags("resource", noteXml)) {
                val b64 = extractSimpleTag("data", resXml) ?: continue
                val rawBytes = runCatching { Base64.getMimeDecoder().decode(b64) }.getOrNull() ?: continue
                if (rawBytes.isEmpty()) continue
                val md5 = ImportCrypto.md5Hex(rawBytes).lowercase(Locale.ROOT)
                val mime = extractSimpleTag("mime", resXml).orEmpty().lowercase(Locale.ROOT)
                val extFallback = when { "png" in mime -> "png"; "jp" in mime -> "jpg"; "gif" in mime -> "gif"; "pdf" in mime -> "pdf"; else -> "bin" }
                val rawFn = extractSimpleTag("file-name", resXml)?.let(::decodeXmlEntities) ?: "${md5.take(8)}.$extFallback"
                val ext = extOf(rawFn).ifEmpty { extFallback }
                val cleanFile = "${ImportNames.cleanSegment(stemOf(rawFn))}.$ext"
                val saved = hashToAtt.getOrPut(Digest.version(rawBytes)) {
                    val rel = "附件/$cleanFile"
                    attachments.add(ImportAttachmentDraft(rel, rawBytes))
                    rel
                }
                md5ToRel[md5] = saved to mime.startsWith("image/")
            }

            var enml = extractCdataOrText("content", noteXml)
            enml = Regex("""<\?xml[^>]*\?>|<!DOCTYPE[^>]*>""", RegexOption.IGNORE_CASE).replace(enml, "")
            enml = Regex("""<en-todo\b([^>]*)/?>""", RegexOption.IGNORE_CASE).replace(enml) { tm ->
                "<input type=\"checkbox\"${if (tm.groupValues[1].lowercase(Locale.ROOT).contains("true")) " checked" else ""}> "
            }
            enml = Regex("""<li\b([^>]*style\s*=\s*["'][^"']*--en-checked\s*:\s*(true|false)[^"']*["'][^>]*)>""", RegexOption.IGNORE_CASE).replace(enml) { lm ->
                "<li><input type=\"checkbox\"${if (lm.groupValues[2].equals("true", ignoreCase = true)) " checked" else ""}> "
            }
            enml = Regex("""<en-media\b([^>]*)(?:></en-media>|/>)""", RegexOption.IGNORE_CASE).replace(enml) { mm ->
                val hash = extractXmlAttr(mm.groupValues[1], "hash").orEmpty().lowercase(Locale.ROOT)
                val hit = md5ToRel[hash]
                if (hit != null) {
                    if (hit.second) "<img src=\"${hit.first.webSafe}\" alt=\"${stemOf(hit.first).webSafe}\">"
                    else "<a href=\"${hit.first.webSafe}\">${nameOf(hit.first).webSafe}</a>"
                } else {
                    warnings.add(ImportWarning(title, "一处附件（hash=$hash）在导出包中找不到对应资源"))
                    ""
                }
            }
            enml = Regex("""<en-crypt\b([^>]*)>([\s\S]*?)</en-crypt>""", RegexOption.IGNORE_CASE).replace(enml) { cm ->
                val cipher = extractXmlAttr(cm.groupValues[1], "cipher")?.uppercase(Locale.ROOT) ?: "AES"
                val decrypted = if (cipher == "AES" && !passphrase.isNullOrEmpty()) ImportCrypto.decryptEvernoteENC0(cm.groupValues[2], passphrase) else null
                if (decrypted != null) decrypted else {
                    warnings.add(ImportWarning(title, "包含未解密的 Evernote 加密片段（$cipher），已留占位提示"))
                    "<p>（此处有未解密的 Evernote 加密内容）</p>"
                }
            }

            var md = HtmlPaste.convert(enml).markdown
            val extraTasks = ArrayList<String>()
            for (taskXml in extractAllSimpleTags("task", noteXml)) {
                val tTitle = decodeXmlEntities(extractSimpleTag("title", taskXml).orEmpty()).trim()
                if (tTitle.isEmpty()) continue
                val status = extractSimpleTag("taskStatus", taskXml).orEmpty().lowercase(Locale.ROOT)
                val done = status == "completed" || status == "closed"
                val due = normalizeEnexTs(extractSimpleTag("dueDate", taskXml))?.take(10)
                extraTasks.add("- [${if (done) "x" else " "}] $tTitle${if (due != null) " @$due" else ""}")
            }
            if (extraTasks.isNotEmpty()) md = (if (md.isEmpty()) "" else "$md\n\n") + extraTasks.joinToString("\n")
            md = attachFrontMatter(md, false, created, updated, tags)
            docs.add(ImportDocDraft("enex-$title-${created ?: idx}", Digest.version(noteXml.toByteArray()), ImportNames.cleanRelativeDocPath(emptyList(), title), title, md))
        }
        return ImportPlan(ImportSourceKind.ENEX, targetFolder, docs, attachments, warnings)
    }

    private fun normalizeEnexTs(raw: String?): String? {
        val r = raw?.trim() ?: return null
        if (r.length >= 15 && r[8] == 'T') {
            return "${r.substring(0, 4)}-${r.substring(4, 6)}-${r.substring(6, 8)}T${r.substring(9, 11)}:${r.substring(11, 13)}:${r.substring(13, 15)}Z"
        }
        return r.ifEmpty { null }
    }

    // 8. 思源 .sy.zip

    private fun parseSiYuan(entries: List<ArchiveEntry>, targetFolder: String): ImportPlan {
        data class SyDoc(val id: String, val title: String, val folders: List<String>, val root: Map<*, *>, val hash: String)
        val syDocs = ArrayList<SyDoc>()
        val blockToDocTitle = HashMap<String, String>()
        val refBlockIds = HashSet<String>()

        fun indexBlocks(node: Map<*, *>, docTitle: String) {
            (node["ID"] as? String)?.takeIf { it.isNotEmpty() }?.let { blockToDocTitle[it] = docTitle }
            if (node["Type"] == "NodeTextMark" && (node["TextMarkType"] as? String)?.contains("block-ref") == true) {
                (node["TextMarkBlockRefID"] as? String)?.takeIf { it.isNotEmpty() }?.let { refBlockIds.add(it) }
            }
            ((node["Children"] as? List<*>)?.mapNotNull { it as? Map<*, *> }).orEmpty().forEach { indexBlocks(it, docTitle) }
        }

        for (entry in entries) if (entry.path.lowercase(Locale.ROOT).endsWith(".sy")) {
            val json = Json.read(String(entry.data, StandardCharsets.UTF_8)) as? Map<*, *> ?: continue
            val docId = (json["ID"] as? String) ?: stemOf(entry.path)
            val title = (((json["Properties"] as? Map<*, *>)?.get("title") as? String) ?: stemOf(entry.path)).replace("\u200B", "")
            indexBlocks(json, title)
            syDocs.add(SyDoc(docId, title, folderOf(entry.path).split('/').filter { it.isNotEmpty() }, json, Digest.version(entry.data)))
        }

        fun renderInlines(nodes: List<Map<*, *>>, curTitle: String): String = buildString {
            for (n in nodes) {
                val tp = n["Type"] as? String ?: ""
                val raw = ((n["Data"] as? String) ?: "").replace("\u200B", "")
                when (tp) {
                    "NodeText" -> append(raw)
                    "NodeTextMark" -> {
                        val mt = n["TextMarkType"] as? String ?: ""
                        val content = ((n["TextMarkTextContent"] as? String) ?: raw).replace("\u200B", "")
                        if ("block-ref" in mt) {
                            val refId = n["TextMarkBlockRefID"] as? String ?: ""
                            val targetDoc = blockToDocTitle[refId]
                            if (targetDoc != null) {
                                val pfx = if (targetDoc == curTitle) "" else ImportNames.cleanSegment(targetDoc)
                                append("[[$pfx#^$refId|$content]]")
                            } else append(content)
                        } else if ("strong" in mt) append("**$content**")
                        else if ("em" in mt) append("*$content*")
                        else if ("code" in mt) append("`$content`")
                        else if ("mark" in mt) append("==$content==")
                        else append(content)
                    }
                    else -> ((n["Children"] as? List<*>)?.mapNotNull { it as? Map<*, *> })?.let { append(renderInlines(it, curTitle)) }
                }
            }
        }

        fun renderBlocks(nodes: List<Map<*, *>>, curTitle: String): String {
            val chunks = ArrayList<String>()
            for (n in nodes) {
                val tp = n["Type"] as? String ?: ""
                val bid = n["ID"] as? String ?: ""
                val sfx = if (bid.isNotEmpty() && bid in refBlockIds) " ^$bid" else ""
                val children = ((n["Children"] as? List<*>)?.mapNotNull { it as? Map<*, *> }).orEmpty()
                when (tp) {
                    "NodeHeading" -> {
                        val lv = (n["HeadingLevel"] as? Number)?.toInt() ?: 1
                        chunks.add("#".repeat(lv.coerceIn(1, 6)) + " " + renderInlines(children, curTitle) + sfx)
                    }
                    "NodeCodeBlock" -> {
                        val lang = (n["CodeBlockInfo"] as? String)?.takeIf { it.isNotEmpty() }?.let {
                            runCatching { String(Base64.getDecoder().decode(it), StandardCharsets.UTF_8).trim() }.getOrDefault("")
                        }.orEmpty()
                        val code = (children.firstOrNull { it["Type"] == "NodeCodeBlockCode" }?.get("Data") as? String).orEmpty().replace("\u200B", "")
                        chunks.add("```$lang\n$code\n```")
                    }
                    else -> {
                        val txt = renderInlines(children, curTitle)
                        if (txt.isNotEmpty()) chunks.add(txt + sfx)
                    }
                }
            }
            return chunks.joinToString("\n\n") + if (chunks.isEmpty()) "" else "\n"
        }

        val docs = syDocs.map { doc ->
            val children = ((doc.root["Children"] as? List<*>)?.mapNotNull { it as? Map<*, *> }).orEmpty()
            val body = renderBlocks(children, doc.title)
            ImportDocDraft(doc.id, doc.hash, ImportNames.cleanRelativeDocPath(doc.folders, doc.title), doc.title, body)
        }
        return ImportPlan(ImportSourceKind.SIYUAN, targetFolder, docs)
    }

    // 9. flomo

    private fun parseFlomo(entries: List<ArchiveEntry>, targetFolder: String): ImportPlan {
        val attachments = ArrayList<ImportAttachmentDraft>()
        val fnToAtt = HashMap<String, String>()
        val hashToAtt = HashMap<String, String>()
        for (entry in entries) if (!entry.path.lowercase(Locale.ROOT).endsWith(".html")) {
            val ext = extOf(entry.path)
            val cleanFile = ImportNames.cleanSegment(stemOf(entry.path)) + if (ext.isEmpty()) "" else ".$ext"
            val dest = hashToAtt.getOrPut(Digest.version(entry.data)) {
                val rel = "附件/$cleanFile"
                attachments.add(ImportAttachmentDraft(rel, entry.data))
                rel
            }
            fnToAtt[nameOf(entry.path)] = dest
        }

        val byDay = LinkedHashMap<String, MutableList<String>>()
        entries.firstOrNull { it.path.lowercase(Locale.ROOT).endsWith(".html") }?.let { htmlEntry ->
            fun domText(nodes: List<MiniDom.Node>): String = buildString {
                for (n in nodes) when (n) { is MiniDom.Node.Text -> append(n.text); is MiniDom.Node.Elem -> append(domText(n.el.children)) }
            }
            fun serialize(nodes: List<MiniDom.Node>): String = buildString {
                for (n in nodes) when (n) {
                    is MiniDom.Node.Text -> append(n.text.webSafe)
                    is MiniDom.Node.Elem -> {
                        val attrs = n.el.attrs.entries.joinToString("") { " ${it.key}=\"${it.value.webSafe}\"" }
                        append("<${n.el.tag}$attrs>${serialize(n.el.children)}</${n.el.tag}>")
                    }
                }
            }
            fun collectFiles(nodes: List<MiniDom.Node>, out: MutableList<String>) {
                for (n in nodes) if (n is MiniDom.Node.Elem) {
                    if (n.el.tag == "img" || n.el.tag == "audio") {
                        val fn = nameOf(n.el.attrs["src"].orEmpty().trim()).trim()
                        fnToAtt[fn]?.let { out.add(if (n.el.tag == "img") "![]($it)" else "[$fn]($it)") }
                    }
                    collectFiles(n.el.children, out)
                }
            }
            fun walk(nodes: List<MiniDom.Node>) {
                for (n in nodes) if (n is MiniDom.Node.Elem) {
                    val el = n.el
                    if (el.tag == "div" && el.attrs["class"].orEmpty().contains("memo")) {
                        var timeStr = ""
                        var contentMd = ""
                        val media = ArrayList<String>()
                        for (c in el.children) if (c is MiniDom.Node.Elem) {
                            val cls = c.el.attrs["class"].orEmpty()
                            when {
                                "time" in cls -> timeStr = domText(c.el.children).trim()
                                "content" in cls -> {
                                    contentMd = HtmlPaste.toMarkdown(serialize(c.el.children))
                                    if (contentMd.startsWith("\\#")) contentMd = contentMd.drop(1)
                                }
                                "files" in cls -> collectFiles(c.el.children, media)
                            }
                        }
                        val day = if (timeStr.length >= 10) timeStr.take(10) else "flomo"
                        val clock = if (timeStr.length >= 16) timeStr.substring(11, 16) else ""
                        var block = if (clock.isEmpty()) contentMd else "### $clock\n\n$contentMd"
                        if (media.isNotEmpty()) block += "\n\n" + media.joinToString("\n")
                        byDay.getOrPut(day) { ArrayList() }.add(block)
                    } else walk(el.children)
                }
            }
            walk(MiniDom.parse(WebCharset.decode(htmlEntry.data).first).children)
        }
        val docs = byDay.keys.sorted().map { day ->
            val body = "# $day\n\n" + byDay[day]!!.joinToString("\n\n---\n\n") + "\n"
            ImportDocDraft("flomo-$day", Digest.version(body.toByteArray()), ImportNames.cleanRelativeDocPath(emptyList(), day), day, body)
        }
        return ImportPlan(ImportSourceKind.FLOMO, targetFolder, docs, attachments)
    }

    // 10. 微信读书

    private fun parseWeRead(text: String, targetFolder: String): ImportPlan {
        val lines = text.replace("\r\n", "\n").split('\n')
        var bookTitle = "微信读书笔记"
        var author = ""
        var idx = 0
        while (idx < lines.size && lines[idx].isBlank()) idx++
        if (idx < lines.size) {
            val first = lines[idx].trim()
            if (first.startsWith("《") && first.endsWith("》")) { bookTitle = first.substring(1, first.length - 1); idx++ }
            else if (!first.startsWith("◆")) { bookTitle = first; idx++ }
        }
        if (idx < lines.size) {
            val second = lines[idx].trim()
            if (second.isNotEmpty() && "个笔记" !in second && !second.startsWith("◆")) { author = second; idx++ }
        }
        if (idx < lines.size && "个笔记" in lines[idx]) idx++

        val bodyLines = ArrayList<String>().apply { add("# $bookTitle"); add("") }
        var pendingDate: String? = null
        while (idx < lines.size) {
            val tr = lines[idx++].trim()
            if (tr.isEmpty()) continue
            when {
                tr.startsWith("◆") -> { bodyLines.add("## ${tr.drop(1).trim()}"); bodyLines.add("") }
                tr.startsWith(">>") -> { bodyLines.add("> ${tr.drop(2).trim()}"); bodyLines.add("") }
                "发表想法" in tr -> pendingDate = tr.substringBefore(' ')
                pendingDate != null -> { bodyLines.add("- 想法（$pendingDate）：$tr"); bodyLines.add(""); pendingDate = null }
                else -> { bodyLines.add(tr); bodyLines.add("") }
            }
        }
        var md = bodyLines.joinToString("\n").trim() + "\n"
        if (author.isNotEmpty()) md = prependCustomYamlFields(md, mapOf("author" to author))
        return ImportPlan(ImportSourceKind.WEREAD, targetFolder, listOf(ImportDocDraft("weread-$bookTitle", Digest.version(text.toByteArray()), ImportNames.cleanRelativeDocPath(emptyList(), bookTitle), bookTitle, md)))
    }

    // 11. Logseq

    private fun parseLogseq(entries: List<ArchiveEntry>, targetFolder: String): ImportPlan {
        data class LsFile(val entry: ArchiveEntry, val cleanRel: String, val docTarget: String)
        val mdFiles = ArrayList<LsFile>()
        val attachments = ArrayList<ImportAttachmentDraft>()
        val uuidMap = HashMap<String, Pair<String, String>>()

        for (entry in entries) {
            if (entry.path.startsWith("logseq/")) continue
            val ext = extOf(entry.path).lowercase(Locale.ROOT)
            if (ext == "md" || ext == "markdown") {
                val isJournal = entry.path.startsWith("journals/")
                val rawStem = runCatching { URLDecoder.decode(stemOf(entry.path), StandardCharsets.UTF_8) }.getOrDefault(stemOf(entry.path))
                val cleanRel = if (isJournal) ImportNames.cleanRelativeDocPath(listOf("日记"), rawStem.replace('_', '-'))
                else {
                    val parts = rawStem.split("___")
                    ImportNames.cleanRelativeDocPath(parts.dropLast(1), parts.last())
                }
                val docTarget = cleanRel.removeSuffix(".md")
                for (line in WebCharset.decode(entry.data).first.split('\n')) {
                    val tr = line.trim()
                    if (tr.lowercase(Locale.ROOT).startsWith("id::")) {
                        val uuid = tr.drop(4).trim()
                        if (uuid.isNotEmpty()) {
                            val short = uuid.filter { it.isLetterOrDigit() }.take(8).ifEmpty { "blk" }
                            uuidMap[uuid] = docTarget to short
                        }
                    }
                }
                mdFiles.add(LsFile(entry, cleanRel, docTarget))
            } else if (entry.path.startsWith("assets/")) {
                attachments.add(ImportAttachmentDraft("附件/${ImportNames.cleanSegment(stemOf(entry.path))}.$ext", entry.data))
            }
        }

        val dateRx = Regex("""<(\d{4}-\d{2}-\d{2})""")
        val todoRx = Regex("""^(\s*-\s+)(TODO|DOING|NOW|LATER|WAITING|DONE|CANCELED|CANCELLED)\s+(?:\[#[A-C]]\s+)?""")
        val refRx = Regex("""\(\(([0-9a-fA-F-]{8,})\)\)""")
        val docs = mdFiles.map { item ->
            val lines = WebCharset.decode(item.entry.data).first.replace("\r\n", "\n").split('\n')
            val frontProps = LinkedHashMap<String, String>()
            var idx = 0
            while (idx < lines.size) {
                val l = lines[idx]
                if (l.isBlank()) { idx++; continue }
                if (!l.startsWith(" ") && !l.startsWith("\t") && !l.startsWith("-") && "::" in l) {
                    val k = l.substringBefore("::").trim()
                    val v = l.substringAfter("::").trim()
                    if (k.isNotEmpty()) frontProps[k] = v
                    idx++
                } else break
            }
            val outLines = ArrayList<String>()
            while (idx < lines.size) {
                var line = lines[idx++]
                val tabs = line.takeWhile { it == '\t' }.length
                if (tabs > 0) line = "  ".repeat(tabs) + line.drop(tabs)
                var sched: String? = null
                var bid: String? = null
                while (idx < lines.size) {
                    val nt = lines[idx].trim()
                    when {
                        nt.startsWith("SCHEDULED:") || nt.startsWith("DEADLINE:") -> { sched = dateRx.find(nt)?.groupValues?.get(1); idx++ }
                        nt.lowercase(Locale.ROOT).startsWith("id::") -> { bid = uuidMap[nt.drop(4).trim()]?.second; idx++ }
                        nt.lowercase(Locale.ROOT).startsWith("collapsed::") -> idx++
                        else -> break
                    }
                }
                line = todoRx.replace(line) { m ->
                    val done = m.groupValues[2] in setOf("DONE", "CANCELED", "CANCELLED")
                    "${m.groupValues[1]}[${if (done) "x" else " "}] "
                }
                if (sched != null) line += " @$sched"
                if (bid != null) line += " ^$bid"
                line = refRx.replace(line) { m ->
                    val hit = uuidMap[m.groupValues[1]]
                    if (hit != null) "[[${if (hit.first == item.docTarget) "" else hit.first}#^${hit.second}]]" else m.value
                }
                outLines.add(line)
            }
            var md = outLines.joinToString("\n").trim() + "\n"
            if (frontProps.isNotEmpty()) md = prependCustomYamlFields(md, frontProps)
            ImportDocDraft(item.entry.path, Digest.version(item.entry.data), item.cleanRel, stemOf(item.cleanRel), md)
        }
        return ImportPlan(ImportSourceKind.LOGSEQ, targetFolder, docs, attachments)
    }

    // 12. Roam JSON

    private fun parseRoam(jsonData: ByteArray, targetFolder: String): ImportPlan {
        val pages = (Json.read(String(jsonData, StandardCharsets.UTF_8)) as? List<*>)?.mapNotNull { it as? Map<*, *> }
            ?: return ImportPlan(ImportSourceKind.ROAM, targetFolder)
        val uidToPage = HashMap<String, String>()
        val refUids = HashSet<String>()
        val refRx = Regex("""\(\(([A-Za-z0-9_-]{6,})\)\)""")

        fun scan(list: List<Map<*, *>>, pageTitle: String) {
            for (b in list) {
                (b["uid"] as? String)?.takeIf { it.isNotEmpty() }?.let { uidToPage[it] = pageTitle }
                (b["string"] as? String)?.let { s -> refRx.findAll(s).forEach { refUids.add(it.groupValues[1]) } }
                ((b["children"] as? List<*>)?.mapNotNull { it as? Map<*, *> })?.let { scan(it, pageTitle) }
            }
        }
        for (p in pages) scan(((p["children"] as? List<*>)?.mapNotNull { it as? Map<*, *> }).orEmpty(), (p["title"] as? String) ?: "未命名")

        fun renderChildren(blocks: List<Map<*, *>>, depth: Int, selfClean: String): List<String> {
            val out = ArrayList<String>()
            val indent = "  ".repeat(depth)
            for (b in blocks) {
                var s = (b["string"] as? String).orEmpty()
                val uid = (b["uid"] as? String).orEmpty()
                var pfx = "- "
                if ("{{[[TODO]]}}" in s) { s = s.replace("{{[[TODO]]}}", "").trim(); pfx = "- [ ] " }
                else if ("{{[[DONE]]}}" in s) { s = s.replace("{{[[DONE]]}}", "").trim(); pfx = "- [x] " }
                s = Regex("""\^\^([^^\n]+)\^\^""").replace(s, "==$1==")
                s = Regex("""__([^_\n]+)__""").replace(s, "*$1*")
                s = refRx.replace(s) { m ->
                    val tp = uidToPage[m.groupValues[1]]
                    if (tp != null) {
                        val ct = ImportNames.cleanSegment(tp)
                        "[[${if (ct == selfClean) "" else ct}#^${m.groupValues[1]}]]"
                    } else m.value
                }
                val idTail = if (uid.isNotEmpty() && uid in refUids) " ^$uid" else ""
                out.add("$indent$pfx$s$idTail")
                ((b["children"] as? List<*>)?.mapNotNull { it as? Map<*, *> })?.takeIf { it.isNotEmpty() }?.let {
                    out.addAll(renderChildren(it, depth + 1, selfClean))
                }
            }
            return out
        }

        val docs = pages.map { p ->
            val title = (p["title"] as? String) ?: "未命名"
            val cleanTitle = ImportNames.cleanSegment(title)
            val createdStr = (p["create-time"] as? Number)?.toLong()?.let { DateTimeFormatter.ISO_INSTANT.format(Instant.ofEpochMilli(it)) }
            val updatedStr = (p["edit-time"] as? Number)?.toLong()?.let { DateTimeFormatter.ISO_INSTANT.format(Instant.ofEpochMilli(it)) }
            val lines = renderChildren(((p["children"] as? List<*>)?.mapNotNull { it as? Map<*, *> }).orEmpty(), 0, cleanTitle)
            var md = "# $title\n\n" + lines.joinToString("\n") + "\n"
            md = attachFrontMatter(md, false, createdStr, updatedStr, emptyList())
            ImportDocDraft("roam-$title", Digest.version(md.toByteArray()), ImportNames.cleanRelativeDocPath(emptyList(), title), title, md)
        }
        return ImportPlan(ImportSourceKind.ROAM, targetFolder, docs)
    }

    // 辅助函数

    private fun attachFrontMatter(markdown: String, pinned: Boolean, created: String?, updated: String?, tags: List<String>): String {
        val fields = ArrayList<Pair<String, String>>()
        if (pinned) fields.add("pinned" to "true")
        if (!created.isNullOrEmpty()) fields.add("created" to yamlQuote(created))
        if (!updated.isNullOrEmpty()) fields.add("updated" to yamlQuote(updated))
        if (tags.isNotEmpty()) fields.add("tags" to "[" + tags.joinToString(", ") { yamlQuote(it.replace(' ', '-')) } + "]")
        if (fields.isEmpty()) return markdown
        return "---\n" + fields.joinToString("\n") { "${it.first}: ${it.second}" } + "\n---\n" + markdown
    }

    private fun prependCustomYamlFields(markdown: String, fields: Map<String, String>): String {
        if (fields.isEmpty()) return markdown
        val lines = fields.keys.sorted().joinToString("\n") { "$it: ${yamlQuote(fields[it].orEmpty())}" }
        return "---\n$lines\n---\n$markdown"
    }

    private fun yamlQuote(v: String): String {
        if (v.isEmpty()) return "\"\""
        if (':' in v || '#' in v || '[' in v || ']' in v || '\n' in v || v.startsWith(' ') || v.endsWith(' ')) {
            return "\"" + v.replace("\\", "\\\\").replace("\"", "\\\"") + "\""
        }
        return v
    }

    private fun relativePathBetween(fromFolder: String, toFile: String): String {
        val fromSegs = fromFolder.split('/').filter { it.isNotEmpty() }
        val toSegs = toFile.split('/').filter { it.isNotEmpty() }
        var common = 0
        while (common < fromSegs.size && common < toSegs.size - 1 && fromSegs[common] == toSegs[common]) common++
        val ups = List(fromSegs.size - common) { ".." }
        return (ups + toSegs.subList(common, toSegs.size)).joinToString("/")
    }

    private fun extractXmlAttr(tagText: String, name: String): String? =
        Regex("\\b" + Regex.escape(name) + """\s*=\s*["']([^"']*)["']""", RegexOption.IGNORE_CASE).find(tagText)?.groupValues?.get(1)

    private fun extractSimpleTag(tag: String, xml: String): String? =
        Regex("<$tag\\b[^>]*>([\\s\\S]*?)</$tag>", RegexOption.IGNORE_CASE).find(xml)?.groupValues?.get(1)

    private fun extractAllSimpleTags(tag: String, xml: String): List<String> =
        Regex("<$tag\\b[^>]*>([\\s\\S]*?)</$tag>", RegexOption.IGNORE_CASE).findAll(xml).map { it.groupValues[1] }.toList()

    private fun extractCdataOrText(tag: String, xml: String): String {
        val inner = extractSimpleTag(tag, xml)?.trim() ?: return ""
        if (inner.startsWith("<![CDATA[")) {
            val end = inner.lastIndexOf("]]>")
            if (end >= 9) return inner.substring(9, end)
        }
        return decodeXmlEntities(inner)
    }

    private fun decodeXmlEntities(s: String): String =
        s.replace("&lt;", "<").replace("&gt;", ">").replace("&quot;", "\"").replace("&apos;", "'").replace("&#39;", "'").replace("&nbsp;", " ").replace("&amp;", "&")
}

internal suspend fun FileLibrary.executeImportInPlace(
    plan: ImportPlan,
    place: PlaceID,
    ledger: ImportLedger,
    isCancelled: () -> Boolean,
): ImportOutcome {
    val target = sites.writable(place)
    val outcome = target.run { folder ->
        val sink = object : ImportSink {
            override fun readExisting(path: String): ByteArray? = runCatching { folder.read(path) }.getOrNull()

            override fun write(data: ByteArray, path: String, isUpdate: Boolean) {
                val clean = Paths.check(path)
                val writtenPath = if (isUpdate && folder.item(clean) != null) {
                    folder.overwrite(data, clean)
                    clean
                } else {
                    folder.add(data, clean)
                }
                sites.records.note(writtenPath, data, place, null, folder)
            }

            override fun deleteHalfWritten(path: String) {
                runCatching {
                    val clean = Paths.check(path)
                    folder.trash(clean)
                }
            }
        }
        NoteImporter.execute(plan, sink, ledger, isCancelled)
    }
    sites.hub.docsChanged(place)
    sites.keeper.syncSoon(place)
    return outcome
}
