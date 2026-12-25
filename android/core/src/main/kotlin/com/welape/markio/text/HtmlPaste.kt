package com.welape.markio.text

import java.net.URLDecoder
import java.nio.charset.StandardCharsets
import java.util.Locale

/**
 * 从网页、剪藏、导入包、Word、电子表格转成干净的 Markdown。
 * 规则和共用用例在 `dialect/paste.json` 与 `intake/`。
 */
object HtmlPaste {
    data class Conversion(val markdown: String, val mergedCells: Int = 0)

    private val mathScriptRegex = Regex(
        """<script\b([^>]*?\btype\s*=\s*["']math/tex[^"']*["'][^>]*)>([\s\S]*?)</script>""",
        RegexOption.IGNORE_CASE,
    )

    fun toMarkdown(html: String, keepVisibilityHidden: Boolean = false): String =
        convert(html, keepVisibilityHidden).markdown

    fun convert(html: String, keepVisibilityHidden: Boolean = false): Conversion {
        if (html.isEmpty()) return Conversion("")
        val rescued = rescueMathScripts(html)
        val cleaned = stripCommentsAndConditionals(rescued)
        val root = MiniDom.parse(cleaned)
        val ctx = Context(keepVisibilityHidden)
        return Conversion(renderBlocks(root.children, ctx).trim('\n'), ctx.mergedCells)
    }

    private fun rescueMathScripts(src: String): String {
        if (!src.contains("math/tex", ignoreCase = true)) return src
        return mathScriptRegex.replace(src) { m ->
            val attrs = m.groupValues[1].lowercase(Locale.ROOT)
            val isDisplay = attrs.contains("mode=display") || attrs.contains("mode = display")
            val tex = m.groupValues[2].trim()
            val escaped = tex
                .replace("&", "&amp;")
                .replace("\"", "&quot;")
                .replace("<", "&lt;")
                .replace(">", "&gt;")
            "<markio-math data-display=\"${if (isDisplay) "1" else "0"}\" data-tex=\"$escaped\"></markio-math>"
        }
    }

    private fun stripCommentsAndConditionals(src: String): String {
        var out = src
        while (true) {
            val start = out.indexOf("<![if", ignoreCase = true)
            if (start < 0) break
            val end = out.indexOf("<![endif]>", start, ignoreCase = true)
            if (end >= 0) {
                out = out.removeRange(start, end + "<![endif]>".length)
            } else {
                val gt = out.indexOf('>', start)
                if (gt >= 0) out = out.removeRange(start, gt + 1) else break
            }
        }
        while (true) {
            val start = out.indexOf("<!--[if", ignoreCase = true)
            if (start < 0) break
            val end = out.indexOf("<![endif]-->", start, ignoreCase = true)
            if (end >= 0) {
                out = out.removeRange(start, end + "<![endif]-->".length)
            } else {
                val commentEnd = out.indexOf("-->", start)
                if (commentEnd >= 0) out = out.removeRange(start, commentEnd + 3) else break
            }
        }
        while (true) {
            val start = out.indexOf("<!--")
            if (start < 0) break
            val end = out.indexOf("-->", start + 4)
            out = if (end >= 0) out.removeRange(start, end + 3) else out.substring(0, start)
        }
        return out
    }

    private class Context(val keepVisibilityHidden: Boolean = false) {
        var boldDepth = 0
        var italicDepth = 0
        var strikeDepth = 0
        var highlightDepth = 0
        var listDepth = 0
        var inTable = false
        var mergedCells = 0
        var pictureSourceUrl: String? = null
    }

    private val droppedTags = setOf(
        "script", "style", "head", "meta", "link", "title", "noscript", "template",
    )

    private val blockTags = setOf(
        "html", "body", "en-note",
        "p", "div", "section", "article", "header", "footer", "main", "aside", "nav",
        "figure", "details", "dl",
        "h1", "h2", "h3", "h4", "h5", "h6",
        "ul", "ol", "li", "blockquote", "pre", "table", "hr",
    )

    private val codeNoiseClasses = setOf(
        "gutter", "lineno", "rouge-gutter", "lnt", "ln",
        "react-syntax-highlighter-line-number", "code-snippet__line-index",
        "hljs-button", "copy-button",
    )

    private fun classTokens(el: MiniDom.Element): List<String> =
        el.attrs["class"]?.trim()?.split(Regex("\\s+"))?.filter { it.isNotEmpty() }?.map { it.lowercase(Locale.ROOT) }.orEmpty()

    private fun hasClass(el: MiniDom.Element, name: String): Boolean =
        name.lowercase(Locale.ROOT) in classTokens(el)

    private fun isCodeNoise(el: MiniDom.Element): Boolean {
        if (el.tag == "button" || el.tag == "svg") return true
        return classTokens(el).any { it in codeNoiseClasses }
    }

    private fun isHidden(el: MiniDom.Element, keepVisibilityHidden: Boolean): Boolean {
        if ("hidden" in el.attrs) return true
        if (el.attrs["aria-hidden"]?.lowercase(Locale.ROOT) == "true") {
            if (!hasClass(el, "katex") && !hasClass(el, "katex-display") && el.tag != "mjx-container" && el.tag != "mjx-math") {
                return true
            }
        }
        val style = el.attrs["style"]?.lowercase(Locale.ROOT) ?: return false
        for (decl in style.split(';')) {
            val parts = decl.split(':', limit = 2).map { it.trim() }
            if (parts.size == 2) {
                if (parts[0] == "display" && parts[1] == "none") return true
                if (!keepVisibilityHidden && parts[0] == "visibility" && parts[1] == "hidden") return true
            }
        }
        return false
    }

    private data class StyleFlags(val bold: Boolean, val italic: Boolean, val strike: Boolean, val highlight: Boolean)

