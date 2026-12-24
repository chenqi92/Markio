package com.welape.markio.ai

import com.welape.markio.library.Bench
import com.welape.markio.library.LocalNetwork
import com.welape.markio.library.Secrets
import com.welape.markio.library.Trouble
import com.welape.markio.library.Web
import com.welape.markio.library.throws
import com.welape.markio.library.until
import com.welape.markio.text.fieldsOf
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNull
import kotlin.test.assertTrue
import kotlin.time.Duration.Companion.seconds
import kotlin.time.measureTime
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.toList
import kotlinx.coroutines.launch
import okhttp3.HttpUrl.Companion.toHttpUrl

/** 真的经过网络库那一层发出去、边来边读，对面是本机端口上假装的一家。 */
class SendingTest : Bench() {
    private val model = FakeModel().also { closeLater { it.close() } }
    private val web = Web(timeout = 2).also { closeLater { it.close() } }
    private val rests = ArrayList<Int>()
    private val sender = Sender(web) { rests += it }
    private fun route(id: String = "custom", base: String = model.base, key: String? = "K", room: Int? = null) = Route(Shared.provider(id)!!, base, Model("m", "m", room), key)
    private fun ask(words: String = "你好") = Ask("m", listOf(Turn.Asked(Cleaned.of(words))), Cleaned.of("规矩"))
    private suspend fun hear(route: Route = route()) = sender.send(route, ask()).toList()
    private fun List<Heard>.text() = filterIsInstance<Heard.Text>().joinToString("") { it.text }
    private val List<Heard>.end get() = last() as Heard.End

    @Test fun 一个字一个字来也读得对() = test {
        val whole = FakeModel.event(mapOf("content" to "水温八十五度，𠮷野家的茶。")) + FakeModel.end("stop", 12 to 9).reduce(ByteArray::plus)
        model.next { FakeModel.Reply(parts = whole.map { byteArrayOf(it) }) }
        val heard = hear()
        assertEquals("水温八十五度，𠮷野家的茶。", heard.text())
        assertEquals(How.DONE to Heard.Usage(12, 9), heard.end.how to heard.filterIsInstance<Heard.Usage>().last())
        val seen = model.seen.single()
        assertEquals(Triple("POST", "/v1/chat/completions", "Bearer K"), Triple(seen.method, seen.path, seen.headers["authorization"]))
        assertEquals("identity", seen.headers["accept-encoding"])
        assertEquals(listOf("规矩", "你好"), seen.messages.map { it["content"] })
    }

    @Test fun 字一到就给不等说完() = test {
        model.next { FakeModel.Reply(parts = listOf(FakeModel.event(mapOf("content" to "先来的"))), isHeld = true) }
        val heard = ArrayList<Heard>()
        val asking = launch(Dispatchers.Default) { sender.send(route(), ask()).collect { synchronized(heard) { heard += it } } }
        until { synchronized(heard) { heard.isNotEmpty() } }
        assertEquals(Heard.Text("先来的"), heard.single())
        // 停下来，连接当场断开。
        assertTrue(measureTime { asking.cancel(); asking.join() } < 0.5.seconds)
        model.release()
        until { model.hangups > 0 }
    }

    @Test fun 忙的时候自己再试出来过字就不再试() = test {
        model.fails(503).fails(429, headers = mapOf("retry-after" to "7")).says("好")
        assertEquals("好", hear().text())
        assertEquals(listOf(1, 7), rests)
        assertEquals(3, model.seen.size)

        rests.clear()
        model.seen.clear()
        repeat(3) { model.fails(500) }
        hear().end.let { assertEquals(How.FAILED to "对面出错了，等一会儿再试", it.how to it.failure!!.say) }
        assertEquals(listOf(1, 3), rests)
        assertEquals(3, model.seen.size)

        model.seen.clear()
        model.fails(429, headers = mapOf("retry-after" to "60"))
        assertEquals("问得太快了，等一会儿再试", hear().end.failure!!.say)
        model.fails(401, "Incorrect API key provided: K")
        hear().end.let { assertEquals(Failure("密钥不对，或者没有权限"), it.failure) }
        assertEquals(2, model.seen.size)

        // 说到一半说忙：字留着，不悄悄重来。
        rests.clear()
        model.seen.clear()
        model.next { FakeModel.Reply(parts = listOf(FakeModel.event(mapOf("content" to "刚")), "data: {\"error\":{\"message\":\"busy\",\"code\":503}}\n\n".toByteArray())) }
        hear().let { assertEquals(Triple("刚", How.FAILED, "对面太忙了，等一会儿再试"), Triple(it.text(), it.end.how, it.end.failure!!.say)) }
        assertEquals(1 to 0, model.seen.size to rests.size)
        // 已经接下了的，一个字都没说就出错、断掉，也不自己再发一遍。
        model.seen.clear()
        model.next { FakeModel.Reply(parts = listOf("data: {\"error\":{\"message\":\"busy\",\"code\":503}}\n\n".toByteArray())) }.next { FakeModel.Reply(parts = emptyList(), isBroken = true) }
        assertEquals(How.FAILED to "对面太忙了，等一会儿再试", hear().end.let { it.how to it.failure!!.say })
        assertEquals(How.CUT to null, hear().end.let { it.how to it.failure })
        assertEquals(2 to 0, model.seen.size to rests.size)
        // 只有一句话的，原话给人看。
        model.next { FakeModel.Reply(parts = listOf("data: {\"error\":\"model overloaded\"}\n\n".toByteArray())) }
        assertEquals(Failure("对面出错了，等一会儿再试", "model overloaded"), hear().end.failure)
    }

