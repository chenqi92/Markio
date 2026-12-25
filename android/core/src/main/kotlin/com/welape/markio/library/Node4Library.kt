package com.welape.markio.library

import com.welape.markio.text.Block
import com.welape.markio.text.Edits
import com.welape.markio.text.FrontMatter
import com.welape.markio.text.Link
import com.welape.markio.text.Links
import com.welape.markio.text.Natural
import com.welape.markio.text.Span
import com.welape.markio.text.TextCodec
import com.welape.markio.text.analyze
import java.net.URLDecoder
import java.nio.charset.StandardCharsets
import java.time.ZoneId
import java.time.format.DateTimeFormatter
import java.util.Locale
import kotlin.math.ceil

// MARK: - 属性字典编解码（零第三方依赖，用于 catalog.sqlite）

internal object PropsCodec {
    // 行格式：每项一行 `t\t<escapedKey>\t<payload>`，列表项用 `\t` 分隔并转义 `\`、`\n`、`\r`、`\t`；亦兼容 `{}` 空值。
    fun encode(props: Map<String, FrontMatter.Value>): String {
        if (props.isEmpty()) return "{}"
        val sb = StringBuilder()
        for ((k, v) in props) {
            if (sb.isNotEmpty()) sb.append('\n')
            val ek = esc(k)
            when (v) {
                is FrontMatter.Value.Bool -> sb.append("b\t").append(ek).append('\t').append(if (v.value) '1' else '0')
                is FrontMatter.Value.Number -> sb.append("n\t").append(ek).append('\t').append(v.value)
                is FrontMatter.Value.Text -> sb.append("s\t").append(ek).append('\t').append(esc(v.value))
                is FrontMatter.Value.Raw -> sb.append("r\t").append(ek).append('\t').append(esc(v.value))
                is FrontMatter.Value.Items -> {
                    sb.append("l\t").append(ek).append('\t').append(v.values.size)
                    for (item in v.values) sb.append('\t').append(esc(item))
                }
            }
        }
        return sb.toString()
    }

    fun decode(text: String): Map<String, FrontMatter.Value> {
        if (text.isEmpty() || text == "{}") return emptyMap()
        val out = LinkedHashMap<String, FrontMatter.Value>()
        for (line in text.split('\n')) {
            if (line.isEmpty()) continue
            val parts = line.split('\t')
            if (parts.size < 3) continue
            val key = unesc(parts[1])
            when (parts[0]) {
                "b" -> out[key] = FrontMatter.Value.Bool(parts[2] == "1" || parts[2] == "true")
                "n" -> parts[2].toDoubleOrNull()?.let { out[key] = FrontMatter.Value.Number(it) }
                "s" -> out[key] = FrontMatter.Value.Text(unesc(parts[2]))
                "r" -> out[key] = FrontMatter.Value.Raw(unesc(parts[2]))
                "l" -> {
                    val count = parts[2].toIntOrNull() ?: 0
                    val items = ArrayList<String>(count)
                    for (idx in 0 until count) {
                        if (3 + idx < parts.size) items.add(unesc(parts[3 + idx]))
                    }
                    out[key] = FrontMatter.Value.Items(items)
                }
            }
        }
        return out
    }

    private fun esc(s: String): String {
        val sb = StringBuilder(s.length)
        for (ch in s) {
            when (ch) {
                '\\' -> sb.append("\\\\")
                '\n' -> sb.append("\\n")
                '\r' -> sb.append("\\r")
                '\t' -> sb.append("\\t")
                else -> sb.append(ch)
            }
        }
        return sb.toString()
    }

    private fun unesc(s: String): String {
        if (!s.contains('\\')) return s
        val sb = StringBuilder(s.length)
        var i = 0
        while (i < s.length) {
            if (s[i] == '\\' && i + 1 < s.length) {
                when (s[i + 1]) {
                    '\\' -> sb.append('\\')
                    'n' -> sb.append('\n')
                    'r' -> sb.append('\r')
                    't' -> sb.append('\t')
                    else -> sb.append(s[i + 1])
                }
                i += 2
            } else {
                sb.append(s[i++])
            }
        }
        return sb.toString()
    }
}

// MARK: - 文集分章、章节号排序与 order 隔 10 最小重排

