package com.welape.markio.text

// 回车、退格、Tab。

internal fun Page.enter(select: Span): Typed? {
    val at = line(select.start)
    val line = this[at]
    // 光标在记号前面，或者选了几行，都照平常的来。
    if (select.start < line.inner || select.end > line.tail) return null
    if (line.isTable) return nextRow(at)
    if (line.isVerbatim) {
        val indent = text.string(line.inner, minOf(text.skipBlanks(line.inner, line.tail), select.start))
        return Typed.put(newline + margin(line, line.inner) + indent, select)
    }
    if (isEmpty(line)) return leave(at, select)
    val bullet = line.bullet
    if (bullet != null) {
        val next = nextSign(text.string(bullet.range), bullet.kind)
        val typed = Typed.put(newline + text.string(line.start, bullet.range.start) + next, select)
        return if (bullet.kind == PaintBullet.Kind.Number) Typed(typed.edits + renumbered(at), typed.select) else typed
    }
    // 另起一段要空一行。还在引用、列表里，新的一段也留在里面。
    val margin = margin(line, line.inner)
    return Typed.put(newline + (if (line.quote > 0) margin.trimmedEnd() else "") + newline + margin, select)
}

/** 下一项的记号。勾过的任务，下一项是没勾的。 */
private fun nextSign(sign: String, kind: PaintBullet.Kind): String = when (kind) {
    PaintBullet.Kind.Dot -> sign
    is PaintBullet.Kind.Task -> sign.substringBefore('[') + "[ ] "
    PaintBullet.Kind.Number -> {
        val digits = sign.takeWhile { it.isAsciiDigit }
        "${(digits.toIntOrNull() ?: 0) + 1}" + sign.drop(digits.length)
    }
}

/** 中间多了一项，后面原来接着数的跟着加一。 */
private fun Page.renumbered(after: Int): List<TextEdit> {
    val first = this[after]
    var (_, last) = number(first) ?: return emptyList()
    val edits = ArrayList<TextEdit>()
    var next = itemEnd(after)
    while (next < count) {
        val line = this[next]
        if (line.quote != first.quote || line.level != first.level) break
        val (range, value) = number(line) ?: break
        if (value != last + 1) break
        last = value
        edits.add(TextEdit(range, (value + 1).toString()))
        next = itemEnd(next)
    }
    return edits
}

private fun Page.number(line: Page.Line): Pair<Span, Int>? {
    val bullet = line.bullet?.takeIf { it.kind == PaintBullet.Kind.Number } ?: return null
    var end = bullet.range.start
    while (end < bullet.range.end && text[end].isAsciiDigit) end++
    val range = Span(bullet.range.start, end)
    return text.string(range).toIntOrNull()?.let { range to it }
}

/** 空着的一项、空着的一行引用里又按了回车：退出一层。 */
private fun Page.leave(at: Int, select: Span): Typed? {
    val line = this[at]
    if (line.bullet != null) return outdent(at, select) ?: dropSign(at, select)
    return if (line.quote > 0) dropQuote(at, select) else null
}

internal fun Page.backspace(select: Span): Typed? {
    if (!select.isEmpty) return null
    val caret = select.start
    val at = line(caret)
    val line = this[at]
    if (line.isTable) {
        // 格子的开头再往前就是竖线，删了整张表会散。
        val cells = line.look.cells
        val cell = cells.indexOfFirst { it.range.start == caret }
        return if (cell < 0) null else Typed.go(Span.at(if (cell > 0) cells[cell - 1].range.end else caret))
    }
    if (caret == line.inner && line.bullet != null) return outdent(at, select) ?: dropSign(at, select)
    if (line.kind is PaintKind.Heading && caret > line.inner) {
        val sign = text.trim(line.inner, caret).end
        if (text.run('#', line.inner) >= sign - line.inner) {
            return Typed.keeping(listOf(TextEdit(Span(line.inner, caret), "")), select)
        }
    }
    if (caret == line.inner && line.quote > 0 && line.level == 0) return dropQuote(at, select)
    // 上面隔着一个空行就是另一段，一次并过去。
    if (caret != line.start || at < 2 || this[at - 1].kind != PaintKind.Gap || line.isVerbatim) return null
    val above = this[at - 2]
    val isText = above.kind is PaintKind.Heading || above.kind == PaintKind.Body || above.kind == PaintKind.Blank
    if (!line.isBlank && !isText || above.isVerbatim || above.isTable) return null
    return Typed.keeping(listOf(TextEdit(Span(above.tail, caret), "")), select)
}

/** 列表里换一层，表格里换一格，代码里缩进。别处什么也不做：正文行首的空格会把一段变成代码。 */
internal fun Page.tab(select: Span, isDeeper: Boolean): Typed {
    val at = line(select.start)
    val line = this[at]
    if (line.isTable) return nextCell(at, select.start, isForward = isDeeper) ?: Typed.go(select)
    if (line.isVerbatim) return shiftCode(select, isDeeper)
    val item = itemOf(at)
    val moved = if (item < 0) null else if (isDeeper) indent(item, select) else outdent(item, select)
    return moved ?: Typed.go(select)
}

private const val STEP = 4

