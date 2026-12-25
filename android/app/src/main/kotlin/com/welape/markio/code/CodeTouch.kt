package com.welape.markio.code

import android.graphics.Canvas
import android.graphics.Paint
import android.graphics.Path
import android.graphics.Rect
import android.graphics.RectF
import android.icu.text.BreakIterator
import android.os.Build
import android.view.ActionMode
import android.view.GestureDetector
import android.view.HapticFeedbackConstants
import android.view.InputDevice
import android.view.KeyEvent
import android.view.Menu
import android.view.MenuItem
import android.view.MotionEvent
import android.view.SoundEffectConstants
import android.view.View
import android.view.ViewConfiguration
import android.widget.Magnifier
import android.widget.OverScroller
import com.welape.markio.design.Use
import com.welape.markio.editor.Side
import com.welape.markio.text.Span
import kotlin.math.abs
import kotlin.math.max
import kotlin.math.min

/** 源码那一面怎么点、怎么拖：放光标、选字、两头的把手、翻、滚动条。 */
internal class CodeTouch(private val view: CodeView) {
    private val scroller = OverScroller(view.context)
    private var last = 0 to 0
    private val slop = ViewConfiguration.get(view.context).scaledTouchSlop
    private val style get() = view.style

    /** 手指正拖着什么。 */
    private sealed interface Drag {
        /** 选区的一头，`still` 是不动的那一头。`lift` 是手指按在把手上，离那一行有多高。 */
        class Handle(val still: Int, val lift: Float) : Drag

        /** 一个光标的把手。 */
        class Dot(val lift: Float) : Drag

        /** 按住选中一个词以后接着拖，一个词一个词地选。 */
        class Words(val first: Span) : Drag

        /** 鼠标按着拖。 */
        class Mouse(val anchor: Int) : Drag
        class Bar(val lift: Float) : Drag
    }
    private var drag: Drag? = null
    val isDraggingBar get() = drag is Drag.Bar

    /** 点过一下，光标底下有个把手，过一会儿收走。 */
    private var dotUntil = 0L
    private var mode: ActionMode? = null
    private var spot = 0f to 0f

    private val gestures = GestureDetector(view.context, object : GestureDetector.SimpleOnGestureListener() {
        override fun onDown(event: MotionEvent) = true
        override fun onSingleTapUp(event: MotionEvent) = true.also { tap(event.x, event.y) }
        override fun onDoubleTap(event: MotionEvent): Boolean {
            if (event.x < view.gutter) return false
            word(view.place(event.x, event.y))?.let { view.select(it.start, it.end); open() }
            return true
        }

        override fun onLongPress(event: MotionEvent) {
            view.performHapticFeedback(HapticFeedbackConstants.LONG_PRESS)
            // 按住行号是加书签。
            if (event.x < view.gutter) return view.rowAt(event.y).let { if (it != null) view.editor.toggleFlag(it) }
            view.grab(isTyping = false)
            val at = view.place(event.x, event.y)
            val word = word(at)
            if (word == null) { view.select(at, at); dotUntil = view.now + DOT; open() } else {
                view.select(word.start, word.end)
                drag = Drag.Words(word)
            }
        }

        override fun onScroll(down: MotionEvent?, now: MotionEvent, x: Float, y: Float): Boolean {
            view.editor.lead(Side.Code)
            // 竖着划就只竖着走，别左右晃。
            val isAcross = down != null && abs(now.x - down.x) > abs(now.y - down.y)
            if (isAcross) view.slide(x.toInt()) else view.roll(y.toInt())
            return true
        }

        override fun onFling(down: MotionEvent?, now: MotionEvent, x: Float, y: Float): Boolean {
            last = 0 to 0
            if (abs(x) > abs(y)) scroller.fling(0, 0, -x.toInt(), 0, -FAR, FAR, 0, 0) else scroller.fling(0, 0, 0, -y.toInt(), 0, 0, -FAR, FAR)
            view.postInvalidateOnAnimation()
            return true
        }
    })

    // region 翻

    fun glide() {
        if (!scroller.computeScrollOffset()) return
        val now = scroller.currX to scroller.currY
        val (x, y) = now.first - last.first to now.second - last.second
        last = now
        if (x != 0) view.slide(x)
        // 到头了就停，不空转。
        if (y != 0 && view.roll(y) != y) scroller.forceFinished(true)
        view.postInvalidateOnAnimation()
    }

