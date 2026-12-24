package com.welape.markio.drawing

import android.graphics.Bitmap
import android.graphics.RectF
import android.os.Looper
import com.welape.markio.Bench
import com.welape.markio.design.Look
import java.time.Duration
import kotlin.test.assertEquals
import kotlin.test.assertIs
import kotlin.test.assertNotNull
import kotlin.test.assertTrue
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.awaitCancellation
import kotlinx.coroutines.launch
import org.json.JSONObject
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.Shadows.shadowOf

@RunWith(RobolectricTestRunner::class)
class DiagramsTest {
    private val skin = Bench.skins.first { it.id == "native" }
    private val artist = PaperArtist()
    private var clock = 0L
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main)
    private val all = Diagrams(artist, scope) { clock }
    private val told = ArrayList<String>()
    private val tell: (String) -> Unit = { told += it }

    private fun pass(millis: Long = 0) = repeat(4) {
        shadowOf(Looper.getMainLooper()).idleFor(Duration.ofMillis(millis / 4))
        Thread.sleep(15)
        shadowOf(Looper.getMainLooper()).idle()
        clock += millis / 4
    }

    private fun ask(source: String, isOpen: Boolean = false) = all.state(source, skin, 17f, isOpen, tell)

    @Test fun drawsOnceAndRemembers() {
        assertEquals(DiagramState.Loading, ask("甲"))
        assertEquals(DiagramState.Loading, ask("甲"))
        pass()
        assertEquals(listOf("甲"), told, "问了两遍，画好了只说一声")
        assertIs<DiagramState.Ready>(ask("甲"))
        assertEquals(DiagramState.Loading, ask("坏"))
        pass()
        assertEquals(DiagramState.Broken, ask("坏"))
        assertEquals(DiagramState.Broken, ask("  \n"))
        assertEquals(DiagramState.Broken, ask("x".repeat(60_000)))
        assertEquals(listOf("甲", "坏"), artist.drawn)
    }

    /** 接着打字，还没轮到的旧样子不画了；等着导出的那个照样等得到。 */
    @Test fun typingSkipsStaleOnes() {
        ask("先占着 等")
        pass()
        for (words in listOf("graph TD A", "graph TD AB", "graph TD ABC")) ask(words, isOpen = true)
        var out: DiagramDrawing? = null
        scope.launch { out = all.drawing("graph TD ABCD", skin, 17f) }
        pass()
        ask("graph TD ABCDE", isOpen = true)
        artist.gate.complete(Unit)
        pass()
        assertNotNull(out)
        assertTrue("graph TD A" !in artist.drawn && "graph TD AB" !in artist.drawn && "graph TD ABC" !in artist.drawn, "${artist.drawn}")
        assertTrue("graph TD ABCDE" in artist.drawn && "graph TD ABCD" in artist.drawn)
    }

    /** 卡住的等到点，换一块新的再试一次，还不行就先算画不出来，过一分钟再说。 */
    @Test fun stuckOnesAreGivenUpAndTriedLater() {
        ask("等")
        ask("乙")
        pass(Diagrams.PATIENCE + 200)
        assertEquals(1, artist.rests)
        assertEquals(listOf("等", "乙", "等"), artist.drawn, "别的排在它前面先画")
        assertEquals(listOf("乙"), told)
        pass(Diagrams.PATIENCE + 200)
        assertEquals(DiagramState.Broken, ask("等"))
        assertEquals(listOf("乙", "等"), told)
        artist.gate.complete(Unit)
        pass(Diagrams.REST)
        assertEquals(DiagramState.Loading, ask("等"))
        pass()
        assertIs<DiagramState.Ready>(ask("等"))
    }

    @Test fun crashesAreRetriedOnce() {
        ask("垮")
        pass()
        assertEquals(listOf("垮", "垮"), artist.drawn)
        assertEquals(DiagramState.Broken, ask("垮"))
    }

    /** 半分钟没有要画的，画图的那一块还给系统。 */
    @Test fun restsWhenIdle() {
        ask("甲")
        pass()
        assertEquals(0, artist.rests)
        pass(Diagrams.IDLE + 500)
        assertEquals(1, artist.rests)
    }

    @Test fun withoutWebPartNothingWaits() {
        val none = Diagrams(NoArtist, scope) { clock }
        none.state("甲", skin, 17f, false, tell)
        pass()
        assertEquals(listOf("甲"), told)
        assertEquals(DiagramState.Broken, none.state("乙", skin, 17f, false, tell), "知道没有了，就不用再等一遍")
    }

    /** 放大看的那一块：画不成、卡住了都先看着原来那一份；看完了也会把画图的那一块还回去。 */
    @Test fun pieceFailsQuietlyAndTheArtistStillRests() {
        ask("甲")
        pass()
        val drawing = (ask("甲") as DiagramState.Ready).drawing
        val part = RectF(10f, 10f, 40f, 30f)
        var out: List<Bitmap?> = emptyList()
        fun piece(from: DiagramArtist, wait: Long = 0): Bitmap? {
            val all = Diagrams(from, scope) { clock }
            var isDone = false
            scope.launch { out = listOf(all.piece(drawing, false, part, 4f)); isDone = true }
            pass(wait); pass()
            assertTrue(isDone)
            return out.single()
        }
        assertEquals(120 to 80, piece(artist)!!.run { width to height })
        assertEquals(part to 4f, artist.pieces.last())
        assertEquals(null, piece(NoArtist))
        assertEquals(null, piece(object : DiagramArtist by artist { override suspend fun piece(svg: String, part: RectF, scale: Float): ByteArray? = error("网页没了") }))
        assertEquals(null, piece(object : DiagramArtist by artist { override suspend fun piece(svg: String, part: RectF, scale: Float): ByteArray? = awaitCancellation() }, Diagrams.PATIENCE + 200))
        val rests = artist.rests
        piece(artist)
        pass(Diagrams.IDLE + 500)
        assertTrue(artist.rests > rests)
    }

    @Test fun textOnColoursIsReadableInEverySkin() {
        for (skin in Bench.skins) for (isDark in listOf(false, true)) {
            val whole = JSONObject(DiagramLook.of(Look(skin, isDark), 17f))
            val theme = whole.getJSONObject("themeVariables")
            // 时间线自己会把一排块调亮、把轴画成纸的颜色，都要压住。
            assertTrue(".eventWrapper{filter:none}" in whole.getString("themeCSS") && ".lineWrapper line{stroke:${theme.getString("lineColor")}}" in whole.getString("themeCSS"))
            fun tone(name: String) = Tone(theme.getString(name).drop(1).toInt(16) or (0xFF shl 24))
            fun check(text: String, ground: String) = tone(text).contrast(tone(ground)).let { assertTrue(it >= 4.5, "${skin.id} ${if (isDark) "夜" else "昼"} $text 在 $ground 上只有 %.2f".format(it)) }
            check("primaryTextColor", "primaryColor")
            check("noteTextColor", "noteBkgColor")
            check("taskTextColor", "taskBkgColor")
            check("taskTextColor", "critBkgColor")
            check("taskTextDarkColor", "activeTaskBkgColor")
            check("taskTextDarkColor", "doneTaskBkgColor")
            for (at in 0 until 12) {
                check("cScaleLabel$at", "cScale$at")
                check("pieSectionTextColor", "pie${at + 1}")
                if (at < 8) { check("gitBranchLabel$at", "git$at"); check("primaryTextColor", "fillType$at") }
            }
            assertTrue((1..12).map { theme.getString("pie$it") }.distinct().size >= 3, "${skin.id} 几块分不开")
        }
    }

    @Test fun sourceIsHandedOverAsWords() {
        // 里面写了引号、反斜杠、换行、收尾的标签，都不能变成程序。
        val call = DiagramLook.call(7, "a\"]);alert(1)//\\\n</script>\u2028", "{}", "{}", 2f)
        assertTrue(call.startsWith("markioDraw(7, \""))
        for (bad in listOf("\n", "</script>", "\u2028", "a\"]")) assertTrue(bad !in call, bad)
        val piece = DiagramLook.piece(9, "<svg>\"]);alert(1)//\\\n</script>\u2028", RectF(1f, 2f, 4f, 8f), 4f)
        assertTrue(piece.startsWith("markioPiece(9, \"") && ", 1.0, 2.0, 3.0, 6.0, 4.0)" in piece, piece)
        for (bad in listOf("\n", "</script>", "\u2028", "g>\"]")) assertTrue(bad !in piece, bad)
        assertEquals(null, DiagramLook.readPiece("""{"id":9,"error":"svg"}"""))
        assertEquals(2, DiagramLook.readPiece("""{"id":9,"png":"AQI="}""")!!.size)
        assertEquals(7 to null, DiagramLook.read("""{"id":7,"error":"Parse error"}"""))
        val (id, drawing) = DiagramLook.read("""{"id":8,"width":20,"height":10,"svg":"<svg/>","svgDark":"<svg />","png":"AQI=","pngDark":"Aw=="}""")
        assertEquals(8, id)
        assertEquals(listOf(20f, 10f), drawing!!.run { listOf(width, height) })
        assertEquals("<svg/>" to "<svg />", drawing.svg to drawing.svgDark)
        assertTrue("default-src 'none'" in DiagramLook.PAGE && "script-src" !in DiagramLook.PAGE && "connect-src" !in DiagramLook.PAGE)
    }

}
