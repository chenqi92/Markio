package com.welape.markio.ai

import com.welape.markio.library.Bench
import com.welape.markio.library.Desk
import com.welape.markio.library.Json
import com.welape.markio.library.Proposal
import com.welape.markio.library.Secrets
import com.welape.markio.library.Trouble
import com.welape.markio.library.Web
import com.welape.markio.text.Edits
import com.welape.markio.text.Span
import com.welape.markio.text.fieldsOf
import kotlin.test.Test
import kotlin.test.assertContains
import kotlin.test.assertEquals
import kotlin.test.assertFailsWith
import kotlin.test.assertFalse
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue
import kotlinx.coroutines.flow.toList

/** 怎么问、怎么让它自己翻、说过的怎么记。对面是假装的一家，资料库是真的。 */
class TalkTest : Bench() {
    private val model = FakeModel().also { closeLater { it.close() } }
    private val assistant = Assistant(scratch().root, Secrets(), Web(timeout = 2).also { closeLater { it.close() } }) { }
    private fun route(room: Int? = null) = Route(Shared.provider("custom")!!, model.base, Model("m", "m", room), null)
    private val notes = arrayOf(
        "项目/周报.md" to "# 周报\n\n上线时间推到周三。\n\n- [ ] 写部署手册 @小林\n- [x] 订会议室\n",
        "喝的/茶.md" to "# 茶\n\n## 水温\n\n龙井八十度，岩茶一百度。\n\n#茶\n\n```server\nname: 家里\npassword: s3cret99\n```\n",
        "喝的/酒.md" to "# 酒\n\n黄酒温着喝。\n",
    )

    private suspend fun Talk.ask(chat: Chat, words: String, about: List<About> = emptyList(), isRoaming: Boolean = false, room: Int? = null): Pair<Chat, List<Heard>> {
        val prepared = prepare(route(room), chat, words, about, isRoaming)
        val speaking = Speaking(route(room).source, prepared.cites)
        val heard = speak(route(room), prepared).toList().onEach(speaking::hear)
        return chat.copy(items = chat.items + Exchange(prepared.question, speaking.answer())) to heard
    }

    private val sent get() = model.seen.joinToString("\n") { it.words }

    @Test fun 整篇带上去账号不出门() = test {
        val desk = desk(*notes)
        val talk = Talk(assistant, desk.library)
        model.says("八十度。").says("还有岩茶。")
        val (chat, _) = talk.ask(Chat(), "水温多少", listOf(About.Doc(desk.card("喝的/茶.md").id, "茶")))
        val question = chat.items[0].question
        assertEquals(1, question.hidden)
        val first = model.seen[0].messages
        assertEquals("system", first[0]["role"])
        assertContains(first[1]["content"] as String, "笔记“茶”：\n\n# 茶\n\n## 水温")
        assertContains(first[1]["content"] as String, Cleaned.ACCOUNT)
        assertTrue((first[1]["content"] as String).endsWith("\n\n水温多少"))
        // 接着问：同一篇没变过，不再给一遍，前面说过的都带着。
        talk.ask(chat, "还有呢", listOf(About.Doc(desk.card("喝的/茶.md").id, "茶")))
        val second = model.seen[1].messages
        assertEquals(listOf("system", "user", "assistant", "user"), second.map { it["role"] })
        assertEquals("八十度。" to "还有呢", second[2]["content"] to second[3]["content"])
        assertFalse("s3cret99" in sent)
    }

    @Test fun 只选了账号块里的一行也不出门() = test {
        val text = notes[1].second
        val at = text.indexOf("password")
        val desk = desk(*notes)
        model.says("看不到。")
        Talk(assistant, desk.library).ask(Chat(), "这是什么", listOf(About.Part(desk.card("喝的/茶.md").id, "茶", Span(at, at + 18))))
        assertFalse("s3cret" in sent, sent)
        assertContains(sent, "［这里有一段账号信息，没有发送］")
        model.says("好")
        Talk(assistant, desk.library).run(route(), Talk.errand(route(), Shared.task("explain"), text, Span(at + 4, at + 14))).toList()
        assertFalse("s3cret" in sent || "word: s3" in sent)
    }

    @Test fun 放不下的说有多少没给它看() = test {
        val long = (1..400).joinToString("\n") { "第${it}行，说的是一件不大不小的事。" }
        val desk = desk("长.md" to long)
        model.says("好").says("好")
        val (chat, _) = Talk(assistant, desk.library).ask(Chat(), "说了什么", listOf(About.Doc(desk.card("长.md").id, "长")), room = 2000)
        val shown = (model.seen[0].messages[1]["content"] as String)
        assertContains(shown, "第1行")
        assertFalse("第400行" in shown)
        val last = Regex("第(\\d+)行").findAll(shown).last().groupValues[1].toInt()
        assertEquals(Budget.count(long.lines().drop(last).joinToString("\n")), chat.items[0].question.unseen)
        // 接着写要看的是光标跟前的，丢的是前面的。
        val errand = Talk.errand(route(2000), Shared.task("continue"), long, Aim.range(Shared.task("continue"), long, Span.at(long.length)))
        assertTrue(errand.isTail && errand.unseen > 0 && errand.range.end == long.length && errand.seen.text.endsWith(long.takeLast(20)))
        assertEquals(Budget.count(long.take(errand.range.start)), errand.unseen)
        assertEquals(5 to 60_000, Budget.weigh("茶abcd efg") + 2 to Budget.room(null))
    }

    @Test fun 问整个库带编号没写过就不发() = test {
        val desk = desk(*notes)
        val talk = Talk(assistant, desk.library)
        model.says("龙井八十度。[1]还有别的[7]。")
        val (chat, _) = talk.ask(Chat(), "龙井的水温多少", listOf(About.All))
        val answer = chat.items[0].answer
        assertEquals("茶", answer.cites[0].name)
        assertContains(model.seen[0].messages[0]["content"] as String, "[3]")
        assertContains(model.seen[0].messages[1]["content"] as String, "[1] 茶 · 水温\n")
        assertEquals("龙井八十度。[\\[1\\]](cite:1)还有别的。", Citations.mark(answer.text, answer.cites))
        val cite = answer.cites[0]
        assertContains(desk.library.open(cite.doc).text.substring(cite.range.start, cite.range.end), "龙井八十度")
        assertNull(talk.prepare(route(), Chat(), "指纹解锁支持吗", listOf(About.All), false).ask)
        assertNull(talk.prepare(route(), Chat(), "龙井的水温多少", listOf(About.Folder(desk.place, "项目", "项目")), false).ask)
        assertNotNull(talk.prepare(route(), Chat(), "龙井的水温多少", listOf(About.Tag("茶")), false).ask)
        assertEquals(1, model.seen.size)
    }

    @Test fun 自己翻笔记一轮轮来结果也洗过() = test {
        val desk = desk(*notes)
        model.calls("search_notes" to mapOf("query" to "龙井水温"), "list_tags" to emptyMap(), words = "我找找")
            .calls("read_note" to mapOf("path" to "喝的/茶")).says("八十度，见 [[喝的/茶]]。")
        val (chat, heard) = Talk(assistant, desk.library).ask(Chat(), "水温多少", isRoaming = true)
        assertEquals(listOf("找“龙井水温”", "看了标签", "读“茶”"), heard.filterIsInstance<Heard.Step>().map { it.what })
        val answer = chat.items[0].answer
        assertEquals("我找找\n\n八十度，见 [[喝的/茶]]。", answer.text)
        assertEquals(52 to 19, answer.read to answer.wrote)
        assertEquals(5, answer.turns.size)
        val results = model.seen[1].messages.filter { it["role"] == "tool" }
        assertEquals(listOf("c0", "c1"), results.map { it["tool_call_id"] })
        assertContains(results[0]["content"] as String, "喝的/茶.md，“水温”，第 5 行\n水温\n龙井八十度")
        assertEquals("#茶 1 篇", results[1]["content"])
        val read = model.seen[2].messages.last()["content"] as String
        assertContains(read, "喝的/茶.md，第 1 到 13 行，共 13 行\n\n# 茶\n\n## 水温")
        assertContains(read, Cleaned.ACCOUNT)
        assertFalse("s3cret99" in sent)
        // 存下来再读，接着问的时候工具那几轮都还在。
        val again = assertNotNull(Chats.read(Chats.written(chat)))
        model.says("嗯")
        Talk(assistant, desk.library).ask(again, "好", isRoaming = true)
        assertEquals(listOf("system", "user", "assistant", "tool", "tool", "assistant", "tool", "assistant", "user"), model.seen.last().messages.map { it["role"] })
    }

