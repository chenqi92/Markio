package com.welape.markio.ai

import com.welape.markio.library.Json
import com.welape.markio.text.Case
import com.welape.markio.text.Quote
import com.welape.markio.text.Ranker
import com.welape.markio.text.Span
import com.welape.markio.text.Terms
import com.welape.markio.text.ai
import com.welape.markio.text.cases
import com.welape.markio.text.fieldsOf
import com.welape.markio.text.plain
import com.welape.markio.text.texts
import java.io.File
import kotlin.math.round
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNotNull
import kotlin.test.assertTrue
import kotlin.test.fail
import org.json.JSONObject

/** `ai/` 里几端共用的数据和用例，一份不落地跑过。 */
class SharedTest {
    private val runs = mapOf<String, () -> Unit>(
        "after.json" to ::placing, "clean.json" to ::cleaning, "errors.json" to ::errors, "find.json" to ::finding, "held.json" to ::holding, "models.json" to ::models, "place.json" to ::locating,
        "request.json" to ::requests, "stream.json" to ::streams, "tidy.json" to ::tidying,
    )

    @Test fun 没有哪一份用例漏了() = assertEquals(File(ai, "cases").list()!!.sorted(), runs.keys.sorted())
    @Test fun 发出去之前的清洗() = cleaning()
    @Test fun 只发一段的照整篇认_放回去照编号() = holding()

    /** 挑着行看只为了快，认出来的和整篇跑一处不差。 */
    @Test fun 挑着行看和整篇看认出来的一样() {
        assertEquals(listOf("私钥", "网址里的密码"), Holes.rules.filter { !it.isPicky }.map { it.name })
        val texts = listOf("clean.json" to setOf("text", "out", "count"), "held.json" to setOf("text", "part", "out", "replies")).flatMap { (name, keys) -> cases("cases/$name", keys, ai).map { it.whole() } }
        val bits = texts.flatMap { it.split(Regex("(?<=[\\s:：=|])")) } + listOf("\r\n", "\n", "\r", " ", "密码", "token", "|", "：", "abc12345", "\u3000", "“", "”", "\"")
        val random = java.util.Random(11)
        val mixed = List(4_000) { List(random.nextInt(12) + 2) { bits[random.nextInt(bits.size)] }.joinToString("") }
        var count = 0
        for (rule in Holes.rules) {
            // 安卓上的正则，一组一组重复着吃的，每一遍都占地方，一行很长就满了。
            val tame = Holes.Rule.tame(rule.pattern)
            assertFalse(Regex("""\{\d+,\}|\)[*+]""").containsMatchIn(tame), "“${rule.name}”还会一直记下去：$tame")
            val (old, new) = java.util.regex.Pattern.compile(rule.pattern) to java.util.regex.Pattern.compile(tame)
            for (text in texts + mixed) {
                fun found(pattern: java.util.regex.Pattern) = pattern.matcher(text).let { matcher -> generateSequence { if (matcher.find()) (0..matcher.groupCount()).map { matcher.start(it) to matcher.end(it) } else null }.toList() }
                assertEquals(found(old), found(new), "“${rule.name}”：$text")
            }
        }
        for (text in texts + texts.map { it.replace("\n", "\r\n") } + mixed) {
            val lines = Holes.lines(text)
            for (rule in Holes.rules.filter { it.isPicky }) {
                fun found(lines: List<Holes.Line>?) = ArrayList<Holes.Hole>().also { rule.find(text, lines, it) }.map { it.start to it.end }
                assertEquals(found(null), found(lines), "“${rule.name}”：$text")
                count += found(null).size
            }
        }
        assertTrue(count > 1_000, "$count")
    }
    @Test fun 等的时候改过了那一段在哪里() = locating()
    @Test fun 放在后面放在哪一行后面() = placing()
    @Test fun 没成的时候怎么说() = errors()
    @Test fun 按字面找段落() = finding()
    @Test fun 名单() = models()
    @Test fun 请求写成什么样() = requests()
    @Test fun 流读出来是什么() = streams()
    @Test fun 去掉多说的() = tidying()

    private fun cases(name: String, vararg keys: String) = cases("cases/$name", keys.toSet(), ai).also { assertTrue(it.isNotEmpty()) }

