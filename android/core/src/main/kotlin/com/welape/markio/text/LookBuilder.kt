package com.welape.markio.text

import com.welape.markio.math.Formula

/** 照语法树算出一块里每一行的样子。`text` 是这一块的原文。 */
internal class LookBuilder(private val chunk: Chunk, private val text: Units) {
    /** 还在写的一行。位置和 [Row] 一样，`length` 含换行符。 */
    private class Draft(val start: Int, val end: Int, val length: Int, var kind: PaintKind) {
        var inner = start
        var quote = 0
        var level = 0
        var bullet: PaintBullet? = null
        val runs = ArrayList<PaintRun>(0)
        val cells = ArrayList<PaintCell>(0)
        val marks = ArrayList<Row.Mark>(0)

        fun finish(): Row {
            if (marks.size > 1) marks.sortWith(compareBy<Row.Mark> { it.start }.thenBy { it.end })
            return Row(start, end, inner, PaintLine(Span(0, length), kind, quote, level, bullet, runs, cells = cells), marks)
        }
    }

    private val rows = ArrayList<Draft>()

    /** 到这个下标为止都在链接的文字里，那里的井号不算标签。 */
    private var linkStop = 0

    /** 到这个下标为止都在一张画好的图里，不用再算样子。 */
    private var drawnStop = 0
    private var near = 0

    fun build(): List<Row> {
        split()
        chunk.front?.let { paint(it.range.start, it.range.end, PaintKind.Front) }
        for (at in chunk.nodes.indices) add(at)
        return rows.map { it.finish() }
    }

    /** 行的切法要和解析器一样：`\n`、`\r\n`、单独的 `\r` 都算换行。 */
    private fun split() {
        var start = 0
        do {
            var end = start
            while (end < text.count && !text[end].isNewline) end++
            var next = end
            if (end < text.count) next += if (text[end] == '\r' && text[end + 1] == '\n') 2 else 1
            rows.add(Draft(start, end, next - start, if (text.isWhite(start, end)) PaintKind.Blank else PaintKind.Body))
            start = next
        } while (start < text.count)
    }

    private fun add(at: Int) {
        val node = chunk.nodes[at]
        val start = node.start
        val end = node.end
        when (node.kind) {
            Kind.PARAGRAPH -> addParagraph(at, start, end)
            Kind.HEADING -> {
                paint(start, end, PaintKind.Heading(node.detail))
                wrap(at, start, end)
            }
            Kind.QUOTE -> addQuote(start, end)
            Kind.CALLOUT -> {
                addQuote(start, end)
                addCallout(chunk.names[node.from], start)
            }
            Kind.LIST -> for (row in lines(start, end)) rows[row].level++
            Kind.ITEM, Kind.TASK -> addItem(node)
            Kind.TABLE -> addTable(at, start, end)
            Kind.CODE -> {
                addFenced(start, end, PaintKind.Code)
                dye(start, end)
            }
            Kind.DIAGRAM -> if (language(start).lowered() == "mermaid") draw(start, end, words(node), isDiagram = true, isFenced = true) else addFenced(start, end, PaintKind.Code)
            Kind.INDENTED -> paint(start, end, PaintKind.Code)
            Kind.MATH -> words(node).let { if (Formula.of(it) != null) draw(start, end, it, isDiagram = false, isFenced = true) else addFenced(start, end, PaintKind.Math) }
            Kind.HTML -> paint(start, end, PaintKind.Html)
            Kind.CREDENTIAL, Kind.RULE -> {
                paint(start, end, if (node.kind == Kind.RULE) PaintKind.Rule else PaintKind.Credential)
                hide(start, end, start, end)
            }
            Kind.COMMENT -> {
                paint(start, end, PaintKind.Html)
                hide(start, end, start, end)
            }
            Kind.BLOCK_ID -> {
                mark(start, end, PaintRun.Kind.Footnote)
                hide(start, end, start, end)
            }
            Kind.FOOTNOTE -> {
                val row = rows[lineAt(start)]
                row.kind = PaintKind.Footnote
                // `[^名字]:`
                mark(start, minOf(start + 4 + chunk.names[node.from].length, row.end), PaintRun.Kind.Footnote)
            }
            Kind.TEXT -> if (at >= linkStop) Tags.scan(text, start, end) { mark(it.start, it.end, PaintRun.Kind.Tag) }
            // 转义用的反斜杠。
            Kind.ESCAPE -> hide(start, start + 1, start, start + 2)
            Kind.CODE_SPAN -> addQuoted(start, end, '`', PaintRun.Kind.Code)
            Kind.MATH_SPAN -> if (at >= drawnStop) addFormula(node, start, end)
            Kind.HTML_SPAN -> mark(start, end, PaintRun.Kind.Html)
            Kind.COMMENT_SPAN -> {
                mark(start, end, PaintRun.Kind.Html)
                hide(start, end, start, end)
            }
            Kind.BLOCK_ID_SPAN -> {
                mark(start, end, PaintRun.Kind.Footnote)
                hide(start, end, start, end)
            }
            Kind.STRONG -> addInline(at, start, end, PaintRun.Kind.Strong)
            Kind.EMPHASIS -> addInline(at, start, end, PaintRun.Kind.Emphasis)
            Kind.STRIKE -> addInline(at, start, end, PaintRun.Kind.Strike)
            Kind.HIGHLIGHT -> addInline(at, start, end, PaintRun.Kind.Highlight)
            Kind.LINK -> {
                linkStop = maxOf(linkStop, node.stop)
                addLink(at, start, end, chunk.links[node.from])
            }
            Kind.FOOTNOTE_MARK -> mark(start, end, PaintRun.Kind.Footnote)
            Kind.CALLOUT_TITLE, Kind.ROW, Kind.CELL, Kind.SOFT_BREAK, Kind.HARD_BREAK -> {}
        }
    }