    @Test fun 要改的只提出来说不清的不提() = test {
        val desk = desk(*notes, "重.md" to "茶\n茶\n")
        model.calls(
            "edit_note" to mapOf("path" to "项目/周报.md", "old" to "推到周三", "new" to "推到周五"), "edit_note" to mapOf("path" to "重", "old" to "茶", "new" to "酒"),
            "edit_note" to mapOf("path" to "项目/周报.md", "old" to "没有这句", "new" to "x"), "append_note" to mapOf("path" to "喝的/酒", "text" to "- 花雕"),
            "create_note" to mapOf("path" to "会议/复盘", "text" to "# 复盘"), "create_note" to mapOf("path" to "喝的/茶.md", "text" to "x"),
            "append_note" to mapOf("path" to "喝的/酒", "text" to "密码是 ${Cleaned.SECRET}"), "delete_note" to mapOf("path" to "喝的/酒"), "create_note" to mapOf("path" to "../外面", "text" to "x"),
        ).says("提了三处。")
        val (chat, _) = Talk(assistant, desk.library).ask(Chat(), "改一下", isRoaming = true)
        val results = model.seen[1].messages.filter { it["role"] == "tool" }.map { it["content"] as String }
        assertEquals(listOf(0, 3, 4), results.indices.filter { results[it].startsWith("已经摆给他看了") })
        assertContains(results[1], "不止一处")
        assertContains(results[2], "没有这几个字")
        assertContains(results[5], "已经有")
        val changes = chat.items[0].answer.proposals.map { it.change }
        assertEquals(listOf(Proposal.Edit::class, Proposal.Append::class, Proposal.Create::class), changes.map { it::class })
        assertEquals("会议/复盘.md", changes[2].path)
        // 提出来的时候一个字都没写。
        assertEquals(notes[0].second, desk.folder.text("项目/周报.md"))
        assertNull(desk.folder.text("会议/复盘.md"))

        val done = desk.library.carryOut(changes)
        assertEquals(3, done.count)
        assertContains(desk.folder.text("项目/周报.md")!!, "推到周五")
        assertEquals("# 酒\n\n黄酒温着喝。\n\n- 花雕\n", desk.folder.text("喝的/酒.md"))
        assertEquals("# 复盘", desk.folder.text("会议/复盘.md"))
        assertTrue(desk.library.history(desk.card("项目/周报.md").id).any { it.text == notes[0].second })
        val back = desk.library.undo(done)
        assertEquals(3 to 0, back.count to back.skipped.size)
        assertEquals(notes[0].second to notes[2].second, desk.folder.text("项目/周报.md") to desk.folder.text("喝的/酒.md"))
        assertNull(desk.folder.text("会议/复盘.md"))
    }

    @Test fun 单子对不上的跳过说为什么() = test {
        val desk = desk("甲.md" to "一\r\n二\r\n", "乙.md" to "三")
        val (one, two) = desk.card("甲.md") to desk.card("乙.md")
        desk.edit("乙.md", "四")
        val done = desk.library.carryOut(listOf(
            Proposal.Edit(one.place, one.path, one.id, "一\n二", "一\n改过\n二"), Proposal.Append(one.place, one.path, one.id, "三\n四"), Proposal.Edit(two.place, two.path, two.id, "三", "五"), Proposal.Create(two.place, "乙.md", "x"),
        ))
        assertEquals("一\r\n改过\r\n二\r\n\r\n三\r\n四\r\n", desk.folder.text("甲.md"))
        assertEquals("四", desk.folder.text("乙.md"))
        assertEquals(listOf("乙.md" to "后来又改过", "乙.md" to "已经有同名的了"), done.skipped.map { it.path to it.why })
        assertEquals(listOf(0, 1) to listOf(2, 3), done.changed.map { it.at } to done.skipped.map { it.at }, "说不清是单子上的第几处")
        // 同一篇的两处，倒着退得回去。
        val back = desk.library.undo(done)
        assertEquals("一\r\n二\r\n", desk.folder.text("甲.md"))
        // 再重做、再撤销，一处都不落下。
        val redone = desk.library.undo(back)
        assertEquals(2 to 0, redone.changed.size to redone.skipped.size)
        assertEquals("一\r\n改过\r\n二\r\n\r\n三\r\n四\r\n", desk.folder.text("甲.md"))
        assertEquals(emptyList(), desk.library.undo(redone).skipped)
        assertEquals("一\r\n二\r\n", desk.folder.text("甲.md"))
        val made = desk.library.carryOut(listOf(Proposal.Create(two.place, "新/丙.md", "五")))
        desk.edit("新/丙.md", "人又写了")
        assertEquals("后来又改过", desk.library.undo(made).skipped.single().why)
        assertEquals("人又写了", desk.folder.text("新/丙.md"))
        desk.library.setReadOnly(desk.place, true)
        assertContains(desk.library.carryOut(listOf(Proposal.Create(two.place, "丁.md", "六"))).skipped.single().why, "只看不改")
    }

    @Test fun 翻不完就收住() = test {
        val desk = desk(*notes)
        repeat(17) { model.calls("list_tags" to emptyMap()) }
        val (chat, heard) = Talk(assistant, desk.library).ask(Chat(), "翻", isRoaming = true)
        assertEquals(17, model.seen.size)
        assertEquals(15, heard.count { it is Heard.Step })
        assertEquals(How.LONG, chat.items[0].answer.how)
        assertContains(model.seen.last().words, "翻得够多了")
        // 装不下了也收住。
        model.seen.clear()
        val big = desk("大.md" to "字".repeat(3000))
        repeat(2) { model.calls("read_note" to mapOf("path" to "大")) }
        model.says("就这些")
        Talk(assistant, big.library).ask(Chat(), "翻", isRoaming = true, room = 2000)
        assertContains(model.seen.last().words, "读得太多")
    }

    @Test fun 让接着发就原样接着发一次() = test {
        val desk = desk(*notes)
        val theirs = Route(Shared.provider("anthropic")!!, model.base.removeSuffix("/v1"), Model("m", "m"), "K")
        fun part(words: String, why: String) = FakeModel.Reply(parts = listOf(
            """data: {"type":"content_block_start","index":0,"content_block":{"type":"text","text":"$words"}}""", """data: {"type":"content_block_stop","index":0}""",
            """data: {"type":"message_delta","delta":{"stop_reason":"$why"},"usage":{"output_tokens":3}}""", """data: {"type":"message_stop"}""",
        ).map { "$it\n\n".toByteArray() })
        model.next { part("等等", "pause_turn") }.next { part("好了", "pause_turn") }
        val talk = Talk(assistant, desk.library)
        val prepared = talk.prepare(theirs, Chat(), "问", emptyList(), false)
        val heard = talk.speak(theirs, prepared).toList()
        assertEquals("等等好了", heard.filterIsInstance<Heard.Text>().joinToString("") { it.text })
        // 又要停一次的，还没说完，不当成说完了。
        assertEquals(How.LONG, (heard.last() as Heard.End).how)
        assertEquals(listOf("user", "assistant"), model.seen[1].messages.map { it["role"] })
        assertEquals(6, heard.filterIsInstance<Heard.Usage>().last().wrote)
    }

    // 复查以后补的

    private val secret = arrayOf(
        "家里/表.md" to "# 路由器\n\n| 名称 | 登录密码 |\n| --- | --- |\n| 书房路由器 | Kx7mQ2 |\n\n客厅路由器在柜子里。\n",
        "家里/钥匙.md" to "# 钥匙\n\n书房路由器的钥匙：\n\n-----BEGIN OPENSSH PRI" + "VATE KEY-----\nabcdefg\n\nhijklmn 书房路由器\n-----END OPENSSH PRI" + "VATE KEY-----\n\n- [ ] 换密码：abc12345\n",
    )
    private val leaks = listOf("Kx7mQ2", "abcdefg", "hijklmn", "abc12345")

