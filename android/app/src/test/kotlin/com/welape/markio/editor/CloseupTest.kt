package com.welape.markio.editor

import android.graphics.Bitmap
import android.graphics.Canvas
import android.graphics.Color
import android.graphics.Paint
import android.graphics.RectF
import android.os.Looper
import android.os.SystemClock
import android.view.InputDevice
import android.view.MotionEvent
import com.welape.markio.OnScreen
import com.welape.markio.Stagehand
import com.welape.markio.drawing.PaperArtist
import com.welape.markio.library.Place
import com.welape.markio.text.Span
import java.io.ByteArrayOutputStream
import java.time.Duration
import kotlin.math.abs
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertTrue
import kotlinx.coroutines.runBlocking
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.Shadows.shadowOf
import org.robolectric.annotation.Config
import org.robolectric.annotation.GraphicsMode

/** 图、图表、缩小了的公式点开放大看，收起来还在原来的地方；要改原文也找得到路。 */
@RunWith(RobolectricTestRunner::class)
@GraphicsMode(GraphicsMode.Mode.NATIVE)
@Config(qualifiers = "w390dp-h844dp-xhdpi")
class CloseupTest : OnScreen() {
    private val wide = "$$\n" + (1..30).joinToString(" + ") { "x_{$it}^{2}" } + "\n$$"
    private val text = "# 茶\n\n开头一段。\n\n```mermaid\ngraph LR\n  A --> B\n```\n\n中间一段。\n\n![一把壶](壶.png)\n\n$wide\n\n$$\na+b\n$$\n\n" + (1..60).joinToString("\n\n") { "第 $it 段。" }

    private fun png(width: Int, height: Int): ByteArray {
        val image = Bitmap.createBitmap(width, height, Bitmap.Config.ARGB_8888).also { Canvas(it).run { drawColor(Color.rgb(30, 90, 160)); drawCircle(width / 2f, height / 2f, height / 4f, Paint().apply { color = Color.WHITE }) } }
        return ByteArrayOutputStream().also { image.compress(Bitmap.CompressFormat.PNG, 100, it) }.toByteArray()
    }

    // 特别宽的图表，网页一张最多画四千像素宽，摊下来一 dp 只有一个多。
    private val artist = PaperArtist(1600, 300, fine = 1)
    private fun stage(isDark: Boolean = false, isLocked: Boolean = false, words: String = text): Stagehand {
        val stage = Stagehand(isDark = isDark, artist = artist)
        stage.library.bytes["壶.png"] = png(1200, 900)
        if (isLocked) stage.library.places[0] = Place(stage.library.place.id, "随手记", Place.Origin.Own, isReadOnly = true)
        stage.model.show(stage.put("茶.md", words).id)
        stage.wait("图都画好") { stage.page.editor.surface != null && artist.drawn.isNotEmpty() }
        stage.pass(800)
        return stage
    }

    /** 这一行上画着的那一块正中，窗口里的哪里。 */
    private fun Stagehand.middle(words: String, dy: Float = 0.5f): Pair<Float, Float> {
        val page = page
        val at = page.text.indexOf(words)
        val line = page.layout.getLineForOffset(at)
        val spot = IntArray(2).also(page::getLocationInWindow)
        return spot[0] + page.width / 2f to spot[1] + page.totalPaddingTop + page.layout.getLineTop(line) + (page.layout.getLineBottom(line) - page.layout.getLineTop(line)) * dy
    }

    private fun Stagehand.touch(at: Pair<Float, Float>, hold: Long = 0) {
        val down = SystemClock.uptimeMillis()
        fun send(action: Int) = activity.window.decorView.dispatchTouchEvent(MotionEvent.obtain(down, SystemClock.uptimeMillis(), action, at.first, at.second, 0))
        send(MotionEvent.ACTION_DOWN); if (hold > 0) pass(hold); send(MotionEvent.ACTION_UP)
        pass(500)
    }

    private fun Stagehand.twice(at: Pair<Float, Float>) {
        // 两下隔多久，界面照的是墙上的钟。这里不真的睡，机器忙的时候也还算点了两下。
        fun tick(millis: Long) = shadowOf(Looper.getMainLooper()).idleFor(Duration.ofMillis(millis))
        repeat(2) {
            val down = SystemClock.uptimeMillis()
            for (action in listOf(MotionEvent.ACTION_DOWN, MotionEvent.ACTION_UP)) { activity.window.decorView.dispatchTouchEvent(MotionEvent.obtain(down, SystemClock.uptimeMillis(), action, at.first, at.second, 0)); tick(24) }
            tick(60)
        }
        pass(900)
    }

