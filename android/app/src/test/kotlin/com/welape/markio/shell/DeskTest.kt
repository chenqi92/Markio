package com.welape.markio.shell

import android.view.KeyEvent
import com.welape.markio.OnScreen
import com.welape.markio.Shed
import com.welape.markio.Stagehand
import com.welape.markio.editor.Editor
import com.welape.markio.editor.ViewMode
import com.welape.markio.library.Session.Side.View
import com.welape.markio.model.Tabs
import com.welape.markio.model.Where
import com.welape.markio.model.closeTabs
import com.welape.markio.model.cycle
import com.welape.markio.model.editor
import com.welape.markio.model.travel
import com.welape.markio.model.turn
import com.welape.markio.text.CaretAction
import com.welape.markio.text.Span
import kotlin.test.AfterTest
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertSame
import kotlin.test.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config

/** 平板上的库模式：侧栏、文件树、标签页、重开恢复、折叠屏，都接着真的资料库。 */
@RunWith(RobolectricTestRunner::class)
@Config(qualifiers = "w1280dp-h800dp-land-hdpi")
class DeskTest : OnScreen() {
    private val shed = Shed()

    @AfterTest fun clean() = shed.close()

    private fun stage(isDark: Boolean = false, more: () -> Unit = {}): Stagehand {
        shed.put("茶/绿茶/龙井.md", "# 龙井\n\n先温杯，见 [[水温]]。\n\n## 冲泡\n\n三分钟。\n")
        shed.put("茶/水温.md", "# 水温\n\n八十度。#茶/温度\n\n- [ ] 量一量\n")
        shed.put("茶/配置.yaml", "temp: 80\ntime: 3\n")
        shed.put("清单.md", "# 清单\n\n- [ ] 买茶\n")
        more()
        return shed.stage(isDark).also { stage -> stage.wait("树摆出来") { stage.isShowing("茶") && stage.isShowing("清单") } }
    }

    private val Stagehand.tabs get() = model.tabs.list.map { it.name }
    private fun Stagehand.opened(words: String) = wait("打开 $words") { (model.editor?.draft?.text ?: "").contains(words) && (model.editor?.surface != null || model.editor?.code != null) }
    private fun Stagehand.press(code: Int, meta: Int = 0) = Act.press(model, activity, KeyEvent(0, 0, KeyEvent.ACTION_DOWN, code, 0, meta)).also { pass(400) }
    private val ctrl = KeyEvent.META_CTRL_ON
    private val shift = KeyEvent.META_SHIFT_ON

    @Test fun treePreviewsThenKeeps() {
        val stage = stage()
        stage.shoot("平板-书架")
        stage.tapSide("茶"); stage.wait("展开") { stage.isShowing("水温") }
        stage.tapSide("水温"); stage.opened("八十度")
        assertEquals(listOf("水温"), stage.tabs); assertTrue(stage.model.tabs.list[0].isPassing)
        // 再点一篇，换掉看一眼的那个。
        stage.tapSide("配置.yaml"); stage.opened("temp")
        assertEquals(listOf("配置.yaml"), stage.tabs)
        // 一开始写就固定住了。
        stage.model.editor!!.code!!.run { requestFocus(); act(CaretAction.Type("x")) }
        stage.pass(100)
        assertFalse(stage.model.tabs.list[0].isPassing)
        stage.tapSide("水温"); stage.opened("八十度")
        assertEquals(listOf("配置.yaml", "水温"), stage.tabs)
        stage.shoot("平板-标签页")
    }

    @Test fun treeFollowsTheTabAndRenamesInPlace() {
        val stage = stage()
        stage.model.files.open(Where(shed.place, "茶/绿茶/龙井.md")); stage.opened("温杯")
        assertTrue(stage.isShowing("绿茶"), "树自己展开到它")
        val tree = stage.model.side.tree
        assertEquals("龙井", tree.leadRow?.name)
        stage.model.renamePicked(); stage.pass(400)
        stage.fill("名字", "西湖龙井"); stage.enter()
        stage.wait("改好") { shed.room.resolve("茶/绿茶/西湖龙井.md").isFile && stage.tabs == listOf("西湖龙井") }
        assertEquals("西湖龙井", tree.leadRow?.name, "改完还选着它")
        stage.tap("新建文件夹"); stage.fill("文件夹的名字", "红茶"); stage.enter()
        stage.wait("建在旁边") { shed.room.resolve("茶/绿茶/红茶").isDirectory }
    }

