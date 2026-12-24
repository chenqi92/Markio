package com.welape.markio.aide

import android.provider.Settings
import android.view.KeyEvent
import com.welape.markio.OnScreen
import com.welape.markio.Shed
import com.welape.markio.Stagehand
import com.welape.markio.ai.About
import com.welape.markio.ai.Assistant
import com.welape.markio.ai.How
import com.welape.markio.ai.Proposed
import com.welape.markio.model.undo
import com.welape.markio.shell.Act
import com.welape.markio.text.Span
import com.welape.markio.text.TextChange
import com.welape.markio.text.TextEdit
import kotlin.io.path.createTempDirectory
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNull
import kotlin.test.assertTrue
import org.junit.After
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.Shadows.shadowOf
import org.robolectric.annotation.Config
import org.robolectric.annotation.GraphicsMode

/** 问的那一页、那一栏。对面是本机上假装的一家。 */
@RunWith(RobolectricTestRunner::class)
@GraphicsMode(GraphicsMode.Mode.NATIVE)
@Config(sdk = [37], qualifiers = "w390dp-h844dp-xhdpi")
class PanelTest : OnScreen() {
    private val fake = FakeModel()
    private val shed = Shed()
    @After fun close() { fake.close(); shed.close() }

    private val Stagehand.aide get() = model.aide
    private fun Stagehand.open(path: String) {
        val card = get { shed.library.docs() }.first { it.path == path }
        wait("名单里有") { model.find(card.id) != null }
        model.show(card.id)
        wait("打开") { model.keeping.find(card.id) != null }
        pass(600)
    }

    private fun Stagehand.ask(words: String) {
        fill("要问的话", words)
        tap("发", 200)
    }

    /** 排好的那几截里写着什么。 */
    private fun Stagehand.answers() = parts().map { "${it.text}" }

    private fun shelf(assistant: Assistant): Stagehand {
        shed.put("茶.md", "# 茶\n\n春天喝绿茶，水温八十度。\n\n冬天喝红茶。\n")
        shed.put("旅行/京都.md", "# 京都\n\n## 行程\n\n第一天去清水寺，门票四百日元。\n\n## 住处\n\n住在五条附近的小旅馆。\n")
        shed.look()
        return Stagehand(shelf = shed.library, assistant = assistant).also { it.wait("载入") { it.model.isLoaded } }
    }

    @Test fun asksOnceBeforeSendingAnywhere() {
        val stage = shelf(fake.assistant(isAllowed = false))
        stage.open("茶.md")
        stage.tap("问")
        fake.says("水温**八十度**。")
        stage.ask("水温多少")
        stage.wait("先问一句") { stage.said().any { "选中的字和你问到的笔记会发到 127.0.0.1" in it } }
        assertTrue(fake.seen.isEmpty(), "没点头就发了")
        stage.tap("取消")
        stage.pass(400)
        assertTrue(fake.seen.isEmpty())
        assertEquals("水温多少", stage.aide.words, "没发出去的话丢了")
        stage.tap("发", 200)
        stage.wait("再问一句") { stage.canTap("取消") }
        stage.tap("发", 200)
        stage.wait("答完") { stage.aide.rows.size == 1 }
        assertTrue("春天喝绿茶" in fake.seen.single().asked, fake.seen.single().asked)
        assertTrue(fake.seen.single().asked.endsWith("水温多少"))
        // 同一个地址不再问。
        fake.says("红茶。")
        stage.ask("冬天呢")
        stage.wait("又答完") { stage.aide.rows.size == 2 }
        assertFalse(stage.canTap("取消"))
        // 同一篇没有变，不用再给一遍；前面说过的都带着。
        assertEquals("冬天呢", fake.seen.last().asked)
        assertEquals(4, fake.seen.last().body.getJSONArray("messages").length())
        assertTrue(stage.isShowing("读 120 写 34"))
        assertTrue(stage.isShowing("一共 读 240 写 68"))
        assertTrue(stage.answers().any { "八十度" in it })
        stage.shoot("ai-panel-phone")
    }

