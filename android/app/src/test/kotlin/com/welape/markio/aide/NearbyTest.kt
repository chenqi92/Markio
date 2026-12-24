package com.welape.markio.aide

import com.welape.markio.OnScreen
import com.welape.markio.Shed
import com.welape.markio.Stagehand
import com.welape.markio.ai.About
import com.welape.markio.ai.Model
import com.welape.markio.ai.Shared
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertTrue
import org.junit.After
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import org.robolectric.annotation.GraphicsMode

/** 设置里“意思相近的也找”：先问，再算，能停、能关。 */
@RunWith(RobolectricTestRunner::class)
@GraphicsMode(GraphicsMode.Mode.NATIVE)
@Config(sdk = [37], qualifiers = "w390dp-h844dp-xhdpi")
class NearbyTest : OnScreen() {
    private val fake = FakeModel().also { it.models = listOf("fake-large", "fake-embed"); it.topics = listOf(listOf("车票", "高铁", "火车"), listOf("水温", "多热")) }
    private val shed = Shed()
    @After fun close() { fake.close(); shed.close() }

    private val measured get() = fake.seen.filter { it.path.endsWith("/embeddings") }

    private fun stage(): Stagehand {
        for (at in 1..25) shed.put("杂/第$at.md", "# 第 $at 篇\n\n没什么。\n")
        shed.put("车票.md", "# 车票\n\n火车票提前十五天买。\n")
        shed.put("水温.md", "# 水温\n\n龙井八十度。\n")
        shed.look()
        return Stagehand(shelf = shed.library, assistant = fake.assistant()).also { stage -> stage.wait("载入") { stage.model.isLoaded && stage.model.docs.size == 27 } }
    }

    @Test fun asksFirstThenCountsStopsAndCloses() {
        val stage = stage()
        val aide = stage.model.aide
        aide.isChoosing = true
        stage.pass(600)
        stage.tap("意思相近的也找")
        stage.wait("名单") { stage.isShowing("fake-embed") }
        assertFalse(stage.said().count { it == "fake-large" } > 1, "不会换算的也列出来了")
        stage.tap("fake-embed")
        assertTrue(stage.isShowing("整个库的字会发到 127.0.0.1"))
        assertTrue(measured.isEmpty(), "没点头就发了")
        stage.tap("取消")
        assertFalse(aide.near.isOn)
        // 这回答应。算到一半停下。
        fake.stuck = 2
        stage.tap("意思相近的也找")
        stage.wait("名单") { stage.isShowing("fake-embed") }
        stage.tap("fake-embed")
        stage.tap("开")
        stage.wait("算着") { stage.isShowing("算了 20 / 27 篇") }
        stage.shoot("ai-near-phone")
        stage.tap("停")
        stage.wait("停下") { stage.isShowing("停在 20 / 27 篇") }
        fake.stuck = Int.MAX_VALUE
        stage.tap("接着算")
        stage.wait("算完") { stage.isShowing("27 篇都算好了") }
        // 字面不一样的也问得到。
        aide.isChoosing = false
        aide.put(true)
        aide.carry(About.All)
        fake.says("提前十五天 [1]。")
        aide.ask("高铁怎么买")
        stage.wait("答完") { aide.rows.size == 1 }
        assertEquals("车票", aide.rows.single().exchange.answer.cites.first().name)
        // 不用模型了，后台也停；去掉的只是“用它”，再要用得重新答应。
        aide.isChoosing = true
        stage.pass(600)
        shed.put("杂/新.md", "# 新\n\n新写的。\n")
        val sent = measured.size
        stage.get { aide.rest() }
        shed.look()
        stage.pass(600)
        aide.near.follow()
        stage.pass(21_000)
        assertFalse(aide.near.isOn)
        assertEquals(sent, measured.size, "不用模型了还在发")
        stage.get { aide.assistant.run { choose(Shared.providers.last { it.isLocal }); setNear(Shared.providers.last { it.isLocal }, Model("fake-embed", "fake-embed")) } }
        // 新的一篇先进了索引，才数得到它。
        stage.wait("索引好") { stage.get { shed.library.search("新写的", 5, null) }.isNotEmpty() }
        aide.near.run()
        stage.wait("又算完") { stage.isShowing("28 篇都算好了") }
        assertEquals(1, measured.size - sent, "算过的又算了一遍")
        aide.isChoosing = false
        // 关掉，算好的删掉。
        aide.isChoosing = true
        stage.pass(600)
        stage.tap("意思相近的也找")
        assertTrue(stage.isShowing("算好的会删掉，再开要重新算"))
        stage.tap("关")
        stage.wait("关好") { !aide.near.isOn }
        val count = measured.size
        fake.says("没写过。")
        aide.ask("高铁怎么买")
        stage.wait("答完") { aide.rows.size == 2 }
        assertEquals(count, measured.size, "关掉了还发")
    }
}