    @Test fun 从索引里拿出来的也照整篇洗过() = test {
        val desk = desk(*secret)
        val talk = Talk(assistant, desk.library)
        model.says("在柜子里")
        val (all, _) = talk.ask(Chat(), "书房路由器的密码是什么", listOf(About.All))
        assertContains(sent, "书房路由器")
        for (leak in leaks) assertFalse(leak in sent, "“$leak”发出去了：$sent")
        assertTrue(all.items[0].question.hidden >= 2, "${all.items[0].question.hidden}")
        // 本机上给人看的摘录还是原文。
        assertContains(desk.library.answers("书房路由器 Kx7mQ2", com.welape.markio.library.Scope.All, 6).found.joinToString { it.text }, "Kx7mQ2")

        model.seen.clear()
        model.calls("search_notes" to mapOf("query" to "书房路由器"), "read_note" to mapOf("path" to "家里/钥匙"), "list_tasks" to emptyMap(), "read_note" to mapOf("path" to "家里/表")).says("好")
        val (chat, heard) = talk.ask(Chat(), "找找", isRoaming = true)
        for (leak in leaks) assertFalse(leak in sent, "“$leak”发出去了：$sent")
        assertContains(sent, "换密码")
        // 工具翻出来的有几处没发，也要说。
        val answer = chat.items[0].answer
        assertTrue(heard.filterIsInstance<Heard.Step>().all { it.hidden > 0 }, "$heard")
        assertEquals(heard.filterIsInstance<Heard.Step>().sumOf { it.hidden }, answer.hidden)
        assertEquals(answer.hidden, Chats.read(Chats.written(chat))!!.items[0].answer.hidden)
    }

    @Test fun 找到的一段整段发出去不截短() = test {
        val long = "密码的事：" + "这一段写得很长，" .repeat(30) + "龙井放在书房。"
        val desk = desk("长.md" to "# 长\n\n$long\n")
        model.says("书房")
        Talk(assistant, desk.library).ask(Chat(), "龙井放在哪里", listOf(About.All))
        assertContains(model.seen[0].messages.last()["content"] as String, long)
    }

    @Test fun 等点头的时候正文变了照开始那一刻的整篇洗() = test {
        val was = notes[1].second
        val desk = desk(*notes)
        val at = was.indexOf("name: 家里")
        val part = About.Part(desk.card("喝的/茶.md").id, "茶", Span(at, was.indexOf("s3cret99") + 8), was)
        model.says("好")
        // 前面又加了一大段，围栏也拆了：位置、认账号块都还照选的那一刻。
        val prepared = Talk(assistant, desk.library).prepare(route(), Chat(), "这是什么", listOf(part), false) { "新写的\n".repeat(20) + was.replace("```server", "") }
        Talk(assistant, desk.library).speak(route(), prepared).toList()
        assertFalse("s3cret" in sent, sent)
        assertContains(sent, Cleaned.ACCOUNT)
    }

    @Test fun 一篇很长的再问上一问一答还在() = test {
        val long = (1..400).joinToString("\n") { "第${it}行，说的是一件不大不小的事。" }
        val desk = desk("长.md" to long)
        val talk = Talk(assistant, desk.library)
        val about = listOf(About.Doc(desk.card("长.md").id, "长"))
        val (first, next) = "头一答" + "，还有些话".repeat(20) to "第二答" + "，还有些话".repeat(20)
        model.says(first).says(next).says("第三答")
        val (one, _) = talk.ask(Chat(), "头一问", about, room = 2000)
        val (two, _) = talk.ask(one, "第二问", about, room = 2000)
        val second = model.seen[1].messages
        assertEquals(listOf("头一问", first), second.drop(1).take(2).map { it["content"] })
        assertTrue((second.last()["content"] as String).let { it.startsWith("笔记“长”：") && it.endsWith("第二问") })
        assertEquals(1, Regex("第1行").findAll(second.joinToString { "${it["content"]}" }).count(), "正文只带一遍")
        assertEquals(0, two.items[1].question.dropped)
        assertTrue(Budget.weigh(second.drop(1).joinToString("") { "${it["content"]}" }) <= Budget.room(2000))
        val (three, _) = talk.ask(two, "第三问", about, room = 2000)
        assertEquals(listOf("头一问", first, "第二问", next), model.seen[2].messages.drop(1).dropLast(1).map { it["content"] })
        assertEquals(0, three.items[2].question.dropped)
        // 存过再读，分得清哪些是正文、哪些是问的话。
        assertEquals(two.items.map { it.question.given }, Chats.read(Chats.written(two))!!.items.map { it.question.given })
        assertTrue(two.items.all { it.question.given > 0 })
    }

    @Test fun 重来照那时候发的原样() = test {
        val desk = desk(*notes)
        val talk = Talk(assistant, desk.library)
        val text = notes[1].second
        val at = text.indexOf("龙井")
        model.says("八十度").says("八十度[1]")
        val (chat, _) = talk.ask(Chat(), "说的什么", listOf(About.Part(desk.card("喝的/茶.md").id, "茶", Span(at, at + 5), text)))
        // 问整个库的，编号还对得上那几段。
        val (all, _) = talk.ask(Chat(), "龙井水温多少", listOf(About.All))
        assertEquals(all.items[0].answer.cites, talk.again(route(), Chat(), all.items[0], false)!!.cites)
        // 重开过，正文也改没了。
        model.says("还是八十度")
        val old = Chats.read(Chats.written(chat))!!
        desk.edit("喝的/茶.md", "# 茶\n")
        val again = assertNotNull(talk.again(route(), old.copy(items = emptyList()), old.items[0], isRoaming = false))
        talk.speak(route(), again).toList()
        assertEquals(model.seen[0].messages, model.seen[2].messages)
        assertEquals(chat.items[0].question.copy(date = again.question.date), again.question)
        assertNull(talk.again(route(), Chat(), Exchange(Question("没发过"), Answer()), false))
        assertNull(talk.again(route(20), Chat(), old.items[0], false), "换了个小的，装不下")
    }

    @Test fun 翻满了接着说带着读过的和工具() = test {
        val desk = desk(*notes)
        val talk = Talk(assistant, desk.library)
        repeat(17) { model.calls("read_note" to mapOf("path" to "喝的/酒")) }
        val (chat, _) = talk.ask(Chat(), "翻", isRoaming = true)
        val last = chat.items[0]
        assertTrue(last.canGoOn && last.isTooled)
        assertEquals("", last.answer.text)
        model.says("黄酒温着喝")
        talk.ask(Chats.read(Chats.written(chat))!!, "接着说", isRoaming = last.isTooled)
        val seen = model.seen.last()
        assertEquals(16, seen.messages.count { it["role"] == "tool" })
        assertContains(seen.words, "黄酒温着喝")
        assertTrue("tools" in seen.body)
        assertFalse(seen.messages.any { it["role"] == "assistant" && it["content"] == null && it["tool_calls"] == null }, "空的一句")
        // 一个字都没有，也没有做完的一轮：没有能接着的。
        assertFalse(Exchange(Question("问"), Answer(how = How.LONG)).canGoOn)
        assertTrue(Exchange(Question("问"), Answer("半句", how = How.LONG)).canGoOn)
        // 读过的太多，留得下的是最近几轮。
        model.seen.clear()
        val big = desk("大.md" to (1..300).joinToString("\n") { "第${it}行，不长不短的一句话。" })
        val busy = Talk(assistant, big.library)
        repeat(17) { model.calls("read_note" to mapOf("path" to "大", "from" to it * 15 + 1)) }
        val (full, _) = busy.ask(Chat(), "翻", isRoaming = true, room = 20_000)
        model.says("好")
        busy.ask(full, "接着说", isRoaming = true, room = 20_000)
        val kept = model.seen.last().messages.filter { it["role"] == "tool" }
        assertTrue(kept.size in 1..15, "${kept.size}")
        assertEquals(model.seen[16].messages.last { it["role"] == "tool" }["content"], kept.last()["content"])
    }

    @Test fun 出错断了的那一次工具一个都不做() = test {
        val desk = desk(*notes)
        fun call(why: String?) = listOf(FakeModel.event(mapOf("tool_calls" to listOf(mapOf("index" to 0, "id" to "c0", "type" to "function", "function" to mapOf("name" to "list_tags", "arguments" to "{}"))))), "data: $why\n\n".toByteArray())
        for (why in listOf("{\"error\":\"busy\"}", "")) {
            model.seen.clear()
            model.next { FakeModel.Reply(parts = call(why), isBroken = why.isEmpty()) }
            val (chat, heard) = Talk(assistant, desk.library).ask(Chat(), "有哪些标签", isRoaming = true)
            assertEquals(if (why.isEmpty()) How.CUT else How.FAILED, chat.items[0].answer.how)
            assertTrue(heard.none { it is Heard.Using || it is Heard.Step || it is Heard.Kept }, "$heard")
            assertTrue(chat.items[0].answer.turns.isEmpty())
            assertEquals(1, model.seen.size)
        }
    }

