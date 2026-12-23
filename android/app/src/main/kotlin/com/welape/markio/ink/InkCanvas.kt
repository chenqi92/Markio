package com.welape.markio.ink

import android.annotation.SuppressLint
import android.content.Context
import android.graphics.Canvas
import android.graphics.Paint
import android.graphics.Path
import android.graphics.Rect
import android.graphics.RectF
import android.os.Build
import android.view.MotionEvent
import android.view.VelocityTracker
import android.view.View
import android.widget.FrameLayout
import android.widget.OverScroller
import com.welape.markio.design.Look
import com.welape.markio.design.Use
import java.util.IdentityHashMap
import kotlin.math.PI
import kotlin.math.ceil
import kotlin.math.hypot
import kotlin.math.max
import kotlin.math.min

/** 写字的画布。笔落下就写；手指要么写要么翻，看 `board.usesFinger`，两根手指一定是翻。 */
@SuppressLint("ViewConstructor")
class InkCanvas(context: Context, private val board: InkBoard) : FrameLayout(context) {
    private class Shape(val pen: InkFile.Pen, val path: Path) {
        val bounds = RectF().also { path.computeBounds(it, true) }
    }

    private inner class Layer(val paint: (Canvas) -> Unit) : View(context) {
        override fun onDraw(canvas: Canvas) {
            canvas.translate(0f, -offset)
            canvas.scale(scale, scale)
            paint(canvas)
        }
    }

    // 写好的和正写着的分两层：写一笔的时候，前面几百笔不用重画。
    private val dry = Layer(::drawDry)
    private val wet = Layer(::drawWet)
    private var look: Look? = null
    private var strokes = emptyList<InkFile.Stroke>()
    private var shapes = IdentityHashMap<InkFile.Stroke, Shape>()
    private val ink = Paint(Paint.ANTI_ALIAS_FLAG)

    /** 上面的栏、下面的笔各盖住多少。 */
    private var covered = 0 to 0

    /** 纸往上翻了多少像素。 */
    private var offset = 0f
    private val density get() = resources.displayMetrics.density

    /** 纸上的一份是几个像素。比屏幕宽的纸缩到放得下。 */
    private val scale get() = if (board.width > 0 && width > 0) min(density, width / board.width) else density

    init {
        addView(dry)
        addView(wet)
    }

    fun use(look: Look, strokes: List<InkFile.Stroke>, top: Int, bottom: Int) {
        if (covered != top to bottom) {
            // 一打开纸顶在栏的下面。
            if (offset == -covered.first.toFloat()) offset = -top.toFloat()
            covered = top to bottom
        }
        if (look === this.look && strokes === this.strokes) return
        this.look = look
        this.strokes = strokes
        val old = shapes
        shapes = IdentityHashMap()
        for (stroke in strokes) shapes[stroke] = old[stroke] ?: Shape(stroke.pen, InkOutline.of(stroke.points).path)
        redraw()
    }