    private fun styleFlags(el: MiniDom.Element): StyleFlags {
        val style = el.attrs["style"]?.lowercase(Locale.ROOT) ?: return StyleFlags(false, false, false, false)
        var (b, i, s) = Triple(false, false, false)
        var h = false
        for (decl in style.split(';')) {
            val parts = decl.split(':', limit = 2).map { it.trim() }
            if (parts.size != 2) continue
            val (k, v) = parts[0] to parts[1]
            when (k) {
                "font-weight" -> if (v == "bold" || v == "bolder" || (v.toIntOrNull() ?: 0) >= 600) b = true
                "font-style" -> if (v == "italic" || v == "oblique") i = true
                "text-decoration", "text-decoration-line" -> if (v.contains("line-through")) s = true
                "background-color" -> if (el.tag == "span" && (v.contains("yellow") || v.contains("#ff") || v.contains("rgb(255, 24") || v.contains("rgb(254,"))) h = true
            }
        }
        return StyleFlags(b, i, s, h)
    }

    private fun isWordListParagraph(el: MiniDom.Element): Boolean =
        el.tag == "p" && el.attrs["class"]?.lowercase(Locale.ROOT)?.contains("msolistparagraph") == true

    private fun renderParagraphNodes(nodes: List<MiniDom.Node>, ctx: Context): String {
        var idx = 0
        while (idx < nodes.size) {
            val n = nodes[idx]
            if (n is MiniDom.Node.Text && n.text.isBlank()) {
                idx++
                continue
            }
            break
        }
        if (idx < nodes.size) {
            val first = nodes[idx]
            if (first is MiniDom.Node.Elem && first.el.tag == "input" && first.el.attrs["type"]?.lowercase(Locale.ROOT) == "checkbox") {
                val checked = "checked" in first.el.attrs
                val rest = finalizeParagraphLine(renderInlines(nodes.subList(idx + 1, nodes.size), ctx))
                return "- [${if (checked) "x" else " "}]" + (if (rest.isEmpty()) "" else " $rest")
            }
        }
        return finalizeParagraphLine(renderInlines(nodes, ctx))
    }

    private fun renderBlocks(nodes: List<MiniDom.Node>, ctx: Context): String {
        val chunks = ArrayList<Pair<String, Boolean>>()
        val inlineBuffer = ArrayList<MiniDom.Node>()

        fun flushInline() {
            if (inlineBuffer.isEmpty()) return
            val text = renderParagraphNodes(inlineBuffer, ctx)
            inlineBuffer.clear()
            if (text.isNotEmpty()) chunks.add(text to text.startsWith("- ["))
        }

        for (node in nodes) {
            when (node) {
                is MiniDom.Node.Text -> inlineBuffer.add(node)
                is MiniDom.Node.Elem -> {
                    val el = node.el
                    val math = extractMath(el)
                    if (math != null && math.second) {
                        flushInline()
                        if (math.first.isNotEmpty()) chunks.add("$$\n${math.first}\n$$" to false)
                        continue
                    }
                    if (el.tag in droppedTags || isCodeNoise(el) || isHidden(el, ctx.keepVisibilityHidden)) continue
                    if (el.tag in blockTags) {
                        flushInline()
                        if (isWordListParagraph(el)) {
                            val line = finalizeParagraphLine(renderInlines(el.children, ctx))
                            if (line.isNotEmpty()) chunks.add("- $line" to true)
                        } else {
                            val rendered = renderBlockElement(el, ctx)
                            if (!rendered.isNullOrEmpty()) chunks.add(rendered to false)
                        }
                    } else {
                        inlineBuffer.add(node)
                    }
                }
            }
        }
        flushInline()

        val sb = StringBuilder()
        for ((idx, chunk) in chunks.withIndex()) {
            if (idx > 0) sb.append(if (chunks[idx - 1].second && chunk.second) "\n" else "\n\n")
            sb.append(chunk.first)
        }
        return sb.toString()
    }

    private fun renderBlockElement(el: MiniDom.Element, ctx: Context): String? {
        extractHighlightedCodeBlock(el, ctx.keepVisibilityHidden)?.let { (code, lang) ->
            return formatFencedCode(code, lang)
        }
        return when (el.tag) {
            "h1", "h2", "h3", "h4", "h5", "h6" -> {
                val level = el.tag.drop(1).toIntOrNull() ?: 1
                val content = finalizeParagraphLine(renderInlines(el.children, ctx), isHeading = true)
                if (content.isEmpty()) null else "#".repeat(level) + " " + content
            }
            "p" -> renderParagraphNodes(el.children, ctx).takeIf { it.isNotEmpty() }
            "figure" -> renderFigure(el, ctx)
            "details" -> renderDetails(el, ctx)
            "dl" -> renderDefinitionList(el, ctx)
            "html", "body", "en-note", "div", "section", "article", "header", "footer", "main", "aside", "nav" -> renderBlocks(el.children, ctx)
            "hr" -> "---"
            "blockquote" -> {
                val inner = renderBlocks(el.children, ctx)
                if (inner.isEmpty()) null else inner.split('\n').joinToString("\n") { if (it.isEmpty()) ">" else "> $it" }
            }
            "pre" -> {
                val (codeText, lang) = extractPreCode(el, "", ctx.keepVisibilityHidden)
                formatFencedCode(codeText, lang)
            }
            "ul" -> renderList(el, ordered = false, ctx)
            "ol" -> renderList(el, ordered = true, ctx)
            "table" -> renderTable(el, ctx)
            else -> finalizeParagraphLine(renderInlines(el.children, ctx)).takeIf { it.isNotEmpty() }
        }
    }

    private fun formatFencedCode(codeText: String, lang: String): String {
        val body = if (codeText.endsWith("\n")) codeText.dropLast(1) else codeText
        val fence = backtickFence(body)
        return "$fence$lang\n$body\n$fence"
    }

    private fun renderFigure(el: MiniDom.Element, ctx: Context): String? {
        val bodyNodes = ArrayList<MiniDom.Node>()
        var captionText = ""
        for (child in el.children) {
            if (child is MiniDom.Node.Elem && child.el.tag == "figcaption") {
                captionText = finalizeParagraphLine(renderInlines(child.el.children, ctx))
            } else {
                bodyNodes.add(child)
            }
        }
        val body = renderBlocks(bodyNodes, ctx)
        if (body.isNotEmpty() && captionText.isNotEmpty()) return "$body\n\n*$captionText*"
        return body.ifEmpty { captionText.takeIf { it.isNotEmpty() }?.let { "*$it*" } }
    }

