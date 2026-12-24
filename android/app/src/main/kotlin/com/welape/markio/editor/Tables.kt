package com.welape.markio.editor

import android.graphics.text.LineBreakConfig
import android.os.Build
import android.text.Layout
import android.text.Spannable
import android.text.SpannableString
import android.text.StaticLayout
import android.text.TextPaint
import com.welape.markio.design.Use
import com.welape.markio.text.PaintCell
import com.welape.markio.text.PaintLine
import com.welape.markio.text.Span
import com.welape.markio.text.shifted
import kotlin.math.abs
import kotlin.math.ceil
import kotlin.math.max
import kotlin.math.round

/** 表格：每一栏对齐。放得下的靠收起来的竖线把字推到位，放不下的每一格自己折行。 */
internal class Tables(private val page: PageStyle, private val again: (PaintLine, Spannable) -> Unit) {
    private class Line(val range: Span, val look: LineLook, val widths: List<Float>)

    fun align(table: Span, text: Spannable, caret: Span) {
        val lines = ArrayList<Line>()
        var at = table.start
        while (at < table.end) {
            val range = text.line(at)
            at = max(range.end, at + 1)
            val look = text.look(range.start)?.takeIf { it.cells.isNotEmpty() } ?: continue
            lines += Line(range, look, look.cells.map { width(it.words) })
        }
        val count = lines.maxOfOrNull { it.widths.size } ?: return
        var columns = List(count) { column -> lines.maxOf { it.widths.getOrElse(column) { 0f } } }
        val gap = page.size * 1.4f
        val room = page.width - lines[0].look.indent - gap * (count - 1) - 2 * page.tablePad - page.dp(1f)
        val isWrapped = columns.sum() > room
        columns = if (isWrapped) squeeze(columns, room) else spread(columns, room)
        for (line in lines) {
            var left = page.tablePad
            val cells = line.look.cells.mapIndexed { index, cell -> cell.copy(left = left, width = columns[index]).also { left += columns[index] + gap } }
            when {
                !isWrapped -> push(if (line.look.isWrapped) restore(line, text) else line, cells, text)
                holds(line.range, caret.start, text) || holds(line.range, caret.end, text) -> expose(line, cells, text)
                else -> wrap(line, cells, text)
            }
        }
    }

    /** 光标在不在这一行。篇末没有换行的那一行，停在最后也算。 */
    private fun holds(line: Span, place: Int, text: CharSequence) = place in line || place == line.end && place == text.length && text[place - 1] != '\n'

    /** 单独量的时候，系统不算头尾两边的字距，放进一行里却要算。 */
    private fun width(words: CharSequence) = if (words.isEmpty()) 0f else ceil(Layout.getDesiredWidth(words, TextPaint()) + abs(page.skin.type.tracking * page.size))

    /** 先前折着行、露着原文的，照原本的样子重涂。 */
    private fun restore(line: Line, text: Spannable): Line {
        again((line.look.plain ?: return line).shifted(line.range.start), text)
        val look = text.look(line.range.start) ?: return line
        return Line(line.range, look.copy(isFirst = line.look.isFirst, isLast = line.look.isLast), line.widths)
    }

    private fun push(line: Line, cells: List<LineLook.Cell>, text: Spannable) {
        var end = 0f
        for ((cell, width) in cells.zip(line.widths)) {
            val slack = max(0f, cell.width - width)
            val start = cell.left + when (cell.align) {
                PaintCell.Align.START -> 0f
                PaintCell.Align.CENTER -> slack / 2
                PaintCell.Align.END -> slack
            }
            // 格子前面收着的竖线和空格，撑到这一格该开始的地方。
            val sign = line.range.start + cell.start - 1
            if (sign >= line.range.start) for (old in text.getSpans(sign, sign + 1, Folded::class.java)) {
                val (from, to) = text.getSpanStart(old) to text.getSpanEnd(old)
                if (from > sign || to <= sign) continue
                text.removeSpan(old)
                // 系统把宽度取整，差的零头记着，后面几栏不会越差越多。
                val push = Folded(max(0f, start - end))
                text.put(push, from, to)
                end += push.width
            }
            end += width
        }
        text.set(line.look.copy(cells = cells), line.range.start, page)
    }

