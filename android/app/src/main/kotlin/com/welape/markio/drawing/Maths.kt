package com.welape.markio.drawing

import android.graphics.Canvas
import android.graphics.Paint
import android.graphics.Path
import android.graphics.Typeface
import android.text.TextPaint
import androidx.core.graphics.withTranslation
import com.welape.markio.design.Voice
import com.welape.markio.design.Skin
import com.welape.markio.design.face
import com.welape.markio.editor.weight
import com.welape.markio.math.Formula
import com.welape.markio.math.MathLayout
import com.welape.markio.math.MathPicture
import com.welape.markio.math.MathVoice
import com.welape.markio.math.Outline

/** 排过的公式记着，翻页、打字的时候不重排。只在主线程上用。 */
object Maths {
    private data class Key(val source: String, val size: Float, val isDisplay: Boolean, val skin: String)

    private val done = HashMap<Key, MathDrawing>()
    private val layouts = HashMap<Pair<Float, String>, MathLayout>()

    /** 认不出来的公式就是空的。 */
    fun of(source: String, size: Float, isDisplay: Boolean, skin: Skin): MathDrawing? {
        val key = Key(source, size, isDisplay, skin.id)
        done[key]?.let { return it }
        val formula = Formula.of(source) ?: return null
        // 边打字边排，旧的样子用不上了。
        if (done.size >= 600) done.clear()
        if (layouts.size > 40) layouts.clear()
        val words = TextPaint(Paint.ANTI_ALIAS_FLAG)
        val layout = layouts.getOrPut(size to skin.id) { MathLayout(size.toDouble()) { text, voice, own -> words.dress(skin, voice, own).measureText(text) } }
        return MathDrawing(layout.picture(formula, isDisplay), formula.tag, skin).also { done[key] = it }
    }

    /** 夹在公式里的几个字，用正文的字体。 */
    internal fun Paint.dress(skin: Skin, voice: MathVoice, size: Float) = apply {
        typeface = when (voice) {
            MathVoice.MONO -> skin.face(Voice.Mono)
            MathVoice.SANS -> Typeface.SANS_SERIF
            MathVoice.BOLD -> skin.face(Voice.Text).weight(650)
            else -> skin.face(Voice.Text).weight(400)
        }
        textSize = size
        textSkewX = if (voice == MathVoice.ITALIC) -0.2f else 0f
    }
}

/** 排好的一个公式，拿来就能画。长度是像素。 */
class MathDrawing(private val picture: MathPicture, /** 写在最右边的编号。 */ val tag: String?, private val skin: Skin) {
    val width get() = picture.width
    val ascent get() = picture.ascent
    val descent get() = picture.descent
    val height get() = picture.height

    private val shape by lazy {
        Path().apply {
            val dots = picture.shape.dots
            var at = 0
            for (step in picture.shape.steps) when (step) {
                Outline.MOVE -> { moveTo(dots[at], dots[at + 1]); at += 2 }
                Outline.LINE -> { lineTo(dots[at], dots[at + 1]); at += 2 }
                Outline.QUAD -> { quadTo(dots[at], dots[at + 1], dots[at + 2], dots[at + 3]); at += 4 }
                else -> close()
            }
        }
    }

    /** `x` 是左边，`y` 是基线。 */
    fun draw(canvas: Canvas, x: Float, y: Float, scale: Float, color: Int) = canvas.withTranslation(x, y) {
        scale(scale, scale)
        val ink = Paint(Paint.ANTI_ALIAS_FLAG)
        ink.color = color
        drawPath(shape, ink)
        for (words in picture.words) with(Maths) { drawText(words.text, words.x, words.y, ink.dress(skin, words.voice, words.size)) }
    }
}