/** 代码里没选字就在光标处空出四格，选了就整行整行地挪。 */
private fun Page.shiftCode(select: Span, isDeeper: Boolean): Typed {
    if (isDeeper && select.isEmpty) return Typed.put(" ".repeat(STEP), select)
    val edits = (line(select.start)..line(select.end)).mapNotNull { at ->
        val line = this[at]
        val inner = line.inner
        if (!line.isVerbatim) return@mapNotNull null
        if (isDeeper) return@mapNotNull if (isEmpty(line)) null else TextEdit(Span.at(inner), " ".repeat(STEP))
        val width = if (inner < line.tail && text[inner] == '\t') 1 else minOf(text.run(' ', inner), STEP, line.tail - inner)
        if (width > 0) TextEdit(Span(inner, inner + width), "") else null
    }
    return Typed.keeping(edits, select)
}

// region 列表里换一层

/** 整项连同下面的往里一层，成为上一项的下级。 */
private fun Page.indent(item: Int, select: Span): Typed? {
    val before = itemBefore(item)
    if (before < 0) return null
    val bullet = this[before].bullet ?: return null
    val own = this[item].bullet ?: return null
    // 上一项的正文从哪里开始，这一项的记号就放到哪里。任务的方框不算。
    val width = " ".repeat(text.string(bullet.range).substringBefore('[').length)
    val margin = own.range.start - this[item].start
    val edits = (item until itemEnd(item)).mapNotNull { at ->
        val line = this[at]
        // 后几行放在外层的记号和缩进后面。
        val place = if (at == item) own.range.start else minOf(line.start + margin, line.inner)
        if (line.isBlank) null else TextEdit(Span.at(place), width)
    }
    return Typed.keeping(edits, select)
}

/** 往外一层。已经在最外面就是空的。 */
private fun Page.outdent(item: Int, select: Span): Typed? {
    val line = this[item]
    val own = (line.bullet ?: return null).range.start - line.start
    val outer = outerSign(item)
    if (outer < 0 || own <= outer) return null
    val edits = (item until itemEnd(item)).mapNotNull { at ->
        val each = this[at]
        val end = each.start + own
        val start = end - (own - outer)
        val gone = text.skipBlanks(start, maxOf(start, minOf(end, each.tail)))
        if (each.isBlank || gone <= start) null else TextEdit(Span(start, gone), "")
    }
    return Typed.keeping(edits, select)
}

/** 上一层的记号在第几个字，没有上一层就是 -1。 */
private fun Page.outerSign(item: Int): Int {
    val line = this[item]
    for (at in item - 1 downTo 0) {
        val above = this[at]
        if (above.quote < line.quote) break
        if (above.level < line.level) above.bullet?.let { return it.range.start - above.start }
    }
    return -1
}

/** 去掉记号，变成普通的一段。上面还有别的项时要空一行，不然会算作上一项的后半段。 */
private fun Page.dropSign(at: Int, select: Span): Typed? {
    val line = this[at]
    val bullet = line.bullet ?: return null
    val follows = at > 0 && this[at - 1].let { it.level > 0 && !it.isBlank }
    val margin = text.string(line.start, bullet.range.start)
    val gap = if (follows) margin.trimmedEnd() + newline + margin else margin
    return Typed.keeping(listOf(TextEdit(Span(line.start, bullet.range.end), gap)), select)
}

/** 去掉最里面一层引用。 */
private fun Page.dropQuote(at: Int, select: Span): Typed? {
    val line = this[at]
    val head = text.string(line.start, line.inner)
    if ('>' !in head) return null
    val outer = head.substringBeforeLast('>')
    val follows = at > 0 && this[at - 1].let { it.quote >= line.quote && !it.isBlank }
    val gap = if (follows) outer.trimmedEnd() + newline + outer else outer
    return Typed.keeping(listOf(TextEdit(Span(line.start, line.inner), gap)), select)
}

// endregion
// region 表格

/** 下面加一行空的，光标在第一格。最后一行本来就空着，再按就是写完了，离开表格。 */
private fun Page.nextRow(at: Int): Typed? {
    val line = this[at]
    val margin = margin(line, line.inner)
    val isLast = at + 1 >= count || this[at + 1].kind != PaintKind.Table
    if (line.kind == PaintKind.Table && isLast && line.look.cells.all { it.range.isEmpty }) {
        return Typed.put(margin.trimmedEnd() + newline + margin, Span(line.start, line.tail))
    }
    val head = (at downTo 0).firstOrNull { this[it].kind == PaintKind.TableHead } ?: return null
    // 表头下面是分隔线，新的一行放在它后面。
    val end = this[if (at == head) head + 1 else at].tail
    val start = newline + margin
    val row = "  |".repeat(this[head].look.cells.size)
    return Typed(listOf(TextEdit(Span.at(end), "$start|$row")), Span.at(end + start.length + 2))
}

/** 前后一格，整格选中。最后一格再往后就加一行。 */
private fun Page.nextCell(at: Int, caret: Int, isForward: Boolean): Typed? {
    val own = this[at].look.cells
    val here = own.indexOfLast { it.range.start <= caret }
    own.getOrNull(if (isForward) here + 1 else maxOf(here, 0) - 1)?.let { return Typed.go(it.range) }
    // 表头和第一行中间隔着一条分隔线。
    val near = if (isForward) at + 1 until minOf(at + 3, count) else at - 1 downTo maxOf(at - 2, 0)
    val row = near.map { this[it] }.firstOrNull { it.kind == PaintKind.Table || it.kind == PaintKind.TableHead }
    val cell = row?.look?.cells?.let { if (isForward) it.firstOrNull() else it.lastOrNull() }
    if (cell != null) return Typed.go(cell.range)
    return if (isForward) nextRow(at) else null
}

// endregion
