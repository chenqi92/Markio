package com.welape.markio.text

// 一行开头的记号能不能开始新的一块。

/** 从 `line.head` 起认一次。认出来了可能还能接着认：`> - # 标题`。 */
internal fun BlockParser.startBlock(isLazy: Boolean): Boolean {
    if (line.isBlank) return false
    if (line.indent >= 4) {
        // 段落的下一行缩进再多也还是那一段。
        if (isLazy) return false
        line.skipColumns(4)
        push(Kind.CODE, line.offset)
        return true
    }
    val inParagraph = container == Kind.PARAGRAPH
    val isStarted = when (line.headUnit) {
        '>' -> startQuote()
        '#' -> startHeading()
        '`', '~' -> startFence()
        '$' -> startMath()
        '<' -> startHtml(inParagraph)
        '%' -> startComment()
        '^' -> !inParagraph && startBlockId()
        '[' -> startFootnote()
        '=' -> inParagraph && underline()
        '-' -> inParagraph && underline() || startRule() || startItem()
        '*' -> startRule() || startItem()
        '_' -> startRule()
        '+', in '0'..'9' -> startItem()
        else -> false
    }
    return isStarted || startTable()
}

private fun BlockParser.startQuote(): Boolean {
    val start = line.head
    val header = Callout.header(text, start, line.end)
    if (header == null) {
        line.skipQuoteMark()
        push(Kind.QUOTE, start)
        return true
    }
    push(Kind.CALLOUT, start)
    if (isOver) return true
    out.nodes[out.nodes.size - 1].from = out.chunk.names.size
    out.chunk.names.add(header.kind)
    val title = text.trim(header.title, line.end)
    if (!title.isEmpty) {
        addLeaf(Kind.CALLOUT_TITLE, title.start, title)
        // 只有标题的，下一行不写 `>` 也还能接着写。
        opens[opens.size - 1].childEnd = null
    }
    line.skipTo(line.end)
    return true
}

private fun BlockParser.startHeading(): Boolean {
    val start = line.head
    val level = text.run('#', start)
    if (level > 6 || start + level < line.end && !text[start + level].isBlank) return false
    var content = text.trim(start + level, line.end)
    // 结尾的一串 `#` 是装饰，前面要隔着空格。
    var sign = content.end
    while (sign > content.start && text[sign - 1] == '#') sign--
    if (sign < content.end && (sign == content.start || text[sign - 1].isBlank)) content = text.trim(content.start, sign)
    addLeaf(Kind.HEADING, start, content, level)
    return true
}

/** 段落下面的一行 `===` 或 `---`，上面那一段变成标题。 */
private fun BlockParser.underline(): Boolean {
    val mark = line.headUnit
    if (!line.isBlankFrom(line.head + text.run(mark, line.head))) return false
    val at = opens[depth - 1].node
    // 上面全是链接的定义，那这一行只是文字。
    if (settleDefinitions(at) >= 0) return true
    val node = out.nodes[at]
    node.kind = Kind.HEADING
    node.detail = if (mark == '=') 1 else 2
    node.end = line.end
    opens.removeAt(opens.size - 1)
    depth--
    seal(at)
    line.skipTo(line.end)
    return true
}

private fun BlockParser.startRule(): Boolean {
    if (noRuleBefore > line.head) return false
    val mark = line.headUnit
    var at = line.head
    var count = 0
    while (at < line.end && (text[at] == mark || text[at].isBlank)) if (text[at++] == mark) count++
    if (at < line.end || count < 3) {
        noRuleBefore = at
        return false
    }
    addLeaf(Kind.RULE, line.head, Span.at(0))
    return true
}

private fun BlockParser.startFence(): Boolean {
    val start = line.head
    val mark = line.headUnit
    val length = text.run(mark, start)
    if (length < 3) return false
    if (mark == '`' && text.find(mark, start + length, line.end) >= 0) return false
    push(Kind.CODE, start, line.indent, mark, length)
    if (isOver) return true
    out.fences.add(Sketch.Fence(out.nodes.size - 1, mark, length, text.trim(start + length, line.end)))
    line.skipTo(line.end)
    return true
}

