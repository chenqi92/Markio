package com.welape.markio.drawing

import android.graphics.Bitmap
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.RectF
import android.text.Spanned
import com.welape.markio.Bench
import com.welape.markio.OnScreen
import com.welape.markio.editor.Figure
import com.welape.markio.editor.PagePrinter
import com.welape.markio.editor.Sum
import com.welape.markio.editor.row
import java.io.ByteArrayOutputStream
import kotlin.test.assertEquals
import kotlin.test.assertIs
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import org.robolectric.annotation.GraphicsMode

/** 照吩咐画一张的替身：写着“坏”的画不出来，写着“等”的等人放行。`fine` 是一 dp 画几个像素。 */
class PaperArtist(private val width: Int = 300, private val height: Int = 160, private val fine: Int = 2) : DiagramArtist {
    val drawn = ArrayList<String>()
    var rests = 0
    var gate = CompletableDeferred<Unit>()

    override suspend fun draw(source: String, day: String, night: String): DiagramDrawing? {
        drawn += source
        if ("等" in source) gate.await()
        if ("垮" in source) error("网页没了")
        return if ("坏" in source) null else DiagramDrawing(width.toFloat(), height.toFloat(), "<svg id=\"day\"/>", "<svg id=\"night\"/>", png(Color.rgb(0, 120, 60)), png(Color.rgb(120, 220, 160)))
    }

    private fun png(color: Int): ByteArray {
        val image = Bitmap.createBitmap(width * fine, height * fine, Bitmap.Config.ARGB_8888).also { Canvas(it).drawColor(color) }
        return ByteArrayOutputStream().also { image.compress(Bitmap.CompressFormat.PNG, 100, it) }.toByteArray()
    }

    /** 放大了重画过的几块：哪里、几倍。 */
    val pieces = ArrayList<Pair<RectF, Float>>()

    override suspend fun piece(svg: String, part: RectF, scale: Float): ByteArray? {
        pieces += RectF(part) to scale
        // 换一种颜色，看得出是重画的那一份。
        val image = Bitmap.createBitmap(maxOf(1, (part.width() * scale).toInt()), maxOf(1, (part.height() * scale).toInt()), Bitmap.Config.ARGB_8888).also { Canvas(it).drawColor(PIECE) }
        return ByteArrayOutputStream().also { image.compress(Bitmap.CompressFormat.PNG, 100, it) }.toByteArray()
    }

    override fun rest() { rests++ }

    companion object { val PIECE = Color.rgb(200, 90, 0) }
}

@RunWith(RobolectricTestRunner::class)
@GraphicsMode(GraphicsMode.Mode.NATIVE)
@Config(qualifiers = "w400dp-h850dp-xhdpi")
class FigureTest : OnScreen() {
    private fun Bench.sums() = (page.editableText as Spanned).let { text -> text.getSpans(0, text.length, Sum::class.java).map { "${text.subSequence(text.getSpanStart(it), text.getSpanEnd(it))}" }.sorted() }
    private fun Bench.look(words: String) = assertNotNull(page.editableText.row(text.indexOf(words))).look
    private fun Bench.lineHeight(words: String) = page.layout.run { getLineForOffset(this@lineHeight.text.indexOf(words)).let { getLineBottom(it) - getLineTop(it) } }

    @Test fun formulaIsDrawnAndSourceShowsAtCaret() {
        val bench = Bench("水 \$x^2$ 沸，**\$a$** 和 \$\\无$\n\n尾")
        assertEquals(listOf("\$a$", "\$x^2$"), bench.sums())
        bench.focus(bench.text.indexOf("x^2"))
        assertEquals(listOf("\$a$"), bench.sums())
        // 接着改，改完离开又画出来。
        bench.page.setSelection(bench.text.indexOf("$ 沸"))
        bench.type("+1")
        assertEquals("水 \$x^2+1$ 沸，**\$a$** 和 \$\\无$\n\n尾", bench.text)
        assertEquals(listOf("\$a$"), bench.sums())
        bench.page.setSelection(bench.text.length)
        bench.idle()
        assertEquals(listOf("\$a$", "\$x^2+1$"), bench.sums())
    }