    // region 块

    private fun addParagraph(at: Int, start: Int, end: Int) {
        val node = chunk.nodes[at]
        if (chunk.isFormula(at)) {
            val source = words(chunk.nodes[at + 1])
            if (Formula.of(source) == null) return paint(start, end, PaintKind.Math)
            drawnStop = node.stop
            return draw(start, end, source, isDiagram = false, isFenced = false)
        }
        val child = if (node.stop > at + 1) chunk.nodes[at + 1] else return
        if (child.kind != Kind.LINK || child.stop != node.stop) return
        if (child.start != start || child.end != text.trim(start, end).end) return
        val link = chunk.links[child.from]
        val target = link.picture ?: return
        val label = if (link.kind == Link.Kind.EMBED) link.label ?: "" else PlainText(chunk, text).string(at + 1)
        paint(start, end, PaintKind.Picture(target, label))
        hide(start, end, start, end)
    }

    private fun addQuote(start: Int, end: Int) {
        for (at in lines(start, end)) {
            val row = rows[at]
            row.quote++
            val inner = row.inner
            val sign = text.skipBlanks(inner, row.end)
            // 段落的后几行可以省掉 `>`。
            if (sign >= row.end || text[sign] != '>') continue
            row.inner = if (sign + 1 < row.end && text[sign + 1].isBlank) sign + 2 else sign + 1
            // 左边画了竖线，记号不用再露出来。
            bury(row, inner, row.inner)
            if (text.isWhite(row.inner, row.end)) row.kind = PaintKind.Blank
        }
    }

    /** 第一行的 `[!tip]-` 收起来，由界面写上这是什么。 */
    private fun addCallout(kind: String, start: Int) {
        val row = rows[lineAt(start)]
        row.kind = PaintKind.Callout(kind)
        val close = text.find(']', row.inner, row.end)
        if (close < 0) return
        var title = close + 1
        while (title < row.end && (text[title] == '+' || text[title] == '-')) title++
        hide(row.inner, text.skipBlanks(title, row.end), row.start, row.end)
    }

    private fun addItem(node: Node) {
        val start = node.start
        val span = lines(start, node.end)
        val row = rows[span.first]
        val inner = row.inner
        var sign = start
        while (sign < row.end && text[sign].isAsciiDigit) sign++
        var kind = if (sign > start) PaintBullet.Kind.Number else PaintBullet.Kind.Dot
        sign = minOf(sign + 1, row.end)
        val content = text.skipBlanks(sign, row.end)
        var after = content
        if (node.kind == Kind.TASK) {
            kind = PaintBullet.Kind.Task(node.isOn, node.from - row.start)
            after = text.skipBlanks(minOf(node.from + 2, row.end), row.end)
        }
        row.bullet = PaintBullet(kind, Span(start - row.start, after - row.start))
        row.inner = after
        // 缩进由界面按层级画，原文里那几个空格一直收着。
        bury(row, minOf(inner, start), start)
        val own = maxOf(0, start - inner) + content - start
        for (at in span.first + 1..span.last) {
            val next = rows[at]
            val from = next.inner
            next.inner = minOf(from + own, text.skipBlanks(from, next.end))
            bury(next, from, next.inner)
        }
    }