    /** 一条对不上不耽误看别的。 */
    private fun each(some: List<Case>, check: (Case) -> Unit) {
        val bad = some.mapNotNull { one -> try { check(one); null } catch (wrong: AssertionError) { "“${one.name}”：${wrong.message}" } }
        if (bad.isNotEmpty()) fail(bad.joinToString("\n"))
    }

    private fun Case.whole() = texts(this["text"] as? List<*>)?.joinToString("") ?: text("text")

    /** 【】括着的是选的，算之前先去掉。没有的是空的。 */
    private fun picked(text: String): Pair<String, Span?> {
        val start = text.indexOf('【')
        return if (start < 0) text to null else text.replace("【", "").replace("】", "") to Span(start, text.indexOf('】') - 1)
    }

    private fun locating() = each(cases("place.json", "was", "now")) { one ->
        val (was, range) = picked(one.text("was"))
        val (now, want) = picked(one.text("now"))
        assertEquals(want, Aim.locate(was, range!!, now))
        if (want != null) assertEquals(was.substring(range.start, range.end), now.substring(want.start, want.end))
    }

    private fun placing() = each(cases("after.json", "text", "line")) { one ->
        for (isLong in listOf(false, true)) {
            val (text, range) = picked(one.text("text").let { if (isLong) it.replace("\n", "\r\n") else it })
            val at = Aim.below(text, range!!)
            assertEquals((one["line"] as Double).toInt(), text.take(at).count { it == '\n' } + 1)
            assertTrue(at == text.length || text[at] in "\r\n", "停在一行中间了")
        }
    }

    private fun holding() = each(cases("held.json", "text", "part", "out", "replies")) { one ->
        val text = one.whole()
        val part = one["part"] as String?
        val clean = Cleaned.of(text, if (part == null) Span(0, text.length) else Span.at(text.indexOf(part)).let { Span(it.start, it.start + part.length) }, isHeld = true)
        assertEquals(one.text("out"), clean.text)
        for (reply in (one["replies"] as List<*>).map(::fieldsOf)) {
            assertEquals(setOf("text", "out"), reply.keys)
            assertEquals(reply["out"], clean.restore(reply["text"] as String), reply["text"] as String)
        }
    }

    private fun cleaning() = each(cases("clean.json", "text", "out", "count")) { one ->
        val text = one.whole()
        val clean = Cleaned.of(text)
        assertEquals(one.text("out"), clean.text)
        assertEquals((one["count"] as Double).toInt(), clean.count)
        // 洗过的再洗一遍还是它；编上号的，没改过就放得回原来的字。原文里本来就有记号的分不清，不放。
        assertEquals(clean.text, Cleaned.of(clean.text).text)
        assertEquals(if (Cleaned.isSigned(text)) null else text, Cleaned.of(text, isHeld = true).let { it.restore(it.text) })
    }

    private fun errors() = each(cases("errors.json", "status", "body", "after", "tries", "say", "more", "retry", "wait")) { one ->
        val failure = Failure.of((one["status"] as Double).toInt(), one.text("body"), one["after"] as String?, (one["tries"] as Double?)?.toInt() ?: 0)
        assertEquals(Failure(one.text("say"), one["more"] as String?, (one["wait"] as Double?)?.toInt()), failure)
        assertEquals(one["retry"] == true, failure.wait != null)
    }

    private fun models() = each(cases("models.json", "provider", "url", "body", "out", "next")) { one ->
        val provider = Shared.provider(one.text("provider"))!!
        assertEquals(one.text("url"), Models.first(provider.wire, provider.base))
        val page = assertNotNull(Models.read(provider.wire, one.text("url"), Json.write(one["body"])))
        assertEquals((one["out"] as List<*>).map { it as List<*> }.map { (id, name, room) -> Model(id as String, name as String, (room as Double?)?.toInt()) }, page.models)
        assertEquals(one["next"], page.next)
    }

    private fun known(value: Map<String, Any?>, vararg keys: String) = value.also { assertTrue(keys.toSet().containsAll(it.keys), "不认识 ${it.keys - keys.toSet()}") }