    /** 只有夹着高公式的那一行高，折下来的别的行还是平常那么高。 */
    @Test fun tallFormulaOnlyLiftsItsOwnLine() {
        val bench = Bench("先写很长很长的一行字，写到要折到下一行去，再写一个 \$\\dfrac{\\dfrac{a}{b}}{\\dfrac{c}{d}}$ 高的公式，后面接着写很长很长的字，一直写到又折了一行，再折一行。\n\n平常")
        val plain = bench.lineHeight("平常")
        val layout = bench.page.layout
        val heights = (0 until layout.getLineForOffset(bench.text.indexOf("平常")) - 1).map { layout.getLineBottom(it) - layout.getLineTop(it) }
        assertEquals(1, heights.count { it > plain * 1.3 }, "$heights 平常 $plain")
        assertTrue(heights.count { it == plain } >= 2, "$heights 平常 $plain")
    }

    @Test fun blockFormulaFoldsIntoPictureAndPreviewsBelowSource() {
        val bench = Bench("上\n\n$$\n\\sum_{i=1}^{n} x_i\n$$\n\n下")
        val figure = assertNotNull(bench.look("$$").figure)
        assertIs<Figure.Sight.Formula>(figure.sight)
        assertTrue(!figure.isPreview && bench.look("$$").above > figure.height)
        assertNull(bench.look("\\sum").figure)
        val shut = bench.page.layout.height
        bench.focus(bench.text.indexOf("\\sum"))
        assertNull(bench.look("$$").figure)
        val open = assertNotNull(bench.page.editableText.row(bench.text.lastIndexOf("$$"))).look
        assertTrue(assertNotNull(open.figure).isPreview && open.below > figure.height)
        assertTrue(bench.page.layout.height > shut)
        // 写到一半排不出来，照原文放着，字一个不丢。
        bench.page.setSelection(bench.text.indexOf(" x_i"))
        bench.type("^{")
        assertTrue("^{ x_i" in bench.text)
        assertTrue(listOf("$$", "\\sum").all { bench.look(it).figure == null })
        bench.page.setSelection(0)
        bench.idle()
        assertTrue(!bench.look("\\sum").isFolded)
    }

    @Test fun formulaInTableCells() {
        val bench = Bench("| 量 | 式子 |\n|---|---|\n| 甲 | \$x^2$ 平方 |\n\n| 很长很长很长很长很长很长的一格 | 很长很长很长很长很长很长的 \$\\frac{a}{b}$ 一格 | 很长很长很长的 |\n|---|---|---|\n| 1 | 2 | 3 |")
        assertEquals(listOf("\$x^2$"), bench.sums())
        // 放不下、自己折行的那一格里，公式跟着字走。
        val words = bench.look("| 很长").cells[1].words as Spanned
        assertEquals(1, words.getSpans(0, words.length, Sum::class.java).size)
        bench.shoot("式-表格")
    }

    @Test fun diagramArrivesLater() {
        val artist = PaperArtist()
        val bench = Bench("上\n\n```mermaid\ngraph TD\n```\n\n```mermaid\n坏\n```\n\n下", artist = artist)
        bench.pass(300)
        assertEquals(listOf("graph TD", "坏"), artist.drawn)
        assertIs<Figure.Sight.Diagram>(assertNotNull(bench.look("```").figure).sight)
        // 画不出来的照代码放着。
        assertTrue(bench.look("坏").run { figure == null && !isFolded })
        assertTrue(bench.page.layout.height > bench.px(160))
        // 只重摆那一块，别的照旧，光标不动。
        bench.focus(bench.text.indexOf("graph"))
        assertTrue(!bench.look("graph").isFolded)
        assertIs<Figure.Sight.Diagram>(assertNotNull(bench.page.editableText.row(bench.text.indexOf("```\n\n```"))?.look?.figure).sight)
        // 接着写，新的没画好之前底下还是上一张。
        artist.gate = CompletableDeferred()
        bench.page.setSelection(bench.text.indexOf(" TD") + 3)
        bench.type("等")
        assertIs<Figure.Sight.Diagram>(assertNotNull(bench.page.editableText.row(bench.text.indexOf("```\n\n```"))?.look?.figure).sight)
        artist.gate.complete(Unit)
        bench.pass(300)
        assertEquals("graph TD等", artist.drawn.last())
        assertTrue(bench.text.startsWith("上\n\n```mermaid\ngraph TD等\n```"))
    }

