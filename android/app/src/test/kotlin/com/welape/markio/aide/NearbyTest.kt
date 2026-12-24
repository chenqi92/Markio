package com.welape.markio.aide

import com.welape.markio.OnScreen
import com.welape.markio.Shed
import com.welape.markio.Stagehand
import com.welape.markio.ai.About
import com.welape.markio.ai.Assistant
import com.welape.markio.ai.Model
import com.welape.markio.ai.Nearness
import com.welape.markio.ai.Shared
import kotlin.io.path.createTempDirectory
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertTrue
import org.json.JSONObject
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

    private fun stage(assistant: Assistant = fake.assistant(), count: Int = 25): Stagehand {
        for (at in 1..count) shed.put("杂/第$at.md", "# 第 $at 篇\n\n没什么。\n")
        shed.put("车票.md", "# 车票\n\n火车票提前十五天买。\n")
        shed.put("水温.md", "# 水温\n\n龙井八十度。\n")
        shed.look()
        return Stagehand(shelf = shed.library, assistant = assistant).also { stage -> stage.wait("载入") { stage.model.isLoaded && stage.model.docs.size == count + 2 } }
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

    private fun Stagehand.turnOn() = model.aide.near.turnOn(Shared.providers.last { it.isLocal }, Model("fake-embed", "fake-embed"))
    private fun Stagehand.edit(path: String, text: String) {
        shed.put(path, text)
        shed.look()
        val word = text.trim().takeLast(4)
        wait("索引好") { get { shed.library.search(word, 5, null) }.isNotEmpty() }
    }
    private fun texts(from: Int) = measured.drop(from).joinToString { it.words }

    /** 换了一家说话，整个库就不再往原来那一家发。算到一半的也停下。 */
    @Test fun stopsSendingWhenAnotherOneIsChosen() {
        val stage = stage(count = 65)
        val aide = stage.model.aide
        aide.isChoosing = true
        stage.pass(600)
        fake.stuck = 2
        stage.turnOn()
        stage.wait("算着") { stage.isShowing("算了 20 / 67 篇") }
        stage.tap("哪一家")
        stage.tap("Ollama")
        stage.wait("换好") { aide.provider?.id == "ollama" }
        fake.stuck = Int.MAX_VALUE
        val sent = measured.size
        stage.pass(2_000)
        assertFalse(aide.near.isOn)
        assertFalse(stage.isShowing("用哪个算"))
        stage.edit("杂/新.md", "# 新\n\n新写的。\n")
        aide.near.follow()
        stage.pass(21_000)
        stage.pass(1_000)
        assertEquals(sent, measured.size, "换了一家还在往原来那一家发")
    }

    /** 从前就换过一家的，一开起来就不再往原来那一家发，不用人再去选一次。 */
    @Test fun stopsSendingWhenAnotherOneWasChosenBefore() {
        val home = createTempDirectory("aide").toFile()
        fake.assistant(home = home)
        val own = Shared.providers.last { it.isLocal }
        val file = home.resolve("ai.json")
        val near = JSONObject().put("provider", own.id).put("address", fake.base.removeSuffix("/v1")).put("model", JSONObject().put("id", "fake-embed").put("name", "fake-embed"))
        file.writeText(JSONObject(file.readText()).put("provider", "ollama").put("near", near).toString())
        val stage = stage(spare(home))
        stage.pass(1_000)
        stage.edit("杂/新.md", "# 新\n\n新写的。\n")
        stage.model.aide.near.follow()
        stage.pass(21_000)
        stage.pass(1_000)
        assertEquals(0, measured.size, "早就换过一家了，整个库还在往原来那一家发")
        assertFalse(stage.model.aide.near.isOn)
        assertFalse(JSONObject(file.readText()).has("near") && !JSONObject(file.readText()).isNull("near"))
    }

    /** 人按了停的，应用被收走再开也还是停着，叫它接着算才算。 */
    @Test fun staysStoppedAfterStartingOver() {
        val home = createTempDirectory("aide").toFile()
        val stage = stage(fake.assistant(home = home))
        stage.model.aide.isChoosing = true
        stage.pass(600)
        fake.stuck = 2
        stage.turnOn()
        stage.wait("算着") { stage.isShowing("算了 20 / 27 篇") }
        stage.tap("停")
        stage.wait("停下") { stage.isShowing("停在 20 / 27 篇") }
        fake.stuck = Int.MAX_VALUE
        val sent = measured.size
        val again = Stagehand(shelf = shed.library, assistant = spare(home))
        again.wait("载入") { again.model.isLoaded && again.model.aide.near.isOn }
        again.pass(21_000)
        again.pass(1_000)
        assertEquals(sent, measured.size, "停了的自己又接着发")
        again.model.aide.isChoosing = true
        again.pass(600)
        again.shoot("ai-near-stopped-phone")
        again.tap("接着算")
        again.wait("算完") { again.isShowing("27 篇都算好了") }
        // 算完以后再开，照样跟着更新。
        val third = Stagehand(shelf = shed.library, assistant = spare(home))
        third.wait("载入") { third.model.isLoaded && third.model.aide.near.isOn }
        assertFalse(third.model.aide.near.isStopped)
    }

    /** 断过一次网，好了自己接上；密钥不对的停下等人。 */
    @Test fun catchesUpAfterTheNetworkComesBack() {
        val stage = stage()
        val near = stage.model.aide.near
        stage.turnOn()
        stage.wait("算完") { near.state == Nearness.State.Done(27) }
        fun fails() { near.follow(); stage.pass(21_000); stage.wait("没连上") { near.state is Nearness.State.Failed } }
        fake.isDown = true
        stage.edit("杂/一.md", "# 一\n\n断网时写的。\n")
        fails()
        fake.isDown = false
        var sent = measured.size
        stage.edit("杂/二.md", "# 二\n\n网好了写的。\n")
        near.follow()
        stage.pass(21_000)
        stage.wait("补上") { near.state == Nearness.State.Done(29) }
        assertTrue("断网时写的" in texts(sent) && "网好了写的" in texts(sent))
        // 不等人再写什么：网通了、切回来，都自己接上。
        for ((at, back) in listOf<() -> Unit>({ stage.model.online() }, { stage.leave(); stage.comeBack() }).withIndex()) {
            fake.isDown = true
            stage.edit("杂/又$at.md", "# 又$at\n\n又断了$at。\n")
            fails()
            fake.isDown = false
            back()
            stage.wait("接上$at") { near.state == Nearness.State.Done(30 + at) }
        }
        fake.status = 401
        stage.edit("杂/三.md", "# 三\n\n密钥不对时写的。\n")
        fails()
        sent = measured.size
        stage.edit("杂/四.md", "# 四\n\n还是不对。\n")
        near.follow()
        stage.model.online()
        stage.pass(21_000)
        stage.pass(1_000)
        assertEquals(sent, measured.size, "密钥不对还一直在发")
    }
}
