package com.welape.markio.aide

import com.welape.markio.OnScreen
import com.welape.markio.Stagehand
import com.welape.markio.ai.Shared
import com.welape.markio.text.Span
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNull
import kotlin.test.assertTrue
import org.junit.After
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.RuntimeEnvironment
import org.robolectric.Shadows.shadowOf
import org.robolectric.annotation.Config
import org.robolectric.annotation.GraphicsMode

/** 设置里的“模型”：选一家、填地址和密钥、拉名单、试一下、去掉密钥。 */
@RunWith(RobolectricTestRunner::class)
@GraphicsMode(GraphicsMode.Mode.NATIVE)
@Config(sdk = [37], qualifiers = "w390dp-h844dp-xhdpi")
class ModelFormTest : OnScreen() {
    private val fake = FakeModel()
    @After fun close() = fake.close()

    private val Stagehand.aide get() = model.aide

    @Test fun choosesOneAndTriesItOut() {
        val stage = Stagehand()
        stage.aide.isChoosing = true
        stage.pass(600)
        assertFalse(stage.isShowing("试一下"), "还没选好就能试")
        stage.tap("选一家")
        stage.tap("别的")
        stage.wait("换好") { stage.aide.provider?.name == "别的" }
        // 新填的地址收拾好了再存：多贴的后半截去掉。
        stage.fill("地址", fake.base + "/chat/completions")
        stage.tap("用它")
        stage.wait("地址存好") { stage.aide.choice.bases.isNotEmpty() }
        assertEquals(fake.base, stage.aide.assistant.base(stage.aide.provider!!))
        stage.fill("密钥（可不填）", " sk-secret\n")
        stage.tap("存")
        stage.wait("密钥存好") { stage.isShowing("填好了") }
        fake.models = listOf("fake-small-pro", "fake-large", "fake-small")
        stage.tap("选一个")
        stage.wait("名单") { stage.isShowing("fake-small") }
        assertEquals("Bearer sk-secret", fake.seen.last().key)
        stage.fill("找，或者填模型的名字", "small")
        assertFalse(stage.isShowing("fake-large"))
        // 名字打全了的排第一个，回车选的就是它。
        stage.fill("找，或者填模型的名字", "fake-small")
        stage.enter("找，或者填模型的名字")
        stage.wait("选好") { stage.aide.isReady }
        assertEquals("fake-small", stage.aide.modelName)
        fake.says("好")
        stage.tap("试一下")
        stage.wait("通了") { stage.isShowing("通了") }
        assertEquals("fake-small", fake.seen.last().body.getString("model"))
        assertEquals("只回答一个字：好", fake.seen.last().asked)
        stage.shoot("ai-model-phone")
    }

    @Test fun saysWhyItFailedAndTakesNamesByHand() {
        val stage = Stagehand(assistant = fake.assistant())
        stage.aide.isChoosing = true
        stage.pass(600)
        fake.fails(401, "Incorrect API key provided")
        stage.tap("试一下")
        stage.pass(1500)
        assertTrue(stage.said().any { "密钥不对，或者没有权限" in it }, "${stage.said()}")
        // 名单里没有的，照名字用。
        stage.tap("fake-large")
        stage.wait("名单") { stage.isShowing("fake-small") }
        stage.fill("找，或者填模型的名字", "my-own-model")
        stage.tap("用 my-own-model")
        stage.wait("换好") { stage.aide.modelName == "my-own-model" }
        stage.tap("去掉")
        stage.wait("去掉了") { stage.aide.choice.keyed.isEmpty() }
        fake.says("好")
        assertNull(stage.get { stage.aide.assistant.tryOut(stage.aide.assistant.route()!!) })
        // 去掉以后真的不带了。
        assertNull(fake.seen.last().key)
    }

    /** 换了地址要重新填密钥，换回来还认得；不用模型了，哪里都不再有它。 */
    @Test fun asksForTheKeyAgainAtAnotherAddressAndRests() {
        val stage = Stagehand(assistant = fake.assistant())
        val other = FakeModel()
        try {
            stage.aide.isChoosing = true
            stage.pass(600)
            assertTrue(stage.isShowing("填好了"))
            stage.fill("地址", other.base)
            stage.tap("用它")
            stage.wait("要重新填") { stage.canTap("密钥（可不填）") || !stage.isShowing("填好了") }
            other.says("好")
            stage.get { stage.aide.assistant.tryOut(stage.aide.assistant.route()!!) }
            assertNull(other.seen.single().key, "旧的密钥送到新地址去了")
            stage.fill("地址", fake.base)
            stage.tap("用它")
            stage.wait("还认得") { stage.isShowing("填好了") }
            stage.tap("别的")
            stage.tap("不用模型")
            stage.wait("歇了") { !stage.aide.isReady && stage.isShowing("选一家") }
        } finally {
            other.close()
        }
    }

    @Test fun showsNothingAnywhereBeforeOneIsChosen() {
        val stage = Stagehand()
        val card = stage.put("茶.md", "# 茶\n\n喝茶去。\n")
        assertFalse(stage.canTap("问"), "还没选模型，书架上就有了")
        stage.model.show(card.id)
        stage.pass(800)
        assertFalse(stage.canTap("问"), "还没选模型，正文上面就有了")
        val editor = stage.page.editor
        assertTrue(stage.aide.offers(editor, Span(0, 3)).none { it.third })
        stage.aide.toggle()
        stage.pass(600)
        assertTrue(stage.isShowing("先选一个模型"))
        assertFalse(stage.canTap("发"))
        stage.shoot("ai-none-phone")
        stage.tap("选模型")
        assertTrue(stage.isShowing("选一家"))
        assertTrue(fake.seen.isEmpty())
    }

    @Test fun sitsInSettings() {
        val stage = Stagehand()
        stage.tap("更多")
        stage.tap("设置")
        stage.wait("翻到") { stage.scroll(400f); stage.isShowing("模型") }
        assertTrue(stage.isShowing("选一家"))
    }

    /** 墨水屏、管着的手机上也许没有能开网页的应用：说出地址，不崩。 */
    @Test fun saysTheAddressWhenNothingCanOpenIt() {
        shadowOf(RuntimeEnvironment.getApplication()).checkActivities(true)
        val stage = Stagehand()
        val one = Shared.providers.first { it.keys != null && !it.isKeyless }
        stage.get { stage.aide.choose(one) }
        stage.aide.isChoosing = true
        stage.pass(600)
        stage.tap("去拿一个")
        assertTrue(stage.said().any { "没有能打开" in it && one.keys!! in it }, "${stage.said()}")
    }
}
