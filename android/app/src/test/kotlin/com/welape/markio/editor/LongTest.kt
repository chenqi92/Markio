package com.welape.markio.editor

import com.welape.markio.aide.spare
import com.welape.markio.Bench
import com.welape.markio.MemoryLibrary
import com.welape.markio.OnScreen
import com.welape.markio.PlainMemory
import com.welape.markio.design.Look
import com.welape.markio.model.AppModel
import com.welape.markio.text.Span
import java.lang.reflect.Proxy
import kotlin.test.assertEquals
import kotlin.test.assertTrue
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.runBlocking
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner

@RunWith(RobolectricTestRunner::class)
class LongTest : OnScreen() {
    /** 长文摆一遍要好一会儿。刚打开还不知道多宽，等量好了只摆一遍，那之前字也已经在了。 */
    @Test fun openingLaysOutOnce() {
        val library = MemoryLibrary()
        val file = library.put("长.md", "# 长\n\n**一段**\n")
        val look = Look(Bench.skins.first(), false)
        val editor = Editor(AppModel(library, PlainMemory(), CoroutineScope(SupervisorJob() + Dispatchers.Main), spare()), runBlocking { library.open(file.card.id) }, PageStyle(look, 360f, true, 1f))
        val shown = ArrayList<PageText>()
        editor.surface = Proxy.newProxyInstance(javaClass.classLoader, arrayOf(Surface::class.java)) { _, what, with ->
            when (what.name) { "renew" -> shown.add(with[0] as PageText).let { }; "getWords" -> shown.last(); "getSelection" -> Span.at(0); "isComposing" -> false; else -> null }
        } as Surface
        assertEquals(file.text, "${shown.last()}")
        val wide = PageStyle(look, 800f, false, 1f)
        editor.use(wide)
        fun laid() = shown.count { it.getSpans(0, it.length, Row::class.java).isNotEmpty() }
        assertEquals(1, laid())
        assertEquals(3, shown.last().getSpans(0, file.text.length, Row::class.java).size)
        editor.use(wide)
        assertEquals(1, laid(), "没变就不用再摆")
    }

    /** 十万字的一篇，在中间打字。算上系统排版，每个字要多久。 */
    @Test fun typingInTheMiddleOfALongPage() {
        val one = "## 小节\n\n先停写，再找最近的一份**全量**，然后按时间补增量。" + "山水上，江水中，井水下。".repeat(20) + "\n\n- 全量在 `backup/full`\n- [ ] 核对\n\n> 只是开始。\n\n"
        val text = one.repeat(100_000 / one.length)
        val opened = System.nanoTime()
        val bench = Bench(text)
        println("打开 ${text.length} 字：${(System.nanoTime() - opened) / 1_000_000} 毫秒")
        bench.focus(text.indexOf("井水下", text.length / 2))
        bench.type("先热热身再量一遍看看")
        val times = "接着往下写几十个字看看每一个字要等多久才能出现在屏幕上面呢".map { letter ->
            val from = System.nanoTime()
            bench.type("$letter")
            (System.nanoTime() - from) / 1e6
        }.sorted()
        println("每个字：中位 %.1f 毫秒，最慢 %.1f 毫秒".format(times[times.size / 2], times.last()))
        assertTrue(times[times.size / 2] < 100, "太慢了：${times[times.size / 2]}")
    }
}
