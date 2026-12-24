package com.welape.markio.docs

import com.welape.markio.OnScreen
import com.welape.markio.Stagehand
import com.welape.markio.model.setReadOnly
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config

/** 待办页的方框：点了当场打勾，写完再收走。 */
@RunWith(RobolectricTestRunner::class)
class TodoTest : OnScreen() {
    private fun stage() = Stagehand().also { it.put("清单.md", "- [ ] 买茶\n- [ ] 买酒\n") }
    private val Stagehand.list get() = library.files.values.first { it.card.name == "清单" }

    /** 只过一帧两帧，不等它收走。 */
    private fun Stagehand.tick(words: String) = tap("做完了：$words", 60)

    @Test fun tickShowsAtOnceAndThenTheRowGoes() {
        val stage = stage()
        stage.tap("待办")
        stage.tick("买茶")
        assertTrue(stage.isTicked("做完了：买茶"))
        assertEquals("- [x] 买茶\n- [ ] 买酒\n", stage.list.text)
        stage.wait("收走") { !stage.isShowing("做完了：买茶") }
        assertTrue(stage.isShowing("做完了：买酒"))
    }

    @Test fun twoTicksInARowAreBothWritten() {
        val stage = stage()
        stage.tap("待办")
        stage.tick("买茶"); stage.tick("买酒")
        stage.wait("都收走") { stage.isShowing("没有没做完的事") }
        assertEquals("- [x] 买茶\n- [x] 买酒\n", stage.list.text)
    }

    @Test fun refusedTickComesBack() {
        val stage = stage()
        stage.tap("待办")
        stage.library.refusal = "没有空间了"
        stage.tick("买茶")
        stage.pass(1_200)
        assertFalse(stage.isTicked("做完了：买茶"))
        assertTrue(stage.isShowing("没有空间了"))
    }

    @Test @Config(qualifiers = "w1280dp-h800dp-land-hdpi") fun openPageFollows() {
        val stage = stage()
        stage.tap("待办")
        stage.model.show(stage.list.card.id); stage.pass(600)
        assertTrue(stage.isShowing("做完了：买茶"), "要和正文并排着")
        val page = stage.page
        page.requestFocus(); page.editableText.append("- [ ] 买水"); stage.pass(1_200)
        stage.tick("买酒")
        stage.pass(1_200)
        assertEquals("- [ ] 买茶\n- [x] 买酒\n- [ ] 买水", page.text.toString())
        assertEquals("- [ ] 买茶\n- [x] 买酒\n- [ ] 买水", stage.list.text)
    }

    @Test fun readOnlyCannotBeTicked() {
        val stage = stage()
        stage.model.setReadOnly(stage.library.place, true); stage.pass(300)
        stage.tap("待办")
        assertFalse(stage.canTap("做完了：买茶"))
    }
}
