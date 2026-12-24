package com.welape.markio.platform

import android.content.Intent
import android.graphics.Bitmap
import android.net.Uri
import android.os.Bundle
import com.welape.markio.OnScreen
import com.welape.markio.Shed
import com.welape.markio.Stagehand
import com.welape.markio.library.DocCard
import com.welape.markio.library.Library
import com.welape.markio.library.PlaceID
import com.welape.markio.library.Trouble
import com.welape.markio.model.editor
import java.io.ByteArrayOutputStream
import java.time.LocalDate
import kotlin.test.AfterTest
import kotlin.test.assertContentEquals
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue
import kotlinx.coroutines.runBlocking
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.RuntimeEnvironment
import org.robolectric.Shadows.shadowOf
import org.robolectric.annotation.Config

/** 从别的应用分享来的文字和图：挑了放在哪里才写，写到一半不成就当没来过。 */
@RunWith(RobolectricTestRunner::class)
@Config(qualifiers = "w390dp-h844dp-xhdpi")
class GiftTest : OnScreen() {
    private val shed = Shed()
    @AfterTest fun clean() = shed.close()
    private val today = "日记/${LocalDate.now()}.md"

    private fun all() = shed.room.walk().filter { it.isFile && "/." !in it.path.removePrefix(shed.room.path) }.associate { it.relativeTo(shed.room).path to it.readBytes() }
    private fun png(ink: Int) = ByteArrayOutputStream().also { Bitmap.createBitmap(30, 20, Bitmap.Config.ARGB_8888).apply { eraseColor(ink) }.compress(Bitmap.CompressFormat.PNG, 100, it) }.toByteArray()
    private fun file(name: String, data: ByteArray?): Uri = Uri.parse("content://outside/$name").also { uri ->
        shadowOf(RuntimeEnvironment.getApplication().contentResolver).registerInputStreamSupplier(uri) { data?.inputStream() ?: throw SecurityException("没有权限") }
    }

    private fun words(text: String?, title: String? = null) = Intent(Intent.ACTION_SEND).setType("text/plain").putExtra(Intent.EXTRA_TEXT, text).putExtra(Intent.EXTRA_SUBJECT, title)
    private fun files(type: String, vararg all: Uri) = if (all.size == 1) Intent(Intent.ACTION_SEND).setType(type).putExtra(Intent.EXTRA_STREAM, all[0]) else Intent(Intent.ACTION_SEND_MULTIPLE).setType(type).putParcelableArrayListExtra(Intent.EXTRA_STREAM, arrayListOf(*all))

    private fun Stagehand.share(intent: Intent) { model.receive(intent.toGift()!!); pass(800) }
    private fun Stagehand.done() { wait("放好并打开") { model.gift == null && model.editor?.surface != null }; pass(400) }
    private val Stagehand.path get() = model.doc?.let(model::find)?.path

    @Test fun textWaitsForAChoiceThenBecomesANote() {
        val stage = shed.stage()
        val before = all().keys
        val url = "https://example.com/a_b/茶?q=1&x=*y*#节"
        stage.share(words("看看这个\r\n$url", "一篇讲茶的"))
        assertTrue(stage.canTap("新的一篇") && stage.canTap("今日笔记"), "${stage.said()}")
        assertEquals(before, all().keys, "没挑之前什么都不写")
        stage.shoot("分享-手机-文字")
        stage.tap("新的一篇"); stage.done()
        assertEquals("一篇讲茶的.md", stage.path)
        assertEquals("看看这个\n$url\n", shed.room.resolve("一篇讲茶的.md").readText())
        // 看完按返回，回到分享它的那个应用。
        stage.back()
        assertNull(stage.model.doc)
    }

    @Test fun bareLinkIsNamedAfterItsSite() {
        val stage = shed.stage()
        stage.share(words("https://example.com/some/long/path"))
        stage.tap("新的一篇"); stage.done()
        assertEquals("example.com.md", stage.path)
        stage.share(words("https://example.com/other")); stage.tap("新的一篇")
        stage.wait("另一篇") { stage.path == "example.com 2.md" }
        assertEquals("https://example.com/some/long/path\n", shed.room.resolve("example.com.md").readText(), "重名的编号，不盖掉")
        // 一行很长的，只拿开头几个字当名字，也不把一个字切成两半。
        stage.share(words("## " + "𠮷".repeat(300))); stage.tap("新的一篇")
        stage.wait("第三篇") { stage.path == "𠮷".repeat(40) + ".md" }
    }

