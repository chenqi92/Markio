package com.welape.markio.find

import com.welape.markio.OnScreen
import com.welape.markio.Shed
import com.welape.markio.Stagehand
import com.welape.markio.library.Session.Side.View
import com.welape.markio.model.Where
import com.welape.markio.model.editor
import com.welape.markio.model.setReadOnly
import kotlin.test.AfterTest
import kotlin.test.assertEquals
import kotlin.test.assertTrue
import kotlinx.coroutines.runBlocking
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config

/** 全库查找和替换：先看得到改完什么样，能去掉几处，能撤销，正开着的跟着变。 */
@RunWith(RobolectricTestRunner::class)
@Config(qualifiers = "w1280dp-h800dp-land-hdpi")
class SweepTest : OnScreen() {
    private val shed = Shed()

    @AfterTest fun clean() = shed.close()

    private fun text(path: String) = shed.room.resolve(path).readText()
    private fun stage(isDark: Boolean = false): Stagehand {
        shed.put("茶/龙井.md", "# 龙井\n\n水温 80 度，水温要准。\n")
        shed.put("茶/配置.yaml", "水温: 80\n")
        shed.put("酒/黄酒.md", "温到 40 度。水温不要紧。\n")
        shed.put("图.png", byteArrayOf(0, 1, 2))
        return shed.stage(isDark).also { stage ->
            stage.wait("树") { stage.isShowing("茶") }
            stage.model.side.show(View.SEARCH); stage.pass(400)
        }
    }
    private val Stagehand.sweep get() = model.side.sweep
    private fun Stagehand.ask(words: String) { fill("在文件里查找", words); wait("找完") { sweep.isDone && !sweep.isRunning } }

    @Test fun groupsByFileAndOpensTheSpot() {
        val stage = stage()
        stage.ask("水温")
        assertEquals(listOf("茶/龙井.md" to 2, "茶/配置.yaml" to 1, "酒/黄酒.md" to 1), stage.sweep.files.map { it.own.path to it.lines.size })
        assertTrue(stage.isShowing("3 个文件，4 处"), "${stage.said()}")
        stage.shoot("平板-全库查找")
        stage.sweep.walk(1); stage.sweep.walk(1)
        stage.wait("打开") { stage.model.editor?.draft?.text?.contains("要准") == true }
        stage.wait("跳过去") { stage.model.editor!!.selection.start == text("茶/龙井.md").indexOf("水温要准") }
        assertTrue(stage.model.tabs.list.single().isPassing)
        // 只看几种文件、只在一个文件夹里。
        stage.sweep.isFiltering = true; stage.sweep.glob = "*.yaml"; stage.wait("重找") { stage.sweep.isDone && stage.sweep.files.size == 1 }
        stage.sweep.isFiltering = false; stage.sweep.reach = Sweep.Reach.OfFolder(Where(shed.place, "酒")); stage.wait("重找") { stage.sweep.isDone && stage.sweep.files.map { it.own.path } == listOf("酒/黄酒.md") }
        stage.sweep.reach = Sweep.Reach.Tabs; stage.wait("只在标签里") { stage.sweep.isDone && stage.sweep.files.map { it.own.path } == listOf("茶/龙井.md") }
    }

    @Test fun wrongRuleSaysWhy() {
        val stage = stage()
        stage.sweep.query = stage.sweep.query.copy(words = "(", isRegex = true)
        stage.wait("说错在哪里") { stage.sweep.failure != null }
        stage.pass(100); assertTrue(stage.isShowing(stage.sweep.failure!!))
    }

    @Test fun replacesWithPreviewExclusionAndUndo() {
        val stage = stage()
        stage.model.files.open(Where(shed.place, "茶/龙井.md"))
        stage.wait("开着一篇") { stage.model.editor?.surface != null }
        val old = listOf("茶/龙井.md", "茶/配置.yaml", "酒/黄酒.md").associateWith(::text)
        stage.tap("替换"); stage.ask("水温(\\D*)")
        stage.tap("正则"); stage.wait("重找") { stage.sweep.isDone && stage.sweep.count == 4 }
        stage.fill("换成", "温度$1")
        stage.shoot("平板-全库替换")
        // 去掉一处、一个文件。
        val dragon = stage.sweep.files[0]
        stage.sweep.drop(dragon.lines[1], dragon); stage.tap("这个文件不换"); stage.pass(200)
        assertEquals(listOf("茶/龙井.md" to 1, "茶/配置.yaml" to 1), stage.sweep.files.map { it.own.path to it.lines.size })
        assertEquals("温度 ", stage.sweep.files[0].lines[0].hit!!.replaced(stage.sweep.query, stage.sweep.filler))
        stage.tap("全部替换")
        stage.wait("换好") { stage.sweep.report != null && !stage.sweep.isWriting }
        assertEquals("# 龙井\n\n温度 80 度，水温要准。\n", text("茶/龙井.md"))
        assertEquals("温度: 80\n", text("茶/配置.yaml")); assertEquals(old["酒/黄酒.md"], text("酒/黄酒.md"))
        assertTrue(stage.isShowing("改了 2 个文件里的 2 处"))
        stage.wait("开着的跟着变") { stage.page.text.toString() == text("茶/龙井.md") }
        stage.shoot("平板-替换完")
        stage.tap("撤销")
        stage.wait("都回去") { old.all { (path, words) -> text(path) == words } }
        assertTrue(runBlocking { shed.library.history(stage.model.docs.first { it.path == "茶/龙井.md" }.id) }.isNotEmpty(), "旧的一版留着")
    }