    private fun renderDetails(el: MiniDom.Element, ctx: Context): String? {
        var summaryText = ""
        val rest = ArrayList<MiniDom.Node>()
        for (child in el.children) {
            if (child is MiniDom.Node.Elem && child.el.tag == "summary" && summaryText.isEmpty()) {
                summaryText = finalizeParagraphLine(renderInlines(child.el.children, ctx), isHeading = true)
            } else {
                rest.add(child)
            }
        }
        val body = renderBlocks(rest, ctx)
        if (summaryText.isNotEmpty() && body.isNotEmpty()) return "**$summaryText**\n\n$body"
        if (summaryText.isNotEmpty()) return "**$summaryText**"
        return body.ifEmpty { null }
    }

    private fun renderDefinitionList(el: MiniDom.Element, ctx: Context): String? {
        val parts = ArrayList<String>()
        for (child in el.children) {
            val sub = (child as? MiniDom.Node.Elem)?.el ?: continue
            if (sub.tag == "dt") {
                val term = finalizeParagraphLine(renderInlines(sub.children, ctx), isHeading = true)
                if (term.isNotEmpty()) parts.add("**$term**")
            } else if (sub.tag == "dd") {
                val desc = renderBlocks(sub.children, ctx)
                if (desc.isNotEmpty()) parts.add(desc)
            }
        }
        return parts.takeIf { it.isNotEmpty() }?.joinToString("\n\n")
    }

    private fun renderList(listEl: MiniDom.Element, ordered: Boolean, ctx: Context): String? {
        val startNum = if (ordered) (listEl.attrs["start"]?.toIntOrNull() ?: 1) else 1
        val lines = ArrayList<String>()
        var number = startNum
        val indent = "  ".repeat(ctx.listDepth)

        for (child in listEl.children) {
            val li = (child as? MiniDom.Node.Elem)?.el ?: continue
            if (li.tag != "li" || isHidden(li, ctx.keepVisibilityHidden)) continue
            var checkboxPrefix = ""
            val inlineChildren = ArrayList<MiniDom.Node>()
            val nestedLists = ArrayList<MiniDom.Element>()

            for (sub in li.children) {
                if (sub is MiniDom.Node.Elem) {
                    val subEl = sub.el
                    if (subEl.tag in droppedTags || isHidden(subEl, ctx.keepVisibilityHidden)) continue
                    if (subEl.tag == "input" && subEl.attrs["type"]?.lowercase(Locale.ROOT) == "checkbox") {
                        val checked = "checked" in subEl.attrs && subEl.attrs["checked"]?.lowercase(Locale.ROOT) != "false"
                        checkboxPrefix = if (checked) "[x] " else "[ ] "
                        continue
                    }
                    if (subEl.tag == "ul" || subEl.tag == "ol") {
                        nestedLists.add(subEl)
                        continue
                    }
                }
                inlineChildren.add(sub)
            }

            val marker = if (ordered) "${number}. " else "- "
            number++
            val textPart = finalizeParagraphLine(renderInlines(inlineChildren, ctx))
            lines.add("$indent$marker$checkboxPrefix$textPart".trimEnd())

            ctx.listDepth++
            for (nested in nestedLists) {
                val subRendered = renderList(nested, ordered = nested.tag == "ol", ctx)
                if (!subRendered.isNullOrEmpty()) lines.add(subRendered)
            }
            ctx.listDepth--
        }
        return if (lines.isEmpty()) null else lines.joinToString("\n")
    }

    private fun renderTable(tableEl: MiniDom.Element, ctx: Context): String? {
        val rows = ArrayList<List<MiniDom.Element>>()
        collectTableRows(tableEl, ctx.keepVisibilityHidden, rows)
        if (rows.isEmpty()) return null

        val prevInTable = ctx.inTable
        ctx.inTable = true
        try {
            val grid = ArrayList<ArrayList<String>>()
            val occupied = HashSet<Int>()
            fun cellKey(r: Int, c: Int) = (r shl 16) or c
            fun setCell(r: Int, c: Int, v: String) {
                while (grid.size <= r) grid.add(ArrayList())
                while (grid[r].size <= c) grid[r].add("")
                grid[r][c] = v
            }

            var maxCols = 0
            for ((r, rowCells) in rows.withIndex()) {
                var col = 0
                for (cell in rowCells) {
                    while (cellKey(r, col) in occupied) {
                        setCell(r, col, "")
                        col++
                    }
                    val colspan = (cell.attrs["colspan"]?.trim()?.toIntOrNull() ?: 1).coerceIn(1, 64)
                    val rowspan = (cell.attrs["rowspan"]?.trim()?.toIntOrNull() ?: 1).coerceIn(1, 256)
                    if (colspan > 1 || rowspan > 1) ctx.mergedCells++
                    val raw = renderInlines(cell.children, ctx)
                    val normalized = collapseSpaces(raw).trim().replace("|", "\\|")
                    for (dr in 0 until rowspan) {
                        for (dc in 0 until colspan) {
                            occupied.add(cellKey(r + dr, col + dc))
                            setCell(r + dr, col + dc, if (dr == 0 && dc == 0) normalized else "")
                        }
                    }
                    col += colspan
                    maxCols = maxOf(maxCols, col)
                }
                while (cellKey(r, col) in occupied) {
                    col++
                    maxCols = maxOf(maxCols, col)
                }
            }
            if (maxCols <= 0 || grid.isEmpty()) return null

            fun formatGridRow(row: List<String>): String {
                val parts = ArrayList<String>(maxCols)
                for (c in 0 until maxCols) {
                    val text = row.getOrElse(c) { "" }
                    parts.add(" $text ")
                }
                return "|" + parts.joinToString("|") + "|"
            }

            val ruleLine = "|" + List(maxCols) { " --- " }.joinToString("|") + "|"
            val outLines = ArrayList<String>(grid.size + 1)
            outLines.add(formatGridRow(grid[0]))
            outLines.add(ruleLine)
            for (row in grid.drop(1)) outLines.add(formatGridRow(row))
            return outLines.joinToString("\n")
        } finally {
            ctx.inTable = prevInTable
        }
    }