enum class BookSortMode { Recent, Name, Custom }

data class BookChapter(
    val subfolder: String,
    val docs: List<DocCard>,
)

object ChapterOrder {
    private val chapterRegex = Regex("第?[零〇一二三四五六七八九十百]+[章节回篇卷部讲课集、.．，]|第[零〇一二三四五六七八九十百]+")
    private val digitsMap = mapOf(
        '零' to 0, '〇' to 0, '一' to 1, '二' to 2, '三' to 3, '四' to 4,
        '五' to 5, '六' to 6, '七' to 7, '八' to 8, '九' to 9,
    )

    /** 和服务端 `server/internal/shelf/order.go` 一致的中文数字章节号换算（`第十章` 排在 `第九章` 后面）。 */
    fun sortKey(name: String): String = chapterRegex.replace(name) { match ->
        val num = parseChineseChapterNumber(match.value)
        if (num != null) "$num " else match.value
    }

    private fun parseChineseChapterNumber(slice: String): Int? {
        var value = 0
        var section = 0
        var hasDigits = false
        for (ch in slice) {
            val d = digitsMap[ch]
            if (d != null) {
                section = d
                hasDigits = true
            } else if (ch == '十' || ch == '百') {
                val unit = if (ch == '百') 100 else 10
                value += maxOf(section, 1) * unit
                section = 0
                hasDigits = true
            }
        }
        return if (hasDigits) value + section else null
    }

    /** 排一批文档：`pinned: true` 永远钉在最前，其余按 `mode` 排。 */
    fun sort(cards: List<DocCard>, mode: BookSortMode): List<DocCard> = cards.sortedWith { a, b ->
        if (a.isPinned != b.isPinned) return@sortedWith if (a.isPinned) -1 else 1
        when (mode) {
            BookSortMode.Recent -> {
                val cmp = b.modified.compareTo(a.modified)
                if (cmp != 0) cmp else compareByChapterName(a, b)
            }
            BookSortMode.Name -> compareByChapterName(a, b)
            BookSortMode.Custom -> {
                val oa = a.order
                val ob = b.order
                when {
                    oa != null && ob != null && oa != ob -> oa.compareTo(ob)
                    oa != null && ob == null -> -1
                    oa == null && ob != null -> 1
                    else -> compareByChapterName(a, b)
                }
            }
        }
    }

    fun compareByChapterName(a: DocCard, b: DocCard): Int {
        val cmp = Natural.compare(sortKey(a.name), sortKey(b.name))
        return if (cmp != 0) cmp else a.path.compareTo(b.path)
    }

    /** 按文集下的子文件夹分章（直属文集的排在最前，其余章节按章节号自然排序）。 */
    fun chapters(cards: List<DocCard>, bookFolder: String, mode: BookSortMode): List<BookChapter> {
        val prefix = if (bookFolder.isEmpty()) "" else "$bookFolder/"
        val grouped = LinkedHashMap<String, MutableList<DocCard>>()
        for (card in cards) {
            val rel = if (card.path.startsWith(prefix)) card.path.removePrefix(prefix) else card.path
            val sub = if (rel.contains('/')) rel.substringBefore('/') else ""
            grouped.getOrPut(sub) { ArrayList() }.add(card)
        }
        val sortedKeys = grouped.keys.sortedWith { a, b ->
            if (a.isEmpty() != b.isEmpty()) (if (a.isEmpty()) -1 else 1)
            else Natural.compare(sortKey(a), sortKey(b))
        }
        return sortedKeys.map { key -> BookChapter(key, sort(grouped[key].orEmpty(), mode)) }
    }

