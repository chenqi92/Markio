package com.welape.markio.code

import android.view.KeyEvent
import android.view.inputmethod.EditorInfo
import android.view.inputmethod.ExtractedTextRequest
import com.welape.markio.OnScreen
import com.welape.markio.editor.place
import com.welape.markio.text.LineTool
import com.welape.markio.text.Span
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner

/** 源码那一面：打字、拼音、光标、折叠、行号，都照真的输入法和手指走一遍。 */
@RunWith(RobolectricTestRunner::class)
class CodeTest : OnScreen() {
    private val code = "fun main() {\n    val tea = 80\n    if (tea > 60) {\n        brew()\n    }\n}\n"

    @Test fun typingGoesIntoTheDraftAndIsSaved() {
        val bench = CodeBench("一\n二\n")
        bench.focus(1)
        bench.type("、")
        bench.erase()
        bench.type("茶")
        assertEquals("一茶\n二\n", bench.text)
        assertEquals(Span.at(2), bench.view.select)
        bench.pass(1_200)
        assertEquals("一茶\n二\n", bench.file.text)
    }

    @Test fun enterKeepsTheIndentAndPairsClose() {
        val bench = CodeBench(code, "主.kt")
        bench.focus(code.indexOf("80") + 2)
        bench.type("\n")
        assertTrue("80\n    \n" in bench.text)
        bench.type("(")
        assertTrue("    ()\n" in bench.text)
        bench.erase()
        assertTrue("80\n    \n" in bench.text)
        bench.press(KeyEvent.KEYCODE_TAB)
        assertTrue("80\n        \n" in bench.text)
        bench.press(KeyEvent.KEYCODE_TAB, KeyEvent.META_SHIFT_ON)
        assertTrue("80\n    \n" in bench.text)
    }

    /** 拼音想多久、改几遍，都算一个词，撤销一下就没了。 */
    @Test fun pinyinIsOneUndoAndNeverDoubles() {
        val bench = CodeBench("喝\n")
        bench.focus(1)
        for (letters in listOf("l", "lo", "lon", "long", "long j", "long jing")) { bench.compose(letters); bench.pass(400) }
        assertEquals("喝long jing\n", bench.text)
        assertEquals(Span(1, 10), bench.view.composing)
        bench.commit("龙井")
        assertEquals("喝龙井\n", bench.text)
        assertNull(bench.view.composing)
        assertEquals(Span.at(3), bench.view.select)
        bench.editor.undo(); bench.idle()
        assertEquals("喝\n", bench.text)
        bench.editor.redoStep(); bench.idle()
        assertEquals("喝龙井\n", bench.text)
    }

    /** 每打一下只告诉输入法一次，说的是做完的样子。中间那一下说错了，它会把正拼着的词丢掉。 */
    @Test fun keyboardHearsOnlyFinishedSteps() {
        val bench = CodeBench("喝\r\n")
        bench.focus(1)
        val told = ArrayList<Pair<Span, Span?>>()
        bench.view.keys.told = { select, composing -> told += select to composing }
        bench.compose("l"); assertEquals(listOf(Span.at(2) to Span(1, 2)), told.toList()); told.clear()
        bench.compose("long"); assertEquals(listOf(Span.at(5) to Span(1, 5)), told.toList()); told.clear()
        bench.commit("龙"); assertEquals(listOf<Pair<Span, Span?>>(Span.at(2) to null), told.toList()); told.clear()
        bench.wire.beginBatchEdit(); bench.wire.commitText("井", 1); bench.wire.setComposingText("c", 1); assertEquals(0, told.size); bench.wire.endBatchEdit()
        assertEquals(listOf(Span.at(4) to Span(3, 4)), told.toList())
        bench.wire.setComposingText("", 1)
        // 贴进来的几行，换行照这一篇的来。
        bench.commit("一\n二")
        assertEquals("喝龙井一\r\n二\r\n", bench.text)
    }

    /** 输入法改口、取消、回头改已经写好的词。 */
    @Test fun composingCanBeCancelledAndTakenUpAgain() {
        val bench = CodeBench("abc def\n")
        bench.focus(3)
        bench.compose("x"); bench.compose("")
        assertEquals("abc def\n", bench.text); assertNull(bench.view.composing)
        bench.wire.setComposingRegion(4, 7)
        bench.wire.setComposingText("deaf", 1); bench.idle()
        assertEquals("abc deaf\n", bench.text)
        bench.wire.finishComposingText(); bench.idle()
        assertNull(bench.view.composing)
        // 选着一段的时候打拼音，换掉的是选中的。
        bench.view.pick(Span(0, 3)); bench.compose("ni"); bench.commit("你")
        assertEquals("你 deaf\n", bench.text)
    }