    private fun collectTableRows(el: MiniDom.Element, keepVisibilityHidden: Boolean, rows: MutableList<List<MiniDom.Element>>) {
        for (child in el.children) {
            val sub = (child as? MiniDom.Node.Elem)?.el ?: continue
            if (isHidden(sub, keepVisibilityHidden)) continue
            if (sub.tag == "tr") {
                val cells = sub.children.mapNotNull { node ->
                    (node as? MiniDom.Node.Elem)?.el?.takeIf { (it.tag == "th" || it.tag == "td") && !isHidden(it, keepVisibilityHidden) }
                }
                if (cells.isNotEmpty()) rows.add(cells)
            } else if (sub.tag == "thead" || sub.tag == "tbody" || sub.tag == "tfoot") {
                collectTableRows(sub, keepVisibilityHidden, rows)
            }
        }
    }

    private fun extractHighlightedCodeBlock(el: MiniDom.Element, keepVisibilityHidden: Boolean): Pair<String, String>? {
        val tokens = classTokens(el)
        val isBox = (el.tag == "figure" || el.tag == "div") &&
            ("highlight" in tokens || "syntaxhighlighter" in tokens || tokens.any { it.startsWith("highlight-") })
        if (!isBox) return null
        val inherited = extractLanguage(el)
        val codeCell = findCodeTableCell(el)
        if (codeCell != null) {
            val pre = findFirstElement(codeCell, "pre")
            return if (pre != null) extractPreCode(pre, inherited, keepVisibilityHidden)
            else plainCodeText(codeCell.children, keepVisibilityHidden) to inherited
        }
        val pre = findFirstElement(el, "pre") ?: return null
        return extractPreCode(pre, inherited, keepVisibilityHidden)
    }

    private fun findCodeTableCell(root: MiniDom.Element): MiniDom.Element? {
        if (findFirstElement(root, "table") == null) return null
        val cells = ArrayList<MiniDom.Element>()
        fun walk(e: MiniDom.Element) {
            for (child in e.children) {
                val sub = (child as? MiniDom.Node.Elem)?.el ?: continue
                if (sub.tag == "td") {
                    val cls = classTokens(sub)
                    if ("code" in cls) {
                        cells.add(0, sub)
                        return
                    }
                    if ("lntd" in cls) cells.add(sub)
                }
                walk(sub)
            }
        }
        walk(root)
        val first = cells.firstOrNull()
        if (first != null && hasClass(first, "code")) return first
        return if (cells.size >= 2) cells.last() else null
    }

    private fun findFirstElement(root: MiniDom.Element, tag: String): MiniDom.Element? {
        for (child in root.children) {
            val sub = (child as? MiniDom.Node.Elem)?.el ?: continue
            if (sub.tag == tag) return sub
            findFirstElement(sub, tag)?.let { return it }
        }
        return null
    }

    private fun extractPreCode(pre: MiniDom.Element, inheritedLang: String, keepVisibilityHidden: Boolean): Pair<String, String> {
        var lang = extractLanguage(pre).ifEmpty { inheritedLang }
        val codeChildren = pre.children.mapNotNull { (it as? MiniDom.Node.Elem)?.el?.takeIf { e -> e.tag == "code" && !isCodeNoise(e) } }
        if (codeChildren.size > 1) {
            if (lang.isEmpty()) lang = extractLanguage(codeChildren[0])
            return codeChildren.joinToString("\n") { plainCodeText(it.children, keepVisibilityHidden) } to lang
        }
        val codeEl = codeChildren.firstOrNull()
        if (codeEl != null) {
            if (lang.isEmpty()) lang = extractLanguage(codeEl)
            return plainCodeText(codeEl.children, keepVisibilityHidden) to lang
        }
        return plainCodeText(pre.children, keepVisibilityHidden) to lang
    }

    private val plainLangAliases = setOf("text", "plaintext", "plain", "nohighlight", "none")

    private fun normalizeCodeLang(raw: String): String {
        val cleaned = raw.trim().lowercase(Locale.ROOT)
        return if (cleaned.isEmpty() || cleaned in plainLangAliases) "" else cleaned
    }

    private fun extractLanguage(el: MiniDom.Element): String {
        for (attr in listOf("data-lang", "data-language", "language")) {
            val norm = normalizeCodeLang(el.attrs[attr].orEmpty())
            if (norm.isNotEmpty()) return norm
        }
        val tokens = classTokens(el)
        for (token in tokens) {
            for (prefix in listOf("language-", "lang-", "highlight-source-", "highlight-")) {
                if (token.startsWith(prefix)) {
                    val norm = normalizeCodeLang(token.removePrefix(prefix))
                    if (norm.isNotEmpty()) return norm
                }
            }
            if (token.startsWith("code-snippet__") && token != "code-snippet__fix" && token != "code-snippet__line-index") {
                val norm = normalizeCodeLang(token.removePrefix("code-snippet__"))
                if (norm.isNotEmpty()) return norm
            }
        }
        val cls = el.attrs["class"].orEmpty()
        val brushIdx = cls.indexOf("brush:", ignoreCase = true)
        if (brushIdx >= 0) {
            val tail = cls.substring(brushIdx + 6).trimStart()
            val token = tail.takeWhile { it.isLetterOrDigit() || it == '-' || it == '+' || it == '#' }
            val norm = normalizeCodeLang(token)
            if (norm.isNotEmpty()) return norm
        }
        val hIdx = tokens.indexOf("highlight")
        if (hIdx >= 0 && hIdx + 1 < tokens.size) {
            val norm = normalizeCodeLang(tokens[hIdx + 1])
            if (norm.isNotEmpty()) return norm
        }
        return ""
    }

    private fun isCodeLineElement(el: MiniDom.Element): Boolean =
        "data-line" in el.attrs || ((el.tag == "span" || el.tag == "div") && hasClass(el, "line"))

