package com.welape.markio.aide

import android.view.KeyEvent
import android.view.inputmethod.BaseInputConnection
import android.view.inputmethod.EditorInfo
import com.welape.markio.OnScreen
import com.welape.markio.Shed
import com.welape.markio.Stagehand
import com.welape.markio.ai.Model
import com.welape.markio.ai.Shared
import com.welape.markio.editor.Editor
import com.welape.markio.editor.ViewMode
import com.welape.markio.library.DocID
import com.welape.markio.library.Place
import com.welape.markio.model.AppModel
import com.welape.markio.text.Compare
import com.welape.markio.text.Span
import com.welape.markio.text.TextChange
import com.welape.markio.text.TextEdit
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue
import org.junit.After
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.RuntimeEnvironment
import org.robolectric.annotation.Config
import org.robolectric.annotation.GraphicsMode

/** 对选中的字做一件事：从哪里叫出来，结果怎么摆，换上、放在后面、重来、不要。 */
@RunWith(RobolectricTestRunner::class)
@GraphicsMode(GraphicsMode.Mode.NATIVE)
@Config(sdk = [37], qualifiers = "w390dp-h844dp-xhdpi")
class TaskTest : OnScreen() {
    private val fake = FakeModel()
    @After fun close() = fake.close()

    private val text = "# 备份\n\n每天晚上的时候要去把数据库给备份一下。\n\n每个月看一次能不能恢复。\n"
    private fun Stagehand.open(text: String): Editor {
        model.show(put("备份.md", text).id)
        pass(800)
        return page.editor
    }

    private fun stage(isAllowed: Boolean = true, isDark: Boolean = false) = Stagehand(assistant = fake.assistant(isAllowed), isDark = isDark)
    private val Stagehand.doing get() = (model.doc?.let(model.keeping::find) as? Editor)?.doing
    private fun Stagehand.made() = wait("写好") { doing?.run { made != null && live == null } == true }.also { pass(100) }

    @Test fun rewritesTheSelectionInOneStep() {
        val stage = stage()
        val editor = stage.open(text)
        val from = text.indexOf("每天")
        val passage = "每天晚上的时候要去把数据库给备份一下。"
        stage.page.setSelection(from, from + passage.length)
        // 系统的选字菜单里就有。
        val offers = stage.model.aide.offers(editor, editor.selection).filter { it.third }
        assertEquals(listOf("改写", "翻译", "更多改法…"), offers.map { it.second })
        fake.says("好的，以下是改写后的文字：\n\n每天晚上备份数据库。")
        assertTrue(stage.model.aide.pick(offers[0].first, editor, editor.selection))
        stage.made()
        assertTrue(fake.seen.single().asked.endsWith("\n\n$passage"), fake.seen.single().asked)
        assertEquals(text, editor.draft.text, "没点头就改了")
        assertTrue(stage.said().any { "每天晚上" in it && "备份一下" in it }, "旧的新的没有摆在一起")
        assertTrue(stage.said().any { "去掉“" in it && "新添“" in it }, "听不出改了什么：${stage.said()}")
        stage.shoot("ai-rewrite-phone")
        stage.tap("换上")
        assertEquals(text.replace(passage, "每天晚上备份数据库。"), editor.draft.text)
        assertNull(stage.doing)
        editor.undo()
        assertEquals(text, editor.draft.text)
    }

    @Test fun putsATranslationBelowAndRemembersTheLanguage() {
        val stage = stage()
        val editor = stage.open(text)
        stage.page.setSelection(text.indexOf("每天") + 2)
        fake.says("Back up the database every night.")
        stage.model.aide.start(Shared.task("translate")!!, editor)
        stage.made()
        assertTrue("翻译成英文" in fake.seen.single().asked)
        assertFalse(stage.canTap("换上"))
        fake.says("毎晩データベースをバックアップする。")
        stage.tap("英文")
        stage.tap("日文")
        stage.made()
        assertTrue("翻译成日文" in fake.seen.last().asked)
        stage.tap("放在后面")
        assertEquals(text.replace("备份一下。\n", "备份一下。\n\n毎晩データベースをバックアップする。\n"), editor.draft.text)
        assertEquals("日文", stage.model.aide.choice.language)
    }

    /** 等的时候在前面打了字，位置跟着挪；原文自己被改了，只能拷贝。 */
    @Test fun followsTheTextWhileWaiting() {
        val stage = stage()
        val editor = stage.open(text)
        val from = text.indexOf("每个月")
        stage.page.setSelection(from, from + "每个月看一次能不能恢复。".length)
        val line = fake.next()
        stage.model.aide.start(Shared.task("polish")!!, editor)
        stage.pass(300)
        stage.page.requestFocus()
        stage.page.setSelection(2)
        val keys = stage.page.onCreateInputConnection(EditorInfo())!!
        keys.commitText("异地", 1)
        // 拼到一半的字，回答来了也不打断。
        keys.setComposingText("shu", 1)
        line.say("每月验证一次恢复。").end()
        stage.made()
        assertTrue(BaseInputConnection.getComposingSpanStart(stage.page.editableText) >= 0, "拼音被打断了")
        assertTrue("shu" in editor.draft.text)
        keys.setComposingText("", 1)
        keys.finishComposingText()
        stage.tap("换上")
        assertEquals("# 异地备份\n\n每天晚上的时候要去把数据库给备份一下。\n\n每月验证一次恢复。\n", editor.draft.text)

        val again = editor.draft.text.indexOf("每月")
        stage.page.setSelection(again, again + 9)
        fake.next().say("每月恢复一次。").end()
        stage.model.aide.start(Shared.task("polish")!!, editor)
        stage.made()
        stage.page.setSelection(again + 2)
        keys.commitText("都", 1)
        val now = editor.draft.text
        stage.tap("换上")
        assertEquals(now, editor.draft.text, "原文改过了还硬换")
        assertTrue(stage.isShowing("原文改过了，对不上，只能拷贝"))
        assertTrue(stage.canTap("拷贝"))
        assertFalse(stage.canTap("换上"))
    }

