package com.welape.markio.code

import android.graphics.Canvas
import android.graphics.Paint
import android.graphics.Path
import android.graphics.RectF
import android.text.TextPaint
import com.welape.markio.design.Use
import com.welape.markio.text.Span
import kotlin.math.max
import kotlin.math.min
import kotlin.math.round

/** 源码那一面怎么画：当前行、缩进线、选中的、字、光标、行号、小三角。 */
internal class CodeArt(private val view: CodeView) {
    private val ink = Paint(Paint.ANTI_ALIAS_FLAG)
    private val shape = Path()
    private val style get() = view.style

    // region 光标一亮一灭

    private var since = 0L
    private val blink = object : Runnable {
        override fun run() {
            if (!view.isFocused || !view.hasWindowFocus()) return
            view.invalidate()
            view.postDelayed(this, BLINK)
        }
    }

    /** 光标动了，从亮着开始重新数。 */
    fun wake() {
        since = view.now
        view.removeCallbacks(blink)
        if (view.isFocused) view.postDelayed(blink, BLINK)
    }

    private val isLit get() = (view.now - since) / BLINK % 2 == 0L

    // endregion

    fun draw(canvas: Canvas, seen: List<CodeView.Seen>) {
        val gutter = view.gutter.toFloat()
        val here = view.lines.line(view.head)
        ink.style = Paint.Style.FILL
        // 正写着的一行有底色，从头到尾一整条。
        if (view.select.isEmpty) for (one in seen) if (one.bit.line == here) fill(canvas, 0f, one.y.toFloat(), view.width.toFloat(), one.bottom.toFloat(), Use.Sunk)
        canvas.save()
        canvas.clipRect(gutter, 0f, view.width.toFloat(), view.height.toFloat())
        guides(canvas, seen)
        marks(canvas, seen)
        if (!view.select.isEmpty) for (box in view.boxes(view.select, seen)) fill(canvas, box.left, box.top, box.right, box.bottom, Use.Sel)
        for (one in seen) {
            canvas.save()
            canvas.translate((view.left - view.side).toFloat(), one.y + style.drop)
            one.strip.layout.draw(canvas)
            canvas.restore()
        }
        if (style.showsBlanks) blanks(canvas, seen)
        // 还没定下来的字，底下有一条线。
        view.composing?.let { for (box in view.boxes(it, seen)) fill(canvas, box.left, box.bottom - style.dp(3f), box.right, box.bottom - style.dp(1.5f), Use.Ink2) }
        if (view.isFocused && view.isFree && view.select.isEmpty && isLit) view.box(view.head)?.let { fill(canvas, it.left - style.dp(1f), it.top + style.dp(2f), it.left + style.dp(1f), it.bottom - style.dp(2f), Use.Accent) }
        for (one in seen) if (view.lines.start(one.bit.line) in view.folds.shut) pill(canvas, one)
        canvas.restore()
        numbers(canvas, seen, here)
        view.touch.draw(canvas)
        bar(canvas)
    }

    private fun fill(canvas: Canvas, left: Float, top: Float, right: Float, bottom: Float, use: Use) {
        ink.color = style.color(use)
        canvas.drawRect(left, top, right, bottom, ink)
    }

    // region 行号

    private val figures = TextPaint(Paint.ANTI_ALIAS_FLAG)

    private fun numbers(canvas: Canvas, seen: List<CodeView.Seen>, here: Int) {
        val gutter = view.gutter.toFloat()
        // 往右翻的时候，字从行号底下过去。
        if (view.side > 0) fill(canvas, 0f, 0f, gutter, view.height.toFloat(), Use.Page)
        figures.typeface = style.face
        figures.textSize = style.size * CodeStyle.NUMBER
        figures.textAlign = Paint.Align.RIGHT
        val right = gutter - style.dp(CodeStyle.ARROW)
        for (one in seen) if (one.bit.part == 0) {
            if (view.lines.start(one.bit.line) in view.editor.flagStarts) {
                ink.color = style.color(Use.Accent)
                canvas.drawRoundRect(style.dp(2f), one.y + style.dp(3f), style.dp(5.5f), one.y + style.lineHeight - style.dp(3f), style.dp(1.75f), style.dp(1.75f), ink)
            }
            figures.color = style.color(if (one.bit.line == here) Use.Ink else Use.Ink3)
            canvas.drawText("${one.bit.line + 1}", right, one.y + style.base, figures)
            val start = view.lines.start(one.bit.line)
            if (view.folds.section(start) != null) arrow(canvas, right + style.dp(CodeStyle.ARROW / 2), one.y + style.lineHeight / 2f, start in view.folds.shut)
        }
    }

