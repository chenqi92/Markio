package com.welape.markio.text

// 工具条上的按钮：行内的样式、链接，一段是什么，单独放一块。

internal enum class Style(val sign: String, val run: PaintRun.Kind) {
    STRONG("**", PaintRun.Kind.Strong),
    EMPHASIS("*", PaintRun.Kind.Emphasis),
    STRIKE("~~", PaintRun.Kind.Strike),
    HIGHLIGHT("==", PaintRun.Kind.Highlight),
    CODE("`", PaintRun.Kind.Code),
}

/**
 * 给选中的字加上样式，已经有了就去掉。没有选字时插入一对记号，光标停在中间。
 *
 * 样式不能跨段，选了几行就一行行地加。
 */
internal fun Page.toggle(style: Style, select: Span): Typed? {
    val edits = pieces(select).flatMap { piece -> covering(piece, style)?.let { unwrap(it, style) } ?: wrap(piece, style) }
    if (edits.isNotEmpty()) return selecting(edits, select, style)
    val caret = select.start
    val line = this[line(caret)]
    if (!select.isEmpty || line.isVerbatim || caret < line.inner) return null
    val pair = style.sign + style.sign
    val from = caret - style.sign.length
    val to = minOf(caret + style.sign.length, line.tail)
    // 刚插入的一对空记号，再按一次就收回去。
    if (from >= 0 && text.string(from, to) == pair) return Typed.put("", Span(from, to))
    return Typed(listOf(TextEdit(select, pair)), Span.at(caret + style.sign.length))
}

/** 选区在每一行里占的那一段，去掉两头的空格和各种记号。没有选字时就是光标那里。 */
private fun Page.pieces(select: Span): List<Span> = (line(select.start)..line(select.end)).flatMap { at ->
    val line = this[at]
    if (line.isVerbatim || line.kind == PaintKind.TableRule) return@flatMap emptyList()
    val from = maxOf(select.start, line.inner)
    val to = minOf(select.end, line.tail)
    // 表格里一格一格地加。
    val cells = line.look.cells.map { it.range }.ifEmpty { listOf(Span(line.inner, line.tail)) }
    cells.mapNotNull { cell ->
        val start = maxOf(cell.start, from)
        val end = minOf(cell.end, to)
        if (select.isEmpty && select.start in start..end) return@mapNotNull select
        text.trim(start, maxOf(start, end)).takeIf { !it.isEmpty }
    }
}

/** 已经盖住这一段的同一种样式。 */
private fun Page.covering(piece: Span, style: Style): Span? = this[line(piece.start)].look.runs.lastOrNull { (range, kind) ->
    kind == style.run && if (piece.isEmpty) {
        // 光标正好在两头外面不算在里面，不然没法接着写不带样式的字。
        range.start < piece.start && piece.start < range.end
    } else {
        range.start <= piece.start && piece.end <= range.end
    }
}?.range

private fun Page.unwrap(range: Span, style: Style): List<TextEdit> {
    val most = when (style) {
        Style.EMPHASIS -> 1
        Style.CODE -> Int.MAX_VALUE
        else -> 2
    }
    val signs = if (style == Style.STRONG || style == Style.EMPHASIS) "*_" else style.sign
    // 样式跨了行，这一行里就只有一头有记号。不是记号的字一个也不能删。
    var head = 0
    var tail = 0
    while (head < minOf(most, range.length) && text[range.start + head] in signs) head++
    while (tail < minOf(most, range.length) && text[range.end - 1 - tail] in signs) tail++
    if (head + tail > range.length) return emptyList()
    return listOf(Span(range.start, range.start + head), Span(range.end - tail, range.end)).filter { !it.isEmpty }.map { TextEdit(it, "") }
}

/** 两头加上记号。里面原来同样的样式先去掉，免得套成两层。 */
private fun Page.wrap(piece: Span, style: Style): List<TextEdit> {
    if (piece.isEmpty) return emptyList()
    val runs = this[line(piece.start)].look.runs
    var start = piece.start
    var end = piece.end
    for ((range, kind) in runs) {
        // 选区切开了另一段样式，就把那一段整个包进来。
        val isCut = range.start < end && start < range.end && !(range.start <= start && end <= range.end)
        if (!isCut || Style.entries.none { it.run == kind }) continue
        start = minOf(start, range.start)
        end = maxOf(end, range.end)
    }
    val inner = runs.filter { it.kind == style.run && start <= it.range.start && it.range.end <= end }
    return inner.flatMap { unwrap(it.range, style) } + TextEdit(Span.at(start), style.sign) + TextEdit(Span.at(end), style.sign)
}

/** 加完、去完以后，选中的还是原来那几个字，不含记号。 */
private fun Page.selecting(edits: List<TextEdit>, select: Span, style: Style): Typed {
    // 同一处又删又加的合成一处。
    val merged = ArrayList<TextEdit>()
    for (edit in edits.inOrder()) {
        val last = merged.lastOrNull()
        if (last != null && last.range.end == edit.range.start && (last.range.isEmpty || edit.range.isEmpty)) {
            merged[merged.size - 1] = TextEdit(Span(last.range.start, edit.range.end), last.text + edit.text)
        } else {
            merged.add(edit)
        }
    }
    val typed = Typed.keeping(merged, select)
    // 末尾刚加的记号不选进来。
    val isSigned = !select.isEmpty && merged.any { it.range.end == select.end && it.text.isNotEmpty() }
    if (!isSigned || select.end > this[line(select.end)].tail) return typed
    val start = typed.select.start
    return Typed(typed.edits, Span(start, maxOf(start, typed.select.end - style.sign.length)))
}

