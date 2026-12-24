package com.welape.markio.editor

import android.graphics.Typeface
import android.text.Spanned
import android.text.TextPaint
import com.welape.markio.Bench
import com.welape.markio.OnScreen
import com.welape.markio.design.Use
import com.welape.markio.text.Draft
import com.welape.markio.text.Span
import com.welape.markio.text.TextKey
import java.lang.reflect.Modifier
import kotlin.random.Random
import kotlin.test.assertEquals
import kotlin.test.assertTrue
import kotlin.test.fail
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner

/** 只重涂变了的几行，结果要和整篇从头排的一样。 */
@RunWith(RobolectricTestRunner::class)
class PaintTest : OnScreen() {
    private val pieces = listOf(
        "\n", "\n\n", "# ", "- ", "1. ", "- [ ] ", "> ", "> [!tip]\n", "```\n", "**", "`", "==", "[[甲]]", "| a | b |\n", "| - | - |\n", "| 很长很长很长很长很长的一格 | 很长很长很长很长很长的一格 | 很长很长很长的 |\n",
        "---\n", "中文 ab", "字", " ", "x", "![](图.png)\n", "\$x^2$", "$", "$$\n", "\\frac{a}{b}", "```mermaid\n",
    )

    private val long = "一个很长很长放不下的格子还要更长"

    /** 每个样子挂在哪里、是什么，写成字好比。 */
    private fun dump(text: Spanned) = text.getSpans(0, text.length, Own::class.java).map { span ->
        val fields = span.javaClass.declaredFields.filter { !Modifier.isStatic(it.modifiers) }.joinToString { field ->
            field.isAccessible = true
            when (val value = field.get(span)) {
                is Typeface -> "${value.weight}"
                is LineLook -> "${value.copy(cells = value.cells.map { it.copy(words = it.words.toString()) })}"
                else -> "$value"
            }
        }
        "${text.getSpanStart(span)}..${text.getSpanEnd(span)} ${span.javaClass.simpleName}($fields)"
    }.sorted()

    private fun Bench.check(what: String) {
        val now = page.editableText
        assertEquals(editor.draft.text, "$now")
        val select = Span(page.selectionStart, page.selectionEnd)
        val styler = Styler(editor.page) { editor.pictures.picture(it, editor.page.width) }
        val fresh = dump(styler.lay(Draft("$now").paint(0, select).lines, "$now", select))
        val mine = dump(now)
        if (fresh != mine) fail("$what，光标在 $select：\n$now\n少了：\n${(fresh - mine.toSet()).joinToString("\n")}\n多了：\n${(mine - fresh.toSet()).joinToString("\n")}")
    }

    private fun Bench.put(from: Int, to: Int, words: String) {
        page.setSelection(from)
        page.editableText.replace(from, to, words)
        page.setSelection(from + words.length)
        idle()
    }

    /** 代码照语言分色，用的是主题里那几种颜色。 */
    @Test fun codeTakesItsInks() {
        val bench = Bench("```js\nconst 茶 = 'x' // 注\n```\n")
        val paint = TextPaint()
        fun color(words: String): Int {
            val at = bench.text.indexOf(words)
            paint.color = 0
            bench.page.editableText.getSpans(at, at + 1, Ink::class.java).forEach { it.updateDrawState(paint) }
            return paint.color
        }
        assertEquals(listOf(Use.K1, Use.K2, Use.K5).map(bench.look::argb), listOf("const", "'x'", "// 注").map(::color))
        assertEquals(0, color("茶"))
    }

    @Test fun narrowerTableComesBack() {
        val bench = Bench("| 甲 | 乙 |\n| --- | --- |\n| 短 | 短 |\n| $long$long | 短 |\n\n完")
        bench.focus()
        assertTrue(bench.page.editableText.look(0)!!.isWrapped)
        val from = bench.text.indexOf(long)
        bench.put(from, from + long.length * 2, "短")
        bench.focus()
        bench.check("改窄了")
        assertEquals(false, bench.page.editableText.look(0)!!.isWrapped)
    }