    private fun addTable(at: Int, start: Int, end: Int) {
        paint(start, end, PaintKind.Table)
        chunk.forChildren(at) { line ->
            val node = chunk.nodes[line]
            val index = lineAt(node.start)
            val row = rows[index]
            if (node.isOn) {
                row.kind = PaintKind.TableHead
                rows.getOrNull(index + 1)?.let {
                    it.kind = PaintKind.TableRule
                    hide(it.inner, it.end, it.inner, it.end)
                }
            }
            var from = row.inner
            chunk.forChildren(line) { cell ->
                val inner = chunk.nodes[cell]
                val content = text.trim(minOf(maxOf(inner.start, from), row.end), minOf(maxOf(inner.end, from), row.end))
                bury(row, from, content.start)
                from = content.end
                hideEscapedBars(content)
                row.cells.add(PaintCell(content.shifted(-row.start), PaintCell.Align.entries[inner.detail]))
            }
            bury(row, from, row.end)
        }
    }

    /** 格子里的竖线一定要转义，写在代码里也一样。 */
    private fun hideEscapedBars(cell: Span) {
        var at = cell.start
        while (at < cell.end) {
            if (text[at] == '\\') {
                if (text[at + 1] == '|') hide(at, at + 1, at, at + 2)
                at++
            }
            at++
        }
    }

    /** 有围栏的代码块、公式块，头尾两行收起来。 */
    private fun addFenced(start: Int, end: Int, kind: PaintKind) {
        paint(start, end, kind)
        val span = lines(start, end)
        val mark = text[start]
        val length = text.run(mark, start)
        val head = rows[span.first]
        // 脚注的名字和围栏可能写在同一行，名字要留着。
        fence(head, start, end, if (text.skipBlanks(head.inner, start) == start) head.inner else start)
        val foot = rows[span.last]
        val sign = text.skipBlanks(foot.inner, foot.end)
        val count = text.run(mark, sign)
        val isFence = count >= length && text.skipBlanks(sign + count, foot.end) == foot.end
        if (span.last > span.first && isFence) fence(foot, start, end, foot.inner)
    }

    private fun fence(row: Draft, start: Int, end: Int, from: Int) {
        row.kind = PaintKind.Fence
        hide(from, row.end, start, end)
    }

    /** 整块画成一张图，光标进来才露出原文。 */
    private fun draw(start: Int, end: Int, source: String, isDiagram: Boolean, isFenced: Boolean) {
        val span = lines(start, end)
        for (at in span) {
            val row = rows[at]
            val (isFirst, isLast) = (at == span.first) to (at == span.last)
            row.kind = PaintKind.Drawing(isDiagram, source, isFirst, isLast, isFenced && (isFirst || isLast))
            val from = if (isFirst) maxOf(row.inner, minOf(start, row.end)) else row.inner
            // 空着的一行没有东西可收，也要知道光标在不在这一块里。
            row.marks.add(Row.Mark(from - row.start, maxOf(from, row.end) - row.start, start, end))
        }
    }

    private fun words(node: Node) = chunk.words(node, text).string()

    /** 围栏后面写的是什么语言。 */
    private fun language(start: Int): String {
        val from = text.skipBlanks(start + text.run(text[start], start), text.count)
        var to = from
        while (to < text.count && !text[to].isSpace && text[to] != '{' && text[to] != ',') to++
        return text.string(from, to)
    }

    /** 代码照语言分色。引用、列表里的，每行开头的记号不算在内。 */
    private fun dye(start: Int, end: Int) {
        val language = CodeLanguage.named(language(start)) ?: return
        val codes = lines(start, end).map { rows[it] }.filter { it.kind == PaintKind.Code }
        val units = CharList()
        val places = codes.map { row ->
            units.count.also {
                units.add(text, row.inner, row.end)
                units.add('\n')
            }
        }
        var near = 0
        for (token in language.tokens(units.view())) {
            while (near + 1 < places.size && places[near + 1] <= token.range.start) near++
            // 跨了几行的，一行一段。
            var index = near
            while (index < places.size && places[index] < token.range.end) {
                val row = codes[index]
                val lead = row.inner - row.start - places[index]
                val from = maxOf(token.range.start, places[index]) + lead
                val to = minOf(token.range.end + lead, row.end - row.start)
                if (from < to) row.runs.add(PaintRun(Span(from, to), PaintRun.Kind.Ink(token.ink)))
                index++
            }
        }
    }