    @Test fun keyboardAsksForWhatIsAroundTheCaret() {
        val bench = CodeBench("前面的字\n后面的字\n")
        bench.focus(4)
        assertEquals("的字", "${bench.wire.getTextBeforeCursor(2, 0)}")
        assertEquals("\n后", "${bench.wire.getTextAfterCursor(2, 0)}")
        assertNull(bench.wire.getSelectedText(0))
        bench.wire.setSelection(0, 2); bench.idle()
        assertEquals("前面", "${bench.wire.getSelectedText(0)}")
        val all = bench.wire.getExtractedText(ExtractedTextRequest(), 0)
        assertEquals("前面的字\n后面的字\n" to 0, "${all.text}" to all.startOffset)
        assertEquals(0 to 2, all.selectionStart to all.selectionEnd)
    }

    @Test fun wholeLettersAreErased() {
        val bench = CodeBench("好👨‍👩‍👧\n")
        bench.focus(bench.text.length - 1)
        bench.erase()
        assertEquals("好\n", bench.text)
        bench.type("👍".substring(0, 0)); bench.commit("👍")
        bench.wire.deleteSurroundingTextInCodePoints(1, 0); bench.idle()
        assertEquals("好\n", bench.text)
        // 一次删几个的，正写着的不动。
        bench.commit("一二三"); bench.wire.deleteSurroundingText(2, 0); bench.idle()
        assertEquals("好一\n", bench.text)
    }

    /** 换行写成两个字的：输入法删字、挪光标，都不能把一个换行拆成两半。 */
    @Test fun lineBreaksStayWhole() {
        for (isPoints in listOf(true, false)) {
            val bench = CodeBench("第一行\r\n第二行\r\n第三行\r\n")
            fun delete(before: Int, after: Int, want: String) {
                if (isPoints) bench.wire.deleteSurroundingTextInCodePoints(before, after) else bench.wire.deleteSurroundingText(before, after)
                bench.idle()
                assertEquals(want, bench.text)
            }
            bench.focus(3)
            delete(0, 1, "第一行第二行\r\n第三行\r\n")
            bench.focus(9)
            delete(2, 0, "第一行第二行三行\r\n")
            // 正拼着的几个字不算在里面。
            bench.focus(10)
            bench.compose("ni")
            delete(1, 0, "第一行第二行三行ni")
        }
        // 拼着的是一个表情，往前也只删一个字。
        CodeBench("甲乙\n").run {
            focus(2)
            compose("🍵")
            wire.deleteSurroundingTextInCodePoints(1, 0); idle()
            assertEquals("甲🍵\n", text)
        }
        val bench = CodeBench("第一行\r\n第二行\r\n")
        bench.wire.setSelection(4, 4); bench.idle()
        bench.type("x")
        assertEquals("第一行x\r\n第二行\r\n", bench.text)
    }

    /** 折下来的长行还是一个行号；上下走是一排一排走。 */
    @Test fun numbersCountLinesNotRows() {
        val long = "很长的一行 ".repeat(40)
        val bench = CodeBench("头\n$long\n尾\n")
        assertEquals(listOf(1, 2, 3, 4), bench.shown)
        val (first, last) = bench.box(2) to bench.box(2 + long.length)
        assertTrue(last.top > first.top + bench.view.style.lineHeight * 2, "折成了好几排")
        bench.focus(2)
        bench.press(KeyEvent.KEYCODE_DPAD_DOWN)
        assertEquals(bench.box(2).top + bench.view.style.lineHeight, bench.box(bench.view.select.start).top)
        assertEquals(1, bench.view.lines.line(bench.view.select.start))
        repeat(20) { bench.press(KeyEvent.KEYCODE_DPAD_DOWN) }
        bench.shoot("源码-折行")
        // 每个字点下去，光标就在那个字前面。
        for (at in listOf(0, 5, 40, long.length / 2, long.length + 1)) bench.box(at).let { box -> assertEquals(at, bench.view.place(box.left + 0.5f, box.centerY()), "第 $at 个字") }
    }

    @Test fun unwrappedLinesScrollSideways() {
        val bench = CodeBench("短\n" + "0123456789".repeat(40) + "\n", isWrapped = false)
        assertEquals(bench.box(2).top, bench.box(400).top)
        bench.focus(402)
        assertTrue(bench.view.side > 0, "光标要看得见")
        assertTrue(bench.box(402).left <= bench.view.width)
        bench.press(KeyEvent.KEYCODE_MOVE_HOME)
        assertEquals(0, bench.view.side)
    }