    /** 拖拽排好新的顺序（隔 10 编号），返回只改必须改的 `(DocID, newOrder)` 列表。 */
    fun minimalOrderUpdates(current: List<DocCard>, movedId: DocID, toIndex: Int): List<Pair<DocID, Int>> {
        val list = current.toMutableList()
        val fromIndex = list.indexOfFirst { it.id == movedId }
        if (fromIndex < 0) return emptyList()
        val item = list.removeAt(fromIndex)
        val clamped = toIndex.coerceIn(0, list.size)
        list.add(clamped, item)

        val prevOrder = if (clamped > 0) list[clamped - 1].order else null
        val nextOrder = if (clamped + 1 < list.size) list[clamped + 1].order else null

        if (prevOrder != null && nextOrder != null && nextOrder - prevOrder >= 2) {
            val mid = prevOrder + (nextOrder - prevOrder) / 2
            return if (item.order == mid) emptyList() else listOf(item.id to mid)
        }
        if (prevOrder == null && nextOrder != null && clamped == 0) {
            val candidate = nextOrder - 10
            if (candidate > 0) {
                return if (item.order == candidate) emptyList() else listOf(item.id to candidate)
            }
        }
        if (prevOrder != null && nextOrder == null && clamped == list.lastIndex) {
            val candidate = ((prevOrder / 10) + 1) * 10
            val target = if (candidate > prevOrder) candidate else prevOrder + 10
            return if (item.order == target) emptyList() else listOf(item.id to target)
        }

        val updates = ArrayList<Pair<DocID, Int>>()
        for ((idx, card) in list.withIndex()) {
            val wanted = (idx + 1) * 10
            if (card.order != wanted) updates.add(card.id to wanted)
        }
        return updates
    }
}

// MARK: - 字数与资料库统计

data class TextStats(
    val characters: Int,
    val words: Int,
    val paragraphs: Int,
    val punctuation: Int,
    val readingMinutes: Int,
) {
    companion object {
        fun of(text: String): TextStats {
            if (text.isEmpty()) return TextStats(0, 0, 0, 0, 0)
            var chars = 0
            var words = 0
            var punct = 0
            var inLatinWord = false

            var i = 0
            while (i < text.length) {
                val cp = text.codePointAt(i)
                i += Character.charCount(cp)
                if (Character.isWhitespace(cp)) {
                    if (inLatinWord) {
                        words++
                        inLatinWord = false
                    }
                    continue
                }
                chars++
                val isCjk = cp in 0x3400..0x4DBF || cp in 0x4E00..0x9FFF || cp in 0xF900..0xFAFF ||
                    cp in 0x20000..0x2FA1F || cp in 0x3040..0x30FF
                if (isCjk) {
                    if (inLatinWord) {
                        words++
                        inLatinWord = false
                    }
                    words++
                } else if (Character.isLetterOrDigit(cp) || cp == '_'.code) {
                    inLatinWord = true
                } else {
                    if (inLatinWord) {
                        words++
                        inLatinWord = false
                    }
                    val t = Character.getType(cp)
                    if (t in listOf(
                            Character.CONNECTOR_PUNCTUATION.toInt(),
                            Character.DASH_PUNCTUATION.toInt(),
                            Character.START_PUNCTUATION.toInt(),
                            Character.END_PUNCTUATION.toInt(),
                            Character.INITIAL_QUOTE_PUNCTUATION.toInt(),
                            Character.FINAL_QUOTE_PUNCTUATION.toInt(),
                            Character.OTHER_PUNCTUATION.toInt(),
                            Character.MATH_SYMBOL.toInt(),
                            Character.CURRENCY_SYMBOL.toInt(),
                            Character.OTHER_SYMBOL.toInt(),
                        )
                    ) {
                        punct++
                    }
                }
            }
            if (inLatinWord) words++

            val paras = text.replace("\r\n", "\n")
                .split("\n\n")
                .count { it.trim().isNotEmpty() }
            val minutes = if (words == 0) 0 else maxOf(1, ceil(words / 350.0).toInt())
            return TextStats(chars, words, paras, punct, minutes)
        }
    }
}

data class MonthlyWriting(
    val month: String,
    val words: Int,
    val docs: Int,
)

// MARK: - 五种拷贝格式（Markdown / 带样式 / HTML / 纯文字 / 微信公众号内联样式）

enum class CopyFormat {
    Markdown, RichText, Html, PlainText, WeChat;

