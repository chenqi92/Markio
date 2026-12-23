package com.welape.markio

import com.welape.markio.library.FileLibrary
import com.welape.markio.library.SecretStore
import com.welape.markio.library.Trees
import java.io.File
import kotlin.io.path.createTempDirectory
import kotlin.test.AfterTest
import kotlin.test.assertEquals
import kotlin.test.assertTrue
import kotlinx.coroutines.runBlocking
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner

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

    /** 后台线程做完才算，界面的钟要跟着走。 */
    private fun Stagehand.wait(what: String, done: () -> Boolean) {
        repeat(100) { if (done()) return; pass(80) }
        error("等不到：$what")
    }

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

private class PlainSecrets : SecretStore {
    private val kept = HashMap<String, String>()
    override fun secret(name: String) = kept[name]
    override fun set(secret: String?, name: String) { if (secret == null) kept.remove(name) else kept[name] = secret }
}