    @Test fun keysWalkTheTree() {
        val stage = stage()
        val tree = stage.model.side.tree
        tree.moveToEnd(false)
        assertEquals("随手记", tree.leadRow?.name)
        tree.goIn(); assertEquals("茶", tree.leadRow?.name)
        tree.goIn(); assertTrue(stage.isShowing("水温") || tree.rows.any { it.name == "水温" })
        tree.goIn(); assertEquals("绿茶", tree.leadRow?.name)
        tree.goOut(); assertEquals("茶", tree.leadRow?.name)
        tree.jump("水"); assertEquals("水温", tree.leadRow?.name)
        tree.move(-1, isExtending = true); assertEquals(2, tree.chosen.size)
        tree.goOut(); assertEquals("茶", tree.leadRow?.name)
        tree.goOut(); assertFalse(tree.rows.any { it.name == "水温" })
        assertEquals(listOf(Where(shed.place, "茶")), tree.chosen, "收起来看不见的不算选中")
    }

    /** 按住一会儿再拖：树里是挪地方，标签是换位置。直接划是在翻，什么都不动。 */
    @Test fun holdingAndDraggingMovesThings() {
        val stage = stage()
        val (doc, folder) = stage.spot("清单", isLeft = true) to stage.spot("茶", isLeft = true)
        stage.drag(doc.center.x to doc.center.y, folder.center.x to folder.center.y)
        assertTrue(shed.room.resolve("清单.md").exists())
        stage.drag(doc.center.x to doc.center.y, folder.center.x to folder.center.y, hold = 700)
        stage.wait("挪进去") { shed.room.resolve("茶/清单.md").exists() && !shed.room.resolve("清单.md").exists() }

        for (path in listOf("茶/水温.md", "茶/清单.md")) { stage.model.files.open(Where(shed.place, path)); stage.wait("打开") { stage.model.doc?.let(stage.model::find)?.path == path }; stage.pass(500) }
        assertEquals(listOf("水温", "清单"), stage.tabs)
        val (first, last) = stage.spot("标签 水温") to stage.spot("标签 清单")
        stage.drag(last.left + 30 to last.center.y, first.left + 10 to first.center.y, hold = 700)
        assertEquals(listOf("清单", "水温"), stage.tabs)
    }

    /** 翻到别处看着，后台存了一次、名单换了一份，不能又被拉回原来那一行。 */
    @Test fun treeStaysWhereTheHandLeftIt() {
        val stage = stage { repeat(60) { shed.put("很多/第${it}篇.md", "第 $it 篇\n") } }
        stage.model.files.open(Where(shed.place, "很多/第5篇.md")); stage.opened("第 5 篇")
        stage.scroll(900f)
        val before = stage.scrolled
        assertTrue(before > 0)
        shed.put("很多/第5篇.md", "别处改过\n"); shed.look(); stage.pass(1_200)
        assertEquals(before, stage.scrolled)
    }

    @Test fun closedTabComesBackWithItsPlace() {
        val stage = stage()
        stage.model.files.open(Where(shed.place, "茶/绿茶/龙井.md")); stage.opened("温杯")
        val at = stage.page.text.indexOf("三分钟")
        stage.page.requestFocus(); stage.page.setSelection(at); stage.pass(200)
        stage.model.files.open(Where(shed.place, "清单.md")); stage.opened("买茶")
        stage.model.turn(stage.model.tabs.list[0].id); stage.opened("温杯")
        assertEquals(at, stage.page.selectionStart, "换来换去光标还在")
        assertTrue(stage.press(KeyEvent.KEYCODE_W, ctrl))
        stage.opened("买茶")
        assertEquals(listOf("清单"), stage.tabs)
        assertTrue(stage.press(KeyEvent.KEYCODE_T, ctrl or shift))
        stage.opened("温杯")
        assertEquals(listOf("龙井", "清单"), stage.tabs, "放回原处")
        assertEquals(at, stage.model.editor!!.selection.start)
    }

    /** 换标签不丢撤销，没存的字关掉之前存好。 */
    @Test fun undoStaysWithTheTabAndClosingSaves() {
        val stage = stage()
        stage.model.files.open(Where(shed.place, "清单.md")); stage.opened("买茶")
        val doc = stage.model.doc!!
        stage.page.requestFocus(); stage.page.editableText.insert(0, "写"); stage.pass(60)
        stage.wait("说还没存") { stage.isShowing("还没存") }
        stage.model.files.open(Where(shed.place, "茶/水温.md")); stage.opened("八十度")
        stage.model.turn(doc); stage.opened("买茶")
        assertTrue(stage.model.editor!!.canUndo)
        stage.model.editor!!.undo(); assertTrue(stage.model.editor!!.draft.text.startsWith("# 清单"))
        stage.page.editableText.append("末尾"); stage.model.closeTabs(setOf(doc)); stage.pass(600)
        stage.wait("存好了再关") { shed.room.resolve("清单.md").readText().endsWith("末尾") && stage.model.keeping.find(doc) == null }
    }

