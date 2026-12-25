package com.welape.markio.code

import android.annotation.SuppressLint
import android.content.Context
import android.graphics.Canvas
import android.graphics.Rect
import android.graphics.RectF
import android.os.Build
import android.os.Bundle
import android.os.SystemClock
import android.text.SpannableString
import android.text.Spanned
import android.text.style.ForegroundColorSpan
import android.view.KeyEvent
import android.view.MotionEvent
import android.view.PointerIcon
import android.view.View
import android.view.accessibility.AccessibilityEvent
import android.view.accessibility.AccessibilityNodeInfo
import android.view.inputmethod.EditorInfo
import android.view.inputmethod.InputConnection
import android.view.inputmethod.InputMethodManager
import android.widget.EditText
import com.welape.markio.editor.Cloak
import com.welape.markio.editor.Editor
import com.welape.markio.editor.Perch
import com.welape.markio.editor.Side
import com.welape.markio.text.Caret
import com.welape.markio.text.CaretAction
import com.welape.markio.text.CaretStep
import com.welape.markio.text.Carets
import com.welape.markio.text.LineIndex
import com.welape.markio.text.PaintKind
import com.welape.markio.text.Span
import com.welape.markio.text.TextEdit
import com.welape.markio.text.Units
import kotlin.math.max
import kotlin.math.min

/**
 * 源码那一面：行号、上色、折叠、一个光标。
 *
 * 字都在编辑器的 `draft` 里，这里一份也不存，只排看得见的几十行，所以几十兆的日志也打开就能写。
 * 停在哪里记的是第几行、这一行翻过去多少，不是离顶上多少像素：上面那些行没排过，不知道有多高。
 */
@SuppressLint("ViewConstructor")
class CodeView(context: Context, val editor: Editor) : View(context) {
    internal val draft get() = editor.draft
    internal val text: Units get() = draft.units
    internal val lines: LineIndex get() = draft.lines
    internal lateinit var style: CodeStyle private set
    internal val strips = Strips()
    val folds = Folds()
    private val art = CodeArt(this)
    internal val touch = CodeTouch(this)
    internal val keys = CodeKeys(this)

    var carets = caretsAt(Span.at(0)); private set
    val select: Span get() = carets.ranges[0]
    internal val head get() = carets.all[0].head

    /** 输入法里还没定下来的几个字。 */
    var composing: Span? = null; internal set

    /** 上面的栏、下面的键盘各盖住多少。 */
    internal var covered = 0 to 0; private set

    /** 栏底下头一行是哪一截，它翻过去了多少。 */
    internal var top = Bit(0); private set
    internal var shift = 0; private set

    /** 不折行的时候往右翻了多少。 */
    internal var side = 0; private set
    private var isLocked = false

    /** 上下走的时候原本在多靠右的地方，经过短的一行也还记得。 */
    private var goalX = -1f

    /** 还没有大小的时候要停到哪里，有了大小照着放。 */
    private var waiting: (() -> Unit)? = null

    /** 上过色的是哪几个字，字一变就不算了。 */
    private var inked: Span? = null
    private var inks = emptyList<Ink>()
    internal var hits = emptyList<Span>(); private set
    internal var hit = -1; private set
    internal var flashRange: Span? = null; private set
    internal var flashAlpha = 0f; private set

    fun setFlash(range: Span?, alpha: Float) {
        flashRange = range
        flashAlpha = alpha.coerceIn(0f, 1f)
        invalidate()
    }