private fun BlockParser.startHtml(inParagraph: Boolean): Boolean {
    val type = HtmlScan.blockStart(text, line.head, line.end, inParagraph)
    if (type == 0) return false
    push(Kind.HTML, line.head, length = type)
    return true
}

private fun BlockParser.startMath(): Boolean {
    if (!line.isMathFence || !mathCloses()) return false
    push(Kind.MATH, line.head, line.indent)
    if (!isOver) line.skipTo(line.end)
    return true
}

/** 没有结尾的 `$$` 会把后面整篇都吞进公式，正在输入时尤其明显，所以先看看有没有结尾。 */
private fun BlockParser.mathCloses(): Boolean {
    // 段落、表格、列表会为它让开，要在它们外面找。
    var outer = depth
    while (outer > 0 && !opens[outer - 1].kind.holdsBlocks) outer--
    val owner = if (outer == 0) -1 else opens[outer - 1].node
    val known = unclosedMath
    if (known != null && known.node == owner && line.start < known.end) {
        if (owner == -1) out.chunk.hasOpenMath = true
        return false
    }
    val here = line
    line = here.copy()
    val end = findMathEnd(outer)
    line = here
    if (end < 0) return true
    unclosedMath = BlockParser.Unclosed(owner, end)
    if (outer == 0) out.chunk.hasOpenMath = true
    return false
}

/** 在前 `outer` 层里面往后找单独的 `$$`。找到了是 -1，没有就返回找到了哪里。 */
private fun BlockParser.findMathEnd(outer: Int): Int {
    while (line.next < text.count) {
        if (outer == 0) {
            // 外面没有别的，直接找下一个记号，不用一行行地认。
            var start = text.find('$', line.next, text.count)
            if (start < 0) break
            while (start > line.next && !text[start - 1].isNewline) start--
            line.next = start
        }
        line.read()
        if (match(outer, looksAhead = true) != outer) return line.start
        if (line.isMathFence) return -1
    }
    return Int.MAX_VALUE
}

internal fun isBlockIdChar(c: Char): Boolean =
    c in 'a'..'z' || c in 'A'..'Z' || c in '0'..'9' || c == '-'

internal fun findPercentClose(units: Units, from: Int, to: Int): Int {
    var i = from
    while (i + 1 < to) {
        if (units[i] == '\\') {
            i += 2
            continue
        }
        if (units[i] == '%' && units[i + 1] == '%') return i
        i++
    }
    return -1
}

private fun BlockParser.startComment(): Boolean {
    if (text[line.head + 1] != '%') return false
    val close = findPercentClose(text, line.head + 2, line.end)
    if (close >= 0) {
        if (text.skipBlanks(close + 2, line.end) != line.end) return false
        addLeaf(Kind.COMMENT, line.head, Span.at(0))
        return true
    }
    push(Kind.COMMENT, line.head)
    if (!isOver) line.skipTo(line.end)
    return true
}

private fun BlockParser.startBlockId(): Boolean {
    val from = line.head + 1
    var to = from
    while (to < line.end && isBlockIdChar(text[to])) to++
    if (to == from || text.skipBlanks(to, line.end) != line.end) return false
    val name = text.string(from, to)
    addLeaf(Kind.BLOCK_ID, line.head, Span.at(0))
    if (!isOver) {
        out.nodes[out.nodes.size - 1].from = out.chunk.names.size
        out.chunk.names.add(name)
    }
    return true
}

private fun BlockParser.startFootnote(): Boolean {
    val start = line.head
    if (text[start + 1] != '^' || depth >= BlockParser.DEEPEST) return false
    var at = start + 2
    while (at < line.end && text[at] != ']' && !text[at].isBlank) at++
    if (at <= start + 2 || at >= line.end || text[at] != ']' || text[at + 1] != ':') return false
    line.skipTo(at + 2)
    line.skipTo(line.head)
    push(Kind.FOOTNOTE, start)
    if (isOver) return true
    val name = text.string(start + 2, at)
    out.nodes[out.nodes.size - 1].from = out.chunk.names.size
    out.chunk.names.add(name)
    out.chunk.notes.add(name)
    return true
}

// region 列表