    @Test fun recentOrderNeighboursAndTrail() {
        val stage = stage()
        val ids = listOf("清单.md", "茶/水温.md", "茶/配置.yaml").map { path -> stage.model.files.open(Where(shed.place, path)); stage.wait("打开 $path") { stage.model.doc?.let(stage.model::find)?.path == path }; stage.pass(400); stage.model.doc!! }
        stage.model.cycle(1); assertEquals(ids[1], stage.model.doc)
        stage.model.cycle(1); assertEquals(ids[0], stage.model.doc, "按住 Ctrl 接着往下数")
        stage.model.tabs.settle(stage.model.doc)
        assertEquals(ids[0], stage.model.tabs.used.first())
        stage.press(KeyEvent.KEYCODE_RIGHT_BRACKET, ctrl or shift); assertEquals(ids[1], stage.model.doc)
        stage.press(KeyEvent.KEYCODE_1, KeyEvent.META_ALT_ON); assertEquals(ids[0], stage.model.doc)
        stage.model.travel(isBack = true); assertEquals(ids[1], stage.model.doc)
        stage.model.travel(isBack = false); assertEquals(ids[0], stage.model.doc)
        stage.model.tabs.pin(ids[2], true); assertEquals(ids[2], stage.model.tabs.list[0].id)
        assertEquals(setOf(ids[0], ids[1]), stage.model.tabs.ids(Tabs.Others.All), "固定的不跟着关")
    }

    @Test fun twinsSayWhereTheyAre() {
        val stage = stage { shed.put("酒/水温.md", "# 酒的水温\n") }
        for (path in listOf("茶/水温.md", "酒/水温.md")) { stage.model.files.open(Where(shed.place, path)); stage.wait("打开") { stage.model.doc?.let(stage.model::find)?.path == path } ; stage.pass(200) }
        assertTrue(stage.isShowing("标签 水温，茶") && stage.isShowing("标签 水温，酒"), "${stage.said()}")
    }

    /** 整个应用重来：标签、哪个是当前、光标、看法、侧栏都照旧，只先读当前那一个。 */
    @Test fun everythingComesBackAfterARestart() {
        val stage = stage()
        for (path in listOf("清单.md", "茶/绿茶/龙井.md", "茶/配置.yaml")) { stage.model.files.open(Where(shed.place, path)); stage.wait("打开") { stage.model.doc?.let(stage.model::find)?.path == path }; stage.pass(400) }
        stage.model.turn(stage.model.tabs.list[1].id); stage.opened("温杯")
        stage.model.editor!!.turn(ViewMode.Both); stage.pass(400)
        val at = stage.model.editor!!.draft.text.indexOf("三分钟")
        stage.model.editor!!.reveal(Span.at(at)); stage.model.tabs.pin(stage.model.tabs.list[0].id, true)
        stage.model.side.view = View.TAGS; stage.pass(1_000)
        stage.leave()
        shed.again()

        val again = shed.stage()
        again.opened("温杯")
        assertEquals(listOf("清单", "龙井", "配置.yaml"), again.tabs)
        assertTrue(again.model.tabs.list[0].isPinned)
        assertEquals(ViewMode.Both, again.model.editor!!.mode)
        assertEquals(at, again.model.editor!!.selection.start)
        assertEquals(View.TAGS, again.model.side.view)
        assertTrue(again.model.side.tree.open.any { it.path == "茶/绿茶" })
        assertEquals(1, again.model.keeping.open.size, "别的点到才读")
        // 文件没了的那一个，下次就不在了。
        again.leave(); shed.again(); shed.room.resolve("茶/配置.yaml").delete()
        val third = shed.stage()
        third.opened("温杯")
        third.wait("没了的去掉") { "配置.yaml" !in third.tabs || third.model.files.node(Where(shed.place, "茶/配置.yaml")) == null }
    }

    /** 折叠屏开合、分屏拖宽窄：字、选中的、撤销、没存的都在，展开又有标签。 */
    @Test @Config(qualifiers = "w390dp-h844dp") fun foldingKeepsTheWordsInHand() {
        val stage = stage0()
        stage.model.files.open(Where(shed.place, "清单.md")); stage.opened("买茶")
        val editor = stage.model.editor!!
        stage.page.requestFocus(); stage.page.editableText.insert(0, "展开前"); stage.page.setSelection(1, 3); stage.pass(60)
        stage.resize("w840dp-h700dp")
        assertSame(editor, stage.model.editor)
        assertEquals(listOf("清单"), stage.tabs)
        assertEquals(Span(1, 3), editor.selection)
        assertTrue(editor.canUndo)
        stage.shoot("折叠屏-展开")
        stage.resize("w600dp-h700dp")
        assertEquals(Span(1, 3), editor.selection)
        stage.resize("w390dp-h844dp")
        assertSame(editor, stage.model.editor)
        assertTrue(editor.draft.text.startsWith("展开前"))
        editor.undo(); assertTrue(editor.draft.text.startsWith("# 清单"))
        // 合着的时候退出去，再展开，标签还在。
        stage.model.back(); stage.pass(600)
        assertNull(stage.model.doc)
        stage.resize("w840dp-h700dp")
        assertEquals(listOf("清单"), stage.tabs)
    }