/** 选中的字变成 `[文字]()`，光标在括号里等着写地址；没选字就先写方括号里的。 */
internal fun Page.link(select: Span): Typed? {
    val line = this[line(select.start)]
    if (line.isVerbatim || line.kind == PaintKind.TableRule || select.end > line.tail) return null
    val at = maxOf(select.start, line.inner)
    val (from, to) = text.trim(at, maxOf(select.end, line.inner))
    if (from == to) return Typed(listOf(TextEdit(Span.at(at), "[]()")), Span.at(at + 1))
    return Typed(listOf(TextEdit(Span.at(from), "["), TextEdit(Span.at(to), "]()")), Span.at(to + 3))
}

// region 一段是什么

/** 把选中的几段换成 `key` 说的。都已经是了就换回正文。 */
internal fun Page.setBlock(key: TextKey, select: Span): Typed? {
    val span = line(select.start)..line(select.end)
    val isOne = span.first == span.last
    val picked = span.filter { at ->
        val line = this[at]
        !line.isVerbatim && !line.isTable && line.kind != PaintKind.Rule && (isOne || !line.isBlank)
    }
    if (picked.isEmpty()) return null
    val isOn = picked.all { isAlready(this[it], key) }
    if (key == TextKey.Quote) return quote(picked.first()..picked.last(), isOn, select)
    val edits = picked.mapIndexedNotNull { index, at ->
        val range = sign(this[at])
        val new = when (if (isOn) TextKey.Body else key) {
            is TextKey.Heading -> "#".repeat((key as TextKey.Heading).level.coerceIn(1, 6)) + " "
            TextKey.Dots -> "- "
            TextKey.Numbers -> "${index + 1}. "
            TextKey.Tasks -> "- [ ] "
            else -> ""
        }
        if (text.string(range) == new) null else TextEdit(range, new)
    }
    return Typed.keeping(edits, select)
}

/** 这一行开头表示它是什么的记号：`## `、`- `、`1. `、`- [ ] `。 */
private fun Page.sign(line: Page.Line): Span {
    line.bullet?.let { return it.range }
    val level = if (line.kind is PaintKind.Heading) text.run('#', line.inner) else 0
    return Span(line.inner, if (level == 0) line.inner else text.skipBlanks(line.inner + level, line.tail))
}

private fun isAlready(line: Page.Line, key: TextKey): Boolean = when (key) {
    is TextKey.Heading -> line.kind == PaintKind.Heading(key.level)
    TextKey.Dots -> line.bullet?.kind == PaintBullet.Kind.Dot
    TextKey.Numbers -> line.bullet?.kind == PaintBullet.Kind.Number
    TextKey.Tasks -> line.bullet?.kind is PaintBullet.Kind.Task
    TextKey.Quote -> line.quote > 0
    else -> false
}

/** 引用要连着中间的空行一起加，不然会断成几块。 */
private fun Page.quote(lines: IntRange, isOn: Boolean, select: Span): Typed {
    val edits = lines.mapNotNull { at ->
        val line = this[at]
        if (!isOn) return@mapNotNull TextEdit(Span.at(line.start), if (line.isBlank && lines.first < lines.last) ">" else "> ")
        val sign = text.find('>', line.start, line.inner)
        if (sign < 0) return@mapNotNull null
        TextEdit(Span(sign, if (sign + 1 < line.inner && text[sign + 1].isBlank) sign + 2 else sign + 1), "")
    }
    return Typed.keeping(edits, select)
}

// endregion

/** 点了任务前面的方框。 */
internal fun Page.check(at: Int): Typed? {
    val task = this[line(at)].bullet?.kind as? PaintBullet.Kind.Task ?: return null
    return Typed(listOf(TextEdit(Span(task.mark, task.mark + 1), if (task.isDone) " " else "x")), Span.at(at))
}

/** 把 `block` 单独放成一段：图片、手写、表格都这么放。光标停在它后面的新一段，或者里面第 `inside` 个字。 */
internal fun Page.insert(block: String, select: Span, inside: Int? = null): Typed {
    val at = line(select.end)
    val line = this[at]
    val range: Span
    val above: String
    if (line.isBlank && line.quote == 0) {
        // 空着的一行直接用掉，否则放到这一段后面。
        range = Span(line.start, line.tail)
        above = if (at > 0 && !this[at - 1].isBlank) newline else ""
    } else {
        range = Span.at(lastOfBlock(at))
        above = newline + newline
    }
    // 光标自己占一段，前后都隔开：挨着图片写，图片就不再单独成段了。
    val below = line(range.end) + 1
    val put = above + block + newline + newline
    val isApart = below >= count || this[below].isBlank
    return Typed(listOf(TextEdit(range, if (isApart) put else put + newline)), Span.at(range.start + (inside?.plus(above.length) ?: put.length)))
}

/** 光标所在的一段、一张表、一个代码块、整个列表，到哪里结束。 */
private fun Page.lastOfBlock(at: Int): Int {
    var last = this[at]
    val isVerbatim = last.isVerbatim
    for (next in at + 1 until count) {
        val line = this[next]
        val isInside = line.level > 0 || line.quote > 0
        if (!isInside && !(if (line.isBlank) last.isVerbatim && isVerbatim else !last.isBlank)) break
        last = line
    }
    return last.tail
}