    private fun plainCodeText(nodes: List<MiniDom.Node>, keepVisibilityHidden: Boolean): String {
        val sb = StringBuilder()
        var justEndedLineSpan = false
        for (node in nodes) {
            when (node) {
                is MiniDom.Node.Text -> {
                    val normalized = node.value.replace('\u00A0', ' ')
                    if (justEndedLineSpan && normalized.trim(' ', '\t', '\r', '\n').isEmpty() && normalized.contains('\n')) continue
                    if (justEndedLineSpan && normalized.isNotEmpty()) {
                        sb.append('\n')
                        justEndedLineSpan = false
                    }
                    sb.append(normalized)
                }
                is MiniDom.Node.Elem -> {
                    val el = node.el
                    if (el.tag in droppedTags || isCodeNoise(el) || isHidden(el, keepVisibilityHidden)) continue
                    if (el.tag == "br") {
                        sb.append('\n')
                        justEndedLineSpan = false
                    } else if (isCodeLineElement(el)) {
                        if (justEndedLineSpan) sb.append('\n')
                        sb.append(plainCodeText(el.children, keepVisibilityHidden))
                        justEndedLineSpan = true
                    } else {
                        if (justEndedLineSpan) {
                            sb.append('\n')
                            justEndedLineSpan = false
                        }
                        sb.append(plainCodeText(el.children, keepVisibilityHidden))
                    }
                }
            }
        }
        return sb.toString()
    }

    private fun plainRawText(nodes: List<MiniDom.Node>): String = plainCodeText(nodes, keepVisibilityHidden = true)

    private fun backtickFence(code: String): String {
        var maxTicks = 2
        var cur = 0
        for (ch in code) {
            if (ch == '`') {
                cur++
                maxTicks = maxOf(maxTicks, cur)
            } else {
                cur = 0
            }
        }
        return "`".repeat(maxTicks + 1)
    }

    // region 公式提取

    private fun extractMath(el: MiniDom.Element): Pair<String, Boolean>? {
        if (el.tag == "markio-math") {
            val tex = el.attrs["data-tex"]?.trim().orEmpty()
            return if (tex.isEmpty()) null else tex to (el.attrs["data-display"] == "1")
        }
        val isKatexDisplay = hasClass(el, "katex-display")
        if (isKatexDisplay || hasClass(el, "katex") || hasClass(el, "mwe-math-element")) {
            val tex = findMathAnnotation(el)
            if (!tex.isNullOrEmpty()) return tex to (isKatexDisplay || hasClass(el, "mwe-math-fallback-image-display"))
            val img = findFirstElement(el, "img")
            val alt = img?.attrs?.get("alt")?.trim().orEmpty()
            if (alt.isNotEmpty()) return alt to isKatexDisplay
        }
        if (el.tag == "mjx-container" || el.tag == "mjx-math") {
            val isDisplay = el.attrs["display"]?.lowercase(Locale.ROOT) == "true" || hasClass(el, "mathjax_display")
            firstNonEmptyAttr(el, listOf("data-latex", "data-tex", "data-math"))?.let { return it to isDisplay }
            findOutermostDataLatex(el)?.let { return it to isDisplay }
            findMathAnnotation(el)?.let { return it to isDisplay }
        }
        firstNonEmptyAttr(el, listOf("data-latex", "data-tex", "data-math"))?.let { direct ->
            val isDisplay = el.tag == "div" || el.attrs["display"]?.lowercase(Locale.ROOT) == "true"
            return direct to isDisplay
        }
        if (el.tag == "math") {
            val isDisplay = el.attrs["display"]?.lowercase(Locale.ROOT) == "block"
            el.attrs["alttext"]?.trim()?.takeIf { it.isNotEmpty() }?.let { return it to isDisplay }
            findMathAnnotation(el)?.let { return it to isDisplay }
        }
        if (el.tag == "img") {
            el.attrs["src"]?.let(::extractImageFormulaTex)?.let { return it to false }
            if (hasClass(el, "latex") || hasClass(el, "tex")) {
                el.attrs["alt"]?.trim()?.takeIf { it.isNotEmpty() }?.let { return it to false }
            }
        }
        return null
    }

    private fun firstNonEmptyAttr(el: MiniDom.Element, keys: List<String>): String? {
        for (k in keys) {
            val v = el.attrs[k]?.trim().orEmpty()
            if (v.isNotEmpty()) return v
        }
        return null
    }

    private fun findOutermostDataLatex(root: MiniDom.Element): String? {
        for (child in root.children) {
            val sub = (child as? MiniDom.Node.Elem)?.el ?: continue
            firstNonEmptyAttr(sub, listOf("data-latex", "data-tex", "data-math"))?.let { return it }
            findOutermostDataLatex(sub)?.let { return it }
        }
        return null
    }

    private fun findMathAnnotation(root: MiniDom.Element): String? {
        for (child in root.children) {
            val sub = (child as? MiniDom.Node.Elem)?.el ?: continue
            if (hasClass(sub, "katex-html")) continue
            if (sub.tag == "annotation") {
                val enc = sub.attrs["encoding"]?.lowercase(Locale.ROOT).orEmpty()
                if (enc.isEmpty() || enc.contains("tex")) {
                    val raw = plainRawText(sub.children).trim()
                    if (raw.isNotEmpty()) return raw
                }
            }
            findMathAnnotation(sub)?.let { return it }
        }
        return null
    }

    private fun extractImageFormulaTex(url: String): String? {
        val lower = url.lowercase(Locale.ROOT)
        if (!lower.contains("equation?") && !lower.contains("latex.php?") && !(lower.contains("cht=tx") && lower.contains("chl="))) {
            return null
        }
        val qIdx = url.indexOf('?')
        if (qIdx < 0) return null
        val query = url.substring(qIdx + 1).substringBefore('#')
        for (pair in query.split('&')) {
            val kv = pair.split('=', limit = 2)
            if (kv.size != 2) continue
            val key = kv[0].lowercase(Locale.ROOT)
            if (key == "tex" || key == "latex" || key == "chl") {
                val decoded = runCatching { URLDecoder.decode(kv[1], StandardCharsets.UTF_8) }.getOrDefault(kv[1]).trim()
                if (decoded.isNotEmpty()) return decoded
            }
        }
        return null
    }

    // endregion

    // region 懒加载图片与 WHATWG `srcset`

    private val lazyImgAttrs = listOf(
        "data-current-src", "currentsrc",
        "data-original", "data-original-src", "data-actualsrc", "data-src", "data-lazy-src", "data-url", "data-echo",
    )

