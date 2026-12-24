package com.welape.markio.docs

import android.content.ClipboardManager
import com.welape.markio.OnScreen
import com.welape.markio.Shed
import com.welape.markio.Stagehand
import com.welape.markio.editor.Editor
import com.welape.markio.library.FileTree
import com.welape.markio.model.AppModel.Section
import com.welape.markio.model.Where
import com.welape.markio.model.setReadOnly
import java.util.Base64
import kotlin.test.AfterTest
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue
import kotlinx.coroutines.runBlocking
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config

/** 手机上的文件页：一层一层点进去，长按、左划能做的事，都落到真的磁盘上。 */
@RunWith(RobolectricTestRunner::class)
class FilesTest : OnScreen() {
    private val shed = Shed()

    @AfterTest fun clean() = shed.close()

    private fun stage(more: () -> Unit = {}): Stagehand {
        shed.put("茶/绿茶/龙井.md", "# 龙井\n\n先温杯")
        shed.put("茶/水温.md", "看 [[龙井]]")
        shed.put("茶/配置.yaml", "temp: 80\n")
        shed.put("茶/图.png", PNG)
        shed.put("清单.md", "买茶")
        more()
        return shed.stage().also { stage ->
            stage.tap("文件")
            stage.wait("列出来") { stage.isShowing("茶") && stage.isShowing("清单") }
        }
    }

    private fun Stagehand.goTo(vararg folders: String) = folders.forEach { tap(it) }

    @Test fun foldersOpenOneAtATimeAndBackKeepsThePlace() {
        val stage = stage { repeat(60) { shed.put("很多/第${it}篇.md", "第 $it 篇") } }
        stage.goTo("很多")
        stage.wait("进来了") { stage.isShowing("第0篇") }
        stage.scroll(900f)
        val before = stage.scrolled
        assertTrue(before > 0)
        stage.tap("第20篇"); stage.wait("打开") { stage.model.doc != null && runCatching { stage.page }.isSuccess }
        stage.model.back(); stage.pass(600)
        assertEquals(before, stage.scrolled, "点开一篇再回来")
        stage.tap("待办"); stage.tap("文件")
        assertEquals(Section.InFolder(Where(shed.place, "很多")), stage.model.section, "去别的一页转一圈")
        assertEquals(before, stage.scrolled)
        stage.tap("返回")
        assertEquals(Section.Files, stage.model.section)
        assertTrue(stage.isShowing("茶"))
    }

    @Test fun naturalOrderFoldersFirstAndExtrasHidden() {
        val stage = stage { shed.put("茶/第10节.md", "a"); shed.put("茶/第2节.md", "b") }
        stage.goTo("茶")
        fun names() = stage.said().filter { it in setOf("绿茶", "第2节", "第10节", "水温", "配置.yaml", "图.png") }
        assertEquals(listOf("绿茶", "第2节", "第10节"), names().take(3))
        assertFalse(stage.isShowing("图.png"))
        stage.tap("排列"); stage.tap("显示附件")
        assertTrue(stage.isShowing("图.png"))
        stage.tap("排列"); stage.tap("按名字倒过来")
        assertEquals(FileTree.Order.NAME_DOWN, stage.model.files.order)
        assertTrue(names().indexOf("第10节") < names().indexOf("第2节"))
    }

    @Test fun recentsComeFirstAndCanBeForgotten() {
        val stage = stage()
        assertFalse(stage.isShowing("最近，看全部"))
        stage.tap("清单"); stage.wait("打开") { runCatching { stage.page }.isSuccess }
        stage.model.back(); stage.pass(600)
        assertTrue(stage.isShowing("最近，看全部"))
        assertEquals("清单", stage.model.files.recents.first().name)
        stage.model.files.forgetRecent(stage.model.files.recents.first().id); stage.pass(300)
        assertFalse(stage.isShowing("最近，看全部"))
    }

    @Test fun newDocAndFolderAreNamedInPlace() {
        val stage = stage()
        stage.goTo("茶")
        stage.tap("新建"); stage.tap("新建文件夹")
        stage.fill("文件夹的名字", "红茶")
        stage.enter()
        stage.wait("建好") { shed.room.resolve("茶/红茶").isDirectory && stage.isShowing("红茶") }
        stage.goTo("红茶")
        assertTrue(stage.isShowing("还没有文件"))
        stage.tap("新建"); stage.tap("新建文档")
        stage.shoot("手机-文件-起名")
        stage.fill("文档的名字", "正山小种")
        stage.enter()
        stage.wait("打开就能写") { stage.model.doc != null && runCatching { stage.page.isFocused }.getOrDefault(false) }
        assertTrue(shed.room.resolve("茶/红茶/正山小种.md").isFile)

        // 空着、按返回，都是不要了。
        stage.model.back(); stage.pass(600)
        stage.tap("新建"); stage.tap("新建文档"); stage.back()
        assertNull(stage.model.files.naming)
        assertEquals(1, shed.room.resolve("茶/红茶").list()!!.size)
        // 别的文字文件照写的扩展名来。
        stage.tap("新建"); stage.tap("新建文档")
        stage.fill("文档的名字", "时间.json"); stage.enter()
        stage.wait("也建好") { shed.room.resolve("茶/红茶/时间.json").isFile }
    }

    @Test fun renameFollowsLinksAndKeepsTheExtension() {
        val stage = stage()
        stage.goTo("茶", "绿茶")
        stage.hold("龙井"); stage.shoot("手机-文件-菜单"); stage.tap("改名")
        assertEquals("龙井", stage.filled("名字"))
        stage.fill("名字", "西湖龙井"); stage.enter()
        stage.wait("改好") { shed.room.resolve("茶/绿茶/西湖龙井.md").isFile && stage.isShowing("西湖龙井") }
        assertEquals("看 [[西湖龙井]]", shed.room.resolve("茶/水温.md").readText())
    }

