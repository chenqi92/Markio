package com.welape.markio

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
