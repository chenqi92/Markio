package com.welape.markio.text

import java.util.Locale

/**
 * 从网页、Word、电子表格拷来的 HTML 转成干净的 Markdown。
 * 规则和用例在 `dialect/paste.json`。
 */
object HtmlPaste {
    fun toMarkdown(html: String): String {
        if (html.isEmpty()) return ""
        val cleaned = stripCommentsAndConditionals(html)
        val root = MiniDom.parse(cleaned)
        val ctx = Context()
        return renderBlocks(root.children, ctx).trim('\n')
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

    private class Context {
        var boldDepth = 0
        var italicDepth = 0
        var strikeDepth = 0
        var listDepth = 0
        var inTable = false
    }

    private val droppedTags = setOf(
        "script", "style", "head", "meta", "link", "title", "noscript", "template",
    )

    private val blockTags = setOf(
        "p", "div", "section", "article", "header", "footer", "main", "aside", "nav",
        "h1", "h2", "h3", "h4", "h5", "h6",
        "ul", "ol", "li", "blockquote", "pre", "table", "hr",
    )

    private fun isHidden(el: MiniDom.Element): Boolean {
        if ("hidden" in el.attrs) return true
        if (el.attrs["aria-hidden"]?.lowercase(Locale.ROOT) == "true") return true
        val style = el.attrs["style"]?.lowercase(Locale.ROOT) ?: return false
        for (decl in style.split(';')) {
            val parts = decl.split(':', limit = 2).map { it.trim() }
            if (parts.size == 2) {
                if (parts[0] == "display" && parts[1] == "none") return true
                if (parts[0] == "visibility" && parts[1] == "hidden") return true
            }
        }
        return false
    }

    private data class StyleFlags(val bold: Boolean, val italic: Boolean, val strike: Boolean)

    private fun styleFlags(el: MiniDom.Element): StyleFlags {
        val style = el.attrs["style"]?.lowercase(Locale.ROOT) ?: return StyleFlags(false, false, false)
        var (b, i, s) = Triple(false, false, false)
        for (decl in style.split(';')) {
            val parts = decl.split(':', limit = 2).map { it.trim() }
            if (parts.size != 2) continue
            val (k, v) = parts[0] to parts[1]
            when (k) {
                "font-weight" -> if (v == "bold" || v == "bolder" || (v.toIntOrNull() ?: 0) >= 600) b = true
                "font-style" -> if (v == "italic" || v == "oblique") i = true
                "text-decoration", "text-decoration-line" -> if (v.contains("line-through")) s = true
            }
        }
        return StyleFlags(b, i, s)
    }

    private fun isWordListParagraph(el: MiniDom.Element): Boolean =
        el.tag == "p" && el.attrs["class"]?.lowercase(Locale.ROOT)?.contains("msolistparagraph") == true

    private fun renderBlocks(nodes: List<MiniDom.Node>, ctx: Context): String {
        val chunks = ArrayList<Pair<String, Boolean>>()
        val inlineBuffer = ArrayList<MiniDom.Node>()

        fun flushInline() {
            if (inlineBuffer.isEmpty()) return
            val text = finalizeParagraphLine(renderInlines(inlineBuffer, ctx))
            inlineBuffer.clear()
            if (text.isNotEmpty()) chunks.add(text to false)
        }

        for (node in nodes) {
            when (node) {
                is MiniDom.Node.Text -> inlineBuffer.add(node)
                is MiniDom.Node.Elem -> {
                    val el = node.el
                    if (el.tag in droppedTags || isHidden(el)) continue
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
            if (idx > 0) {
                sb.append(if (chunks[idx - 1].second && chunk.second) "\n" else "\n\n")
            }
            sb.append(chunk.first)
        }
        return sb.toString()
    }

    private fun renderBlockElement(el: MiniDom.Element, ctx: Context): String? = when (el.tag) {
        "h1", "h2", "h3", "h4", "h5", "h6" -> {
            val level = el.tag.drop(1).toIntOrNull() ?: 1
            val content = finalizeParagraphLine(renderInlines(el.children, ctx), isHeading = true)
            if (content.isEmpty()) null else "#".repeat(level) + " " + content
        }
        "p" -> finalizeParagraphLine(renderInlines(el.children, ctx)).takeIf { it.isNotEmpty() }
        "div", "section", "article", "header", "footer", "main", "aside", "nav" -> renderBlocks(el.children, ctx)
        "hr" -> "---"
        "blockquote" -> {
            val inner = renderBlocks(el.children, ctx)
            if (inner.isEmpty()) null
            else inner.split('\n').joinToString("\n") { if (it.isEmpty()) ">" else "> $it" }
        }
        "pre" -> {
            val (codeText, lang) = extractPreCode(el)
            val body = if (codeText.endsWith("\n")) codeText.dropLast(1) else codeText
            val fence = backtickFence(body)
            "$fence$lang\n$body\n$fence"
        }
        "ul" -> renderList(el, ordered = false, ctx)
        "ol" -> renderList(el, ordered = true, ctx)
        "table" -> renderTable(el, ctx)
        else -> finalizeParagraphLine(renderInlines(el.children, ctx)).takeIf { it.isNotEmpty() }
    }

    private fun renderList(listEl: MiniDom.Element, ordered: Boolean, ctx: Context): String? {
        val startNum = if (ordered) (listEl.attrs["start"]?.toIntOrNull() ?: 1) else 1
        val lines = ArrayList<String>()
        var number = startNum
        val indent = "  ".repeat(ctx.listDepth)

        for (child in listEl.children) {
            val li = (child as? MiniDom.Node.Elem)?.el ?: continue
            if (li.tag != "li" || isHidden(li)) continue
            var checkboxPrefix = ""
            val inlineChildren = ArrayList<MiniDom.Node>()
            val nestedLists = ArrayList<MiniDom.Element>()

            for (sub in li.children) {
                if (sub is MiniDom.Node.Elem) {
                    val subEl = sub.el
                    if (subEl.tag in droppedTags || isHidden(subEl)) continue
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

            val marker = if (ordered) "$number. " else "- "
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
        return lines.takeIf { it.isNotEmpty() }?.joinToString("\n")
    }

    private fun renderTable(tableEl: MiniDom.Element, ctx: Context): String? {
        val rows = ArrayList<List<MiniDom.Element>>()
        collectTableRows(tableEl, rows)
        if (rows.isEmpty()) return null
        val colCount = rows.maxOfOrNull { it.size } ?: 0
        if (colCount <= 0) return null

        val prevInTable = ctx.inTable
        ctx.inTable = true
        try {
            fun formatRow(cells: List<MiniDom.Element>): String {
                val parts = ArrayList<String>(colCount)
                for (c in 0 until colCount) {
                    val raw = if (c < cells.size) renderInlines(cells[c].children, ctx) else ""
                    val normalized = collapseSpaces(raw).trim().replace("|", "\\|")
                    parts.add(" $normalized ")
                }
                return "|" + parts.joinToString("|") + "|"
            }

            val ruleLine = "|" + List(colCount) { " --- " }.joinToString("|") + "|"
            val outLines = ArrayList<String>(rows.size + 1)
            outLines.add(formatRow(rows[0]))
            outLines.add(ruleLine)
            for (row in rows.drop(1)) outLines.add(formatRow(row))
            return outLines.joinToString("\n")
        } finally {
            ctx.inTable = prevInTable
        }
    }

    private fun collectTableRows(el: MiniDom.Element, rows: MutableList<List<MiniDom.Element>>) {
        for (child in el.children) {
            val sub = (child as? MiniDom.Node.Elem)?.el ?: continue
            if (isHidden(sub)) continue
            if (sub.tag == "tr") {
                val cells = sub.children.mapNotNull { node ->
                    (node as? MiniDom.Node.Elem)?.el?.takeIf { (it.tag == "th" || it.tag == "td") && !isHidden(it) }
                }
                if (cells.isNotEmpty()) rows.add(cells)
            } else if (sub.tag == "thead" || sub.tag == "tbody" || sub.tag == "tfoot") {
                collectTableRows(sub, rows)
            }
        }
    }

    private fun extractPreCode(pre: MiniDom.Element): Pair<String, String> {
        var lang = extractLanguage(pre)
        val codeEl = pre.children.firstNotNullOfOrNull { (it as? MiniDom.Node.Elem)?.el?.takeIf { e -> e.tag == "code" } }
        if (codeEl != null) {
            if (lang.isEmpty()) lang = extractLanguage(codeEl)
            return plainRawText(codeEl.children) to lang
        }
        return plainRawText(pre.children) to lang
    }

    private fun extractLanguage(el: MiniDom.Element): String {
        val cls = el.attrs["class"] ?: return ""
        for (token in cls.split(Regex("\\s+"))) {
            if (token.startsWith("language-")) return token.removePrefix("language-")
            if (token.startsWith("lang-")) return token.removePrefix("lang-")
        }
        return ""
    }

    private fun plainRawText(nodes: List<MiniDom.Node>): String {
        val sb = StringBuilder()
        for (node in nodes) {
            when (node) {
                is MiniDom.Node.Text -> sb.append(node.text)
                is MiniDom.Node.Elem -> {
                    val el = node.el
                    if (el.tag in droppedTags || isHidden(el)) continue
                    if (el.tag == "br") sb.append('\n')
                    else sb.append(plainRawText(el.children))
                }
            }
        }
        return sb.toString()
    }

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

    private const val HARD_BREAK_SENTINEL = "\u0000BR\u0000"

    private fun renderInlines(nodes: List<MiniDom.Node>, ctx: Context): String {
        val sb = StringBuilder()
        for (node in nodes) {
            when (node) {
                is MiniDom.Node.Text -> sb.append(escapeInlineText(normalizeInlineWhitespace(node.text)))
                is MiniDom.Node.Elem -> {
                    if (node.el.tag !in droppedTags && !isHidden(node.el)) {
                        sb.append(renderInlineElement(node.el, ctx))
                    }
                }
            }
        }
        return sb.toString()
    }

    private fun renderInlineElement(el: MiniDom.Element, ctx: Context): String {
        val flags = styleFlags(el)
        return when (el.tag) {
            "br" -> if (ctx.inTable) " " else HARD_BREAK_SENTINEL
            "b", "strong" -> wrapInlineMarker("**", el, ctx.boldDepth > 0, ctx, { ctx.boldDepth++ }, { ctx.boldDepth-- })
            "i", "em" -> wrapInlineMarker("*", el, ctx.italicDepth > 0, ctx, { ctx.italicDepth++ }, { ctx.italicDepth-- })
            "s", "strike", "del" -> wrapInlineMarker("~~", el, ctx.strikeDepth > 0, ctx, { ctx.strikeDepth++ }, { ctx.strikeDepth-- })
            "u" -> {
                val inner = renderInlines(el.children, ctx)
                if (inner.isEmpty()) "" else "<u>$inner</u>"
            }
            "code" -> formatInlineCode(plainRawText(el.children))
            "a" -> {
                val inner = collapseSpaces(renderInlines(el.children, ctx)).trim()
                val rawHref = el.attrs["href"]?.trim().orEmpty()
                if (rawHref.isEmpty()) return inner
                val lower = rawHref.lowercase(Locale.ROOT)
                if (lower.startsWith("javascript:") || lower.startsWith("vbscript:") || lower.startsWith("data:text/html")) {
                    return inner
                }
                val unescapedInner = unescapeForComparison(inner)
                if (unescapedInner == rawHref && (lower.startsWith("http://") || lower.startsWith("https://") || lower.startsWith("mailto:"))) {
                    "<$rawHref>"
                } else if (inner.isEmpty()) {
                    rawHref
                } else {
                    "[$inner]($rawHref)"
                }
            }
            "img" -> {
                val src = el.attrs["src"]?.trim().orEmpty()
                if (src.isEmpty()) "" else "![${el.attrs["alt"].orEmpty().replace("]", "\\]")}]($src)"
            }
            else -> {
                var result = if (flags.bold && ctx.boldDepth == 0) {
                    wrapInlineMarker("**", el, false, ctx, { ctx.boldDepth++ }, { ctx.boldDepth-- })
                } else {
                    renderInlines(el.children, ctx)
                }
                if (flags.italic && ctx.italicDepth == 0) result = wrapTextWithMarker("*", result)
                if (flags.strike && ctx.strikeDepth == 0) result = wrapTextWithMarker("~~", result)
                result
            }
        }
    }

    private fun wrapInlineMarker(
        marker: String,
        el: MiniDom.Element,
        alreadyActive: Boolean,
        ctx: Context,
        enter: () -> Unit,
        exit: () -> Unit,
    ): String {
        enter()
        val inner = renderInlines(el.children, ctx)
        exit()
        return if (alreadyActive) inner else wrapTextWithMarker(marker, inner)
    }

    private fun wrapTextWithMarker(marker: String, text: String): String {
        if (text.isEmpty()) return ""
        val hasLeadSpace = text.first().isWhitespace()
        val hasTrailSpace = text.last().isWhitespace()
        val core = text.trim()
        if (core.isEmpty()) return if (hasLeadSpace || hasTrailSpace) " " else ""
        return (if (hasLeadSpace) " " else "") + marker + core + marker + (if (hasTrailSpace) " " else "")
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
        if (line.startsWith('#')) {
            var h = 0
            while (h < line.length && line[h] == '#') h++
            if (h <= 6 && (h == line.length || line[h] == ' ')) {
                return "\\$line"
            }
        }
        return line
    }
}

private object MiniDom {
    sealed interface Node {
        data class Text(val text: String) : Node
        data class Elem(val el: Element) : Node
    }

    class Element(
        val tag: String,
        val attrs: Map<String, String>,
        val children: MutableList<Node> = ArrayList(),
    )

    private val voidTags = setOf(
        "area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "param", "source", "track", "wbr",
    )

    fun parse(html: String): Element {
        if (html.isEmpty()) return Element("root", emptyMap())
        val units = Units(html)
        val stack = ArrayList<Element>()
        stack.add(Element("root", emptyMap()))
        var i = 0

        fun appendText(from: Int, to: Int) {
            if (from >= to) return
            val decoded = Entity.decode(units, from, to)
            if (decoded.isNotEmpty()) stack.last().children.add(Node.Text(decoded))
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
                val matchIdx = (stack.lastIndex downTo 1).firstOrNull { stack[it].tag == parsed.tag }
                if (matchIdx != null) {
                    while (stack.size > matchIdx) {
                        val finished = stack.removeAt(stack.lastIndex)
                        stack.last().children.add(Node.Elem(finished))
                    }
                }
                continue
            }

            if ((parsed.tag == "p" && stack.last().tag == "p") || (parsed.tag == "li" && stack.last().tag == "li")) {
                val finished = stack.removeAt(stack.lastIndex)
                stack.last().children.add(Node.Elem(finished))
            }

            if (parsed.tag == "script" || parsed.tag == "style") {
                val closeMarker = "</${parsed.tag}"
                val rest = units.string(i, units.count)
                val closeIdx = rest.indexOf(closeMarker, ignoreCase = true)
                val gtIdx = if (closeIdx >= 0) rest.indexOf('>', closeIdx + closeMarker.length) else -1
                i = if (gtIdx >= 0) i + gtIdx + 1 else units.count
                continue
            }

            val element = Element(parsed.tag, parsed.attrs)
            if (parsed.isSelfClosing || parsed.tag in voidTags) {
                stack.last().children.add(Node.Elem(element))
            } else {
                stack.add(element)
            }
        }

        while (stack.size > 1) {
            val finished = stack.removeAt(stack.lastIndex)
            stack.last().children.add(Node.Elem(finished))
        }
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
            if (units[p] == '>') return TagToken(tag, attrs, isClosing, isSelfClosing = false, next = p + 1)
            if (units[p] == '/' && p + 1 < units.count && units[p + 1] == '>') {
                return TagToken(tag, attrs, isClosing, isSelfClosing = true, next = p + 2)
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

    private fun isHtmlSpace(ch: Char): Boolean = ch == ' ' || ch == '\t' || ch == '\n' || ch == '\r' || ch == '\u000C'
}
