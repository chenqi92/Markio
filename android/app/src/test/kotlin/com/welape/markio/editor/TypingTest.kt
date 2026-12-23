package com.welape.markio.editor

import android.view.KeyEvent
import android.view.MotionEvent
import com.welape.markio.Bench
import com.welape.markio.OnScreen
import com.welape.markio.text.PaintKind
import com.welape.markio.text.TextKey
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner

/** 在真的文本视图里打字。 */
@RunWith(RobolectricTestRunner::class)
class TypingTest : OnScreen() {
    private fun Bench.look(at: Int) = page.editableText.look(at)
    private fun Bench.folded() = page.editableText.let { text -> text.getSpans(0, text.length, Folded::class.java).map { text.substring(text.getSpanStart(it), text.getSpanEnd(it)) } }

    @Test fun headingAppearsWhileTyping() {
        val bench = Bench("")
        bench.focus()
        bench.type("## 标题")
        assertEquals("## 标题", bench.text)
        assertEquals(PaintKind.Heading(2), bench.look(0)?.kind)
        bench.type("\n正文")
        assertEquals("## 标题\n\n正文", bench.text)
        assertEquals(PaintKind.Body, bench.look(bench.text.length - 1)?.kind)
        // 光标走开，井号就收起来。
        assertTrue("## " in bench.folded())
    }

    @Test fun listsContinueAndEnd() {
        val bench = Bench("- [ ] 一")
        bench.focus()
        bench.type("\n二\n")
        assertEquals("- [ ] 一\n- [ ] 二\n- [ ] ", bench.text)
        bench.type("\n")
        assertEquals("- [ ] 一\n- [ ] 二\n", bench.text.trimEnd('\n') + "\n")
        assertNull(bench.look(bench.text.length - 1)?.bullet)
    }

    @Test fun backspaceTakesTheBulletAway() {
        val bench = Bench("- 一")
        bench.focus(2)
        bench.erase()
        assertEquals("一", bench.text)
    }

    @Test fun composingKeepsTextAndDraftTogether() {
        val bench = Bench("**粗**。")
        bench.focus()
        for (part in listOf("n", "ni", "nih", "niha", "nihao")) bench.compose(part)
        assertEquals("**粗**。nihao", bench.text)
        assertEquals(bench.text, bench.editor.draft.text)
        bench.commit("你好")
        assertEquals("**粗**。你好", bench.text)
        assertEquals(bench.text, bench.editor.draft.text)
        // 打拼音的过程不算，一步就回到打之前。
        bench.press(KeyEvent.KEYCODE_Z, KeyEvent.META_CTRL_ON)
        assertEquals("**粗**。", bench.text)
        bench.press(KeyEvent.KEYCODE_Y, KeyEvent.META_CTRL_ON)
        assertEquals("**粗**。你好", bench.text)
    }

    @Test fun marksShowOnlyAroundTheCaret() {
        val bench = Bench("一段**粗**字\n\n另一段")
        assertEquals(listOf("**", "**"), bench.folded())
        bench.focus(4)
        assertEquals(emptyList(), bench.folded())
        bench.page.setSelection(bench.text.length)
        bench.idle()
        assertEquals(listOf("**", "**"), bench.folded())
    }

    @Test fun boldWrapsTheSelection() {
        val bench = Bench("先停写再恢复")
        bench.focus()
        bench.page.setSelection(1, 3)
        bench.press(KeyEvent.KEYCODE_B, KeyEvent.META_CTRL_ON)
        assertEquals("先**停写**再恢复", bench.text)
        assertEquals("停写", bench.text.substring(bench.page.selectionStart, bench.page.selectionEnd))
        assertTrue(bench.editor.canUndo)
    }

    @Test fun tapChecksTheBoxAndLeavesTheKeyboardAlone() {
        val bench = Bench("# 清单\n\n- [ ] 一\n- [ ] 二")
        val layout = bench.page.layout
        val place = bench.text.indexOf("- [ ] 二")
        val y = layout.getLineBaseline(layout.getLineForOffset(place)) + bench.page.totalPaddingTop - bench.px(5)
        val x = bench.page.totalPaddingLeft + bench.px(10)
        for (action in intArrayOf(MotionEvent.ACTION_DOWN, MotionEvent.ACTION_UP)) bench.page.onTouchEvent(MotionEvent.obtain(0, 0, action, x.toFloat(), y.toFloat(), 0))
        bench.idle()
        assertEquals("# 清单\n\n- [ ] 一\n- [x] 二", bench.text)
        assertEquals(LineLook.Bullet.Task(true), bench.look(place)?.bullet)
        assertFalse(bench.page.isFocused)
    }

    @Test fun lastEmptyLineIsAsTallAsTheOthers() {
        val bench = Bench("一行字\n")
        bench.focus()
        val layout = bench.page.layout
        val before = layout.getLineBottom(layout.lineCount - 1) - layout.getLineTop(layout.lineCount - 1)
        bench.type("字")
        val after = bench.page.layout.let { it.getLineBottom(it.lineCount - 1) - it.getLineTop(it.lineCount - 1) }
        assertTrue(kotlin.math.abs(before - after) <= 1, "$before 和 $after")
    }

