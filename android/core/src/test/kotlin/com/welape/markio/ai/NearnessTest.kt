package com.welape.markio.ai

import com.welape.markio.library.Answers
import com.welape.markio.library.Bench
import com.welape.markio.library.Desk
import com.welape.markio.library.Scope
import com.welape.markio.library.Secrets
import com.welape.markio.library.Trouble
import com.welape.markio.library.Web
import com.welape.markio.text.Ranker.Match
import java.io.File
import kotlin.test.Test
import kotlin.test.assertContains
import kotlin.test.assertEquals
import kotlin.test.assertFailsWith
import kotlin.test.assertFalse
import kotlin.test.assertIs
import kotlin.test.assertTrue
import kotlin.time.measureTime
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.async
import kotlinx.coroutines.delay
import org.json.JSONArray
import org.json.JSONObject

/** 字面不一样、意思相近的也找得到。假的那一家照几件事给方向，说同一件事的就靠在一起。 */
class NearnessTest : Bench() {
    private val model = FakeModel().also { closeLater { it.close() } }
    private val home = scratch().root
    private val assistant = Assistant(home, Secrets(), Web(timeout = 2).also { closeLater { it.close() } }) { }
    private val near get() = assistant.nearness
    private val own = Shared.provider("custom")!!
    private val notes = arrayOf(
        "茶/水温.md" to "# 水温\n\n龙井用八十度的水。\n", "茶/存放.md" to "# 存放\n\n茶叶放冰箱。\n", "出门/车票.md" to "# 车票\n\n火车票提前十五天买。\n",
        "家里/账号.md" to "# 账号\n\n```server\npassword: s3cret99\n```\n\n路由器在书房，密码：hunter2hunter2\n", "家里/水管.md" to "# 水管\n\n总阀在厨房柜子里。\n",
    )
    private val topics = listOf(listOf("水温", "八十度", "多热"), listOf("存放", "冰箱", "保鲜"), listOf("车票", "火车", "高铁"), listOf("账号", "路由器"), listOf("水管", "总阀"))
    private var most = 100

    private fun measure(seen: FakeModel.Heard): FakeModel.Reply {
        val texts = seen.body["input"] as List<*>
        if (texts.size > most) return FakeModel.Reply(400, parts = listOf("""{"error":{"message":"batch too large"}}""".toByteArray()))
        // 次序打乱了给，靠编号认。
        val rows = texts.mapIndexed { at, text -> JSONObject().put("index", at).put("embedding", JSONArray(topics.map { words -> if (words.any { it in "$text" }) 1.0 else 0.0 } + 0.2)) }.reversed()
        return FakeModel.Reply(parts = listOf(JSONObject().put("data", JSONArray(rows)).toString().toByteArray()))
    }

    private suspend fun start(vararg notes: Pair<String, String> = this.notes): Desk {
        model.always = { if (it.path.endsWith("/embeddings")) measure(it) else null }
        assistant.setBase(own, model.base)
        assistant.setNear(own, Model("向量", "向量"))
        return desk(*notes)
    }

    private suspend fun Desk.ask(words: String, scope: Scope = Scope.All): Answers = near.answers(library, words, scope, 6)
    private val Answers.paths get() = found.map { it.card.path }
    private fun texts(from: Int = 0) = model.seen.drop(from).flatMap { it.body["input"] as List<*> }.map { "$it" }

    @Test fun 字面不一样也找得到() = test {
        val desk = start()
        near.build(desk.library)
        assertEquals(Nearness.State.Done(5), near.state.value)
        assertTrue(model.seen.all { it.path == "/v1/embeddings" && it.body["model"] == "向量" })
        assertContains(texts(), "水温\n龙井用八十度的水。")
        assertFalse(texts().any { "s3cret99" in it || "hunter2" in it }, "账号发出去了")
        assertEquals("出门/车票.md", desk.ask("高铁怎么买").paths.first())
        assertEquals("茶/水温.md", desk.ask("要多热").paths.first())
        assertEquals(Match.MAYBE, desk.ask("要多热").match)
        // 跳得过去：那一段在原文的哪里也给了。
        val one = desk.ask("高铁怎么买").found.first()
        assertEquals("火车票提前十五天买。", desk.library.open(one.card.id).text.substring(one.range.start, one.range.end))
        assertFalse("出门/车票.md" in desk.ask("高铁怎么买", Scope.OfFolder("茶", desk.place)).paths, "没说要在那里找")
        // 都不像的，就是没写过。
        assertEquals(emptyList(), desk.ask("支持指纹解锁吗").found)
        // 同一句接着问，不用再发一遍。
        val count = model.seen.size
        desk.ask("支持指纹解锁吗")
        assertEquals(count, model.seen.size)
    }

    @Test fun 字面和意思合着排() = test {
        val desk = start(*notes, "出门/高铁.md" to "# 高铁\n\n高铁站在城东。\n")
        near.build(desk.library)
        // 两边都靠前的在最前，只有一边找得到的也在。
        val found = desk.ask("高铁站在哪里")
        assertEquals("出门/高铁.md", found.paths.first())
        assertContains(found.paths, "出门/车票.md")
        assertEquals(found.paths.distinct(), found.paths)
    }

