package com.welape.markio

import android.view.MotionEvent
import com.welape.markio.ink.InkCanvas
import com.welape.markio.ink.InkFile
import kotlin.test.assertEquals
import kotlin.test.assertSame
import kotlin.test.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner

@RunWith(RobolectricTestRunner::class)
class FoldTest : OnScreen() {
    /** 合着写了几个字，打开折叠屏接着写：还是那张纸，光标和撤销都在。 */
    @Test fun unfoldingKeepsTheSamePage() {
        val stage = Stagehand()
        val doc = stage.put("一.md", "前面")
        stage.model.show(doc.id)
        stage.pass(600)
        val page = stage.page
        page.requestFocus()
        page.setSelection(2)
        page.editableText.insert(2, "又写了")
        stage.resize("w840dp-h700dp")
        assertSame(page, stage.page)
        assertEquals("前面又写了", stage.page.text.toString())
        assertEquals(5, stage.page.selectionEnd)
        assertTrue(page.editor.canUndo)
        stage.resize("w390dp-h844dp")
        assertSame(page, stage.page)
        page.editor.undo()
        assertEquals("前面", page.text.toString())
    }

    /** 手写画到一半展开再合上：还是那张，画的都在，写好了就存进文件。 */
    @Test fun unfoldingKeepsTheInk() {
        val stage = Stagehand()
        val doc = stage.put("一.md", "前面\n\n![](手写/草图.svg)")
        stage.library.bytes["手写/草图.svg"] = InkFile(300f, 200f, listOf(InkFile.Stroke(InkFile.Pen.Ink, List(9) { InkFile.Point(20f + 20 * it, 40f, it / 60f, 3f) }))).svg()
        stage.model.show(doc.id)
        stage.pass(600)
        stage.ink("手写/草图.svg")
        stage.pass(600)
        val paper = stage.paper
        draw(paper, 120f)
        stage.resize("w840dp-h700dp")
        assertSame(paper, stage.paper)
        draw(paper, 160f)
        stage.pass(100)
        stage.shoot("手写-展开")
        stage.resize("w390dp-h844dp")
        assertSame(paper, stage.paper)
        stage.tap("写好了")
        val strokes = InkFile.parse(stage.library.bytes.getValue("手写/草图.svg"))!!.strokes
        assertEquals(3, strokes.size)
        // 内外屏的像素密度不一样，手移了 180 dp（抬起那一下不算），纸上就是 180。
        assertEquals(180f, strokes.last().points.let { it.last().x - it.first().x }, 4f)
    }

    private fun draw(paper: InkCanvas, y: Float) {
        val scale = paper.resources.displayMetrics.density
        for (step in 0..10) {
            val action = when (step) { 0 -> MotionEvent.ACTION_DOWN; 10 -> MotionEvent.ACTION_UP; else -> MotionEvent.ACTION_MOVE }
            val pen = MotionEvent.PointerProperties().also { it.id = 0; it.toolType = MotionEvent.TOOL_TYPE_STYLUS }
            val at = MotionEvent.PointerCoords().also { it.x = (40 + 20 * step) * scale; it.y = (y + 60) * scale; it.pressure = 0.6f; it.size = 1f }
            paper.dispatchTouchEvent(MotionEvent.obtain(1000, 1000L + 8 * step, action, 1, arrayOf(pen), arrayOf(at), 0, 0, 1f, 1f, 0, 0, 0, 0))
        }
    }

    /** 写完马上关掉又打开，看到的是刚写的。 */
    @Test fun reopeningRightAwayShowsLatestWords() {
        val stage = Stagehand()
        val doc = stage.put("一.md", "前面")
        stage.model.show(doc.id)
        stage.pass(600)
        stage.page.editableText.insert(2, "又写了")
        stage.model.doc = null
        stage.pass(40)
        stage.model.show(doc.id)
        stage.pass(800)
        assertEquals("前面又写了", stage.page.text.toString())
        assertEquals("前面又写了", stage.library.files.getValue(doc.id).text)
    }
}