    @Test fun 断了连不上不回话各说各的() = test {
        model.next { FakeModel.Reply(parts = listOf(FakeModel.event(mapOf("content" to "半句"))), isBroken = true) }
        hear().let { assertEquals("半句" to How.CUT, it.text() to it.end.how); assertEquals("半句", it.end.said.text) }
        val gone = FakeModel().also { it.close() }
        hear(route(base = gone.base)).end.let { assertEquals("连不上，看看网络和地址", it.failure!!.say) }
        assertEquals(listOf(1, 3), rests)
        assertEquals("没有这个模型，或者地址不对", hear(route(base = "不是地址")).end.failure!!.say)
        val slow = Sender(Web(timeout = 5, patience = 1).also { closeLater { it.close() } }) { rests += it }
        model.next { FakeModel.Reply(parts = emptyList(), isHeld = true) }
        rests.clear()
        model.seen.clear()
        val waited = slow.send(route(), ask()).toList()
        assertEquals(How.CUT to "等了很久，它没有回应", waited.end.let { it.how to it.failure!!.say })
        // 说到一半不吭声了，说过的留着。
        model.next { FakeModel.Reply(parts = listOf(FakeModel.event(mapOf("content" to "半句"))), isHeld = true) }
        val half = slow.send(route(), ask()).toList()
        assertEquals(Triple("半句", "半句", "等了很久，它没有回应"), Triple(half.text(), half.end.said.text, half.end.failure!!.say))
        assertEquals(2 to 0, model.seen.size to rests.size)
    }

    @Test fun 系统不让连家里的说得清楚也没发出去() = test {
        val barred = Sender(Web(mayReachLocal = { false }).also { closeLater { it.close() } }) { rests += it }
        assertEquals(LocalNetwork.BARRED, barred.send(route(base = "http://192.168.1.9:8000/v1"), ask()).toList().end.failure!!.say)
        assertEquals(emptyList(), rests)
    }

    @Test fun 名单一页页要完() = test {
        model.next { FakeModel.Reply(parts = listOf("""{"data":[{"id":"m-3","display_name":"M 3"}],"has_more":true,"last_id":"m-3"}""".toByteArray())) }
            .next { FakeModel.Reply(parts = listOf("""{"data":[{"id":"m-3"},{"id":"m-1","max_input_tokens":9000}],"has_more":false,"last_id":"m-1"}""".toByteArray())) }
        val all = sender.models(Shared.provider("anthropic")!!, model.base.removeSuffix("/v1"), "K")
        assertEquals(listOf(Model("m-3", "M 3"), Model("m-1", "m-1", 9000)), all)
        assertEquals(listOf("/v1/models?limit=1000", "/v1/models?limit=1000&after_id=m-3"), model.seen.map { it.path })
        assertEquals("K" to "2026-10-21", model.seen[0].headers.let { it["x-api-key"] to it["anthropic-version"] })
        model.fails(403, "region")
        assertEquals("密钥不对，或者没有权限：region", throws<Trouble> { sender.models(Shared.provider("custom")!!, model.base, null) }.message)
        assertNull(model.seen.last().headers["authorization"])
        model.next { FakeModel.Reply(parts = listOf("<html>请登录</html>".toByteArray())) }
        assertEquals("这个地址回的是网页，不是接口", throws<Trouble> { sender.models(Shared.provider("custom")!!, model.base, null) }.message)
    }

    @Test fun 登录页不当成回答() = test {
        model.next { FakeModel.Reply(parts = listOf("<html><body>请登录</body></html>".toByteArray())) }
        assertEquals(How.FAILED to "这个地址回的是网页，不是接口", hear().end.let { it.how to it.failure!!.say })
        model.next { FakeModel.Reply(parts = listOf("好的".toByteArray())) }
        assertEquals("它的回应看不懂", hear().end.failure!!.say)
        model.next { FakeModel.Reply(status = 302, headers = mapOf("location" to "http://127.0.0.1:1/x"), parts = emptyList()) }
        assertEquals("没有这个模型，或者地址不对", hear().end.failure!!.say)
    }

    // 选了什么，记在哪里