    @Test fun streamsStopsAndKeepsWhatCameOut() {
        val stage = shelf(fake.assistant())
        stage.open("茶.md")
        stage.tap("问")
        val line = fake.next().think("先看看写了什么")
        stage.ask("说说看")
        stage.wait("在想") { stage.said().any { it.startsWith("正在想") } }
        line.say("## 春天\n\n喝绿茶，")
        stage.wait("出字") { stage.answers().any { "喝绿茶" in it } }
        assertTrue(stage.said().any { it.startsWith("想了") })
        line.say("水温八十度")
        stage.wait("接着出") { stage.answers().any { "八十度" in it } }
        assertTrue(stage.canTap("停"))
        stage.shoot("ai-streaming-phone")
        stage.tap("停", 300)
        stage.wait("停下") { !stage.aide.isBusy }
        assertTrue(stage.answers().any { "八十度" in it }, "停下来字就没了")
        val saved = stage.get { stage.aide.assistant.chats.read(stage.aide.chat.id) }!!
        assertEquals(How.DONE, saved.items.single().answer.how)
        assertTrue("水温八十度" in saved.items.single().answer.text)
        stage.tap(stage.said().first { it.startsWith("想了") })
        assertTrue(stage.isShowing("先看看写了什么"))
        // 接着问，停下的那半句也带回去。
        fake.says("好")
        stage.ask("继续")
        stage.wait("答完") { stage.aide.rows.size == 2 }
        assertTrue("水温八十度" in fake.seen.last().words)
    }

    @Test fun saysHowItEndedAndTriesAgain() {
        val stage = shelf(fake.assistant())
        stage.open("茶.md")
        stage.tap("问")
        fake.fails(402, "Insufficient Balance")
        stage.ask("水温")
        stage.wait("说为什么") { stage.isShowing("账户里的余额不够了") }
        fake.next().say("八十").hang()
        stage.tap("再试", 200)
        stage.wait("断了") { stage.isShowing("连接断了") }
        assertEquals(1, stage.aide.rows.size, "没做成的那一次还占着地方")
        assertTrue(stage.answers().any { "八十" in it })
        fake.next().say("八十度，").end(why = "length")
        stage.tap("再试", 200)
        stage.wait("太长") { stage.isShowing("太长，到这里断了") }
        fake.says("泡两分钟。")
        stage.tap("接着说", 200)
        stage.wait("接上") { stage.aide.rows.size == 2 }
        assertEquals("接着说", fake.seen.last().asked)
        fake.next().say("").end(why = "content_filter")
        stage.ask("再说")
        stage.wait("不肯") { stage.isShowing("这一段它不肯答") }
    }

    @Test fun putsAnAnswerIntoThePageInOneStep() {
        val stage = shelf(fake.assistant())
        stage.open("茶.md")
        val editor = stage.page.editor
        val before = editor.draft.text
        stage.page.setSelection(before.indexOf("冬天"))
        stage.tap("问")
        fake.says("秋天喝乌龙。")
        stage.ask("秋天")
        stage.wait("答完") { stage.aide.rows.size == 1 }
        stage.tap("放到光标处")
        assertFalse(stage.aide.isOpen, "放好了还盖着正文")
        assertEquals(before.replace("冬天喝红茶。\n", "冬天喝红茶。\n\n秋天喝乌龙。\n"), editor.draft.text)
        editor.undo()
        assertEquals(before, editor.draft.text)
        stage.tap("问")
        stage.tap("存成新的一篇")
        stage.wait("多一篇") { stage.model.docs.any { it.name == "秋天" } }
        assertEquals("秋天喝乌龙。\n", shed.room.resolve("秋天.md").readText())
    }

    @Test fun putsAnAnswerAfterTheSelectionNotOverIt() {
        val stage = shelf(fake.assistant())
        stage.open("茶.md")
        val editor = stage.page.editor
        val before = editor.draft.text
        stage.page.setSelection(before.indexOf("春天"), before.indexOf("冬天") + 2)
        stage.tap("问")
        fake.says("春天喝龙井。")
        stage.ask("喝什么")
        stage.wait("答完") { stage.aide.rows.size == 1 }
        stage.tap("放到光标处")
        assertEquals(before.replace("红茶。\n", "红茶。\n\n春天喝龙井。\n"), editor.draft.text)
    }

