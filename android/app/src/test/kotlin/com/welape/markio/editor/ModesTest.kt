package com.welape.markio.editor

import com.welape.markio.OnScreen
import com.welape.markio.Stagehand
import com.welape.markio.text.CaretAction
import com.welape.markio.text.Span
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config

/** 源码、对照、排版是同一份字：换来换去，光标、撤销、停在哪里都不丢。 */
@RunWith(RobolectricTestRunner::class)
class ModesTest : OnScreen() {
    private val long = (1..120).joinToString("\n\n") { "## 第 $it 节\n\n这是第 $it 段。" }

    @Test fun switchingKeepsCaretUndoAndPlace() {
        val stage = Stagehand()
        stage.model.show(stage.put("长.md", long).id); stage.pass(800)
        val editor = stage.page.editor
        val at = long.indexOf("这是第 70 段")
        editor.reveal(Span.at(at)); stage.pass(600)
        stage.page.requestFocus(); stage.page.editableText.insert(at, "写"); stage.pass(200)
        stage.tap("更多"); stage.tap("看源码"); stage.pass(600)
        val code = assertNotNull(editor.code)
        assertNull(editor.surface)
        assertEquals(at + 1, code.select.start)
        assertNotNull(code.box(at), "光标还看得见")
        stage.shoot("手机-源码")
        code.act(CaretAction.Type("好")); stage.pass(200)
        stage.tap("更多"); stage.tap("看排版"); stage.pass(800)
        assertEquals(at + 2, stage.page.selectionEnd)
        assertTrue(stage.page.text.contains("写好这是第 70 段"))
        editor.undo(); editor.undo(); stage.pass(200)
        assertEquals(long, stage.page.text.toString())
        assertFalse(editor.canUndo)
    }

    @Test @Config(qualifiers = "w1280dp-h800dp-land-hdpi") fun sideBySideWritesBothWaysAndRollsTogether() {
        val stage = Stagehand()
        stage.model.show(stage.put("长.md", long).id); stage.pass(800)
        val editor = stage.page.editor
        stage.tap("对照"); stage.pass(600)
        val code = assertNotNull(editor.code)
        val page = stage.page
        stage.shoot("平板-对照")
        page.requestFocus(); page.editableText.insert(3, "甲"); stage.pass(200)
        assertTrue(code.text.string().startsWith("## 甲第 1 节"))
        code.requestFocus(); code.pick(Span.at(4)); code.act(CaretAction.Type("乙")); stage.pass(200)
        assertTrue(page.text.startsWith("## 甲乙第 1 节"))
        assertEquals(editor.draft.text, page.text.toString())
        // 一面翻，另一面停在同一段。
        code.show(Span.at(long.indexOf("## 第 60 节") + 2), isTop = true); editor.scrolled(Side.Code); stage.pass(300)
        assertEquals(code.perch.place, page.perch.place)
        editor.lead(Side.Page)
        page.show(Span.at(long.indexOf("## 第 90 节") + 2), isTop = true); stage.pass(300)
        assertEquals(page.perch.place, code.perch.place)
        // 撤销两面一起回去。
        editor.undo(); editor.undo()
        assertEquals(long, page.text.toString()); assertEquals(long, code.text.string())
    }

    /** 窗口拖窄了只剩源码，拖宽又回来，字和撤销都在。 */
    @Test @Config(qualifiers = "w1280dp-h800dp-land-hdpi") fun narrowWindowShowsCodeOnly() {
        val stage = Stagehand()
        stage.model.show(stage.put("长.md", long).id); stage.pass(800)
        val editor = stage.page.editor
        stage.tap("对照"); stage.pass(400)
        stage.page.requestFocus(); stage.page.setSelection(6); stage.page.editableText.insert(6, "写"); stage.pass(200)
        stage.resize("w700dp-h800dp")
        assertNull(editor.surface)
        assertEquals(7, editor.code!!.select.start)
        stage.resize("w1280dp-h800dp-land")
        assertNotNull(editor.surface)
        assertEquals(editor.draft.text, stage.page.text.toString())
        editor.undo(); assertEquals(long, stage.page.text.toString())
    }

    @Test fun textFilesHaveSourceOnly() {
        val stage = Stagehand()
        stage.model.note(stage.library.put("配置.yaml", "温度: 80\n").card)
        stage.model.show(stage.library.files.values.last().card.id); stage.pass(600)
        val editor = stage.model.keeping.open.single() as Editor
        assertEquals(listOf(ViewMode.Code), editor.modes)
        assertNotNull(editor.code)
        stage.tap("更多")
        assertFalse(stage.isShowing("看排版"))
        stage.shoot("手机-配置-菜单")
    }
}