    private fun arrow(canvas: Canvas, x: Float, y: Float, isShut: Boolean) {
        val (long, short) = style.dp(4f) to style.dp(2.2f)
        shape.rewind()
        if (isShut) { shape.moveTo(x - short, y - long); shape.lineTo(x + short, y); shape.lineTo(x - short, y + long) } else { shape.moveTo(x - long, y - short); shape.lineTo(x, y + short); shape.lineTo(x + long, y - short) }
        ink.color = style.color(if (isShut) Use.Accent else Use.Ink3)
        ink.style = Paint.Style.STROKE
        ink.strokeWidth = style.dp(1.6f)
        ink.strokeCap = Paint.Cap.ROUND
        ink.strokeJoin = Paint.Join.ROUND
        canvas.drawPath(shape, ink)
        ink.style = Paint.Style.FILL
    }

    // endregion

    /** 折着的那一行后面画一个小牌子，点它就打开。 */
    fun pill(one: CodeView.Seen): RectF {
        val end = view.content(one.bit.line).end
        val box = view.box(end) ?: RectF()
        val height = round(style.size * 1.15f)
        return RectF(box.left + style.cell, box.centerY() - height / 2, box.left + style.cell * 4, box.centerY() + height / 2)
    }

    private fun pill(canvas: Canvas, one: CodeView.Seen) {
        val box = pill(one)
        ink.color = style.color(Use.Wash)
        canvas.drawRoundRect(box, style.dp(4f), style.dp(4f), ink)
        ink.color = style.color(Use.WashInk)
        for (step in -1..1) canvas.drawCircle(box.centerX() + step * style.dp(5f), box.centerY(), style.dp(1.3f), ink)
    }

    /** 缩进线。一格是四个空格，附近有只缩两个的就按两个。 */
    private fun guides(canvas: Canvas, seen: List<CodeView.Seen>) {
        var last = 0
        val deep = seen.filter { it.bit.part == 0 }.map { one ->
            val words = one.strip.words
            var (at, columns) = 0 to 0
            while (at < words.length && columns < 200 && (words[at] == ' ' || words[at] == '\t')) columns += if (words[at++] == '\t') CodeStyle.TAB - columns % CodeStyle.TAB else 1
            // 空行接着上一行画，线才不断。
            if (at >= words.length) columns = last
            last = columns
            one to columns
        }
        val step = if (deep.any { it.second % 4 == 2 }) 2 else 4
        ink.color = style.color(Use.Line)
        for ((one, columns) in deep) for (column in 0 until columns step step) {
            val x = round(view.left - view.side + column * style.cell)
            canvas.drawRect(x, one.y.toFloat(), x + max(1f, style.dp(0.7f)), one.bottom.toFloat(), ink)
        }
    }