    @Test fun headingsFoldAndFollowTheText() {
        val text = "# 一\n\n甲\n\n## 小\n\n乙\n\n# 二\n\n丙\n"
        val bench = CodeBench(text, "篇.md")
        bench.wait("数好哪里能折") { bench.view.folds.all.size == 3 }
        bench.view.toggle(0)
        assertEquals(listOf(1, 8, 9, 10, 11, 12), bench.shown)
        // 前面加一行，折着的还是那一节。
        bench.focus(0); bench.type("\n")
        assertEquals(listOf(1, 2, 9), bench.shown.take(3))
        bench.pass(900)
        assertEquals(listOf(1, 2, 9), bench.shown.take(3), "重新数过也还折着")
        // 折着的后面还能写，不会写进藏着的里面去。
        val end = bench.text.indexOf("# 一") + 3
        bench.focus(end); bench.press(KeyEvent.KEYCODE_DPAD_DOWN)
        assertEquals(8, bench.view.lines.line(bench.view.select.start))
        // 要去的地方藏着，就打开。
        bench.editor.reveal(Span.at(bench.text.indexOf("乙")))
        assertFalse(bench.view.folds.isHidden(bench.view.lines.line(bench.text.indexOf("乙"))))
        bench.view.foldAll(true)
        bench.shoot("源码-折起")
        assertEquals(listOf(1, 2, 9, 10, 13), bench.shown)
        bench.view.foldAll(false)
        assertEquals((1..13).toList(), bench.shown)
    }

    @Test fun tapsPutTheCaretAndTheArrowFolds() {
        val bench = CodeBench(code, "主.kt")
        bench.wait("数好") { bench.view.folds.all.isNotEmpty() }
        val brew = bench.box(code.indexOf("brew"))
        bench.tap(brew.left + 1, brew.centerY())
        assertEquals(Span.at(code.indexOf("brew")), bench.view.select)
        assertTrue(bench.view.isFocused)
        val third = bench.box(code.indexOf("    if"))
        bench.tap(bench.view.gutter - bench.px(8).toFloat(), third.centerY())
        assertEquals(listOf(1, 2, 3, 5), bench.shown.take(4))
        // 没有小三角的一行，点行号是选中它。
        val second = bench.box(code.indexOf("    val"))
        bench.tap(4f, second.centerY())
        assertEquals("    val tea = 80\n", bench.view.text.string(bench.view.select))
    }

    @Test fun holdingPicksAWordAndDraggingTheHandleGrowsIt() {
        val bench = CodeBench("茶叶 water 温度\n第二行\n")
        val water = bench.box(5)
        bench.drag(water.left to water.centerY(), water.left to water.centerY(), hold = 700)
        assertEquals("water", bench.view.text.string(bench.view.select))
        val (end, goal) = bench.box(8) to bench.box(14)
        // 按着后面那个把手，拖到第二行。
        bench.drag(end.left + 6 to end.bottom + bench.px(10), goal.left + 7 to goal.bottom + bench.px(10))
        assertEquals("water 温度\n第二", bench.view.text.string(bench.view.select))
        bench.shoot("源码-选中")
    }

    @Test fun lineToolsAreOneUndo() {
        val bench = CodeBench("3\n1\n2\n1\n")
        bench.focus(0)
        bench.editor.run(LineTool.SORT); bench.idle()
        assertEquals("1\n1\n2\n3\n", bench.text)
        bench.editor.run(LineTool.UNIQUE); bench.idle()
        assertEquals("1\n2\n3\n", bench.text)
        bench.editor.undo(); assertEquals("1\n1\n2\n3\n", bench.text)
        bench.editor.undo(); assertEquals("3\n1\n2\n1\n", bench.text)
        bench.focus(2); bench.editor.run(LineTool.MOVE_UP); bench.idle()
        assertEquals("1\n3\n2\n1\n", bench.text)
        assertEquals(0, bench.view.lines.line(bench.view.select.start), "光标跟着那一行")
    }

    @Test fun goesToALineAndSaysWhereItIs() {
        val bench = CodeBench((1..500).joinToString("\n") { "第 $it 行" })
        bench.editor.go(321, 3); bench.pass(120)
        assertEquals(320, bench.view.lines.line(bench.view.select.start))
        assertTrue(321 in bench.shown)
        assertEquals(321 to 3, bench.editor.caret.line to bench.editor.caret.column)
        bench.editor.go(9_999)
        assertEquals(bench.text.length, bench.view.select.start)
        assertTrue(500 in bench.shown)
        assertEquals(12 to 8, place("12:8"))
        assertEquals(12 to 1, place("12"))
        assertNull(place("茶"))
    }

