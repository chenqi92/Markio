package com.welape.markio.editor

import android.view.KeyEvent
import android.view.inputmethod.BaseInputConnection
import com.welape.markio.Bench
import com.welape.markio.MemoryLibrary
import com.welape.markio.OnScreen
import com.welape.markio.Stagehand
import com.welape.markio.library.DocCard
import java.time.Instant
import java.util.UUID
import kotlin.test.assertEquals
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config

/** 边写边挑：行首的 `/`，和 `[[` 后面的篇名、小节。 */
@RunWith(RobolectricTestRunner::class)
class ChoosingTest : OnScreen() {
    private val Bench.offers get() = editor.choosing.offers.map { it.name }

    private fun bench(text: String, vararg others: Pair<String, String>): Bench {
        val library = MemoryLibrary()
        for ((path, words) in others) library.put(path, words)
        return Bench(text, library = library).also { bench -> CoroutineScope(Dispatchers.Main).launch { bench.model.refresh() }; bench.pass(60) }
    }

    @Test fun slashTurnsTheLineIntoSomething() {
        val bench = bench("上\n\n")
        bench.focus()
        bench.type("/")
        assertEquals(FormatItem.commands.map { it.name }, bench.offers)
        bench.type("db")
        assertEquals(listOf("待办", "大标题"), bench.offers, "拼音正好的在前")
        // 键盘上的回车就是挑它。
        bench.type("\n")
        assertEquals("上\n\n- [ ] ", bench.text)
        assertEquals(emptyList(), bench.offers)
        assertEquals(bench.text.length, bench.page.selectionStart)
        // 撤销一次，回到刚打完的样子。
        bench.press(KeyEvent.KEYCODE_Z, KeyEvent.META_CTRL_ON)
        assertEquals("上\n\n/db", bench.text)
        bench.press(KeyEvent.KEYCODE_Y, KeyEvent.META_CTRL_ON)
        assertEquals("上\n\n- [ ] ", bench.text)
    }

    @Test fun keysWalkTheListAndEscapeKeepsWords() {
        val bench = bench("")
        bench.focus()
        // 中文输入法里顿号就是斜杠的位置。
        bench.type("、标题")
        assertEquals(listOf("标题", "大标题", "小标题"), bench.offers, "说得正好的排在前面")
        bench.press(KeyEvent.KEYCODE_DPAD_DOWN); bench.press(KeyEvent.KEYCODE_DPAD_DOWN)
        assertEquals(2, bench.editor.choosing.chosen)
        bench.press(KeyEvent.KEYCODE_DPAD_DOWN)
        assertEquals(0, bench.editor.choosing.chosen)
        bench.press(KeyEvent.KEYCODE_ESCAPE)
        assertEquals(emptyList(), bench.offers)
        assertEquals("、标题", bench.text)
        // 说了不要，接着写也不再问；这时候回车是平常的回车。
        bench.type("三")
        assertEquals(emptyList(), bench.offers)
        bench.type("\n")
        assertTrue(bench.text.startsWith("、标题三\n"))
        bench.type("/bg"); bench.press(KeyEvent.KEYCODE_ENTER)
        assertTrue("|  |  |\n| --- | --- |" in bench.text, bench.text)
        bench.type("茶")
        assertTrue("| 茶 |  |" in bench.text || "| 茶|  |" in bench.text, bench.text)
    }

    @Test fun slashElsewhereIsJustASlash() {
        val bench = bench("1/2\n\n```\n\n```\n")
        bench.focus(3); bench.type("/")
        assertEquals(emptyList(), bench.offers)
        bench.focus(bench.text.indexOf("```\n") + 4); bench.type("/")
        assertEquals(emptyList(), bench.offers, "代码里不问")
        bench.focus(0); bench.type("a/b")
        assertEquals(emptyList(), bench.offers)
    }

    @Test fun picturesAndInkAreHandedToTheScreen() {
        val bench = bench("")
        val asked = ArrayList<FormatItem.Extra>()
        bench.editor.choosing.reach = asked::add
        bench.focus()
        bench.type("/tp"); bench.type("\n")
        assertEquals(listOf(FormatItem.Extra.Picture), asked)
        assertEquals("", bench.text)
    }

    @Test fun linksOfferNotesNearby() {
        val bench = bench("看", "读书/水经注.md" to "", "读书/茶.md" to "", "茶.md" to "", "茶经.md" to "")
        bench.focus()
        bench.type("[[茶")
        assertEquals(listOf("茶", "茶", "茶经"), bench.offers)
        assertEquals("读书", bench.editor.choosing.offers[0].note)
        bench.editor.choosing.choose(bench.editor.choosing.offers[2])
        bench.idle()
        assertEquals("看[[茶经]]", bench.text)
        assertEquals(bench.text.length, bench.page.selectionStart)
        assertNotNull(bench.page.editableText.getSpans(3, 3, Leads::class.java).firstOrNull())
        // 同名的写上在哪里，才不会连错。
        bench.type("[[茶")
        bench.editor.choosing.choose(bench.editor.choosing.offers[0])
        assertEquals("看[[茶经]][[读书/茶]]", bench.text)
        // 后面已经有收尾的，不多写一个。
        bench.type("[[]]"); bench.page.setSelection(bench.text.length - 2); bench.type("水")
        bench.editor.choosing.choose(bench.editor.choosing.offers[0])
        assertEquals("看[[茶经]][[读书/茶]][[水经注]]", bench.text)
    }

    @Test fun otherPlacesAreNotOffered() {
        val bench = bench("")
        val away = UUID(0, 9)
        val id = UUID(9, 9)
        bench.library.files[id] = MemoryLibrary.File(DocCard(id, away, "别处的茶.md", "别处的茶", "", Instant.now()), "")
        CoroutineScope(Dispatchers.Main).launch { bench.model.refresh() }; bench.pass(60)
        bench.focus(); bench.type("[[茶")
        assertEquals(emptyList(), bench.offers, "连过去也找不到的，不列")
    }

