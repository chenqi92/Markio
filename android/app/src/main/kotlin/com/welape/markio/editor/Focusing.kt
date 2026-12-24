package com.welape.markio.editor

import android.text.Spannable
import com.welape.markio.text.PaintKind
import com.welape.markio.text.Span

/** 光标在的那一段：上下到空行为止，代码块、公式、图表整个算一段。一段最多看这么多行，几千行不空的不一直找下去。 */
internal fun Spannable.passage(place: Int): Span {
    val own = line(place)
    val isBlock = isInBlock(own.start)
    fun belongs(line: Span) = isBlock && isInBlock(line.start) || !isBlock && (line.start until line.end).any { !this[it].isWhitespace() } && !isInBlock(line.start)
    if (!belongs(own)) return own
    var (start, end) = own
    repeat(MOST) { val before = if (start > 0) line(start - 1) else return@repeat; if (belongs(before)) start = before.start else return@repeat }
    repeat(MOST) { val after = if (end < length) line(end) else return@repeat; if (belongs(after)) end = after.end else return@repeat }
    return Span(start, end)
}

private fun Spannable.isInBlock(place: Int) = look(place).let { it?.block == LineLook.Block.Code || it?.kind is PaintKind.Drawing }

private const val MOST = 500