    @Test fun 改了哪段重算哪段() = test {
        val desk = start()
        near.build(desk.library)
        var count = model.seen.size
        near.build(desk.library)
        assertEquals(count, model.seen.size, "没变就不发")
        val card = desk.card("家里/水管.md")
        desk.library.save(card.id, "# 水管\n\n总阀在厨房柜子里。\n\n## 票\n\n高铁票夹在这里。\n", desk.library.open(card.id).version)
        // 还没重算的时候，改过的那一段不会指错地方。
        assertEquals("总阀在厨房柜子里。", desk.ask("总阀").found.first().let { desk.library.open(it.card.id).text.substring(it.range.start, it.range.end) })
        count = model.seen.size
        near.build(desk.library)
        assertEquals(listOf("水管 › 票\n高铁票夹在这里。"), texts(count), "只发变了的那一段")
        assertContains(desk.ask("火车").paths, "家里/水管.md")
        desk.library.trash(card.id)
        near.build(desk.library)
        assertEquals(Nearness.State.Done(4), near.state.value)
        assertFalse("家里/水管.md" in desk.ask("火车").paths)
        // 换了模型全部重来。
        assistant.setNear(own, Model("另一个", "另一个"))
        count = model.seen.size
        near.build(desk.library)
        assertEquals(4, texts(count).size)
        assertTrue(model.seen.drop(count).all { it.body["model"] == "另一个" })
    }

    @Test fun 停下来接着算能清掉() = test {
        val desk = start(*(1..60).map { "笔记$it.md" to "# 第 $it 篇\n\n第 $it 段，放冰箱。\n" }.toTypedArray())
        model.always = { seen -> if (model.seen.count { it.path.endsWith("/embeddings") } > 2) FakeModel.Reply(parts = listOf(" ".toByteArray()), isHeld = true) else measure(seen) }
        val work = async { near.build(desk.library) }
        while (model.seen.size < 3) delay(10)
        val done = assertIs<Nearness.State.Working>(near.state.value)
        assertTrue(done.done in 1..59 && done.total == 60, "$done")
        work.cancel()
        assertFailsWith<CancellationException> { work.await() }
        val before = texts().size
        model.always = ::measure
        near.build(desk.library)
        assertEquals(Nearness.State.Done(60), near.state.value)
        assertTrue(texts(3).size < 60, "算好的又算了一遍：$before")
        assertTrue(File(home, "vectors.db").exists())
        assistant.dropNear()
        assertFalse(home.list()!!.any { it.startsWith("vectors.db") }, "没清干净")
        assertEquals(Nearness.State.Off, near.state.value)
        val count = model.seen.size
        desk.ask("保鲜")
        near.build(desk.library)
        assertEquals(count, model.seen.size, "关掉了还发")
    }

    @Test fun 一次收不下那么多就少给一点() = test {
        val desk = start(*(1..20).map { "笔记$it.md" to "# 第 $it 篇\n\n第 $it 段。\n" }.toTypedArray())
        most = 3
        near.build(desk.library)
        assertEquals(Nearness.State.Done(20), near.state.value)
        most = 0
        assistant.setNear(own, Model("不会算的", "不会算的"))
        val why = assertFailsWith<Trouble> { near.build(desk.library) }.message
        assertTrue(why.startsWith("它不会算这个，换一个模型") && "batch too large" in why, why)
        assertEquals(Nearness.State.Failed(why), near.state.value)
    }

    @Test fun 账户的事不当成这一段不行() = test {
        val desk = start(*(1..12).map { "笔记$it.md" to "# 第 $it 篇\n\n第 $it 段。\n" }.toTypedArray())
        near.build(desk.library)
        val changed = (1..5).map { "第 $it 篇\n第 $it 段，改过。" }
        for (it in 1..5) desk.edit("笔记$it.md", "# 第 $it 篇\n\n第 $it 段，改过。\n")
        fun refuse(body: String) { model.always = { FakeModel.Reply(400, parts = listOf(body.toByteArray())) } }
        // 欠费：一次就停下来说清楚。
        refuse("""{"error":{"code":"Arrearage","message":"Access denied"}}""")
        var count = model.seen.size
        assertEquals("账户里的余额不够了", assertFailsWith<Trouble> { near.build(desk.library) }.message)
        assertEquals(1, model.seen.size - count)
        // 说不清是什么的，连着三段不收就停，说的是对面的原话。
        refuse("""{"error":{"message":"API key not valid"}}""")
        count = model.seen.size
        assertContains(assertFailsWith<Trouble> { near.build(desk.library) }.message, "API key not valid")
        assertTrue(model.seen.size - count in 3..8, "${model.seen.size - count}")
        // 好了以后，那五段都还会算。
        model.always = ::measure
        count = model.seen.size
        near.build(desk.library)
        assertEquals(changed.toSet(), texts(count).toSet())
        assertEquals(Nearness.State.Done(12), near.state.value)
    }