    /** 找到的都标出来，停着的那一处深一点；以及跳转落点的 `Use.Mark` 闪亮。 */
    private fun marks(canvas: Canvas, seen: List<CodeView.Seen>) {
        if (seen.isEmpty()) return
        val from = view.lines.start(seen.first().bit.line)
        val to = view.lines.range(seen.last().bit.line).end
        if (view.hits.isNotEmpty()) {
            eachMark(view.hits, view.hit, Span(from, to)) { range, isNow -> for (box in view.boxes(range, seen)) mark(canvas, box, isNow, ink, style.color(Use.Accent), style.density) }
        }
        val flash = view.flashRange ?: return
        if (view.flashAlpha <= 0f || view.lines.count == 0) return
        val at = flash.start.coerceIn(0, view.text.count)
        val lineIdx = view.lines.line(at)
        val lineSpan = view.lines.range(lineIdx)
        val lineText = view.text.string(lineSpan).trim()
        val isHeadingOrTask = lineText.startsWith("#") || lineText.startsWith("- [ ]") || lineText.startsWith("- [x]") || lineText.startsWith("- [X]") || lineText.startsWith("* [ ]") || lineText.startsWith("* [x]")
        val targetSpan = if (flash.isEmpty || isHeadingOrTask) {
            var endPos = lineSpan.end
            while (endPos > lineSpan.start && (view.text[endPos - 1] == '\n' || view.text[endPos - 1] == '\r')) endPos--
            Span(lineSpan.start, max(lineSpan.start, endPos))
        } else {
            Span(at, flash.end.coerceIn(at, view.text.count))
        }
        if (targetSpan.end < from || targetSpan.start > to) return
        val baseRgb = style.color(Use.Mark) and 0xFFFFFF
        val fillA = (0x7A * view.flashAlpha).toInt().coerceIn(0, 255)
        val strokeA = (0xC8 * view.flashAlpha).toInt().coerceIn(0, 255)
        val r = 4 * style.density
        for (box in view.boxes(targetSpan, seen)) {
            val own = RectF(box.left - 2 * style.density, box.top + style.density, box.right + 2 * style.density, box.bottom - style.density)
            ink.style = Paint.Style.FILL
            ink.color = baseRgb or (fillA shl 24)
            canvas.drawRoundRect(own, r, r, ink)
            ink.style = Paint.Style.STROKE
            ink.strokeWidth = style.density
            ink.color = baseRgb or (strokeA shl 24)
            canvas.drawRoundRect(own, r, r, ink)
            ink.style = Paint.Style.FILL
        }
    }

    /** 空格画成小点，制表符画成短横。 */
    private fun blanks(canvas: Canvas, seen: List<CodeView.Seen>) {
        ink.color = style.color(Use.Ink3)
        for (one in seen) for (row in 0 until one.strip.layout.lineCount) {
            val layout = one.strip.layout
            val y = one.y + (row + 0.5f) * style.lineHeight
            for (at in layout.getLineStart(row) until min(layout.getLineEnd(row), layout.getLineStart(row) + 400)) {
                val unit = one.strip.words[at]
                if (unit != ' ' && unit != '\t' && unit != '\u3000') continue
                val x = view.left - view.side + layout.getPrimaryHorizontal(at)
                val wide = if (at + 1 < layout.getLineEnd(row)) layout.getPrimaryHorizontal(at + 1) + view.left - view.side - x else style.cell
                if (unit == ' ') canvas.drawCircle(x + wide / 2, y, style.dp(0.9f), ink)
                else canvas.drawRect(x + style.dp(2f), y - style.dp(0.5f), x + max(style.cell, wide) - style.dp(2f), y + style.dp(0.5f), ink)
            }
        }
    }

    /** 自己画的滚动条：全篇有多高说不准，按行数算。 */
    private fun bar(canvas: Canvas) {
        val box = view.touch.bar() ?: return
        ink.color = style.color(Use.Ink3) and 0xFFFFFF or ((if (view.touch.isDraggingBar) 0xCC else 0x80) shl 24)
        canvas.drawRoundRect(box, box.width() / 2, box.width() / 2, ink)
    }

    private companion object {
        const val BLINK = 530L
    }
}

/** 从前往后排好的几万处里，只挑看得见的画。 */
internal inline fun eachMark(hits: List<Span>, now: Int, seen: Span, draw: (Span, Boolean) -> Unit) {
    var low = 0
    var high = hits.size
    while (low < high) {
        val middle = (low + high) / 2
        if (hits[middle].end < seen.start) low = middle + 1 else high = middle
    }
    while (low < hits.size && hits[low].start <= seen.end) { draw(hits[low], low == now); low++ }
}

internal fun mark(canvas: Canvas, box: RectF, isNow: Boolean, ink: Paint, color: Int, density: Float) {
    val own = RectF(box.left - density, box.top + density, box.right + density, box.bottom - density)
    ink.style = Paint.Style.FILL
    ink.color = color and 0xFFFFFF or ((if (isNow) 0x52 else 0x26) shl 24)
    canvas.drawRoundRect(own, 3 * density, 3 * density, ink)
    if (!isNow) return
    ink.style = Paint.Style.STROKE
    ink.strokeWidth = 1.5f * density
    ink.color = color
    canvas.drawRoundRect(own, 3 * density, 3 * density, ink)
    ink.style = Paint.Style.FILL
}
