package com.welape.markio.math

import kotlin.math.hypot
import kotlin.math.max

/** 夹在公式里的几个字，用正文的字体。`x` 从公式的左边算起，`y` 是基线，往下是正的，从公式自己的基线算起。 */
class MathWords(val text: String, val voice: MathVoice, val size: Float, val x: Float, val y: Float)

/** 排好的一个公式：一整条路径，加上夹着的几个字。横着从左边算起，竖着从基线算起、往下是正的。 */
class MathPicture(val width: Float, val ascent: Float, val descent: Float, val shape: Outline, val words: List<MathWords>) {
    val height get() = ascent + descent
}

/** 排好的一块：多宽，基线上下各多高，里面有什么。位置从基线左端算起，往上是正的。 */
internal class MathBox(var width: Double = 0.0, var ascent: Double = 0.0, var descent: Double = 0.0) {
    private class Ink(val x: Double, val y: Double, val shape: Outline?, val scale: Double, val text: String = "", val voice: MathVoice = MathVoice.PLAIN)
    private val inks = ArrayList<Ink>(1)

    /** 斜体字右上角探出去多少，上标要让开。 */
    var italic = 0.0

    /** 帽子对着哪里。 */
    var peak: Double? = null

    /** 只有一个字，上下标贴着它放；是哪一个字。 */
    var glyph: Int? = null
    val height get() = ascent + descent

    fun add(box: MathBox, x: Double, y: Double = 0.0) {
        for (ink in box.inks) inks += Ink(ink.x + x, ink.y + y, ink.shape, ink.scale, ink.text, ink.voice)
        reach(box.ascent + y, box.descent - y)
    }

    /** 至少有这么高、这么深。 */
    fun reach(up: Double, down: Double) {
        ascent = max(ascent, up)
        descent = max(descent, down)
    }

    fun draw(shape: Outline, scale: Double, x: Double = 0.0, y: Double = 0.0) { inks += Ink(x, y, shape, scale) }
    fun say(text: String, voice: MathVoice, size: Double) { inks += Ink(0.0, 0.0, null, size, text, voice) }

    /** 一条横线，左下角在这里。 */
    fun rule(x: Double, y: Double, width: Double, height: Double) {
        draw(loop(0.0, 0.0, 0.0, height, width, height, width, 0.0), 1.0, x, y)
        reach(y + height, -y)
    }

    /** 绕着这一块画个框。 */
    fun frame(thick: Double) {
        val (low, high) = -descent to ascent
        draw(loop(0.0, low, 0.0, high, width, high, width, low), 1.0)
        // 里面那一圈反着转，中间才是空的。
        draw(loop(thick, low + thick, width - thick, low + thick, width - thick, high - thick, thick, high - thick), 1.0)
    }

    /** 一顶尖帽子，左下角在这里。 */
    fun peaked(x: Double, y: Double, width: Double, height: Double, thick: Double) =
        draw(loop(0.0, 0.0, width / 2, height, width, 0.0, width - thick * 1.1, 0.0, width / 2, height - thick, thick * 1.1, 0.0), 1.0, x, y)

    /** 从左下角到右上角划一道。 */
    fun cross(thick: Double) {
        val length = max(1e-6, hypot(width, height))
        val (x, y) = height / length * thick / 2 to width / length * thick / 2
        draw(loop(-x, -descent + y, width - x, ascent + y, width + x, ascent - y, x, -descent - y), 1.0)
    }

    fun clear() = inks.clear()

    fun picture(): MathPicture {
        val shape = Outline.Maker()
        val words = ArrayList<MathWords>()
        for (ink in inks) {
            if (ink.shape == null) words += MathWords(ink.text, ink.voice, ink.scale.toFloat(), ink.x.toFloat(), -ink.y.toFloat())
            else shape.add(ink.shape, { ink.x + it * ink.scale }, { -(ink.y + it * ink.scale) })
        }
        return MathPicture(width.toFloat(), ascent.toFloat(), descent.toFloat(), shape.make(), words)
    }

    companion object {
        /** 从左到右接起来。 */
        fun row(boxes: List<MathBox>): MathBox {
            boxes.singleOrNull()?.let { return it }
            val whole = MathBox()
            for (box in boxes) {
                whole.add(box, whole.width)
                whole.width += box.width
            }
            return whole
        }

        /** 和字体里的字转的方向一样，叠在一起才不会挖出洞来。 */
        private fun loop(vararg dots: Double) = Outline.Maker().apply {
            move(dots[0], dots[1])
            for (at in 2 until dots.size step 2) line(dots[at], dots[at + 1])
            close()
        }.make()
    }
}