    companion object {
        fun render(format: CopyFormat, markdown: String): String = when (format) {
            Markdown -> markdown
            PlainText -> analyze(markdown).blocks.filter { it.kind != Block.Kind.CREDENTIAL }.joinToString("\n\n") { it.text }
            Html, RichText -> bodyHtml(markdown)
            WeChat -> renderWeChatInlineHtml(markdown)
        }

        private fun renderWeChatInlineHtml(source: String): String {
            var styled = bodyHtml(source)
            val tagStyles = listOf(
                "h1" to "font-size:22px;font-weight:700;line-height:1.4;margin:24px 0 12px;color:#1f2328;",
                "h2" to "font-size:19px;font-weight:700;line-height:1.45;margin:20px 0 10px;padding-bottom:6px;border-bottom:1px solid #e5e7eb;color:#1f2328;",
                "h3" to "font-size:17px;font-weight:600;line-height:1.5;margin:16px 0 8px;color:#1f2328;",
                "h4" to "font-size:15px;font-weight:600;line-height:1.5;margin:14px 0 6px;color:#1f2328;",
                "p" to "font-size:15px;line-height:1.8;margin:0 0 14px;color:#2b2f36;",
                "blockquote" to "margin:14px 0;padding:10px 14px;border-left:3px solid #8b949e;background:#f6f8fa;color:#57606a;",
                "pre" to "margin:14px 0;padding:12px 14px;background:#f6f8fa;border-radius:6px;overflow-x:auto;font-family:Menlo,Consolas,monospace;font-size:13px;line-height:1.6;color:#1f2328;",
                "code" to "padding:2px 5px;background:#f3f4f6;border-radius:4px;font-family:Menlo,Consolas,monospace;font-size:13px;color:#1f2328;",
                "ul" to "margin:0 0 14px;padding-left:22px;line-height:1.8;color:#2b2f36;",
                "ol" to "margin:0 0 14px;padding-left:22px;line-height:1.8;color:#2b2f36;",
                "li" to "font-size:15px;line-height:1.8;margin:4px 0;color:#2b2f36;",
                "table" to "width:100%;border-collapse:collapse;margin:14px 0;font-size:14px;",
                "th" to "border:1px solid #d0d7de;padding:8px 10px;background:#f6f8fa;font-weight:600;text-align:left;color:#1f2328;",
                "td" to "border:1px solid #d0d7de;padding:8px 10px;color:#2b2f36;",
                "a" to "color:#0969da;text-decoration:underline;",
                "hr" to "border:none;border-top:1px solid #d0d7de;margin:20px 0;",
                "img" to "max-width:100%;height:auto;border-radius:4px;display:block;margin:12px auto;",
            )
            for ((tag, css) in tagStyles) {
                styled = styled.replace("<$tag>", "<$tag style=\"$css\">")
                    .replace("<$tag ", "<$tag style=\"$css\" ")
            }
            return "<section style=\"font-family:-apple-system,BlinkMacSystemFont,'PingFang SC','Microsoft YaHei',sans-serif;font-size:15px;line-height:1.8;color:#2b2f36;\">$styled</section>"
        }

        fun bodyHtml(markdown: String): String {
            val about = analyze(markdown)
            val out = ArrayList<String>()
            for (block in about.blocks) {
                if (block.kind == Block.Kind.CREDENTIAL) continue
                val slice = markdown.substring(block.range.start, block.range.end).trim()
                when (block.kind) {
                    Block.Kind.HEADING -> {
                        val level = slice.takeWhile { it == '#' }.length.coerceIn(1, 6)
                        out.add("<h$level>${escapeHtml(block.text)}</h$level>")
                    }
                    Block.Kind.CODE -> out.add("<pre><code>${escapeHtml(block.text)}</code></pre>")
                    Block.Kind.QUOTE, Block.Kind.CALLOUT -> out.add("<blockquote><p>${escapeHtml(block.text)}</p></blockquote>")
                    Block.Kind.TABLE -> out.add(renderTableHtml(slice))
                    Block.Kind.LIST_ITEM -> out.add("<p>• ${escapeHtml(block.text)}</p>")
                    else -> if (block.text.isNotEmpty()) out.add("<p>${escapeHtml(block.text)}</p>")
                }
            }
            return out.joinToString("\n")
        }

        private fun renderTableHtml(tableMd: String): String {
            val lines = tableMd.lines().filter { it.trim().isNotEmpty() }
            if (lines.size < 2) return "<p>${escapeHtml(tableMd)}</p>"
            fun splitRow(line: String): List<String> {
                var s = line.trim()
                if (s.startsWith("|")) s = s.drop(1)
                if (s.endsWith("|")) s = s.dropLast(1)
                return s.split('|').map { escapeHtml(it.trim()) }
            }
            val head = splitRow(lines[0]).joinToString("") { "<th>$it</th>" }
            val rows = lines.drop(2).joinToString("") { row ->
                "<tr>" + splitRow(row).joinToString("") { "<td>$it</td>" } + "</tr>"
            }
            return "<table><thead><tr>$head</tr></thead><tbody>$rows</tbody></table>"
        }

        private fun escapeHtml(s: String): String =
            s.replace("&", "&amp;")
                .replace("<", "&lt;")
                .replace(">", "&gt;")
                .replace("\"", "&quot;")
    }
}