    @Test fun answersFromTheWholeLibraryAndJumpsThere() {
        val stage = shelf(fake.assistant())
        stage.open("茶.md")
        stage.tap("问")
        stage.tap("带上别的")
        stage.wait("列出来") { stage.canTap("整个库") }
        stage.tap("整个库")
        assertEquals(listOf<About>(About.All), stage.aide.about)
        fake.says("四百日元 [1]，别处没写 [9]。")
        stage.ask("清水寺门票多少钱")
        stage.wait("答完") { stage.aide.rows.size == 1 }
        assertTrue("[1] 京都 · 行程" in fake.seen.single().asked, fake.seen.single().asked)
        val part = stage.parts().single()
        assertFalse("9" in "${part.text}", "编号对不上的没有去掉")
        stage.shoot("ai-cites-phone")
        // 点 [1]：翻过去，那一段亮一下。
        val card = stage.model.docs.first { it.name == "京都" }
        part.tap("1")
        stage.wait("翻过去") { stage.model.doc == card.id && stage.model.keeping.find(card.id) != null }
        stage.wait("停在那一段") { stage.page.editor.let { "清水寺" in it.draft.text.substring(it.selection.start).lineSequence().first() } }
        assertFalse(stage.aide.isOpen)
        // 返回就回到刚才的回答。
        stage.back()
        assertTrue(stage.aide.isOpen)
        assertEquals("茶", stage.model.doc?.let(stage.model::find)?.name)
        // 一段都没有的，直说，不发。
        stage.ask("火星上有几座加油站")
        stage.wait("直说") { stage.aide.rows.size == 2 }
        assertEquals(1, fake.seen.size)
        assertTrue(stage.answers().any { "没有写过" in it })
    }

    @Test fun readsByItselfAndProposesChanges() {
        val stage = shelf(fake.assistant())
        stage.open("茶.md")
        stage.tap("问")
        stage.tap("自己翻笔记，关着")
        fake.next().call("search_notes", "query" to "门票").end("tool_calls")
        fake.next().call("edit_note", "path" to "旅行/京都.md", "old" to "门票四百日元", "new" to "门票五百日元").call("create_note", "path" to "旅行/预算.md", "text" to "# 预算\n\n门票五百日元\n", at = 1).end("tool_calls")
        fake.says("改好了两处，等你点头。")
        stage.ask("门票涨到五百了")
        stage.wait("答完") { stage.aide.rows.size == 1 }
        assertTrue(fake.seen.first().hasTools)
        assertTrue("四百日元" in shed.room.resolve("旅行/京都.md").readText(), "没点头就写了")
        stage.shoot("ai-proposals-phone")
        assertTrue(stage.isShowing("翻了 3 次"))
        stage.tap("2 处都写进去")
        stage.wait("写好") { stage.model.done != null }
        assertTrue("门票五百日元" in shed.room.resolve("旅行/京都.md").readText())
        assertEquals("# 预算\n\n门票五百日元\n", shed.room.resolve("旅行/预算.md").readText())
        assertTrue(stage.isShowing("写好了"))
        stage.wait("说一声") { stage.canTap("撤销") }
        stage.tap("撤销")
        stage.wait("改回去") { "四百日元" in shed.room.resolve("旅行/京都.md").readText() }
        assertFalse(shed.room.resolve("旅行/预算.md").exists())
        // 撤成了的，还能再写进去。
        stage.wait("又能点了") { stage.proposals.all { it.state == Proposed.State.WAITING } }
    }