private fun BlockParser.startItem(): Boolean {
    val length = if (depth < BlockParser.DEEPEST) itemMark() else 0
    if (length == 0) return false
    val start = line.head
    val margin = line.indent
    val mark = text[start + length - 1]
    line.skipTo(start + length)
    // 记号后面空一到四格都算记号的，再多就是缩进的代码，只算一格。
    val after = line.copy()
    while (line.column - after.column <= 5 && line.offset < line.end && text[line.offset].isBlank) line.skipBlank()
    var gap = line.column - after.column
    if (gap !in 1 until 5 || line.offset >= line.end) {
        line = after
        if (gap > 0) line.skipBlank()
        gap = 1
    }
    if (container != Kind.LIST || opens[depth - 1].mark != mark) push(Kind.LIST, start, mark = mark)
    if (!isOver) push(Kind.ITEM, start, margin + length + gap)
    return true
}

/** 列表记号有多长，不是记号就是 0。 */
private fun BlockParser.itemMark(): Int {
    val start = line.head
    var at = start
    while (at < line.end && at - start < 9 && text[at].isAsciiDigit) at++
    val digits = at - start
    if (digits > 0 && (at >= line.end || text[at] != '.' && text[at] != ')')) return 0
    at++
    if (at < line.end && !text[at].isBlank) return 0
    // 空着的一项、不从 1 开始的，不能打断一段。
    val interrupts = !line.isBlankFrom(at) && (digits == 0 || text.string(start, start + digits).toInt() == 1)
    return if (container != Kind.PARAGRAPH || interrupts) at - start else 0
}

// endregion
// region 表格

private fun BlockParser.startTable(): Boolean {
    if (container == Kind.TABLE) {
        addRow(line.head, line.end, isHead = false)
        line.skipTo(line.end)
        return true
    }
    if (container != Kind.PARAGRAPH || opens[depth - 1].isTried) return false
    val found = Table.aligns(text, line.head, line.end) ?: return false
    val at = opens[depth - 1].node
    val head = out.segments[out.segments.size - 1]
    if (Table.cells(text, head.from, head.to).size != found.size) {
        opens[depth - 1].isTried = true
        return false
    }
    // 表头是段落的最后一行，再上面的还是一段。
    val hasMore = out.segments.size - out.nodes[at].from > 1
    out.segments.removeAt(out.segments.size - 1)
    if (hasMore) {
        out.nodes[at].end = out.segments[out.segments.size - 1].to
        seal(at)
    } else {
        out.nodes.removeAt(out.nodes.size - 1)
    }
    opens.removeAt(opens.size - 1)
    append(Kind.TABLE, head.from, line.end)
    opens.add(BlockParser.Open(out.nodes.size - 1, Kind.TABLE, line.start))
    aligns = found
    addRow(head.from, head.to, isHead = true)
    line.skipTo(line.end)
    return true
}

private fun BlockParser.addRow(from: Int, to: Int, isHead: Boolean) {
    val row = out.nodes.size
    append(Kind.ROW, from, to, if (isHead) 1 else 0)
    val cells = Table.cells(text, from, to)
    cells.forEachIndexed { index, cell ->
        append(Kind.CELL, cell.start, cell.end, (aligns.getOrNull(index) ?: PaintCell.Align.START).ordinal)
        addCell(cell)
        seal(out.nodes.size - 1)
    }
    // 少写的几格补成空的。列数是表头说了算，几十万行都少写时不能没完没了地补。
    for (index in cells.size until aligns.size) {
        if (out.nodes.size >= MOST_NODES) break
        val end = cells.lastOrNull()?.end ?: to
        append(Kind.CELL, end, end, aligns[index].ordinal)
        seal(out.nodes.size - 1)
    }
    seal(row)
    out.nodes[opens[opens.size - 1].node].end = line.end
}

private const val MOST_NODES = 200_000

/** 格子里的 `\|` 是一条普通的竖线，写在代码里也一样。 */
private fun BlockParser.addCell(cell: Span) {
    var from = text.skipBlanks(cell.start, cell.end)
    var at = from
    while (at < cell.end) {
        if (text[at] == '\\') {
            if (at + 1 < cell.end && text[at + 1] == '|') {
                out.segments.add(Segment(from, at, endsLine = false))
                from = at + 1
            }
            at++
        }
        at++
    }
    out.segments.add(Segment(from, cell.end, endsLine = false))
}

// endregion
