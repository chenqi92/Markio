package com.welape.markio.text

import com.welape.markio.math.Formula
import com.welape.markio.math.WebMath

/**
 * 一篇文档写成网页的正文，标签和类名与服务端发布出去的一样，用的是同一份样式。
 *
 * 账号块不写进来。直接写在文档里的 HTML 只留认得的标签，属性、脚本都不带。
 */
class WebPage(
    words: String,
    /** 图从哪里来，不给就只写说明。 */
    internal val picture: (String) -> Sight? = { null },
    /** 图表画成的 `<svg>`，不给就放原文。 */
    internal val diagram: (String) -> String? = { null },
    /** 站外的图留不留着地址。 */
    internal val keepsRemote: Boolean = true,
) {
    /** 一张图放进网页里是什么：图片的地址，或者一段 `<svg>`。 */
    sealed interface Sight {
        class Address(val url: String) : Sight
        class Drawing(val svg: String) : Sight
    }

    private val document = Document(words)
    private val anchors: List<String>
    private val index: HeadingIndex

    init {
        val headings = analyze(words).headings
        anchors = headings.map { it.anchor }
        index = HeadingIndex(headings)
    }

    internal val chunks get() = document.chunks
    internal fun text(at: Int) = document.text.part(document.starts[at], chunks[at].length)
    internal fun anchor(number: Int) = anchors.getOrNull(number)
    internal fun anchor(name: String) = index.find(name)?.let(anchors::get)

    fun body(): String = WebPen(this).write()

    /** 里面用到的图和图表，先备好了再写。 */
    class Needs(val pictures: List<String>, val diagrams: List<String>)

    companion object {
        fun needs(words: String): Needs {
            val page = WebPage(words)
            val (pictures, diagrams) = LinkedHashSet<String>() to LinkedHashSet<String>()
            for ((at, chunk) in page.chunks.withIndex()) {
                val own = page.text(at)
                chunk.links.mapNotNullTo(pictures) { it.picture }
                for (node in chunk.nodes) if (node.kind == Kind.DIAGRAM && fence(node, own).first == "mermaid") diagrams += chunk.words(node, own).string()
            }
            return Needs(pictures.toList(), diagrams.toList())
        }

        /** 围栏后面写的：什么语言，还说了什么。 */
        internal fun fence(node: Node, text: Units): Pair<String, String> {
            val mark = text[node.start]
            if (mark != '`' && mark != '~') return "" to ""
            val from = node.start + text.run(mark, node.start)
            var to = from
            while (to < text.count && !text[to].isNewline) to++
            val info = Entity.unescape(text, from, to).trimmed()
            return info.takeWhile { it != ' ' && it != '\t' && it != '{' }.lowered() to info
        }
    }
}

/** 放进标签中间。 */
val String.webSafe get() = buildString(length) {
    for (unit in this@webSafe) when (unit) { '&' -> append("&amp;"); '<' -> append("&lt;"); '>' -> append("&gt;"); '"' -> append("&quot;"); else -> append(unit) }
}

/** 从头到尾写一遍。节点排成一列，走到哪里该关哪些标签记在 `frames` 里，套得再深也不用递归。 */
private class WebPen(private val page: WebPage) {
    /** `isTight` 是里面的段落不用 `<p>`，`opened` 是里面用户自己开的、还没关的标签。 */
    private class Frame(val stop: Int, val end: String, val isTight: Boolean = false) { val opened = ArrayList<String>(0) }

    /** 一条脚注，写在哪一块的哪个节点。 */
    private class Note(val name: String, val chunk: Int, val node: Int)

    private var chunk = Chunk()
    private var chunkIndex = 0
    private var text = Units("")
    private val out = StringBuilder()
    private val frames = ArrayList<Frame>()
    private var heading = 0

    /** 脚注按第一次用到的先后编号。 */
    private val notes = ArrayList<Note>()
    private val uses = HashMap<String, Int>()
    private var links = 0
    private val nodeIds = HashMap<Int, String>()
    private val knownBlockIds = HashSet<String>()

    private fun key(c: Int, n: Int): Int = (c shl 20) or n

