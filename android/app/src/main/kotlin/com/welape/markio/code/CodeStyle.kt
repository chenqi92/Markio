package com.welape.markio.code

import android.graphics.Paint
import android.graphics.Typeface
import android.text.TextPaint
import com.welape.markio.design.Look
import com.welape.markio.design.Use
import com.welape.markio.design.Voice
import com.welape.markio.design.face
import kotlin.math.ceil
import kotlin.math.round

/** 源码那一面的版面：等宽的字，每一行一样高。长度都是像素。 */
class CodeStyle(val look: Look, val density: Float, val scale: Float, /** 太长的行折下来，还是一直往右。 */ val isWrapped: Boolean, /** 空格和制表符也画出来。 */ val showsBlanks: Boolean) {
    val size = round(look.skin.type.size * 0.82f * scale * density)
    val lineHeight = round(size * 1.65f).toInt()
    val face: Typeface = look.skin.face(Voice.Mono)
    val paint = TextPaint(Paint.ANTI_ALIAS_FLAG or Paint.SUBPIXEL_TEXT_FLAG).apply { typeface = face; textSize = size; color = color(Use.Ink) }

    /** 一个西文字多宽。 */
    val cell = paint.measureText("0")
    private val metrics = paint.fontMetricsInt

    /** 系统排出来一行多高，和字要往下挪多少才在一行的正中。 */
    val natural = metrics.descent - metrics.ascent
    val drop = (lineHeight - natural) / 2f

    /** 字的脚站在一行的多高。 */
    val base = drop - metrics.ascent

    fun dp(value: Float) = value * density
    fun color(use: Use) = look.argb(use)

    /** 行号要多宽。至少留两位，免得写到第十行跳一下。 */
    fun gutter(lines: Int) = ceil(dp(EDGE) + cell * NUMBER * maxOf(2, "$lines".length) + dp(ARROW)).toInt()

    override fun equals(other: Any?) = other is CodeStyle && look == other.look && density == other.density && scale == other.scale && isWrapped == other.isWrapped && showsBlanks == other.showsBlanks
    override fun hashCode() = look.hashCode() * 31 + scale.hashCode()

    companion object {
        const val TAB = 4

        /** 行号比正文小一点。 */
        const val NUMBER = 0.86f

        /** 最左边空着多宽，书签画在这里。 */
        const val EDGE = 8f

        /** 折叠的小三角占多宽。 */
        const val ARROW = 20f
    }
}