    @Test fun 想的只在一轮工具里还给同一家同一个() = test {
        val desk = desk(*notes)
        val talk = Talk(assistant, desk.library)
        model.next { FakeModel.Reply(parts = listOf(FakeModel.event(mapOf("reasoning_content" to "先看")), FakeModel.event(mapOf("reasoning_content" to "标签")), FakeModel.event(mapOf("tool_calls" to listOf(mapOf("index" to 0, "id" to "c0", "type" to "function", "function" to mapOf("name" to "list_tags", "arguments" to "{}")))))) + FakeModel.end("tool_calls", null)) }
            .next { FakeModel.Reply(parts = listOf(FakeModel.event(mapOf("reasoning_content" to "想好了")), FakeModel.event(mapOf("content" to "一个标签"))) + FakeModel.end("stop", null)) }.says("好")
        val (chat, _) = talk.ask(Chat(), "有哪些标签", isRoaming = true)
        fun thoughts(at: Int) = model.seen[at].messages.mapNotNull { it["reasoning_content"] }
        assertEquals(listOf<Any>("先看标签"), thoughts(1))
        talk.ask(chat, "还有呢", isRoaming = true)
        assertEquals(emptyList(), thoughts(2))
        val turns = listOf(Turn.Asked(Cleaned.of("问"))) + chat.items[0].answer.turns.dropLast(1)
        fun kept(model: String) = Json.write(Letter.of(Shared.provider("custom")!!, "https://a", null, Ask(model, turns)).body)
        assertTrue("先看标签" in kept("m") && "先看标签" !in kept("别的"))
    }

    @Test fun 太长的接着写藏掉的说得出也换得回来() {
        val long = (1..400).joinToString("\n") { "第${it}行，说的是一件不大不小的事。" } + "\n密码：abc12345\n末尾一句"
        val errand = Talk.errand(route(1000), Shared.task("continue"), long, Aim.range(Shared.task("continue"), long, Span.at(long.length)))
        assertTrue(errand.unseen > 0)
        assertEquals(1, errand.seen.count)
        assertFalse("abc12345" in errand.seen.text)
        assertEquals("密码还是abc12345", errand.seen.restore("密码还是${Cleaned.SECRET}"))
        // 只看的不编号，要放回去的编。
        val two = "密码：abc12345\n口令：abc12345"
        assertContains(Talk.errand(route(), Shared.task("explain"), two, Span(0, two.length)).seen.text, Cleaned.SECRET)
        assertContains(Talk.errand(route(), Shared.task("polish"), two, Span(0, two.length)).seen.text, "［像是密钥 2，没有发送］")
    }

    // 带着什么去问，重来、接着说、重开以后还是它

    private fun results(at: Int) = model.seen[at].messages.filter { it["role"] == "tool" }.map { it["content"] as String }

    /** 带着文件夹、标签的，自己翻也只在那里面，和一起带着的那几篇里翻。 */
    @Test fun 带着文件夹的自己翻也只翻那里面() = test {
        val desk = desk(*notes, "日记/2026.md" to "# 2026\n\n上线时间我记着呢。#茶 #私事\n")
        val talk = Talk(assistant, desk.library)
        fun look() = model.calls(
            "list_notes" to emptyMap(), "read_note" to mapOf("path" to "项目/周报"), "search_notes" to mapOf("query" to "上线时间"), "list_tasks" to emptyMap(), "list_tags" to emptyMap(),
            "append_note" to mapOf("path" to "日记/2026", "text" to "x"), "list_notes" to mapOf("folder" to "日记"), "read_note" to mapOf("path" to "喝的/茶"),
        ).says("好")
        val folder = About.Folder(desk.place, "喝的", "喝的")
        look()
        val (chat, _) = talk.ask(Chat(), "整理一下", listOf(folder), isRoaming = true)
        val (list, read, found, tasks, tags) = results(1)
        assertEquals("喝的/", list)
        assertTrue(read.startsWith("没有"), read)
        assertTrue(found.startsWith("没有"), found)
        assertEquals("没有没做完的", tasks)
        assertEquals("#茶 1 篇", tags)
        assertTrue(results(1)[5].startsWith("没有"), results(1)[5])
        assertFalse("2026" in results(1)[6])
        assertContains(results(1)[7], "龙井八十度")
        for (words in listOf("推到周三", "部署手册", "我记着呢", "私事")) assertFalse(words in sent, "没带上的也发出去了：$words")

        // 一起带着的那一篇也翻得到、改得了；别的还是没有。
        model.seen.clear()
        look()
        talk.ask(Chat(), "整理一下", listOf(folder, About.Doc(desk.card("项目/周报.md").id, "周报")), isRoaming = true)
        assertContains(results(1)[0], "项目/")
        assertContains(results(1)[1], "推到周三")
        assertContains(results(1)[3], "部署手册")
        assertFalse("我记着呢" in sent)

        // 标签也一样。只带一篇、什么都没带、带着整个库的，都能翻。
        model.seen.clear()
        look()
        talk.ask(Chat(), "整理一下", listOf(About.Tag("私事")), isRoaming = true)
        assertEquals("日记/", results(1)[0])
        assertFalse("推到周三" in sent || "龙井" in sent, sent)
        for (about in listOf(emptyList(), listOf(About.All), listOf(About.Doc(desk.card("喝的/酒.md").id, "酒")))) {
            model.seen.clear()
            look()
            talk.ask(Chat(), "整理一下", about, isRoaming = true)
            assertContains(results(1)[1], "推到周三")
        }

        // 重来用的是同一个范围。
        model.seen.clear()
        look()
        talk.speak(route(), assertNotNull(talk.again(route(), Chat(), Chats.read(Chats.written(chat))!!.items[0], isRoaming = true))).toList()
        assertTrue(results(1)[1].startsWith("没有"), results(1)[1])
    }

    @Test fun 前面用过工具这次不许再用的写明白() = test {
        val desk = desk(*notes)
        val talk = Talk(assistant, desk.library)
        model.calls("list_tags" to emptyMap()).says("一个").says("好").says("好")
        val (chat, _) = talk.ask(Chat(), "有哪些标签", isRoaming = true)
        assertFalse("tool_choice" in model.seen.last().body)
        talk.ask(chat, "还有呢")
        val last = model.seen.last()
        assertTrue(last.messages.any { it["role"] == "tool" })
        assertTrue("tools" in last.body, "有工具的记录，却没有工具的单子")
        assertEquals("none", last.body["tool_choice"])
        talk.ask(Chat(), "问")
        assertFalse("tools" in model.seen.last().body || "tool_choice" in model.seen.last().body)
        // 不许用还是用了的，收住，不去做。
        model.calls("list_tags" to emptyMap(), words = "我看看")
        val (_, heard) = talk.ask(chat, "再看看")
        assertEquals(How.LONG, (heard.last() as Heard.End).how)
        assertTrue(heard.none { it is Heard.Step })
        val theirs = Route(Shared.provider("anthropic")!!, "https://a", Model("m", "m"), "K")
        val body = Letter.of(theirs.provider, theirs.base, "K", talk.prepare(route(), chat, "还有呢", emptyList(), false).ask!!).body
        assertEquals(mapOf("type" to "none"), body["tool_choice"])
        assertTrue("tools" in body)
    }

    /** 正文在前面给过、这一问没有再给的，换了小的再重来，要重新带上。 */
    @Test fun 换成小的再重来正文重新带上() = test {
        val long = (1..400).joinToString("\n") { "第${it}行，说的是一件不大不小的事。" }
        val desk = desk("长.md" to long)
        val talk = Talk(assistant, desk.library)
        val about = listOf(About.Doc(desk.card("长.md").id, "长"))
        model.says("头一答").says("第二答")
        val (one, _) = talk.ask(Chat(), "头一问", about)
        val (two, _) = talk.ask(one, "第二问", about)
        assertEquals(0, two.items[1].question.given)
        assertNotNull(talk.again(route(), one, two.items[1], false), "还装得下的，照原样")
        assertNull(talk.again(route(2000), one, two.items[1], false), "请求里一个字的笔记都没有")
        assertNull(talk.again(route(2000), one, Chats.read(Chats.written(two))!!.items[1], false))
    }