// MARK: - 嵌入展开（`![[甲]]`、`![[甲#节]]`，最多套三层，自己套自己就停）

data class EmbeddedNote(
    val path: String,
    val title: String,
    val anchor: String?,
    val body: String,
    val nested: List<EmbeddedNote> = emptyList(),
)

object EmbedResolver {
    const val MAX_DEPTH = 3

    fun resolveEmbeds(
        text: String,
        fromPath: String,
        catalog: Links.Catalog,
        readDoc: (String) -> String?,
    ): Map<Span, EmbeddedNote> =
        resolveRecursive(text, fromPath, catalog, readDoc, setOf(fromPath), 1)

    private fun resolveRecursive(
        text: String,
        fromPath: String,
        catalog: Links.Catalog,
        readDoc: (String) -> String?,
        visited: Set<String>,
        depth: Int,
    ): Map<Span, EmbeddedNote> {
        if (depth > MAX_DEPTH) return emptyMap()
        val about = analyze(text)
        val result = LinkedHashMap<Span, EmbeddedNote>()
        for (link in about.links) {
            if (link.kind != Link.Kind.EMBED || link.isExternal || link.target.isEmpty()) continue
            val targetPath = Links.resolve(link.target, fromPath, catalog).firstOrNull() ?: continue
            if (!Paths.isDoc(targetPath) || targetPath in visited) continue
            val rawTarget = readDoc(targetPath) ?: continue
            val extracted = extractSection(rawTarget, link.anchor)
            val nextVisited = visited + targetPath
            val nested = if (depth < MAX_DEPTH) {
                resolveRecursive(extracted, targetPath, catalog, readDoc, nextVisited, depth + 1).values.toList()
            } else {
                emptyList()
            }
            val title = analyze(rawTarget).title ?: Paths.stem(targetPath)
            result[link.range] = EmbeddedNote(targetPath, title, link.anchor, extracted, nested)
        }
        return result
    }

    fun extractSection(text: String, anchor: String?): String {
        val about = analyze(text)
        if (anchor.isNullOrEmpty()) {
            val start = about.front?.let { minOf(text.length, it.range.end + 1) } ?: 0
            return text.substring(start).trim()
        }
        if (anchor.startsWith("^")) {
            val blockId = anchor.drop(1)
            val block = about.blocks.firstOrNull { it.id == blockId } ?: return ""
            val slice = text.substring(block.range.start, block.range.end).trim()
            return slice.replace(Regex("\\s+\\^${Regex.escape(blockId)}$"), "").trim()
        }
        val idx = Links.heading(anchor, about.headings) ?: return ""
        val target = about.headings[idx]
        val start = target.range.start
        val endHeading = about.headings.drop(idx + 1).firstOrNull { it.level <= target.level }
        val end = endHeading?.range?.start ?: text.length
        return text.substring(start, end).trim()
    }
}

// MARK: - 附件盘点（嵌入、链接、HTML `<img>`/`<a>` 以及正在写而未落盘的草稿）

data class AttachmentUsage(
    val path: String,
    val size: Long,
    val isPicture: Boolean,
    val usedBy: List<String>,
) {
    val isUnused: Boolean get() = usedBy.isEmpty()
}

object AttachmentAudit {
    private val htmlAttrRegex = Regex("<(?:img|a|source|video|audio)\\b[^>]*?\\b(?:src|href)\\s*=\\s*[\"']([^\"']+)[\"']", RegexOption.IGNORE_CASE)