    @Test fun stopsAndKeepsWhatCameOut() {
        val stage = stage()
        val editor = stage.open(text)
        stage.page.setSelection(text.indexOf("每天") + 1)
        fake.next().say("每天晚上")
        stage.model.aide.start(Shared.task("polish")!!, editor)
        stage.wait("出字") { stage.parts().any { "每天晚上" in "${it.text}" } }
        stage.shoot("ai-writing-phone")
        stage.tap("停")
        stage.made()
        assertTrue(stage.isShowing("没写完，只能拷贝"))
        assertFalse(stage.canTap("换上") || stage.canTap("放在后面"))
        fake.says("每天晚上备份。")
        stage.tap("重来")
        stage.made()
        stage.tap("不要")
        assertNull(stage.doing)
        assertEquals(text, editor.draft.text)
    }

    @Test fun putsSecretsBackByItself() {
        val stage = stage()
        val own = "# 令牌\n\n令牌是 sk-abcdefghijklmnopqrstuvwxyz0123456789 要每年换一次的哦。\n"
        val editor = stage.open(own)
        stage.page.setSelection(own.indexOf("令牌是") + 1)
        fake.says("令牌 ［像是密钥，没有发送］ 每年换一次。")
        stage.model.aide.start(Shared.task("polish")!!, editor)
        stage.made()
        assertFalse("sk-abc" in fake.seen.single().words)
        assertTrue(stage.isShowing("有 1 处没发"))
        assertFalse(stage.said().any { "sk-abc" in it && "像是密钥" in it })
        stage.tap("换上")
        assertEquals("# 令牌\n\n令牌 sk-abcdefghijklmnopqrstuvwxyz0123456789 每年换一次。\n", editor.draft.text)
    }

    /** 有几处没发的照编号放回去，调换了先后也不会填错；少了的只能拷贝。 */
    @Test fun putsEachSecretWhereItBelongs() {
        val stage = stage()
        val own = "测试库密码：abc12345，正式库密码：xyz98765。\n"
        val editor = stage.open(own)
        fake.says("正式库密码：［像是密钥 2，没有发送］；测试库密码：［像是密钥 1，没有发送］。")
        stage.model.aide.start(Shared.task("polish")!!, editor)
        stage.made()
        assertFalse("abc12345" in fake.seen.single().words || "xyz98765" in fake.seen.single().words)
        stage.tap("换上")
        assertEquals("正式库密码：xyz98765；测试库密码：abc12345。\n", editor.draft.text)
        fake.says("正式库密码：［像是密钥 1，没有发送］。")
        stage.model.aide.start(Shared.task("polish")!!, editor)
        stage.made()
        assertTrue(stage.isShowing("没发的那几处放不回去，只能拷贝"))
        assertFalse(stage.canTap("换上") || stage.canTap("放在后面"))
        // 接着写的本来就不用带着它们；带着记号又对不上的，不能写进笔记。
        stage.page.setSelection(editor.draft.text.length - 1)
        fake.says("记得每年换。")
        stage.model.aide.start(Shared.task("continue")!!, editor)
        stage.made()
        assertTrue(stage.canTap("放在后面"))
        fake.says("还是 ［像是密钥 7，没有发送］。")
        stage.tap("重来")
        stage.made()
        assertFalse(stage.canTap("放在后面"), "记号写进笔记了")
        assertTrue(stage.canTap("拷贝"))
    }

    /** 后半截它没看过，换掉就没了。 */
    @Test fun neverReplacesWhatItDidNotSee() {
        val stage = stage()
        stage.get { stage.model.aide.run { assistant.setModel(provider!!, Model("small", "small", 1000)) } }
        val long = (1..200).joinToString("") { "第${it}句一二三四五六七八九。" } + "\n"
        val editor = stage.open(long)
        fake.says("短。")
        stage.model.aide.start(Shared.task("polish")!!, editor)
        stage.made()
        assertTrue(stage.said().any { "字没给它看，不能换上" in it }, "${stage.said()}")
        assertFalse(stage.canTap("换上"))
        stage.doing!!.replace()
        assertEquals(long, editor.draft.text)
        // 放在后面的什么都不会少。连着两下也只放一份。
        val doing = stage.doing!!
        doing.after()
        doing.after()
        assertEquals(long + "\n短。\n", editor.draft.text)
    }

    @Test fun onlyCopiesWhatDidNotEndWell() {
        val stage = stage()
        val editor = stage.open(text)
        stage.page.setSelection(text.indexOf("每天") + 1)
        val ends = listOf<(FakeModel.Line) -> Unit>({ it.end(why = "length") }, { it.hang() }, { it.end(why = "content_filter") })
        for (end in ends) for (task in listOf("polish", "translate")) {
            fake.next().say("每天晚上").also(end)
            stage.model.aide.start(Shared.task(task)!!, editor)
            stage.made()
            assertTrue(stage.said().any { it.endsWith("没写完，只能拷贝") }, "${stage.said()}")
            assertFalse(stage.canTap("换上") || stage.canTap("放在后面"))
            stage.doing!!.run { replace(); after() }
            assertEquals(text, editor.draft.text)
        }
    }

