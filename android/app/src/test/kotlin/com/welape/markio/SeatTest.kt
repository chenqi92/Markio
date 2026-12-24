package com.welape.markio

import com.welape.markio.model.AppModel
import com.welape.markio.model.AppModel.Section
import com.welape.markio.model.Where
import com.welape.markio.text.Span
import java.util.UUID
import kotlin.test.assertEquals
import kotlin.test.assertNull
import kotlin.test.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config

/** 离开一会儿再回来，还在原来的地方。 */
@RunWith(RobolectricTestRunner::class)
class SeatTest : OnScreen() {
    private fun stage(count: Int = 60) = Stagehand().also { stage ->
        repeat(count) { stage.library.put("茶/第$it.md", "# 第$it\n\n#龙井 说的是茶") }
        stage.put("茶/长.md", (1..200).joinToString("\n\n") { "第 $it 段" })
    }

    @Test fun listStaysWhereItWas() {
        val stage = stage()
        stage.model.section = Section.All; stage.pass(600)
        stage.scroll(900f)
        val before = stage.scrolled
        assertTrue(before > 0)
        stage.model.show(stage.model.docs[20].id); stage.pass(600)
        assertTrue(stage.model.back()); stage.pass(600)
        assertEquals(before, stage.scrolled)
    }

    @Test fun tagsAndTodosStayToo() {
        val stage = Stagehand()
        repeat(40) { stage.library.put("第$it.md", "#龙井\n\n- [ ] 做第 $it 件") }
        stage.put("最后.md", "没有")
        for (page in listOf(Section.OfTag("龙井"), Section.Todos)) {
            stage.model.section = page; stage.pass(600)
            stage.scroll(900f)
            val before = stage.scrolled
            assertTrue(before > 0)
            stage.model.show(stage.model.docs[3].id); stage.pass(600)
            assertTrue(stage.model.back()); stage.pass(600)
            assertEquals(before, stage.scrolled, "$page")
        }
    }

    @Test fun listStaysOnTheFoldableToo() {
        val stage = stage()
        stage.model.section = Section.All; stage.pass(600)
        stage.scroll(900f)
        stage.resize("w673dp-h841dp-xhdpi")
        assertEquals(Section.All, stage.model.section)
        assertTrue(stage.scrolled > 0)
    }

    @Test fun searchKeepsItsWordsAndResults() {
        val stage = stage(3)
        stage.tap("搜索")
        stage.fill("搜索全部来源", "龙井")
        assertTrue(stage.isShowing("第1"), "${stage.said()}")
        stage.model.found!!.first().let(stage.model::show); stage.pass(600)
        assertTrue(stage.model.back()); stage.pass(600)
        assertEquals("龙井", stage.filled("搜索全部来源"))
        assertTrue(stage.isShowing("第1"))
        // 要看的是结果，别跳出键盘。
        stage.tap("书架"); stage.tap("搜索")
        assertEquals("龙井", stage.filled("搜索全部来源"))
    }

    @Test fun tagFromSearchGoesBackToSearch() {
        val stage = stage(3)
        stage.tap("搜索")
        stage.tap("标签 龙井，3 篇")
        assertEquals(Section.OfTag("龙井"), stage.model.section)
        assertTrue(stage.isShowing("第1"))
        assertTrue(stage.model.back())
        assertEquals(Section.Search, stage.model.section)
        assertTrue(stage.model.back())
        assertEquals(Section.Shelf, stage.model.section)
    }

    @Test fun takenAwayBySystemComesBackToTheSameLine() {
        val stage = stage()
        stage.model.section = Section.All; stage.pass(600)
        stage.model.show(stage.model.docs.last().id); stage.pass(600)
        stage.page.editor.surface!!.show(Span.at(stage.page.text.indexOf("第 120 段")), isTop = true)
        stage.pass(300)
        val seat = stage.page.seat
        assertEquals(stage.page.text.indexOf("第 120 段"), seat)

        val again = Stagehand(shelf = stage.shelf, saved = stage.freeze())
        again.pass(600)
        assertEquals(stage.model.doc, again.model.doc)
        assertEquals(Section.All, again.model.section)
        assertEquals(seat, again.page.seat)
    }

    /** 上次停在别处的一篇，从搜索结果里点进来，看到的是搜到的那一处。 */
    @Test fun spotWinsOverTheLastPlace() {
        val stage = stage(2)
        val long = stage.model.docs.first { it.name == "长" }
        stage.model.show(long.id); stage.pass(600)
        stage.page.editor.surface!!.show(Span.at(stage.page.text.indexOf("第 120 段")), isTop = true); stage.pass(400)
        val before = stage.page.seat
        stage.model.back(); stage.pass(800)
        stage.model.show(long.id); stage.pass(800)
        assertEquals(before, stage.page.seat, "再打开还停在原处")
        stage.model.back(); stage.pass(800)
        val at = stage.library.files.getValue(long.id).text.indexOf("第 20 段")
        stage.model.show(long.id, AppModel.Spot.Words(Span(at, at + 5))); stage.pass(1_200)
        val seen = stage.page.layout.let { it.getLineStart(it.getLineForVertical(stage.page.window().first))..it.getLineEnd(it.getLineForVertical(stage.page.window().last)) }
        assertTrue(at in seen, "$at 不在 $seen")
    }

    @Test fun deletedMeanwhileIsNotOpenedAgain() {
        val stage = stage(3)
        val doc = stage.model.docs.first().id
        stage.model.show(doc); stage.pass(600)
        val saved = stage.freeze()
        stage.library.files.remove(doc)
        val again = Stagehand(shelf = stage.shelf, saved = saved)
        again.pass(300)
        assertNull(again.model.doc)
        assertNull(again.model.trouble)
    }

    @Test fun sectionsAreWrittenDownAndReadBack() {
        val all = listOf(Section.Shelf, Section.All, Section.Todos, Section.Search, Section.Bin, Section.OfBook("a/书架"), Section.OfPlace(UUID(1, 2)), Section.OfTag("文档"), Section.Files, Section.InFolder(Where(UUID(1, 2), "茶/水")))
        assertEquals(all, all.map { Section.of(it.key) })
        assertNull(Section.of("源不是编号"))
    }

    @Test @Config(qualifiers = "w1280dp-h800dp-land-hdpi") fun sidebarDoesNotCountAsWalkingIn() {
        val stage = stage(3)
        stage.tap("搜索"); stage.tap("回收站")
        assertEquals(Section.Bin, stage.model.section)
        assertTrue(stage.model.back())
        assertEquals(Section.Shelf, stage.model.section)
    }
}