    fun scan(
        files: List<FileNode>,
        docTexts: Map<String, String>,
        openDrafts: Map<String, String> = emptyMap(),
    ): List<AttachmentUsage> {
        val attachmentNodes = files.filter { !it.isFolder && it.kind != FileNode.Kind.DOC && !it.isAside }
        if (attachmentNodes.isEmpty()) return emptyList()

        val mergedDocs = LinkedHashMap<String, String>(docTexts)
        mergedDocs.putAll(openDrafts)
        val allPaths = (attachmentNodes.map { it.path } + mergedDocs.keys).toSet()
        val catalog = Links.Catalog(allPaths)

        val references = HashMap<String, MutableSet<String>>()
        for ((docPath, text) in mergedDocs) {
            for (rawTarget in extractAllTargets(text)) {
                val decoded = runCatching { URLDecoder.decode(rawTarget, StandardCharsets.UTF_8.name()) }.getOrDefault(rawTarget)
                for (resolved in Links.resolve(decoded, docPath, catalog)) {
                    if (!Paths.isDoc(resolved)) {
                        references.getOrPut(resolved) { HashSet() }.add(docPath)
                    }
                }
            }
        }

        return attachmentNodes
            .sortedWith { a, b -> Natural.compare(a.path, b.path) }
            .map { node ->
                val users = references[node.path].orEmpty().sortedWith(Natural)
                AttachmentUsage(
                    path = node.path,
                    size = maxOf(0L, node.size),
                    isPicture = node.kind == FileNode.Kind.PICTURE,
                    usedBy = users,
                )
            }
    }

    private fun extractAllTargets(text: String): List<String> {
        val about = analyze(text)
        val out = about.links.filter { !it.isExternal && it.target.isNotEmpty() }.mapTo(ArrayList()) { it.target }
        for (match in htmlAttrRegex.findAll(text)) {
            val raw = match.groupValues[1].trim()
            if (raw.isNotEmpty() && !raw.contains("://") && !raw.startsWith("data:") && !raw.startsWith("#")) {
                out.add(raw.substringBefore('#'))
            }
        }
        return out
    }
}

// MARK: - FileLibrary 内部实现

internal suspend fun FileLibrary.scanAttachmentsInPlace(place: PlaceID, openDrafts: Map<DocID, String>): List<AttachmentUsage> {
    val tree = sites.records.catalog.tree(place).let { current ->
        if (current.isPartial) {
            sites.keeper.lookOnce(place)
            sites.records.catalog.tree(place)
        } else current
    }
    val allNodes = tree.files("")
    val rowList = sites.records.catalog.rows(place).values.toList()
    val docTexts = sites.folder(place).run { folder ->
        val map = LinkedHashMap<String, String>()
        for (row in rowList) {
            val bytes = runCatching { folder.read(row.path) }.getOrNull() ?: continue
            val text = decoded(bytes)?.text ?: continue
            map[row.path] = text
        }
        map
    }
    val draftByPath = LinkedHashMap<String, String>()
    for ((id, draft) in openDrafts) {
        val known = sites.records.catalog.known(id)
        if (known != null && known.place == place) {
            draftByPath[known.path] = draft
        }
    }
    return AttachmentAudit.scan(allNodes, docTexts, draftByPath)
}