    // endregion
    // region 行内

    private fun addInline(at: Int, start: Int, end: Int, kind: PaintRun.Kind) {
        mark(start, end, kind)
        wrap(at, start, end)
    }

    /** 子节点没有盖住的头和尾就是标记：`**`、`# `、`](地址)`。 */
    private fun wrap(at: Int, start: Int, end: Int) {
        if (chunk.nodes[at].stop <= at + 1) return
        var last = at + 1
        chunk.forChildren(at) { last = it }
        hide(start, chunk.nodes[at + 1].start, start, end)
        hide(chunk.nodes[last].end, end, start, end)
    }

    /** 写在一行里、排得出来的公式整个收起来。 */
    private fun addFormula(node: Node, start: Int, end: Int) {
        val source = words(node)
        if (lines(start, end).run { last > first } || Formula.of(source) == null) return addQuoted(start, end, '$', PaintRun.Kind.Math)
        mark(start, end, PaintRun.Kind.Formula(source))
        hide(start, end, start, end)
    }

    /** 行内代码和公式：两头一样多的记号。 */
    private fun addQuoted(start: Int, end: Int, sign: Char, kind: PaintRun.Kind) {
        mark(start, end, kind)
        val width = text.run(sign, start)
        if (width == 0 || end - start <= width * 2) return
        hide(start, start + width, start, end)
        hide(end - width, end, start, end)
    }

    private fun addLink(at: Int, start: Int, end: Int, link: LinkNode) {
        link.picture?.let { return mark(start, end, PaintRun.Kind.Image(it)) }
        val target = link.target
        val kind = if (target.isExternal) PaintRun.Kind.Link(target.url, null, true) else PaintRun.Kind.Link(target.path, target.anchor, false)
        mark(start, end, kind)
        when (link.kind) {
            Link.Kind.WIKI, Link.Kind.EMBED -> {
                // 写了显示文字的，前面的目标也收起来。
                val open = start + if (link.kind == Link.Kind.EMBED) 3 else 2
                val bar = if (link.label == null) -1 else text.find('|', open, end)
                hide(start, if (bar < 0) open else bar + 1, start, end)
                hide(end - 2, end, start, end)
            }
            Link.Kind.AUTO -> if (text[start] == '<') {
                hide(start, start + 1, start, end)
                hide(end - 1, end, start, end)
            }
            Link.Kind.MARKDOWN, Link.Kind.IMAGE -> wrap(at, start, end)
        }
    }

    // endregion
    // region 记下来

    private fun paint(start: Int, end: Int, kind: PaintKind) {
        for (row in lines(start, end)) rows[row].kind = kind
    }

    private fun mark(start: Int, end: Int, kind: PaintRun.Kind) = cut(start, end) { row, range -> row.runs.add(PaintRun(range, kind)) }

    /** 光标不在 `from` 到 `to` 里就收起来。 */
    private fun hide(start: Int, end: Int, from: Int, to: Int) =
        cut(start, end) { row, range -> row.marks.add(Row.Mark(range.start, range.end, from, to)) }

    /** 一直收着。 */
    private fun bury(row: Draft, start: Int, end: Int) {
        if (start < end) row.marks.add(Row.Mark(start - row.start, end - row.start, 1, 0))
    }

    /** 落在每一行里的一段，从行首数起。换行符不算：收起来以后两行会并成一行。 */
    private inline fun cut(start: Int, end: Int, body: (Draft, Span) -> Unit) {
        if (start >= end) return
        for (at in lines(start, end)) {
            val row = rows[at]
            val from = maxOf(start, row.start)
            val to = minOf(end, row.end)
            if (from < to) body(row, Span(from - row.start, to - row.start))
        }
    }

    private fun lineAt(place: Int): Int {
        // 多半是从前往后问的，先看上次那一行。
        if (rows[near].start <= place && (near + 1 == rows.size || rows[near + 1].start > place)) return near
        var low = 0
        var high = rows.size
        while (high - low > 1) {
            val middle = (low + high) / 2
            if (rows[middle].start <= place) low = middle else high = middle
        }
        near = low
        return low
    }

    /** 碰到的几行，至少一行。 */
    private fun lines(start: Int, end: Int): IntRange {
        val first = lineAt(start)
        var last = first
        while (last + 1 < rows.size && rows[last + 1].start < end) last++
        return first..last
    }

    // endregion
}
