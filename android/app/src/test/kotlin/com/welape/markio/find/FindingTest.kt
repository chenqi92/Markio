package com.welape.markio.find

import com.welape.markio.OnScreen
import com.welape.markio.Stagehand
import com.welape.markio.code.CodeBench
import com.welape.markio.editor.ViewMode
import com.welape.markio.text.Span
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner

/** 在一篇里找和换。 */
@RunWith(RobolectricTestRunner::class)
class FindingTest : OnScreen() {
    private fun CodeBench.look(words: String, isCase: Boolean = false, isWhole: Boolean = false, isRegex: Boolean = false) {
        editor.finding.query = editor.finding.query.copy(words = words, isCaseSensitive = isCase, isWholeWord = isWhole, isRegex = isRegex)
        pass(200)
    }

    @Test fun countsAndWalksAround() {
        val bench = CodeBench("tea Tea teapot 茶\nTEA\n")
        val finding = bench.editor.finding
        bench.focus(4)
        finding.open(isReplacing = false); bench.look("tea")
        assertEquals("第 2 处，共 4 处", finding.summary, "从光标往后的第一处")
        assertEquals("Tea", bench.view.text.string(bench.view.select))
        finding.go(isBack = false); finding.go(isBack = false); finding.go(isBack = false)
        assertEquals("第 1 处，共 4 处", finding.summary, "到底了绕回来")
        finding.go(isBack = true); assertEquals("第 4 处，共 4 处", finding.summary)
        bench.look("tea", isWhole = true); assertEquals(3, finding.hits.size)
        bench.look("tea", isCase = true); assertEquals(2, finding.hits.size)
        bench.look("没有的"); assertEquals("没有", finding.summary)
        bench.look("(", isRegex = true); assertNotNull(finding.failure); assertTrue(finding.hits.isEmpty())
        finding.close(); bench.pass(100)
        assertEquals("", finding.summary); assertTrue(bench.view.hits.isEmpty())
    }

    @Test fun pickedWordsAreWhatToFind() {
        val bench = CodeBench("温度 80\n温度 90\n")
        bench.view.pick(Span(0, 2))
        bench.editor.finding.open(isReplacing = false); bench.pass(200)
        assertEquals("温度", bench.editor.finding.query.words)
        assertEquals(2, bench.view.hits.size)
    }

    @Test fun replacingAllIsOneUndoAndGroupsWork() {
        val old = "a=1\nb=2\nc=3\n"
        val bench = CodeBench(old)
        val finding = bench.editor.finding
        finding.open(isReplacing = true); bench.look("(\\w)=(\\d)", isRegex = true)
        finding.filler = "$2=$1"
        finding.replace(); bench.pass(200)
        assertEquals("1=a\nb=2\nc=3\n", bench.text)
        assertEquals("b=2", bench.view.text.string(bench.view.select), "换完停在下一处")
        finding.replaceAll(); bench.pass(200)
        assertEquals("1=a\n2=b\n3=c\n", bench.text)
        bench.editor.undo(); assertEquals("1=a\nb=2\nc=3\n", bench.text)
        bench.editor.undo(); assertEquals(old, bench.text)
    }

    @Test fun onlyInsideTheSelection() {
        val bench = CodeBench("茶 茶\n茶\n茶\n")
        bench.view.pick(Span(4, 6))
        val finding = bench.editor.finding
        finding.open(isReplacing = true); finding.toggleScope(); bench.look("茶")
        assertEquals(1, finding.hits.size)
        finding.filler = "水"; finding.replaceAll(); bench.pass(200)
        assertEquals("茶 茶\n水\n茶\n", bench.text)
        finding.toggleScope(); bench.pass(200)
        assertEquals(3, finding.hits.size)
    }

    @Test fun marksFollowTypingAndFoldedHitsOpen() {
        val bench = CodeBench("# 一\n\n茶\n\n# 二\n\n茶\n", "篇.md")
        bench.wait("数好") { bench.view.folds.all.size == 2 }
        bench.view.foldAll(true)
        val finding = bench.editor.finding
        finding.open(isReplacing = false); bench.look("茶")
        assertFalse(bench.view.folds.isHidden(2), "找到的藏着就打开")
        bench.focus(0); bench.type("水")
        assertEquals(listOf(Span(6, 7), Span(14, 15)).map { it.start }, bench.view.hits.map { it.start })
        bench.pass(400); assertEquals(2, finding.hits.size)
    }

    /** 排版那一面用的也是这一条，换了看法还在。 */
    @Test fun sameBarOnThePageAndItSurvivesTheSwitch() {
        val stage = Stagehand()
        val card = stage.put("茶.md", "# 茶\n\n龙井是茶。\n\n**茶**\n")
        stage.model.show(card.id); stage.pass(600)
        stage.tap("更多"); stage.tap("查找和替换")
        stage.fill("查找内容", "茶"); stage.pass(300)
        assertTrue(stage.isShowing("第 1 处，共 3 处"), "${stage.said()}")
        stage.tap("下一处"); assertTrue(stage.isShowing("第 2 处，共 3 处"))
        stage.shoot("手机-查找-排版")
        stage.fill("换成", "水"); stage.tap("替换")
        assertEquals("# 茶\n\n龙井是水。\n\n**茶**\n", stage.page.text.toString())
        val editor = stage.page.editor
        editor.turn(ViewMode.Code); stage.pass(600)
        assertEquals(2, editor.code!!.hits.size)
        stage.shoot("手机-查找-源码")
        stage.tap("全部替换")
        assertEquals("# 水\n\n龙井是水。\n\n**水**\n", editor.draft.text)
        editor.undo(); editor.undo()
        assertEquals("# 茶\n\n龙井是茶。\n\n**茶**\n", editor.draft.text)
        stage.tap("关上查找")
        assertFalse(editor.finding.isShown)
        assertNull(editor.finding.failure)
    }
}