    private val Stagehand.proposals get() = aide.rows.flatMap { it.exchange.answer.proposals }
    private fun Stagehand.proposing(vararg calls: Pair<String, Array<Pair<String, Any>>>) {
        open("茶.md")
        aide.put(true)
        pass(400)
        aide.isRoaming = true
        val line = fake.next()
        calls.forEachIndexed { at, (name, input) -> line.call(name, *input, at = at) }
        line.end("tool_calls")
        fake.says("等你点头。")
        ask("改一下")
        wait("提好了") { aide.rows.size == 1 }
    }
    private fun append(path: String, text: String) = "append_note" to arrayOf<Pair<String, Any>>("path" to path, "text" to text)

    @Test fun writesEachOfThemOnlyOnce() {
        val stage = shelf(fake.assistant())
        stage.proposing(append("茶.md", "秋天喝乌龙。"))
        val one = stage.aide.rows.single().exchange
        stage.aide.accept(one, listOf(0))
        assertTrue(stage.aide.isWriting(one, 0))
        stage.aide.accept(one, listOf(0))
        stage.aide.refuse(one, 0)
        stage.wait("写好") { stage.model.done != null }
        // 屏幕上还是旧的那一刻，又点了一下。
        stage.aide.accept(one, listOf(0))
        stage.pass(600)
        assertEquals(Proposed.State.DONE, stage.proposals.single().state)
        assertEquals(1, Regex("秋天喝乌龙").findAll(shed.room.resolve("茶.md").readText()).count())
    }

    /** 只撤成了一部分：撤成的能再写，没撤成的还是写好了的，不会写两份。 */
    @Test fun knowsWhatWasReallyUndone() {
        val stage = shelf(fake.assistant())
        stage.proposing("edit_note" to arrayOf("path" to "旅行/京都.md", "old" to "门票四百日元", "new" to "门票五百日元"), append("旅行/京都.md", "带伞。"), append("茶.md", "秋天喝乌龙。"))
        stage.tap("3 处都写进去")
        stage.wait("写好") { stage.model.done != null }
        val file = shed.room.resolve("茶.md")
        file.writeText(file.readText() + "自己又写的。\n")
        shed.look()
        stage.model.undo(stage.model.done!!)
        stage.wait("撤了") { stage.model.done?.isBack == true }
        assertEquals(listOf(Proposed.State.WAITING, Proposed.State.WAITING, Proposed.State.DONE), stage.proposals.map { it.state })
        assertTrue("四百日元" in shed.room.resolve("旅行/京都.md").readText())
        assertEquals(stage.proposals, stage.get { stage.aide.assistant.chats.read(stage.aide.chat.id) }!!.items.single().answer.proposals)
        // 重做回来，又是写好了的。
        stage.model.undo(stage.model.done!!)
        stage.wait("重做") { stage.model.done?.isBack == false }
        assertTrue(stage.proposals.all { it.state == Proposed.State.DONE })
        assertEquals(1, Regex("带伞").findAll(shed.room.resolve("旅行/京都.md").readText()).count())
    }

    /** 一边在说，一边给上一条点了头，说完以后那个头还算数。 */
    @Test fun keepsWhatWasAcceptedWhileItWasTalking() {
        val stage = shelf(fake.assistant())
        stage.proposing(append("茶.md", "秋天喝乌龙。"))
        stage.aide.isRoaming = false
        val line = fake.next().say("说着")
        stage.ask("还有呢")
        stage.wait("出字") { stage.answers().any { "说着" in it } }
        stage.aide.accept(stage.aide.rows[0].exchange, listOf(0))
        stage.wait("写好") { stage.model.done != null }
        line.say("完了").end()
        stage.wait("答完") { stage.aide.rows.size == 2 }
        assertEquals(Proposed.State.DONE, stage.proposals.single().state)
        assertEquals(listOf("等你点头。", "说着完了"), stage.get { stage.aide.assistant.chats.read(stage.aide.chat.id) }!!.items.map { it.answer.text })
        // 已经写进笔记的那一条，重来是另起一问。
        stage.aide.fresh()
        stage.proposing(append("茶.md", "冬天喝普洱。"))
        stage.tap("写进去")
        stage.wait("写好") { stage.proposals.single().state == Proposed.State.DONE }
        stage.aide.isRoaming = false
        fake.says("好了。")
        stage.tap("重来")
        stage.wait("另起一问") { stage.aide.rows.size == 2 }
        assertEquals(Proposed.State.DONE, stage.proposals.single().state)
    }