    fun wheel(event: MotionEvent): Boolean {
        if (!event.isFromSource(InputDevice.SOURCE_CLASS_POINTER) || event.actionMasked != MotionEvent.ACTION_SCROLL) return false
        val config = ViewConfiguration.get(view.context)
        view.editor.lead(Side.Code)
        view.roll((-event.getAxisValue(MotionEvent.AXIS_VSCROLL) * config.scaledVerticalScrollFactor).toInt())
        view.slide((event.getAxisValue(MotionEvent.AXIS_HSCROLL) * config.scaledHorizontalScrollFactor).toInt())
        return true
    }

    /** 翻动了：菜单跟着走，滚动条亮一会儿。 */
    fun moved() {
        barUntil = view.now + BAR
        view.removeCallbacks(fade)
        view.postDelayed(fade, BAR + 20)
        mode?.invalidateContentRect()
    }
    private var barUntil = 0L
    private val fade = Runnable { view.invalidate() }

    /** 滚动条在哪里。短的不要，不翻的时候不在。 */
    fun bar(): RectF? {
        if (view.now >= barUntil && !isDraggingBar || view.lines.count < 40) return null
        val (from, to) = view.covered.first.toFloat() to (view.height - view.covered.second).toFloat()
        val tall = max(style.dp(44f), (to - from) * (to - from) / style.lineHeight / view.lines.count)
        val y = from + (to - from - tall) * view.share
        val wide = style.dp(if (isDraggingBar) 5f else 3f)
        return RectF(view.width - wide - style.dp(2.5f), y, view.width - style.dp(2.5f), y + tall)
    }

    // endregion

    // region 点

    private fun tap(x: Float, y: Float, isMouse: Boolean = false) {
        view.playSoundEffect(SoundEffectConstants.CLICK)
        val one = view.seen().firstOrNull { y >= it.y && y < it.bottom }
        if (x < view.gutter) {
            if (one == null || one.bit.part > 0) return
            // 鼠标点最左边那一条也是加书签，手指点不了那么准。
            if (isMouse && x < style.dp(CodeStyle.EDGE)) return view.editor.toggleFlag(one.bit.line)
            val start = view.lines.start(one.bit.line)
            // 有小三角的折，没有的选中这一行。
            if (view.folds.section(start) != null) view.toggle(one.bit.line) else view.select(start, view.lines.range(one.bit.line).end)
            return
        }
        val at = view.place(x, y)
        if (one != null && view.lines.start(one.bit.line) in view.folds.shut && view.box(view.content(one.bit.line).end)?.let { x > it.left + style.cell * 0.5f && x < it.left + style.cell * 6 } == true) return view.toggle(one.bit.line)
        val wasHere = view.isFocused && view.select == Span.at(at)
        view.finish()
        view.grab()
        view.select(at, at)
        dotUntil = view.now + DOT
        // 在光标上再点一下，出粘贴的菜单。
        if (wasHere) open() else close()
    }

    /** 挨着的一个词，中文也照词来分。没有就是空的。 */
    private fun word(at: Int): Span? {
        val content = view.content(view.lines.line(at))
        if (content.isEmpty) return null
        val from = max(content.start, at - 200)
        val words = view.text.string(from, min(content.end, at + 200))
        val breaks = BreakIterator.getWordInstance().apply { setText(words) }
        val inside = (at - from).coerceIn(0, words.length)
        val end = breaks.following(min(inside, words.length - 1)).let { if (it == BreakIterator.DONE) words.length else it }
        val start = breaks.previous().let { if (it == BreakIterator.DONE) 0 else it }
        return Span(from + start, from + end).takeIf { !it.isEmpty }
    }

    fun touch(event: MotionEvent): Boolean {
        val (x, y) = event.x to event.y
        if (event.actionMasked == MotionEvent.ACTION_DOWN) {
            scroller.forceFinished(true)
            spot = x to y
            down = spot
            view.editor.lead(Side.Code)
            if (event.isFromSource(InputDevice.SOURCE_MOUSE)) return mouse(event)
            drag = grip(x, y)
            if (drag != null) { view.parent?.requestDisallowInterceptTouchEvent(true); return true }
        }
        val now = drag
        if (now != null) when (event.actionMasked) {
            MotionEvent.ACTION_MOVE -> { spot = x to y; pull(now, x, y); edge.run() }
            MotionEvent.ACTION_UP, MotionEvent.ACTION_CANCEL -> {
                drag = null
                view.removeCallbacks(edge)
                hideGlass()
                if (now is Drag.Dot) dotUntil = view.now + DOT else if (now is Drag.Handle || now is Drag.Words) open()
                gestures.onTouchEvent(MotionEvent.obtain(event).apply { action = MotionEvent.ACTION_CANCEL })
                view.invalidate()
            }
        }
        if (now != null && now !is Drag.Words) return true
        return gestures.onTouchEvent(event) || now != null
    }