    private fun stage0(): Stagehand {
        shed.put("清单.md", "# 清单\n\n- [ ] 买茶\n")
        return shed.stage().also { stage -> stage.wait("列出来") { stage.model.docs.any { it.file == "清单.md" } } }
    }

    /** 竖着拿的平板：侧栏收着，叫一声才盖上来，点到外面、按返回就收。 */
    @Test @Config(qualifiers = "w800dp-h1200dp-hdpi") fun narrowDeskTucksTheSideBar() {
        shed.put("清单.md", "# 清单\n")
        val stage = shed.stage()
        stage.pass(400)
        assertFalse(stage.isShowing("新建文件夹"))
        stage.tap("放出侧栏"); assertTrue(stage.isShowing("新建文件夹"))
        stage.shoot("平板-竖着-侧栏")
        assertTrue(stage.model.back()); stage.pass(1_200)
        assertFalse(stage.isShowing("新建文件夹"))
    }

    @Test fun quickOpenFindsFilesActsLinesAndTags() {
        val stage = stage()
        assertTrue(stage.press(KeyEvent.KEYCODE_K, ctrl))
        stage.fill("快速打开", "龙井"); stage.pass(300)
        stage.shoot("平板-快速打开")
        stage.tap("龙井"); stage.opened("温杯")
        assertNull(stage.model.quick)
        stage.model.quick = ":5"; stage.pass(400); stage.tap("第 5 行"); stage.pass(300)
        assertEquals(5, stage.model.editor!!.caret.line)
        stage.model.quick = "#"; stage.pass(400); assertTrue(stage.isShowing("    冲泡")); stage.model.quick = null; stage.pass(200)
        stage.model.quick = ">源码"; stage.pass(400); stage.tap("源码"); stage.pass(400)
        assertEquals(ViewMode.Code, stage.model.editor!!.mode)
        stage.model.quick = "@茶"; stage.pass(400); stage.tap("茶/温度"); stage.pass(600)
        assertEquals(View.TAGS, stage.model.side.view)
        stage.wait("展开到这个标签") { stage.isShowing("水温") }
        // 没有这一篇就新建。
        stage.model.quick = "没有的一篇"; stage.pass(400); stage.tap("新建“没有的一篇”")
        stage.wait("建好") { shed.room.walk().any { it.name == "没有的一篇.md" } }
    }

    @Test fun shortcutsDoNotClash() {
        val keys = Act.keyed.map { it.key!! to it.name }
        assertEquals(emptyMap(), keys.groupBy({ it.first }, { it.second }).filterValues { it.size > 1 })
        // 重做两个都认；以前的版本挪到旁边去，和电脑版一样。
        fun names(code: Int, meta: Int) = keys.filter { it.first.matches(KeyEvent(0, 0, KeyEvent.ACTION_DOWN, code, 0, meta)) }.map { it.second }
        assertEquals(listOf("重做"), names(KeyEvent.KEYCODE_Y, ctrl))
        assertEquals(listOf("重做"), names(KeyEvent.KEYCODE_Z, ctrl or shift))
        assertEquals(listOf("以前的版本"), names(KeyEvent.KEYCODE_Y, ctrl or shift))
        // 系统自己管的那几个不占。
        for (code in listOf(KeyEvent.KEYCODE_A, KeyEvent.KEYCODE_C, KeyEvent.KEYCODE_X, KeyEvent.KEYCODE_V)) assertEquals(emptyList(), names(code, ctrl))
        assertEquals("Ctrl+Shift+F", Act.all.first { it.name == "在全部文件里查找" }.key!!.label)
        val stage = stage()
        assertFalse(stage.press(KeyEvent.KEYCODE_1, ctrl), "没开着一篇，看法换不了，键也不吃掉")
        assertTrue(stage.press(KeyEvent.KEYCODE_F, ctrl or shift))
        assertEquals(View.SEARCH, stage.model.side.view)
        assertTrue(stage.press(KeyEvent.KEYCODE_L, ctrl or shift)); assertFalse(stage.model.side.isOut)
        assertTrue(Act.shortcuts(stage.model).isNotEmpty())
        assertNotNull(stage.model.keeping.open as? Set<*>); assertTrue(stage.model.keeping.open.none { it is Editor })
    }
}