    @Test fun withoutWebPartDiagramsStayAsSource() {
        val bench = Bench("```mermaid\ngraph TD\n```")
        bench.pass(300)
        assertTrue(!bench.look("graph").isFolded)
    }

    /** 每一种都看一眼。 */
    @Test fun look() {
        val text = "# 单摆\n\n周期 \$T = 2\\pi\\sqrt{\\frac{l}{g}}$，和**摆角 \$\\theta$** 无关，==\$g \\approx 9.8$== 米每二次方秒。\n\n" +
            "$$\n\\hat{H}\\psi = i\\hbar\\frac{\\partial \\psi}{\\partial t} \\tag{1}\n$$\n\n- 求和 \$\\sum_{i=1}^{n} x_i$\n- \$\\begin{pmatrix} 1 & 0 \\\\ 0 & 1 \\end{pmatrix}$ 是单位阵\n\n" +
            "> \$\\text{水温} > 80$\n\n| 量 | 式子 |\n|---|:-:|\n| 速度 | \$v = \\frac{s}{t}$ |\n| 能量 | \$E = mc^2$ |\n\n```mermaid\ngraph TD\n  A --> B\n```\n\n尾"
        for ((skin, isDark) in listOf("native" to false, "native" to true) + Bench.skins.map { it.id }.filter { it != "native" }.map { it to false }) {
            val bench = Bench(text, skin, isDark, artist = PaperArtist())
            bench.pass(300)
            bench.shoot("式-$skin${if (isDark) "-夜" else ""}")
            if (skin != "native") continue
            bench.focus(bench.text.indexOf("\\psi"))
            bench.shoot("式-$skin${if (isDark) "-夜" else ""}-写")
            assertEquals(text, bench.text)
        }
    }

    @Test fun printsFormulasAndDiagrams() {
        val bench = Bench("上\n\n$$\n\\frac{a}{b}\n$$\n\n```mermaid\ngraph TD\n```\n\n下 \$x^2$")
        val whole = Bench("上\n\n$$\n\\frac{a}{b}\n$$\n\n```mermaid\ngraph TD\n```\n\n下 \$x^2$", artist = PaperArtist())
        fun sheet(bench: Bench): Bitmap {
            var sheets: PagePrinter.Sheets? = null
            CoroutineScope(Dispatchers.Main).launch { sheets = PagePrinter.lay(bench.editor, 595f, 842f) }
            repeat(20) { if (sheets == null) bench.pass(100) }
            return Bitmap.createBitmap(1190, 1684, Bitmap.Config.ARGB_8888).also { image -> Canvas(image).run { drawColor(Color.WHITE); scale(2f, 2f); sheets!!.draw(this, 0) } }
        }
        val image = sheet(whole)
        fun count(image: Bitmap, isInk: (Int) -> Boolean) = (0 until image.height step 2).sumOf { y -> (0 until image.width step 2).count { x -> isInk(image.getPixel(x, y)) } }
        // 图表是替身画的绿块，印在纸上；纸上用白天的那一张。
        assertTrue(count(image) { Color.green(it) > 100 && Color.red(it) < 40 } > 10_000)
        assertEquals(0, count(sheet(bench)) { Color.green(it) > 100 && Color.red(it) < 40 })
        shoot(image, "式-打印")
    }

    private fun shoot(image: Bitmap, name: String) {
        val folder = java.io.File(System.getProperty("shots.out") ?: return)
        java.io.File(folder, "$name.png").outputStream().use { image.compress(Bitmap.CompressFormat.PNG, 100, it) }
    }
}