    @Test fun menuMovesCopiesStarsAndDeletes() {
        val stage = stage()
        stage.hold("清单"); stage.tap("收藏")
        stage.wait("星星") { stage.isShowing("收藏了") }
        stage.hold("清单"); stage.tap("再来一份")
        stage.wait("多一份") { shed.room.resolve("清单 2.md").isFile && stage.model.doc != null }
        stage.model.back(); stage.pass(600)
        stage.hold("清单 2"); stage.tap("拷贝双链")
        val board = stage.activity.getSystemService(ClipboardManager::class.java)
        assertEquals("[[清单 2]]", board.primaryClip!!.getItemAt(0).text.toString())
        stage.hold("清单 2"); stage.tap("移动到…")
        stage.shoot("手机-文件-移动到")
        stage.tap("茶 / 绿茶")
        stage.wait("挪走") { shed.room.resolve("茶/绿茶/清单 2.md").isFile && !shed.room.resolve("清单 2.md").exists() }
        stage.hold("清单"); stage.tap("删除")
        stage.wait("进回收站") { !shed.room.resolve("清单.md").exists() }
        assertTrue(runBlocking { shed.library.binned() }.any { it.path == "清单.md" })
    }

    @Test fun fullFolderAsksBeforeDeleting() {
        val stage = stage()
        stage.hold("茶"); stage.tap("删除")
        assertTrue(stage.isShowing("删除“茶”？"), "${stage.said()}")
        assertTrue(shed.room.resolve("茶").isDirectory)
        stage.tap("取消"); assertTrue(shed.room.resolve("茶").isDirectory)
        stage.hold("茶"); stage.tap("删除"); stage.tap("删除")
        stage.wait("删掉") { !shed.room.resolve("茶/水温.md").exists() }
    }

    /** 一起扔掉的几篇里有开着的“未命名”：收掉的时候不能照开头给它改名，改了就扔不着了。 */
    @Test @Config(qualifiers = "w1280dp-h800dp-xhdpi") fun openUnnamedNoteIsDeletedWithTheRest() {
        shed.put("清单.md", "买茶")
        shed.put("茶.md", "绿茶")
        shed.put("未命名.md", "随手写的一句")
        val stage = shed.stage()
        stage.wait("列出来") { stage.model.docs.size == 3 }
        for (path in listOf("清单.md", "未命名.md", "茶.md")) {
            val id = stage.model.docs.first { it.path == path }.id
            stage.model.show(id)
            stage.wait("打开") { stage.model.keeping.find(id) != null }
            stage.pass(400)
        }
        stage.model.files.trash(listOf(Where(shed.place, "清单.md"), Where(shed.place, "未命名.md")))
        stage.wait("扔掉") { stage.model.docs.none { it.path == "清单.md" } }
        stage.pass(1_000)
        assertNull(stage.model.trouble)
        assertEquals(listOf("茶.md"), shed.room.list()!!.filter { it.endsWith(".md") })
    }

    @Test fun swipeOffersTheSameTwo() {
        val stage = stage()
        assertTrue(stage.actions("清单").containsAll(listOf("改名", "删除")))
        stage.model.setReadOnly(stage.model.places.first(), true); stage.pass(600)
        assertTrue(stage.actions("清单").isEmpty(), "只看不改的没有")
        stage.hold("清单")
        assertFalse(stage.isShowing("改名")); assertTrue(stage.isShowing("拷贝路径"))
    }

    /** 真的往左划：露出两个钮，点得到；点一下、上下翻的时候不出来。 */
    @Test fun fingerSwipesTheRow() {
        val stage = stage()
        assertFalse(stage.canTap("删除"))
        val row = stage.spot("清单")
        stage.drag(row.right - 20 to row.center.y, row.left + 60 to row.center.y)
        assertTrue(stage.canTap("删除") && stage.canTap("改名"), "${stage.said()}")
        stage.shoot("手机-文件-划开")
        stage.tap("删除")
        stage.wait("进回收站") { !shed.room.resolve("清单.md").exists() }
    }

    @Test fun textFilesOpenAndPicturesShow() {
        val stage = stage()
        stage.goTo("茶")
        stage.tap("配置.yaml")
        stage.wait("打开") { (stage.model.doc?.let(stage.model.keeping::find) as? Editor)?.draft?.text == "temp: 80\n" }
        assertEquals("配置.yaml", stage.model.find(stage.model.doc!!)?.file)
        stage.model.back(); stage.pass(600)
        stage.tap("排列"); stage.tap("显示附件"); stage.tap("图.png")
        stage.wait("看图") { stage.isShowing("图片 图.png") }
        assertNotNull(stage.model.doc)
        stage.shoot("手机-看图")
    }

    /** 被系统收走再回来：正看着的配置文件、走到的那一层，都还在。 */
    @Test fun takenAwayInATextFileComesBack() {
        val stage = stage()
        stage.goTo("茶"); stage.tap("配置.yaml")
        stage.wait("打开") { (stage.model.doc?.let(stage.model.keeping::find) as? Editor)?.code != null }
        val doc = stage.model.doc
        val saved = stage.freeze()
        shed.again()
        val again = Stagehand(shelf = shed.library, saved = saved)
        again.wait("回来") { again.model.doc == doc && (again.model.doc?.let(again.model.keeping::find) as? Editor)?.code != null }
        again.model.back(); again.pass(600)
        assertEquals(Section.InFolder(Where(shed.place, "茶")), again.model.section)
        assertTrue(again.isShowing("水温"))
    }

    companion object {
        /** 一张 1×1 的图。 */
        val PNG: ByteArray = Base64.getDecoder().decode("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==")
    }
}