    @Test fun 就一段不收的跳过去不再一直问() = test {
        val desk = start(*(1..6).map { "笔记$it.md" to "# 第 $it 篇\n\n第 $it 段。\n" }.toTypedArray())
        model.always = { seen -> if (seen.words.contains("第 3 段")) FakeModel.Reply(400, parts = listOf("""{"error":{"message":"bad input"}}""".toByteArray())) else measure(seen) }
        near.build(desk.library)
        assertEquals(Nearness.State.Done(6), near.state.value)
        val count = model.seen.size
        near.build(desk.library)
        assertEquals(count, model.seen.size)
    }

    @Test fun 洗的时候看的是整篇() = test {
        val desk = start("表.md" to "# 路由器\n\n| 名称 | 密码 |\n| --- | --- |\n| 书房 | Kx7mQ2 |\n", "钥匙.md" to "# 钥匙\n\n-----BEGIN RSA PRI" + "VATE KEY-----\nabcdefg\n\nhijklmn\n-----END RSA PRI" + "VATE KEY-----\n")
        near.build(desk.library)
        assertTrue(texts().any { "书房" in it })
        assertFalse(texts().any { text -> listOf("Kx7mQ2", "abcdefg", "hijklmn").any { it in text } }, "${texts()}")
    }

    /** 答应过聊天的，不等于答应把整个库发过去；反过来也一样。 */
    @Test fun 发整个库是单独的一次同意() = test {
        val desk = start()
        assistant.choose(own)
        assistant.setModel(own, Model("m", "m"))
        val route = assistant.route()!!
        assertFalse(assistant.isAllowed(route), "答应发整个库，不等于答应了问话")
        assistant.dropNear()
        assistant.allow(route)
        near.build(desk.library)
        assertEquals(0, model.seen.size, "答应了问话，没有答应发整个库")
        // 不用模型：后台一个字也不发，再选回来也要重新答应。
        assistant.setNear(own, Model("向量", "向量"))
        near.build(desk.library)
        val count = model.seen.size
        assertTrue(count > 0)
        assistant.rest()
        desk.edit("茶/存放.md", "# 存放\n\n改过的。\n")
        near.build(desk.library)
        desk.ask("要多热")
        assistant.choose(own)
        near.build(desk.library)
        assertEquals(count, model.seen.size)
        // 又答应了，算过的不用再算。
        assistant.setNear(own, Model("向量", "向量"))
        near.build(desk.library)
        assertEquals(listOf("存放\n改过的。"), texts(count))
    }

    @Test fun 密钥去掉了就不再往那里发() = test {
        val desk = desk(*notes)
        val theirs = Shared.provider("openai")!!
        assistant.setNear(theirs, Model("向量", "向量"))
        assertEquals("还没有填密钥", assertFailsWith<Trouble> { near.build(desk.library) }.message)
        assertEquals("茶/水温.md", desk.ask("龙井用什么水").paths.first())
        assertEquals(0, model.seen.size)
    }

    @Test fun 不肯的说清楚问的时候照字面找() = test {
        val desk = start()
        model.always = { FakeModel.Reply(401, parts = listOf("{}".toByteArray())) }
        assertEquals("密钥不对，或者没有权限", assertFailsWith<Trouble> { near.build(desk.library) }.message)
        assertEquals("茶/水温.md", desk.ask("龙井用什么水").paths.first())
        // 换了地址就不是当初答应的那一处了，不能不问一声就全发过去。
        model.always = ::measure
        near.build(desk.library)
        val count = model.seen.size
        assistant.setBase(own, model.base.replace("127.0.0.1", "localhost"))
        assertContains(assertFailsWith<Trouble> { near.build(desk.library) }.message, "重新打开")
        desk.ask("要多热")
        assertEquals(count, model.seen.size)
        // 另一种说法的那一家没有这一样。
        assertFalse(Shared.provider("anthropic")!!.canMeasure)
    }

    @Test fun 问整个库的时候用上() = test {
        val desk = start()
        near.build(desk.library)
        val route = Route(own, model.base, Model("m", "m"), null)
        val prepared = Talk(assistant, desk.library).prepare(route, Chat(), "高铁怎么买", listOf(About.All), isRoaming = false)
        assertEquals("车票", prepared.cites.first().name)
    }

    @Test fun 几万段里也快() = test {
        val store = Vectors(File(home, "vectors.db"))
        closeLater(store::close)
        store.belong("甲")
        val random = java.util.Random(7)
        val all = (0 until 20_000L).map { it to FloatArray(1_024) { random.nextGaussian().toFloat() } }
        for (some in all.chunked(500)) store.put(some)
        val goal = all[1_234].second.map { it + random.nextGaussian().toFloat() * 0.3f }.toFloatArray()
        store.near("甲", goal, 60)
        val time = measureTime { assertEquals(1_234L, store.near("甲", goal, 60).maxBy { it.value }.key) }
        println("## 两万段里比一遍：$time")
        assertTrue(time.inWholeMilliseconds < 3_000, "$time")
        assertEquals(emptyMap(), store.near("乙", goal, 60), "不是同一个模型算的，没法比")
    }
}
