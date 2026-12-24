package com.welape.markio.side

import android.graphics.Bitmap
import android.graphics.Canvas
import android.os.Looper
import android.view.inputmethod.EditorInfo
import androidx.activity.ComponentActivity
import androidx.activity.compose.setContent
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.LaunchedEffect
import com.welape.markio.aide.spare
import com.welape.markio.Bench
import com.welape.markio.OnScreen
import com.welape.markio.PlainMemory
import com.welape.markio.Shed
import com.welape.markio.design.CoverArt
import com.welape.markio.design.LocalCovers
import com.welape.markio.design.Look
import com.welape.markio.design.Themed
import com.welape.markio.editor.PageScroller
import com.welape.markio.editor.PageView
import com.welape.markio.library.DocID
import com.welape.markio.library.Library
import com.welape.markio.model.AppModel
import com.welape.markio.model.Shade
import com.welape.markio.model.Where
import com.welape.markio.model.editor
import com.welape.markio.settings.Wardrobe
import com.welape.markio.shelf.LocalWardrobe
import com.welape.markio.shell.Root
import java.io.File
import java.time.Duration
import kotlin.test.AfterTest
import kotlin.test.assertEquals
import kotlin.test.assertTrue
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.Robolectric
import org.robolectric.RobolectricTestRunner
import org.robolectric.Shadows.shadowOf
import org.robolectric.annotation.Config

/** 东西很多的时候。平常跑五千个文件，`MARKIO_FULL=1` 跑五万个。用时放宽到目标的三倍。 */
@RunWith(RobolectricTestRunner::class)
@Config(qualifiers = "w1280dp-h800dp-land-hdpi")
class BigTreeTest : OnScreen() {
    private val shed = Shed()
    @AfterTest fun clean() = shed.close()
    private val isFull = System.getenv("MARKIO_FULL") != null

    private fun <T> timed(what: String, most: Long, work: () -> T): T {
        val from = System.nanoTime()
        val out = work()
        val took = (System.nanoTime() - from) / 1_000_000
        println("$what：$took 毫秒")
        assertTrue(took <= most, "$what 用了 $took 毫秒，最多 $most")
        return out
    }

    @Test fun treeOfManyFilesOpensQuickly() {
        val rooms = if (isFull) 100 else 10
        repeat(rooms) { room -> val folder = shed.room.resolve("夹 $room").apply { mkdirs() }; repeat(500) { folder.resolve("第 $it 个.txt").writeText("$it") } }
        val stage = shed.stage()
        val tree = stage.model.side.tree
        stage.wait("树全了") { stage.model.files.trees[shed.place]?.let { !it.isPartial && it.node("夹 ${rooms - 1}/第 499 个.txt") != null } == true }
        assertEquals(rooms * 500, stage.model.files.trees.getValue(shed.place).files().size)
        // 全部展开，再摆一遍名单。
        repeat(rooms) { tree.set(Where(shed.place, "夹 $it"), true) }
        timed("${rooms * 500} 个文件的树摆一遍", 900) { tree.build() }
        assertTrue(tree.rows.size > rooms * 500)
        stage.pass(400)
        timed("${rooms * 500} 行里收起一个文件夹", 900) { tree.set(Where(shed.place, "夹 0"), false); tree.build() }
        val last = Where(shed.place, "夹 ${rooms - 1}/第 499 个.txt")
        tree.reveal(last)
        stage.wait("滚到最后一个") { stage.isShowing("第 499 个.txt") }
        stage.shoot("平板-很多文件")
    }

    /** 开着二十个标签重开：只读当前那一个，别的点到才读。量的是从读上次开着什么到真的写进一个字，不算测试自己等的。 */
    @Test fun twentyTabsComeBackAtOnce() {
        val long = "一段写得**不短**的正文，翻来覆去写很多遍。\n\n- [ ] 一件事\n\n".repeat(if (isFull) 2_700 else 270)
        repeat(20) { shed.put("第 $it 篇.md", "# 第 $it 篇\n\n$long") }
        val first = shed.stage()
        first.wait("名单") { first.model.docs.size == 20 }
        val cards = first.model.docs.sortedBy { it.path }
        for (card in cards) first.model.tabs.open(card, null)
        first.model.show(cards[7].id)
        first.wait("开着第八个") { first.model.editor?.surface != null }
        first.page.run { requestFocus(); setSelection(40) }
        first.pass(1_500)
        first.leave(); first.pass(600)
        closeWindows(); shed.again()
        // 头几回在装程序，不算数。
        val times = List(8) { turn -> comeBack(cards[7].id).also { println("第 ${turn + 1} 回重开到能写：$it 毫秒"); shed.again() } }.drop(3).sorted()
        println("二十个标签，当前那一篇 ${long.length} 字，重开到能写：中间 ${times[2]} 毫秒，最慢 ${times.last()} 毫秒")
        assertTrue(times[2] <= 3_000, "$times")
    }

    /** 照真的先后重开一次：界面先摆上，窗口再出来，钟走多少就是多少。返回用了多少毫秒。 */
    private fun comeBack(doc: DocID): Long {
        var from = 0L
        val own = shed.library
        val library = object : Library by own { override suspend fun lastSession() = run { from = System.nanoTime(); own.lastSession() } }
        val model = AppModel(library, PlainMemory(), CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate), spare())
        val window = noted(Robolectric.buildActivity(ComponentActivity::class.java))
        val activity = window.get().apply { setTheme(android.R.style.Theme_Material_Light_NoActionBar) }
        window.create()
        val covers = CoverArt(File("../../design/covers.json").readText())
        val skin = Bench.skins.first()
        activity.setContent {
            LaunchedEffect(Unit) { model.begin() }
            CompositionLocalProvider(LocalCovers provides covers, LocalWardrobe provides Wardrobe(Bench.skins, skin, Shade.Light, {}, {})) { Themed(Look(skin, false)) { Root(model) } }
        }
        window.start().postCreate(null).resume().visible()
        val clock = shadowOf(Looper.getMainLooper())
        var last = System.nanoTime()
        fun page() = (model.editor?.surface as? PageView)?.takeIf { it.layout != null && (it.parent as? PageScroller)?.height != 0 }
        val end = last + 60_000_000_000
        while (page() == null) {
            val gone = (System.nanoTime() - last) / 1_000_000
            if (gone > 0) clock.idleFor(Duration.ofMillis(gone)) else { clock.idle(); Thread.sleep(0, 200_000) }
            last += gone * 1_000_000
            check(last < end) { "等不到能写" }
        }
        val page = page()!!
        activity.window.decorView.draw(Canvas(Bitmap.createBitmap(1920, 1200, Bitmap.Config.ARGB_8888)))
        page.requestFocus()
        page.onCreateInputConnection(EditorInfo())!!.commitText("写", 1)
        val took = (System.nanoTime() - from) / 1_000_000
        assertEquals("写", page.editor.draft.text.substring(40, 41), "光标还在原处")
        assertEquals(20, model.tabs.list.size)
        assertEquals(doc, model.doc)
        assertEquals(1, model.keeping.open.size, "别的没有读")
        page.editor.undo()
        closeWindows()
        return took
    }
}
