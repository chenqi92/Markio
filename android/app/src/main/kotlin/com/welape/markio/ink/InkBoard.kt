package com.welape.markio.ink

import androidx.compose.runtime.Stable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import com.welape.markio.design.Glyph
import com.welape.markio.ink.InkFile.Pen
import com.welape.markio.ink.InkFile.Point
import com.welape.markio.ink.InkFile.Stroke
import kotlin.math.ceil
import kotlin.math.hypot
import kotlin.math.max

/** 画板上有什么、拿着哪支笔。坐标是纸上的，和屏幕多大没有关系。 */
@Stable
class InkBoard {
    enum class Tool(val pen: Pen?, val glyph: Glyph, val title: String) {
        Ink(Pen.Ink, Glyph.InkPen, "墨笔"), Marker(Pen.Marker, Glyph.Marker, "荧光笔"), Red(Pen.Red, Glyph.Pen, "朱笔"), Eraser(null, Glyph.Eraser, "橡皮")
    }

    var tool by mutableStateOf(Tool.Ink)

    /** 手指也能写。 */
    var usesFinger by mutableStateOf(true)
    var strokes by mutableStateOf(emptyList<Stroke>()); private set
    private var past by mutableStateOf(emptyList<List<Stroke>>())
    private var future by mutableStateOf(emptyList<List<Stroke>>())
    val canUndo get() = past.isNotEmpty()
    val canRedo get() = future.isNotEmpty()

    /** 纸有多宽。新的一张等画布量好了才知道。 */
    var width by mutableStateOf(0f)

    /** 认出来的字，苹果端存的，原样带着。画过就不准了。 */
    private var text: String? = null
    private var isKnown = false

    fun load(file: InkFile) {
        width = file.width
        strokes = file.strokes
        text = file.text
        past = emptyList()
        future = emptyList()
    }

    /** 用过一次笔，手指就改成翻页，手掌搁在屏幕上才不会画出东西来。想用手指还可以再打开。 */
    fun sawPen() {
        if (!isKnown) usesFinger = false
        isKnown = true
    }

    fun add(stroke: Stroke) {
        if (stroke.points.isEmpty()) return
        remember()
        strokes = strokes + stroke
    }

    fun undo() {
        val old = past.lastOrNull() ?: return
        future = future + listOf(strokes)
        past = past.dropLast(1)
        strokes = old
    }

    fun redo() {
        val next = future.lastOrNull() ?: return
        past = past + listOf(strokes)
        future = future.dropLast(1)
        strokes = next
    }

    private fun remember() {
        past = past + listOf(strokes)
        future = emptyList()
    }

    // region 橡皮

    /** 这一下擦之前是什么样子。擦一下算一步，不管擦到几笔。 */
    private var whole: List<Stroke>? = null

    fun startErasing() { whole = strokes }

    fun stopErasing() {
        val old = whole ?: return
        whole = null
        if (old === strokes) return
        past = past + listOf(old)
        future = emptyList()
    }

    /** 擦掉碰到的那一截，剩下的还在。 */
    fun erase(x: Float, y: Float, radius: Float) {
        var isHit = false
        val left = strokes.flatMap { stroke ->
            val pieces = cut(stroke, x, y, radius) ?: return@flatMap listOf(stroke)
            isHit = true
            pieces
        }
        if (isHit) strokes = left
    }

    /** 没碰到就返回空的。 */
    private fun cut(stroke: Stroke, x: Float, y: Float, radius: Float): List<Stroke>? {
        fun isHit(point: Point) = hypot(point.x - x, point.y - y) < radius + max(0.3f, minOf(point.width, point.height) / 2)
        val near = radius + 24
        if (stroke.points.none { hypot(it.x - x, it.y - y) < near + it.width }) {
            // 写得快，两点隔得远，从中间擦过去也算。
            if (stroke.points.zipWithNext().none { (a, b) -> distance(x, y, a, b) < near }) return null
        }
        val dense = dense(stroke.points)
        if (dense.none(::isHit)) return null
        val pieces = ArrayList<Stroke>()
        var run = ArrayList<Point>()
        fun close() {
            if (run.size > 1) pieces += Stroke(stroke.pen, run)
            run = ArrayList()
        }
        for (point in dense) if (isHit(point)) close() else run += point
        close()
        return pieces
    }

    // endregion

    /** 四周裁掉空白，宽窄照纸来，再打开时还在原来的位置。 */
    fun file(): InkFile {
        val points = strokes.flatMap { it.points }
        val right = points.maxOfOrNull { it.x + it.width / 2 } ?: 0f
        val bottom = points.maxOfOrNull { it.y + it.width / 2 } ?: 24f
        return InkFile(max(width, right + 8), bottom + 16, strokes, text.takeIf { past.isEmpty() })
    }

    private companion object {
        fun distance(x: Float, y: Float, a: Point, b: Point): Float {
            val (dx, dy) = b.x - a.x to b.y - a.y
            val length = dx * dx + dy * dy
            val along = if (length == 0f) 0f else (((x - a.x) * dx + (y - a.y) * dy) / length).coerceIn(0f, 1f)
            return hypot(a.x + dx * along - x, a.y + dy * along - y)
        }

        /** 隔得远的两点之间补上几点，擦出来的断口才整齐。 */
        fun dense(points: List<Point>): List<Point> {
            val out = ArrayList<Point>(points.size)
            for ((at, point) in points.withIndex()) {
                val last = points.getOrNull(at - 1)
                val count = if (last == null) 1 else ceil(hypot(point.x - last.x, point.y - last.y) / 2f).toInt().coerceAtLeast(1)
                for (step in 1 until count) out += mix(last!!, point, step / count.toFloat())
                out += point
            }
            return out
        }

        fun mix(a: Point, b: Point, t: Float): Point {
            fun at(from: Float, to: Float) = from + (to - from) * t
            return Point(
                at(a.x, b.x), at(a.y, b.y), at(a.time, b.time), at(a.width, b.width), at(a.height, b.height),
                at(a.opacity, b.opacity), at(a.force, b.force), a.azimuth, a.altitude,
            )
        }
    }
}