    /** “自己说要怎么改”里写的新密码：和原文的一起编号，放回去的不能是旧的那个。 */
    @Test fun 要求里写的密码和原文的一起编号() = test {
        val task = Shared.task("ask")
        fun asked(errand: Errand) = (errand.ask.turns.single() as Turn.Asked).text.text
        val text = "家里 WiFi 密码：old-pass-88"
        val both = Talk.errand(route(), task, text, Span(0, text.length), words = "把密码改成 tea-2026-home")
        assertFalse("tea-2026" in asked(both) || "old-pass" in asked(both), asked(both))
        assertEquals(listOf("1", "2"), Regex("像是密钥 (\\d)").findAll(asked(both)).map { it.groupValues[1] }.toList())
        assertNull(both.seen.restore("家里 WiFi 密码：${Cleaned.SECRET}"), "说不清是哪一个的，放回了旧的")
        assertNull(both.seen.restore("家里 WiFi 密码：［像是密钥 1，没有发送］"), "原文的那一处没了")
        assertEquals("$text，换成tea-2026-home", both.seen.restore("家里 WiFi 密码：［像是密钥 2，没有发送］，换成［像是密钥 1，没有发送］"))
        assertEquals(text, both.seen.restore(both.seen.text))
        val short = "登录方式：短信"
        val one = Talk.errand(route(), task, short, Span(0, short.length), words = "后面加上密码 tea-2026-home")
        assertEquals("$short，密码 tea-2026-home", one.seen.restore("$short，密码 ${Cleaned.SECRET}"))
        assertEquals(short, one.seen.restore(short), "要求里的可以不在")
        assertEquals(2 to 1, both.hidden to one.hidden)
        // 没有写要求的几件，还是照原来的编。
        assertEquals("$text", Talk.errand(route(), Shared.task("polish"), text, Span(0, text.length)).seen.restore("家里 WiFi 密码：${Cleaned.SECRET}"))
    }

    /** 前面附着的正文装不下了，要说有几次；这次又给了一遍的不算。 */
    @Test fun 前面附着的正文没带上的说得出几次() = test {
        fun long(name: String) = (1..60).joinToString("\n") { "$name 第${it}行，说的是一件不大不小的事。" }
        val desk = desk("甲.md" to long("甲"), "乙.md" to long("乙"), "短.md" to "一句话")
        val talk = Talk(assistant, desk.library)
        suspend fun of(name: String) = listOf(About.Doc(desk.card("$name.md").id, name))
        repeat(5) { model.says("好") }
        val (one, _) = talk.ask(Chat(), "头一问", of("甲"), room = 2500)
        val (two, _) = talk.ask(one, "第二问", of("乙"), room = 2500)
        assertEquals(0 to 1, two.items[1].question.let { it.dropped to it.bare })
        assertFalse("甲 第1行" in model.seen.last().words)
        assertEquals(1, Chats.read(Chats.written(two))!!.items[1].question.bare)
        val (three, _) = talk.ask(two, "第三问", of("乙"), room = 2500)
        assertEquals(0 to 1, three.items[2].question.let { it.given to it.bare })
        // 同一篇装不下整份的，每次都重新给一截，不算没带上。
        val (again, _) = talk.ask(one, "第二问", of("甲"), room = 1000)
        assertTrue(again.items[1].question.unseen > 0)
        assertEquals(0, again.items[1].question.bare)
        // 都装得下的，没有要说的。
        assertEquals(0, talk.prepare(route(), two, "再问", emptyList(), false).question.bare)
    }

    /** 太长断了接着说：正文还在前面的不再给，被挤掉了的重新带一截，也不拿“接着说”去找。 */
    @Test fun 接着说的时候正文还在() = test {
        val long = (1..400).joinToString("\n") { "第${it}行，说的是一件不大不小的事。" }
        val desk = desk("长.md" to long, *notes)
        val talk = Talk(assistant, desk.library)
        val about = listOf(About.Doc(desk.card("长.md").id, "长"))
        suspend fun more(chat: Chat, room: Int? = null, isRoaming: Boolean = false): Prepared = talk.prepare(route(room), chat, "接着说", chat.items.last().question.from, isRoaming, isMore = true)
        model.says("说到一半", why = "length")
        val (one, _) = talk.ask(Chat(), "整篇翻译", about)
        val next = more(Chats.read(Chats.written(one))!!)
        assertEquals(0, next.question.given)
        assertEquals(emptyList(), next.question.about)
        // 接了又接的，还是头一问里的那一份。
        val two = one.copy(items = one.items + Exchange(next.question, Answer("又一半", how = How.LONG, turns = listOf(Turn.Said(route().source, "又一半")))))
        assertEquals(0, more(two).question.given)
        assertEquals(1, Regex("第1行").findAll(more(two).ask!!.turns.joinToString { (it as? Turn.Asked)?.text?.text.orEmpty() }).count())
        for (chat in listOf(one, two)) {
            val short = more(chat, room = 2000)
            val asked = (short.ask!!.turns.last() as Turn.Asked).text.text
            assertTrue(asked.startsWith("笔记“长”：\n\n第1行") && asked.endsWith("\n\n接着说"), asked.take(60))
            assertTrue(short.question.unseen > 0)
            assertEquals(listOf("长") to 0, short.question.about to short.question.bare)
        }
        // 问整个库的，不拿“接着说”再找一遍；自己翻的还在原来的范围里。
        model.says("八十度[1]，还有", why = "length")
        val (all, _) = talk.ask(Chat(), "龙井的水温多少", listOf(About.Folder(desk.place, "喝的", "喝的")))
        val rest = more(all, isRoaming = true)
        assertEquals("接着说" to emptyList<Cite>(), (rest.ask!!.turns.last() as Turn.Asked).text.text to rest.cites)
        model.calls("read_note" to mapOf("path" to "项目/周报")).says("好")
        talk.speak(route(), rest).toList()
        assertTrue(results(model.seen.lastIndex)[0].startsWith("没有"))
    }

    /** 当时带着的跟着对话走。里面只有洗过的字，没洗过的整篇一个字都不落盘。 */
    @Test fun 当时带着的存得下来整篇不存() = test {
        val desk = desk(*notes)
        val talk = Talk(assistant, desk.library)
        val text = notes[1].second
        val card = desk.card("喝的/茶.md")
        val part = About.Part(card.id, "茶", Span(text.indexOf("name"), text.indexOf("s3cret99") + 8), text)
        val about = listOf(About.Doc(desk.card("喝的/酒.md").id, "酒"), part, About.Folder(desk.place, "喝的", "喝的"), About.Tag("茶"))
        model.says("好")
        val (chat, _) = talk.ask(Chat(), "龙井水温多少", about)
        val kept = Chats.written(chat)
        assertFalse("s3cret99" in kept || "岩茶一百度。\\n\\n#茶" in kept, kept)
        val same = Chats.read(kept)!!.items[0].question
        val from = assertNotNull(same.from)
        assertEquals(chat.items[0].question.from, from)
        assertEquals(about.map { it.label }, from.map { it.label })
        assertEquals(null to Cleaned.ACCOUNT, (from[1] as About.Part).let { it.whole to it.sent })
        // 装不下原样的，照当时带着的重新备，选中的还是那几个字，不会变成整篇。
        val only = talk.prepare(route(), Chat(), "这是什么", listOf(from[1]), false)
        assertEquals("“茶”里选中的一段：\n\n${Cleaned.ACCOUNT}\n\n这是什么", only.question.sent)
        assertEquals(1, only.question.hidden)
        // 当时的不在了，说一声，不发。
        desk.library.trash(desk.card("喝的/酒.md").id)
        assertContains(assertFailsWith<Trouble> { talk.prepare(route(), Chat(), "问", listOf(from[0]), false) }.message, "“酒”不在了")
        for (gone in listOf(About.Folder(desk.place, "没了", "没了"), About.Tag("没了"))) for (isRoaming in listOf(true, false)) {
            assertContains(assertFailsWith<Trouble> { talk.prepare(route(), Chat(), "问", listOf(gone), isRoaming) }.message, "没有笔记了")
        }
        assertEquals(1, model.seen.size)

        val all = about + About.All
        assertEquals(all.filter { it !== part }, Carried.read(Carried.write(all)), "没洗过的选中的字不写")
        assertEquals(emptyList(), Carried.read("[]"))
        for (bad in listOf("", "{", "[1]", """[{"kind":"别的"}]""", """[{"kind":"doc","id":"x"}]""")) assertNull(Carried.read(bad), bad)
    }

    /** 点了写进去、还没记下写好没有就断了的：读回来不是“还没写”，也不能拿掉。 */
    @Test fun 写到一半的读回来还是写到一半() {
        val one = Exchange(Question("改"), Answer("好", how = How.DONE, proposals = listOf(Proposed(Proposal.Append(java.util.UUID(0, 1), "茶.md", java.util.UUID(1, 2), "秋天"), Proposed.State.WRITING))))
        val same = Chats.read(Chats.written(Chat(items = listOf(one))))!!.items[0]
        assertEquals(Proposed.State.WRITING, same.answer.proposals[0].state)
        assertTrue(same.isWritten)
    }

