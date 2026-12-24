package com.welape.markio.aide

import com.welape.markio.OnScreen
import com.welape.markio.Shed
import com.welape.markio.Stagehand
import com.welape.markio.ai.About
import com.welape.markio.model.AppModel.Section
import com.welape.markio.model.look
import com.welape.markio.library.Session
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertTrue
import org.junit.After
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import org.robolectric.annotation.GraphicsMode

/** 搜索框里打的是一句问话：不用模型，也先摆两三句原文。 */
@RunWith(RobolectricTestRunner::class)
@GraphicsMode(GraphicsMode.Mode.NATIVE)
@Config(sdk = [37], qualifiers = "w390dp-h844dp-xhdpi")
class QuotesTest : OnScreen() {
    private val shed = Shed()
    private val fake = FakeModel()
    @After fun close() { fake.close(); shed.close() }

    private fun stage(isReady: Boolean): Stagehand {
        shed.put("京都.md", "# 京都\n\n## 行程\n\n第一天去清水寺，门票四百日元。\n\n## 住处\n\n住在五条附近的小旅馆。\n")
        shed.put("茶.md", "# 茶\n\n春天喝绿茶。\n")
        shed.look()
        return Stagehand(shelf = shed.library, assistant = if (isReady) fake.assistant() else spare()).also { it.wait("载入") { it.model.isLoaded } }
    }

    @Test fun showsPassagesAboveTheResults() {
        val stage = stage(isReady = false)
        stage.model.section = Section.Search
        stage.pass(600)
        stage.model.words = "清水寺"
        stage.pass(800)
        assertFalse(stage.said().any { it == "京都 · 行程" }, "只是几个词，不用摆答案")
        stage.model.words = "清水寺门票多少钱？"
        stage.wait("摆出来") { stage.isShowing("京都 · 行程") }
        assertFalse(stage.canTap("问整个库"), "没选模型")
        stage.shoot("ai-quotes-phone")
        stage.tap("京都 · 行程")
        stage.wait("翻过去") { stage.model.doc != null && stage.model.keeping.find(stage.model.doc!!) != null }
        stage.wait("停在那一段") { stage.page.editor.let { "清水寺" in it.draft.text.substring(it.selection.start).lineSequence().first() } }
        assertTrue(fake.seen.isEmpty())
    }

    @Test fun asksTheModelFromTheSearchBox() {
        val stage = stage(isReady = true)
        stage.model.section = Section.Search
        stage.model.words = "清水寺门票多少钱？"
        stage.wait("能接着问") { stage.canTap("问整个库") }
        fake.says("四百日元 [1]。")
        stage.tap("问整个库")
        stage.wait("答完") { stage.model.aide.rows.size == 1 }
        assertTrue(stage.model.aide.isOpen)
        assertEquals(listOf(About.All.name), stage.model.aide.rows.single().exchange.question.about)
    }

    @Test @Config(qualifiers = "w1280dp-h800dp-xhdpi") fun showsThemInTheSideBar() {
        val stage = stage(isReady = false)
        stage.model.look(Session.Side.View.SEARCH)
        stage.pass(400)
        stage.fill("在文件里查找", "清水寺门票多少钱？")
        stage.wait("摆出来") { stage.isShowing("京都 · 行程") }
        stage.shoot("ai-quotes-tablet")
        stage.tap("京都 · 行程")
        stage.wait("翻过去") { stage.model.doc != null }
    }
}
