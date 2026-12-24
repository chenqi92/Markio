package com.welape.markio.editor

import android.graphics.Bitmap
import android.graphics.Canvas
import android.graphics.Color
import android.view.KeyEvent
import com.welape.markio.Bench
import com.welape.markio.OnScreen
import com.welape.markio.Stagehand
import com.welape.markio.shell.Act
import kotlin.math.abs
import kotlin.test.assertEquals
import kotlin.test.assertNull
import kotlin.test.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import org.robolectric.annotation.GraphicsMode

/** 专注：写着的那一段清楚，别的淡；写着的那一行停在差不多高的地方；出来回到原处。 */
@RunWith(RobolectricTestRunner::class)
@GraphicsMode(GraphicsMode.Mode.NATIVE)
@Config(qualifiers = "w400dp-h850dp-xhdpi")
class FocusTest : OnScreen() {
    private val text = (1..60).joinToString("\n\n") { "第 $it 段，写着几个字，不长也不短。" }
    private fun Bench.focusing(isOn: Boolean) { model.sight.isFocusing = isOn; editor.focused(isOn); pass(600) }

    /** 光标那一行的正中，在露着的地方从上往下的几成。 */
    private fun Bench.share(bottom: Int = 0): Float {
        val line = page.layout.getLineForOffset(page.selectionEnd)
        val y = (page.layout.getLineTop(line) + page.layout.getLineBottom(line)) / 2f + page.totalPaddingTop - scroller.scrollY
        return (y - px(56)) / (scroller.height - px(56) - bottom)
    }

    @Test fun otherParagraphsAreDim() {
        val bench = Bench("第一段\n接着\n\n第二段\n\n```\n码\n\n空一行\n```\n\n$$\nx\n$$\n")
        bench.focus(1)
        bench.focusing(true)
        fun passage() = bench.editor.passage?.let { bench.text.substring(it.start, it.end) }
        assertEquals("第一段\n接着\n", passage())
        bench.focus(bench.text.indexOf("第二段")); assertEquals("第二段\n", passage())
        bench.focus(bench.text.indexOf("空一行")); assertEquals("```\n码\n\n空一行\n```\n", passage(), "代码块里有空行，还是一段")
        bench.focus(bench.text.indexOf("x\n")); assertEquals("$$\nx\n$$\n", passage())
        // 画出来真的淡了：同样的字，专注的时候只有一处还是最深的。
        bench.focus(1)
        fun darkest(words: String): Int {
            val image = Bitmap.createBitmap(bench.page.width, bench.page.height, Bitmap.Config.ARGB_8888).also { bench.page.draw(Canvas(it)) }
            val line = bench.page.layout.getLineForOffset(bench.text.indexOf(words))
            return (bench.page.layout.getLineTop(line) until bench.page.layout.getLineBottom(line)).minOf { y -> (0 until image.width step 2).minOf { x -> Color.red(image.getPixel(x, y + bench.page.totalPaddingTop)) } }
        }
        assertTrue(darkest("第一段") < 60 && darkest("第二段") > 150, "${darkest("第一段")} ${darkest("第二段")}")
        bench.focusing(false)
        assertNull(bench.editor.passage)
        assertTrue(darkest("第二段") < 60)
        for (isDark in listOf(false, true)) Bench("# 标题\n\n$text", isDark = isDark).run { focus(this.text.indexOf("第 4 段") + 5); focusing(true); shoot("专注${if (isDark) "-夜" else ""}") }
    }

    @Test fun caretLineStaysAtTheSameHeight() {
        val bench = Bench(text)
        bench.focus(bench.text.indexOf("第 30 段") + 8)
        bench.focusing(true)
        assertTrue(abs(bench.share() - 0.42f) < 0.04f, "${bench.share()}")
        // 一直写，折行、另起一段，都停在那里。
        repeat(5) { bench.type("接着写很长的一段字好让它折行接着写很长的一段字好让它折行\n"); bench.pass(400) }
        assertTrue(abs(bench.share() - 0.42f) < 0.04f, "${bench.share()}")
        // 最后一行也停得到。
        bench.focus(); bench.type("尾"); bench.pass(600)
        assertTrue(abs(bench.share() - 0.42f) < 0.04f, "${bench.share()}")
        // 键盘上来，露着的地方矮了，照露着的地方算。
        bench.scroller.use(bench.look, bench.px(56), bench.px(300)); bench.pass(600)
        bench.type("字"); bench.pass(600)
        assertTrue(abs(bench.share(bench.px(300)) - 0.42f) < 0.05f, "${bench.share(bench.px(300))}")
    }

    @Test fun leavingGoesBackUnlessSomethingChanged() {
        val bench = Bench(text)
        bench.focus(bench.text.indexOf("第 30 段"))
        bench.scroller.scrollTo(0, bench.page.layout.getLineTop(bench.page.layout.getLineForOffset(bench.text.indexOf("第 28 段"))))
        bench.idle()
        val (before, words) = bench.scroller.scrollY to bench.text
        bench.focusing(true)
        assertTrue(bench.scroller.scrollY != before)
        bench.focusing(false)
        assertTrue(abs(bench.scroller.scrollY - before) <= 2, "${bench.scroller.scrollY} 原来 $before")
        assertEquals(words, bench.text)
        // 写过字的，就停在写到的地方。
        bench.focusing(true)
        bench.type("字"); bench.pass(400)
        val now = bench.scroller.scrollY
        bench.focusing(false)
        assertTrue(abs(bench.scroller.scrollY - now) <= bench.editor.page.lineHeight, "${bench.scroller.scrollY} 停在 $now")
    }

    @Test fun worksWithTheKeyboardOnAPhone() {
        val stage = Stagehand()
        val card = stage.put("笔记.md", text)
        stage.model.show(card.id); stage.pass(600)
        stage.page.run { requestFocus(); setSelection(this.text.indexOf("第 30 段")) }
        stage.keyboard(300)
        fun press(code: Int) = Act.press(stage.model, stage.activity, KeyEvent(0, 0, KeyEvent.ACTION_DOWN, code, 0, KeyEvent.META_CTRL_ON))
        assertTrue(press(KeyEvent.KEYCODE_PERIOD)); stage.pass(800)
        assertTrue(stage.model.sight.isFocusing)
        stage.page.onCreateInputConnection(android.view.inputmethod.EditorInfo())!!.commitText("好", 1); stage.pass(800)
        val box = stage.page.caretBox!!
        val density = stage.activity.resources.displayMetrics.density
        val height = stage.activity.window.decorView.height
        // 光标在键盘和格式条上面，也没有被顶上的按钮挡着。
        assertTrue(box.bottom < height - (300 + 68) * density && box.top > 90 * density, "$box 屏幕高 $height")
        stage.shoot("专注-键盘")
        press(KeyEvent.KEYCODE_PERIOD); stage.pass(400)
        assertEquals(false, stage.model.sight.isFocusing)
    }

}