    /** 重来的时候反悔了、系统不让连，原来的回答还在。 */
    @Test fun keepsTheOldAnswerWhenNothingIsSent() {
        val stage = shelf(fake.assistant())
        stage.open("茶.md")
        stage.tap("问")
        fake.says("八十度。")
        stage.ask("水温多少")
        stage.wait("答完") { stage.aide.rows.size == 1 }
        stage.aide.reach = { false }
        stage.tap("重来")
        stage.wait("说为什么") { stage.isShowing("去设置") }
        assertEquals(1, fake.seen.size, "系统不让连还是连了")
        assertTrue(stage.answers().any { "八十度" in it }, "没重来成，原来的也没了")
        stage.tap("去设置")
        assertEquals(Settings.ACTION_APPLICATION_DETAILS_SETTINGS, shadowOf(stage.activity).nextStartedActivity?.action)
        stage.aide.reach = { true }
        fake.says("九十度。")
        stage.tap("重来")
        stage.wait("换掉") { stage.answers().any { "九十度" in it } }
        assertEquals(1, stage.aide.rows.size)
        assertEquals(1, stage.get { stage.aide.assistant.chats.read(stage.aide.chat.id) }!!.items.size)
    }

    /** 新的一出字，旧的才让开；一个字都没有的，旧的还在，存着的也在。 */
    @Test fun keepsTheOldAnswerUntilTheNewOneHasWords() {
        val stage = shelf(fake.assistant())
        stage.open("茶.md")
        stage.tap("问")
        fake.says("八十度。")
        stage.ask("水温多少")
        stage.wait("答完") { stage.aide.rows.size == 1 }
        fun saved() = stage.get { stage.aide.assistant.chats.read(stage.aide.chat.id) }!!.items.map { it.answer.text }
        fake.fails(401, "bad key")
        stage.tap("重来", 200)
        stage.wait("说为什么") { stage.said().any { "密钥不对，或者没有权限" in it } }
        stage.wait("停了") { !stage.aide.isBusy }
        assertTrue(stage.answers().any { "八十度" in it })
        assertEquals(listOf("八十度。"), saved())
        stage.model.trouble = null
        val line = fake.next().think("想想")
        stage.tap("重来", 200)
        stage.wait("在想") { stage.said().any { it.startsWith("正在想") } }
        assertTrue(stage.answers().any { "八十度" in it }, "还没有新的，旧的就没了")
        stage.get { stage.aide.pause() }
        assertEquals(listOf("八十度。"), saved())
        line.say("九十")
        stage.wait("出字") { stage.answers().any { "九十" in it } }
        assertFalse(stage.answers().any { "八十度" in it })
        assertEquals(1, stage.said().count { it == "水温多少" && it != stage.aide.chat.title } + 1)
        line.say("度。").end()
        stage.wait("答完") { !stage.aide.isBusy }
        assertEquals(listOf("九十度。"), saved())
    }

