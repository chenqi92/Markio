package com.welape.markio.editor

import android.view.KeyEvent
import com.welape.markio.OnScreen
import com.welape.markio.Shed
import com.welape.markio.Stagehand
import com.welape.markio.model.closeTabs
import com.welape.markio.model.editor
import com.welape.markio.shell.Act
import kotlin.test.AfterTest
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config

/** 关了自动保存：按了才写进文件，没存的有记号、关的时候问，被系统收走了也不丢。 */
@RunWith(RobolectricTestRunner::class)
@Config(qualifiers = "w400dp-h850dp-xhdpi")
class ManualSaveTest : OnScreen() {
    private val shed = Shed()
    @AfterTest fun close() = shed.close()
    private val file get() = shed.room.resolve("茶.md").readText()

    private fun stage(isDesk: Boolean = false, vararg others: String): Stagehand {
        shed.put("茶.md", "水\n")
        for (name in others) shed.put("$name.md", "$name\n")
        return shed.stage().also { stage ->
            stage.model.sight.savesItself = false
            stage.wait("名单") { stage.model.docs.size == others.size + 1 }
            if (isDesk) stage.wait("侧栏") { stage.model.isDesk }
        }
    }

    private fun Stagehand.show(name: String) {
        model.show(model.docs.first { it.stem == name }.id)
        wait("打开 $name") { model.editor?.card?.stem == name && page.editor === model.editor }
        page.run { requestFocus(); setSelection(length()) }
        pass(200)
    }

    private fun Stagehand.type(words: String) {
        val keys = page.onCreateInputConnection(android.view.inputmethod.EditorInfo())!!
        for (one in words) { keys.commitText("$one", 1); pass(20) }
    }

    private fun Stagehand.save() = Act.press(model, activity, KeyEvent(0, 0, KeyEvent.ACTION_DOWN, KeyEvent.KEYCODE_S, 0, KeyEvent.META_CTRL_ON)).also { pass(600) }

    @Test fun nothingIsWrittenUntilAsked() {
        val stage = stage()
        stage.show("茶")
        assertFalse(stage.canTap("存"))
        stage.type("热"); stage.pass(7_000)
        assertEquals("水\n", file)
        assertTrue(stage.model.editor!!.isUnsaved && stage.canTap("存"))
        stage.shoot("手动存-手机")
        // 切走、收键盘，都不算让它存。
        stage.leave(); stage.comeBack()
        assertEquals("水\n", file)
        assertTrue(stage.save())
        assertEquals("水\n热", file)
        assertFalse(stage.model.editor!!.isUnsaved)
        stage.type("茶"); stage.tap("存")
        stage.wait("存好") { file == "水\n热茶" }
        // 改了又撤回去，就没有要存的。
        stage.type("错"); assertTrue(stage.model.editor!!.isUnsaved)
        stage.page.onCreateInputConnection(android.view.inputmethod.EditorInfo())!!.deleteSurroundingText(1, 0); stage.pass(2_000)
        assertFalse(stage.model.editor!!.isUnsaved)
    }

    @Test fun leavingAsksFirst() {
        val stage = stage()
        stage.show("茶"); stage.type("热"); stage.pass(400)
        stage.back()
        assertTrue(stage.isShowing("“茶”还没存") || stage.isShowing("“${stage.model.editor!!.card.name}”还没存"), "${stage.said()}")
        stage.shoot("手动存-问")
        stage.tap("取消")
        assertNotNull(stage.model.doc)
        assertEquals("水\n热", stage.page.editableText.toString())
        stage.back(); stage.tap("不存"); stage.pass(600)
        assertNull(stage.model.doc)
        assertEquals("水\n", file)
        stage.show("茶")
        assertEquals("水\n", stage.page.editableText.toString(), "不要的字不再冒出来")
        stage.type("凉"); stage.pass(400); stage.back(); stage.tap("存")
        stage.wait("存好退出去") { stage.model.doc == null }
        assertEquals("水\n凉", file)
        stage.pass(600)
        assertTrue(stage.model.rescues.isEmpty())
    }

    @Test fun draftSurvivesBeingKilled() {
        val stage = stage()
        stage.show("茶"); stage.type("热茶"); stage.pass(2_000)
        assertEquals("水\n", file)
        // 没有切走的机会，进程直接没了。
        shed.again()
        val again = shed.stage().also { it.model.sight.savesItself = false; it.wait("名单") { it.model.docs.size == 1 } }
        again.show("茶")
        assertEquals("水\n热茶", again.page.editableText.toString())
        assertTrue(again.model.editor!!.isUnsaved)
        assertEquals("水\n", file)
        again.save()
        assertEquals("水\n热茶", file)
    }

    @Test @Config(qualifiers = "w1280dp-h800dp-land-hdpi") fun closingTabsAsks() {
        val stage = stage(true, "酒", "汤")
        stage.show("茶"); stage.type("热"); stage.pass(400)
        stage.show("酒"); stage.type("温"); stage.pass(400)
        stage.show("汤")
        assertTrue(stage.isShowing("还没存"))
        stage.shoot("手动存-平板")
        val ids = stage.model.tabs.list.map { it.id }.toSet()
        stage.model.closeTabs(ids); stage.pass(400)
        assertTrue(stage.isShowing("2 篇还没存"), "${stage.said()}")
        assertEquals(3, stage.model.tabs.list.size, "问的时候一个都不关")
        stage.tap("取消"); assertEquals(3, stage.model.tabs.list.size)
        // 没有没存的，直接关。
        stage.model.closeTabs(setOf(stage.model.docs.first { it.stem == "汤" }.id)); stage.pass(400)
        assertEquals(2, stage.model.tabs.list.size)
        stage.model.closeTabs(stage.model.tabs.list.map { it.id }.toSet()); stage.pass(400); stage.tap("存")
        stage.wait("都关了") { stage.model.tabs.list.isEmpty() }
        assertEquals("水\n热", file)
        assertEquals("酒\n温", shed.room.resolve("酒.md").readText())
    }

    @Test fun turningItBackOnSavesWhatIsInHand() {
        val stage = stage()
        stage.show("茶"); stage.type("热"); stage.pass(400)
        stage.model.sight.savesItself = true
        stage.model.act { stage.model.keeping.saveAll() }
        stage.wait("存好") { file == "水\n热" }
    }
}