    /** 换上以后又点了一下，新的里面还有旧的那几个字，也不能再换一遍。 */
    @Test fun replacesOnlyOnce() {
        val stage = stage()
        val editor = stage.open("喝龙井\n")
        fake.says("喝龙井茶")
        stage.model.aide.start(Shared.task("polish")!!, editor)
        stage.made()
        val doing = stage.doing!!
        doing.replace()
        doing.replace()
        assertEquals("喝龙井茶\n", editor.draft.text)
    }

    /** 等人点头的时候正文变了，照点的那一刻的整篇认密钥。 */
    @Test fun washesWhatWasThereWhenItWasAsked() {
        val stage = stage(isAllowed = false)
        val own = "# 机器\n\n```server\nname: 家里\npassword: hunter2hunter2\n```\n"
        val editor = stage.open(own)
        val at = own.indexOf("hunter2") + 3
        stage.model.aide.start(Shared.task("explain")!!, editor, Span(at, at + 9))
        stage.wait("先问一句") { stage.canTap("取消") }
        editor.change(TextChange(listOf(TextEdit(Span(own.indexOf("```server"), own.indexOf("name")), "")), Span.at(0)))
        fake.says("看不出来。")
        stage.tap("发")
        stage.made()
        assertFalse("ter2hun" in fake.seen.single().words, fake.seen.single().words)
    }

    /** 换行写法不一样的，不算改过；换上以后也还是这个文件自己的写法。 */
    @Test fun keepsTheLineEndingsOfTheFile() {
        assertTrue(Marked.rows("甲\r\n乙\r\n", "甲\n乙\n").flatten().all { it.kind == Compare.Piece.Kind.SAME })
        val stage = stage()
        val editor = stage.open("甲一\r\n乙二\r\n\r\n丙\r\n")
        fake.says("甲一\n乙三")
        stage.model.aide.start(Shared.task("polish")!!, editor, Span(0, editor.draft.text.indexOf("丙")))
        stage.made()
        assertEquals(1, stage.doing!!.made!!.rows.count { row -> row.any { it.kind != Compare.Piece.Kind.SAME } })
        val was = editor.draft.text
        stage.tap("换上")
        assertEquals(was.replace("乙二", "乙三"), editor.draft.text)
    }

    @Test fun offersThemAfterASlashAndOnTheBar() {
        val stage = stage()
        val editor = stage.open("甲乙丙。\n\n\n")
        stage.page.requestFocus()
        stage.page.setSelection(6)
        val keys = stage.page.onCreateInputConnection(EditorInfo())!!
        "/gaixie".forEach { keys.commitText("$it", 1) }
        stage.pass(300)
        assertEquals(listOf("改写"), editor.choosing.offers.map { it.name })
        fake.says("甲、乙、丙。")
        // 回车按住没松开，后面跟着的几下不是在打字。
        fun enter(count: Int) = stage.page.onKeyDown(KeyEvent.KEYCODE_ENTER, KeyEvent(0, 0, KeyEvent.ACTION_DOWN, KeyEvent.KEYCODE_ENTER, count))
        enter(0)
        val rest = editor.draft.text
        for (count in 1..3) assertTrue(enter(count))
        assertEquals(rest, editor.draft.text, "多出来的回车落进了正文")
        stage.made()
        assertTrue(fake.seen.single().asked.endsWith("\n\n甲乙丙。"), "空行上叫的，要改的是上面那一段")
        assertFalse("/gaixie" in editor.draft.text)
        stage.tap("换上")
        assertEquals("甲、乙、丙。\n\n\n", editor.draft.text)
        // 键盘上面那一条。
        stage.tap("改写、翻译、总结")
        fake.next().say("- 总结：三个字").end()
        stage.tap("总结")
        stage.made()
        assertFalse(stage.canTap("换上"))
        assertFalse(stage.canTap("放在后面"), "只看的也能放进去")
        assertTrue(stage.canTap("拷贝"))
    }

    @Test fun worksInTheSourceViewToo() {
        val stage = stage()
        val editor = stage.open(text)
        editor.turn(ViewMode.Code)
        stage.pass(600)
        val from = text.indexOf("每天")
        editor.reveal(Span(from, from + 19), isPicked = true)
        stage.pass(200)
        assertEquals(19, editor.selection.length)
        fake.says("每晚备份。")
        stage.model.aide.pick(stage.model.aide.offers(editor, editor.selection).first { it.third }.first, editor, editor.selection)
        stage.made()
        stage.shoot("ai-rewrite-code-phone")
        stage.tap("换上")
        assertTrue("每晚备份。" in editor.draft.text)
        assertEquals(editor.draft.text, "${editor.code!!.text.string(Span(0, editor.code!!.text.count))}")
        editor.undo()
        assertEquals(text, editor.draft.text)
    }

    @Test fun takesAnOwnRequest() {
        val stage = stage()
        val editor = stage.open(text)
        stage.page.setSelection(text.indexOf("每天") + 1)
        stage.model.aide.start(Shared.task("ask")!!, editor)
        stage.pass(400)
        assertFalse(stage.canTap("改"))
        fake.says("每日夜间备份数据库。")
        stage.fill("要怎么改", "写得正式一点")
        stage.tap("改")
        stage.made()
        assertTrue("写得正式一点" in fake.seen.single().asked)
        stage.tap("换上")
        assertTrue("每日夜间备份数据库。" in editor.draft.text)
    }

