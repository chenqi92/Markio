package com.welape.markio.ink

import android.app.Activity
import android.os.Looper
import android.view.MotionEvent
import android.view.MotionEvent.PointerCoords
import android.view.MotionEvent.PointerProperties
import com.welape.markio.Bench
import com.welape.markio.OnScreen
import com.welape.markio.design.Look
import kotlin.test.assertContentEquals
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.Robolectric
import org.robolectric.RobolectricTestRunner
import org.robolectric.Shadows.shadowOf

@RunWith(RobolectricTestRunner::class)
class InkTest : OnScreen() {
    private val finger = MotionEvent.TOOL_TYPE_FINGER
    private val pen = MotionEvent.TOOL_TYPE_STYLUS

    /** 一块真的画布，和伸到上面的几根手指、一支笔。坐标是 dp。 */
    private class Table(val board: InkBoard = InkBoard()) {
        private val activity = Robolectric.buildActivity(Activity::class.java).setup().get()
        private val density = activity.resources.displayMetrics.density
        val canvas = InkCanvas(activity, board)
        private var now = 1000L
        private var began = 0L
        private val down = LinkedHashMap<Int, Pair<Int, PointerCoords>>()

        init {
            activity.setContentView(canvas)
            shadowOf(Looper.getMainLooper()).idle()
            canvas.use(Look(Bench.skins.first(), false), board.strokes, 0, 0)
        }

        fun land(id: Int, kind: Int, x: Float, y: Float, pressure: Float = 1f) {
            if (down.isEmpty()) began = now
            down[id] = kind to coords(x, y, pressure)
            send(if (down.size == 1) MotionEvent.ACTION_DOWN else MotionEvent.ACTION_POINTER_DOWN, id)
        }

        fun move(id: Int, x: Float, y: Float, pressure: Float = 1f) {
            now += 8
            down[id] = down.getValue(id).first to coords(x, y, pressure)
            send(MotionEvent.ACTION_MOVE, id)
        }

        fun lift(id: Int, flags: Int = 0) {
            now += 8
            send(if (down.size == 1) MotionEvent.ACTION_UP else MotionEvent.ACTION_POINTER_UP, id, flags)
            down.remove(id)
        }

        fun cancel() { send(MotionEvent.ACTION_CANCEL, down.keys.first()); down.clear() }

        fun line(id: Int, kind: Int, x: Float, y: Float, toX: Float, toY: Float) {
            land(id, kind, x, y, 0.3f)
            for (step in 1..20) move(id, x + (toX - x) * step / 20, y + (toY - y) * step / 20, 0.3f + step * 0.03f)
            lift(id)
        }

        private fun coords(x: Float, y: Float, pressure: Float) = PointerCoords().also { it.x = x * density; it.y = y * density; it.pressure = pressure; it.size = 1f }

        private fun send(action: Int, id: Int, flags: Int = 0) {
            val index = down.keys.indexOf(id)
            val event = MotionEvent.obtain(
                began, now, action or (index shl MotionEvent.ACTION_POINTER_INDEX_SHIFT), down.size,
                down.map { (id, one) -> PointerProperties().also { it.id = id; it.toolType = one.first } }.toTypedArray(),
                down.values.map { it.second }.toTypedArray(), 0, 0, 1f, 1f, 0, 0, 0, flags,
            )
            canvas.onTouchEvent(event)
            event.recycle()
        }
    }

    @Test fun penWritesWithPressure() {
        val table = Table()
        table.line(0, pen, 40f, 100f, 240f, 130f)
        val stroke = table.board.strokes.single()
        assertEquals(40f, stroke.points.first().x, 0.5f)
        assertEquals(240f, stroke.points.last().x, 0.5f)
        assertTrue(stroke.points.last().width > stroke.points.first().width + 0.8f, "用力的地方要粗一点")
        assertTrue(table.board.canUndo)
    }

    @Test fun palmNeverDrawsOncePenIsSeen() {
        val table = Table()
        // 手掌先碰到，笔再落下。
        table.land(0, finger, 200f, 500f)
        table.move(0, 204f, 505f)
        table.line(1, pen, 40f, 100f, 240f, 130f)
        table.lift(0)
        assertEquals(1, table.board.strokes.size)
        table.line(0, finger, 40f, 300f, 240f, 330f)
        assertEquals(1, table.board.strokes.size)
        assertFalse(table.board.usesFinger)
        // 自己又打开，就听用户的。
        table.board.usesFinger = true
        table.line(1, pen, 40f, 200f, 240f, 230f)
        table.line(0, finger, 40f, 300f, 240f, 330f)
        assertEquals(3, table.board.strokes.size)
    }

    @Test fun fingerWritesUntilSecondFingerLands() {
        val table = Table()
        table.line(0, finger, 40f, 100f, 240f, 130f)
        assertEquals(1, table.board.strokes.size)
        // 两根几乎同时落下是翻页。
        table.land(0, finger, 100f, 400f)
        table.land(1, finger, 200f, 400f)
        repeat(10) { table.move(0, 100f, 390f - it * 10); table.move(1, 200f, 390f - it * 10) }
        table.lift(1); table.lift(0)
        assertEquals(1, table.board.strokes.size)
        // 写了半天才碰到第二根，写的不能丢。
        table.land(0, finger, 40f, 300f)
        repeat(30) { table.move(0, 40f + it * 6, 300f) }
        table.land(1, finger, 300f, 600f)
        table.move(0, 230f, 300f)
        table.lift(1); table.lift(0)
        assertEquals(2, table.board.strokes.size)
    }