    /** 选中的字照选的那一刻：等点头的时候改了正文、重开以后重来，都还是它。 */
    @Test fun sendsTheSelectionAsItWas() {
        shed.put("服务器.md", "# 服务器\n\n```server\nname: 家里\npassword: hunter2hunter2\n```\n")
        val home = createTempDirectory("aide").toFile()
        val stage = shelf(fake.assistant(isAllowed = false, home = home))
        stage.open("服务器.md")
        val editor = stage.page.editor
        val own = editor.draft.text
        editor.reveal(Span(own.indexOf("name"), own.indexOf("```\n")), isPicked = true)
        stage.pass(200)
        val range = Span(own.indexOf("家里"), own.indexOf("hunter2") + 9)
        stage.aide.put(true)
        fake.says("看不出来。")
        stage.aide.ask("这是什么", about = listOf(About.Part(stage.model.doc!!, "服务器", range)))
        stage.wait("先问一句") { stage.canTap("取消") }
        editor.change(TextChange(listOf(TextEdit(Span(own.indexOf("```server"), own.indexOf("name")), "")), Span.at(0)))
        stage.tap("发", 200)
        stage.wait("答完") { stage.aide.rows.size == 1 }
        assertFalse("hunter2" in fake.seen.single().words, fake.seen.single().words)
        assertTrue("这里有一段账号信息" in fake.seen.single().asked, "认的不是选的那一刻的整篇：${fake.seen.single().asked}")
        val again = Stagehand(shelf = shed.library, saved = stage.freeze(), assistant = spare(home))
        again.wait("回来") { again.aide.rows.size == 1 && again.aide.isReady }
        fake.says("还是看不出来。")
        again.aide.redo(again.aide.rows.single().exchange)
        again.wait("又答完") { fake.seen.size == 2 && !again.aide.isBusy }
        assertEquals(fake.seen[0].asked, fake.seen[1].asked)
        assertTrue("里选中的一段" in fake.seen[1].asked)
    }

    @Test fun saysWhenAChatWasNotSaved() {
        val home = createTempDirectory("aide").toFile()
        val stage = shelf(fake.assistant(home = home))
        home.resolve("chats").run { deleteRecursively(); writeText("占着地方") }
        stage.open("茶.md")
        stage.tap("问")
        fake.says("八十度。")
        stage.ask("水温多少")
        stage.wait("说一声") { stage.said().any { "这次对话没存进去" in it } }
        assertTrue(stage.answers().any { "八十度" in it })
        home.resolve("chats").delete()
        stage.tap("再试")
        stage.wait("存好") { stage.model.trouble == null }
        assertEquals("八十度。", stage.get { stage.aide.assistant.chats.read(stage.aide.chat.id) }!!.items.single().answer.text)
    }

    /** 翻满了停下的，接着说还能接着翻；翻出来的有几处没发，也说一声。 */
    @Test fun goesOnReadingAfterItRanOutOfTurns() {
        shed.put("服务器.md", "# 服务器\n\n登录密码：abc12345\n")
        val stage = shelf(fake.assistant())
        stage.open("茶.md")
        stage.tap("问")
        stage.aide.isRoaming = true
        repeat(17) { fake.next().call("read_note", "path" to "服务器.md").end("tool_calls") }
        stage.ask("翻")
        stage.wait("翻满了") { stage.aide.rows.size == 1 }
        assertTrue(stage.isShowing("太长，到这里断了"))
        assertTrue(stage.isShowing("有 16 处没发") || stage.isShowing("有 15 处没发"), "${stage.said()}")
        assertFalse(fake.seen.any { "abc12345" in it.words })
        stage.aide.isRoaming = false
        fake.says("翻完了。")
        stage.tap("接着说", 200)
        stage.wait("接上") { stage.aide.rows.size == 2 }
        assertTrue(fake.seen.last().hasTools)
        assertTrue("\"tool\"" in fake.seen.last().words)
        // 一个字都没有的，没有能接着的。
        stage.aide.fresh()
        fake.next().end(why = "length")
        stage.ask("再说")
        stage.wait("又断了") { stage.aide.rows.size == 1 }
        assertTrue(stage.canTap("重来"))
        assertFalse(stage.canTap("接着说"))
    }