    @Test fun textGoesAfterTodaysWords() {
        val old = "# 今天\r\n\r\n早上写的，没有收尾的换行"
        shed.put(today, old)
        val stage = shed.stage()
        stage.wait("名单") { stage.model.docs.size == 1 }
        // 正开着，还有几个字没存。
        stage.model.show(stage.model.docs[0].id); stage.wait("打开") { stage.model.editor?.surface != null }
        stage.page.requestFocus(); stage.page.editableText.append("！"); stage.pass(60)
        stage.share(words("第一行\n第二行", "题目")); stage.tap("今日笔记"); stage.done()
        val text = shed.room.resolve(today).readText()
        assertEquals("$old！\r\n\r\n题目\r\n\r\n第一行\r\n第二行\r\n", text)
        stage.wait("开着的跟上") { "第二行" in stage.model.editor!!.draft.text }
        assertEquals(today, stage.path)
        assertEquals(1, stage.model.docs.size)
    }

    @Test fun textStartsTodaysNoteWhenThereIsNone() {
        val stage = shed.stage()
        stage.share(words("一句话")); stage.tap("今日笔记"); stage.done()
        val text = shed.room.resolve(today).readText()
        assertTrue(text.startsWith("# ") && text.endsWith("\n\n一句话\n"), text)
        stage.model.today(); stage.pass(400)
        assertEquals(today, stage.path, "和“今日笔记”是同一篇")
    }

    @Test fun picturesGoBesideTheNoteWithoutOverwriting() {
        val stage = shed.stage()
        val (one, two) = png(0xFF336699.toInt()) to png(0xFF996633.toInt())
        stage.share(files("image/png", file("IMG_1.png", one), file("IMG_1 2.png", two)))
        assertTrue(stage.isShowing("2 张图"), "${stage.said()}")
        stage.shoot("分享-手机-图")
        stage.tap("今日笔记"); stage.done()
        val pictures = all().filterKeys { it.startsWith("日记/附件/") }.toSortedMap()
        assertEquals(2, pictures.size, "${all().keys}")
        assertEquals(setOf(one.toList(), two.toList()), pictures.values.map { it.toList() }.toSet(), "原样放进去")
        val text = shed.room.resolve(today).readText()
        val links = Regex("!\\[]\\(([^)]*)\\)").findAll(text).map { it.groupValues[1] }.toList()
        assertEquals(2, links.size, text)
        for (link in links) assertNotNull(runBlocking { shed.library.locate(link, stage.model.doc!!) }, link)
        assertTrue(links.all { it.startsWith("附件/") })
        stage.shoot("分享-手机-放好")
        // 再来一张，新的一篇，放在最外面的附件里。
        stage.share(files("image/png", file("IMG_1.png", one))); stage.tap("新的一篇"); stage.wait("新的") { stage.path?.startsWith("图片 ") == true && stage.model.gift == null }
        assertEquals(1, all().keys.count { it.startsWith("附件/") })
    }

    @Test fun textFileKeepsItsWordsAndName() {
        val stage = shed.stage()
        val text = "---\ntags: [茶]\n---\n# 水温\r\n八十度"
        stage.share(files("text/markdown", file("水温.md", text.toByteArray()))); stage.tap("新的一篇"); stage.done()
        assertEquals("水温.md", stage.path)
        assertContentEquals(text.toByteArray(), shed.room.resolve("水温.md").readBytes())
    }

    @Test fun oneUnreadableFileMeansNothingIsWritten() {
        val stage = shed.stage()
        val before = all().keys
        stage.share(files("image/png", file("好的.png", png(-1)), file("没权限.png", null)))
        stage.tap("新的一篇"); stage.wait("说一声") { stage.model.trouble != null }; stage.pass(300)
        assertTrue("没权限.png" in stage.model.trouble!! && "读不出来" in stage.model.trouble!!, stage.model.trouble)
        assertEquals(before, all().keys)
        assertNull(stage.model.doc)
        stage.model.trouble = null; stage.pass(400)
        assertTrue(stage.canTap("新的一篇"), "还在手上")
        for (empty in listOf(file("空的.png", ByteArray(0)))) { stage.share(files("image/png", empty)); stage.tap("今日笔记"); stage.wait("说一声") { stage.model.trouble != null }; assertTrue("是空的" in stage.model.trouble!!) }
        assertEquals(before, all().keys)
    }

    /** 图放好了，那一篇却没写成：图也收回去。 */
    @Test fun failedNoteTakesItsPicturesBack() {
        shed.look()
        val own = shed.library
        var isFull = true
        val stage = Stagehand(shelf = object : Library by own {
            override suspend fun create(place: PlaceID, folder: String, name: String, text: String): DocCard = if (isFull) throw Trouble(Trouble.Code.Other, "放不下了") else own.create(place, folder, name, text)
        })
        stage.wait("载入") { stage.model.isLoaded }
        stage.share(files("image/png", file("一.png", png(-1)))); stage.tap("新的一篇")
        stage.wait("说一声") { stage.model.trouble == "放不下了" }; stage.pass(400)
        assertTrue(all().keys.none { "附件/" in it }, "${all().keys}")
        // 腾出地方，接着放。
        isFull = false; stage.model.trouble = null; stage.pass(400)
        stage.tap("新的一篇"); stage.done()
        assertEquals(1, all().keys.count { it.startsWith("附件/") })
    }