internal suspend fun FileLibrary.moveDocAcrossPlaces(id: DocID, targetPlace: PlaceID, targetFolder: String): DocCard {
    val sourceRow = sites.records.catalog.row(id) ?: throw Docs.gone()
    if (sourceRow.place == targetPlace) {
        val dest = Paths.join(targetFolder, Paths.name(sourceRow.path))
        move(id, dest)
        return card(id) ?: throw Docs.gone()
    }

    val srcFiles = sites.writable(sourceRow.place)
    val dstFiles = sites.writable(targetPlace)
    val rawData = srcFiles.run { it.read(sourceRow.path) }
    val decodedDoc = decoded(rawData)
    val docText = decodedDoc?.text ?: String(rawData, StandardCharsets.UTF_8)
    val encoding = decodedDoc?.encoding ?: TextCodec.Encoding.UTF8
    val srcLinksCatalog = sites.records.catalog.links(sourceRow.place)
    val about = analyze(docText)

    class LocalAtt(val link: Link, val srcPath: String, val data: ByteArray)
    val localAttachments = ArrayList<LocalAtt>()
    for (link in about.links) {
        if (link.isExternal || link.target.isEmpty() || link.targetRange.isEmpty) continue
        val resolved = Links.resolve(link.target, sourceRow.path, srcLinksCatalog).firstOrNull() ?: continue
        if (Paths.isDoc(resolved)) continue
        val attBytes = runCatching { srcFiles.run { it.read(resolved) } }.getOrNull() ?: continue
        localAttachments.add(LocalAtt(link, resolved, attBytes))
    }

    val baseGoalDoc = Paths.check(Paths.join(targetFolder, Paths.name(sourceRow.path)))
    val newDocId = dstFiles.run { dstFolder ->
        val targetDocPath = Paths.numbered(baseGoalDoc).first { dstFolder.item(it) == null }
        val attFolder = Paths.join(Paths.folder(targetDocPath), "附件")
        var updatedText = docText

        for (entry in localAttachments.asReversed()) {
            val attGoal = Paths.check(Paths.join(attFolder, Paths.name(entry.srcPath)))
            val writtenAttPath = dstFolder.add(entry.data, attGoal)
            val verifiedAtt = dstFolder.read(writtenAttPath)
            if (!verifiedAtt.contentEquals(entry.data)) {
                throw Trouble(Trouble.Code.Other, "目标来源附件校验不一致，已中止搬移")
            }
            sites.records.note(writtenAttPath, entry.data, targetPlace, null, dstFolder)
            val rel = relativeDocLinkPath(targetDocPath, writtenAttPath)
            val currentLink = analyze(updatedText).links.firstOrNull { it.range == entry.link.range }
            if (currentLink != null) {
                val edits = runCatching { Edits.setTarget(currentLink, rel, updatedText) }.getOrNull()
                if (edits != null) {
                    updatedText = runCatching { Edits.apply(edits, updatedText) }.getOrDefault(updatedText)
                }
            }
        }

        val encodedOut = runCatching { TextCodec.encode(updatedText, encoding) }.getOrElse { updatedText.toByteArray(StandardCharsets.UTF_8) }
        val writtenDocPath = dstFolder.add(encodedOut, targetDocPath)
        val verifiedDoc = dstFolder.read(writtenDocPath)
        if (!verifiedDoc.contentEquals(encodedOut)) {
            throw Trouble(Trouble.Code.Other, "目标来源正文校验不一致，原文档未改动")
        }
        sites.records.note(writtenDocPath, encodedOut, targetPlace, null, dstFolder).id ?: throw Docs.gone()
    }
    sites.hub.docsChanged(targetPlace)
    sites.keeper.syncSoon(targetPlace)

    val remainingUsages = scanAttachmentsInPlace(sourceRow.place, emptyMap())
    trash(id)
    for (attPath in localAttachments.map { it.srcPath }.toSet()) {
        val otherUsers = remainingUsages.firstOrNull { it.path == attPath }?.usedBy?.filter { it != sourceRow.path }.orEmpty()
        if (otherUsers.isEmpty()) {
            runCatching { trash(attPath, sourceRow.place) }
        }
    }
    return sites.records.catalog.card(newDocId) ?: throw Docs.gone()
}

private fun relativeDocLinkPath(fromDocPath: String, toTargetPath: String): String {
    val fromFolder = Paths.folder(fromDocPath)
    val fromParts = if (fromFolder.isEmpty()) emptyList() else fromFolder.split('/')
    val toParts = toTargetPath.split('/')
    var common = 0
    while (common < fromParts.size && common < toParts.size - 1 && fromParts[common] == toParts[common]) {
        common++
    }
    val ups = List(fromParts.size - common) { ".." }
    val downs = toParts.drop(common)
    return (ups + downs).joinToString("/")
}

internal fun FileLibrary.computeMonthlyWritingStats(): List<MonthlyWriting> {
    val fmt = DateTimeFormatter.ofPattern("yyyy-MM", Locale.US).withZone(ZoneId.systemDefault())
    val buckets = LinkedHashMap<String, Pair<Int, Int>>()
    for (card in sites.records.catalog.cards()) {
        val key = fmt.format(card.modified)
        val cur = buckets[key] ?: (0 to 0)
        buckets[key] = (cur.first + card.words) to (cur.second + 1)
    }
    return buckets.keys.sorted().map { k ->
        val (w, d) = buckets.getValue(k)
        MonthlyWriting(k, w, d)
    }
}
