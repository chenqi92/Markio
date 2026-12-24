package com.welape.markio

import com.welape.markio.library.FileLibrary
import com.welape.markio.library.Trees
import com.welape.markio.model.AppModel
import java.io.File
import kotlin.io.path.createTempDirectory
import kotlin.test.AfterTest
import kotlin.test.assertEquals
import kotlin.test.assertNull
import kotlin.test.assertTrue
import kotlinx.coroutines.runBlocking
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config

/** 界面和真的资料库接在一起：写下的字要真的到磁盘上，磁盘上改了界面要跟上。 */
@RunWith(RobolectricTestRunner::class)
class WholeTest : OnScreen() {
    private val base = createTempDirectory("markio").toFile()
    private var library = open()

    private fun open() = FileLibrary(base.resolve("home"), base.resolve("files"), "手机", PlainSecrets(), Trees { error("没有挑过文件夹") })

    @AfterTest fun clean() {
        runBlocking { library.stop() }
        base.deleteRecursively()
    }

    private fun stage() = Stagehand(shelf = library)
    private fun docs() = base.resolve("files").walk().filter { it.extension == "md" && !it.path.contains("/.") }.toList()

    @Test fun firstLaunchWritesAndComesBack() {
        val stage = stage()
        stage.wait("欢迎的那一篇") { stage.model.isLoaded && stage.model.docs.isNotEmpty() }
        stage.model.newDoc()
        stage.wait("新文档打开") { stage.model.doc != null }
        val page = stage.page
        page.requestFocus()
        page.setText("# 茶\n\n先温杯。- 不是列表\n\n- [ ] 买茶"); page.setSelection(page.length())
        stage.wait("存到磁盘") { docs().any { it.readText().contains("先温杯") } }

        // 关掉再开，还在；待办也查得到。
        stage.model.back()
        stage.pass(400)
        runBlocking { library.stop() }
        library = open()
        val again = stage()
        again.wait("再打开") { again.model.docs.any { it.name == "茶" } }
        assertEquals(listOf("买茶"), runBlocking { library.todos(10) }.map { it.text }.filter { it == "买茶" })
        assertTrue(runBlocking { library.search("温杯", 5) }.isNotEmpty())
    }

    @Test fun wordsSurviveADiskThatRefusesThem() {
        val stage = stage()
        stage.wait("载入") { stage.model.isLoaded && stage.model.docs.isNotEmpty() }
        val card = runBlocking { library.create(library.places().first().id, "", "茶", "先温杯。") }
        stage.wait("列出来") { stage.model.card(card.id) != null }
        stage.model.show(card.id)
        stage.wait("打开") { runCatching { stage.page }.isSuccess }
        val file = docs().first { it.name == "茶.md" }
        file.parentFile.setWritable(false); file.setWritable(false)
        stage.page.requestFocus(); stage.page.editableText.append("再投茶。")
        stage.wait("说没存进去") { stage.isShowing("没存进去") }
        assertEquals("先温杯。", file.readText())

        // 应用整个重来，字还在，书架上说得出是哪一篇。
        runBlocking { library.stop() }
        library = open()
        val again = stage()
        again.wait("书架上说一声") { again.isShowing("“茶”还没存进去") }
        again.tap("“茶”还没存进去")
        again.wait("接着写") { runCatching { again.page.text.toString() }.getOrNull() == "先温杯。再投茶。" }
        file.parentFile.setWritable(true); file.setWritable(true)
        again.tap("没存进去"); again.tap("再试一次")
        again.wait("存进去") { file.readText() == "先温杯。再投茶。" && again.model.rescues.isEmpty() }
        assertNull(again.page.editor.trouble)
    }