    @Test fun asksBeforeTheFirstSendAndSaysWhatWentWrong() {
        val stage = stage(isAllowed = false)
        val editor = stage.open(text)
        stage.page.setSelection(text.indexOf("每天") + 1)
        stage.model.aide.start(Shared.task("polish")!!, editor)
        stage.wait("先问一句") { stage.canTap("取消") }
        stage.tap("取消")
        assertNull(stage.doing, "不发就收起来")
        assertTrue(fake.seen.isEmpty())
        fake.fails(401, "bad key")
        stage.model.aide.start(Shared.task("polish")!!, editor)
        stage.wait("再问") { stage.canTap("发") }
        stage.tap("发")
        stage.made()
        assertTrue(stage.said().any { "密钥不对，或者没有权限" in it }, "${stage.said()}")
        fake.says("好了。")
        stage.tap("再试")
        stage.wait("这回成了") { stage.canTap("换上") }
        assertNotNull(stage.doing)
    }

    /** 没点头的，写好的要求还在格子里；正写着换了一种语言，重新来过。 */
    @Test fun keepsTheRequestWhenNotSentAndStartsOverForAnotherLanguage() {
        val stage = stage(isAllowed = false)
        val editor = stage.open(text)
        stage.model.aide.start(Shared.task("ask")!!, editor)
        stage.pass(400)
        stage.fill("要怎么改", "写得正式一点")
        stage.tap("改")
        stage.wait("先问一句") { stage.canTap("取消") }
        stage.tap("取消")
        assertEquals("写得正式一点", stage.filled("要怎么改"))
        assertTrue(fake.seen.isEmpty())
        stage.tap("改")
        stage.wait("再问") { stage.canTap("发") }
        fake.next().say("Back up")
        stage.tap("发")
        stage.wait("出字") { stage.parts().isNotEmpty() }
        stage.tap("收起")
        fake.next().say("Back up")
        stage.model.aide.start(Shared.task("translate")!!, editor)
        stage.wait("出字") { stage.parts().isNotEmpty() }
        fake.says("バックアップ。")
        stage.tap("英文")
        stage.tap("日文")
        stage.made()
        assertTrue("翻译成日文" in fake.seen.last().asked)
        assertEquals("バックアップ。", stage.doing!!.made!!.words)
    }

    /** 锁着的只能看：不给改写，翻译写好了只能拷贝。 */
    @Test fun onlyReadsWhatIsLocked() {
        val stage = stage()
        stage.library.places[0] = Place(stage.library.place.id, "随手记", Place.Origin.Own, isReadOnly = true)
        val editor = stage.open(text)
        assertTrue(editor.isLocked)
        val picked = Span(text.indexOf("每天"), text.indexOf("每天") + 19)
        val offers = stage.model.aide.offers(editor, picked).filter { it.third }
        assertEquals(listOf("翻译", "更多改法…"), offers.map { it.second })
        assertTrue(stage.model.aide.pick(offers.last().first, editor, picked))
        stage.pass(600)
        assertFalse(stage.canTap("改写"), "锁着的还列了改写")
        fake.says("Back up the database every night.")
        stage.tap("翻译")
        stage.made()
        assertFalse(stage.canTap("放在后面"))
        assertTrue(stage.canTap("拷贝"))
        assertEquals(text, editor.draft.text)
    }

    /** 等的时候换到另一个标签，再换回来，写好的还在。 */
    @Test @Config(qualifiers = "w1280dp-h800dp-xhdpi") fun waitsWhileAnotherPageIsShown() {
        val stage = stage()
        val editor = stage.open(text)
        stage.page.setSelection(text.indexOf("每天") + 1)
        val line = fake.next().say("每天")
        stage.model.aide.start(Shared.task("polish")!!, editor)
        stage.wait("出字") { stage.parts().isNotEmpty() }
        val id = stage.model.doc!!
        stage.model.show(stage.put("茶.md", "# 茶\n").id)
        stage.pass(800)
        assertFalse(stage.canTap("停"), "别的一篇上也摆着")
        line.say("晚上备份。").end()
        stage.pass(300)
        stage.model.show(id)
        stage.wait("还在") { stage.canTap("换上") }
        stage.tap("换上")
        assertEquals(text.replace("每天晚上的时候要去把数据库给备份一下。", "每天晚上备份。"), (stage.model.keeping.find(id) as Editor).draft.text)
    }

    @Test fun findsThingsToDo() {
        val stage = stage()
        val editor = stage.open(text)
        fake.says("没有")
        stage.model.aide.start(Shared.task("tasks")!!, editor)
        stage.made()
        assertTrue(stage.isShowing("没有要做的事"))
        assertFalse(stage.canTap("放在后面"))
        fake.says("- [ ] 每个月恢复一次")
        stage.tap("重来")
        stage.wait("有了") { stage.canTap("放在后面") }
        stage.tap("放在后面")
        assertEquals(text + "\n- [ ] 每个月恢复一次\n", editor.draft.text)
    }

    @Test @Config(qualifiers = "w1280dp-h800dp-xhdpi") fun showsBothSidesOnATablet() {
        val stage = stage(isDark = true)
        val editor = stage.open(text)
        stage.page.setSelection(text.indexOf("每天") + 1)
        fake.says("每天晚上备份数据库。")
        stage.model.aide.start(Shared.task("polish")!!, editor)
        stage.made()
        stage.shoot("ai-rewrite-tablet-dark")
        assertTrue(stage.canTap("换上"))
    }