    @Test fun typingIsSavedAndMergesWithOthers() {
        val bench = Bench("第一段。\n\n第二段。\n")
        bench.focus(4)
        bench.type("我加的。")
        bench.library.change(bench.file.card.id, "第一段。\n\n第二段，别处改的。\n")
        bench.pass(3000)
        assertEquals("第一段。我加的。\n\n第二段，别处改的。\n", bench.text)
        assertEquals(bench.text, bench.file.text)
        assertEquals(1, bench.library.files.size)
        assertEquals("第一段。我加的。".length, bench.page.selectionStart)
    }

    @Test fun clashKeepsBoth() {
        val bench = Bench("第一段。\n")
        bench.focus(3)
        bench.type("甲")
        bench.library.change(bench.file.card.id, "第一段乙。\n")
        bench.pass(3000)
        assertEquals("第一段甲。\n", bench.text)
        assertEquals("第一段甲。\n", bench.file.text)
        assertEquals("第一段乙。\n", bench.library.files.values.last().text)
        assertEquals(2, bench.library.files.size)
    }

    @Test fun wideTableOpensUpWhereTheCaretIs() {
        val row = "| 一个很长很长放不下的格子 | 另一个很长很长放不下的格子 | 第三个很长很长放不下的格子 |"
        val bench = Bench("$row\n| --- | --- | --- |\n$row\n\n完")
        val place = bench.text.lastIndexOf(row)
        assertEquals(true, bench.look(place)?.isFolded)
        bench.focus(place + 4)
        assertEquals(false, bench.look(place)?.isFolded)
        assertEquals(true, bench.look(0)?.isFolded)
        bench.page.setSelection(bench.text.length)
        bench.idle()
        assertEquals(true, bench.look(place)?.isFolded)
    }

    @Test fun wideTableFoldsHoweverTheCaretLeaves() {
        val row = "| 一个很长很长放不下的格子 | 另一个很长很长放不下的格子 | 第三个很长很长放不下的格子 |"
        val bench = Bench("前\n\n$row\n| --- | --- | --- |\n$row")
        fun isFolded() = bench.look(bench.text.lastIndexOf(row))?.isFolded
        assertEquals(true, isFolded())
        // 篇末那一行，光标停在最后也是在写它。
        bench.focus()
        assertEquals(false, isFolded())
        bench.focus(1)
        bench.commit("\n多\n几\n行")
        // 光标在表格里的时候撤销上面的，光标跟着去了上面。
        bench.focus()
        assertEquals(false, isFolded())
        bench.editor.undo()
        bench.idle()
        assertEquals(true, isFolded())
        bench.focus()
        bench.editor.write(false)
        assertEquals(true, isFolded())
    }

    @Test fun typingLinkOffersNames() {
        val bench = Bench("")
        bench.focus()
        bench.type("看[[备")
        assertEquals("备", bench.editor.linking)
        bench.editor.link(bench.file.card)
        assertEquals("看[[数据库备份]]", bench.text)
        assertEquals(bench.text.length, bench.page.selectionStart)
        assertNull(bench.editor.linking)
        assertNotNull(bench.page.editableText.getSpans(3, 3, Leads::class.java).firstOrNull())
    }

    @Test fun linkNamesAreOfferedOnlyWhileTyping() {
        val bench = Bench("看[[备\n\n```\n码\n```\n")
        bench.focus(4)
        assertNull(bench.editor.linking)
        bench.type("份")
        assertEquals("备份", bench.editor.linking)
        bench.focus(4)
        assertEquals("备", bench.editor.linking)
        bench.focus(1)
        assertNull(bench.editor.linking)
        bench.focus(4)
        assertNull(bench.editor.linking)
        bench.focus(bench.text.indexOf('码') + 1)
        bench.type("[[")
        assertNull(bench.editor.linking)
    }

    /** 拼音想了半天才选定，撤销还是整个词一起走，不会剩下几个字母。 */
    @Test fun slowPinyinIsOneUndo() {
        val bench = Bench("前面")
        var now = 0.0
        bench.editor.draft.clock = { now }
        bench.focus()
        for (part in listOf("n", "ni", "ni'h", "ni'hao")) { bench.compose(part); now += 3 }
        bench.commit("你好")
        now += 3
        bench.type("吗")
        bench.editor.undo()
        assertEquals("前面你好", bench.text)
        bench.editor.undo()
        assertEquals("前面", bench.text)
    }

    @Test fun insertedPictureGetsItsOwnLine() {
        val bench = Bench("前面\n\n后面")
        bench.focus(2)
        bench.editor.press(TextKey.Insert("![](附件/图.png)"))
        // 光标自己占一段：挨着图片写，图片就不再单独成段了。
        assertEquals("前面\n\n![](附件/图.png)\n\n\n\n后面", bench.text)
        bench.type("字")
        assertEquals("前面\n\n![](附件/图.png)\n\n字\n\n后面", bench.text)
    }
}
