package com.welape.markio.docs

import android.content.Intent
import android.content.pm.ProviderInfo
import android.net.Uri
import android.provider.DocumentsContract
import androidx.core.content.FileProvider
import com.welape.markio.OnScreen
import com.welape.markio.Shed
import com.welape.markio.Stagehand
import com.welape.markio.model.Parcel
import com.welape.markio.model.Where
import com.welape.markio.model.weigh
import com.welape.markio.platform.FakeDocuments
import com.welape.markio.platform.TreeOpener
import java.io.File
import java.util.zip.ZipFile
import kotlin.test.AfterTest
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.runBlocking
import org.junit.Before
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.RuntimeEnvironment
import org.robolectric.Shadows.shadowOf

/** 带走一份：看得到带哪些、带不上哪些，放进文件夹或者打成压缩包，停下来不留半截。 */
@RunWith(RobolectricTestRunner::class)
class ParcelTest : OnScreen() {
    @get:Rule val folder = TemporaryFolder()
    private val app = RuntimeEnvironment.getApplication()
    private val shed by lazy { Shed(TreeOpener(app)) }

    @Before fun install() = FakeDocuments.install(folder.root)
    @AfterTest fun clean() = shed.close()

    private fun stage(more: () -> Unit = {}): Stagehand {
        shed.put("茶/龙井.md", "# 龙井\n\n![](附件/叶子.png)\n\n见 [[水温]] 和 ![网上](https://example.com/a.png)，还有 [[没有的]]。\n")
        shed.put("茶/附件/叶子.png", FilesTest.PNG)
        shed.put("茶/水温.md", "# 水温\n\n八十度\n")
        more()
        return shed.stage().also { stage -> stage.wait("读到") { stage.model.docs.any { it.file == "水温.md" } && stage.model.docs.any { it.file == "龙井.md" } } }
    }
    private fun Stagehand.take(path: String) {
        model.handOff(listOf(Where(shed.place, path)))
        wait("看好有哪些") { model.parcel?.plan != null }
        pass(400)
    }

    @Test fun showsWhatGoesAndWhatStays() {
        val stage = stage()
        stage.take("茶/龙井.md")
        assertTrue(stage.isShowing("带走“龙井”")); assertTrue(stage.isShowing("2 个文件，${weigh(stage.model.parcel!!.size)}"), "${stage.said()}")
        assertTrue(stage.said().any { "没带上那一篇" in it }); assertTrue(stage.said().any { "在网上，不下载" in it }); assertTrue(stage.said().any { "找不到" in it })
        stage.shoot("手机-带走")
        stage.tap("链接指到的几篇也带上"); stage.wait("多一篇") { stage.model.parcel?.files?.size == 3 }
        assertFalse(stage.said().any { "没带上那一篇" in it })
        // 附件能去掉，选中的那一篇一定带。
        val picture = stage.model.parcel!!.files.first { !it.isDoc }
        stage.tap("${picture.goal}，${weigh(picture.size)}")
        assertEquals(2, stage.model.parcel!!.files.size)
    }

    @Test fun goesIntoAFolderOutside() {
        folder.root.resolve("给同事").mkdir()
        val stage = stage()
        stage.take("茶/龙井.md")
        stage.tap("放进文件夹…")
        val asked = shadowOf(stage.activity).nextStartedActivityForResult ?: error("没有去挑")
        assertEquals(Intent.ACTION_OPEN_DOCUMENT_TREE, asked.intent.action)
        val tree = DocumentsContract.buildTreeDocumentUri(FakeDocuments.PHONE, "primary:给同事")
        shadowOf(stage.activity).receiveResult(asked.intent, android.app.Activity.RESULT_OK, Intent().setData(tree))
        stage.wait("放好") { stage.model.parcel == null && stage.model.said != null }
        val made = folder.root.resolve("给同事").walk().filter { it.isFile }.map { it.relativeTo(folder.root.resolve("给同事")).path }.toSet()
        assertEquals(2, made.size, "$made"); assertTrue(made.any { it.endsWith("龙井.md") } && made.any { it.endsWith("叶子.png") })
        val doc = folder.root.resolve("给同事").walk().first { it.name == "龙井.md" }
        val picture = Regex("""!\[]\((.+?)\)""").find(doc.readText())!!.groupValues[1]
        assertTrue(doc.parentFile.resolve(Uri.decode(picture)).isFile, "图的写法在那边也指得到：$picture")
        assertTrue(app.contentResolver.persistedUriPermissions.none { it.uri == tree }, "只用这一次，权限还回去")
        assertEquals("# 龙井", shed.room.resolve("茶/龙井.md").readText().lines().first(), "原来的不动")
    }