    /** 看过以后文件又变了的，跳过，说出来。 */
    @Test fun changedMeanwhileIsSkipped() {
        val stage = stage()
        stage.tap("替换"); stage.ask("水温"); stage.fill("换成", "温度")
        shed.put("酒/黄酒.md", "全换掉了\n")
        stage.tap("全部替换")
        stage.wait("换好") { stage.sweep.report != null }
        assertEquals("全换掉了\n", text("酒/黄酒.md"))
        assertEquals(listOf("酒/黄酒.md"), stage.sweep.report!!.skipped.map { it.path })
        stage.wait("说为什么") { stage.said().any { it.startsWith("黄酒.md：") } }
    }

    /** 换到一半说停：换过的都算数、说得出是哪些、能撤销，没轮到的一个字没动。 */
    @Test fun stoppingHalfwayIsAccountedFor() {
        repeat(400) { shed.put("多/第 $it 篇.md", "水温 $it 度\n" + "垫着的一行\n".repeat(200)) }
        val stage = stage()
        stage.wait("都读到") { stage.model.docs.size >= 400 }
        val old = shed.room.walk().filter { it.isFile }.associateWith { it.readText() }
        stage.tap("替换"); stage.ask("水温"); stage.fill("换成", "温度")
        val all = stage.sweep.files.size
        stage.tap("全部替换", wait = 40)
        // 存的时候先写在旁边的临时文件，一转眼就没了，不去读。
        stage.wait("换了几个") { shed.room.resolve("多").listFiles { file -> !file.name.startsWith(".") }!!.count { it.readText().startsWith("温度") } >= 5 }
        stage.sweep.halt()
        stage.wait("停下来") { stage.sweep.report != null && !stage.sweep.isWriting }
        val report = stage.sweep.report!!
        val changed = old.filter { (file, words) -> file.readText() != words }.keys.map { it.relativeTo(shed.room).path }.toSet()
        println("一共 $all 个，换了 ${changed.size} 个，没轮到 ${report.skipped.size} 个")
        assertTrue(changed.size in 5 until all, "${changed.size}")
        assertEquals(changed, report.changed.map { it.path }.toSet(), "说换了的正好是真换了的")
        assertEquals(all, report.changed.size + report.skipped.size, "一个不落都交代了")
        for ((file, words) in old) file.readText().let { assertTrue(it == words || it == words.replace("水温", "温度"), "${file.name} 换了半截") }
        stage.tap("撤销")
        stage.wait("都回去") { old.all { (file, words) -> file.readText() == words } }
    }

    @Test fun readOnlyIsLeftAlone() {
        val stage = stage()
        stage.model.setReadOnly(stage.model.places.first(), true); stage.pass(400)
        stage.tap("替换"); stage.ask("水温"); stage.fill("换成", "温度")
        stage.tap("全部替换")
        stage.wait("说没改") { stage.sweep.report != null }
        assertEquals("水温: 80\n", text("茶/配置.yaml"))
        assertEquals(0, stage.sweep.report!!.count)
    }

    @Test fun tagRenamesEverywhere() {
        val stage = stage()
        shed.put("茶/水.md", "#茶/温度 八十度\n"); shed.put("茶/叶.md", "#茶 好\n"); shed.look()
        stage.wait("标签") { stage.model.tags.size >= 2 }
        stage.model.side.show(View.TAGS); stage.pass(400)
        stage.tap("标签 茶，2 篇"); stage.wait("展开") { stage.isShowing("标签 茶/温度，1 篇") }
        stage.shoot("平板-标签")
        stage.hold("标签 茶，2 篇"); stage.tap("改名"); stage.fill("茶", "喝的"); stage.tap("改名")
        stage.wait("改好") { text("茶/水.md").startsWith("#喝的/温度") && text("茶/叶.md").startsWith("#喝的") }
        stage.wait("说改了多少") { stage.sweep.report != null && !stage.sweep.isWriting }
        stage.tap("撤销"); stage.wait("改回去") { text("茶/水.md").startsWith("#茶/温度") }
    }
}