    private fun requests() = each(cases("request.json", "provider", "model", "base", "key", "system", "tools", "messages", "url", "headers", "body")) { one ->
        val provider = Shared.provider(one.text("provider"))!!
        val turns = (one["messages"] as List<*>).map(::fieldsOf).map { it ->
            when (it["role"]) {
                "user" -> Turn.Asked(Cleaned.of(known(it, "role", "text")["text"] as String))
                "tool" -> Turn.Did((known(it, "role", "results")["results"] as List<*>).map(::fieldsOf).map { known(it, "id", "text", "isError"); Result(it["id"] as String, Cleaned.of(it["text"] as String), it["isError"] == true) })
                "assistant" -> {
                    known(it, "role", "from", "content", "text", "calls")
                    val from = (it["from"] as List<*>).let { from -> Source(from[0] as String, from[1] as String) }
                    if ("content" in it) Turn.Said.of(from, (it["content"] as List<*>).map(::fieldsOf)) else Turn.Said(from, it["text"] as String? ?: "", (it["calls"] as List<*>).map(::fieldsOf).map { call ->
                        known(call, "id", "name", "input", "extra")
                        Call(call["id"] as String, call["name"] as String, fieldsOf(call["input"]), fieldsOf(call["extra"]))
                    })
                }
                else -> fail("不认识 ${it["role"]}")
            }
        }
        val tools = (one["tools"] as List<*>?).orEmpty().map(::fieldsOf).map { known(it, "name", "description", "input"); Tool(it["name"] as String, it["description"] as String, fieldsOf(it["input"])) }
        val letter = Letter.of(provider, one["base"] as String? ?: provider.base, one["key"] as String? ?: "K", Ask(one.text("model"), turns, (one["system"] as String?)?.let { Cleaned.of(it) }, tools))
        assertEquals(one["url"], letter.url)
        assertEquals(one["headers"], letter.headers)
        // 多一个少一个都算错，所以写出去再读回来整个比。
        assertEquals(one["body"], plain(JSONObject(Json.write(letter.body))))
    }

    private fun streams() = each(cases("stream.json", "wire", "stream", "text", "thinking", "tools", "usage", "end", "content", "keep", "error")) { one ->
        val bytes = one.text("stream").toByteArray()
        for (size in listOf(bytes.size, 1, 7)) {
            val heard = ArrayList<Heard>()
            val reader = Reader(Wire.valueOf(one.text("wire").uppercase()), Source("甲", "乙")) { heard += it }
            for (at in bytes.indices step size) if (!reader.isOver) reader.feed(bytes.copyOfRange(at, minOf(bytes.size, at + size)))
            reader.finish()
            val end = heard.last() as Heard.End
            assertEquals(1, heard.count { it is Heard.End })
            assertEquals(one["text"] ?: "", heard.filterIsInstance<Heard.Text>().joinToString("") { it.text })
            assertEquals(one["text"] ?: "", end.said.text)
            assertEquals(one["thinking"] ?: "", heard.filterIsInstance<Heard.Thinking>().joinToString("") { it.text })
            val calls = heard.filterIsInstance<Heard.Using>().map { it.call }
            assertEquals((one["tools"] as List<*>?).orEmpty(), calls.map { call -> mapOf("id" to call.id, "name" to call.name, "input" to call.input) + if (call.extra.isEmpty()) emptyMap() else mapOf("extra" to call.extra) })
            assertEquals(one["usage"], heard.filterIsInstance<Heard.Usage>().lastOrNull()?.let { listOf(it.read.toDouble(), it.wrote.toDouble()) })
            assertEquals(one["end"], end.how.name.lowercase())
            one["content"]?.let { assertEquals(it, end.said.content) }
            one["keep"]?.let { assertEquals(it, plain(JSONObject(Json.write(end.said.keep)))) }
            assertEquals(fieldsOf(one["error"]), if (end.how == How.FAILED) mapOf("code" to end.code, "message" to end.message) else emptyMap())
        }
    }

    private fun tidying() = each(cases("tidy.json", "before", "text", "out", "isAfter")) { assertEquals(it.text("out"), Tidy.of(it.text("text"), it.text("before"), it["isAfter"] == true)) }

