package com.welape.markio.editor

import android.content.Intent
import android.graphics.Bitmap
import android.graphics.Canvas
import android.graphics.Paint
import android.view.accessibility.AccessibilityEvent
import com.welape.markio.OnScreen
import com.welape.markio.Shed
import com.welape.markio.Stagehand
import com.welape.markio.model.Where
import com.welape.markio.model.editor
import com.welape.markio.text.Query
import java.util.zip.ZipFile
import kotlin.test.AfterTest
import kotlin.test.assertEquals
import kotlin.test.assertNotNull
import kotlin.test.assertTrue
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.toList
import kotlinx.coroutines.launch
import kotlinx.coroutines.runBlocking
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.Shadows.shadowOf
import org.robolectric.annotation.Config
import org.robolectric.annotation.GraphicsMode
import org.robolectric.shadows.ShadowLog

/** 账号块里的字哪里都不去：搜索、摘要、导出、打印、分享、带走、念给读屏的、日志。用的都是编的。 */
@RunWith(RobolectricTestRunner::class)
@GraphicsMode(GraphicsMode.Mode.NATIVE)
@Config(qualifiers = "w400dp-h850dp-xhdpi")
class SecretTest : OnScreen() {
    private val shed = Shed()
    @AfterTest fun close() = shed.close()

    private val secrets = listOf("zhang-san-7391", "松鼠桂鱼8864", "10.7.7.7")
    private val text = "# 机房\n\n开头的话\n\n```credential 生产\n用户 ${secrets[0]}\n密码 ${secrets[1]}\n```\n\n中间\n\n> ```server\n> host: ${secrets[2]}\n> ```\n\n结尾的话\n"
    private fun assertClean(what: String, words: CharSequence?) { for (secret in secrets) assertTrue(words != null && secret !in words, "$what 里有 $secret：$words") }

    private fun stage(): Stagehand {
        shed.put("机房.md", text)
        ShadowLog.clear()
        return shed.stage().also { stage ->
            stage.wait("名单") { stage.model.docs.size == 1 }
            stage.model.show(stage.model.docs[0].id)
            stage.wait("打开") { stage.model.editor != null }
            stage.pass(600)
        }
    }

    /** 记下画了哪些字。 */
    private class Ear(image: Bitmap) : Canvas(image) {
        val heard = StringBuilder()
        override fun drawTextRun(text: CharArray, index: Int, count: Int, from: Int, all: Int, x: Float, y: Float, isRtl: Boolean, paint: Paint) { heard.append(text, index, count) }
        override fun drawTextRun(text: CharSequence, start: Int, end: Int, from: Int, to: Int, x: Float, y: Float, isRtl: Boolean, paint: Paint) { heard.append(text, start, end) }
        override fun drawText(text: String, x: Float, y: Float, paint: Paint) { heard.append(text) }
        override fun drawText(text: CharSequence, start: Int, end: Int, x: Float, y: Float, paint: Paint) { heard.append(text, start, end) }
    }

    @Test fun neverLeaves() {
        val stage = stage()
        val editor = stage.model.editor!!
        assertEquals(text, editor.draft.text, "写在哪里的还在哪里")

        // 搜索和摘要
        for (secret in secrets) {
            assertEquals(emptyList(), runBlocking { shed.library.search(secret) })
            assertEquals(emptyList(), runBlocking { shed.library.grep(Query(secret)).toList().flatMap { it.hits } })
        }
        assertClean("摘要", stage.model.docs[0].excerpt)

        // 导出的网页
        var page: String? = null
        CoroutineScope(Dispatchers.Main).launch { page = Exporter.page(editor, "") }
        stage.wait("网页") { page != null }
        assertClean("网页", page)
        assertTrue("开头的话" in page!! && "结尾的话" in page!!)

        // 打印
        var sheets: PagePrinter.Sheets? = null
        CoroutineScope(Dispatchers.Main).launch { sheets = PagePrinter.lay(editor, 595f, 842f) }
        stage.wait("排好") { sheets != null }
        val ear = Ear(Bitmap.createBitmap(595, 842, Bitmap.Config.ARGB_8888))
        repeat(sheets!!.count) { sheets!!.draw(ear, it) }
        assertTrue("开头的话" in ear.heard && "结尾的话" in ear.heard, "${ear.heard}")
        assertClean("打印", ear.heard)

        // 分享原文
        stage.tap("更多"); stage.tap("分享原文")
        val sent = shadowOf(stage.activity).nextStartedActivity.getParcelableExtra(Intent.EXTRA_INTENT, Intent::class.java)!!.getStringExtra(Intent.EXTRA_TEXT)
        assertClean("分享", sent)
        assertEquals("# 机房\n\n开头的话\n\n中间\n\n", sent!!.substringBefore("> "))

        // 带走的压缩包
        stage.model.handOff(listOf(Where(shed.place, "机房.md")))
        stage.wait("看好") { stage.model.parcel?.files?.isNotEmpty() == true }
        var zip: java.io.File? = null
        stage.model.parcel!!.toZip(kotlin.io.path.createTempDirectory("带走").toFile()) { zip = it }
        stage.wait("打好") { zip != null }
        ZipFile(zip!!).use { file -> for (one in file.entries()) if (!one.isDirectory) assertClean("压缩包", file.getInputStream(one).bufferedReader().readText()) }

        assertClean("日志", ShadowLog.getLogs().joinToString("\n") { "${it.tag} ${it.msg} ${it.throwable ?: ""}" })
    }

    @Test fun screenReadersHearDots() {
        val stage = stage()
        fun said() = assertNotNull(stage.page.createAccessibilityNodeInfo().text)
        val said = said()
        assertClean("读屏", said)
        assertEquals(text.length, said.length, "位置要对得上")
        assertTrue("开头的话" in said && "结尾的话" in said && said.count { it == '•' } == 16, "$said")
        assertEquals(text.count { it == '\n' }, said.count { it == '\n' })
        // 改了几个字，系统说的那一声里也没有。
        stage.page.run { requestFocus(); setSelection(length()) }; stage.pass(200)
        val event = AccessibilityEvent(AccessibilityEvent.TYPE_VIEW_TEXT_CHANGED).also { it.beforeText = text }
        stage.page.onPopulateAccessibilityEvent(event)
        assertClean("改动", "${event.text} ${event.beforeText}")
        // 光标进去了，屏幕上露着，才念得出来。
        stage.page.setSelection(text.indexOf(secrets[1])); stage.pass(200)
        assertTrue(secrets[1] in said())
        assertTrue(secrets[2] !in said(), "另一块还收着")
        // 源码那一面也一样。
        stage.page.setSelection(0)
        stage.model.editor!!.turn(ViewMode.Code); stage.pass(600)
        stage.wait("源码") { stage.model.editor!!.code?.width != 0 && stage.model.editor!!.code != null }
        val code = stage.model.editor!!.code!!
        assertClean("源码读屏", assertNotNull(code.createAccessibilityNodeInfo().text))
        code.pick(com.welape.markio.text.Span.at(text.indexOf(secrets[1]))); stage.pass(200)
        assertTrue(secrets[1] in code.createAccessibilityNodeInfo().text)
    }
}