    /** 从前存下的样子：带着什么只写了名字，正文是哪一问给的也没有写。 */
    private fun aged(chat: Chat): Chat {
        val all = map(Json.read(Chats.written(chat), isExact = true))
        val items = list(all["items"]).map { one -> map(one) + ("question" to map(map(one)["question"]) - setOf("from", "leans", "bare", "isMore")) }
        return assertNotNull(Chats.read(Json.write(all + ("items" to items))))
    }

    /** 重来最后一问，和点了“重来”走的一样。 */
    private suspend fun Talk.redo(chat: Chat, room: Int? = null, isRoaming: Boolean = false): Prepared {
        val (one, before) = chat.items.last() to chat.copy(items = chat.items.dropLast(1))
        return again(route(room), before, one, isRoaming) ?: prepare(route(room), before, one.question.text, one.question.from, isRoaming, one.question.isMore)
    }

    /** 从前存的对话不知道当时带着什么，不能当成什么都没带：不能去翻整个库，也不能一个字的笔记都不带。 */
    @Test fun 从前存的不知道带着什么() = test {
        val long = (1..400).joinToString("\n") { "第${it}行，说的是一件不大不小的事。" }
        val desk = desk(*notes, "长.md" to long)
        val talk = Talk(assistant, desk.library)
        suspend fun refuses(what: String, work: suspend () -> Prepared) = assertContains(assertFailsWith<Trouble>(what) { work() }.message, "没有记下来")

        // 带着文件夹问的：能照原样再发，不能去翻。
        model.says("八十度[1]，还有", why = "length")
        val (folder, _) = talk.ask(Chat(), "龙井的水温多少", listOf(About.Folder(desk.place, "喝的", "喝的")))
        val old = aged(folder)
        assertEquals(listOf("喝的"), old.items[0].question.about)
        refuses("重来能翻整个库") { talk.redo(old, isRoaming = true) }
        talk.redo(old).let { assertEquals(folder.items[0].question.sent to listOf("喝的"), it.question.sent to it.question.about) }
        refuses("换了小的，一个字的笔记都没带") { talk.redo(old, room = 40) }

        // 接着说：话都还在前面，接得下去，就是不能翻。存下来再读，还是不知道。
        suspend fun more(chat: Chat, room: Int? = null, isRoaming: Boolean = false) = talk.prepare(route(room), chat, "接着说", chat.items.last().question.from, isRoaming, isMore = true)
        refuses("接着说能翻整个库") { more(old, isRoaming = true) }
        val next = more(old)
        assertContains(next.ask!!.turns.joinToString { (it as? Turn.Asked)?.text?.text.orEmpty() }, "龙井八十度")
        val two = Chats.read(Chats.written(old.copy(items = old.items + Exchange(next.question, folder.items[0].answer))))!!
        refuses("接了一次就能翻了") { more(two, isRoaming = true) }
        refuses("接了一次再重来就能翻了") { talk.redo(two, isRoaming = true) }
        // 那时候的“接着说”连名字都没有写，跟着它接的那一问。
        refuses("从前接着说的能翻整个库") { talk.redo(aged(two), isRoaming = true) }
        refuses("接着说的那一问，正文装不下了") { talk.redo(aged(two), room = 45) }

        // 正文在前面那一问里给的，装不下了也一样。
        val about = listOf(About.Doc(desk.card("长.md").id, "长"))
        model.says("头一答").says("第二答")
        val (one, _) = talk.ask(Chat(), "头一问", about)
        val (both, _) = talk.ask(one, "第二问", about)
        assertEquals(0, aged(both).items[1].question.given)
        assertEquals("第二问", talk.redo(aged(both)).question.sent)
        refuses("正文挤掉了还照发") { talk.redo(aged(both), room = 2000) }
        refuses("正文挤掉了还接着说") { more(aged(both), room = 2000) }

        // 没找到、没发过的，也说不清当时是从哪里找的。
        val (none, _) = talk.prepare(route(), Chat(), "指纹解锁支持吗", listOf(About.All), false).let { Chat(items = listOf(Exchange(it.question, Answer("没有写过", how = How.DONE)))) to Unit }
        refuses("没发过的") { talk.redo(aged(none)) }

        // 真的什么都没带的，从前、现在都能翻。
        model.says("好")
        val (plain, _) = talk.ask(Chat(), "整理一下")
        for (chat in listOf(plain, aged(plain))) {
            model.calls("read_note" to mapOf("path" to "项目/周报")).says("好")
            talk.speak(route(), talk.redo(chat, isRoaming = true)).toList()
            assertContains(results(model.seen.lastIndex)[0], "推到周三")
        }
    }

    /** 换到别的模型，又不许它翻笔记：不带用工具的记录，也就不用给单子。有的模型看见单子就整句不收。 */
    @Test fun 换了模型不带用工具的记录() = test {
        val desk = desk(*notes)
        val talk = Talk(assistant, desk.library)
        val card = desk.card("喝的/酒.md")
        model.calls("list_tags" to emptyMap(), words = "我看看").says("一个标签")
        val (chat, _) = talk.ask(Chat(), "有哪些标签", listOf(About.Doc(card.id, "酒")), isRoaming = true)
        suspend fun ask(route: Route, isRoaming: Boolean = false): FakeModel.Heard {
            model.says("好")
            talk.speak(route, talk.prepare(route, chat, "还有呢", emptyList(), isRoaming)).toList()
            return model.seen.last()
        }
        val other = Route(Shared.provider("custom")!!, model.base, Model("乙", "乙"), null)
        val last = ask(other)
        assertFalse("tools" in last.body || "tool_choice" in last.body, last.words)
        assertEquals(listOf("system", "user", "assistant", "user"), last.messages.map { it["role"] })
        assertFalse(last.messages.any { "tool_calls" in it })
        // 说过的话、带着的正文都还在。
        assertEquals("我看看\n\n一个标签", last.messages[2]["content"])
        assertContains(last.messages[1]["content"] as String, "黄酒温着喝")
        // 许它翻的，记录照带；换回原来那一个，单子和“不许用”都写着。
        assertTrue(ask(other, isRoaming = true).messages.any { it["role"] == "tool" })
        ask(route()).let { back ->
            assertTrue(back.messages.any { it["role"] == "tool" } && "tools" in back.body)
            assertEquals("none", back.body["tool_choice"])
        }
        // 重来的那一问，前面的也一样。
        model.says("好")
        val again = assertNotNull(talk.again(other, chat, Exchange(Question("再问", sent = "再问"), Answer()), false))
        assertFalse(again.ask!!.isMute || again.ask.turns.any { it is Turn.Did })
    }

    @Test fun 删掉的对话不会再存回来() = test {
        val chats = Chats(scratch().file("chats"))
        val chat = Chat(items = listOf(Exchange(Question("问"), Answer("答", how = How.DONE))))
        chats.write(chat)
        chats.remove(chat.id)
        // 手上还留着旧的一份，撤销改动、说到一半的定时存都会拿它来写。
        chats.write(chat)
        chats.rename(chat.id, "又来了")
        assertNull(chats.read(chat.id))
        assertEquals(emptyList(), chats.list())
    }

    // 说过的

    @Test fun 停下来的留着接着问也带着() = test {
        val speaking = Speaking(Source("a", "b"))
        speaking.hear(Heard.Thinking("想"))
        speaking.hear(Heard.Text("说到"))
        assertNull(speaking.answer().how)
        // 说到一半应用没了，读回来是断了，字还在。
        val half = Chat(items = listOf(Exchange(Question("问", sent = "问"), speaking.answer())))
        assertEquals(How.CUT to "说到", Chats.read(Chats.written(half))!!.items[0].answer.let { it.how to it.text })
        speaking.stop()
        assertEquals(How.DONE to "说到", speaking.answer().let { it.how to (it.turns.single() as Turn.Said).text })
        val silent = Speaking(Source("a", "b"))
        silent.stop()
        assertTrue(silent.answer().turns.isEmpty())
    }