    private fun scanBlockIds() {
        class Box(val idx: Int, val stop: Int, val kind: Kind, val isTight: Boolean)
        var lastChunk = -1
        var lastNode = -1
        var lastIsHeading = false
        for (c in page.chunks.indices) {
            val ch = page.chunks[c]
            val local = page.text(c)
            val stack = ArrayList<Box>()
            for (i in ch.nodes.indices) {
                while (stack.isNotEmpty() && stack.last().stop <= i) {
                    val popped = stack.removeAt(stack.size - 1)
                    lastChunk = c
                    lastNode = popped.idx
                    lastIsHeading = popped.kind == Kind.HEADING
                }
                val node = ch.nodes[i]
                when (node.kind) {
                    Kind.LIST -> {
                        enter(c)
                        stack.add(Box(i, node.stop, node.kind, isTight(i)))
                    }
                    Kind.QUOTE, Kind.CALLOUT, Kind.PARAGRAPH, Kind.HEADING, Kind.TABLE, Kind.CODE, Kind.INDENTED, Kind.MATH, Kind.DIAGRAM ->
                        stack.add(Box(i, node.stop, node.kind, false))
                    Kind.ITEM, Kind.TASK -> {
                        val parentTight = stack.lastOrNull()?.let { it.kind == Kind.LIST && it.isTight } ?: false
                        stack.add(Box(i, node.stop, node.kind, parentTight))
                    }
                    Kind.BLOCK_ID_SPAN -> {
                        val raw = ch.words(node, local).string()
                        if (raw.isEmpty()) continue
                        val full = "^$raw"
                        knownBlockIds.add(full)
                        var target = -1
                        val top = stack.lastOrNull()
                        if (top != null && top.kind == Kind.PARAGRAPH) {
                            target = if (stack.size >= 2 && stack[stack.size - 2].isTight) stack[stack.size - 2].idx else top.idx
                        }
                        if (target >= 0) nodeIds.putIfAbsent(key(c, target), full)
                    }
                    Kind.BLOCK_ID -> {
                        val raw = ch.names[node.from]
                        if (raw.isEmpty()) continue
                        val full = "^$raw"
                        knownBlockIds.add(full)
                        if (lastChunk >= 0 && !lastIsHeading) nodeIds.putIfAbsent(key(lastChunk, lastNode), full)
                    }
                    else -> {}
                }
            }
            while (stack.isNotEmpty()) {
                val popped = stack.removeAt(stack.size - 1)
                lastChunk = c
                lastNode = popped.idx
                lastIsHeading = popped.kind == Kind.HEADING
            }
        }
    }

    private fun idAttr(at: Int): String = nodeIds[key(chunkIndex, at)]?.let { " id=\"${it.webSafe}\"" }.orEmpty()

    fun write(): String {
        scanBlockIds()
        // 垫在最底下的一层，放用户写在最外面的标签。
        frames += Frame(Int.MAX_VALUE, "")
        for (at in page.chunks.indices) {
            enter(at)
            walk(0, chunk.nodes.size)
        }
        shut(0)
        footnotes()
        return out.toString()
    }

    private fun enter(at: Int) {
        chunkIndex = at
        chunk = page.chunks[at]
        text = page.text(at)
    }

    private fun walk(from: Int, to: Int) {
        val bottom = frames.size
        var at = from
        while (at < to) {
            while (frames.size > bottom && frames.last().stop <= at) pop()
            at = visit(at)
        }
        while (frames.size > bottom) pop()
    }

    private fun pop() {
        shut(0)
        val frame = frames.removeAt(frames.size - 1)
        if (frame.end == "</a>") links--
        out.append(frame.end)
    }

    /** 用户自己开了没关的标签，在这一层里都关上。 */
    private fun shut(count: Int) {
        val opened = frames.last().opened
        while (opened.size > count) out.append("</${opened.removeAt(opened.size - 1)}>")
    }

    // region 写标签

    private fun line() { if (out.isNotEmpty() && out.last() != '\n') out.append('\n') }

    private fun block(at: Int, open: String, end: String, isTight: Boolean = false) {
        line()
        out.append(open)
        frames += Frame(chunk.nodes[at].stop, end + "\n", isTight)
    }

    private fun inline(at: Int, tag: String) {
        out.append("<$tag>")
        frames += Frame(chunk.nodes[at].stop, "</$tag>")
    }