    @Test fun headingsOfAnotherNoteAndOfThisOne() {
        val bench = bench("# 甲\n\n## 乙 [旧]\n\n", "茶经.md" to "# 一之源\n\n## 二之具\n\n## 二之具\n")
        bench.pass(1_200)
        bench.focus()
        bench.type("[[茶经#")
        bench.pass(200)
        assertEquals(listOf("一之源", "二之具", "二之具"), bench.offers)
        bench.type("具")
        assertEquals(listOf("二之具", "二之具"), bench.offers)
        bench.editor.choosing.choose(bench.editor.choosing.offers[1])
        assertTrue(bench.text.endsWith("[[茶经#二之具-1]]"), bench.text)
        bench.type("[[#乙")
        assertEquals(listOf("乙 [旧]"), bench.offers)
        bench.type("\n")
        assertTrue(bench.text.endsWith("[[#乙-旧]]"), bench.text)
    }

    @Test fun askedOnlyWhileTyping() {
        val bench = bench("看[[数\n\n```\n码\n```\n", "数一.md" to "")
        val choosing = bench.editor.choosing
        bench.focus(4)
        assertNull(choosing.words)
        bench.type("一")
        assertEquals("数一", choosing.words)
        bench.focus(4)
        assertEquals("数", choosing.words)
        bench.focus(1)
        assertNull(choosing.words)
        bench.focus(4)
        assertNull(choosing.words)
        bench.focus(bench.text.indexOf('码') + 1)
        bench.type("[[")
        assertNull(choosing.words)
    }

    /** 列着东西的时候拼音照常拼，不催它定；手指点了才定下来。 */
    @Test fun composingIsNotDisturbed() {
        val bench = bench("", "cha 经.md" to "", "茶经.md" to "")
        bench.focus()
        bench.type("[[")
        bench.compose("c"); bench.compose("ch"); bench.compose("cha")
        assertEquals("[[cha", bench.text)
        assertEquals(2, BaseInputConnection.getComposingSpanStart(bench.page.editableText))
        assertEquals(listOf("cha 经"), bench.offers)
        // 拼着的时候按回车，是输入法的事，不能当成挑中了。
        bench.press(KeyEvent.KEYCODE_ENTER)
        assertTrue(bench.text.startsWith("[[cha") && "]]" !in bench.text, bench.text)
        val again = bench("", "cha 经.md" to "", "茶经.md" to "")
        again.focus(); again.type("[["); again.compose("cha"); again.commit("茶")
        assertEquals(listOf("茶经"), again.offers)
        val touch = bench("", "cha 经.md" to "")
        touch.focus(); touch.type("[["); touch.compose("cha")
        touch.editor.choosing.choose(touch.editor.choosing.offers[0]); touch.idle()
        assertEquals("[[cha 经]]", touch.text)
        assertEquals(-1, BaseInputConnection.getComposingSpanStart(touch.page.editableText))
        touch.type("好")
        assertEquals("[[cha 经]]好", touch.text)
    }

    @Test @Config(qualifiers = "w400dp-h850dp-xhdpi") fun phoneShowsAStrip() {
        val stage = Stagehand()
        val card = stage.put("笔记.md", "# 今天\n\n")
        stage.put("茶经.md", "一"); stage.put("茶叶蛋.md", "二")
        stage.model.show(card.id); stage.pass(600)
        stage.page.run { requestFocus(); setSelection(length()) }
        stage.keyboard(300)
        val keys = stage.page.onCreateInputConnection(android.view.inputmethod.EditorInfo())!!
        keys.commitText("/", 1); stage.pass(400)
        assertTrue(stage.canTap("大标题"))
        stage.shoot("挑-手机-斜杠")
        stage.tap("待办")
        assertEquals("# 今天\n\n- [ ] ", stage.page.editableText.toString())
        for (one in "[[茶") keys.commitText("$one", 1)
        stage.pass(400)
        assertTrue(stage.canTap("茶叶蛋"))
        stage.shoot("挑-手机-双链")
        stage.back()
        assertTrue(!stage.canTap("茶叶蛋"), "返回先收起来")
        assertEquals("# 今天\n\n- [ ] [[茶", stage.page.editableText.toString())
    }

    @Test @Config(qualifiers = "w1280dp-h800dp-land-hdpi") fun tabletShowsAListAtTheCaret() {
        for (isDark in listOf(false, true)) {
            val stage = Stagehand(isDark = isDark)
            val card = stage.put("笔记.md", "# 今天\n\n一段\n\n")
            for (name in listOf("茶经", "茶叶蛋", "读书/茶")) stage.put("$name.md", "一")
            stage.model.show(card.id); stage.pass(600)
            stage.page.run { requestFocus(); setSelection(length()) }
            val keys = stage.page.onCreateInputConnection(android.view.inputmethod.EditorInfo())!!
            keys.commitText("/", 1); stage.pass(400)
            val caret = assertNotNull(stage.page.caretBox)
            val row = stage.spot("大标题")
            assertTrue(row.top > caret.bottom - 1 && row.left < caret.left + 200, "$row 光标 $caret")
            stage.shoot("挑-平板-斜杠${if (isDark) "-夜" else ""}")
            stage.page.setSelection(stage.page.length()); keys.deleteSurroundingText(1, 0)
            for (one in "[[茶") keys.commitText("$one", 1)
            stage.pass(400)
            stage.shoot("挑-平板-双链${if (isDark) "-夜" else ""}")
        }
    }
}