    override fun onSizeChanged(width: Int, height: Int, oldWidth: Int, oldHeight: Int) {
        super.onSizeChanged(width, height, oldWidth, oldHeight)
        if (board.width == 0f) board.width = width / density
        // 贴着屏幕边写字的时候，别当成返回手势。
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) systemGestureExclusionRects = listOf(Rect(0, 0, width, height))
    }

    // region 画

    private fun redraw() {
        dry.invalidate()
        wet.invalidate()
    }

    private fun drawDry(canvas: Canvas) {
        val (from, to) = offset / scale to (offset + height) / scale
        // 荧光笔压在字下面，先画。
        for (isMarker in booleanArrayOf(true, false)) for (stroke in strokes) {
            val shape = shapes[stroke] ?: continue
            if ((shape.pen == InkFile.Pen.Marker) != isMarker || shape.bounds.bottom < from || shape.bounds.top > to) continue
            canvas.drawPath(shape.path, tint(shape.pen) ?: return)
        }
    }

    private fun drawWet(canvas: Canvas) {
        pencil?.let { canvas.drawPath(InkOutline.of(it.points).path, tint(it.pen) ?: return) }
        val rubber = rubber ?: return
        val look = look ?: return
        ink.color = look.argb(Use.Ink3)
        ink.style = Paint.Style.STROKE
        ink.strokeWidth = density / scale
        canvas.drawCircle(rubber.first, rubber.second, rubberSize, ink)
        ink.style = Paint.Style.FILL
    }

    private fun tint(pen: InkFile.Pen) = look?.let { ink.apply { color = InkDrawing.color(pen, it) } }

    // endregion

    // region 写

    /** 正写着的那根手指或笔，没有就是 -1。 */
    private var pointer = -1
    private var isPen = false
    private var pencil: Pencil? = null
    private var rubber: Pair<Float, Float>? = null
    private val rubberSize get() = 11 * density / scale

    @SuppressLint("ClickableViewAccessibility")
    override fun onTouchEvent(event: MotionEvent): Boolean {
        val at = event.actionIndex
        when (event.actionMasked) {
            MotionEvent.ACTION_DOWN, MotionEvent.ACTION_POINTER_DOWN -> land(event, at)
            MotionEvent.ACTION_MOVE -> if (pointer < 0) pan(event) else event.findPointerIndex(pointer).takeIf { it >= 0 }?.let { follow(event, it) }
            MotionEvent.ACTION_UP, MotionEvent.ACTION_POINTER_UP -> {
                // 系统认出那是手掌，就当没写过。
                val isPalm = Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU && event.flags and MotionEvent.FLAG_CANCELED != 0
                if (event.getPointerId(at) == pointer) finish(isKept = isPen || !isPalm) else if (pointer < 0) stopPan(event, at)
            }
            MotionEvent.ACTION_CANCEL -> {
                finish(isKept = isPen)
                hold = null
            }
        }
        return true
    }

    private fun land(event: MotionEvent, at: Int) {
        val kind = event.getToolType(at)
        when {
            kind == MotionEvent.TOOL_TYPE_STYLUS || kind == MotionEvent.TOOL_TYPE_ERASER -> {
                board.sawPen()
                // 笔来之前画的那一点是手掌。
                if (pointer >= 0 && !isPen) finish(isKept = false)
                hold = null
                if (pointer < 0) begin(event, at, true)
            }
            // 已经写了一会儿，另一根手指只是碰到了；刚落下就来第二根，是要翻。
            pointer >= 0 -> if (!isPen && event.eventTime - event.downTime < 150) {
                finish(isKept = false)
                startPan(event)
            }
            board.usesFinger && event.pointerCount == 1 || kind == MotionEvent.TOOL_TYPE_MOUSE -> begin(event, at, false)
            else -> startPan(event)
        }
    }

    private fun begin(event: MotionEvent, at: Int, isPen: Boolean) {
        scroller.forceFinished(true)
        pointer = event.getPointerId(at)
        this.isPen = isPen
        // 不等下一次刷新，笔到哪里墨就到哪里。
        requestUnbufferedDispatch(event)
        val pen = board.tool.pen
        // 笔尾的橡皮、按着笔身的按钮，都是擦。
        val isErasing = pen == null || event.getToolType(at) == MotionEvent.TOOL_TYPE_ERASER || isPen && event.buttonState and MotionEvent.BUTTON_STYLUS_PRIMARY != 0
        if (isErasing) board.startErasing() else pencil = Pencil(pen, isPen, event.eventTime)
        rubber = if (isErasing) paper(event.getX(at), event.getY(at)) else null
        follow(event, at)
    }

    private fun follow(event: MotionEvent, at: Int) {
        for (old in 0 until event.historySize) {
            draw(
                event.getHistoricalX(at, old), event.getHistoricalY(at, old), event.getHistoricalEventTime(old), event.getHistoricalPressure(at, old),
                event.getHistoricalOrientation(at, old), event.getHistoricalAxisValue(MotionEvent.AXIS_TILT, at, old),
            )
        }
        draw(event.getX(at), event.getY(at), event.eventTime, event.getPressure(at), event.getOrientation(at), event.getAxisValue(MotionEvent.AXIS_TILT, at))
        wet.invalidate()
    }

    private fun draw(px: Float, py: Float, time: Long, pressure: Float, turn: Float, tilt: Float) {
        val (x, y) = paper(px, py)
        val half = PI.toFloat() / 2
        // 系统从上面算起，苹果端从右边算起；存的是苹果端的算法。
        pencil?.add(x, y, time, pressure, turn - half, half - tilt)
        val last = rubber ?: return
        val steps = ceil(hypot(x - last.first, y - last.second) / rubberSize).toInt().coerceAtLeast(1)
        for (step in 1..steps) {
            val along = step / steps.toFloat()
            board.erase(last.first + (x - last.first) * along, last.second + (y - last.second) * along, rubberSize)
        }
        rubber = x to y
        if (board.strokes !== strokes) look?.let { use(it, board.strokes, covered.first, covered.second) }
    }

    private fun finish(isKept: Boolean) {
        if (pointer < 0) return
        pointer = -1
        val done = pencil
        pencil = null
        if (rubber != null) board.stopErasing()
        rubber = null
        if (done != null && isKept) board.add(done.stroke())
        // 写好的那一笔当场就画，不等界面再来一轮，不然会闪一下。
        look?.let { use(it, board.strokes, covered.first, covered.second) }
        wet.invalidate()
    }

    private fun paper(x: Float, y: Float) = x / scale to (y + offset) / scale

    // endregion

    // region 翻

    /** 正翻着：上一次几根手指的正中在哪里。 */
    private var hold: Float? = null
    private var speed: VelocityTracker? = null
    private val scroller = OverScroller(context)

    /** 写到底了还能再往下翻大半屏，纸总是够长。 */
    private val limit get() = max(-covered.first.toFloat(), (shapes.values.maxOfOrNull { it.bounds.bottom } ?: 0f) * scale - height * 0.4f)

    private fun startPan(event: MotionEvent) {
        scroller.forceFinished(true)
        hold = middle(event)
        speed?.recycle()
        speed = VelocityTracker.obtain().apply { addMovement(event) }
    }

    private fun pan(event: MotionEvent) {
        val last = hold ?: return
        val now = middle(event)
        hold = now
        speed?.addMovement(event)
        turn(offset + last - now)
    }

    private fun stopPan(event: MotionEvent, gone: Int) {
        if (hold == null) return
        if (event.actionMasked != MotionEvent.ACTION_UP) return Unit.also { hold = middle(event, gone) }
        hold = null
        val tracker = speed ?: return
        speed = null
        tracker.computeCurrentVelocity(1000)
        scroller.fling(0, offset.toInt(), 0, -tracker.yVelocity.toInt(), 0, 0, -covered.first, limit.toInt())
        tracker.recycle()
        postInvalidateOnAnimation()
        computeScroll()
    }

    override fun computeScroll() {
        if (!scroller.computeScrollOffset()) return
        turn(scroller.currY.toFloat())
        postInvalidateOnAnimation()
    }

    private fun turn(to: Float) {
        val next = to.coerceIn(-covered.first.toFloat(), limit)
        if (next == offset) return
        offset = next
        redraw()
    }

    private fun middle(event: MotionEvent, except: Int = -1): Float {
        val used = (0 until event.pointerCount).filter { it != except }
        return used.sumOf { event.getY(it).toDouble() }.toFloat() / used.size
    }

    // endregion
}