    private fun finding() {
        val file = fieldsOf(plain(JSONObject(File(ai, "cases/find.json").readText())))
        assertEquals(setOf("about", "solid", "terms", "passages", "asks", "quotes"), file.keys)
        fun rows(key: String, vararg keys: String) = (file[key] as List<*>).map(::fieldsOf).onEach { assertEquals(keys.toSet(), it.keys, key) }
        assertEquals(texts(file["solid"])!!.toSet(), Terms.SOLID)
        for (one in rows("terms", "text", "out")) assertEquals(texts(one["out"]), Terms.of(one["text"] as String), one["text"] as String)
        val passages = rows("passages", "title", "section", "text").map { Ranker.Passage(it["title"] as String, it["section"] as String, it["text"] as String) }
        val ranker = Ranker(passages)
        fun Double.short() = round(this * 10_000) / 10_000
        for (one in rows("asks", "question", "match", "found")) {
            val found = ranker.find(one["question"] as String, 3)
            assertEquals(one["found"], found.map { listOf(it.passage.toDouble(), it.score.short(), it.cover.short()) }, one["question"] as String)
            assertEquals(one["match"], Ranker.judge(found).name.lowercase())
        }
        for (one in rows("quotes", "passage", "question", "most", "out")) {
            val quote = Quote.of(passages[(one["passage"] as Double).toInt()].text, one["question"] as String, (one["most"] as Double).toInt())
            assertEquals(one["out"], quote.joinToString("") { if (it.isHit) "[${it.text}]" else it.text })
        }
    }

    // 数据本身

    @Test fun 数据里没有不认识的字段() {
        fun rows(file: String, key: String, top: Set<String>, keys: Set<String>) {
            val all = fieldsOf(plain(JSONObject(File(ai, file).readText())))
            assertEquals(top, all.keys, file)
            for (one in all[key] as List<*>) assertTrue(keys.containsAll(fieldsOf(one).keys), "$file 里有不认识的 ${fieldsOf(one).keys - keys}")
        }
        rows("providers.json", "providers", setOf("about", "providers", "hides"), setOf("id", "name", "wire", "base", "keys", "cn", "limitKey", "usage", "keyless", "local"))
        rows("tasks.json", "tasks", setOf("about", "system", "languages", "tasks"), setOf("id", "name", "keys", "on", "put", "say"))
        rows("tools.json", "tools", setOf("about", "system", "tools"), setOf("name", "description", "input", "writes"))
        assertEquals(File(ai, "").list()!!.filter { it.endsWith(".json") }.sorted(), listOf("providers.json", "secrets.json", "tasks.json", "tools.json"))
        rows("secrets.json", "rules", setOf("about", "rules", "columns"), setOf("name", "pattern", "hide", "needs", "stop"))
    }

    @Test fun 打进应用里的就是那几份() {
        for (name in listOf("providers.json", "secrets.json", "tasks.json", "tools.json")) assertEquals(File(ai, name).readText(), Shared::class.java.getResource("/markio/ai/$name")!!.readText())
        assertEquals(17, Shared.providers.size)
        assertEquals("max_completion_tokens", Shared.provider("openai")!!.limitKey)
        assertEquals(listOf(true, true), listOf(Shared.provider("ollama")!!.isKeyless, Shared.provider("custom")!!.isLocal))
        assertTrue(Shared.near(Shared.providers).let { near -> near.size == 8 && near.none { it.id == "openai" } })
        assertEquals("把下面这段翻译成日文。", Shared.task("translate").saying("日文").take(11))
        assertEquals("照这个要求改下面这段：写成{language}", Shared.task("ask").saying("日文", "写成{language}").substringBefore('\n'))
        assertEquals(listOf("edit_note", "append_note", "create_note"), Shared.tools.filter { it.writes }.map { it.name })
        // 名字、地址只从数据里来，代码里不写死哪一家、哪个模型。
        assertEquals(setOf(false), Shared.tools.map { it.input.isEmpty() }.toSet())
    }

    @Test fun 送出去的参数和数据里写的一字不差() {
        val letter = Letter.of(Shared.provider("openai")!!, "https://api.example", "K", Ask("m", emptyList(), tools = Shared.tools))
        val tools = (JSONObject(File(ai, "tools.json").readText())).getJSONArray("tools")
        assertEquals((0 until tools.length()).map { plain(tools.getJSONObject(it).getJSONObject("input")) }, (plain(JSONObject(Json.write(letter.body))) as Map<*, *>).let { (it["tools"] as List<*>).map { one -> fieldsOf(fieldsOf(one)["function"])["parameters"] } })
    }

}