    /** 两根手指以 [at] 为中心，从相距 [from] 分到相距 [to]。 */
    private fun Stagehand.pinch(at: Pair<Float, Float>, from: Float, to: Float) {
        val down = SystemClock.uptimeMillis()
        fun send(action: Int, gap: Float, count: Int = 2) {
            val who = Array(count) { MotionEvent.PointerProperties().apply { id = it; toolType = MotionEvent.TOOL_TYPE_FINGER } }
            val where = Array(count) { MotionEvent.PointerCoords().apply { x = at.first + if (it == 0) -gap / 2 else gap / 2; y = at.second; pressure = 1f; size = 1f } }
            activity.window.decorView.dispatchTouchEvent(MotionEvent.obtain(down, SystemClock.uptimeMillis(), action, count, who, where, 0, 0, 1f, 1f, 0, 0, InputDevice.SOURCE_TOUCHSCREEN, 0)); pass(16)
        }
        val second = 1 shl MotionEvent.ACTION_POINTER_INDEX_SHIFT
        send(MotionEvent.ACTION_DOWN, from, 1); send(MotionEvent.ACTION_POINTER_DOWN or second, from)
        for (step in 1..6) send(MotionEvent.ACTION_MOVE, from + (to - from) * step / 6)
        send(MotionEvent.ACTION_POINTER_UP or second, to); send(MotionEvent.ACTION_UP, to, 1)
        pass(600)
    }

    /** 窗口正中那一片（让开上面的钮）里，不是纸的颜色的有多少点。 */
    private fun Stagehand.ink(): Int {
        val image = look()
        val paper = image.getPixel(4, image.height - 4)
        return (200 until image.height step 2).sumOf { y -> (0 until image.width).count { x -> image.getPixel(x, y).let { abs(Color.red(it) - Color.red(paper)) + abs(Color.blue(it) - Color.blue(paper)) > 100 } } }
    }

    private val Stagehand.isOpen get() = canTap("关上")
    private val Stagehand.scroll get() = (page.parent as PageScroller).scrollY

    @Test fun diagramOpensLargeAndComesBackToTheSamePlace() {
        val stage = stage()
        (stage.page.parent as PageScroller).scrollTo(0, 120); stage.pass(100)
        stage.shoot("图-手机-正文")
        stage.touch(stage.middle("```mermaid"))
        assertTrue(stage.isOpen, "${stage.said()}")
        assertTrue(stage.isShowing("图表"), "读屏念得出是什么：${stage.said()}")
        stage.shoot("图-手机-图表")
        assertTrue(artist.pieces.isEmpty(), "整张看得见的时候用不着重画")
        // 点两下放大，露着的那一块照屏幕重画。
        stage.twice(390f to 844f)
        stage.wait("重画") { artist.pieces.isNotEmpty() }; stage.pass(300)
        val (part, scale) = artist.pieces.last()
        assertTrue(scale >= 2f * 0.99f, "至少和原样一样大：$scale")
        assertTrue(part.left >= 0 && part.right <= 1600 && part.width() * scale <= 780 + 2, "只画露着的：$part")
        assertTrue(part.contains(800f, 150f), "点的是正中：$part")
        stage.shoot("图-手机-图表放大")
        // 两指接着放大，手指底下那一点不动。
        val middle = part.centerX()
        stage.pinch(390f to 844f, 200f, 600f)
        val (closer, finer) = artist.pieces.last()
        assertEquals(scale * 3, finer, 0.2f)
        assertEquals(middle, closer.centerX(), 2f)
        stage.pinch(390f to 844f, 100f, 780f); stage.pinch(390f to 844f, 100f, 780f)
        assertEquals(8f, artist.pieces.last().second, 0.01f, "放到四倍为止")
        stage.back()
        assertFalse(stage.isOpen)
        assertEquals(120, stage.scroll)
        assertEquals(text, stage.page.text.toString())
        assertFalse(stage.page.isFocused, "看一眼不算要写")
    }

    @Test fun closeButtonAndPictureName() {
        val stage = stage()
        stage.touch(stage.middle("![一把壶]", 0.3f))
        assertTrue(stage.isShowing("图片 一把壶"), "${stage.said()}")
        stage.shoot("图-手机-图片")
        stage.tap("关上")
        assertFalse(stage.isOpen)
        assertEquals("茶", stage.model.find(stage.model.doc!!)?.name)
    }

