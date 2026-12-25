package com.welape.markio.editor

import android.graphics.Canvas
import android.graphics.Matrix
import android.graphics.Paint
import android.graphics.Path
import android.graphics.RectF
import android.graphics.Typeface
import android.text.Layout
import android.text.Spanned
import android.text.TextPaint
import android.text.TextUtils
import androidx.core.graphics.PathParser
import androidx.core.graphics.withSave
import androidx.core.graphics.withTranslation
import com.welape.markio.design.Glyph
import com.welape.markio.design.Use
import com.welape.markio.text.PaintKind
import com.welape.markio.text.Span
import kotlin.math.max
import kotlin.math.min
import kotlin.math.round
import kotlin.math.roundToInt

/**
 * 字以外的东西：底色、竖线、方框、图。字由系统排，这些按 [LineLook] 画在字的下面和上面。
 *
 * 坐标从正文左上角算起，正文宽 `page.width`。
 */
class LineArt(
    private val page: PageStyle,
    private val sight: (String) -> Pictures.Sight?,
    private val pictureAlpha: (String) -> Float = { 1f },
) {
    private val skin = page.skin
    private val slots = skin.slots
    private val size = page.size
    private val radius = page.dp(skin.shape.radius.value)
    private val radiusLarge = page.dp(skin.shape.radiusLarge.value)
    private val fill = Paint(Paint.ANTI_ALIAS_FLAG)
    private val pen = Paint(Paint.ANTI_ALIAS_FLAG).apply { style = Paint.Style.STROKE }
    private val words = TextPaint(Paint.ANTI_ALIAS_FLAG)
    private val photoPaint = Paint(Paint.FILTER_BITMAP_FLAG)
    private val path = Path()

    /** 一段从哪里到哪里。`top` 到 `bottom` 连段前段后一起算。 */
    private class Place(val look: LineLook, val range: Span, val lines: IntRange, val top: Float, val bottom: Float, val baseline: Float) {
        val height get() = bottom - top
    }

    // region 哪几段

    /** `from` 到 `to` 这段高度里的每一段，画一遍。 */
    fun under(canvas: Canvas, layout: Layout, from: Float, to: Float) = each(layout, from, to) { place ->
        rules(canvas, place, place.range.start == 0, place.range.end == layout.text.length)
        ground(canvas, place)
        if (!place.look.isFolded) washes(canvas, layout, place)
    }

    fun over(canvas: Canvas, layout: Layout, from: Float, to: Float) = each(layout, from, to) { place ->
        val look = place.look
        if (!look.isFolded) dots(canvas, layout, place)
        look.bullet?.let { bullet(canvas, place, it) }
        look.picture?.let { picture(canvas, place, it) }
        look.figure?.let { figure(canvas, place, it) }
        if (look.kind == PaintKind.Rule && look.isFolded) line(canvas, look.indent, round((place.top + place.bottom) / 2), page.dp(1f), Use.Edge)
        if (look.isWrapped && look.isFolded) cells(canvas, place)
        if (look.block == LineLook.Block.Credential && look.isFolded) mask(canvas, place)
        (look.kind as? PaintKind.Callout)?.let { callout(canvas, place, Callout.of(it.kind)) }
    }

    private inline fun each(layout: Layout, from: Float, to: Float, work: (Place) -> Unit) {
        val text = layout.text as? Spanned ?: return
        var at = text.line(layout.getLineStart(layout.getLineForVertical(max(0f, from).toInt()))).start
        while (at < text.length) {
            val line = text.line(at)
            val first = layout.getLineForOffset(at)
            val top = layout.getLineTop(first).toFloat()
            if (top > to) return
            val last = layout.getLineForOffset(line.end - 1)
            text.row(at)?.let { work(Place(it.look, line, first..last, top, layout.getLineBottom(last).toFloat(), layout.getLineBaseline(first).toFloat())) }
            at = line.end
        }
    }

    // endregion

    // region 字的下面

    /** 稿纸上的横线，和两边的竖线。头一段往上、末一段往下，一直画到纸边。 */
    private fun rules(canvas: Canvas, place: Place, isTop: Boolean, isEnd: Boolean) {
        if (!page.isRuled) return
        fill.color = page.color(Use.Rule)
        val hair = page.dp(1f)
        val top = place.top - if (isTop) SPILL else 0f
        val bottom = place.bottom + if (isEnd) SPILL else 0f
        if (place.look.block == null && place.look.picture == null && place.look.kind !is PaintKind.Drawing && !(place.look.isFolded && place.look.kind == PaintKind.Rule)) {
            // 从最后一行往上，一格一条。标题一行占两格的，中间那条会从字上穿过去，不画。
            val tall = max(1, (place.look.height / page.lineHeight).roundToInt())
            var at = if (isEnd) -(SPILL / page.lineHeight).toInt() else 0
            while (true) {
                val y = place.bottom - page.lineHeight / 6 - at * page.lineHeight
                if (y <= top) break
                if (at <= 0 || at % tall == 0 || y < place.top + place.look.above) canvas.drawRect(-page.dp(12f), round(y), page.width + page.dp(12f), round(y) + hair, fill)
                at++
            }
        }
        for (x in floatArrayOf(-page.dp(13.5f), page.width + page.dp(12f))) canvas.drawRect(x, top, x + page.dp(1.5f), bottom, fill)
    }

    /** 连成一片的几行共用的底。 */
    private fun ground(canvas: Canvas, place: Place) {
        val look = place.look
        when (val block = look.block) {
            LineLook.Block.Code, LineLook.Block.Credential, LineLook.Block.Front -> slab(canvas, place, look.edge, Use.Sunk)
            is LineLook.Block.Callout -> slab(canvas, place, look.edge - page.quoteStep, Callout.of(block.kind).ground)
            LineLook.Block.Quote -> if (slots.quote == "box") slab(canvas, place, look.edge - page.quoteStep, Use.Sunk) else bars(canvas, place)
            LineLook.Block.Table -> table(canvas, place)
            null -> if (look.isBand) {
                fill.color = page.color(Use.Bar)
                canvas.drawRect(-page.margin - SPILL, place.top - SPILL, page.width + page.margin + SPILL, place.bottom - page.dp(12f), fill)
            }
        }
        // 引用里的代码、表格，外面那条竖线照样连着。
        if (look.quote > 0 && look.block != LineLook.Block.Quote && look.block !is LineLook.Block.Callout) bars(canvas, place)
    }

    private fun bars(canvas: Canvas, place: Place) {
        if (slots.quote != "rule") return
        fill.color = page.color(Use.Edge)
        for (level in 0 until place.look.quote) {
            val x = level * page.quoteStep
            canvas.drawRect(x, place.top, x + page.dp(2f), place.bottom, fill)
        }
    }

    /** 头一行圆上面两个角，末一行圆下面两个角，中间的几行接得严丝合缝。 */
    private fun slab(canvas: Canvas, place: Place, left: Float, use: Use) {
        val round = min(radiusLarge, place.height / 2)
        val (upper, lower) = (if (place.look.isFirst) round else 0f) to (if (place.look.isLast) round else 0f)
        path.rewind()
        path.addRoundRect(
            left, place.top, page.width, place.bottom,
            floatArrayOf(upper, upper, upper, upper, lower, lower, lower, lower), Path.Direction.CW,
        )
        fill.color = page.color(use)
        canvas.drawPath(path, fill)
    }

    private fun line(canvas: Canvas, left: Float, y: Float, width: Float, use: Use) {
        fill.color = page.color(use)
        canvas.drawRect(left, y, page.width, y + width, fill)
    }

    private fun table(canvas: Canvas, place: Place) {
        val look = place.look
        val isRule = look.kind == PaintKind.TableRule
        if (look.cells.isEmpty() && !isRule) return
        val thin = page.dp(1f)
        val thick = page.dp(1.5f)
        when (slots.table) {
            "three" -> {
                if (look.isFirst) line(canvas, look.indent, place.top, thick, Use.Ink)
                if (isRule) line(canvas, look.indent, place.top, page.dp(0.8f), Use.Ink)
                if (look.isLast) line(canvas, look.indent, place.bottom - thick, thick, Use.Ink)
            }
            "grid" -> {
                if (look.isFirst) line(canvas, look.indent, place.top, thick, Use.Edge)
                if (!isRule) line(canvas, look.indent, place.bottom - thin, thin, if (look.isLast) Use.Edge else Use.Rule)
                fill.color = page.color(Use.Rule)
                for (cell in look.cells.drop(1)) (look.indent + cell.left - size * 0.7f).let { canvas.drawRect(it, place.top, it + thin, place.bottom, fill) }
                fill.color = page.color(Use.Edge)
                for (x in floatArrayOf(look.indent, page.width - thick)) canvas.drawRect(x, place.top, x + thick, place.bottom, fill)
            }
            "fill" -> if (look.kind == PaintKind.TableHead) {
                fill.color = page.color(Use.Sunk)
                val round = min(radius, place.height / 2)
                canvas.drawRoundRect(look.indent, place.top, page.width, place.bottom, round, round, fill)
            } else if (!isRule && !look.isLast) {
                line(canvas, look.indent, place.bottom - thin, thin, Use.Line)
            }
            else -> if (!isRule) line(canvas, look.indent, place.bottom - thin, thin, Use.Line)
        }
    }

    /** 底下已经垫着一层同样的颜色，再垫就看不出来了。 */
    private fun isOnSunk(look: LineLook) = when (val block = look.block) {
        is LineLook.Block.Callout -> Callout.of(block.kind).ground == Use.Sunk
        LineLook.Block.Quote -> slots.quote == "box"
        else -> look.kind == PaintKind.TableHead && slots.table == "fill"
    }

    /** 荧光、行内代码的底。 */
    private fun washes(canvas: Canvas, layout: Layout, place: Place) {
        val text = layout.text as Spanned
        for (wash in text.getSpans(place.range.start, place.range.end, Wash::class.java)) {
            val isCode = wash.use == Use.Sunk
            val em = wash.size
            val side = if (isCode) PageStyle.washPad(size) else em * 0.08f
            fill.color = page.color(if (isCode && isOnSunk(place.look)) Use.Line else wash.use)
            pieces(layout, Span(text.getSpanStart(wash), text.getSpanEnd(wash)), place.lines) { line, left, right ->
                val y = layout.getLineBaseline(line)
                val box = RectF(left - side, y - em * if (isCode) 1.16f else 0.98f, right + side, y + em * if (isCode) 0.42f else 0.24f)
                val round = min(min(radius, page.dp(if (isCode) 5f else 3f)), box.height() / 2)
                canvas.drawRoundRect(box, round, round, fill)
            }
        }
    }

    /** 折了行的，一行一截。 */
    private inline fun pieces(layout: Layout, range: Span, lines: IntRange, work: (line: Int, left: Float, right: Float) -> Unit) {
        for (line in lines) {
            val from = max(range.start, layout.getLineStart(line))
            val to = min(range.end, layout.getLineVisibleEnd(line))
            if (from >= to) continue
            val left = layout.getPrimaryHorizontal(from)
            work(line, left, if (to >= layout.getLineVisibleEnd(line)) layout.getLineRight(line) else layout.getPrimaryHorizontal(to))
        }
    }

    // endregion

    // region 字的上面

    /** 中文的强调点在字下面。 */
    private fun dots(canvas: Canvas, layout: Layout, place: Place) {
        val text = layout.text as Spanned
        for (mark in text.getSpans(place.range.start, place.range.end, Dots::class.java)) {
            fill.color = mark.color
            for (line in place.lines) {
                val from = max(text.getSpanStart(mark), layout.getLineStart(line))
                val to = min(text.getSpanEnd(mark), layout.getLineVisibleEnd(line))
                for (at in from until to) {
                    if (text[at].code !in 0x3400..0x9FFF) continue
                    val x = layout.getPrimaryHorizontal(at) + mark.size / 2
                    canvas.drawCircle(x, layout.getLineBaseline(line) + mark.size * 0.3f, mark.size * 0.065f, fill)
                }
            }
        }
    }

    private fun bullet(canvas: Canvas, place: Place, bullet: LineLook.Bullet) {
        val start = place.look.indent
        val middle = place.baseline - PageStyle.middle(size)
        when (bullet) {
            is LineLook.Bullet.Dot -> {
                val (x, r) = start - size * 0.8f to size * 0.14f
                if (bullet.level % 2 == 1) {
                    fill.color = page.color(Use.Ink2)
                    canvas.drawCircle(x, middle, r, fill)
                } else {
                    stroke(Use.Ink2, 1.2f)
                    canvas.drawCircle(x, middle, r - page.dp(0.3f), pen)
                }
            }
            is LineLook.Bullet.Number -> {
                write(page.text(), size, Use.Ink2)
                words.fontFeatureSettings = "tnum"
                canvas.drawText(bullet.text, start - size * 0.42f - words.measureText(bullet.text), place.baseline, words)
                words.fontFeatureSettings = null
            }
            is LineLook.Bullet.Task -> box(canvas, box(place.look, place.baseline), bullet.isDone)
        }
    }

    private fun box(canvas: Canvas, box: RectF, isDone: Boolean) {
        val round = min(radius, page.dp(4f))
        if (!isDone) {
            stroke(Use.Edge, 1.4f)
            box.inset(page.dp(0.7f), page.dp(0.7f))
            return canvas.drawRoundRect(box, round, round, pen)
        }
        fill.color = page.color(Use.Accent)
        canvas.drawRoundRect(box, round, round, fill)
        path.rewind()
        path.moveTo(box.left + box.width() * 0.26f, box.top + box.height() * 0.52f)
        path.lineTo(box.left + box.width() * 0.43f, box.top + box.height() * 0.69f)
        path.lineTo(box.left + box.width() * 0.76f, box.top + box.height() * 0.33f)
        stroke(Use.OnAccent, 1.8f)
        canvas.drawPath(path, pen)
    }

    private fun picture(canvas: Canvas, place: Place, picture: LineLook.Picture) {
        if (picture.height <= 0) return
        val box = box(place.look, picture, place.top)
        val round = min(radius, box.height() / 2)
        path.rewind()
        path.addRoundRect(box, round, round, Path.Direction.CW)
        when (val sight = sight(picture.target)) {
            is Pictures.Sight.Photo -> canvas.withSave {
                clipPath(path)
                val alpha = pictureAlpha(picture.target).coerceIn(0f, 1f)
                if (alpha < 1f) {
                    fill.color = page.color(Use.Sunk)
                    drawRect(box, fill)
                }
                photoPaint.alpha = (alpha * 255f).roundToInt().coerceIn(0, 255)
                drawBitmap(sight.image, null, box, photoPaint)
                photoPaint.alpha = 255
            }
            is Pictures.Sight.Ink -> canvas.withTranslation(box.left, box.top) {
                scale(box.width() / max(1f, sight.width), box.height() / max(1f, sight.height))
                sight.drawing.draw(this, page.look)
            }
            null -> {
                fill.color = page.color(Use.Sunk)
                canvas.drawPath(path, fill)
                if (picture.isLater) {
                    val iconSide = page.dp(18f)
                    val glyph = if (picture.percent == null) Glyph.Get else Glyph.Close
                    fill.color = page.color(Use.Ink2)
                    canvas.drawPath(shape(glyph, box.left + page.dp(16f), box.centerY() - iconSide / 2, iconSide), fill)
                    val rawText = picture.percent?.let { "$it%" } ?: picture.laterName
                    write(page.ui(), round(size * 0.86f), Use.Ink2)
                    val shown = TextUtils.ellipsize(rawText, words, max(0f, box.width() - page.dp(56f)), TextUtils.TruncateAt.END)
                    val textY = box.centerY() - (words.ascent() + words.descent()) / 2f
                    canvas.drawText(shown, 0, shown.length, box.left + page.dp(44f), textY, words)
                    return
                }
            }
        }
        if (picture.label.isEmpty() || picture.isInk) return
        write(page.ui(), round(size * 0.82f), Use.Ink2)
        val label = TextUtils.ellipsize(picture.label, words, box.width(), TextUtils.TruncateAt.END)
        canvas.drawText(label, 0, label.length, box.centerX() - words.measureText(label, 0, label.length) / 2, box.bottom + size * 1.25f, words)
    }

    /** 单独一段的公式和图表，放在正中。 */
    private fun figure(canvas: Canvas, place: Place, figure: Figure) {
        val box = box(place.look, figure, place.top, place.bottom)
        val (left, top) = box.left to box.top
        when (val sight = figure.sight) {
            is Figure.Sight.Formula -> {
                val baseline = top + sight.drawing.ascent * figure.scale
                sight.drawing.draw(canvas, left, baseline, figure.scale, page.color(Use.Ink))
                val tag = sight.drawing.tag ?: return
                write(page.text(), size, Use.Ink2)
                canvas.drawText("($tag)", page.width - (if (figure.isPreview) page.dp(Figures.INSET) else 0f) - words.measureText("($tag)"), baseline, words)
            }
            is Figure.Sight.Diagram -> sight.drawing.image(page.look.isDark)?.let { canvas.drawBitmap(it, null, box, PHOTO) }
            Figure.Sight.Waiting -> {
                fill.color = page.color(Use.Sunk)
                canvas.drawRoundRect(box, radius, radius, fill)
            }
        }
    }

    /** 放不下的表格，每一格自己折行。 */
    private fun cells(canvas: Canvas, place: Place) {
        for (cell in place.look.cells) {
            val laid = Tables.cell(cell, page) ?: continue
            canvas.withTranslation(place.look.indent + cell.left, place.top + round(size * 0.35f)) { laid.draw(this) }
        }
    }

    /** 账号密码不显示，长短也看不出来。光标进去才看得到。 */
    private fun mask(canvas: Canvas, place: Place) {
        fill.color = page.color(Use.Ink3)
        val middle = place.baseline - PageStyle.middle(page.codeSize)
        for (at in 0 until 8) canvas.drawCircle(place.look.indent + size * 0.13f + size * 0.55f * at, middle, size * 0.13f, fill)
    }

    private fun callout(canvas: Canvas, place: Place, callout: Callout) {
        val side = size * 1.15f
        val middle = place.baseline - PageStyle.middle(size)
        fill.color = page.color(callout.ink)
        canvas.drawPath(shape(callout.glyph, place.look.edge + size * 0.5f - side / 2, middle - side / 2, side), fill)
        // 没有自己写标题的，补上这一类的名字。
        if (!place.look.isFolded) return
        write(page.ui(600), round(size * 0.95f), callout.ink)
        canvas.drawText(callout.name, place.look.indent, place.baseline, words)
    }

    private fun shape(glyph: Glyph, x: Float, y: Float, side: Float): Path {
        path.set(SHAPES.getOrPut(glyph) { PathParser.createPathFromPathData(glyph.shape) })
        path.transform(Matrix().apply { setTranslate(0f, 960f); postScale(side / 960, side / 960); postTranslate(x, y) })
        return path
    }

    private fun write(face: Typeface, size: Float, use: Use) {
        words.typeface = face
        words.textSize = size
        words.color = page.color(use)
    }

    private fun stroke(use: Use, width: Float) {
        pen.color = page.color(use)
        pen.strokeWidth = page.dp(width)
        pen.strokeCap = Paint.Cap.ROUND
        pen.strokeJoin = Paint.Join.ROUND
    }

    // endregion

    /** 任务方框在哪里。画的时候和点的时候用同一个。 */
    fun box(look: LineLook, baseline: Float): RectF {
        val side = round(size * 1.02f)
        val left = look.indent - size * 0.5f - side
        val top = round(baseline - PageStyle.middle(size) - side / 2)
        return RectF(left, top, left + side, top + side)
    }

    private fun box(look: LineLook, picture: LineLook.Picture, top: Float) = RectF(look.indent, top, look.indent + picture.width, top + picture.height)

    private fun box(look: LineLook, figure: Figure, top: Float, bottom: Float): RectF {
        val inset = if (figure.isPreview) page.dp(Figures.INSET) else 0f
        val (start, end) = look.edge + inset to page.width - inset
        val pad = if (figure.isPreview) (if (look.isLast) page.pad(look) else 0f) else if (look.isFirst) page.pad(look) else 0f
        val room = if (figure.isPreview) look.below else look.above
        val y = (if (figure.isPreview) bottom - pad - room else top + pad) + max(0f, (room - figure.height) / 2)
        val x = round((start + max(0f, end - start - figure.width) / 2))
        return RectF(x, y, x + figure.width, y + figure.height)
    }

    /** 这一段上画着的图、公式、图表在哪里，段从 `top` 到 `bottom`。没有就是空的。 */
    fun box(look: LineLook, top: Float, bottom: Float): RectF? =
        look.picture?.takeIf { it.height > 0 }?.let { box(look, it, top) } ?: look.figure?.let { box(look, it, top, bottom) }

    private companion object {
        /** 画到纸边外面多远。 */
        const val SPILL = 4000f
        val PHOTO = Paint(Paint.FILTER_BITMAP_FLAG)
        val SHAPES = HashMap<Glyph, Path>()
    }
}