    /** 出处后来挪了位置的跟过去，改掉了的只翻到那一篇，说一声。 */
    @Test fun findsTheCitedPartAgain() {
        val stage = shelf(fake.assistant())
        stage.open("茶.md")
        stage.tap("问")
        stage.aide.carry(About.All)
        fake.says("四百日元 [1]。")
        stage.ask("清水寺门票多少钱")
        stage.wait("答完") { stage.aide.rows.size == 1 }
        val cite = stage.aide.rows.single().exchange.answer.cites.first()
        val file = shed.room.resolve("旅行/京都.md")
        file.writeText(file.readText().replace("## 行程", "前面又写了很长很长的一段。\n\n## 行程"))
        shed.look()
        stage.aide.jump(cite)
        stage.wait("翻过去") { stage.model.doc == cite.doc && stage.model.keeping.find(cite.doc) != null }
        stage.wait("停在那一段") { stage.page.editor.let { "清水寺" in it.draft.text.substring(it.selection.start).lineSequence().first() } }
        assertNull(stage.model.said)
        val editor = stage.page.editor
        val at = editor.draft.text.indexOf("第一天")
        editor.change(TextChange(listOf(TextEdit(Span(at, at + 3), "头一天")), Span.at(0)))
        stage.aide.put(true)
        stage.aide.jump(cite)
        stage.wait("说一声") { stage.model.said == "这一段后来改过了" }
        assertEquals(cite.doc, stage.model.doc)
    }

    /** 带上一个文件夹、一个标签：只从那里面找。 */
    @Test fun asksOnlyWhatWasCarried() {
        shed.put("家里/冰箱.md", "# 冰箱\n\n门票夹在冰箱门上。#家务\n")
        val stage = shelf(fake.assistant())
        stage.open("茶.md")
        stage.tap("问")
        stage.tap("带上别的")
        stage.wait("列出来") { stage.canTap("旅行") }
        stage.fill("文件夹、标签、文件", "旅行")
        stage.wait("筛过") { !stage.canTap("家里") }
        stage.tap("旅行")
        stage.tap("不带 茶")
        fake.says("四百日元 [1]。")
        stage.ask("门票在哪里买")
        stage.wait("答完") { stage.aide.rows.size == 1 }
        assertTrue("四百日元" in fake.seen.last().asked)
        assertFalse("冰箱" in fake.seen.last().asked, "没带的也发出去了")
        stage.tap("不带 旅行")
        stage.tap("带上别的")
        stage.wait("列出来") { stage.canTap("#家务") }
        stage.tap("#家务")
        fake.says("夹在冰箱门上 [1]。")
        stage.ask("门票放哪了")
        stage.wait("又答完") { stage.aide.rows.size == 2 }
        assertTrue("冰箱门上" in fake.seen.last().asked)
        assertFalse("四百日元" in fake.seen.last().asked, fake.seen.last().asked)
    }

    @Test fun masksSecretsAndSaysSo() {
        shed.put("服务器.md", "# 服务器\n\n```server\nname: 家里\npassword: hunter2hunter2\n```\n\n重启用 systemctl。\n")
        val stage = shelf(fake.assistant())
        stage.open("服务器.md")
        stage.tap("问")
        fake.says("用 systemctl。")
        stage.ask("怎么重启")
        stage.wait("答完") { stage.aide.rows.size == 1 }
        assertFalse("hunter2" in fake.seen.single().words, "账号发出去了")
        assertTrue(stage.isShowing("有 1 处没发"))
    }

    @Test fun keepsOldChats() {
        val stage = shelf(fake.assistant())
        stage.open("茶.md")
        stage.tap("问")
        fake.says("八十度。")
        stage.ask("水温多少")
        stage.wait("答完") { stage.aide.rows.size == 1 }
        stage.tap("新的对话")
        assertTrue(stage.aide.rows.isEmpty())
        fake.says("去清水寺。")
        stage.ask("京都怎么玩")
        stage.wait("答完") { stage.aide.rows.size == 1 }
        stage.tap("京都怎么玩")
        stage.wait("列出来") { stage.canTap("水温多少") }
        stage.shoot("ai-chats-phone")
        stage.fill("找以前的对话", "八十度")
        stage.wait("找到") { !stage.canTap("京都怎么玩") || stage.said().count { it == "京都怎么玩" } <= 1 }
        stage.tap("水温多少")
        stage.wait("翻回来") { stage.aide.chat.title == "水温多少" }
        assertTrue(stage.answers().any { "八十度" in it })
        // 改名。
        stage.tap("水温多少")
        stage.wait("列出来") { stage.canTap("更多") }
        val id = stage.aide.chat.id
        var isDone = false
        stage.aide.rename(id, "泡茶") { isDone = true }
        stage.wait("改好") { isDone }
        assertEquals("泡茶", stage.get { stage.aide.assistant.chats.read(id) }!!.name)
        stage.aide.saveChat(id)
        stage.wait("存成一篇") { shed.room.resolve("泡茶.md").exists() }
        assertTrue("## 水温多少\n\n八十度。" in shed.room.resolve("泡茶.md").readText())
        isDone = false
        stage.aide.remove(id) { isDone = true }
        stage.wait("删好") { isDone }
        assertTrue(stage.aide.rows.isEmpty())
        assertEquals(1, stage.get { stage.aide.assistant.chats.list() }.size)
    }