    private fun mouse(event: MotionEvent): Boolean {
        val at = view.place(event.x, event.y)
        if (event.x < view.gutter) { tap(event.x, event.y, isMouse = true); return true }
        view.grab(isTyping = false)
        if (event.buttonState and MotionEvent.BUTTON_SECONDARY != 0) { if (at !in view.select) view.select(at, at); open(); return true }
        val isAgain = event.eventTime - clicked.first < ViewConfiguration.getDoubleTapTimeout() && clicked.second == at
        clicked = event.eventTime to at
        val anchor = if (event.metaState and KeyEvent.META_SHIFT_ON != 0) view.carets.all[0].anchor else at
        if (isAgain) word(at)?.let { view.select(it.start, it.end); drag = Drag.Words(it) } else { view.finish(); view.select(anchor, at); drag = Drag.Mouse(anchor) }
        close()
        return true
    }
    private var clicked = 0L to -1

    /** 手指按在哪个把手上，或者滚动条上。 */
    private fun grip(x: Float, y: Float): Drag? {
        bar()?.let { if (x > view.width - style.dp(28f) && y > it.top - style.dp(8f) && y < it.bottom + style.dp(8f)) return Drag.Bar(y - it.top) }
        val near = style.dp(24f)
        fun isOn(box: RectF?) = box != null && abs(x - box.left) < near && y > box.bottom - style.dp(4f) && y < box.bottom + style.dp(34f)
        val select = view.select
        if (select.isEmpty) return view.box(select.start)?.takeIf { hasDot && isOn(it) }?.let { Drag.Dot(y - it.centerY()) }
        if (mode == null && !view.isFocused) return null
        val (start, end) = view.box(select.start) to view.box(select.end)
        // 两头离得近时，靠哪个近算哪个。
        val isEnd = isOn(end) && !(isOn(start) && abs(x - start!!.left) < abs(x - end!!.left))
        return if (isEnd) Drag.Handle(select.start, y - end!!.centerY()) else if (isOn(start)) Drag.Handle(select.end, y - start!!.centerY()) else null
    }

    private fun pull(now: Drag, x: Float, y: Float) {
        when (now) {
            is Drag.Bar -> {
                val (from, to) = view.covered.first to view.height - view.covered.second
                val tall = bar()?.height() ?: return
                view.jump(((y - now.lift - from) / max(1f, to - from - tall)).coerceIn(0f, 1f))
            }
            is Drag.Handle -> { val at = view.place(x, y - now.lift); if (at != now.still) view.select(now.still, at); glass(at) }
            is Drag.Dot -> { val at = view.place(x, y - now.lift); view.select(at, at); dotUntil = Long.MAX_VALUE; glass(at) }
            is Drag.Mouse -> view.select(now.anchor, view.place(x, y))
            is Drag.Words -> {
                if (abs(x - down.first) < slop && abs(y - down.second) < slop) return
                val at = view.place(x, y)
                val word = word(at) ?: Span.at(at)
                if (at < now.first.start) view.select(now.first.end, min(word.start, now.first.start)) else view.select(now.first.start, max(word.end, now.first.end))
            }
        }
        mode?.invalidateContentRect()
    }
    private var down = 0f to 0f

    /** 拖到上下边上，自己往那边翻。 */
    private val edge = object : Runnable {
        override fun run() {
            view.removeCallbacks(this)
            val now = drag?.takeIf { it !is Drag.Bar } ?: return
            val (x, y) = spot
            val near = style.lineHeight * 1.5f
            val (from, to) = view.floor + near to view.height - view.covered.second - near
            val by = if (y < from) (y - from) / 4 else if (y > to) (y - to) / 4 else return
            if (view.roll(by.toInt()) != 0) pull(now, x, y)
            view.postOnAnimation(this)
        }
    }

    // endregion

    // region 把手和放大镜

    private val hasDot get() = view.isFocused && view.isFree && view.now < dotUntil
    private val ink = Paint(Paint.ANTI_ALIAS_FLAG)
    private val shape = Path()