    private fun words(node: Node) = chunk.words(node, text).string()

    // endregion

    // region 一个节点

    /** 返回接着看哪一个。 */
    private fun visit(at: Int): Int {
        val node = chunk.nodes[at]
        when (node.kind) {
            Kind.PARAGRAPH -> {
                if (chunk.isFormula(at)) return node.stop.also { formula(at, words(chunk.nodes[at + 1])) }
                if (frames.last().isTight) frames += Frame(node.stop, "") else block(at, "<p${idAttr(at)}>", "</p>")
            }
            Kind.HEADING -> block(at, "<h${node.detail}${page.anchor(heading++)?.let { " id=\"${it.webSafe}\"" }.orEmpty()}>", "</h${node.detail}>")
            Kind.QUOTE -> block(at, "<blockquote${idAttr(at)}>", "</blockquote>")
            Kind.CALLOUT -> callout(at, node)
            Kind.LIST -> list(at, node)
            Kind.ITEM -> block(at, "<li${idAttr(at)}>", "</li>", frames.last().isTight)
            Kind.TASK -> block(at, "<li class=\"mk-task\"${idAttr(at)}><input type=\"checkbox\"${if (node.isOn) " checked" else ""} disabled> ", "</li>", frames.last().isTight)
            Kind.TABLE -> return node.stop.also { table(at) }
            Kind.CODE, Kind.INDENTED -> code(at, node)
            Kind.DIAGRAM -> diagram(at, node)
            Kind.MATH -> formula(at, words(node))
            Kind.HTML -> {
                line()
                html(chunk.words(node, text))
                line()
            }
            Kind.RULE -> {
                line()
                out.append("<hr>\n")
            }
            // 脚注等到最后一起写。
            Kind.FOOTNOTE, Kind.CREDENTIAL, Kind.COMMENT, Kind.BLOCK_ID -> return node.stop
            Kind.TEXT, Kind.ESCAPE -> out.append(words(node).webSafe)
            Kind.SOFT_BREAK -> if (!joins(at)) out.append('\n')
            Kind.HARD_BREAK -> out.append("<br>\n")
            Kind.CODE_SPAN -> out.append("<code>${words(node).webSafe}</code>")
            Kind.MATH_SPAN -> out.append(math(words(node), "span", "", node.isOn))
            Kind.HTML_SPAN -> html(chunk.words(node, text))
            Kind.STRONG -> inline(at, "strong")
            Kind.EMPHASIS -> inline(at, "em")
            Kind.STRIKE -> inline(at, "del")
            Kind.HIGHLIGHT -> inline(at, "mark")
            Kind.LINK -> return link(at, node)
            Kind.FOOTNOTE_MARK -> mark(node)
            Kind.CALLOUT_TITLE, Kind.ROW, Kind.CELL, Kind.COMMENT_SPAN, Kind.BLOCK_ID_SPAN -> {}
        }
        return at + 1
    }

    /** 原文里为了好编辑折的行，中文之间接回去不留空格。 */
    private fun joins(at: Int): Boolean {
        val before = chunk.nodes.getOrNull(at - 1)?.takeIf { it.kind == Kind.TEXT } ?: return false
        var next = at + 1
        while (chunk.nodes.getOrNull(next)?.kind.let { it == Kind.STRONG || it == Kind.EMPHASIS || it == Kind.STRIKE || it == Kind.HIGHLIGHT }) next++
        val after = chunk.nodes.getOrNull(next)?.takeIf { it.kind == Kind.TEXT } ?: return false
        val (one, two) = words(before) to words(after)
        return one.isNotEmpty() && two.isNotEmpty() && joinsWithoutSpace(one.codePointBefore(one.length)) && joinsWithoutSpace(two.codePointAt(0))
    }

    private fun callout(at: Int, node: Node) {
        val name = chunk.names[node.from]
        // `]` 后面的加号、减号说它能不能折叠。
        val sign = text.find(']', node.start, node.end).let { if (it < 0) ' ' else text[it + 1] }
        val (outer, inner) = if (sign == '-' || sign == '+') "details" to "summary" else "div" to "div"
        block(at, "<$outer class=\"mk-callout\"${idAttr(at)} data-callout=\"${name.webSafe}\"${if (sign == '+') " open" else ""}>\n", "</div></$outer>")
        out.append("<$inner class=\"mk-callout-title\">")
        val title = chunk.nodes.getOrNull(at + 1)?.takeIf { at + 1 < node.stop && it.kind == Kind.CALLOUT_TITLE }
        val end = "</$inner>\n<div class=\"mk-callout-body\">"
        if (title != null) frames += Frame(title.stop, end) else out.append((NAMES[name] ?: name).webSafe).append(end)
    }

    private fun list(at: Int, node: Node) {
        var end = node.start
        while (end < text.count && text[end].isAsciiDigit) end++
        val number = text.string(node.start, end).toIntOrNull()
        val tag = if (number == null) "ul" else "ol"
        block(at, "<$tag${idAttr(at)}${if (number == null || number == 1) "" else " start=\"$number\""}>", "</$tag>", isTight(at))
    }

    /** 几项之间、一项里的几段之间都没有空行。 */
    private fun isTight(list: Int): Boolean {
        var last: Node? = null
        fun isApart(next: Node) = last?.let { hasGap(it.end, next.start) } == true
        chunk.forChildren(list) { item ->
            if (isApart(chunk.nodes[item])) return false
            last = null
            chunk.forChildren(item) { inner ->
                if (isApart(chunk.nodes[inner])) return false
                last = chunk.nodes[inner]
            }
            last = chunk.nodes[item]
        }
        return true
    }

    private fun hasGap(from: Int, to: Int): Boolean {
        // 上一块的结尾带不带自己的换行都有，从它最后一个字数起。
        var at = minOf(from, text.count)
        while (at > 0 && (text[at - 1].isSpace || text[at - 1] == '>')) at--
        return (at until minOf(to, text.count)).count { text[it] == '\n' || text[it] == '\r' && text[it + 1] != '\n' } > 1
    }

    private fun table(at: Int) {
        line()
        out.append("<div class=\"mk-table\"><table${idAttr(at)}>\n")
        var isBody = false
        chunk.forChildren(at) { row ->
            val isHead = chunk.nodes[row].isOn
            if (!isHead && !isBody) {
                out.append("<tbody>\n")
                isBody = true
            }
            out.append(if (isHead) "<thead>\n<tr>\n" else "<tr>\n")
            chunk.forChildren(row) { cell ->
                val side = when (PaintCell.Align.entries[chunk.nodes[cell].detail]) { PaintCell.Align.CENTER -> " align=\"center\""; PaintCell.Align.END -> " align=\"right\""; PaintCell.Align.START -> "" }
                out.append(if (isHead) "<th$side>" else "<td$side>")
                walk(cell + 1, chunk.nodes[cell].stop)
                out.append(if (isHead) "</th>\n" else "</td>\n")
            }
            out.append(if (isHead) "</tr></thead>\n" else "</tr>\n")
        }
        out.append(if (isBody) "</tbody></table></div>\n" else "</table></div>\n")
    }

    private fun code(at: Int, node: Node) {
        val source = chunk.words(node, text)
        val (name, info) = if (node.kind == Kind.CODE) WebPage.fence(node, text) else "" to ""
        line()
        out.append("<pre${idAttr(at)}${title(info)?.let { " data-title=\"${it.webSafe}\"" }.orEmpty()}><code${if (name.isEmpty()) "" else " class=\"language-${name.webSafe}\""}>")
        var at = 0
        for (token in CodeLanguage.named(name)?.tokens(source).orEmpty()) {
            out.append(source.string(at, token.range.start).webSafe)
            out.append("<span class=\"syn-${ink(token.ink, name == "diff")}\">${source.string(token.range).webSafe}</span>")
            at = token.range.end
        }
        out.append(source.string(at).webSafe).append("\n</code></pre>\n")
    }

    private fun ink(ink: CodeInk, isDiff: Boolean) = when (ink) {
        CodeInk.KEYWORD -> if (isDiff) "del" else "k"
        CodeInk.STRING -> if (isDiff) "add" else "s"
        CodeInk.NAME -> "f"
        CodeInk.NUMBER -> "n"
        CodeInk.COMMENT -> "c"
    }

    private fun title(info: String): String? {
        for (name in listOf(" title=", " filename=", " file=")) {
            val rest = " $info".substringAfter(name, "").ifEmpty { null } ?: continue
            val quote = rest[0]
            return if (quote == '"' || quote == '\'') rest.drop(1).substringBefore(quote) else rest.takeWhile { it != ' ' && it != '{' }
        }
        return null
    }

    private fun diagram(at: Int, node: Node) {
        val source = words(node)
        val drawing = if (WebPage.fence(node, text).first == "mermaid") page.diagram(source) else null
        line()
        out.append(if (drawing != null) "<figure class=\"mk-diagram\"${idAttr(at)}>$drawing</figure>\n" else "<div class=\"mk-diagram\"${idAttr(at)}><pre>${source.webSafe}</pre></div>\n")
    }

    private fun formula(at: Int, source: String) {
        line()
        out.append(math(source, "div", idAttr(at), isDisplay = true)).append('\n')
    }

    private fun math(source: String, tag: String, id: String, isDisplay: Boolean): String {
        val name = if (isDisplay) "mk-math mk-math-display" else "mk-math"
        val formula = Formula.of(source) ?: return "<$tag class=\"$name\"$id data-tex=\"${source.webSafe}\">${source.webSafe}</$tag>"
        return "<$tag class=\"$name\"$id>${WebMath.of(formula, source, isDisplay)}</$tag>"
    }

    // endregion

    // region 链接和图

    private fun link(at: Int, node: Node): Int {
        val link = chunk.links[node.from]
        link.picture?.let {
            out.append(image(it, link.target.isExternal, if (link.kind == Link.Kind.EMBED) link.label.orEmpty() else PlainText(chunk, text).string(at)))
            return node.stop
        }
        val address = if (links == 0) address(link.target) else null
        val isNamed = link.kind == Link.Kind.WIKI || link.kind == Link.Kind.EMBED
        if (address != null) {
            out.append("<a href=\"${address.webSafe}\"${if (link.target.isExternal) " rel=\"noopener noreferrer\"" else ""}>")
            if (isNamed) out.append("${link.shown.webSafe}</a>") else { links++; frames += Frame(node.stop, "</a>") }
        } else if (isNamed) out.append(link.shown.webSafe)
        return if (isNamed) node.stop else at + 1
    }

    /** 单独一个文件里，连到别的文档的去不了，只剩文字。 */
    private fun address(target: Target): String? {
        if (target.isExternal) return target.url.takeIf { url -> Target.scheme(url)?.let { it.lowered() in SCHEMES } ?: url.startsWith("//") }
        if (!target.path.isEmpty()) return null
        val anchor = target.anchor ?: return null
        if (anchor.startsWith("^") && anchor in knownBlockIds) return "#$anchor"
        return page.anchor(anchor)?.let { "#$it" }
    }

    private fun isWeb(url: String) = Target.scheme(url)?.lowered().let { it == "http" || it == "https" }

    private fun image(target: String, isRemote: Boolean, label: String): String {
        // `![[图.png|300]]`、`|茶|300x200`：最后一段是大小。
        val parts = label.split('|')
        val sides = parts.last().split('x').map { it.toIntOrNull() }
        val hasSize = sides.size <= 2 && null !in sides
        val size = if (!hasSize) "" else " width=\"${sides[0]}\"" + (sides.getOrNull(1)?.let { " height=\"$it\"" } ?: "")
        val words = parts.dropLast(if (hasSize) 1 else 0).joinToString("|").webSafe
        return when (val sight = page.picture(target)) {
            is WebPage.Sight.Address -> "<img src=\"${sight.url.webSafe}\" alt=\"$words\"$size>"
            is WebPage.Sight.Drawing -> "<span class=\"mk-ink\" role=\"img\" aria-label=\"$words\">${sight.svg}</span>"
            null -> if (isRemote && page.keepsRemote && isWeb(target)) "<img src=\"${target.webSafe}\" alt=\"$words\"$size>" else words
        }
    }

    // endregion

    // region 自己写的 HTML

    private fun html(source: Units) = HtmlScan.walk(source, 0, source.count, { from, to ->
        // 已经是网页的写法，`&amp;` 这些原样留着。
        out.append(source.string(from, to).replace("<", "&lt;"))
    }) { tag(it, source) }

    private fun tag(tag: HtmlScan.Tag, source: Units) {
        if (tag.name !in ALLOWED) return
        val opened = frames.last().opened
        if (tag.isClosing) return opened.lastIndexOf(tag.name).let { if (it >= 0) shut(it) }
        fun value(name: String) = HtmlScan.attribute(name, tag, source)?.let { Entity.unescape(source, it.start, it.end) }
        var more = KEPT.joinToString("") { name -> value(name)?.let { " $name=\"${it.webSafe}\"" }.orEmpty() }
        if (tag.name == "a") {
            more += " href=\"${address(Target.of((value("href") ?: return).trimmed()))?.webSafe ?: return}\""
        } else if (tag.name == "img") {
            val url = value("src") ?: return
            val target = Target.of(url)
            val sight = page.picture(if (target.isExternal) target.url else target.path)
            val address = (sight as? WebPage.Sight.Address)?.url ?: url.takeIf { sight == null && target.isExternal && page.keepsRemote && isWeb(url) } ?: return
            more += " src=\"${address.webSafe}\""
        }
        out.append("<${tag.name}$more>")
        if (tag.name !in EMPTY) opened += tag.name
    }

    // endregion

    // region 脚注

    private fun mark(node: Node) {
        val name = foldName(chunk.names[node.from])
        if (name !in uses) notes += place(name) ?: return
        val nth = uses.merge(name, 1, Int::plus)!!
        val number = notes.indexOfFirst { it.name == name } + 1
        out.append(if (links > 0) "<sup class=\"mk-footnote-ref\">$number</sup>" else "<sup class=\"mk-footnote-ref\"><a href=\"#fn:$number\" id=\"fnref:$number${if (nth > 1) ":$nth" else ""}\">$number</a></sup>")
    }

    private fun place(name: String): Note? {
        for ((index, chunk) in page.chunks.withIndex()) if (chunk.notes.any { foldName(it) == name }) {
            val at = chunk.nodes.indexOfFirst { it.kind == Kind.FOOTNOTE && foldName(chunk.names[it.from]) == name }
            if (at >= 0) return Note(name, index, at)
        }
        return null
    }

    private fun footnotes() {
        if (notes.isEmpty()) return
        line()
        out.append("<section class=\"mk-footnotes\">\n<ol>\n")
        var at = 0
        // 脚注里还能再引用脚注，边写边多出来。
        while (at < notes.size) {
            val note = notes[at++]
            enter(note.chunk)
            val stop = chunk.nodes[note.node].stop
            val isLone = note.node + 1 < stop && chunk.nodes[note.node + 1].stop == stop
            out.append("<li id=\"fn:$at\">")
            frames += Frame(Int.MAX_VALUE, "", isLone)
            walk(note.node + 1, stop)
            pop()
            // 不加后面这个字，手机上会显示成彩色表情。
            out.append(" <a class=\"mk-footnote-back\" href=\"#fnref:$at\">\u21A9\uFE0E</a></li>\n")
        }
        out.append("</ol>\n</section>\n")
    }

    // endregion

    private companion object {
        /** 没写标题时显示的字。 */
        val NAMES = mapOf(
            "note" to "备注", "info" to "信息", "todo" to "待办", "tip" to "提示", "important" to "重要", "success" to "成功", "question" to "问题", "warning" to "警告",
            "caution" to "注意", "failure" to "失败", "danger" to "危险", "bug" to "缺陷", "example" to "示例", "quote" to "引用", "abstract" to "摘要",
        )
        val SCHEMES = setOf("http", "https", "mailto", "tel", "sms", "ftp")
        val ALLOWED = ("a abbr b bdo blockquote br caption center cite code col colgroup dd del details dfn div dl dt em figcaption figure h1 h2 h3 h4 h5 h6 hr i img ins kbd li mark ol p pre " +
            "q rp rt ruby s samp section small span strong sub summary sup table tbody td tfoot th thead tr u ul var wbr").split(' ').toSet()
        val EMPTY = setOf("br", "hr", "img", "col", "wbr")
        val KEPT = listOf("align", "width", "height", "colspan", "rowspan", "start", "open", "title", "alt")
    }
}