    @Test fun restOfTheTableLinesUpWhenARowGoes() {
        val bench = Bench("| 甲 | 乙 |\n| --- | --- |\n| 短 | 短 |\n| 长一些的字 | 短 |\n\n完")
        bench.focus()
        val from = bench.text.indexOf("| 长")
        bench.put(from, bench.text.indexOf("\n\n完") + 1, "")
        bench.focus()
        bench.check("删了一行")
        bench.put(bench.text.indexOf("| 短 | 短"), bench.text.indexOf("| 短 | 短"), "\n")
        bench.check("断开了")
    }

    /** 一大段一大段地改，整行地删和插。 */
    private fun shake(seed: Int) {
        val start = "# 标题\n\n一段**粗**字和`代码`。\n\n- [ ] 一\n- 二\n  1. 三\n\n> 引用\n> [!tip] 提示\n\n| 甲 | 乙 |\n| --- | --- |\n| 1 | 2 |\n| $long$long | 2 |\n\n```js\nlet a\n```\n"
        val bits = listOf("\n", "\n\n", "**", "`", "- ", "> ", "# ", "|", "字", "ab", " ", "```\n", "[[", "]]", "| 三 |\n", long, "| $long | 四 |\n")
        val bench = Bench(start)
        bench.focus()
        val dice = Random(seed)
        repeat(100) { turn ->
            val text = bench.text
            val lines = text.indices.filter { it == 0 || text[it - 1] == '\n' }
            when (dice.nextInt(8)) {
                0 -> bench.editor.undo()
                // 整行删掉。
                1 -> lines.random(dice).let { bench.put(it, text.indexOf('\n', it).let { end -> if (end < 0) text.length else end + 1 }, "") }
                // 整行插进来。
                2 -> lines.random(dice).let { bench.put(it, it, listOf("| $long | 四 |\n", "| 三 | 四 |\n", "| 三 |\n", "> 五\n").random(dice)) }
                else -> dice.nextInt(text.length + 1).let { from -> bench.put(from, if (dice.nextInt(3) == 0) minOf(text.length, from + dice.nextInt(20)) else from, bits.random(dice)) }
            }
            bench.idle()
            bench.check("$seed 第 $turn 次")
            if (dice.nextInt(3) == 0) { bench.page.setSelection(dice.nextInt(bench.text.length + 1)); bench.idle(); bench.check("$seed 第 $turn 次以后") }
        }
    }

    @Test fun anyEdits1() = shake(1)
    @Test fun anyEdits2() = shake(2)
    @Test fun anyEdits6() = shake(6)

    /** 照输入法和按键的路走。 */
    @Test fun randomEditsMatchAFreshPaint() {
        for (seed in 1..12) {
            val dice = Random(seed)
            val bench = Bench(List(12) { pieces.random(dice) }.joinToString(""), if (seed % 3 == 0) "manuscript" else "native")
            bench.focus(0)
            repeat(40) { step ->
                val length = bench.page.length()
                val at = dice.nextInt(length + 1)
                when (dice.nextInt(8)) {
                    0 -> { bench.page.setSelection(at); bench.erase() }
                    1 -> bench.page.editableText.delete(at, minOf(length, at + dice.nextInt(12)))
                    2 -> bench.editor.undo()
                    3 -> { bench.page.setSelection(at); bench.type("\n") }
                    4 -> { bench.page.setSelection(at, minOf(length, at + 3)); bench.editor.press(listOf(TextKey.Strong, TextKey.Dots, TextKey.Quote, TextKey.Heading(1)).random(dice)) }
                    else -> { bench.page.setSelection(at); bench.commit(pieces.random(dice)) }
                }
                bench.check("$seed 第 $step 次")
            }
        }
    }
}