    @Test fun 填好了才算能用重开还记得密钥只在密钥库里() = test {
        val home = scratch()
        val secrets = Secrets()
        fun open() = Assistant(home.root, secrets, web) { rests += it }
        val one = open()
        assertNull(one.route())
        assertFalse(one.isReady())
        val provider = Shared.provider("custom")!!
        one.choose(provider)
        assertFalse(one.isReady())
        assertEquals(model.base, one.setBase(provider, " ${model.base}/chat/completions/ "))
        one.setKey(provider, " sk-mine\n")
        assertFalse(one.isReady())
        model.next { FakeModel.Reply(parts = listOf("""{"data":[{"id":"a","context_length":8192},{"id":"b"}]}""".toByteArray())) }
        one.setModel(provider, one.models(provider)[0])
        assertTrue(one.isReady())
        assertEquals("Bearer sk-mine", model.seen.last().headers["authorization"])
        assertEquals(mapOf("ai:custom ${route(base = model.base).address}" to "sk-mine"), secrets.all.toMap())
        assertTrue(home.root.walk().filter { it.isFile }.none { "sk-mine" in it.readText() })

        val again = open()
        val route = again.route()!!
        assertEquals(listOf("a", "8192", "127.0.0.1"), listOf(route.model.id, "${route.model.room}", route.host))
        assertFalse(again.isAllowed(route))
        again.allow(route)
        assertTrue(open().also { it.begin() }.isAllowed(route))
        model.says("好")
        assertNull(again.tryOut(route))
        assertEquals("只回答一个字：好", model.seen.last().messages.single()["content"])
        model.fails(402)
        assertEquals("账户里的余额不够了", again.tryOut(route)!!.say)

        // 协议、主机、端口哪样换了，密钥都不跟过去；换回来还认得。
        val home1 = model.base
        val strange = FakeModel().also { closeLater { it.close() } }
        for (base in listOf(strange.base, home1.replace("http://", "https://"), "nas.local:8000/v1", home1.replace("127.0.0.1", "localhost"))) {
            again.setBase(provider, base)
            assertFalse(again.isKeyed(provider), base)
            assertNull(again.route()!!.key, base)
        }
        assertEquals("http://nas.local:8000/v1", again.setBase(provider, "nas.local:8000/v1"))
        again.setBase(provider, strange.base)
        strange.says("好")
        again.tryOut(again.route()!!)
        assertNull(strange.seen.single().headers["authorization"])
        again.setKey(provider, "x")
        again.setBase(provider, "$home1/")
        assertEquals("sk-mine", again.route()!!.key)
        assertEquals("sk-mine", open().route()!!.key)
        again.setKey(provider, "")
        assertEquals(listOf("x"), secrets.all.values.toList())
        again.setBase(provider, strange.base)
        assertEquals("x", again.route()!!.key)
        again.setKey(provider, null)
        assertTrue(secrets.all.isEmpty() && again.choice.value.keyed.isEmpty())
        // 不用模型了，填过的都还在。
        again.rest()
        assertNull(again.route())
        assertFalse(again.isReady())
        assertTrue(again.choice.value.models.isNotEmpty() && again.choice.value.bases.isNotEmpty())
        // 地址不能改的，密钥不能没有。
        again.choose(Shared.provider("openai")!!)
        again.setModel(Shared.provider("openai")!!, Model("x", "x"))
        assertFalse(again.isReady())
        assertEquals("https://api.openai.com/v1", again.base(Shared.provider("openai")!!))
        home.file("ai.json").writeText("坏了")
        assertNull(open().route())
    }

    @Test fun 地址收拾成能用的样子() {
        assertEquals("http://192.168.1.9:8000/v1", Assistant.address("192.168.1.9:8000/v1/"))
        assertEquals("http://localhost:11434/v1", Assistant.address("localhost:11434/v1"))
        assertEquals("https://api.example.com/v1", Assistant.address("api.example.com/v1/chat/completions"))
        assertEquals("http://api.example.com/v1", Assistant.address("http://api.example.com/v1/models"))
        for (bad in listOf("", "  ", "ftp://a", "http://", "https://a b", "https://a/?q=1")) assertNull(Assistant.address(bad), bad)
        assertTrue(Assistant.isBare("http://api.example.com/v1") && !Assistant.isBare("http://127.0.0.1:11434/v1") && !Assistant.isBare("https://a/v1"))
        assertEquals("http://127.0.0.1:11434/v1".toHttpUrl().port, 11434)
    }

    @Test fun 装得少的模型写的也少() = test {
        model.says("好")
        Talk(Assistant(scratch().root, Secrets(), web) { }, library(scratch().root)).run(route(room = 8192), Talk.errand(route(room = 8192), Shared.task("polish"), "水温八十", com.welape.markio.text.Span(0, 4))).toList()
        assertEquals(2457.0, model.seen.last().body["max_tokens"])
        assertEquals(mapOf("include_usage" to true), fieldsOf(model.seen.last().body["stream_options"]))
    }
}
