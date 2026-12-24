package com.welape.markio.code

import android.view.KeyEvent
import com.welape.markio.OnScreen
import com.welape.markio.text.LineTool
import kotlin.test.assertEquals
import kotlin.test.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner

/** 行书签：加、去掉，来回跳，字改了、行挪了都跟着。 */
@RunWith(RobolectricTestRunner::class)
class FlagTest : OnScreen() {
    private val text = (1..30).joinToString("") { "第 $it 行\n" }
    private val CodeBench.flags get() = editor.flagStarts.map { editor.draft.lines.line(it) + 1 }
    private val CodeBench.line get() = editor.draft.lines.line(view.select.start) + 1
    private fun CodeBench.go(line: Int) = focus(editor.draft.lines.start(line - 1))

    @Test fun jumpsBetweenAndWrapsAround() {
        val bench = CodeBench(text)
        for (line in listOf(3, 12, 25)) { bench.go(line); bench.editor.toggleFlag() }
        assertEquals(listOf(3, 12, 25), bench.flags)
        bench.go(12)
        bench.editor.goFlag(false); assertEquals(25, bench.line)
        bench.editor.goFlag(false); assertEquals(3, bench.line)
        bench.editor.goFlag(true); assertEquals(25, bench.line)
        bench.go(12); bench.editor.toggleFlag()
        assertEquals(listOf(3, 25), bench.flags)
        bench.go(1); bench.shoot("书签")
    }

    @Test fun followsEdits() {
        val bench = CodeBench(text)
        for (line in listOf(3, 5)) bench.editor.toggleFlag(line - 1)
        // 上面多一行、少一行。
        bench.go(1); bench.type("新\n")
        assertEquals(listOf(4, 6), bench.flags)
        bench.press(KeyEvent.KEYCODE_Z, KeyEvent.META_CTRL_ON); bench.press(KeyEvent.KEYCODE_Z, KeyEvent.META_CTRL_ON)
        assertEquals(listOf(3, 5), bench.flags)
        // 在带书签的行首回车，它往下让；行里写字，还是它。
        bench.go(3); bench.type("\n")
        assertEquals(listOf(4, 6), bench.flags)
        bench.go(4); bench.type("改")
        assertEquals("改第 3 行", bench.text.lines()[3]); assertEquals(listOf(4, 6), bench.flags)
        // 整行挪走跟着走，整行删掉就没了。
        bench.go(6); bench.editor.run(LineTool.MOVE_DOWN); bench.idle()
        assertEquals("第 5 行", bench.text.lines()[6]); assertEquals(listOf(4, 7), bench.flags)
        bench.go(4); bench.editor.run(LineTool.DELETE); bench.idle()
        assertEquals(listOf(6), bench.flags)
        // 整篇排序，那一行到哪里书签就到哪里。
        bench.editor.run(LineTool.REVERSE); bench.idle()
        assertEquals("第 5 行", bench.text.lines()[bench.flags.single() - 1])
    }

    @Test fun dropsOrKeepsFlaggedLines() {
        val bench = CodeBench(text)
        for (line in listOf(2, 4)) bench.editor.toggleFlag(line - 1)
        bench.editor.runOnFlags(LineTool.DELETE); bench.idle()
        assertEquals("第 1 行\n第 3 行\n第 5 行\n", bench.text.take(18))
        assertEquals(emptyList(), bench.flags)
        bench.editor.undo()
        assertEquals(text, bench.text)
        for (line in listOf(2, 4)) bench.editor.toggleFlag(line - 1)
        bench.editor.runOnFlags(LineTool.KEEP); bench.idle()
        assertEquals("第 2 行\n第 4 行\n", bench.text)
    }

    @Test fun holdingTheNumberAddsOne() {
        val bench = CodeBench(text)
        val third = bench.box(bench.editor.draft.lines.start(2))
        bench.drag(20f to third.centerY(), 20f to third.centerY(), hold = 700)
        assertEquals(listOf(3), bench.flags)
        assertTrue(bench.editor.hasFlags)
        bench.drag(20f to third.centerY(), 20f to third.centerY(), hold = 700)
        assertEquals(emptyList(), bench.flags)
    }
}
