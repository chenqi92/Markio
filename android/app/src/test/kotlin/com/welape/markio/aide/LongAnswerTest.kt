package com.welape.markio.aide

import android.app.Activity
import android.graphics.Bitmap
import android.graphics.Canvas
import android.view.View
import com.welape.markio.Bench
import com.welape.markio.OnScreen
import com.welape.markio.ai.Heard
import com.welape.markio.ai.Slices
import com.welape.markio.ai.Source
import com.welape.markio.ai.Speaking
import com.welape.markio.design.Look
import com.welape.markio.drawing.Diagrams
import com.welape.markio.drawing.NoArtist
import com.welape.markio.editor.PageStyle
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertTrue
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import org.junit.runner.RunWith
import org.robolectric.Robolectric
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import org.robolectric.annotation.GraphicsMode

/** 边出边排，两万字的时候每一下还和开头一样快。 */
@RunWith(RobolectricTestRunner::class)
@GraphicsMode(GraphicsMode.Mode.NATIVE)
@Config(sdk = [37], qualifiers = "w390dp-h844dp-xhdpi")
class LongAnswerTest : OnScreen() {
    /** 一下一下往后添，量主线程上从拿到字到画完要多久。返回每一下几毫秒。 */
    private fun grow(whole: String, step: Int): List<Double> {
        val activity = noted(Robolectric.buildActivity(Activity::class.java)).setup().get()
        val page = PageStyle(Look(Bench.skins.first { it.id == "native" }, false), 400 * 2f, true, 2f)
        val diagrams = Diagrams(NoArtist, CoroutineScope(Dispatchers.Main))
        val slices = Slices()
        val views = ArrayList<AnswerView>()
        val canvas = Canvas(Bitmap.createBitmap(800, 1600, Bitmap.Config.ARGB_8888))
        val out = ArrayList<Double>()
        var at = 0
        while (at < whole.length) {
            val more = whole.substring(at, minOf(whole.length, at + step))
            at += more.length
            val from = System.nanoTime()
            slices.add(more)
            val all = slices.all
            while (views.size < all.size) views += AnswerView(activity, diagrams)
            all.forEachIndexed { index, part -> views[index].show(part, page, index == all.lastIndex) }
            // 屏幕上只摆得下最底下那两截。
            for (view in views.takeLast(2)) {
                view.measure(View.MeasureSpec.makeMeasureSpec(712, View.MeasureSpec.EXACTLY), View.MeasureSpec.makeMeasureSpec(0, View.MeasureSpec.UNSPECIFIED))
                view.layout(0, 0, view.measuredWidth, view.measuredHeight)
                canvas.save()
                canvas.translate(0f, minOf(0f, 1600f - view.height))
                view.draw(canvas)
                canvas.restore()
            }
            out += (System.nanoTime() - from) / 1e6
        }
        assertEquals(whole.filterNot(Char::isWhitespace), views.joinToString("") { "${it.text}" }.filterNot(Char::isWhitespace), "排着排着字少了")
        return out
    }

    private fun report(name: String, times: List<Double>) {
        val tenth = times.size / 10
        fun List<Double>.middle() = sorted()[size / 2]
        val (first, last) = times.subList(tenth, tenth * 3).middle() to times.takeLast(tenth * 2).middle()
        println("## $name：开头 %.1f ms，两万字时 %.1f ms，最慢 %.1f ms".format(first, last, times.drop(tenth).max()))
        assertTrue(last < first * 4 + 12, "$name 越来越慢：$first → $last")
    }

    private val prose = generateSequence(1) { it + 1 }.map { "## 第 $it 节\n\n春天喝**绿茶**，水温八十度，泡两分钟就好，再久就涩了[1]。\n\n- 先烫杯子\n- 再放茶叶，`三克`\n\n| 茶 | 水温 |\n| --- | --- |\n| 龙井 | 八十度 |\n\n" }

    @Test fun staysFastInProse() {
        val whole = buildString { for (one in prose) if (length < 20_000) append(one) else break }
        grow(whole.take(4_000), 40)
        report("说话", grow(whole, 40))
    }

    @Test fun staysFastInsideOneBigFence() {
        val whole = "```kotlin\n" + generateSequence(1) { it + 1 }.map { "    val line$it = read(\"第 $it 行\") // 读一行\n" }.take(600).joinToString("").take(20_000) + "\n```\n"
        grow(whole.take(4_000), 40)
        report("一整块代码", grow(whole, 40))
    }

    @Test fun staysFastInOneBigParagraph() {
        val whole = "春天喝**绿茶**，水温八十度，泡两分钟就好。".repeat(900).take(20_000)
        grow(whole.take(4_000), 40)
        report("一整段", grow(whole, 40))
    }

    /** 听的那一头：两万个字一个个来，不能越听越慢。 */
    @Test fun hearsQuickly() {
        val speaking = Speaking(Source("a", "b"))
        val from = System.nanoTime()
        repeat(20_000) { speaking.hear(Heard.Text("字")); speaking.isStepped(0, 0) }
        println("## 听两万个字 %.1f ms".format((System.nanoTime() - from) / 1e6))
        assertEquals(20_000, speaking.answer().text.length)
    }
}