    private fun isPlaceholderImageSrc(src: String): Boolean {
        val s = src.trim()
        if (s.isEmpty() || s.startsWith("about:")) return true
        val lower = s.lowercase(Locale.ROOT)
        if (lower.startsWith("data:image/gif;base64,r0lgod")) return true
        if (lower.startsWith("data:image/svg+xml") && s.length < 240) return true
        if (lower.startsWith("data:image/png;base64,ivborw0kggoaaaansuheugaaaaeaaaab")) return true
        return false
    }

    private fun normalizeImageUrl(raw: String): String {
        val s = raw.trim()
        return if (s.startsWith("//")) "https:$s" else s
    }

    private fun pickBestImageSrc(el: MiniDom.Element, pictureFallback: String?): String? {
        for (key in lazyImgAttrs) {
            val v = el.attrs[key]?.trim().orEmpty()
            if (v.isNotEmpty() && !isPlaceholderImageSrc(v)) return normalizeImageUrl(v)
        }
        val srcset = el.attrs["data-srcset"] ?: el.attrs["srcset"]
        if (srcset != null) {
            parseBestSrcsetUrl(srcset)?.let { return normalizeImageUrl(it) }
        }
        if (!pictureFallback.isNullOrEmpty()) return normalizeImageUrl(pictureFallback)
        val src = el.attrs["src"]?.trim().orEmpty()
        return if (src.isNotEmpty()) normalizeImageUrl(src) else null
    }

    fun parseBestSrcsetUrl(srcset: String): String? {
        val n = srcset.length
        var i = 0
        fun isSpace(c: Char) = c == ' ' || c == '\t' || c == '\n' || c == '\r' || c == '\u000C'
        var bestUrl: String? = null
        var bestScore = -1.0

        while (i < n) {
            while (i < n && (isSpace(srcset[i]) || srcset[i] == ',')) i++
            if (i >= n) break
            val urlStart = i
            while (i < n && !isSpace(srcset[i])) i++
            var url = srcset.substring(urlStart, i)
            var endedWithComma = false
            while (url.endsWith(",")) {
                url = url.dropLast(1)
                endedWithComma = true
            }
            var descriptor = ""
            if (!endedWithComma) {
                while (i < n && isSpace(srcset[i])) i++
                val descStart = i
                var parenDepth = 0
                while (i < n) {
                    val c = srcset[i]
                    if (c == '(') parenDepth++
                    else if (c == ')' && parenDepth > 0) parenDepth--
                    else if (c == ',' && parenDepth == 0) {
                        i++
                        break
                    }
                    i++
                }
                val descEnd = if (i > descStart && srcset[i - 1] == ',') i - 1 else i
                descriptor = srcset.substring(descStart, descEnd).trim()
            }
            if (url.isEmpty() || isPlaceholderImageSrc(url)) continue
            var score = 1.0
            val firstToken = descriptor.split(Regex("\\s+")).firstOrNull()?.lowercase(Locale.ROOT).orEmpty()
            if (firstToken.endsWith("w")) {
                firstToken.dropLast(1).toDoubleOrNull()?.let { score = it * 1000.0 }
            } else if (firstToken.endsWith("x")) {
                firstToken.dropLast(1).toDoubleOrNull()?.let { score = it }
            }
            if (score >= bestScore) {
                bestScore = score
                bestUrl = url
            }
        }
        return bestUrl
    }

    // endregion

    private const val HARD_BREAK_SENTINEL = "\u0000BR\u0000"

    private val cjkBoundaryPunct = setOf('：', '；', '，', '。', '！', '？', '、', '）', '】', '》', '”', '’')

    private fun renderInlines(nodes: List<MiniDom.Node>, ctx: Context): String {
        val pieces = ArrayList<String>()
        for (node in nodes) {
            when (node) {
                is MiniDom.Node.Text -> {
                    val piece = escapeInlineText(normalizeInlineWhitespace(node.value))
                    if (piece.isNotEmpty()) pieces.add(piece)
                }
                is MiniDom.Node.Elem -> {
                    val el = node.el
                    val math = extractMath(el)
                    if (math != null) {
                        if (math.first.isNotEmpty()) pieces.add(if (math.second) "$$${math.first}$$" else "$${math.first}$")
                        continue
                    }
                    if (el.tag !in droppedTags && !isCodeNoise(el) && !isHidden(el, ctx.keepVisibilityHidden)) {
                        val piece = renderInlineElement(el, ctx)
                        if (piece.isNotEmpty()) pieces.add(piece)
                    }
                }
            }
        }
        return fixCjkEmphasisBoundaries(pieces)
    }

    private fun fixCjkEmphasisBoundaries(pieces: MutableList<String>): String {
        if (pieces.isEmpty()) return ""
        for (idx in 0 until pieces.size - 1) {
            val cur = pieces[idx]
            val nxt = pieces[idx + 1]
            if (nxt.isEmpty() || nxt[0].isWhitespace()) continue
            for (marker in listOf("**", "*")) {
                if (cur.startsWith(marker) && cur.endsWith(marker) && cur.length > marker.length * 2 + 1) {
                    if (marker == "**" || !cur.startsWith("**")) {
                        val lastInner = cur[cur.length - marker.length - 1]
                        if (lastInner in cjkBoundaryPunct) {
                            pieces[idx] = cur.substring(0, cur.length - marker.length - 1) + marker + lastInner
                            break
                        }
                    }
                }
            }
        }
        return pieces.joinToString("")
    }