    @Test fun selectingAndCopying() {
        val bench = CodeBench("一\n二\n三\n")
        bench.focus(0)
        bench.press(KeyEvent.KEYCODE_DPAD_DOWN, KeyEvent.META_SHIFT_ON)
        bench.press(KeyEvent.KEYCODE_C, KeyEvent.META_CTRL_ON)
        bench.press(KeyEvent.KEYCODE_MOVE_END, KeyEvent.META_CTRL_ON)
        bench.press(KeyEvent.KEYCODE_V, KeyEvent.META_CTRL_ON)
        assertEquals("一\n二\n三\n一\n", bench.text)
        bench.press(KeyEvent.KEYCODE_A, KeyEvent.META_CTRL_ON); bench.press(KeyEvent.KEYCODE_X, KeyEvent.META_CTRL_ON)
        assertEquals("", bench.text)
        bench.press(KeyEvent.KEYCODE_Z, KeyEvent.META_CTRL_ON)
        assertEquals("一\n二\n三\n一\n", bench.text)
    }

    @Test fun lockedCodeOnlyReads() {
        val bench = CodeBench("一\n二\n")
        bench.focus(1)
        bench.view.lock(true)
        assertNull(bench.view.onCreateInputConnection(EditorInfo()))
        bench.press(KeyEvent.KEYCODE_A); bench.press(KeyEvent.KEYCODE_ENTER)
        assertEquals("一\n二\n", bench.text)
        bench.press(KeyEvent.KEYCODE_A, KeyEvent.META_CTRL_ON); bench.press(KeyEvent.KEYCODE_C, KeyEvent.META_CTRL_ON)
        assertNotNull(bench.view.context.getSystemService(android.content.ClipboardManager::class.java).primaryClip)
    }

    /** 几十兆的日志：打开、打字、翻到底都不等。 */
    @Test fun hugeFileOpensAndTypes() {
        val line = "2026-12-23 08:00:00.000 INFO  温度 80 度，水已经开了，等三分钟再泡，requestId=0123456789abcdef\n"
        val text = buildString { while (length < 20_000_000) append(line) }
        CodeBench("热身\n").run { focus(1); type("一") }
        val start = System.nanoTime()
        val bench = CodeBench(text)
        bench.draw()
        val opened = (System.nanoTime() - start) / 1_000_000
        bench.focus(line.length * 1_000)
        val spent = ArrayList<Long>()
        repeat(40) {
            val at = System.nanoTime()
            bench.wire.commitText("字", 1)
            bench.draw()
            spent += (System.nanoTime() - at) / 1_000_000
        }
        // 别的活也占着这台机器，看没被打断的那几下。
        val (usual, worst) = spent.sorted()[10] to spent.max()
        val end = System.nanoTime()
        bench.editor.go(Int.MAX_VALUE); bench.draw()
        println("## 20 MB 打开 $opened 毫秒，打一个字连画平常 $usual 毫秒、最慢 $worst 毫秒，跳到末尾 ${(System.nanoTime() - end) / 1_000_000} 毫秒")
        assertTrue(opened < 3_000, "打开 $opened 毫秒")
        assertTrue(usual < 48, "打一个字 $usual 毫秒")
        assertTrue(bench.view.lines.count in bench.shown)
    }

    /** 一行就有几兆字的，也只排看得见的那几截。 */
    @Test fun oneEndlessLineIsFine() {
        val bench = CodeBench("{" + "\"a\":1,".repeat(600_000) + "}", "大.json")
        val start = System.nanoTime()
        bench.draw(); bench.focus(3_000_000); bench.draw(); bench.type("2"); bench.draw()
        val spent = (System.nanoTime() - start) / 1_000_000
        println("## 三百多万字的一行：画、跳到最后、打字一共 $spent 毫秒")
        assertTrue(spent < 3_000)
        assertEquals(bench.view.select.start, bench.box(bench.view.select.start).let { bench.view.place(it.left + 0.5f, it.centerY()) })
    }

    @Test fun looksRight() {
        for (isDark in listOf(false, true)) {
            val name = if (isDark) "夜里" else "白天"
            CodeBench(code + "\n// 泡茶\nval word = \"龙井\"\n\tval tab = 1\n", "主.kt", isDark = isDark, showsBlanks = true).run { focus(20); pass(600); shoot("源码-$name") }
            CodeBench("---\ntags: [茶]\n---\n\n# 龙井\n\n先**温杯**，再投茶。见 [[水温]] 和 `80`。\n\n- [ ] 买茶\n- 二\n\n```python\ndef wait(k=0.04):\n    return k  # 等\n```\n\n| 茶 | 温度 |\n| --- | --- |\n| 龙井 | 80 |\n", "龙井.md", isDark = isDark).run { focus(30); pass(600); shoot("源码-文档-$name") }
        }
    }
}