    @Test fun 对话存在本机能改名能搜能删() = test {
        val home = scratch()
        val chats = Chats(home.file("chats"))
        chats.write(Chat())
        assertTrue(chats.list().isEmpty())
        val answer = Answer("龙井八十度[1]。", "想一想", 3, Source("custom", "m"), How.DONE, null, 5, 6, listOf("读“茶”"), 2, listOf(Cite(1, java.util.UUID(1, 2), "茶", "水温", Span(3, 9), "龙井八十")),
            listOf(Proposed(Proposal.Edit(java.util.UUID(0, 1), "茶.md", java.util.UUID(1, 2), "旧", "新"), Proposed.State.FAILED, "后来又改过")), listOf(Turn.Said(Source("custom", "m"), "龙井八十度[1]。", keep = mapOf("reasoning_details" to listOf(mapOf("index" to 0))))))
        val chat = Chat(items = listOf(Exchange(Question("水温多少？\n快说", listOf("茶"), "笔记……", 2, 1, 2, 3), answer), Exchange(Question("没成的"), Answer(how = How.FAILED, failure = Failure("它不认这个请求", "foo")))))
        chats.write(chat)
        chats.write(Chat(name = "别的", changed = java.time.Instant.EPOCH, items = listOf(Exchange(Question("天气"), Answer("晴", how = How.DONE)))))
        assertEquals(listOf("水温多少？", "别的"), chats.list().map { it.name })
        val same = assertNotNull(Chats(home.file("chats")).read(chat.id))
        assertEquals(chat.copy(items = emptyList()), same.copy(items = emptyList()))
        assertEquals(chat.items[0].answer.copy(turns = emptyList()), same.items[0].answer.copy(turns = emptyList()))
        assertEquals(chat.items[1], same.items[1])
        assertContains(Chats.written(same), "\"index\": 0}")
        chats.rename(chat.id, " 泡茶 ")
        assertEquals(listOf("泡茶"), chats.list("八十").map { it.name })
        assertContains(chats.list("八十")[0].spot, "龙井八十度")
        assertEquals(5 to 6, same.read to same.wrote)
        assertEquals("# 水温多少？\n\n## 水温多少？ 快说\n\n龙井八十度[[茶#水温]]。\n\n## 没成的\n\n（没有回答）\n", same.written())
        val bad = java.util.UUID.randomUUID()
        home.file("chats/$bad.json").writeText("坏了")
        chats.remove(chat.id)
        assertEquals(listOf("别的"), chats.list().map { it.name })
        // 读不出来的挪到一边留着，再存也不盖掉。
        chats.write(chat.copy(id = bad))
        assertEquals("坏了", home.file("chats").listFiles()!!.single { it.name.endsWith(".bad") }.readText())
        assertNotNull(chats.read(bad))
    }

    // 放在哪里

    @Test fun 没选就是光标所在的一段放回去也对得上() {
        val text = "# 题\n\n第一段，\n还是第一段。\n\n- 甲\n- 乙\n\n```\n代码\n```\n"
        fun aim(id: String, at: Int, end: Int = at) = Aim.range(Shared.task(id), text, Span(at, end)).let { text.substring(it.start, it.end) }
        assertEquals("第一段，\n还是第一段。", aim("polish", text.indexOf("还是")))
        assertEquals("乙", aim("polish", text.indexOf("乙"), text.indexOf("乙") + 1))
        assertEquals("第一段，", aim("polish", text.indexOf("题") + 1, text.indexOf("还是")))
        assertContains(aim("polish", text.indexOf("乙")), "乙")
        assertEquals(text.trimEnd(), aim("summary", 0))
        assertEquals("# 题", aim("continue", 5))

        fun after(id: String, text: String, range: Span, new: String) = Aim.after(Shared.task(id), new, text, range).let { Edits.apply(listOf(it), text) }
        assertEquals("甲乙\n\nAB\n\n丙\n", after("translate", "甲乙\n\n丙\n", Span(0, 1), "AB"))
        assertEquals("甲乙\n\nAB\n\n丙", after("translate", "甲乙\n丙", Span(0, 2), "AB").replace("AB\n丙", "AB\n\n丙"))
        assertEquals("甲乙", after("continue", "甲", Span(0, 1), "乙"))
        assertEquals("甲。\n\n乙", after("continue", "甲。", Span(0, 2), "乙"))
        assertEquals("甲。\n\n乙", after("continue", "甲。\n\n", Span(0, 4), "乙"))
        assertEquals("甲\n\n- [ ] 乙\n", after("tasks", "甲\n", Span(0, 1), "- [ ] 乙"))
        assertEquals("甲\r\n乙\n\nAB\n\r\n丙", after("translate", "甲\r\n乙\r\n丙", Span(3, 4), "AB"))
        val table = "| 茶 |\n| --- |\n| 龙井 |\n| 岩茶 |\n\n后"
        assertEquals("| 茶 |\n| --- |\n| 龙井 |\n| 岩茶 |\n\nAB\n\n后", after("translate", table, Span.at(table.indexOf("龙井")), "AB"))

        // 放到光标处：选着字的放在后面，不盖掉；代码里的空行也还在代码里。
        fun insert(text: String, select: Span) = Edits.apply(listOf(Aim.insert("新", text, select)), text)
        assertEquals("甲乙丙\n\n新\n\n丁", insert("甲乙丙\n\n丁", Span(1, 2)))
        assertEquals("甲\n\n新\n\n丁", insert("甲\n\n丁", Span(0, 2)))
        assertEquals("```\n甲\n\n乙\n```\n\n新", insert("```\n甲\n\n乙\n```", Span.at(6)))
        assertEquals("甲\n\n新\n\n丁", insert("甲\n\n\n\n丁", Span.at(3)))
    }

    /** 光标在 ⏐ 那里，接着写的放进去是什么样。 */
    @Test fun 接着写的从光标那里写起() {
        val task = Shared.task("continue")!!
        fun on(text: String, new: String): String {
            val (at, whole) = text.indexOf('⏐') to text.replace("⏐", "")
            val out = Edits.apply(listOf(Aim.after(task, new, whole, Span.at(at))), whole)
            // 换行写成两个字的那一种，放的地方一样。
            val wide = text.replace("\n", "\r\n")
            val other = wide.replace("⏐", "").let { Edits.apply(listOf(Aim.after(task, new, it, Span.at(wide.indexOf('⏐')))), it) }
            assertEquals(out, other.replace("\r\n", "\n"), "换行写法不一样，放的地方就不一样")
            return out
        }
        // 停在新的一行上。
        assertEquals("# 京都\n\n第一天去清水寺。", on("# 京都\n\n⏐", "第一天去清水寺。"))
        assertEquals("今天下雨\n\n于是没出门。\n", on("今天下雨\n\n⏐\n", "于是没出门。"))
        assertEquals("甲\n\n新\n\n乙", on("甲\n\n⏐乙", "新"))
        assertEquals("甲\n\n新\n\n乙", on("甲\n\n⏐\n乙", "新"))
        // 只写了记号的，接在记号后面；又写了一遍的只留一份。
        for (new in listOf("洗壶", "- 洗壶")) assertEquals("- 买茶\n- 洗壶\n- 晒茶", on("- 买茶\n- ⏐\n- 晒茶", new))
        assertEquals("- [ ] 买茶\n- [ ] 洗壶", on("- [ ] 买茶\n- [ ] ⏐", "- [ ] 洗壶"))
        assertEquals("- 买茶\n- [ ] 洗壶", on("- 买茶\n- ⏐", "- [ ] 洗壶"))
        assertEquals("1. 买茶\n2. 洗壶\n3. 晒茶", on("1. 买茶\n2. ⏐", "2. 洗壶\n3. 晒茶"))
        assertEquals("> 引\n> 再引", on("> 引\n> ⏐", "> 再引"))
        assertEquals("## 第二天", on("## ⏐", "## 第二天"))
        // 停在写着字的一行末尾。
        assertEquals("我想去京都看看。", on("我想去⏐", "京都看看。"))
        assertEquals("I like tea.", on("I like ⏐", "tea."))
        assertEquals("I like tea.", on("I like⏐", "tea."))
        assertEquals("The water is hot.\n\nThen pour it.", on("The water is hot.⏐", "Then pour it."))
        assertEquals("(It is hot.)\n\nThen pour it.", on("(It is hot.)⏐", "Then pour it."))
        assertEquals("我想去京都（关西）看看。", on("我想去京都（关西）⏐", "看看。"))
        assertEquals("今天下雨。\n\n没出门。\n\n第二天", on("今天下雨。⏐\n第二天", "没出门。"))
        assertEquals("今天下雨。没出门，在家喝茶。", on("今天下雨。⏐在家喝茶。", "没出门，"))
        // 标题和一条条的，不把新的粘在同一行上。
        assertEquals("# 京都\n\n第一天去清水寺。", on("# 京都⏐", "第一天去清水寺。"))
        assertEquals("- 买茶\n- 洗壶\n\n后", on("- 买茶⏐\n\n后", "- 洗壶"))
        assertEquals("先买茶\n\n- 洗壶", on("先买茶⏐", "- 洗壶"))
        assertEquals("先买茶\n\n## 第二天", on("先买茶⏐", "## 第二天"))
        // 中间插不进东西的几种，放在整块后面，原来的一个字都不动。
        val table = "| 茶 | 水温 |\n| --- | --- |\n| 龙井 | 80 |⏐\n| 岩茶 | 100 |"
        assertEquals(table.replace("⏐", "") + "\n\n| 铁观音 | 95 |", on(table, "| 铁观音 | 95 |"))
        assertEquals("| 茶 |\n| --- |\n| 龙井 |\n\n说明\n\n后", on("| 茶 |\n| --- |\n| 龙井 |⏐\n\n后", "说明"))
        assertEquals("---\ntitle: 茶\ntags: [水]\n---\n\n写了几行。\n\n正文\n", on("---\ntitle: 茶⏐\ntags: [水]\n---\n\n正文\n", "写了几行。"))
        assertEquals("```server\nname: 家里\npassword: x\n```\n\n新\n", on("```server\nname: 家里⏐\npassword: x\n```\n", "新"))
        assertEquals("<div>\n一\n</div>\n\n新\n\n后", on("<div>\n一⏐\n</div>\n\n后", "新"))
        // 代码、公式里的原样接上，围栏那两行不动。
        assertEquals("```py\na = 1\nprint(a)\n```\n后", on("```py\na = 1\n⏐\n```\n后", "print(a)"))
        assertEquals("$$\na+b=c\n$$", on("$$\na+b⏐\n$$", "=c"))
        assertEquals("```py\na = 1\n```\n\n新\n\n后", on("```py⏐\na = 1\n```\n\n后", "新"))
        assertEquals("```py\na = 1\n```\n\n新\n\n后", on("```py\na = 1\n```⏐\n\n后", "新"))
        // 纯文字、源码没有这些块，就在光标那里。
        assertEquals("if x:y()", Edits.apply(listOf(Aim.after(task, "y()", "if x:", Span.at(5), isPlain = true)), "if x:"))
    }