    private fun renderInlineElement(el: MiniDom.Element, ctx: Context): String {
        val flags = styleFlags(el)
        return when (el.tag) {
            "br" -> if (ctx.inTable) " " else HARD_BREAK_SENTINEL
            "b", "strong" -> wrapInlineMarker("**", el, ctx.boldDepth > 0, ctx, { it.boldDepth++ }, { it.boldDepth-- })
            "i", "em" -> wrapInlineMarker("*", el, ctx.italicDepth > 0, ctx, { it.italicDepth++ }, { it.italicDepth-- })
            "s", "strike", "del" -> wrapInlineMarker("~~", el, ctx.strikeDepth > 0, ctx, { it.strikeDepth++ }, { it.strikeDepth-- })
            "mark" -> wrapInlineMarker("==", el, ctx.highlightDepth > 0, ctx, { it.highlightDepth++ }, { it.highlightDepth-- })
            "u" -> {
                val inner = renderInlines(el.children, ctx)
                if (inner.isEmpty()) "" else "<u>$inner</u>"
            }
            "code" -> formatInlineCode(plainRawText(el.children))
            "picture" -> {
                var bestSource: String? = null
                for (child in el.children) {
                    val sub = (child as? MiniDom.Node.Elem)?.el ?: continue
                    if (sub.tag == "source") {
                        val srcset = sub.attrs["srcset"] ?: sub.attrs["data-srcset"]
                        if (srcset != null) {
                            bestSource = parseBestSrcsetUrl(srcset)
                            if (bestSource != null) break
                        }
                    }
                }
                val prev = ctx.pictureSourceUrl
                ctx.pictureSourceUrl = bestSource
                val rendered = renderInlines(el.children, ctx)
                ctx.pictureSourceUrl = prev
                rendered
            }
            "a" -> {
                val inner = collapseSpaces(renderInlines(el.children, ctx)).trim()
                val rawHref = el.attrs["href"]?.trim().orEmpty()
                if (rawHref.isEmpty()) {
                    inner
                } else {
                    val lower = rawHref.lowercase(Locale.ROOT)
                    if (lower.startsWith("javascript:") || lower.startsWith("vbscript:") || lower.startsWith("data:text/html")) {
                        inner
                    } else if (unescapeForComparison(inner) == rawHref && (lower.startsWith("http://") || lower.startsWith("https://") || lower.startsWith("mailto:"))) {
                        "<$rawHref>"
                    } else if (inner.isEmpty()) {
                        rawHref
                    } else {
                        "[$inner]($rawHref)"
                    }
                }
            }
            "img" -> {
                val src = pickBestImageSrc(el, ctx.pictureSourceUrl).orEmpty()
                if (src.isEmpty()) ""
                else {
                    val alt = el.attrs["alt"].orEmpty().replace("]", "\\]")
                    "![$alt]($src)"
                }
            }
            else -> {
                var result = if (flags.bold && ctx.boldDepth == 0) {
                    wrapInlineMarker("**", el, false, ctx, { it.boldDepth++ }, { it.boldDepth-- })
                } else {
                    renderInlines(el.children, ctx)
                }
                if (flags.italic && ctx.italicDepth == 0) result = wrapTextWithMarker("*", result)
                if (flags.strike && ctx.strikeDepth == 0) result = wrapTextWithMarker("~~", result)
                if (flags.highlight && ctx.highlightDepth == 0) result = wrapTextWithMarker("==", result)
                result
            }
        }
    }

    private fun wrapInlineMarker(
        marker: String,
        el: MiniDom.Element,
        alreadyActive: Boolean,
        ctx: Context,
        enter: (Context) -> Unit,
        exit: (Context) -> Unit,
    ): String {
        enter(ctx)
        val inner = renderInlines(el.children, ctx)
        exit(ctx)
        return if (alreadyActive) inner else wrapTextWithMarker(marker, inner)
    }

    private fun wrapTextWithMarker(marker: String, text: String): String {
        if (text.isEmpty()) return ""
        val hasLead = text.first().isWhitespace()
        val hasTrail = text.last().isWhitespace()
        val core = text.trim()
        if (core.isEmpty()) return if (hasLead || hasTrail) " " else ""
        return (if (hasLead) " " else "") + marker + core + marker + (if (hasTrail) " " else "")
    }

    private fun formatInlineCode(code: String): String {
        if (code.isEmpty()) return ""
        var maxRun = 0
        var cur = 0
        for (ch in code) {
            if (ch == '`') {
                cur++
                maxRun = maxOf(maxRun, cur)
            } else {
                cur = 0
            }
        }
        val ticks = "`".repeat(maxRun + 1)
        val needsSpace = code.startsWith('`') || code.endsWith('`')
        return if (needsSpace) "$ticks $code $ticks" else "$ticks$code$ticks"
    }

    private fun normalizeInlineWhitespace(raw: String): String {
        val sb = StringBuilder(raw.length)
        var prevSpace = false
        for (ch in raw) {
            if (ch == ' ' || ch == '\t' || ch == '\n' || ch == '\r' || ch == '\u00A0') {
                if (!prevSpace) {
                    sb.append(' ')
                    prevSpace = true
                }
            } else {
                sb.append(ch)
                prevSpace = false
            }
        }
        return sb.toString()
    }

    private fun escapeInlineText(text: String): String {
        val sb = StringBuilder(text.length + 8)
        for (ch in text) {
            when (ch) {
                '\\' -> sb.append("\\\\")
                '*' -> sb.append("\\*")
                '[' -> sb.append("\\[")
                ']' -> sb.append("\\]")
                '<' -> sb.append("\\<")
                else -> sb.append(ch)
            }
        }
        return sb.toString()
    }

    private fun unescapeForComparison(s: String): String =
        s.replace("\\*", "*")
            .replace("\\[", "[")
            .replace("\\]", "]")
            .replace("\\<", "<")
            .replace("\\\\", "\\")

    private fun collapseSpaces(s: String): String {
        val sb = StringBuilder(s.length)
        var prevSpace = false
        for (ch in s) {
            if (ch == ' ') {
                if (!prevSpace) {
                    sb.append(' ')
                    prevSpace = true
                }
            } else {
                sb.append(ch)
                prevSpace = false
            }
        }
        return sb.toString()
    }

    private fun finalizeParagraphLine(raw: String, isHeading: Boolean = false): String {
        val segments = raw.split(HARD_BREAK_SENTINEL)
        val cleaned = segments.map { seg ->
            val collapsed = collapseSpaces(seg).trim(' ')
            if (isHeading) collapsed else escapeLineLeadingTriggers(collapsed)
        }
        return cleaned.joinToString(if (isHeading) " " else "  \n")
    }

