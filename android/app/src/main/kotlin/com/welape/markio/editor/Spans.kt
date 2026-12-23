package com.welape.markio.editor

import android.graphics.Canvas
import android.graphics.Paint
import android.graphics.Typeface
import android.os.Build
import android.text.Layout
import android.text.Spanned
import android.text.TextPaint
import android.text.style.CharacterStyle
import android.text.style.LeadingMarginSpan
import android.text.style.LineHeightSpan
import android.text.style.MetricAffectingSpan
import android.text.style.ReplacementSpan
import android.text.style.UpdateAppearance
import android.text.style.UpdateLayout
import com.welape.markio.design.Use
import kotlin.math.roundToInt

/** 我们挂在文字上的样子。换样子的时候只动这些，输入法和拼写检查挂的不碰。 */
interface Own

/** 整行的字体、大小、颜色、字距。 */
class Ground(val face: Typeface, val size: Float, val color: Int, private val tracking: Float, private val isTabular: Boolean) : MetricAffectingSpan(), Own {
    override fun updateDrawState(paint: TextPaint) {
        updateMeasureState(paint)
        paint.color = color
    }

    override fun updateMeasureState(paint: TextPaint) {
        paint.typeface = face
        paint.textSize = size
        paint.letterSpacing = tracking / size
        if (isTabular) paint.fontFeatureSettings = "tnum"
    }
}

/** 粗体、代码这些换字体的。里面可能套着别的样子，只换说到的那一样。 */
class Face(private val face: Typeface? = null, private val size: Float? = null, private val weight: Int = 0, private val isLeaning: Boolean = false) :
    MetricAffectingSpan(), Own {
    override fun updateDrawState(paint: TextPaint) = updateMeasureState(paint)

    override fun updateMeasureState(paint: TextPaint) {
        val base = face ?: paint.typeface ?: Typeface.DEFAULT
        paint.typeface = if (weight > 0) base.weight(weight) else base
        if (isLeaning) paint.textSkewX = -0.2f
        if (size != null) {
            paint.textSize = size
            paint.letterSpacing = 0f
        }
    }
}

/** 中文和西文、数字挨着的地方空开一点。只是看起来，原文里不加空格。 */
class Air(private val width: Float) : MetricAffectingSpan(), Own {
    override fun updateDrawState(paint: TextPaint) = updateMeasureState(paint)

    override fun updateMeasureState(paint: TextPaint) {
        paint.letterSpacing += width / paint.textSize
    }
}

/** 换颜色，也许还有删除线、下划线。 */
class Ink(private val color: Int, private val isStruck: Boolean = false, private val line: Int? = null) : CharacterStyle(), UpdateAppearance, Own {
    override fun updateDrawState(paint: TextPaint) {
        paint.color = color
        if (isStruck) paint.isStrikeThruText = true
        if (line == null) return
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
            paint.underlineColor = line
            paint.underlineThickness = paint.density.coerceAtLeast(1f)
        } else {
            paint.isUnderlineText = true
        }
    }
}

/** 收起来的标记：不画，只占 `width` 这么宽。表格靠它把下一格推到该在的地方。 */
class Folded(width: Float = 0f) : ReplacementSpan(), Own {
    val width = width.roundToInt()
    override fun getSize(paint: Paint, text: CharSequence, start: Int, end: Int, metrics: Paint.FontMetricsInt?) = width
    override fun draw(canvas: Canvas, text: CharSequence, start: Int, end: Int, x: Float, top: Int, y: Int, bottom: Int, paint: Paint) = Unit
}

/** 字底下垫的颜色：荧光、行内代码。 */
class Wash(val use: Use, val size: Float) : Own

/** 中文的强调点在字下面，不把字弄斜。 */
class Dots(val size: Float, val color: Int) : Own

/** 点了去哪里。 */
class Leads(val goal: Goal) : Own

/** 一行有多高、从哪里开始。字以外的东西由 [LineArt] 照着 `look` 画。 */
class Row(val look: LineLook, private val pad: Float) : LineHeightSpan, LeadingMarginSpan, UpdateLayout, Own {
    /** 上下多出来的地方：段前段后，加上一片底色的内边距。 */
    val above get() = look.above + if (look.isFirst) pad else 0f
    val below get() = look.below + if (look.isLast) pad else 0f

    override fun chooseHeight(text: CharSequence, start: Int, end: Int, from: Int, top: Int, metrics: Paint.FontMetricsInt) {
        val spanned = text as? Spanned ?: return
        val isTop = start <= spanned.getSpanStart(this)
        val isEnd = end >= spanned.getSpanEnd(this)
        metrics.ascent = -(look.baseline + if (isTop) above else 0f).roundToInt()
        metrics.descent = (look.height - look.baseline + if (isEnd) below else 0f).roundToInt()
        metrics.top = metrics.ascent
        metrics.bottom = metrics.descent
        metrics.leading = 0
    }

    override fun getLeadingMargin(first: Boolean) = look.indent.roundToInt()

    override fun drawLeadingMargin(
        canvas: Canvas, paint: Paint, x: Int, dir: Int, top: Int, baseline: Int, bottom: Int,
        text: CharSequence, start: Int, end: Int, first: Boolean, layout: Layout,
    ) = Unit
}