    /** “自己说要怎么改”里写的新密码也不发出去：说藏了几处；说不清哪一个是哪一个的，不能换上旧的那个。 */
    @Test fun neverPutsTheOldPasswordBackForTheNewOne() {
        val own = "家里 WiFi 密码：old-pass-88"
        val stage = stage()
        val editor = stage.open("# 家里\n\n$own\n")
        stage.page.setSelection(editor.draft.text.indexOf(own), editor.draft.text.indexOf(own) + own.length)
        stage.model.aide.start(Shared.task("ask")!!, editor)
        stage.pass(300)
        fake.says("家里 WiFi 密码：［像是密钥，没有发送］")
        stage.fill("要怎么改", "把密码改成 tea-2026-home")
        stage.tap("改", 200)
        stage.made()
        assertFalse("tea-2026" in fake.seen.single().words || "old-pass" in fake.seen.single().words)
        assertTrue(stage.isShowing("有 2 处没发"), "${stage.said()}")
        assertFalse(stage.canTap("换上"), "换上去的还是旧密码")
        stage.shoot("ai-two-secrets-phone")
        fake.says("家里 WiFi 密码：［像是密钥 2，没有发送］，新的是［像是密钥 1，没有发送］")
        stage.tap("重来", 200)
        stage.made()
        stage.tap("换上")
        assertEquals("# 家里\n\n$own，新的是tea-2026-home\n", editor.draft.text)
    }

    /** 走全程：光标停在 ⏐ 那里续写，点“放在后面”。按一次撤销就回到原样。 */
    private fun Stagehand.goesOn(text: String, words: String): String {
        val editor = open(text.replace("⏐", ""))
        val was = editor.draft.text
        page.requestFocus()
        page.setSelection(text.indexOf('⏐'))
        fake.says(words)
        model.aide.start(Shared.task("continue")!!, editor)
        made()
        tap("放在后面")
        return editor.draft.text.also { editor.undo(); assertEquals(was, editor.draft.text, "撤销一次没有回到原样") }
    }

    /** 续写从光标那里写起，不粘到上一行；插不进东西的几种，放在整块后面。换行照这一篇的。 */
    @Test fun goesOnFromWhereTheCaretIs() {
        val stage = stage()
        val table = "| 茶 | 水温 |\n| --- | --- |\n| 龙井 | 80 |⏐\n| 岩茶 | 100 |\n"
        val cases = listOf(
            Triple("# 春游\n\n⏐", "四月的风还有点凉。", "# 春游\n\n四月的风还有点凉。"),
            Triple("- 买茶\n- ⏐", "- 洗壶\n- 晒茶", "- 买茶\n- 洗壶\n- 晒茶"),
            Triple("今天下雨。⏐\n", "于是没出门。\n\n在家喝茶。", "今天下雨。\n\n于是没出门。\n\n在家喝茶。\n"),
            Triple(table, "| 铁观音 | 95 |", table.replace("⏐", "") + "\n| 铁观音 | 95 |\n"),
            Triple("---\ntitle: 茶⏐\ntags: [水]\n---\n\n正文\n", "写了几行。", "---\ntitle: 茶\ntags: [水]\n---\n\n写了几行。\n\n正文\n"),
        )
        for ((text, words, want) in cases) {
            assertEquals(want, stage.goesOn(text, words))
            assertEquals(want.replace("\n", "\r\n"), stage.goesOn(text.replace("\n", "\r\n"), words))
        }
    }

    /** 从斜杠叫出来的，光标正好停在新的一行上。 */
    @Test fun goesOnAfterASlash() {
        val stage = stage()
        val editor = stage.open("# 春游\n\n")
        stage.page.requestFocus()
        stage.page.setSelection(6)
        val keys = stage.page.onCreateInputConnection(EditorInfo())!!
        "/xuxie".forEach { keys.commitText("$it", 1) }
        stage.pass(300)
        assertEquals(listOf("续写"), editor.choosing.offers.map { it.name })
        fake.says("四月的风还有点凉。")
        stage.page.onKeyDown(KeyEvent.KEYCODE_ENTER, KeyEvent(KeyEvent.ACTION_DOWN, KeyEvent.KEYCODE_ENTER))
        stage.made()
        stage.tap("放在后面")
        assertEquals("# 春游\n\n四月的风还有点凉。", editor.draft.text)
    }

    /** 整篇的、光标前面的，开头和回答没有关系：笔记自己以围栏、引导句开头，回答外面包的照样去掉。选中的才比。 */
    @Test fun comparesOnlyWhatWasPicked() {
        val stage = stage()
        assertEquals("```py\na = 1\nprint(a)\n```\n后\n", stage.goesOn("```py\na = 1\n⏐\n```\n后\n", "```py\nprint(a)\n```"))
        val editor = stage.open("今天：\n- 买茶\n")
        fake.says("好的，以下是待办：\n- [ ] 买茶")
        stage.model.aide.start(Shared.task("tasks")!!, editor)
        stage.made()
        assertEquals("- [ ] 买茶", stage.doing!!.made!!.words)
        val code = "```py\na = 1\n```"
        val other = stage.open("$code\n")
        stage.page.setSelection(0, code.length)
        fake.says("```py\nb = 1\n```")
        stage.model.aide.start(Shared.task("translate")!!, other)
        stage.made()
        assertEquals("```py\nb = 1\n```", stage.doing!!.made!!.words)
    }

