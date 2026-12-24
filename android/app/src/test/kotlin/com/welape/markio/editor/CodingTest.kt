package com.welape.markio.editor

import android.view.KeyEvent
import android.view.inputmethod.EditorInfo
import com.welape.markio.OnScreen
import com.welape.markio.Shed
import com.welape.markio.Stagehand
import java.nio.charset.Charset
import kotlin.test.AfterTest
import kotlin.test.assertContentEquals
import kotlin.test.assertEquals
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner

/** 旧编码的文件：原来是什么编码还是什么编码，存不下的字说清楚，不悄悄换。 */
@RunWith(RobolectricTestRunner::class)
class CodingTest : OnScreen() {
    private val shed = Shed()
    private val old = "第一行\n采购清单和付款记录都在这里。\n".toByteArray(Charset.forName("GB18030"))
    private val file get() = shed.room.resolve("旧.md")

    @AfterTest fun clean() = shed.close()

    private fun open(): Stagehand {
        shed.put("旧.md", old)
        val stage = shed.stage()
        stage.wait("列出来") { stage.model.docs.any { it.file == "旧.md" } }
        stage.model.show(stage.model.docs.first { it.file == "旧.md" }.id)
        stage.wait("打开") { runCatching { stage.page.text.contains("采购") }.getOrDefault(false) }
        return stage
    }

    private fun Stagehand.write(words: String) {
        page.requestFocus()
        page.editableText.append(words)
    }

    @Test fun oldEncodingStays() {
        val stage = open()
        stage.write("水")
        stage.wait("存好") { file.length() > old.size }
        assertContentEquals(old + "水".toByteArray(Charset.forName("GB18030")), file.readBytes())
    }

    @Test fun wordsThatDoNotFitLeaveTheFileAlone() {
        val stage = open()
        // 旧编码里别的字都放得下，只有半个字不行。
        stage.write("茶\uD83C")
        stage.wait("说存不下") { stage.model.trouble != null || !file.readBytes().contentEquals(old) }
        assertContentEquals(old, file.readBytes(), "没答应之前，文件一个字节都不能动")
        assertTrue("第 3 行的“\uD83C”" in stage.model.trouble.orEmpty(), stage.model.trouble)
        assertEquals("茶\uD83C", stage.page.text.toString().lines().last(), "写下的字还在")
        assertNotNull(stage.model.rescues.firstOrNull() ?: stage.also { it.pass(400) }.model.rescues.firstOrNull(), "底稿也留着")

        stage.tap("取消")
        assertContentEquals(old, file.readBytes())
        assertNotNull(stage.page.editor.trouble)

        // 后悔了，从题目旁边的记号里改。
        stage.tap("没存进去"); stage.tap("改存成 UTF-8")
        stage.wait("改存") { "采购" in file.readText() }
        assertNull(stage.page.editor.trouble)
        assertEquals("UTF-8", stage.page.editor.coding.encoding.title)
    }

    /** 从键盘上面那一条改编码、改换行，照别的编码重读。 */
    /** Windows 上来的一篇，按 End 到行尾接着打：磁盘上还是一行，撤销一次就回到原样。 */
    @Test fun typesAtTheEndOfAWindowsLine() {
        shed.put("甲.md", "第一行\r\n第二行\r\n")
        val stage = shed.stage()
        stage.wait("列出来") { stage.model.docs.any { it.file == "甲.md" } }
        stage.model.show(stage.model.docs.first { it.file == "甲.md" }.id)
        stage.pass(800)
        val page = stage.page
        page.requestFocus()
        page.setSelection(0)
        page.onKeyDown(KeyEvent.KEYCODE_MOVE_END, KeyEvent(KeyEvent.ACTION_DOWN, KeyEvent.KEYCODE_MOVE_END))
        page.onCreateInputConnection(EditorInfo())!!.commitText("hao", 1)
        stage.pass(1_500)
        val file = shed.room.resolve("甲.md")
        stage.wait("存好") { file.readText() == "第一行hao\r\n第二行\r\n" }
        page.editor.undo()
        assertEquals("第一行\r\n第二行\r\n", page.editor.draft.text)
        stage.wait("又存好") { file.readText() == "第一行\r\n第二行\r\n" }
    }

    @Test fun codingFromTheBar() {
        val stage = open()
        stage.tap("更多"); stage.tap("看源码"); stage.pass(600)
        val editor = stage.model.keeping.open.single() as Editor
        editor.code!!.requestFocus(); stage.pass(400)
        stage.tap("编码和换行"); stage.shoot("手机-编码"); stage.tap("换行 CRLF")
        stage.wait("换行改好") { String(file.readBytes(), Charset.forName("GB18030")).startsWith("第一行\r\n") }
        stage.tap("编码和换行"); stage.tap("存成 UTF-16 LE")
        stage.wait("改存") { file.readBytes().take(2) == listOf(0xFF.toByte(), 0xFE.toByte()) }
        stage.tap("编码和换行"); stage.tap("照别的编码重新读…"); stage.tap("GB18030")
        // 读不通就说，文件和屏幕都是原来的样子。
        stage.wait("说读不通") { stage.model.trouble != null }
        assertTrue("采购清单" in editor.draft.text)
        assertEquals("UTF-16 LE", editor.coding.encoding.title)
    }

    @Test fun changingToUTF8FromTheQuestion() {
        val stage = open()
        stage.write("茶\uD83C")
        stage.wait("说存不下") { stage.canTap("改存成 UTF-8") }
        stage.tap("改存成 UTF-8")
        stage.wait("改存") { file.readText().startsWith("第一行") }
        assertNull(stage.model.trouble)
        assertNull(stage.page.editor.trouble)
    }
}