    @Test fun deletedDocComesBackFromTheBin() {
        val stage = stage()
        stage.wait("欢迎的那一篇") { stage.model.isLoaded && stage.model.docs.isNotEmpty() }
        val place = stage.model.places.first().id
        runBlocking { for (name in listOf("茶", "酒")) library.create(place, "喝的", name, "# $name") }
        stage.wait("两篇") { stage.model.docs.count { it.folder == "喝的" } == 2 }
        val tea = stage.model.docs.first { it.name == "茶" }
        for (card in stage.model.docs.filter { it.folder == "喝的" }) stage.model.trash(card)
        stage.wait("删掉") { stage.model.docs.none { it.folder == "喝的" } }

        stage.tap("更多")
        stage.tap("回收站")
        stage.wait("列出来") { stage.isShowing("放回：酒") }
        stage.shoot("回收站")
        stage.tap("放回：茶")
        stage.wait("放回来") { stage.model.docs.any { it.id == tea.id } && !stage.isShowing("放回：茶") }

        stage.tap("清空")
        stage.shoot("清空回收站")
        stage.tap("清空")
        stage.wait("清空") { stage.isShowing("回收站是空的") }
        assertEquals(listOf("茶"), stage.model.docs.filter { it.folder == "喝的" }.map { it.name })
        assertTrue(stage.model.back())
        assertEquals(AppModel.Section.Shelf, stage.model.section)
    }

    /** 平板上书架里点一篇就是开一个标签；扔掉正看着的，回到上一个看过的。 */
    @Test @Config(qualifiers = "w1280dp-h800dp-land-hdpi") fun deskOpensTabsAndFallsBackToTheLastOne() {
        val stage = stage()
        stage.wait("载入") { stage.model.isLoaded && stage.model.docs.isNotEmpty() }
        runBlocking { for (name in listOf("茶", "酒")) library.create(stage.model.places.first().id, "喝的", name, "# $name") }
        stage.wait("两篇") { stage.model.docs.size == 3 }
        val (first, second) = stage.model.docs.filter { it.folder == "喝的" }
        for (card in listOf(first, second)) { stage.model.show(card.id); stage.wait("打开") { runCatching { stage.page.text.contains(card.name) }.getOrDefault(false) } }
        assertEquals(listOf(first.id, second.id), stage.model.tabs.list.map { it.id })
        stage.model.trash(second)
        stage.wait("回到上一个") { stage.model.doc == first.id && stage.model.docs.size == 2 }
        assertEquals(listOf(first.id), stage.model.tabs.list.map { it.id })

        // 往回一步是书架，标签还在。
        stage.model.back()
        stage.pass(400)
        assertEquals(AppModel.Section.Shelf to null, stage.model.section to stage.model.doc)
        assertEquals(1, stage.model.tabs.list.size)
        assertEquals(false, stage.model.back())
    }

    @Test fun unnamedDocTakesItsFirstSentence() {
        val stage = stage()
        stage.wait("载入") { stage.model.isLoaded && stage.model.docs.isNotEmpty() }
        stage.model.newDoc()
        stage.wait("新文档打开") { stage.model.doc != null && runCatching { stage.page }.isSuccess }
        stage.page.setText("买点番茄回来。晚上做牛腩")
        stage.pass(100)
        stage.model.back()
        stage.wait("用第一句起名") { docs().any { it.name == "买点番茄回来.md" } }

        // 打开了没写，就不留下来。
        stage.model.newDoc()
        stage.wait("又打开一篇") { stage.model.doc != null && docs().any { it.name.startsWith("未命名") } }
        stage.pass(100)
        stage.model.back()
        stage.wait("空的收走") { docs().none { it.name.startsWith("未命名") } }
    }

    @Test fun outsideEditShowsUpInTheOpenPage() {
        val stage = stage()
        stage.wait("载入") { stage.model.isLoaded && stage.model.docs.isNotEmpty() }
        val card = runBlocking { library.create(library.places().first().id, "", "清单", "# 清单\n\n一\n\n二\n") }
        stage.model.show(card.id)
        stage.wait("打开") { runCatching { stage.page.text.contains("二") }.getOrDefault(false) }
        val file: File = docs().first { it.name == "清单.md" }
        file.writeText("# 清单\n\n一\n\n二\n\n别处加的\n")
        stage.wait("别处改的到了屏幕上") { stage.page.text.contains("别处加的") }
    }
}