    /** 等的时候在前面多打了几个字：整篇的照样放在最后，续写的照样放在光标那里。 */
    @Test fun fitsInEvenWhenTheRestHasChanged() {
        val stage = stage()
        fun type(editor: Editor, at: Int, words: String) = editor.change(TextChange(listOf(TextEdit(Span.at(at), words)), Span.at(at + words.length)))
        val editor = stage.open(text)
        val line = fake.next()
        stage.model.aide.start(Shared.task("tasks")!!, editor)
        stage.pass(300)
        type(editor, 2, "异地")
        line.say("- [ ] 每个月恢复一次").end()
        stage.made()
        stage.tap("放在后面")
        assertEquals(text.replace("# 备份", "# 异地备份") + "\n- [ ] 每个月恢复一次\n", editor.draft.text)

        val other = stage.open("# 春游\n\n今天下雨\n\n后\n")
        val at = other.draft.text.indexOf("\n\n后")
        stage.page.setSelection(at)
        val next = fake.next()
        stage.model.aide.start(Shared.task("continue")!!, other)
        stage.pass(300)
        type(other, 2, "四月")
        type(other, at + 2, "了")
        next.say("，没出门。").end()
        stage.made()
        stage.tap("放在后面")
        assertEquals("# 四月春游\n\n今天下雨了，没出门。\n\n后\n", other.draft.text)
    }

    /** 没给它看完的，重来、换一种语言以后也还是没看完。 */
    @Test fun remembersWhatItDidNotSee() {
        val stage = stage()
        stage.get { stage.model.aide.run { assistant.setModel(provider!!, Model("small", "small", 1000)) } }
        val long = (1..200).joinToString("") { "第${it}句一二三四五六七八九。" } + "\n"
        val editor = stage.open(long)
        fun isPartly() = stage.said().any { "字没给它看" in it }
        fake.says("短。")
        stage.model.aide.start(Shared.task("polish")!!, editor)
        stage.made()
        val first = stage.said().first { "字没给它看，不能换上" in it }
        fake.says("还是短。")
        stage.tap("重来")
        stage.wait("又写好") { stage.doing?.made?.words == "还是短。" }
        assertTrue(first in stage.said(), "${stage.said()}")
        assertFalse(stage.canTap("换上"))
        assertEquals(fake.seen[0].asked, fake.seen[1].asked)

        fake.says("Short.")
        stage.model.aide.start(Shared.task("translate")!!, editor)
        stage.made()
        assertTrue(isPartly())
        fake.says("短い。")
        stage.tap("英文")
        stage.tap("日文")
        stage.wait("又写好") { stage.doing?.made?.words == "短い。" }
        assertTrue(isPartly(), "${stage.said()}")
    }

    /** 重来没成的，写好的那一份放回来，说一句为什么。 */
    @Test fun keepsTheGoodOneWhenRedoingFails() {
        val stage = stage()
        val editor = stage.open(text)
        stage.page.setSelection(text.indexOf("每天") + 2)
        fake.says("Back up.")
        stage.model.aide.start(Shared.task("translate")!!, editor)
        stage.made()
        fun isBack(why: String) {
            stage.wait("停下") { stage.doing?.live == null }
            assertEquals("Back up.", stage.doing?.made?.words, "写好的那一份没了")
            assertTrue(stage.canTap("放在后面"))
            assertTrue(stage.said().any { "没重来成：" in it && why in it }, "${stage.said()}")
        }
        fake.fails(401, "bad key")
        stage.tap("重来")
        isBack("密钥不对，或者没有权限")
        // 出了半句就断的，也不如原来那一份。
        fake.next().say("Back").hang()
        stage.tap("重来")
        isBack("连接断了")
        // 换一种语言没成，标着的也还是原来那一种。
        fake.fails(401, "bad key")
        stage.tap("英文")
        stage.tap("日文")
        isBack("密钥不对，或者没有权限")
        assertEquals("英文", stage.doing!!.language)
        // 还没出字就按了停。
        fake.next().think("想")
        stage.tap("重来")
        stage.wait("在想") { stage.said().any { it.startsWith("正在想") } }
        stage.tap("停")
        isBack("停下了")
        // 系统不让连，没有发。
        stage.model.aide.reach = { false }
        stage.tap("重来")
        isBack("没有发")
        stage.model.trouble = null
        stage.model.aide.reach = { true }
        // 等的时候前面多打了字，放回来的还是放在那一段后面。
        val line = fake.next(FakeModel.Line(401))
        stage.tap("重来")
        editor.change(TextChange(listOf(TextEdit(Span.at(2), "异地")), Span.at(4)))
        line.raw("{}").hang()
        isBack("密钥不对，或者没有权限")
        fake.says("Back it up.")
        stage.tap("重来")
        stage.wait("这回成了") { stage.doing?.made?.words == "Back it up." }
        assertFalse(stage.said().any { "没重来成" in it })
        stage.tap("放在后面")
        assertEquals(text.replace("# 备份", "# 异地备份").replace("备份一下。\n", "备份一下。\n\nBack it up.\n"), editor.draft.text)
    }

    /** 重来出了半句，自己按的停：半句留着看，原来那一份也还要得回来。 */
    @Test fun givesTheGoodOneBackAfterStoppingHalfway() {
        val stage = stage()
        val editor = stage.open(text)
        stage.page.setSelection(text.indexOf("每天") + 2)
        fake.says("每晚备份。")
        stage.model.aide.start(Shared.task("polish")!!, editor)
        stage.made()
        assertFalse(stage.canTap("用原来那份"))
        fake.next().say("每天晚上")
        stage.tap("重来")
        stage.wait("出字") { stage.parts().any { "每天晚上" in "${it.text}" } }
        stage.tap("停")
        stage.made()
        assertTrue(stage.isShowing("没写完，只能拷贝"))
        assertFalse(stage.canTap("换上"))
        stage.tap("用原来那份")
        assertFalse(stage.canTap("用原来那份"))
        stage.tap("换上")
        assertEquals(text.replace("每天晚上的时候要去把数据库给备份一下。", "每晚备份。"), editor.draft.text)
    }