    @Test fun 没发出去的那几处放得回原文() {
        val text = "前\n\n```server\npassword: s3cret\n```\n\n密码：abc12345 后"
        val clean = Cleaned.of(text, isHeld = true)
        assertEquals(2, clean.count)
        assertEquals(text.replace("前", "改过"), clean.restore(clean.text.replace("前", "改过")))
        assertNull(clean.restore(clean.text.replace("［这里有一段账号信息 1，没有发送］", "")))
        assertNull(clean.restore(clean.text + Cleaned.SECRET))
        for (words in listOf(
            "**密码**：`abc12345`", "| WiFi 密码 | abc12345 |", "应用密码: abcd-efgh", "DB_PASSWORD=hunter22", "\"api_key\": \"abcdefgh1234\"", "密码是 abc12345", "Authorization token: abcdefgh1234", "https://a:b@c.example/x",
        )) assertEquals(1, Cleaned.of(words).count, words)
        for (words in listOf("密码学入门", "忘记密码怎么办", "max_tokens: 4096", "token 的数量", "https://example.com:8080/a@b", "ask-for-help-with-something-long", "sk-learn-and-numpy-tutorial")) assertEquals(0, Cleaned.of(words).count, words)
    }

    @Test fun 一行几万字也认得完() {
        // 没有换行的一大串，认的时候不能把栈撑破。
        val long = "password: " + "a1 ".repeat(100_000)
        assertEquals(1, Cleaned.of(long).count)
        assertEquals("password: ${Cleaned.SECRET} ", Cleaned.of(long).text)
        assertEquals(0, Cleaned.of("字|".repeat(100_000)).count)
        // 嵌在文里的一张图：一行上百万字。
        val random = java.util.Random(3)
        val picture = "![](data:image/png;base64," + String(CharArray(1_000_000) { "ABCDEFGHabcdefgh01234567"[random.nextInt(24)] }) + ")\n密码：abc12345\n"
        val spent = kotlin.time.measureTime { assertFalse("abc12345" in Cleaned.of(picture).text) }
        println("## 一行一百万字：$spent")
        assertTrue(spent.inWholeSeconds < 5, "$spent")
        val lines = "没有竖线的一行\n".repeat(50_000) + "| 甲 |"
        val time = kotlin.time.measureTime { assertEquals(0, Cleaned.of(lines).count) }
        println("## 五万行洗一遍：$time")
        val usual = "# 泡茶\n\n龙井要用八十度的水，岩茶要滚水，see [the guide](https://example.com/a/b?id=12) for 2026 details.\n\n- [ ] 买 250 克\n- 洗壶，再烫一遍\n\n| 茶 | 水温 |\n| --- | --- |\n| 龙井 | 80 |\n\n".repeat(2_000)
        repeat(3) { println("## ${usual.length} 个字：洗 ${kotlin.time.measureTime { Cleaned.of(usual) }}，解析 ${kotlin.time.measureTime { com.welape.markio.text.analyze(usual) }}") }
        assertTrue(time.inWholeSeconds < 5, "$time")
    }

    /** 出处记着开头几个字，跳过去之前先对。 */
    @Test fun 引用的那一段挪了找得到改了说得出() {
        val was = "# 茶\n\n龙井八十度。\n\n岩茶一百度。\n"
        val at = was.indexOf("岩茶")
        val cite = Cite(1, java.util.UUID(0, 1), "茶", "", Span(at, at + 6), "岩茶一百度。")
        fun shown(now: String) = Citations.find(cite, now)?.let { now.substring(it.start, it.end) }
        assertEquals("岩茶一百度。", shown(was))
        assertEquals("岩茶一百度。", shown("新加的一段，很长很长。\n\n$was"))
        assertNull(shown(was.replace("岩茶一百度", "岩茶要滚水")))
        assertEquals("岩茶一百度。", shown("岩茶一百度。\n\n$was"), "离得最近的一处")
        assertEquals(cite.range, Citations.find(cite.copy(opening = ""), was))
        assertNull(Citations.find(cite.copy(opening = ""), "短"))
    }

    @Test fun 引用的记号别认错() {
        val cites = (1..3).map { Cite(it, java.util.UUID(0, it.toLong()), "茶", "", Span(0, 1)) }
        fun mark(text: String) = Citations.mark(text, cites)
        assertEquals("甲[\\[1\\]](cite:1)[\\[2\\]](cite:2)。", mark("甲[1][2]。"))
        assertEquals("甲[\\[1\\]](cite:1)[\\[3\\]](cite:3)", mark("甲[1, 3]"))
        assertEquals("甲[\\[2\\]](cite:2)", mark("甲【2】"))
        assertEquals("PDF[\\[1\\]](cite:1)", mark("PDF[1]"))
        assertEquals("甲。", mark("甲 [9]。"))
        for (same in listOf("[[1]]", "[1](https://a)", "![1](a.png)", "`a[1]`", "```\na[1]\n```", "- [x] 好", "[甲]")) assertEquals(same, mark(same))
        assertEquals("甲[1]", Citations.mark("甲[1]", emptyList()))
        assertEquals(3 to null, Citations.number("cite:3") to Citations.number("https://a"))
    }

    @Test fun 换了一家工具的编号不重也写得下() {
        val from = Source("ollama", "x")
        fun said(id: String) = Turn.Said(from, "", listOf(Call(id, "list_tags", emptyMap())))
        val turns = listOf(Turn.Asked(Cleaned.of("问")), said("call_0"), Turn.Did(listOf(Result("call_0", Cleaned.of("茶")))), said("call_0"), Turn.Did(listOf(Result("call_0", Cleaned.of("酒")))), said("a.b:c"), Turn.Asked(Cleaned.of("停")), Turn.Said(from, " "))
        val body = Letter.of(Shared.provider("anthropic")!!, "https://a", "K\n", Ask("m", turns)).let { assertEquals("K", it.headers["x-api-key"]); it.body }
        val messages = (body["messages"] as List<*>).map(::fieldsOf)
        val used = messages.flatMap { it["content"] as? List<*> ?: emptyList<Any>() }.map(::fieldsOf)
        assertEquals(listOf("call_0", "call_0_1", "a_b_c"), used.filter { it["type"] == "tool_use" }.map { it["id"] })
        assertEquals(listOf("call_0", "call_0_1", "a_b_c"), used.filter { it["type"] == "tool_result" }.map { it["tool_use_id"] })
        assertEquals("user", messages.last()["role"])
    }
}