    @Test fun zipHoldsTheSameAndIsLentOut() {
        val stage = stage()
        stage.take("茶/龙井.md")
        val room = folder.newFolder()
        var made: File? = null
        stage.model.parcel!!.toZip(room) { made = it }
        stage.wait("打好") { made != null }
        ZipFile(made!!).use { zip -> assertEquals(2, zip.entries().toList().count { !it.isDirectory }) }
        assertEquals("龙井.zip", made!!.name)
        assertNull(stage.model.parcel!!.step)
    }

    /** 抄到一半停下来：没抄完的那一份收掉，原来的都在。 */
    @Test fun stoppingLeavesNothingBehind() {
        val stage = stage { repeat(60) { shed.put("茶/附件/$it.png", ByteArray(200_000) { at -> (at * 31).toByte() }) }; shed.put("茶/图多.md", (0 until 60).joinToString("\n\n") { "![](附件/$it.png)" }) }
        stage.wait("读到") { stage.model.docs.any { it.file == "图多.md" } }
        stage.take("茶/图多.md")
        val room = folder.newFolder()
        val parcel = stage.model.parcel!!
        parcel.toZip(room) { error("不该做完") }
        assertNotNull(parcel.step)
        parcel.stop()
        stage.wait("停下来") { parcel.step == null }
        assertEquals(emptyList(), room.list()!!.toList())
        assertNull(parcel.trouble)
        assertEquals(60, parcel.files.count { !it.isDoc })
    }

    @Test fun cannotGoIntoItsOwnSource() {
        val stage = stage()
        stage.take("茶/龙井.md")
        // 放进自己的来源里，会当成新的文档。
        folder.root.resolve("笔记").mkdir()
        val tree = DocumentsContract.buildTreeDocumentUri(FakeDocuments.PHONE, "primary:笔记")
        runBlocking { shed.library.addFolder("$tree", "笔记") }
        val parcel = Parcel(shed.library, runBlocking { listOf(shed.library.id("茶/龙井.md", shed.place)) }, "龙井", CoroutineScope(Dispatchers.Main))
        parcel.look(false); stage.wait("看好") { parcel.plan != null }
        parcel.toFolder("$tree") { error("不该放进去") }
        stage.wait("说为什么") { parcel.trouble != null }
        assertTrue("外面去" in parcel.trouble!!)
    }

    @Test fun menusOfferItForDocsOnly() {
        val stage = stage()
        stage.tap("文件"); stage.wait("列出来") { stage.isShowing("茶") }; stage.tap("茶")
        stage.hold("龙井"); stage.shoot("手机-文件-带走"); stage.tap("带走一份…")
        stage.wait("看有哪些") { stage.isShowing("带走“龙井”") }
    }

    /** 借出去的地址只指得到放在分享那一处的。 */
    @Test fun onlyTheSharedRoomIsLent() {
        val paths = File("src/main/res/xml/share.xml").readText()
        assertTrue("cache-path" in paths); assertFalse("root-path" in paths || "external" in paths || "files-path" in paths)
        assertNotNull(FileProvider::class.java.getMethod("getUriForFile", android.content.Context::class.java, String::class.java, File::class.java)); ProviderInfo()
    }
}