    /** 手机上按返回，先收卡片，再退出这一篇。正写着的先停下，出来的字留着。 */
    @Test fun goesBackOneStepAtATime() {
        val stage = stage()
        val editor = stage.open(text)
        stage.page.setSelection(text.indexOf("每天") + 2)
        fake.next().say("每天晚上")
        stage.model.aide.start(Shared.task("polish")!!, editor)
        stage.wait("出字") { stage.parts().isNotEmpty() }
        stage.back()
        assertEquals(editor.doc, stage.model.doc, "一下就退出去了")
        assertEquals("每天晚上", stage.doing?.made?.words)
        assertTrue(stage.isShowing("没写完，只能拷贝"))
        // 面板盖在上面的，先收面板。
        stage.model.aide.put(true)
        stage.pass(600)
        stage.back()
        assertFalse(stage.model.aide.isOpen)
        assertNotNull(stage.doing)
        stage.back()
        assertEquals(editor.doc, stage.model.doc)
        assertNull(stage.doing)
        assertEquals(text, editor.draft.text)
        stage.back()
        assertNull(stage.model.doc)
        // 自己说要怎么改，写了一半的也是先收卡片。
        val other = stage.open(text)
        stage.model.aide.start(Shared.task("ask")!!, other)
        stage.pass(400)
        stage.fill("要怎么改", "写得正式一点")
        stage.back()
        assertEquals(other.doc, stage.model.doc)
        assertNull(stage.doing)
    }

    /** 手机上从卡片里、正文里点了链接去看别的一篇：写好的留着，回来还在；没开过的面板不会冒出来。 */
    @Test fun keepsTheResultWhileLookingElsewhere() {
        val stage = stage()
        val tea = stage.put("茶.md", "# 茶\n\n喝茶。\n")
        val editor = stage.open(text)
        stage.page.setSelection(text.indexOf("每天") + 2)
        fake.says("Drink [[茶]] daily.")
        stage.model.aide.start(Shared.task("translate")!!, editor)
        stage.made()
        stage.parts().single().tap("茶")
        stage.wait("翻过去") { stage.model.doc == tea.id && stage.model.keeping.find(tea.id) != null }
        stage.pass(600)
        assertFalse(stage.canTap("放在后面"), "卡片跟到别的一篇去了")
        stage.back()
        assertFalse(stage.model.aide.isOpen, "没开过的面板冒出来了")
        assertEquals(editor.doc, stage.model.doc)
        stage.wait("还在") { stage.canTap("放在后面") }
        // 从别处走的也一样；放进去以后，离开就照平常收掉。
        stage.model.show(tea.id)
        stage.pass(800)
        stage.model.show(editor.doc)
        stage.wait("还在") { stage.canTap("放在后面") }
        stage.tap("放在后面")
        val now = (stage.model.keeping.find(editor.doc) as Editor).draft.text
        assertEquals(text.replace("备份一下。\n", "备份一下。\n\nDrink [[茶]] daily.\n"), now)
        stage.model.show(tea.id)
        stage.pass(1_500)
        assertNull(stage.model.keeping.find(editor.doc))
    }

    // 写着、写好没点的那一篇删掉了

    private fun withShed(work: (Shed, Stagehand) -> Unit) = Shed().let { shed ->
        try {
            shed.put("茶.md", "# 茶\n\n喝茶。\n")
            shed.look()
            work(shed, Stagehand(shelf = shed.library, assistant = fake.assistant()).also { stage -> stage.wait("载入") { stage.model.isLoaded && stage.model.docs.isNotEmpty() } })
        } finally {
            shed.close()
        }
    }

    private fun Stagehand.show(name: String): Editor {
        val id = model.docs.first { it.name == name }.id
        model.show(id)
        return shown(id)
    }
    private fun Stagehand.shown(id: DocID): Editor {
        wait("打开") { model.doc == id && model.keeping.find(id) != null && page.editor.doc == id }
        pass(400)
        return page.editor
    }

    /** 今天的日记，写上一段，存好。 */
    private fun Stagehand.today(): Editor {
        val was = model.doc
        model.today()
        wait("日记") { model.doc != null && model.doc != was }
        return shown(model.doc!!)
    }
    private fun Stagehand.write(editor: Editor, words: String) {
        editor.change(TextChange(listOf(TextEdit(Span.at(editor.draft.text.length), words)), Span.at(editor.draft.text.length + words.length - 1)))
        wait("存好") { !editor.isWaiting }
    }

    /** 又建了同名的一篇：是新的那一篇，写进去的也只有新的。 */
    private fun startsAfresh(shed: Shed, stage: Stagehand, old: Editor) {
        stage.wait("收掉") { stage.model.keeping.find(old.doc) == null }
        val editor = stage.today()
        assertFalse("旧的一段" in editor.draft.text, "打开的是删掉了的那一篇：${editor.draft.text}")
        assertNull(editor.doing)
        assertFalse(stage.canTap("放在后面"))
        stage.write(editor, "新的一段。\n")
        val file = shed.room.resolve("日记").listFiles()!!.single { it.name.endsWith(".md") }
        assertTrue("新的一段" in file.readText() && "旧的一段" !in file.readText(), file.readText())
    }

    /** 开着的那一篇写好了没点，就把它删了：卡片和旧的正文都收掉，不等着同名的下一篇。 */
    @Test @Config(qualifiers = "w1280dp-h800dp-xhdpi") fun letsGoOfADeletedNoteOnTablets() = withShed { shed, stage ->
        stage.show("茶")
        val editor = stage.today()
        stage.write(editor, "旧的一段。\n")
        fake.says("An old one.")
        stage.model.aide.start(Shared.task("translate")!!, editor)
        stage.made()
        stage.model.trash(stage.model.find(editor.doc)!!)
        stage.wait("删掉") { stage.model.doc != editor.doc && stage.model.find(editor.doc) == null }
        stage.pass(1_000)
        assertEquals("茶", stage.model.doc?.let(stage.model::find)?.name)
        startsAfresh(shed, stage, editor)
    }