    @Test fun goesOnAcrossFoldingAndComesBackAfterBeingKilled() {
        val home = createTempDirectory("aide").toFile()
        val stage = shelf(fake.assistant(home = home))
        stage.open("茶.md")
        stage.tap("问")
        val line = fake.next().say("春天")
        stage.ask("说说看")
        stage.wait("出字") { stage.answers().any { "春天" in it } }
        // 展开，变成右边一栏，正说着的接着说。
        stage.resize("w1280dp-h800dp-xhdpi")
        line.say("喝绿茶")
        stage.wait("接着出") { stage.answers().any { "春天喝绿茶" in it } }
        assertTrue(stage.aide.isOpen)
        assertTrue(stage.page.isAttachedToWindow, "正文不见了")
        stage.shoot("ai-streaming-tablet")
        stage.resize("w390dp-h844dp-xhdpi")
        // 切出去一会儿，它还在说。
        stage.leave()
        line.say("，水温八十度。")
        stage.wait("后台也收着") { "八十度" in stage.aide.live!!.answer().text }
        stage.fill("要问的话", "冬天")
        val saved = stage.freeze()
        // 还没说完就被收走了：说到的字还在，写着断了，半句话也在。
        val again = Stagehand(shelf = shed.library, saved = saved, assistant = spare(home))
        again.wait("回来") { again.aide.rows.size == 1 }
        assertTrue(again.aide.isOpen)
        assertEquals("冬天", again.aide.words)
        assertEquals("春天喝绿茶，水温八十度。", again.aide.rows.single().exchange.answer.text)
        assertTrue(again.isShowing("连接断了"))
    }

    @Test @Config(qualifiers = "w1280dp-h800dp-xhdpi") fun sitsBesideThePageOnWideScreens() {
        val stage = shelf(fake.assistant())
        stage.open("旅行/京都.md")
        val editor = stage.page.editor
        assertTrue(Act.press(stage.model, stage.activity, KeyEvent(0, 0, KeyEvent.ACTION_DOWN, KeyEvent.KEYCODE_J, 0, KeyEvent.META_CTRL_ON)))
        stage.pass(600)
        assertTrue(stage.aide.isOpen)
        // 选中了字，带着的就是选中的。
        val at = editor.draft.text.indexOf("第一天")
        stage.page.setSelection(at, at + 8)
        stage.pass(200)
        assertTrue(stage.aide.about.single() is About.Part)
        fake.says("清水寺在东山，**早上六点**就开门。\n\n| 地方 | 门票 |\n| --- | --- |\n| 清水寺 | 四百日元 |\n\n- [ ] 查一下公交")
        stage.ask("这里几点开门")
        stage.wait("答完") { stage.aide.rows.size == 1 }
        assertTrue("里选中的一段：\n第一天去清水寺" in fake.seen.single().asked.replace("：\n\n", "：\n"), fake.seen.single().asked)
        stage.shoot("ai-panel-tablet")
        // 和大纲换着用。
        editor.showsSide = true
        stage.pass(600)
        assertFalse(stage.aide.isOpen)
        Act.press(stage.model, stage.activity, KeyEvent(0, 0, KeyEvent.ACTION_DOWN, KeyEvent.KEYCODE_J, 0, KeyEvent.META_CTRL_ON))
        stage.pass(600)
        assertFalse(editor.showsSide)
    }
}