    /** 栏里放不下，每一格自己折行。原文收起来，字由 [LineArt] 照着画。 */
    private fun wrap(line: Line, cells: List<LineLook.Cell>, text: Spannable) {
        val height = max(page.lineHeight, cells.maxOf { cell(it, page)?.height?.toFloat() ?: 0f }) + round(page.size * 0.7f)
        text.clear(line.range.start, line.range.end)
        val tail = if (text[line.range.end - 1] == '\n') line.range.end - 1 else line.range.end
        text.put(Folded(), line.range.start, tail)
        text.dress(Row(line.look.copy(cells = cells, isWrapped = true, isFolded = true, above = height, height = 1f, baseline = 1f), 0f), line.range.start, line.range.end)
    }

    /** 光标在这一行：露出原文。 */
    private fun expose(line: Line, cells: List<LineLook.Cell>, text: Spannable) {
        val (start, end) = line.range
        text.clear(start, end)
        text.dress(Ground(page.mono(), page.codeSize, page.color(Use.Syn), 0f, false), start, end)
        for (cell in cells) text.put(Ink(page.color(Use.Ink)), start + cell.start, start + cell.end)
        val height = round(page.codeSize * 1.7f)
        val look = line.look.copy(
            cells = cells, isWrapped = true, isFolded = false, above = page.dp(6f), height = height, baseline = round(height / 2 + PageStyle.middle(page.codeSize)),
        )
        text.dress(Row(look, 0f), start, end)
    }

    /** 地方有多的，匀给每一栏，表格和正文一样宽。 */
    private fun spread(columns: List<Float>, room: Float): List<Float> {
        val extra = (room - columns.sum()) / columns.size
        return columns.map { it + extra }
    }

    /** 窄的几栏不动，宽的几栏平分剩下的。 */
    private fun squeeze(columns: List<Float>, room: Float): List<Float> {
        val fixed = HashSet<Int>()
        var rest = room
        while (fixed.size < columns.size) {
            val share = rest / (columns.size - fixed.size)
            val narrow = columns.indices.firstOrNull { it !in fixed && columns[it] <= share } ?: break
            fixed += narrow
            rest -= columns[narrow]
        }
        val share = max(page.size * 2, rest / max(1, columns.size - fixed.size))
        return columns.mapIndexed { index, width -> if (index in fixed) width else share }
    }

    companion object {
        /** 自己折行的一格排好的样子。行距比正文紧一点。 */
        fun cell(cell: LineLook.Cell, page: PageStyle): StaticLayout? {
            if (cell.words.isEmpty()) return null
            val words = SpannableString(cell.words)
            val height = round(page.lineHeight * 0.88f)
            words.dress(Row(LineLook(height = height, baseline = round(height / 2 + PageStyle.middle(page.size)), hasSums = words.getSpans(0, words.length, Sum::class.java).isNotEmpty()), 0f), 0, words.length)
            val align = when (cell.align) {
                PaintCell.Align.START -> Layout.Alignment.ALIGN_NORMAL
                PaintCell.Align.CENTER -> Layout.Alignment.ALIGN_CENTER
                PaintCell.Align.END -> Layout.Alignment.ALIGN_OPPOSITE
            }
            return StaticLayout.Builder.obtain(words, 0, words.length, TextPaint(android.graphics.Paint.ANTI_ALIAS_FLAG), max(1, cell.width.toInt()))
                .setAlignment(align).setIncludePad(false).strict().build()
        }
    }
}

/** 句号、逗号、后引号不许跑到行首。 */
internal fun StaticLayout.Builder.strict() = apply {
    if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) setLineBreakConfig(LineBreakConfig.Builder().setLineBreakStyle(LineBreakConfig.LINE_BREAK_STYLE_STRICT).build())
}
