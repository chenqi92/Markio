package com.welape.markio.editor

import com.welape.markio.OnScreen
import com.welape.markio.Stagehand
import kotlin.test.assertEquals
import kotlin.test.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner

/** 点了带 `#` 的链接，打开就停在那一节。 */
@RunWith(RobolectricTestRunner::class)
class JumpTest : OnScreen() {
    private val long = (1..60).joinToString("\n\n") { "## 第 $it 节\n\n说了些话。" }
    private val Stagehand.at get() = page.selectionStart
    private val Stagehand.scrolls get() = (page.parent as PageScroller).scrollY

    @Test fun linkGoesToTheSection() {
        val stage = Stagehand()
        val from = stage.put("头.md", "[[长#第 40 节]]")
        val to = stage.put("长.md", long)
        stage.model.show(from.id); stage.pass(600)
        stage.page.editor.follow(Goal("长", "第 40 节", false)); stage.pass(800)
        assertEquals(to.id, stage.model.doc)
        assertEquals(long.indexOf("## 第 40 节"), stage.at)
        assertTrue(stage.scrolls > 0)

        // 正开着的就是这一篇，也翻过去。
        stage.page.editor.follow(Goal("长", "第 2 节", false)); stage.pass(800)
        assertEquals(long.indexOf("## 第 2 节"), stage.at)
        stage.page.editor.follow(Goal("", "第 50 节", false)); stage.pass(800)
        assertEquals(long.indexOf("## 第 50 节"), stage.at)
    }

    @Test fun missingSectionStaysAtTheTop() {
        val stage = Stagehand()
        val from = stage.put("头.md", "[[长#没有]]")
        stage.put("长.md", long)
        stage.model.show(from.id); stage.pass(600)
        stage.page.editor.follow(Goal("长", "没有", false)); stage.pass(800)
        assertEquals(0, stage.scrolls)
    }
}