    @Test fun systemPalmAndCancelDropFingersButKeepPen() {
        val table = Table()
        table.land(0, finger, 40f, 100f); table.move(0, 140f, 100f)
        table.lift(0, MotionEvent.FLAG_CANCELED)
        assertEquals(0, table.board.strokes.size)
        table.land(0, pen, 40f, 100f); table.move(0, 140f, 100f)
        table.cancel()
        assertEquals(1, table.board.strokes.size)
    }

    @Test fun eraserCutsThroughFastStrokeAndIsOneStep() {
        val table = Table()
        table.land(0, pen, 40f, 100f, 0.5f); table.move(0, 300f, 100f, 0.5f); table.lift(0)
        table.line(0, pen, 40f, 300f, 300f, 300f)
        table.board.tool = InkBoard.Tool.Eraser
        // 一下从上面划到下面，两笔都断开。
        table.line(0, pen, 170f, 40f, 170f, 380f)
        val pieces = table.board.strokes
        assertEquals(4, pieces.size)
        assertTrue(pieces.all { stroke -> stroke.points.none { it.x in 165f..175f } })
        table.board.undo()
        assertEquals(2, table.board.strokes.size)
        table.board.redo()
        assertEquals(4, table.board.strokes.size)
        // 什么都没擦到，不算一步。
        table.line(0, pen, 20f, 600f, 300f, 600f)
        table.board.undo()
        assertEquals(2, table.board.strokes.size)
    }

    @Test fun eraserEndOfPenErases() {
        val table = Table()
        table.line(0, pen, 40f, 100f, 300f, 100f)
        table.line(0, MotionEvent.TOOL_TYPE_ERASER, 170f, 60f, 170f, 140f)
        assertEquals(2, table.board.strokes.size)
    }

    @Test fun fileComesBackTheSame() {
        val table = Table()
        table.line(0, pen, 40f, 100f, 240f, 130f)
        table.board.tool = InkBoard.Tool.Marker
        table.line(0, pen, 40f, 120f, 240f, 120f)
        val back = assertNotNull(InkFile.parse(table.board.file().svg()))
        assertEquals(listOf(InkFile.Pen.Ink, InkFile.Pen.Marker), back.strokes.map { it.pen })
        assertEquals(table.board.width, back.width, 0.01f)
        assertTrue(back.height in 130f..170f)
        for ((a, b) in table.board.strokes.zip(back.strokes)) assertContentEquals(a.points.map { (it.x * 100).toInt() }, b.points.map { (it.x * 100 + 0.001f).toInt() })
    }

    /** 比屏幕宽的纸缩到放得下，写上去的坐标还是纸上的。 */
    @Test fun widePaperFits() {
        val board = InkBoard().apply { load(InkFile(780f, 600f)) }
        val table = Table(board)
        table.line(0, pen, 100f, 100f, 200f, 100f)
        assertEquals(200f, board.strokes.single().points.first().x, 1f)
    }

    // region 存

    private fun save(bench: Bench, sheet: InkSheet): Boolean? {
        var result: Boolean? = null
        CoroutineScope(Dispatchers.Main).launch { result = sheet.save() }
        bench.pass(300)
        return result
    }

    private fun stroke(y: Float) = InkFile.Stroke(InkFile.Pen.Ink, List(10) { InkFile.Point(10f * it, y, it / 100f, 3f) })

    @Test fun newSheetIsWrittenOnceThenOverwritten() {
        val bench = Bench("前面")
        bench.focus()
        val sheet = InkSheet(bench.editor, null)
        assertEquals(true, save(bench, sheet))
        assertTrue(bench.library.bytes.isEmpty(), "空白的不留文件")
        sheet.board.width = 390f
        sheet.board.add(stroke(10f))
        // 切出去存了一次，回来接着写，再关掉。
        assertEquals(true, save(bench, sheet))
        sheet.board.add(stroke(40f))
        assertEquals(true, save(bench, sheet))
        val (path, svg) = bench.library.bytes.entries.single()
        assertEquals(2, InkFile.parse(svg)!!.strokes.size)
        assertEquals(1, Regex("!\\[").findAll(bench.text).count())
        assertTrue(path.startsWith("运维/手写/"), path)
    }

    @Test fun unreadableSheetIsNeverOverwritten() {
        val bench = Bench("前面")
        bench.library.bytes["运维/手写/别处的.svg"] = "<svg/>".toByteArray()
        val sheet = InkSheet(bench.editor, "运维/手写/别处的.svg")
        var isLoaded: Boolean? = null
        CoroutineScope(Dispatchers.Main).launch { isLoaded = sheet.load() }
        bench.pass(300)
        assertEquals(false, isLoaded)
        assertNotNull(bench.model.trouble)
        sheet.board.add(stroke(10f))
        save(bench, sheet)
        assertEquals("<svg/>", String(bench.library.bytes.getValue("运维/手写/别处的.svg")))
        assertNull(InkFile.parse("<svg/>".toByteArray()))
    }

    // endregion
}