    /** 和系统的一个样子：一个圆，缺的那一角指着字。 */
    fun draw(canvas: Canvas) {
        ink.color = style.color(Use.Accent)
        val select = view.select
        if (select.isEmpty) {
            if (hasDot) view.box(select.start)?.let { drop(canvas, it.left, it.bottom, 0) }
        } else if (mode != null || drag is Drag.Handle || drag is Drag.Words) {
            view.box(select.start)?.let { drop(canvas, it.left, it.bottom, -1) }
            view.box(select.end)?.let { drop(canvas, it.left, it.bottom, 1) }
        }
    }

    private fun drop(canvas: Canvas, x: Float, y: Float, side: Int) {
        if (y < view.covered.first || x < view.gutter - style.dp(2f)) return
        val round = style.dp(10f)
        canvas.save()
        canvas.translate(x, y)
        if (side == 0) canvas.rotate(45f)
        shape.rewind()
        val left = if (side < 0) -2 * round else 0f
        shape.addRoundRect(left, 0f, left + 2 * round, 2 * round, if (side < 0) floatArrayOf(round, round, 0f, 0f, round, round, round, round) else floatArrayOf(0f, 0f, round, round, round, round, round, round), Path.Direction.CW)
        canvas.drawPath(shape, ink)
        canvas.restore()
    }

    private var glass: Any? = null

    /** 手指挡着的字，在上面放大了看。 */
    private fun glass(at: Int) {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.P) return
        val box = view.box(at) ?: return hideGlass()
        @Suppress("DEPRECATION") val own = glass as? Magnifier ?: Magnifier(view).also { glass = it }
        own.show(box.left, box.centerY())
    }

    private fun hideGlass() {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.P) (glass as? Magnifier)?.dismiss()
        glass = null
    }

    // endregion

    // region 菜单

    private fun open() {
        close()
        mode = view.startActionMode(object : ActionMode.Callback2() {
            override fun onCreateActionMode(mode: ActionMode, menu: Menu) = true.also { fill(menu) }
            override fun onPrepareActionMode(mode: ActionMode, menu: Menu) = true.also { menu.clear(); fill(menu) }
            override fun onActionItemClicked(mode: ActionMode, item: MenuItem): Boolean {
                if (item.itemId == FIND) view.editor.finding.open(isReplacing = false) else if (!view.editor.model.aide.pick(item.itemId, view.editor, view.select)) view.menu(item.itemId)
                if (item.itemId == android.R.id.selectAll) mode.invalidate() else close()
                return true
            }

            override fun onDestroyActionMode(old: ActionMode) { if (mode === old) mode = null; view.invalidate() }
            override fun onGetContentRect(mode: ActionMode, from: View, out: Rect) {
                val boxes = if (view.select.isEmpty) listOfNotNull(view.box(view.head)) else view.boxes(view.select)
                val top = view.covered.first
                if (boxes.isEmpty()) return out.set(view.gutter, top, view.width, top + 1)
                out.set(boxes.minOf { it.left }.toInt(), boxes.minOf { it.top }.toInt().coerceIn(top, view.height), boxes.maxOf { it.right }.toInt(), (boxes.maxOf { it.bottom } + style.dp(24f)).toInt().coerceIn(top, view.height))
            }
        }, ActionMode.TYPE_FLOATING)
        view.invalidate()
    }

    private fun fill(menu: Menu) {
        val hasPick = !view.select.isEmpty
        fun add(id: Int, name: Int, isOn: Boolean) { if (isOn) menu.add(Menu.NONE, id, menu.size(), name).setShowAsAction(MenuItem.SHOW_AS_ACTION_IF_ROOM) }
        add(android.R.id.cut, android.R.string.cut, hasPick && view.isFree)
        add(android.R.id.copy, android.R.string.copy, hasPick)
        add(android.R.id.paste, android.R.string.paste, view.isFree)
        add(android.R.id.selectAll, android.R.string.selectAll, view.select.length < view.text.count)
        if (hasPick) menu.add(Menu.NONE, FIND, menu.size(), "查找")
        for ((id, title, isOn) in view.editor.model.aide.offers(view.editor, view.select)) if (isOn) menu.add(Menu.NONE, id, menu.size(), title)
    }

    fun close() {
        val old = mode ?: return
        mode = null
        old.finish()
    }

    // endregion

    private companion object {
        const val FAR = 100_000_000
        const val DOT = 4_000L
        const val BAR = 1_200L
        const val FIND = 0x6d6b02
    }
}