    init {
        isFocusable = true
        isFocusableInTouchMode = true
        importantForAutofill = IMPORTANT_FOR_AUTOFILL_NO
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) importantForContentCapture = IMPORTANT_FOR_CONTENT_CAPTURE_NO
        defaultFocusHighlightEnabled = false
        setWillNotDraw(false)
    }

    // region 版面

    internal val inset get() = style.dp(10f).toInt()
    internal val gutter get() = style.gutter(lines.count)
    internal val left get() = gutter + style.dp(6f).toInt()

    /** 栏底下头一行摆在多高。 */
    internal val floor get() = covered.first + inset
    private val room get() = max(1, width - left - style.dp(12f).toInt())

    fun use(new: CodeStyle, top: Int, bottom: Int) {
        val isNew = !::style.isInitialized || new != style
        if (isNew) {
            style = new
            strips.use(new, room)
            shift = min(shift, height(this.top) - 1).coerceAtLeast(0)
        }
        if (covered != top to bottom) {
            val wasShort = bottom > covered.second
            covered = top to bottom
            // 键盘上来了，正写着的那一行要还看得见。
            if (wasShort && isFocused) post { show(Span.at(head)) }
        }
        if (isNew) inked = null
        invalidate()
    }

    private var raised = 0

    /** 键盘上面又多出来一条，盖住这么高。正写着的那一行压在底下了，往上让一点；翻到别处看着的不动。 */
    fun raise(height: Int) {
        if (height == raised) return
        raised = height
        val low = this.height - covered.second
        if (isFocused && box(head)?.let { it.bottom > low - height && it.top < low } == true) show(Span.at(head))
    }

    override fun onSizeChanged(width: Int, height: Int, oldWidth: Int, oldHeight: Int) {
        super.onSizeChanged(width, height, oldWidth, oldHeight)
        if (width == 0 || height == 0) return
        // 宽窄变了，行折得不一样，还停在原来的那几个字上。
        val part = if (oldWidth > 0) shift.toFloat() / height(top) else 0f
        strips.use(style, room)
        if (oldWidth > 0) shift = (part * height(top)).toInt()
        waiting?.let { waiting = null; it() }
        roll(0)
        if (isFocused && oldWidth > 0) show(Span.at(head))
    }

    internal fun strip(bit: Bit): Strip = strips.strip(bit, text, lines, ::dress)
    private fun height(bit: Bit) = if (width == 0) style.lineHeight else strip(bit).height
    internal fun content(line: Int) = strips.content(line, text, lines)

    private fun parts(line: Int) = strips.parts(content(line))
    internal fun next(bit: Bit): Bit? = if (bit.part + 1 < parts(bit.line)) bit.copy(part = bit.part + 1) else folds.next(bit.line).takeIf { it < lines.count }?.let(::Bit)
    internal fun previous(bit: Bit): Bit? = if (bit.part > 0) bit.copy(part = bit.part - 1) else if (bit.line == 0) null else folds.previous(bit.line).let { Bit(it, parts(it) - 1) }
    private fun bit(at: Int): Bit = folds.shown(lines.line(at)).let { line -> content(line).let { Bit(line, strips.part(it, at.coerceIn(it.start, it.end))) } }

    /** 摆在屏幕上的一截，`y` 是它的顶。 */
    internal class Seen(val bit: Bit, val strip: Strip, val y: Int) { val bottom get() = y + strip.height }

    /** 看得见的几截，从上到下，连栏底下滑过去的那几截。 */
    internal fun seen(): List<Seen> {
        if (width == 0 || height == 0) return emptyList()
        val out = ArrayDeque<Seen>()
        var y = floor - shift
        var bit: Bit? = previous(top)
        var above = y
        while (bit != null && above > 0) {
            val strip = strip(bit)
            above -= strip.height
            out.addFirst(Seen(bit, strip, above))
            bit = previous(bit)
        }
        bit = top
        while (bit != null && y < height) {
            val strip = strip(bit)
            out += Seen(bit, strip, y)
            y += strip.height
            bit = next(bit)
        }
        return out
    }

    // endregion

    // region 翻

    /** 末尾多留一截，最后一行能翻到屏幕中间来写。 */
    private val bottomLine get() = max(floor + style.lineHeight, height - covered.second - (height * 0.4f).toInt())

    /** 往下翻这么多像素，返回真的翻了多少。 */
    internal fun roll(by: Int): Int {
        if (width == 0 || height == 0) return 0
        var done = by
        shift += by
        while (true) {
            val strip = height(top)
            if (shift >= strip) { val next = next(top) ?: break; shift -= strip; top = next } else if (shift < 0) {
                val last = previous(top)
                if (last == null) { done -= shift; shift = 0; break }
                top = last
                shift += height(last)
            } else break
        }
        // 到底了没有：从这里往下数，数到比屏幕还低就不用再数。
        var bottom = floor - shift
        var bit: Bit? = top
        val goal = bottomLine
        while (bit != null && bottom <= goal) { bottom += height(bit); bit = next(bit) }
        if (bit == null && bottom < goal && (top.line > 0 || shift > 0 || top.part > 0)) {
            var back = goal - bottom
            done -= back
            while (back > 0) {
                if (shift >= back) { shift -= back; break }
                back -= shift
                shift = 0
                val last = previous(top) ?: break
                top = last
                shift = height(last)
            }
        }
        strips.trim(Bit(top.line - 200)..Bit(top.line + 400))
        if (by != 0) {
            touch.moved()
            editor.scrolled(Side.Code)
        }
        invalidate()
        return done
    }

    internal fun slide(by: Int) {
        if (style.isWrapped) return
        val most = max(0, (strips.widest + style.cell * 4 - room).toInt())
        side = (side + by).coerceIn(0, max(most, 0))
        touch.moved()
        invalidate()
    }

    /** 滚动条拖到全篇的几分之几。 */
    internal fun jump(share: Float) {
        top = Bit(folds.shown((share * lines.count).toInt().coerceIn(0, lines.count - 1)))
        shift = 0
        roll(0)
        touch.moved()
        editor.scrolled(Side.Code)
    }

    internal val share get() = top.line.toFloat() / max(1, lines.count)

    /** 停在哪里：按段落记，两面高矮不一样也对得上。 */
    var perch: Perch
        get() = Perch(lines.start(top.line), if (width == 0) 0f else ((0 until top.part).sumOf { height(top.copy(part = it)) } + shift).toFloat() / max(1, (0 until parts(top.line)).take(50).sumOf { height(top.copy(part = it)) }))
        set(new) {
            if (width == 0 || height == 0) return Unit.also { waiting = { perch = new } }
            top = Bit(folds.shown(lines.line(min(new.place, text.count))))
            shift = (new.part * height(top)).toInt()
            roll(0)
        }

    /** 翻到这一处。`isTop` 是要它停在最上面，不然看得见就不动。藏着的先打开。 */
    fun show(range: Span, isTop: Boolean = false) {
        if (width == 0 || height == 0) return Unit.also { waiting = { show(range, isTop) } }
        unfold(range)
        val goal = bit(range.start)
        if (isTop) {
            top = goal
            shift = row(range.start, goal) * style.lineHeight
            roll(0)
            return
        }
        val spare = style.lineHeight
        val (first, last) = floor to height - covered.second - raised - spare
        val now = box(range.end) ?: box(range.start)
        val start = box(range.start)
        if (now != null && start != null && start.top >= first && now.bottom <= last) return showSide(now)
        // 挪一点点就够的只挪一点点，隔得远的摆到上面三分之一的地方。
        val near = start ?: now
        if (near != null && near.top < first && near.top > first - 3 * spare) roll((near.top - first).toInt() - spare / 2)
        else if (now != null && now.bottom > last && now.bottom < last + 3 * spare) roll((now.bottom - last).toInt() + spare / 2)
        else {
            top = goal
            shift = row(range.start, goal) * style.lineHeight
            roll(0)
            roll(-max(0, (last - first) / 3))
        }
        box(range.end)?.let(::showSide)
        editor.scrolled(Side.Code)
    }

    private fun showSide(box: RectF) {
        if (style.isWrapped) return
        val margin = style.cell * 4
        if (box.left < left + margin) slide((box.left - left - margin).toInt()) else if (box.right > width - margin) {
            // 还没量过那么宽的，先当它有。
            side += (box.right - width + margin).toInt()
            invalidate()
        }
    }

    private fun row(at: Int, bit: Bit): Int = strip(bit).let { it.layout.getLineForOffset((at - content(bit.line).start - it.from).coerceIn(0, it.words.length)) }

    // endregion

    // region 字在哪里

    /** 光标停在这个字前面时占着哪里。不在屏幕上的是空的。 */
    internal fun box(at: Int): RectF? {
        val bit = bit(at)
        val one = seen().firstOrNull { it.bit == bit } ?: return null
        return box(at, one)
    }

    private fun box(at: Int, one: Seen): RectF {
        val inside = (at - content(one.bit.line).start - one.strip.from).coerceIn(0, one.strip.words.length)
        val row = one.strip.layout.getLineForOffset(inside)
        val x = left - side + one.strip.layout.getPrimaryHorizontal(inside)
        val y = (one.y + row * style.lineHeight).toFloat()
        return RectF(x, y, x, y + style.lineHeight)
    }

    /** 这几个字占着哪几块，一排一块。 */
    internal fun boxes(range: Span, seen: List<Seen> = seen()): List<RectF> {
        val out = ArrayList<RectF>()
        for (one in seen) {
            val content = content(one.bit.line)
            val from = content.start + one.strip.from
            val to = from + one.strip.words.length
            val isLast = to == content.end
            if (range.end < from || range.start > to || range.start == to && !(isLast && range.end > to)) continue
            val (start, end) = max(range.start, from) - from to min(range.end, to) - from
            val layout = one.strip.layout
            for (row in layout.getLineForOffset(start)..layout.getLineForOffset(end)) {
                val rowStart = layout.getLineStart(row)
                val rowEnd = layout.getLineEnd(row)
                if (end <= rowStart && end != start) continue
                val x = if (start > rowStart) layout.getPrimaryHorizontal(start) else 0f
                // 选到换行后面去的，多画半个字，看得出连换行也选了。
                val right = if (end < rowEnd || end == rowEnd && row == layout.lineCount - 1) layout.getPrimaryHorizontal(end) + if (range.end > to && isLast) style.cell / 2 else 0f else layout.getLineRight(row)
                val y = (one.y + row * style.lineHeight).toFloat()
                out += RectF(left - side + x, y, left - side + max(right, x), y + style.lineHeight)
            }
        }
        return out
    }

    /** 这么高的地方是第几行，从 0 数起。 */
    internal fun rowAt(y: Float): Int? = seen().firstOrNull { y >= it.y && y < it.bottom }?.bit?.line

    /** 点在哪个字前面。 */
    internal fun place(x: Float, y: Float): Int {
        val seen = seen()
        val one = seen.lastOrNull { it.y <= y } ?: seen.firstOrNull() ?: return 0
        val layout = one.strip.layout
        val row = ((y - one.y) / style.lineHeight).toInt().coerceIn(0, layout.lineCount - 1)
        var at = layout.getOffsetForHorizontal(row, x - left + side)
        // 折下来的一排末尾，算在这一排，不跳到下一排开头。
        if (row < layout.lineCount - 1 && at >= layout.getLineEnd(row)) at = layout.getOffsetToLeftOf(layout.getLineEnd(row))
        return content(one.bit.line).start + one.strip.from + at.coerceIn(0, one.strip.words.length)
    }

    // endregion

    // region 上色

    private fun dress(range: Span, words: SpannableString) {
        for (ink in inks) {
            if (ink.range.start >= range.end) break
            val (start, end) = max(ink.range.start, range.start) - range.start to min(ink.range.end, range.end) - range.start
            if (start < end) words.setSpan(ForegroundColorSpan(style.color(ink.use)), start, end, Spanned.SPAN_EXCLUSIVE_EXCLUSIVE)
        }
    }

    /** 看得见的几行还没上过色就上。 */
    private fun ink(seen: List<Seen>) {
        val first = seen.firstOrNull()?.bit ?: return
        val last = seen.last().bit
        val from = lines.start(first.line).let { max(it, content(first.line).start + strip(first).from - 200) }
        val to = content(last.line).start + strip(last).let { it.from + it.words.length }
        inked?.let { if (it.start <= from && to <= it.end) return }
        val range = Span(lines.start(max(0, first.line - 30)).coerceAtLeast(from - 20_000), min(text.count, if (to - from > 100_000) to else lines.range(min(lines.count - 1, last.line + 60)).end.coerceAtMost(to + 20_000)))
        inked = range
        inks = inks(range, draft, lines, editor.language, editor.card.isDoc).sortedBy { it.range.start }
        strips.repaint(lines.line(range.start)..lines.line(range.end), text, lines, ::dress)
    }

    // endregion

    // region 编辑器说的

    /** 字改过了。`moves` 是照改之前的位置算的，`next` 是光标到哪里，空着就跟着字走。`old` 是改之前先问好的。 */
    fun changed(edits: List<TextEdit>, next: Carets?, old: Before) {
        val moves = Moves(edits)
        val delta = lines.count - old.count
        if (edits.size == 1) strips.edited(old.first, old.last, delta) else strips.clear()
        folds.move(moves, old.hidden, lines)
        val place = moves.line(old.top) ?: moves.place(old.top)
        val line = folds.shown(lines.line(min(place, text.count)))
        top = Bit(line, if (line == lines.line(place)) min(top.part, parts(line) - 1) else 0)
        carets = next ?: Carets.of(Caret(moves.place(carets.all[0].anchor), moves.place(carets.all[0].head)))
        composing = composing?.let(moves::span)?.takeIf { !it.isEmpty }
        inked = null
        roll(0)
        told()
    }

    /** 改之前是什么样。 */
    class Before(val count: Int, val first: Int, val last: Int, val top: Int, val hidden: List<Span>)
    fun before(edits: List<TextEdit>) = Before(lines.count, edits.minOf { lines.line(it.range.start) }, edits.maxOf { lines.line(it.range.end) }, lines.start(top.line), folds.hidden(lines))

    fun mark(hits: List<Span>, now: Int) {
        this.hits = hits
        hit = now
        invalidate()
    }

    fun lock(isLocked: Boolean) {
        if (isLocked == this.isLocked) return
        this.isLocked = isLocked
        if (isLocked) context.getSystemService(InputMethodManager::class.java)?.hideSoftInputFromWindow(windowToken, 0)
        restart()
        invalidate()
    }

    /** 输入法里没定下来的，照现在的样子算数。 */
    fun finish() {
        if (composing == null) return
        composing = null
        restart()
    }

    private fun restart() { context.getSystemService(InputMethodManager::class.java)?.restartInput(this) }

    fun grab(isTyping: Boolean = true) {
        requestFocus()
        if (isTyping && !isLocked) context.getSystemService(InputMethodManager::class.java)?.showSoftInput(this, 0)
    }

    // endregion

    // region 光标

    fun pick(carets: Carets, isShown: Boolean = true) {
        this.carets = carets.clamped(text.count)
        goalX = -1f
        if (isShown) show(Span.at(head))
        told()
    }
    fun pick(range: Span) = pick(caretsAt(range))

    /** 光标、字变了，告诉输入法和状态栏。 */
    private fun told() {
        art.wake()
        keys.tell()
        editor.noteCaret()
        invalidate()
        sendAccessibilityEvent(AccessibilityEvent.TYPE_VIEW_TEXT_SELECTION_CHANGED)
    }

    /** 做一个动作：打字、退格、走动。 */
    fun act(action: CaretAction): Boolean {
        composing = null
        val isMoving = action is CaretAction.Move || action is CaretAction.Select
        val next = visual(action) ?: editor.act(action, carets)
        carets = next
        if (!isMoving) goalX = -1f
        show(Span.at(head))
        told()
        return true
    }

    /** 折下来的长行，上下走是一排一排走，不是一行一行跳。藏着的跳过去。 */
    private fun visual(action: CaretAction): Carets? {
        val (step, isSelecting) = when (action) {
            is CaretAction.Move -> action.step to false
            is CaretAction.Select -> action.step to true
            else -> return null
        }
        val by = if (step == CaretStep.UP) -1 else if (step == CaretStep.DOWN) 1 else {
            goalX = -1f
            return null
        }
        if (width == 0) return null
        val bit = bit(head)
        val strip = strip(bit)
        val row = row(head, bit)
        val inside = (head - content(bit.line).start - strip.from).coerceIn(0, strip.words.length)
        if (goalX < 0) goalX = strip.layout.getPrimaryHorizontal(inside)
        val (goal, line) = if (row + by in 0 until strip.layout.lineCount) bit to row + by else {
            val other = (if (by < 0) previous(bit) else next(bit)) ?: return Carets.of(Caret(if (isSelecting) carets.all[0].anchor else if (by < 0) 0 else text.count, if (by < 0) 0 else text.count))
            other to if (by < 0) strip(other).layout.lineCount - 1 else 0
        }
        val into = strip(goal)
        var at = into.layout.getOffsetForHorizontal(line, goalX)
        if (line < into.layout.lineCount - 1 && at >= into.layout.getLineEnd(line)) at = into.layout.getOffsetToLeftOf(into.layout.getLineEnd(line))
        val place = content(goal.line).start + into.from + at
        return Carets.of(Caret(if (isSelecting) carets.all[0].anchor else place, place))
    }

    /** 翻一页，光标跟着。 */
    internal fun page(by: Int, isSelecting: Boolean) {
        val rows = max(1, (height - covered.second - floor) / style.lineHeight - 1)
        repeat(rows) { visual(if (isSelecting) CaretAction.Select(if (by < 0) CaretStep.UP else CaretStep.DOWN) else CaretAction.Move(if (by < 0) CaretStep.UP else CaretStep.DOWN))?.let { carets = it } }
        show(Span.at(head))
        told()
    }

    /** 点着、拖着选的：两头落在藏着的里面就靠到边上。 */
    internal fun select(anchor: Int, head: Int, isShown: Boolean = false) {
        carets = Carets.of(Caret(anchor, head))
        goalX = -1f
        if (isShown) show(Span.at(head))
        told()
    }

    // endregion

    // region 折叠

    fun toggle(line: Int) {
        val start = lines.start(line)
        if (folds.section(start) == null) return
        fold(if (start in folds.shut) folds.shut - start else folds.shut + start)
    }

    /** 光标在的这一节。 */
    fun toggleHere() { folds.all.lastOrNull { it.start <= head && lines.range(lines.line(it.last)).end >= head }?.let { toggle(lines.line(it.start)) } }
    fun foldAll(isShut: Boolean) = fold(if (isShut) folds.all.mapTo(HashSet()) { it.start } else emptySet())

    fun fold(shut: Set<Int>) {
        folds.set(shut, lines)
        settle()
    }

    fun know(all: List<Section>) {
        folds.know(all, lines)
        settle()
    }

    private fun settle() {
        val line = folds.shown(top.line)
        if (line != top.line) { top = Bit(line); shift = 0 }
        // 光标在藏起来的里面，就到标题那一行的末尾。
        val at = lines.line(head)
        if (folds.isHidden(at)) carets = caretsAt(Span.at(content(folds.shown(at)).end))
        roll(0)
        told()
    }

    /** 要去的地方藏着，先打开。 */
    private fun unfold(range: Span) {
        val line = lines.line(min(range.start, text.count))
        if (!folds.isHidden(line)) return
        fold(folds.shut.filterTo(HashSet()) { start -> folds.section(start)!!.let { line !in lines.line(it.start) + 1..lines.line(it.last) } })
    }

    // endregion

    // region 系统来问的

    override fun onDraw(canvas: Canvas) {
        val seen = seen()
        ink(seen)
        art.draw(canvas, seen)
    }

    override fun onFocusChanged(gainFocus: Boolean, direction: Int, from: Rect?) {
        super.onFocusChanged(gainFocus, direction, from)
        if (!gainFocus) { composing = null; touch.close() }
        editor.typing(gainFocus)
        art.wake()
        invalidate()
    }

    override fun onAttachedToWindow() {
        super.onAttachedToWindow()
        editor.ready(Side.Code)
        // 刚新建的，打开就能写。
        if (editor.isFresh) { editor.isFresh = false; post { grab(); pick(Span.at(text.count)) } }
    }

    override fun onDetachedFromWindow() {
        touch.close()
        super.onDetachedFromWindow()
    }

    override fun onWindowFocusChanged(hasFocus: Boolean) {
        super.onWindowFocusChanged(hasFocus)
        art.wake()
    }

    override fun onCheckIsTextEditor() = !isLocked
    override fun onCreateInputConnection(info: EditorInfo): InputConnection? = if (isLocked) null else keys.connect(info)
    internal val isFree get() = !isLocked

    override fun onKeyDown(code: Int, event: KeyEvent) = keys.press(code, event) || super.onKeyDown(code, event)
    override fun onKeyShortcut(code: Int, event: KeyEvent) = keys.shortcut(code, event) || super.onKeyShortcut(code, event)

    @SuppressLint("ClickableViewAccessibility")
    override fun onTouchEvent(event: MotionEvent) = touch.touch(event)
    override fun onGenericMotionEvent(event: MotionEvent) = touch.wheel(event) || super.onGenericMotionEvent(event)
    override fun onResolvePointerIcon(event: MotionEvent, pointer: Int): PointerIcon? =
        PointerIcon.getSystemIcon(context, if (event.x < gutter) PointerIcon.TYPE_ARROW else PointerIcon.TYPE_TEXT)
    override fun computeScroll() = touch.glide()

    /** 菜单里的剪切、拷贝、粘贴、全选。 */
    fun menu(id: Int): Boolean = keys.menu(id)

    override fun getAccessibilityClassName(): CharSequence = EditText::class.java.name

    /** 读屏的人听得到看得见的这几行。整篇给过去，几十兆会把系统撑垮。 */
    override fun onInitializeAccessibilityNodeInfo(info: AccessibilityNodeInfo) {
        super.onInitializeAccessibilityNodeInfo(info)
        if (width == 0) return
        val range = heard()
        info.text = Cloak.cover(text.string(range), secrets(range))
        info.isEditable = !isLocked
        info.isMultiLine = true
        info.contentDescription = "第 ${lines.line(head) + 1} 行"
        info.setTextSelection((select.start - range.start).coerceIn(0, range.length), (select.end - range.start).coerceIn(0, range.length))
        info.addAction(AccessibilityNodeInfo.AccessibilityAction.ACTION_SET_SELECTION)
        for (action in listOf(AccessibilityNodeInfo.AccessibilityAction.ACTION_COPY, AccessibilityNodeInfo.AccessibilityAction.ACTION_SCROLL_FORWARD, AccessibilityNodeInfo.AccessibilityAction.ACTION_SCROLL_BACKWARD)) info.addAction(action)
        if (!isLocked) { info.addAction(AccessibilityNodeInfo.AccessibilityAction.ACTION_PASTE); info.addAction(AccessibilityNodeInfo.AccessibilityAction.ACTION_CUT) }
    }

    /** 看得见的几行里的账号块，光标正在里面写的那一块不算。位置从 `range` 的开头算起。 */
    private fun secrets(range: Span): List<Span> {
        val lines = draft.looks(range).filter { it.kind == PaintKind.Credential }.map { it.range }
        val blocks = ArrayList<List<Span>>()
        for (line in lines) if (blocks.lastOrNull()?.last()?.end == line.start) blocks[blocks.size - 1] = blocks.last() + line else blocks += listOf(line)
        return blocks.filter { head !in it.first().start..it.last().end }.flatten().map { it.shifted(-range.start) }
    }

    private fun heard(): Span {
        val seen = seen().filter { it.bottom > covered.first && it.y < height - covered.second }
        if (seen.isEmpty()) return Span.at(0)
        return Span(content(seen.first().bit.line).start + seen.first().strip.from, seen.last().let { content(it.bit.line).start + it.strip.from + it.strip.words.length })
    }

    override fun performAccessibilityAction(action: Int, args: Bundle?): Boolean {
        val page = height - covered.second - floor - style.lineHeight
        return when (action) {
            AccessibilityNodeInfo.ACTION_SET_SELECTION -> {
                val from = heard().start
                val start = args?.getInt(AccessibilityNodeInfo.ACTION_ARGUMENT_SELECTION_START_INT, 0) ?: 0
                val end = args?.getInt(AccessibilityNodeInfo.ACTION_ARGUMENT_SELECTION_END_INT, start) ?: 0
                pick(Span(from + min(start, end).coerceAtLeast(0), from + max(start, end).coerceAtLeast(0)))
                true
            }
            AccessibilityNodeInfo.ACTION_COPY -> menu(android.R.id.copy)
            AccessibilityNodeInfo.ACTION_CUT -> menu(android.R.id.cut)
            AccessibilityNodeInfo.ACTION_PASTE -> menu(android.R.id.paste)
            AccessibilityNodeInfo.ACTION_SCROLL_FORWARD -> roll(page) != 0
            AccessibilityNodeInfo.ACTION_SCROLL_BACKWARD -> roll(-page) != 0
            else -> super.performAccessibilityAction(action, args)
        }
    }

    // endregion

    internal val now get() = SystemClock.uptimeMillis()
}

/** 只有一个光标，或者选着这一段。 */
internal fun caretsAt(range: Span) = Carets.of(Caret(range.start, range.end))
