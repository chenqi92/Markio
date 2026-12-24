package com.welape.markio.math

import java.security.MessageDigest
import kotlin.math.abs
import kotlin.test.Test
import kotlin.test.assertContentEquals
import kotlin.test.assertEquals
import kotlin.test.assertNotNull
import kotlin.test.assertTrue

class MathLayoutTest {
    private fun laid(source: String, isDisplay: Boolean = true) = MathLayout(SIZE) { text, _, size -> text.length * size }.picture(Formula.of(source)!!, isDisplay)

    /** 左、上、右、下。 */
    private fun around(shape: Outline): FloatArray {
        val out = floatArrayOf(Float.MAX_VALUE, Float.MAX_VALUE, -Float.MAX_VALUE, -Float.MAX_VALUE)
        var at = 0
        for (step in shape.steps) {
            if (step == Outline.QUAD) at += 2
            if (step == Outline.CLOSE) continue
            val (x, y) = shape.dots[at] to shape.dots[at + 1]
            at += 2
            out[0] = minOf(out[0], x); out[1] = minOf(out[1], y); out[2] = maxOf(out[2], x); out[3] = maxOf(out[3], y)
        }
        return out
    }

    /** 换了压法的那一份，要是从现在这个字体来的。对不上就跑一遍 `unpack-math.mjs`。 */
    @Test fun `字体没有过时`() {
        val own = MathFont::class.java.getResourceAsStream("/markio/markio-math.font")!!.readBytes()
        assertContentEquals(MessageDigest.getInstance("SHA-256").digest(MathFont.web()), own.copyOf(Woff.ORIGIN))
    }

    @Test fun `字体解得开`() {
        val font = MathFont.own
        assertEquals(1000.0, font.em)
        // 常用的字都有形状，量出来的边框和形状对得上。
        for (letter in listOf("x", "2", "∑", "√", "𝑥", "∞", "(", "ℝ")) {
            val glyph = assertNotNull(font.glyph(letter.codePointAt(0)), letter)
            val box = font.box(glyph)
            val (left, _, right, high) = around(font.shape(glyph)).toList()
            assertTrue(left in box.left - 1f..box.right.toFloat() && right <= box.right + 1f && high in box.top - 60f..box.top + 1f, letter)
            assertTrue(font.advance(glyph) > 0 && box.right > box.left && box.top > box.bottom, letter)
        }
        // 分数线在小写字母腰上那么高，细细一条。
        assertTrue(font[MathFont.Constant.AXIS] in 200.0..300.0)
        assertTrue(font[MathFont.Constant.RULE] in 40.0..90.0)
        assertTrue(font.scriptScale in 0.6..0.8)
        assertTrue(font.parts(font.glyph('('.code)!!, isTall = true).isNotEmpty())
    }

    @Test fun `常见的都排得出来，不出自己的框`() {
        for (source in FormulaTest.SAMPLES) for (isDisplay in listOf(true, false)) {
            val picture = laid(source, isDisplay)
            assertTrue(picture.width > 0 && picture.height > 0, source)
            val (left, top, right, bottom) = around(picture.shape).toList()
            assertTrue(left > -SIZE * 0.5 && right < picture.width + SIZE * 0.5 && top > -picture.ascent - 1 && bottom < picture.descent + 1, "$source: $left $top $right $bottom，框是 ${picture.width} ${picture.ascent} ${picture.descent}")
            for (words in picture.words) assertTrue(words.x in 0f..picture.width, source)
        }
    }

    @Test fun `上下标分数根号各在各的位置`() {
        val plain = laid("x")
        val power = laid("x^2")
        assertTrue(power.ascent > plain.ascent + 2 && power.width > plain.width && power.descent == plain.descent)
        assertTrue(laid("x_2").descent > plain.descent + 2)
        // 单独一行的分数比夹在字里的高。
        assertTrue(laid("\\frac{a}{b}").height > laid("\\frac{a}{b}", isDisplay = false).height * 1.15)
        // 单独一行的求和，上下限写在正上正下；夹在字里的写在旁边。
        assertTrue(laid("\\sum_{i=1}^{n}").height > laid("\\sum_{i=1}^{n}", isDisplay = false).height * 1.5)
        assertTrue(laid("\\sqrt{x}").width > plain.width * 1.5)
        // 帽子都画得出来，盖在字上面；宽的跟着内容变宽。
        for (hat in listOf("hat", "check", "breve", "acute", "grave", "tilde", "bar", "vec", "dot", "ddot", "mathring")) {
            val worn = laid("\\$hat{x}")
            assertTrue(worn.ascent > plain.ascent + 1 && worn.shape.steps.size > plain.shape.steps.size && worn.width == plain.width, hat)
        }
        assertTrue(laid("\\widehat{abc}").shape.steps.size > laid("abc").shape.steps.size)
        // 括号跟着里面长高。
        assertTrue(laid("\\left( \\frac{\\frac{a}{b}}{\\frac{c}{d}} \\right)").height > laid("(a)").height * 2.5)
        // 减号两边空开，负号不空。
        assertTrue(laid("a-b").width > laid("a").width + laid("-b").width + 2)
        // 站住的地方留着，字不画。
        val ghost = laid("\\phantom{x}")
        assertTrue(abs(plain.width - ghost.width) < 0.001)
        assertTrue(ghost.shape.steps.isEmpty())
        assertEquals("室", laid("T_{\\text{室}}").words.single().text)
    }

    @Test fun `再高的括号也拼得出来`() {
        val tall = laid("\\begin{pmatrix} ${List(30) { "a & b" }.joinToString(" \\\\ ")} \\end{pmatrix}")
        val (_, top, _, bottom) = around(tall.shape).toList()
        assertTrue(tall.height > SIZE * 30)
        assertTrue(bottom - top > tall.height * 0.88)
    }

    /** 打字的时候一个字排一遍，要感觉不到。 */
    @Test fun `排一个公式很快`() {
        repeat(3) { for (source in FormulaTest.SAMPLES) laid(source) }
        val from = System.nanoTime()
        repeat(5) { for (source in FormulaTest.SAMPLES) laid(source) }
        val each = (System.nanoTime() - from) / 1e6 / (5 * FormulaTest.SAMPLES.size)
        assertTrue(each < 5, "一个 %.2f 毫秒".format(each))
    }

    private companion object {
        const val SIZE = 20.0
    }
}