    @Test fun readOnlySourcesAreNotOffered() {
        val more = runBlocking { shed.library.addOwn("只看的") }
        val stage = shed.stage()
        stage.share(words("一句")); assertTrue(stage.isShowing("只看的") && stage.isShowing("随手记")); stage.shoot("分享-手机-两处"); stage.back()
        runBlocking { shed.library.setReadOnly(more.id, true) }; stage.wait("只读了") { stage.model.writable.size == 1 }
        stage.share(words("一句")); assertFalse(stage.isShowing("只看的")); stage.back()
        runBlocking { shed.library.setReadOnly(shed.place, true) }; stage.wait("都只读了") { stage.model.writable.isEmpty() }
        stage.share(words("一句"))
        assertNull(stage.model.gift)
        assertTrue("没有能写的来源" in stage.model.trouble.orEmpty())
    }

    @Test fun chosenSourceGetsIt() {
        val more = runBlocking { shed.library.addOwn("另一处") }
        val stage = shed.stage()
        stage.share(words("一句")); stage.tap("另一处"); stage.tap("新的一篇"); stage.done()
        assertEquals(more.id, stage.model.find(stage.model.doc!!)?.place)
        assertTrue(all().isEmpty())
    }

    @Test fun nothingInsideSaysSoAndClosingWritesNothing() {
        val stage = shed.stage()
        for (empty in listOf(words(null), words("  \n"), files("image/png", Uri.parse("file:///data/data/com.welape.markio/files/a.png")))) {
            stage.share(empty)
            assertNull(stage.model.gift)
            assertEquals("分享过来的是空的", stage.model.trouble); stage.model.trouble = null
        }
        stage.share(words("不要了")); stage.back(); stage.wait("收起来") { stage.model.gift == null }
        assertTrue(all().isEmpty()); assertNull(stage.model.doc)
    }

    /** 还没挑就被系统收走：回来接着挑，挑过的不再问。 */
    @Test fun survivesBeingTakenAway() {
        val first = shed.stage()
        val picture = file("一.png", png(-1))
        first.share(files("image/png", picture).putExtra(Intent.EXTRA_TEXT, "说明"))
        val saved = first.freeze()
        closeWindows(); shed.again()
        val second = Stagehand(shelf = shed.library, saved = Bundle(saved))
        second.wait("还在问") { second.canTap("新的一篇") }
        assertTrue(all().isEmpty())
        second.tap("新的一篇"); second.done()
        assertEquals(1, all().keys.count { it.startsWith("附件/") })
        assertTrue(shed.room.resolve(second.path!!).readText().startsWith("说明\n\n![](附件/"))
        val after = second.freeze()
        closeWindows(); shed.again()
        val third = Stagehand(shelf = shed.library, saved = Bundle(after))
        third.wait("载入") { third.model.isLoaded }; third.pass(600)
        assertNull(third.model.gift)
        assertFalse(third.canTap("新的一篇"))
        // 系统记不下的，说一声，不装作没有过。
        third.share(words("长".repeat(200_000)))
        val long = third.freeze()
        closeWindows(); shed.again()
        val last = Stagehand(shelf = shed.library, saved = Bundle(long))
        last.wait("说一声") { "没留住" in last.model.trouble.orEmpty() }
    }

    @Test fun onlyFreshSharesCount() {
        assertNotNull(words("一").toGift())
        assertNull(Intent(words("一")).addFlags(Intent.FLAG_ACTIVITY_LAUNCHED_FROM_HISTORY).toGift())
        assertNull(Intent(Intent.ACTION_VIEW, Uri.parse("content://a/b")).toGift())
        assertNull(words("一").toOpen())
    }

    @Test @Config(qualifiers = "w1280dp-h800dp-land-hdpi") fun tabletOpensItInATab() {
        for (isDark in listOf(false, true)) {
            val stage = shed.stage(isDark)
            stage.share(words("平板上的一句 $isDark", "题目 $isDark")); stage.shoot("分享-平板${if (isDark) "-夜" else ""}")
            stage.tap("新的一篇"); stage.done()
            assertEquals("题目 $isDark.md", stage.path)
            assertNotNull(stage.model.tabs[stage.model.doc!!])
            closeWindows(); shed.again()
        }
    }

    @Test fun phoneByNight() { val stage = shed.stage(isDark = true); stage.share(words("夜里的一句\nhttps://example.com/茶", "题目")); stage.shoot("分享-手机-夜") }
}