    private fun escapeLineLeadingTriggers(line: String): String {
        if (line.isEmpty()) return line
        var d = 0
        while (d < line.length && line[d] in '0'..'9') d++
        if (d > 0 && d + 1 < line.length && line[d] == '.' && line[d + 1] == ' ') {
            return line.substring(0, d) + "\\." + line.substring(d + 1)
        }
        if (line.startsWith("- ") || line.startsWith("+ ") || line.startsWith("> ")) {
            return "\\$line"
        }
        if (line[0] == '#') {
            var h = 0
            while (h < line.length && line[h] == '#') h++
            if (h <= 6 && (h == line.length || line[h] == ' ')) return "\\$line"
        }
        return line
    }
}

internal object MiniDom {
    sealed interface Node {
        data class Text(val value: String) : Node {
            val text: String get() = value
        }
        data class Elem(val el: Element) : Node
    }

    class Element(val tag: String, val attrs: Map<String, String>, initialChildren: List<Node> = emptyList()) {
        val children = ArrayList<Node>(initialChildren)
    }

    private val voidTags = setOf(
        "area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "param", "source", "track", "wbr",
    )

    fun parse(html: String): Element {
        val root = Element("root", emptyMap())
        if (html.isEmpty()) return root
        val units = Units(html)
        val stack = ArrayList<Element>()
        stack.add(root)
        var i = 0

        fun appendText(from: Int, to: Int) {
            if (from >= to) return
            val decoded = Entity.decode(units, from, to)
            if (decoded.isNotEmpty()) stack[stack.size - 1].children.add(Node.Text(decoded))
        }

        fun popTop() {
            if (stack.size <= 1) return
            val finished = stack.removeAt(stack.size - 1)
            stack[stack.size - 1].children.add(Node.Elem(finished))
        }

        while (i < units.count) {
            val lt = units.find('<', i, units.count)
            if (lt < 0) {
                appendText(i, units.count)
                break
            }
            appendText(i, lt)

            if (lt + 1 < units.count && (units[lt + 1] == '!' || units[lt + 1] == '?')) {
                val gt = units.find('>', lt + 2, units.count)
                if (gt >= 0) {
                    i = gt + 1
                    continue
                } else {
                    break
                }
            }

            val parsed = readTag(units, lt)
            if (parsed == null) {
                appendText(lt, lt + 1)
                i = lt + 1
                continue
            }
            i = parsed.next

            if (parsed.isClosing) {
                val matchIdx = (stack.size - 1 downTo 1).firstOrNull { stack[it].tag == parsed.tag }
                if (matchIdx != null) {
                    while (stack.size > matchIdx) popTop()
                }
                continue
            }

            val topTag = stack[stack.size - 1].tag
            if ((parsed.tag == "p" && topTag == "p") || (parsed.tag == "li" && topTag == "li")) {
                popTop()
            } else if ((parsed.tag == "td" || parsed.tag == "th") && (topTag == "td" || topTag == "th")) {
                popTop()
            } else if (parsed.tag == "tr") {
                if (stack[stack.size - 1].tag == "td" || stack[stack.size - 1].tag == "th") popTop()
                if (stack[stack.size - 1].tag == "tr") popTop()
            }

            if (parsed.tag == "script" || parsed.tag == "style") {
                val closeMarker = "</${parsed.tag}"
                val rest = units.string(i, units.count)
                val closeIdx = rest.indexOf(closeMarker, ignoreCase = true)
                if (closeIdx >= 0) {
                    val gtIdx = rest.indexOf('>', closeIdx + closeMarker.length)
                    i = if (gtIdx >= 0) i + gtIdx + 1 else units.count
                } else {
                    i = units.count
                }
                continue
            }

            val element = Element(parsed.tag, parsed.attrs)
            if (parsed.isSelfClosing || parsed.tag in voidTags) {
                stack[stack.size - 1].children.add(Node.Elem(element))
            } else {
                stack.add(element)
            }
        }

        while (stack.size > 1) popTop()
        return stack[0]
    }

    private class TagToken(
        val tag: String,
        val attrs: Map<String, String>,
        val isClosing: Boolean,
        val isSelfClosing: Boolean,
        val next: Int,
    )

    private fun readTag(units: Units, lt: Int): TagToken? {
        var p = lt + 1
        if (p >= units.count) return null
        var isClosing = false
        if (units[p] == '/') {
            isClosing = true
            p++
        }
        val nameStart = p
        while (p < units.count && isTagNameChar(units[p], first = p == nameStart)) p++
        if (p <= nameStart) return null
        val tag = units.string(nameStart, p).lowercase(Locale.ROOT)
        val attrs = LinkedHashMap<String, String>()

        while (p < units.count) {
            while (p < units.count && isHtmlSpace(units[p])) p++
            if (p >= units.count) return null
            if (units[p] == '>') return TagToken(tag, attrs, isClosing, false, p + 1)
            if (units[p] == '/' && p + 1 < units.count && units[p + 1] == '>') {
                return TagToken(tag, attrs, isClosing, true, p + 2)
            }
            val attrStart = p
            while (p < units.count && !isHtmlSpace(units[p]) && units[p] != '=' && units[p] != '>' && units[p] != '/') p++
            if (p == attrStart) {
                p++
                continue
            }
            val attrName = units.string(attrStart, p).lowercase(Locale.ROOT)
            while (p < units.count && isHtmlSpace(units[p])) p++
            var attrVal = ""
            if (p < units.count && units[p] == '=') {
                p++
                while (p < units.count && isHtmlSpace(units[p])) p++
                if (p < units.count && (units[p] == '"' || units[p] == '\'')) {
                    val quote = units[p++]
                    val valStart = p
                    while (p < units.count && units[p] != quote) p++
                    attrVal = Entity.decode(units, valStart, p)
                    if (p < units.count) p++
                } else {
                    val valStart = p
                    while (p < units.count && !isHtmlSpace(units[p]) && units[p] != '>') p++
                    attrVal = Entity.decode(units, valStart, p)
                }
            }
            attrs[attrName] = attrVal
        }
        return null
    }

    private fun isTagNameChar(ch: Char, first: Boolean): Boolean {
        val isAlpha = ch in 'A'..'Z' || ch in 'a'..'z'
        return if (first) isAlpha else isAlpha || ch in '0'..'9' || ch == '-' || ch == ':'
    }

    private fun isHtmlSpace(ch: Char): Boolean =
        ch == ' ' || ch == '\t' || ch == '\n' || ch == '\r' || ch == '\u000C'
}