    @Test fun shrunkFormulaOpensLargeAndSmallOneIsForWriting() {
        val stage = stage()
        stage.page.show(Span.at(text.indexOf("a+b")), isTop = false); stage.pass(600)
        stage.touch(stage.middle(wide, 0.5f))
        assertTrue(stage.isShowing("公式"), "${stage.said()}")
        stage.shoot("图-手机-公式")
        val small = stage.ink()
        stage.twice(390f to 844f); stage.shoot("图-手机-公式放大")
        assertTrue(small > 100 && stage.ink() > small * 2, "字真的大了：$small ${stage.ink()}")
        stage.tap("关上")
        val place = text.indexOf("$$\na+b")
        val line = stage.page.layout.getLineForOffset(place)
        val spot = IntArray(2).also(stage.page::getLocationInWindow)
        stage.touch(spot[0] + stage.page.width / 2f to spot[1] + stage.page.totalPaddingTop + (stage.page.layout.getLineTop(line) + stage.page.layout.getLineBottom(line)) / 2f)
        assertFalse(stage.isOpen, "没缩小过的公式，点一下还是去改它")
        assertTrue(stage.page.isFocused)
    }

    @Test fun sourceIsOneTapAwayOrALongPress() {
        val stage = stage()
        stage.touch(stage.middle("```mermaid"))
        stage.tap("改原文")
        assertFalse(stage.isOpen)
        assertTrue(stage.page.isFocused)
        assertEquals(text.indexOf("graph LR"), stage.page.selectionStart)
        val open = stage.page.editableText.row(text.indexOf("graph LR"))!!.look
        assertFalse(open.isFolded, "原文露出来了")
        assertEquals(listOf("图表", null), listOf("  A -->", "中间").map { stage.page.editor.exhibit(text.indexOf(it))?.label }, "菜单里的“放大看”照光标在哪里")
        // 光标在里面了，再点是在写它。
        stage.touch(stage.middle("  A --> B"))
        assertFalse(stage.isOpen)
        assertTrue(stage.page.selectionStart in text.indexOf("graph LR")..text.indexOf("中间"))
        // 在写别处的时候点图，照样放大；按住就是要改它。
        stage.page.setSelection(text.indexOf("中间")); stage.pass(300)
        stage.touch(stage.middle("![一把壶]", 0.3f))
        assertTrue(stage.isOpen)
        assertFalse(stage.page.isFocused, "看的时候，外接键盘打的字不进正文")
        stage.tap("关上")
        assertTrue(stage.page.isFocused, "接着写")
        assertEquals(text.indexOf("中间"), stage.page.selectionStart)
        stage.touch(stage.middle("![一把壶]", 0.3f), hold = 700)
        assertFalse(stage.isOpen)
        assertEquals(text.indexOf("![一把壶]"), stage.page.selectionStart)
        assertEquals(text, stage.page.text.toString())
    }

    @Test fun lockedNoteCanOnlyLook() {
        val stage = stage(isLocked = true)
        stage.touch(stage.middle("```mermaid"))
        assertTrue(stage.isOpen)
        assertFalse(stage.isShowing("改原文"))
    }

    /** 拖出去的图不会找不着，放大缩小都有个头。 */
    @Test fun panningStaysOnThePicture() {
        val stage = stage()
        stage.touch(stage.middle("```mermaid"))
        stage.twice(390f to 844f)
        stage.wait("重画") { artist.pieces.isNotEmpty() }
        repeat(6) { stage.drag(700f to 900f, 60f to 900f) }
        stage.pass(600)
        val last = artist.pieces.last().first
        assertTrue(abs(last.right - 1600) < 1, "拖到头还看得见右边：$last")
        stage.drag(300f to 500f, 320f to 1500f); stage.pass(500)
        assertEquals(last.top, artist.pieces.last().first.top, 1f)
        stage.twice(390f to 844f)
        val count = artist.pieces.size
        stage.pass(500)
        assertEquals(count, artist.pieces.size, "回到整张，不再重画")
    }