    /** 从卡片走开了，再从别处删掉它，也一样。中间改过名的也认得。正写着的那一次停下来。 */
    @Test fun letsGoOfADeletedNoteOnPhones() = withShed { shed, stage ->
        val editor = stage.today()
        stage.write(editor, "旧的一段。\n")
        fake.says("See [[茶]].")
        stage.model.aide.start(Shared.task("translate")!!, editor)
        stage.made()
        stage.parts().single().tap("茶")
        stage.wait("翻过去") { stage.model.doc?.let(stage.model::find)?.name == "茶" }
        val tea = stage.shown(stage.model.doc!!)
        fake.next().say("Tea")
        stage.model.aide.start(Shared.task("translate")!!, tea)
        stage.wait("出字") { stage.parts().any { "Tea" in "${it.text}" } }
        stage.model.go(AppModel.Section.Files)
        stage.pass(800)
        assertNotNull(stage.model.keeping.find(editor.doc), "写好了没点的，走开就没了")
        val doing = tea.doing!!
        assertNotNull(doing.live)

        stage.model.rename(stage.model.find(tea.doc)!!, "红茶")
        stage.wait("改好名") { stage.model.find(tea.doc)?.path == "红茶.md" }
        stage.model.trash(stage.model.find(tea.doc)!!)
        stage.wait("删掉") { stage.model.find(tea.doc) == null }
        stage.pass(800)
        assertNull(doing.live, "删掉了还在写，照样算钱")
        assertNull(stage.model.keeping.find(tea.doc))
        assertNotNull(stage.model.keeping.find(editor.doc), "别的一篇也跟着收掉了")

        stage.model.trash(stage.model.find(editor.doc)!!)
        stage.wait("删掉") { stage.model.find(editor.doc) == null }
        stage.pass(800)
        startsAfresh(shed, stage, editor)
    }

    /** 是在别的设备上删掉的，这边手上还留着：同名的再建一篇，看到的、写进去的也只有新的。 */
    @Test fun startsAfreshAfterItWasDeletedElsewhere() = withShed { shed, stage ->
        val editor = stage.today()
        stage.write(editor, "旧的一段。\n")
        fake.says("An old one.")
        stage.model.aide.start(Shared.task("translate")!!, editor)
        stage.made()
        stage.show("茶")
        val file = shed.room.resolve("日记").listFiles()!!.single { it.name.endsWith(".md") }
        file.delete()
        shed.look()
        stage.wait("没了") { stage.model.find(editor.doc) == null }
        val now = stage.today()
        stage.wait("是新的") { "旧的一段" !in now.draft.text }
        stage.write(now, "新的一段。\n")
        assertTrue("新的一段" in file.readText() && "旧的一段" !in file.readText(), file.readText())
    }

    /** 两边都改过、留了原来的：另一份删掉了，手上写着的那一次也停下来。 */
    @Test fun letsGoOfTheCopyThatWasNotKept() = withShed { shed, stage ->
        shed.put("茶（冲突 手机 2026-12-24 1000）.md", "# 茶\n\n喝红茶。\n")
        shed.look()
        stage.wait("看见了") { stage.model.clashes.size == 1 }
        val copy = stage.model.clashes.single()
        stage.model.show(copy.id)
        val editor = stage.shown(copy.id)
        fake.next().say("Black")
        stage.model.aide.start(Shared.task("translate")!!, editor)
        stage.wait("出字") { stage.parts().any { "Black" in "${it.text}" } }
        val doing = editor.doing!!
        stage.model.go(AppModel.Section.Shelf)
        stage.pass(800)
        stage.tap("《茶》两边都改过")
        stage.wait("看得到") { stage.canTap("留原来的") }
        stage.tap("留原来的")
        stage.wait("删掉") { stage.model.clashes.isEmpty() }
        stage.pass(800)
        assertNull(doing.live, "删掉了还在写，照样算钱")
        assertNull(stage.model.keeping.find(copy.id))
    }

    /** 等它想的时候，字再大，“停”和“收起”都点得到。 */
    @Test fun canAlwaysBeStopped() {
        fun check(scale: Float, task: String, name: String) {
            RuntimeEnvironment.setFontScale(scale)
            val stage = stage()
            val editor = stage.open(text)
            stage.page.setSelection(text.indexOf("每天") + 2)
            fake.next().think("想")
            stage.model.aide.start(Shared.task(task)!!, editor)
            if (task == "ask") { stage.pass(400); stage.fill("要怎么改", "写得正式一点"); stage.tap("改") }
            stage.wait("在想") { stage.said().any { it.startsWith("正在想") } }
            stage.pass(400)
            val (density, width) = stage.activity.resources.displayMetrics.let { it.density to it.widthPixels }
            for (words in listOf("停", "收起")) stage.spot(words).let { assertTrue(it.width >= 34 * density - 1 && it.height >= 34 * density - 1 && it.right <= width, "$scale $task：“$words”被挤没了：$it") }
            stage.shoot("ai-thinking-$name")
            stage.tap("停")
            // 自己写要求的，写的话还在，卡片要自己收。
            if (task == "ask") stage.tap("收起")
            assertNull(stage.doing)
        }
        check(2f, "translate", "phone-huge")
        check(1.5f, "ask", "phone-large")
        RuntimeEnvironment.setQualifiers("w360dp-h740dp-xhdpi")
        check(1f, "ask", "phone-narrow")
    }
}
