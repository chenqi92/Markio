package com.welape.markio.editor

import android.text.Spanned
import com.welape.markio.Bench
import com.welape.markio.OnScreen
import com.welape.markio.text.Draft
import com.welape.markio.text.TextKey
import kotlin.random.Random
import kotlin.test.assertEquals
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner

/** 一点一点涂出来的，要和从头涂一遍的一样。 */
@RunWith(RobolectricTestRunner::class)
class PaintTest : OnScreen() {
    private val pieces = listOf(
        "\n", "\n\n", "# ", "- ", "1. ", "- [ ] ", "> ", "> [!tip]\n", "```\n", "**", "`", "==", "[[甲]]", "| a | b |\n", "| - | - |\n", "| 很长很长很长很长很长的一格 | 很长很长很长很长很长的一格 | 很长很长很长的 |\n",
        "---\n", "中文 ab", "字", " ", "x", "![](图.png)\n",
    )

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
                assertEquals(bench.editor.draft.text, bench.text, "$seed/$step 文字")
                val page = bench.editor.page
                val select = bench.page.selection
                val fresh = Styler(page) { bench.editor.pictures.picture(it, page.width) }.lay(Draft(bench.text).paint(0, select).lines, bench.text, select)
                assertEquals(dump(fresh), dump(bench.page.editableText), "$seed/$step\n${bench.text}")
            }
        }
    }

    private fun dump(text: Spanned) = text.getSpans(0, text.length, Own::class.java).map {
        val what = when (it) {
            is Row -> it.look.copy(cells = it.look.cells.map { cell -> cell.copy(words = cell.words.toString()) }).toString()
            is Folded -> "收${it.width}"
            is Wash -> "底${it.use}"
            else -> it.javaClass.simpleName
        }
        "${text.getSpanStart(it)}-${text.getSpanEnd(it)} $what"
    }.sorted().joinToString("\n")
}