    /** 特别长的截图平常缩着解开，放大以后那一块照原来的像素画。 */
    @Test fun longScreenshotIsReadableWhenLarge() {
        val tall = Bitmap.createBitmap(400, 9600, Bitmap.Config.ARGB_8888).also { image -> val canvas = Canvas(image); canvas.drawColor(Color.rgb(0, 60, 200)); for (y in 0 until 9600 step 2) canvas.drawRect(100f, y.toFloat(), 400f, y + 1f, Paint().apply { color = Color.rgb(255, 60, 200) }) }
        val stage = Stagehand(artist = artist)
        stage.library.bytes["长图.png"] = ByteArrayOutputStream().also { tall.compress(Bitmap.CompressFormat.PNG, 100, it) }.toByteArray()
        stage.model.show(stage.put("长.md", "上\n\n![](长图.png)\n\n下").id); stage.pass(1_000)
        val page = stage.page
        val look = page.editableText.row(page.text.indexOf("![]"))!!.look
        val spot = IntArray(2).also(page::getLocationInWindow)
        val line = page.layout.getLineForOffset(page.text.indexOf("![]"))
        stage.touch(spot[0] + page.totalPaddingLeft + look.picture!!.width / 2 to spot[1] + page.totalPaddingTop + page.layout.getLineTop(line) + 60f)
        assertTrue(stage.isShowing("图片"), "${stage.said()}")
        stage.shoot("图-手机-长图")
        assertTrue(stage.ink() > 10_000, "整张看得见")
        // 原图上隔一行一条线。缩着解开的只剩一种颜色，照原样画的，两种都在。
        fun isFine() = stage.look().let { image -> (700..900).map { Color.red(image.getPixel(390, it)) } }.let { column -> column.count { it < 100 } > 40 && column.count { it > 155 } > 40 }
        assertFalse(isFine())
        stage.twice(390f to 844f)
        stage.pinch(390f to 844f, 200f, 500f)
        stage.wait("看得清每一行") { isFine() }
        stage.shoot("图-手机-长图放大")
    }

    /** 手机竖着拍的，像素是躺着的：只解一块的时候，也要是摆正以后的那一块。 */
    @Test fun pieceOfATurnedPhotoIsTheRightWayUp() {
        val inks = listOf(Color.RED, Color.GREEN, Color.BLUE, Color.YELLOW)
        val flat = Bitmap.createBitmap(320, 200, Bitmap.Config.ARGB_8888).also { image -> inks.forEachIndexed { at, ink -> Canvas(image).drawRect(at % 2 * 160f, at / 2 * 100f, at % 2 * 160f + 160, at / 2 * 100f + 100, Paint().apply { color = ink }) } }
        val jpeg = ByteArrayOutputStream().also { flat.compress(Bitmap.CompressFormat.JPEG, 95, it) }.toByteArray()
        fun near(one: Int, other: Int) = abs(Color.red(one) - Color.red(other)) + abs(Color.green(one) - Color.green(other)) + abs(Color.blue(one) - Color.blue(other)) < 60
        for (turn in 1..8) {
            val note = "Exif\u0000\u0000MM\u0000*\u0000\u0000\u0000\b\u0000\u0001\u0001\u0012\u0000\u0003\u0000\u0000\u0000\u0001\u0000".toByteArray(Charsets.ISO_8859_1) + byteArrayOf(turn.toByte(), 0, 0, 0, 0, 0, 0)
            val size = note.size + 2
            val bytes = jpeg.copyOfRange(0, 2) + byteArrayOf(0xFF.toByte(), 0xE1.toByte(), (size shr 8).toByte(), size.toByte()) + note + jpeg.copyOfRange(2, jpeg.size)
            val whole = (runBlocking { Pictures.read("一.jpg", bytes) } as Pictures.Sight.Photo).image
            assertEquals(if (turn < 5) 320 to 200 else 200 to 320, whole.width to whole.height)
            for (at in 0 until 4) {
                val (left, top) = whole.width / 2f * (at % 2) + 20 to whole.height / 2f * (at / 2) + 20
                val (piece, area) = runBlocking { Pictures.piece(bytes, RectF(left, top, left + 40, top + 30), 1f) }!!
                assertEquals(RectF(left, top, left + 40, top + 30), area)
                assertEquals(40 to 30, piece.width to piece.height)
                assertTrue(near(whole.getPixel(left.toInt() + 20, top.toInt() + 15), piece.getPixel(20, 15)), "$turn $at")
            }
        }
    }

    @Test @Config(qualifiers = "w1280dp-h800dp-land-hdpi") fun tabletByDayAndNight() {
        for (isDark in listOf(false, true)) {
            val stage = stage(isDark)
            stage.touch(stage.middle("```mermaid"))
            assertTrue(stage.isOpen)
            stage.shoot("图-平板-图表${if (isDark) "-夜" else ""}")
            stage.back()
            stage.touch(stage.middle("![一把壶]", 0.3f)); stage.shoot("图-平板-图片${if (isDark) "-夜" else ""}")
            stage.tap("关上"); assertFalse(stage.isOpen)
            closeWindows()
        }
    }

    @Test fun phoneByNight() {
        val stage = stage(isDark = true)
        stage.touch(stage.middle("```mermaid")); stage.shoot("图-手机-图表-夜"); stage.back()
        stage.page.show(Span.at(text.indexOf("a+b")), isTop = false); stage.pass(600)
        stage.touch(stage.middle(wide, 0.5f)); stage.shoot("图-手机-公式-夜")
    }
}
