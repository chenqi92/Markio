package com.welape.markio.aide

import android.provider.Settings
import android.os.SystemClock
import android.view.ActionMode
import android.view.InputDevice
import android.view.KeyEvent
import android.view.Menu
import android.view.MotionEvent
import android.view.View
import android.view.ViewConfiguration
import android.view.accessibility.AccessibilityNodeInfo
import com.welape.markio.Bench
import com.welape.markio.OnScreen
import com.welape.markio.Shed
import com.welape.markio.Stagehand
import com.welape.markio.ai.About
import com.welape.markio.ai.Assistant
import com.welape.markio.ai.How
import com.welape.markio.ai.Model
import com.welape.markio.ai.Proposed
import com.welape.markio.ai.Shared
import com.welape.markio.ai.Task
import com.welape.markio.library.Library
import com.welape.markio.library.Proposal
import com.welape.markio.model.undo
import com.welape.markio.shell.Act
import com.welape.markio.text.Span
import com.welape.markio.text.TextChange
import com.welape.markio.text.TextEdit
import java.io.File
import java.util.UUID
import kotlin.io.path.createTempDirectory
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNull
import kotlin.test.assertTrue
import kotlinx.coroutines.CompletableDeferred
import org.json.JSONObject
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

    private fun shelf(assistant: Assistant, library: Library = shed.library): Stagehand {
        shed.put("茶.md", "# 茶\n\n春天喝绿茶，水温八十度。\n\n冬天喝红茶。\n")
        shed.put("旅行/京都.md", "# 京都\n\n## 行程\n\n第一天去清水寺，门票四百日元。\n\n## 住处\n\n住在五条附近的小旅馆。\n")
        shed.look()
        return Stagehand(shelf = library, assistant = assistant).also { it.wait("载入") { it.model.isLoaded } }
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
        wait("提好了") { aide.rows.size == 1 && !aide.isBusy }
        pass(400)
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

    /** 同一篇里的两处只成了一处：哪一处写了、哪一处没写，不能标反，撤销也只动写了的那一处。 */
    @Test fun marksTheOneThatWasReallyWritten() {
        val stage = shelf(fake.assistant())
        val path = "旅行/京都.md"
        val before = shed.room.resolve(path).readText()
        fun edit(old: String, new: String) = "edit_note" to arrayOf<Pair<String, Any>>("path" to path, "old" to old, "new" to new)
        stage.proposing(edit("四百日元", "五百日元"), edit("门票四百日元", "门票五百日元，含茶"))
        stage.tap("2 处都写进去")
        stage.wait("写好") { stage.model.done != null }
        assertEquals(before.replace("四百日元", "五百日元"), shed.room.resolve(path).readText())
        assertEquals(listOf(Proposed.State.DONE, Proposed.State.FAILED), stage.proposals.map { it.state })
        assertEquals(listOf("", "后来又改过"), stage.proposals.map { it.why })
        assertEquals(stage.proposals, stage.get { stage.aide.assistant.chats.read(stage.aide.chat.id) }!!.items.single().answer.proposals)
        stage.model.undo(stage.model.done!!)
        stage.wait("撤了") { stage.model.done?.isBack == true }
        assertEquals(before, shed.room.resolve(path).readText())
        assertEquals(listOf(Proposed.State.WAITING, Proposed.State.FAILED), stage.proposals.map { it.state })
        // 提出来以后那一篇改了名：写进去、撤销，还是认得是哪一处。
        stage.aide.fresh()
        stage.proposing(append(path, "带伞。"), append("茶.md", "秋天喝乌龙。"))
        stage.model.done = null
        stage.model.rename(stage.model.docs.first { it.path == path }, "京都三日")
        stage.wait("改好名") { stage.model.docs.any { it.path == "旅行/京都三日.md" } }
        stage.tap("2 处都写进去")
        stage.wait("写好") { stage.model.done != null && stage.proposals.all { it.state == Proposed.State.DONE } }
        stage.model.undo(stage.model.done!!)
        stage.wait("撤了") { stage.model.done?.isBack == true }
        assertEquals(before, shed.room.resolve("旅行/京都三日.md").readText())
        assertEquals(listOf(Proposed.State.WAITING, Proposed.State.WAITING), stage.proposals.map { it.state })
    }

    /** 撤掉它新建的那一篇，开着的也跟着收掉：同名的再建一篇，打开的不是撤掉的那些字。 */
    @Test fun letsGoOfANoteThatWasUndone() {
        val stage = shelf(fake.assistant())
        stage.proposing("create_note" to arrayOf("path" to "旅行/预算.md", "text" to "# 预算\n\n旧的一段。\n"))
        stage.tap("写进去")
        stage.wait("写好") { stage.model.done != null && stage.proposals.single().state == Proposed.State.DONE }
        val done = stage.model.done!!
        stage.aide.put(false)
        stage.open("旅行/预算.md")
        val id = stage.model.doc!!
        fake.says("A budget.")
        stage.aide.start(Shared.task("translate")!!, stage.page.editor)
        stage.wait("写好") { stage.page.editor.doing?.made != null }
        stage.open("茶.md")
        assertTrue(stage.model.keeping.find(id) != null)
        stage.model.undo(done)
        stage.wait("撤了") { stage.model.done?.isBack == true }
        stage.pass(800)
        assertFalse(shed.room.resolve("旅行/预算.md").exists())
        val card = stage.get { shed.library.create(shed.place, "旅行", "预算", "新的一段。\n").also { stage.model.refresh() } }
        stage.model.show(card.id)
        stage.wait("打开") { stage.model.keeping.find(card.id) != null }
        stage.pass(600)
        assertEquals("新的一段。\n", stage.page.editor.draft.text)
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

    // 带着什么去问，重来、接着说、重开以后还是它

    private fun Stagehand.answered(count: Int = 1) { wait("答完") { aide.rows.size == count && !aide.isBusy }; pass(400) }
    private fun asked() = fake.seen.map { it.asked }

    /** 重来用的是当时带着的，不是现在开着的那一篇。 */
    @Test fun redoesWithWhatWasCarriedThen() {
        val stage = shelf(fake.assistant())
        stage.open("茶.md")
        stage.aide.put(true)
        stage.pass(400)
        stage.aide.ask("火星上有几座加油站", about = listOf(About.All))
        stage.answered()
        assertTrue(stage.answers().any { "没有写过" in it })
        stage.tap("重来")
        stage.answered()
        assertEquals(emptyList(), asked(), "问的是整个库，重来却把开着的那一篇发出去了")

        // 问完甲篇，去看乙篇，换个装得少的模型再重来：给的还是甲篇，放不下的说出来。
        fake.says("八十度。")
        stage.ask("水温多少")
        stage.answered(2)
        assertTrue("春天喝绿茶" in fake.seen.last().asked)
        stage.aide.put(false)
        stage.open("旅行/京都.md")
        val own = Shared.providers.last { it.isLocal }
        stage.get { stage.aide.assistant.setModel(own, Model("fake-small", "fake-small", 40)) }
        stage.aide.put(true)
        stage.pass(400)
        fake.says("还是八十度。")
        stage.aide.redo(stage.aide.rows.last().exchange)
        stage.wait("换掉") { stage.answers().any { "还是八十度" in it } }
        assertFalse("清水寺" in fake.seen.last().words, fake.seen.last().words)
        assertTrue("笔记“茶”" in fake.seen.last().asked, fake.seen.last().asked)
        assertTrue(stage.said().any { "字没给它看" in it })

        // 整篇要做的事也一样。那一篇删掉了，说一声，不换成别的，原来的回答还在。
        stage.get { stage.aide.assistant.setModel(own, Model("fake-large", "fake-large", 60_000)) }
        fake.says("讲的是京都。")
        stage.aide.ask(Shared.tasks.first { it.on == Task.On.PAGE })
        stage.answered(3)
        val file = stage.model.docs.first { it.name == "京都" }
        stage.aide.put(false)
        stage.open("茶.md")
        stage.get { shed.library.trash(file.id); stage.model.refresh() }
        stage.get { stage.aide.assistant.setModel(own, Model("fake-small", "fake-small", 40)) }
        stage.aide.put(true)
        stage.pass(400)
        val count = fake.seen.size
        stage.aide.redo(stage.aide.rows.last().exchange)
        stage.wait("说一声") { stage.said().any { "“京都”不在了" in it } }
        assertEquals(count, fake.seen.size)
        assertTrue(stage.answers().any { "讲的是京都" in it })
    }

    /** 被系统收走再回来：点掉过的不会又带上，带着的还带着，选中的字没法照旧的不会变成整篇。 */
    @Test fun remembersWhatWasCarriedAfterBeingKilled() {
        fun again(home: File, stage: Stagehand) = stage.freeze().let { saved -> Stagehand(shelf = shed.library, saved = saved, assistant = spare(home)).also { new -> new.wait("回来") { new.aide.isReady && new.model.isLoaded && new.model.doc != null && new.model.keeping.find(new.model.doc!!) != null } } }
        val home = createTempDirectory("aide").toFile()
        var stage = shelf(fake.assistant(home = home))
        stage.open("茶.md")
        stage.tap("问")
        stage.tap("不带 茶")
        stage.fill("要问的话", "一加一等于几")
        stage = again(home, stage)
        assertEquals("一加一等于几", stage.aide.words)
        assertEquals(emptyList(), stage.aide.about, "点掉过的又自己带上了")
        fake.says("二")
        stage.tap("发", 200)
        stage.answered()
        assertFalse("春天喝绿茶" in fake.seen.last().words, "点掉过的发出去了")

        val folder = About.Folder(shed.place, "旅行", "旅行")
        for (about in listOf<About>(About.All, folder)) {
            stage.aide.carry(about)
            stage = again(home, stage)
            assertTrue(about in stage.aide.about, "${stage.aide.about}")
            stage.aide.drop(about)
        }

        // 没动过的，还是正看着的那一篇。
        stage.aide.fresh()
        stage = again(home, stage)
        assertEquals("茶", stage.aide.about.single().name)
        // 带着选中的几个字：没法照旧，说一声，不能变成整篇。
        val at = stage.page.editor.draft.text.indexOf("春天")
        stage.page.setSelection(at, at + 5)
        stage.pass(200)
        assertTrue(stage.aide.about.single() is About.Part)
        stage = again(home, stage)
        assertEquals(emptyList(), stage.aide.about)
        assertTrue(stage.isShowing("选中的那几个字没有带上"), "${stage.said()}")
        stage.shoot("ai-killed-phone")
    }

    /** 应用更新了，系统交回来的还是上一版记下的，没有写带着什么：打得开，也不会把点掉过的又带上。 */
    @Test fun readsWhatTheLastVersionKept() {
        val bench = Bench("一段。")
        bench.model.note(bench.file.card)
        bench.model.doc = bench.file.card.id
        val aide = bench.model.aide
        assertEquals(1, aide.about.size)
        aide.restore(listOf("true", "${UUID.randomUUID()}", "一加一等于几", "true"))
        assertTrue(aide.isOpen && aide.isRoaming)
        assertEquals("一加一等于几", aide.words)
        assertEquals(emptyList(), aide.about)
    }

    /** 写进去了、还没记下来就被收走：重开以后不能再写一遍。 */
    @Test fun writesOnlyOnceEvenWhenKilledHalfway() {
        val home = createTempDirectory("aide").toFile()
        val gate = CompletableDeferred<Unit>()
        val slow = object : Library by shed.library { override suspend fun carryOut(changes: List<Proposal>) = shed.library.carryOut(changes).also { gate.await() } }
        val stage = shelf(fake.assistant(home = home), slow)
        stage.proposing(append("茶.md", "秋天喝乌龙。"))
        val file = shed.room.resolve("茶.md")
        stage.tap("写进去")
        stage.wait("写到盘上") { "秋天喝乌龙" in file.readText() }
        assertTrue(stage.isShowing("正在写"))
        assertFalse(stage.canTap("写进去"))
        shed.look()
        val again = Stagehand(shelf = shed.library, assistant = spare(home)).also { new -> new.wait("载入") { new.model.isLoaded } }
        again.aide.put(true)
        again.aide.open(stage.aide.chat.id)
        again.wait("翻回来") { again.aide.rows.size == 1 }
        assertFalse(again.canTap("写进去"), "${again.said()}")
        assertTrue(again.isShowing("上次写到一半，先看看那一篇"))
        again.aide.accept(again.aide.rows.single().exchange, listOf(0))
        again.pass(800)
        assertEquals(1, Regex("秋天喝乌龙").findAll(file.readText()).count())
        // 没被收走的，写完照样说写好了。
        gate.complete(Unit)
        stage.wait("写好") { stage.isShowing("写好了") }
    }

    /** 记不下来的就先不写，不然没了就说不准写过没有。 */
    @Test fun writesNothingItCannotNoteDown() {
        val home = createTempDirectory("aide").toFile()
        val stage = shelf(fake.assistant(home = home))
        stage.proposing(append("茶.md", "秋天喝乌龙。"))
        home.resolve("chats").run { deleteRecursively(); writeText("占着地方") }
        stage.tap("写进去")
        stage.wait("说一声") { stage.model.trouble != null }
        stage.pass(600)
        val file = shed.room.resolve("茶.md")
        assertFalse("秋天喝乌龙" in file.readText())
        assertEquals(Proposed.State.WAITING, stage.proposals.single().state)
        stage.model.trouble = null
        home.resolve("chats").delete()
        stage.tap("写进去")
        stage.wait("写好") { stage.proposals.single().state == Proposed.State.DONE }
        assertEquals(1, Regex("秋天喝乌龙").findAll(file.readText()).count())
    }

    /** 对话删掉了，再撤销它改过的笔记：笔记改回去，对话不回来。 */
    @Test fun doesNotBringADeletedChatBack() {
        val stage = shelf(fake.assistant())
        stage.proposing(append("茶.md", "秋天喝乌龙。"))
        stage.tap("写进去")
        stage.wait("写好") { stage.model.done != null && stage.proposals.single().state == Proposed.State.DONE }
        val id = stage.aide.chat.id
        var isGone = false
        stage.aide.remove(id) { isGone = true }
        stage.wait("删好") { isGone }
        stage.model.undo(stage.model.done!!)
        stage.wait("撤了") { stage.model.done?.isBack == true }
        assertFalse("秋天喝乌龙" in shed.room.resolve("茶.md").readText())
        assertNull(stage.get { stage.aide.assistant.chats.read(id) }, "删掉的对话又回来了")
        assertEquals(0, stage.get { stage.aide.assistant.chats.list() }.size)
    }

    /** 重来翻满了还没说话：读到的留着，能接着说；原来的回答也还在。 */
    @Test fun keepsWhatItReadWhenRedoingRanOut() {
        val stage = shelf(fake.assistant())
        stage.open("茶.md")
        stage.tap("问")
        fake.says("八十度。")
        stage.ask("水温多少")
        stage.answered()
        stage.aide.isRoaming = true
        repeat(17) { fake.next().call("read_note", "path" to "茶.md").end("tool_calls") }
        stage.tap("重来", 200)
        stage.answered(2)
        assertTrue(stage.canTap("接着说"), "${stage.said()}")
        assertTrue(stage.answers().any { "八十度" in it })
        assertEquals(2, stage.get { stage.aide.assistant.chats.read(stage.aide.chat.id) }!!.items.size)
        fake.says("翻完了。")
        stage.tap("接着说", 200)
        stage.answered(3)
        assertTrue("\"tool\"" in fake.seen.last().words)
    }

    /** 带着文件夹翻满了，接着说也还只在那里面翻。 */
    @Test fun goesOnInsideWhatWasCarried() {
        val stage = shelf(fake.assistant())
        stage.open("茶.md")
        stage.aide.put(true)
        stage.aide.isRoaming = true
        repeat(17) { fake.next().call("list_notes").end("tool_calls") }
        stage.aide.ask("整理一下", about = listOf(About.Folder(shed.place, "旅行", "旅行")))
        stage.answered()
        fake.next().call("read_note", "path" to "茶.md").call("read_note", "path" to "旅行/京都", at = 1).end("tool_calls")
        fake.says("好")
        stage.tap("接着说", 200)
        stage.answered(2)
        assertTrue("清水寺" in fake.seen.last().words)
        assertFalse(fake.seen.any { "春天喝绿茶" in it.words }, "没带上的也发出去了")
    }

    /** 从前存下的对话，带着什么只写了名字：照原样再发可以，重新备、去翻整个库都不行，说一声。 */
    @Test fun asksAgainOnlyAsItWasInOldChats() {
        val home = createTempDirectory("aide").toFile()
        var stage = shelf(fake.assistant(home = home))
        stage.open("茶.md")
        stage.aide.put(true)
        stage.aide.isRoaming = true
        repeat(17) { fake.next().call("list_notes").end("tool_calls") }
        stage.aide.ask("整理一下", about = listOf(About.Folder(shed.place, "旅行", "旅行")))
        stage.answered()
        // 抄成从前的样子，再开。
        val file = home.resolve("chats").listFiles()!!.single()
        val old = JSONObject(file.readText())
        old.getJSONArray("items").getJSONObject(0).getJSONObject("question").run { for (key in listOf("from", "leans", "bare", "isMore")) remove(key) }
        file.writeText(old.toString())
        stage = Stagehand(shelf = shed.library, assistant = spare(home)).also { new -> new.wait("载入") { new.model.isLoaded && new.aide.isReady } }
        stage.aide.put(true)
        stage.aide.open(UUID.fromString(old.getString("id")))
        stage.answered()
        assertTrue(stage.isShowing("旅行"))
        // 想翻不是它那个文件夹里的，翻不到，原来的回答也还在。
        val count = fake.seen.size
        fake.next().call("read_note", "path" to "茶.md").end("tool_calls")
        fake.says("好")
        stage.tap("自己翻笔记，关着")
        stage.tap("重来", 200)
        stage.wait("说一声") { stage.said().any { "没有记下来" in it } }
        assertEquals(count, fake.seen.size)
        assertEquals(1, stage.aide.rows.size)
        stage.model.trouble = null
        stage.tap("接着说", 200)
        stage.wait("停下") { !stage.aide.isBusy }
        stage.pass(400)
        assertFalse(fake.seen.any { "春天喝绿茶" in it.words }, "没带上的也发出去了")
        assertEquals(2, stage.aide.rows.size)
        assertEquals("none", fake.seen.last().body.getString("tool_choice"))
        // 不翻，照原样再问一遍，还是写着当时带的。
        stage.aide.isRoaming = false
        stage.aide.redo(stage.aide.rows.first().exchange)
        stage.answered(3)
        assertEquals("整理一下", fake.seen.last().asked)
        assertEquals(listOf("旅行"), stage.aide.rows.last().exchange.question.about)
    }

    /** 太长断了接着说：正文挤不下了，重新带上放得下的；前面附着的没带上，也要说。 */
    @Test fun goesOnWithTheNoteStillThere() {
        shed.put("长.md", "# 长\n\n" + (1..300).joinToString("\n") { "第${it}行，说的是一件不大不小的事。" })
        val assistant = fake.assistant()
        val stage = shelf(assistant)
        val own = Shared.providers.last { it.isLocal }
        stage.get { assistant.setModel(own, Model("fake-large", "fake-large", 10_000)) }
        stage.open("长.md")
        stage.tap("问")
        fake.next().say("译到一半。".repeat(600)).end(why = "length")
        stage.ask("整篇翻译")
        stage.answered()
        fake.says("译完了。")
        stage.tap("接着说", 200)
        stage.answered(2)
        assertTrue("笔记“长”" in fake.seen.last().asked && "第1行" in fake.seen.last().asked, fake.seen.last().asked.take(200))
        assertTrue(fake.seen.last().asked.endsWith("接着说"))
        stage.tap("不带 长")
        stage.get { assistant.setModel(own, Model("fake-small", "fake-small", 5_000)) }
        fake.says("好。")
        stage.ask("再说一句")
        stage.answered(3)
        assertFalse("第1行" in fake.seen.last().words)
        assertTrue(stage.isShowing("太长，前面 2 次附着的正文没带上"), "${stage.said()}")
    }

    /** 回答里常常整段抄着笔记，和正文一样不给系统的内容捕捉。 */
    @Test fun keepsAnswersFromContentCapture() {
        val stage = shelf(fake.assistant())
        stage.open("茶.md")
        val page = stage.page.importantForContentCapture
        stage.tap("问")
        fake.says("春天喝绿茶。")
        stage.ask("喝什么")
        stage.answered()
        assertEquals(View.IMPORTANT_FOR_CONTENT_CAPTURE_NO, page)
        assertEquals(page, stage.parts().single().importantForContentCapture)
    }

    /** 手指点在这几个字中间，`hold` 是按住多久。返回点的是第几个字。 */
    private fun Stagehand.touch(words: String, hold: Long = 50): Int {
        val page = page
        val at = page.editableText.indexOf(words) + words.length / 2
        val line = page.layout.getLineForOffset(at)
        val (left, top) = IntArray(2).also(page::getLocationInWindow)
        val (x, y) = left + page.totalPaddingLeft + page.layout.getPrimaryHorizontal(at) + 4 to top + page.totalPaddingTop + (page.layout.getLineTop(line) + page.layout.getLineBottom(line)) / 2f
        val down = SystemClock.uptimeMillis()
        fun send(action: Int) = activity.window.decorView.dispatchTouchEvent(MotionEvent.obtain(down, SystemClock.uptimeMillis(), action, x, y, 0).also { it.source = InputDevice.SOURCE_TOUCHSCREEN })
        send(MotionEvent.ACTION_DOWN)
        pass(hold)
        send(MotionEvent.ACTION_UP)
        return at
    }

    /** 手指按住选一段，菜单真的出来。 */
    private fun Stagehand.pick(words: String): Span {
        val page = page
        page.requestFocus()
        // 有了焦点，上下的栏会变，等它们停住了再按。
        pass(600)
        val own = page.customSelectionActionModeCallback
        var isUp = false
        page.customSelectionActionModeCallback = object : ActionMode.Callback by own { override fun onCreateActionMode(mode: ActionMode, menu: Menu) = own.onCreateActionMode(mode, menu).also { isUp = it } }
        touch(words, ViewConfiguration.getLongPressTimeout() + 600L)
        wait("选字的菜单出来") { isUp && !page.selection.isEmpty }
        pass(200)
        return page.selection
    }

    /** 去点要问的那一格，正文没了焦点，选中的还是选中的，不会变成整篇。 */
    private fun keepsThePicked(stage: Stagehand, focus: () -> Unit) {
        stage.open("旅行/京都.md")
        val range = stage.pick("清水寺")
        focus()
        stage.pass(400)
        assertFalse(stage.page.isFocused)
        assertEquals(range, (stage.aide.about.single() as? About.Part)?.range, "选中的变成了整篇：${stage.aide.about}")
        assertTrue(stage.canTap("不带 京都") && stage.isShowing("不带 京都"))
        fake.says("在东山。")
        stage.ask("在哪里")
        stage.answered()
        val picked = stage.page.editor.draft.text.substring(range.start, range.end)
        assertTrue("里选中的一段：\n\n$picked\n\n在哪里" in fake.seen.single().asked, fake.seen.single().asked)
        assertFalse("五条附近的小旅馆" in fake.seen.single().words)
        // 回到正文点一下，光标就在点的地方，不会还选着。
        stage.aide.put(false)
        stage.pass(600)
        val at = stage.touch("小旅馆")
        stage.pass(400)
        assertEquals(Span.at(at), stage.page.selection)
        assertTrue(stage.aide.about.single() is About.Doc)
    }

    @Test fun keepsThePickedWordsOnPhones() = shelf(fake.assistant()).let { stage -> keepsThePicked(stage) { stage.tap("问") } }
    @Test @Config(qualifiers = "w1280dp-h800dp-xhdpi") fun keepsThePickedWordsOnTablets() = shelf(fake.assistant()).let { stage ->
        // 面板一开一收，正文跟着变宽变窄；最后停在要问的那一格里。
        keepsThePicked(stage) { stage.tap("问"); stage.aide.toggle(); stage.pass(400); stage.aide.toggle() }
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
        stage.model.showsOutline = true
        stage.pass(600)
        assertFalse(stage.aide.isOpen)
        Act.press(stage.model, stage.activity, KeyEvent(0, 0, KeyEvent.ACTION_DOWN, KeyEvent.KEYCODE_J, 0, KeyEvent.META_CTRL_ON))
        stage.pass(600)
        assertFalse(stage.model.showsOutline)
    }

    /** Windows 上来的一篇：放进去的换行照它的写法，存过以后撤销一次就回到原样。 */
    @Test fun keepsTheLineEndingsOfTheFile() {
        val before = "# 泡\r\n\r\n春天喝绿茶。\r\n冬天喝红茶。\r\n"
        shed.put("泡.md", before)
        val stage = shelf(fake.assistant())
        stage.open("泡.md")
        val editor = stage.page.editor
        stage.page.setSelection(before.indexOf("绿茶"))
        stage.tap("问")
        fake.says("秋天：\n\n- 乌龙\n- 普洱")
        stage.ask("秋天")
        stage.answered()
        stage.tap("放到光标处")
        val want = before.replace("春天喝绿茶。\r\n", "春天喝绿茶。\r\n\r\n秋天：\r\n\r\n- 乌龙\r\n- 普洱\r\n\r\n")
        assertEquals(want, editor.draft.text)
        stage.wait("存好") { shed.room.resolve("泡.md").readText() == want }
        shed.look()
        stage.pass(600)
        editor.undo()
        assertEquals(before, editor.draft.text)
    }

    /** 手快连着点的第二下，不会放进去两份、建出两篇。 */
    @Test @Config(qualifiers = "w1280dp-h800dp-xhdpi") fun putsAnAnswerOnlyOnce() {
        val stage = shelf(fake.assistant())
        stage.open("茶.md")
        val editor = stage.page.editor
        val before = editor.draft.text
        stage.page.setSelection(before.indexOf("冬天"))
        stage.tap("问")
        fake.says("秋天喝乌龙。")
        stage.ask("秋天")
        stage.answered()
        fun count() = Regex("秋天喝乌龙").findAll(editor.draft.text).count()
        val one = stage.aide.rows.single().exchange
        repeat(2) { stage.aide.insert(one.answer) }
        stage.pass(100)
        assertEquals(1, count())
        assertTrue(stage.isShowing("放好了"), "${stage.said()}")
        // 过一会儿再点，还能再放。
        stage.pass(2_000)
        stage.tap("放到光标处")
        assertEquals(2, count())
        editor.undo()
        editor.undo()
        assertEquals(before, editor.draft.text)
        repeat(2) { stage.aide.saveAsNote(one) }
        repeat(2) { stage.aide.saveChat(stage.aide.chat.id) }
        stage.wait("多一篇") { stage.model.docs.any { it.name == "秋天" } }
        stage.pass(800)
        assertEquals(listOf("秋天.md", "茶.md"), shed.room.list()!!.filter { it.endsWith(".md") }.sorted())
        // 存好了，再点是真的要再来一篇。
        stage.aide.saveChat(stage.aide.chat.id)
        stage.wait("又一篇") { stage.model.docs.count { it.name.startsWith("秋天") } == 2 }
    }

    /** 读屏的从整个界面一层层往下走，走得到的别的视图。正文就是其中一个。 */
    private fun Stagehand.reachable(): Set<Int> {
        val own = composer.let { View::class.java.getMethod("getAccessibilityViewId").invoke(it) as Int }
        val provider = composer.accessibilityNodeProvider
        val (seen, others) = HashSet<Int>() to HashSet<Int>()
        fun walk(id: Int) {
            if (!seen.add(id)) return
            val node = provider.createAccessibilityNodeInfo(id) ?: return
            for (at in 0 until node.childCount) {
                val child = AccessibilityNodeInfo::class.java.getMethod("getChildId", Int::class.java).invoke(node, at) as Long
                if (child.toInt() == own) walk((child shr 32).toInt()) else others += child.toInt()
            }
        }
        walk(View.NO_ID)
        return others
    }

    /** 手机上对话盖满一页，读屏的走不到底下那一篇；收起来又都在。别的盖满一屏的也一样。 */
    @Test fun hidesThePageBelowFromScreenReaders() {
        val stage = shelf(fake.assistant())
        stage.open("茶.md")
        stage.page.setSelection(3)
        assertTrue(stage.canTap("大纲和链接") && stage.canTap("更多"))
        val page = stage.page
        assertEquals(1, stage.reachable().size, "正文本来就走不到")
        fun covered(what: String, own: String) {
            assertEquals(emptySet(), stage.reachable(), "$what 底下的正文还走得到")
            assertTrue(stage.isShowing(own), "${stage.said()}")
            assertFalse(stage.isShowing("大纲和链接") || stage.canTap("更多"), "$what 底下还走得到：${stage.said()}")
        }
        fun back() {
            stage.pass(600)
            assertTrue(stage.canTap("大纲和链接") && stage.canTap("更多"))
            assertEquals(1, stage.reachable().size)
            assertTrue(page === stage.page && page.selectionStart == 3, "正文重新摆过了")
        }
        stage.aide.put(true)
        stage.pass(600)
        covered("面板", "要问的话")
        // 面板上面又开了快速打开，面板也走不到。
        stage.model.quick = ""
        stage.pass(600)
        assertFalse(stage.isShowing("要问的话"), "${stage.said()}")
        stage.model.quick = null
        stage.aide.put(false)
        back()
        stage.model.quick = ""
        stage.pass(600)
        covered("快速打开", "快速打开")
        stage.model.quick = null
        back()
    }

    /** 停下来，念的是“停下了”，不是“答完了”；重来还没出字就停的，旧回答放回来，也念一声。 */
    @Test fun saysThatItStopped() {
        val stage = shelf(fake.assistant())
        stage.open("茶.md")
        stage.tap("问")
        fake.says("八十度。")
        stage.ask("水温多少")
        stage.answered()
        assertEquals("答完了", stage.aide.told)
        fake.next().think("想想")
        stage.tap("重来", 200)
        stage.wait("在想") { stage.said().any { it.startsWith("正在想") } }
        stage.tap("停", 200)
        stage.wait("停下") { !stage.aide.isBusy }
        assertTrue(stage.answers().any { "八十度" in it })
        assertEquals("停下了", stage.aide.told)
        val line = fake.next().say("冬天喝")
        stage.ask("冬天呢")
        stage.wait("出字") { stage.answers().any { "冬天喝" in it } }
        stage.tap("停", 200)
        stage.wait("停下") { !stage.aide.isBusy }
        assertEquals("停下了", stage.aide.told)
        line.hang()
        fake.says("乌龙。")
        stage.ask("秋天呢")
        stage.answered(3)
        assertEquals("答完了", stage.aide.told)
        // 换一次对话不是停下，不念。
        fake.next().say("说着")
        stage.ask("还有呢")
        stage.wait("出字") { stage.answers().any { "说着" in it } }
        stage.tap("新的对话")
        assertEquals("", stage.aide.told)
    }
}
