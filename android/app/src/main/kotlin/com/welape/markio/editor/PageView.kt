package com.welape.markio.editor

import android.annotation.SuppressLint
import android.app.Activity
import android.content.ClipData
import android.content.ClipDescription
import android.content.Context
import android.content.ContextWrapper
import android.graphics.Canvas
import android.graphics.ColorFilter
import android.graphics.Paint
import android.graphics.Path
import android.graphics.PixelFormat
import android.graphics.Rect
import android.graphics.RectF
import android.graphics.drawable.Drawable
import android.graphics.text.LineBreakConfig
import android.graphics.text.LineBreaker
import android.net.Uri
import android.os.Build
import android.text.Editable
import android.text.InputType
import android.text.Layout
import android.text.Spannable
import android.text.TextWatcher
import android.view.ActionMode
import android.view.DragEvent
import android.view.Gravity
import android.view.HapticFeedbackConstants
import android.view.InputDevice
import android.view.KeyEvent
import android.view.Menu
import android.view.MenuItem
import android.view.MotionEvent
import android.view.SoundEffectConstants
import android.view.ViewConfiguration
import android.view.ViewStructure
import android.view.accessibility.AccessibilityEvent
import android.view.accessibility.AccessibilityNodeInfo
import android.view.inputmethod.BaseInputConnection
import android.view.inputmethod.EditorInfo
import android.view.inputmethod.InputConnection
import android.view.inputmethod.InputConnectionWrapper
import android.view.inputmethod.InputMethodManager
import android.widget.EditText
import android.widget.TextView
import androidx.core.view.ViewCompat
import androidx.core.view.inputmethod.EditorInfoCompat
import androidx.core.view.inputmethod.InputConnectionCompat
import com.welape.markio.code.eachMark
import com.welape.markio.code.mark
import com.welape.markio.design.Use
import com.welape.markio.model.AppModel
import com.welape.markio.platform.files
import com.welape.markio.platform.mayHoldFiles
import com.welape.markio.shell.Act
import com.welape.markio.text.Span
import com.welape.markio.text.TextEdit
import com.welape.markio.text.TextKey
import kotlin.math.abs
import kotlin.math.max
import kotlin.math.min
import kotlin.math.round

/** 一张纸。文字、光标、输入法、选区、放大镜都是系统的，这里只把它们接到编辑器上。外面要套一层 [PageScroller]。 */
@SuppressLint("ViewConstructor", "AppCompatCustomView")
class PageView(context: Context, val editor: Editor) : EditText(context), Surface {
    /** 收到一张图：粘贴的、输入法发的。拖进来的什么文件都有。 */
    var takeImage: (Uri) -> Unit = {}

    /** 从哪里看到哪里，从这张纸的顶上算起。只画看得见的。 */
    var window: () -> IntRange = { 0..height }
    private var art: LineArt? = null
    private var drawn = 0f..0f

    /** 上面的栏、下面的键盘各盖住多少。 */
    private var covered = 0 to 0
    private var target: PageTarget? = null
    private var isReady = false

    /** 上一次改完，字还在输入法手里。 */
    private var wasComposing = false

    /** 只能看：选字、复制、点链接照常，别的都不动。 */
    private var isLocked = false

    init {
        setEditableFactory(PageText.Maker)
        background = null
        gravity = Gravity.TOP or Gravity.START
        inputType = WORDS
        imeOptions = EditorInfo.IME_FLAG_NO_FULLSCREEN or EditorInfo.IME_FLAG_NO_EXTRACT_UI
        importantForAutofill = IMPORTANT_FOR_AUTOFILL_NO
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) importantForContentCapture = IMPORTANT_FOR_CONTENT_CAPTURE_NO
        setType()
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) textCursorDrawable = Caret()
        customSelectionActionModeCallback = LinkMenu()
        customInsertionActionModeCallback = LinkMenu()
        ViewCompat.setOnReceiveContentListener(this, IMAGES) { _, content ->
            val (images, rest) = content.partition { it.uri != null }.let { it.first to it.second }
            images?.clip?.let(::take)
            rest.takeIf { !isLocked }
        }
        addTextChangedListener(object : TextWatcher {
            override fun beforeTextChanged(text: CharSequence, start: Int, count: Int, after: Int) = Unit
            private var gone: Span? = null
            override fun onTextChanged(text: CharSequence, start: Int, before: Int, count: Int) {
                gone = if (before > 0) Span(start, start + count) else null
                editor.heard(start, before, text.substring(start, start + count), wasComposing)
            }

            override fun afterTextChanged(text: Editable) {
                gone?.let { (text as? PageText)?.sweep(it.start, it.end) }
                wasComposing = isComposing
                editor.textChanged()
            }
        })
        isReady = true
        editor.surface = this
    }

    fun lock(isLocked: Boolean) {
        if (isLocked == this.isLocked) return
        this.isLocked = isLocked
        // 没有管按键的，系统的菜单里就没有剪切和粘贴，键盘打什么都不收。
        if (isLocked) keyListener = null else inputType = WORDS
        isCursorVisible = !isLocked
        showSoftInputOnFocus = !isLocked
        if (isLocked) context.getSystemService(InputMethodManager::class.java)?.hideSoftInputFromWindow(windowToken, 0)
        editor.write(isFocused)
    }

    /** 系统照它决定能不能选字，锁着的时候也要能选。 */
    override fun onCheckIsTextEditor() = true

    /** 换过字体、宽度以后，系统在这里从头排一遍。 */
    override fun onMeasure(width: Int, height: Int) = (editableText as? PageText)?.layOut { super.onMeasure(width, height) } ?: super.onMeasure(width, height)

    // region 编辑器要的

    override val words: CharSequence get() = editableText
    override val selection: Span
        get() {
            val (start, end) = selectionStart to selectionEnd
            return if (start < 0 || end < 0) Span.at(0) else Span(min(start, end), max(start, end))
        }
    override val isComposing get() = BaseInputConnection.getComposingSpanStart(editableText) >= 0

    override fun renew(text: PageText, select: Span) {
        text.layOut { setText(text, BufferType.EDITABLE) }
        setSelection(select.start, select.end)
        drawn = 0f..0f
    }

    override fun rewrite(edits: List<TextEdit>, select: Span) {
        val text = editableText
        // 输入法手里还有没定下来的字，先定下来，改完请它重新读一遍。
        val wasComposing = edits.isNotEmpty() && isComposing
        if (wasComposing) BaseInputConnection.removeComposingSpans(text)
        beginBatchEdit()
        for (edit in edits) text.replace(edit.range.start, edit.range.end, edit.text)
        if (select != selection) setSelection(min(select.start, text.length), min(select.end, text.length))
        endBatchEdit()
        if (wasComposing) context.getSystemService(InputMethodManager::class.java)?.restartInput(this)
    }

    override fun restyle(work: (Spannable) -> Unit) {
        val height = layout?.height
        (editableText as? PageText)?.restyle(work) ?: return
        if (layout?.height != height) requestLayout()
        invalidate()
    }

    override fun fit(page: PageStyle) {
        art = LineArt(page, editor.pictures::sight, editor.pictures::alpha)
        keepingPicked { dress(page) }
        pad()
    }

    /** 上下被栏和键盘盖住多少。末尾多留一截，最后一行能翻到屏幕中间来写。 */
    fun cover(top: Int, bottom: Int) {
        if (covered == top to bottom) return
        covered = top to bottom
        pad()
        // 键盘上来、收回去，露着的地方变了。
        editor.hold()
    }

    private fun pad() {
        val page = editor.page
        val side = page.margin.toInt()
        // 专注的时候，最后一行也要能停在那么高的地方。
        val rest = max(page.dp(96f), resources.displayMetrics.heightPixels * if (editor.model.sight.isFocusing) 0.6f else 0.4f).toInt()
        keepingPicked { setPadding(side, covered.first + page.top.toInt(), side, covered.second + rest) }
    }

    /**
     * 丢了焦点、换了字号和边距，系统都会收起选字的菜单，顺手把选中的收成一个光标。
     *
     * 人没有动它，还照原来的选着：问的时候带的就是这几个字，收掉了，发出去的就成了整篇。
     */
    private inline fun keepingPicked(work: () -> Unit) {
        val was = selection
        work()
        if (!was.isEmpty && selection.isEmpty) setSelection(was.start, was.end)
    }

    override fun redraw() = invalidate()

    override fun show(range: Span, isTop: Boolean) {
        // 还没排好的，排好了再翻。先前记着要停的地方不算了。
        if (!isPlaced) return Unit.also { waiting = null; coming = { show(range, isTop) } }
        post {
            val layout = layout ?: return@post
            val (first, last) = layout.getLineForOffset(range.start) to layout.getLineForOffset(range.end)
            // 第一行就一直翻到顶，连上面的空白也露出来。
            (parent as? PageScroller)?.show(if (first == 0) 0 else layout.getLineTop(first) + totalPaddingTop, layout.getLineBottom(last) + totalPaddingTop, isTop)
        }
    }

    override fun smoothJump(range: Span, isTop: Boolean) {
        if (!isPlaced) return Unit.also { waiting = null; coming = { smoothJump(range, isTop) } }
        post {
            val layout = layout ?: return@post
            val clampedStart = range.start.coerceIn(0, layout.text.length)
            val clampedEnd = range.end.coerceIn(clampedStart, layout.text.length)
            val (first, last) = layout.getLineForOffset(clampedStart) to layout.getLineForOffset(clampedEnd)
            (parent as? PageScroller)?.smoothJump(if (first == 0) 0 else layout.getLineTop(first) + totalPaddingTop, layout.getLineBottom(last) + totalPaddingTop, isTop)
        }
    }

    override fun cancelJump() {
        (parent as? PageScroller)?.cancelGlide()
        setFlash(null, 0f)
    }

    override fun finish() {
        if (!isComposing) return
        BaseInputConnection.removeComposingSpans(editableText)
        wasComposing = false
        context.getSystemService(InputMethodManager::class.java)?.restartInput(this)
    }

    override fun grab(isTyping: Boolean) {
        requestFocus()
        if (isTyping && !isLocked) context.getSystemService(InputMethodManager::class.java)?.showSoftInput(this, 0)
    }

    override fun respace() = pad()

    override fun hold() {
        post {
            val layout = layout
            // 刚换过边距，排好了再摆。
            if (layout == null || !isPlaced) return@post Unit.also { coming = ::hold }
            val line = layout.getLineForOffset(selectionEnd.coerceAtLeast(0))
            (parent as? PageScroller)?.hold((layout.getLineTop(line) + layout.getLineBottom(line)) / 2 + totalPaddingTop)
        }
    }

    /** 还没有大小的时候要停到哪里，排好了照着放。 */
    private var waiting: Perch? = null
    private var coming: (() -> Unit)? = null
    private val isPlaced get() = layout != null && ((parent as? PageScroller)?.height ?: 0) > 0

    override var perch: Perch
        get() = waiting ?: layout?.let { layout ->
            val y = window().first + covered.first - totalPaddingTop
            val start = editableText.line(layout.getLineStart(layout.getLineForVertical(y))).start
            val (top, bottom) = edges(start)
            Perch(start, ((y - top).toFloat() / max(1, bottom - top)).coerceIn(0f, 1f))
        } ?: Perch()
        set(new) {
            if (!isPlaced) return Unit.also { waiting = new }
            waiting = null
            val (top, bottom) = edges(min(new.place, editableText.length))
            (parent as? PageScroller)?.jump(if (new.place == 0 && new.part == 0f) 0 else (top + (bottom - top) * new.part).toInt() + totalPaddingTop - covered.first)
        }

    /** 从这个字开始的一段，顶在哪里、底在哪里。 */
    private fun edges(start: Int): Pair<Int, Int> {
        val range = editableText.line(start)
        return layout.getLineTop(layout.getLineForOffset(range.start)) to layout.getLineBottom(layout.getLineForOffset(max(range.start, range.end - 1)))
    }

    /** 有了大小，等着要翻的翻过去。 */
    fun settled() {
        if (!isPlaced) return
        waiting?.let { perch = it }
        coming?.let { coming = null; it() }
    }

    private var shown: Span? = null
    private var hits = emptyList<Span>()
    private var hit = -1
    private var flashRange: Span? = null
    private var flashAlpha = 0f
    private val markInk = Paint(Paint.ANTI_ALIAS_FLAG)
    private val markPath = Path()

    override fun mark(hits: List<Span>, now: Int) {
        this.hits = hits
        hit = now
        invalidate()
    }

    override fun setFlash(range: Span?, alpha: Float) {
        flashRange = range
        flashAlpha = alpha.coerceIn(0f, 1f)
        invalidate()
    }

    /** 找到的地方，一行一块；以及跳转落点的 `Use.Mark` 闪亮（标题和待办亮整行）。 */
    private fun marks(canvas: Canvas, layout: Layout, from: Float, to: Float) {
        if (hits.isNotEmpty()) {
            val seen = Span(layout.getLineStart(layout.getLineForVertical(from.toInt())), layout.getLineEnd(layout.getLineForVertical(to.toInt())))
            eachMark(hits, hit, seen) { range, isNow ->
                if (range.end <= layout.text.length) for (line in layout.getLineForOffset(range.start)..layout.getLineForOffset(range.end)) {
                    val start = max(range.start, layout.getLineStart(line))
                    val end = min(range.end, layout.getLineEnd(line))
                    if (start >= end) continue
                    markPath.rewind()
                    layout.getSelectionPath(start, end, markPath)
                    val box = RectF().also { markPath.computeBounds(it, true) }
                    val size = editableText.row(start)?.look?.size ?: editor.page.size
                    val middle = layout.getLineBaseline(line) - PageStyle.middle(size)
                    if (box.width() > 0) mark(canvas, RectF(box.left, middle - size * 0.72f, box.right, middle + size * 0.72f), isNow, markInk, editor.page.color(Use.Accent), editor.page.density)
                }
            }
        }
        val flash = flashRange ?: return
        if (flashAlpha <= 0f || layout.text.isEmpty()) return
        val at = flash.start.coerceIn(0, layout.text.length)
        val rowLook = editableText.row(at)?.look
        val isHeading = rowLook?.kind is PaintKind.Heading
        val isTask = rowLook?.bullet is LineLook.Bullet.Task
        val isWholeLine = flash.isEmpty || isHeading || isTask
        val density = editor.page.density
        val baseColor = editor.page.color(Use.Mark) and 0xFFFFFF
        val fillAlpha = (0x7A * flashAlpha).toInt().coerceIn(0, 255)
        val strokeAlpha = (0xC8 * flashAlpha).toInt().coerceIn(0, 255)
        if (isWholeLine) {
            val para = editableText.line(at)
            val firstLine = layout.getLineForOffset(para.start.coerceIn(0, layout.text.length))
            val lastLine = layout.getLineForOffset(max(para.start, para.end - 1).coerceIn(0, layout.text.length))
            val edge = rowLook?.edge ?: 0f
            val box = RectF(
                edge - 2 * density,
                layout.getLineTop(firstLine).toFloat(),
                editor.page.width + 2 * density,
                layout.getLineBottom(lastLine).toFloat(),
            )
            drawFlashBox(canvas, box, baseColor, fillAlpha, strokeAlpha, density)
        } else {
            val endPos = flash.end.coerceIn(at, layout.text.length)
            for (line in layout.getLineForOffset(at)..layout.getLineForOffset(endPos)) {
                val s = max(at, layout.getLineStart(line))
                val e = min(endPos, layout.getLineEnd(line))
                if (s >= e) continue
                markPath.rewind()
                layout.getSelectionPath(s, e, markPath)
                val box = RectF().also { markPath.computeBounds(it, true) }
                val size = editableText.row(s)?.look?.size ?: editor.page.size
                val middle = layout.getLineBaseline(line) - PageStyle.middle(size)
                if (box.width() > 0) {
                    val rect = RectF(box.left - 2 * density, middle - size * 0.72f, box.right + 2 * density, middle + size * 0.72f)
                    drawFlashBox(canvas, rect, baseColor, fillAlpha, strokeAlpha, density)
                }
            }
        }
    }

    private fun drawFlashBox(canvas: Canvas, box: RectF, baseRgb: Int, fillAlpha: Int, strokeAlpha: Int, density: Float) {
        val r = 4 * density
        markInk.style = Paint.Style.FILL
        markInk.color = baseRgb or (fillAlpha shl 24)
        canvas.drawRoundRect(box, r, r, markInk)
        markInk.style = Paint.Style.STROKE
        markInk.strokeWidth = 1f * density
        markInk.color = baseRgb or (strokeAlpha shl 24)
        canvas.drawRoundRect(box, r, r, markInk)
        markInk.style = Paint.Style.FILL
    }

    override val caretBox: RectF?
        get() {
            val layout = layout ?: return null
            val at = selectionEnd.coerceAtLeast(0)
            val line = layout.getLineForOffset(at)
            val (left, top) = IntArray(2).also(::getLocationInWindow)
            val x = left + totalPaddingLeft + layout.getPrimaryHorizontal(at)
            return RectF(x, (top + totalPaddingTop + layout.getLineTop(line)).toFloat(), x, (top + totalPaddingTop + layout.getLineBottom(line)).toFloat())
        }

    /** 光标那一行的底在这张纸上多高的地方，还没排好是负的。 */
    val caretBottom get() = layout?.let { it.getLineBottom(it.getLineForOffset(selectionEnd.coerceAtLeast(0))) + totalPaddingTop } ?: -1

    override val seat get() = layout?.let { it.getLineStart(it.getLineForVertical(window().first + covered.first - totalPaddingTop)) } ?: 0

    // endregion

    // region 画

    override fun onDraw(canvas: Canvas) {
        val layout = layout
        val art = art
        if (layout == null || art == null) return super.onDraw(canvas)
        val seen = window()
        val spare = (seen.last - seen.first) / 2f
        drawn = seen.first - spare..seen.last + spare
        val from = drawn.start - totalPaddingTop
        val to = drawn.endInclusive - totalPaddingTop
        canvas.save()
        // 这张纸和整篇一样高，不说一声，系统会把看不见的也全画一遍。
        canvas.clipRect(0f, max(0f, drawn.start), width.toFloat(), drawn.endInclusive)
        canvas.save()
        canvas.translate(totalPaddingLeft.toFloat(), totalPaddingTop.toFloat())
        art.under(canvas, layout, from, to)
        canvas.restore()
        super.onDraw(canvas)
        canvas.save()
        canvas.translate(totalPaddingLeft.toFloat(), totalPaddingTop.toFloat())
        marks(canvas, layout, from, to)
        art.over(canvas, layout, from, to)
        dim(canvas, layout)
        canvas.restore()
        canvas.restore()
    }

    private val veil = Paint()

    /** 专注的时候，正在写的那一段以外的，蒙上一层纸的颜色。 */
    private fun dim(canvas: Canvas, layout: Layout) {
        val passage = editor.passage?.takeIf { it.end <= layout.text.length } ?: return
        veil.color = editor.page.color(Use.Page) and 0xFFFFFF or (0xB3 shl 24)
        val left = -totalPaddingLeft.toFloat()
        val top = layout.getLineTop(layout.getLineForOffset(passage.start)).toFloat()
        val bottom = layout.getLineBottom(layout.getLineForOffset(max(passage.start, passage.end - 1))).toFloat()
        canvas.drawRect(left, -totalPaddingTop.toFloat(), left + width, top, veil)
        canvas.drawRect(left, bottom, left + width, height.toFloat(), veil)
    }

    /** 滑出画过的那一段了，再画。 */
    fun scrolled() {
        val seen = window()
        if (seen.first < drawn.start && drawn.start > 0 || seen.last > drawn.endInclusive && drawn.endInclusive < height) invalidate()
    }

    /** 光标照字的大小画，不照行高画：行距宽、段前空得多的时候，不会比字高出一截。 */
    private inner class Caret : Drawable() {
        private val ink = Paint()
        override fun getIntrinsicWidth() = editor.page.dp(2f).toInt()
        override fun draw(canvas: Canvas) {
            val layout = layout ?: return
            val page = editor.page
            val at = selectionEnd.coerceAtLeast(0)
            val line = layout.getLineForOffset(at)
            val row = editableText.row(at) ?: editableText.row(at - 1).takeIf { editableText.getOrNull(at - 1) != '\n' }
            val size = row?.look?.size ?: page.size
            val middle = if (row == null) layout.getLineTop(line) + page.lineHeight / 2 else layout.getLineBaseline(line) - PageStyle.middle(size)
            ink.color = page.color(Use.Accent)
            val top = round(middle - size * 0.64f)
            canvas.drawRect(bounds.left.toFloat(), top, bounds.left + page.dp(2f), top + round(size * 1.28f), ink)
        }

        override fun setAlpha(alpha: Int) = Unit
        override fun setColorFilter(filter: ColorFilter?) = Unit
        @Deprecated("系统还在问") override fun getOpacity() = PixelFormat.TRANSLUCENT
    }

    // endregion

    // region 打字

    override fun onSelectionChanged(start: Int, end: Int) {
        super.onSelectionChanged(start, end)
        // 系统在构造的时候就会叫一次，那时还什么都没有。
        @Suppress("SENSELESS_COMPARISON")
        if (!isReady || editor == null) return
        editor.selectionChanged()
        // 换了一段，淡的地方跟着换。
        if (editor.passage != shown) { shown = editor.passage; invalidate() }
    }

    override fun onAttachedToWindow() {
        super.onAttachedToWindow()
        editor.ready(Side.Page)
        if (!editor.isFresh) return
        editor.isFresh = false
        post {
            requestFocus()
            setSelection(length())
            context.getSystemService(InputMethodManager::class.java).showSoftInput(this, 0)
        }
    }

    override fun onFocusChanged(isFocused: Boolean, direction: Int, from: Rect?) {
        // 点回正文的，接着就换到点的地方了。
        keepingPicked { super.onFocusChanged(isFocused, direction, from) }
        if (isReady) editor.write(isFocused)
    }

    override fun onCreateInputConnection(info: EditorInfo): InputConnection? {
        val keys = super.onCreateInputConnection(info)?.takeIf { !isLocked } ?: return null
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) return Keys(keys)
        // 安卓 12 起系统自己会说收不收图，老的要替它说，键盘里的图才发得进来。
        EditorInfoCompat.setContentMimeTypes(info, IMAGES)
        return Keys(InputConnectionCompat.createWrapper(this, keys, info))
    }

    /** 软键盘的回车和退格不走按键，走这里。 */
    private inner class Keys(inner: InputConnection) : InputConnectionWrapper(inner, true) {
        override fun commitText(text: CharSequence, position: Int): Boolean {
            if (text.toString() == "\n") {
                finishComposingText()
                if (editor.choosing.choose(Choosing.Step.Accept) || editor.press(TextKey.Enter)) return true
            }
            if (!isComposing && text.length == 1 && editor.typePaired(text.toString())) return true
            return super.commitText(text, position)
        }

        override fun finishComposingText(): Boolean {
            wasComposing = false
            return super.finishComposingText()
        }

        /** 删字从哪两头算起：正拼着的几个字不算在里面，系统也是这么数的。 */
        private val edges: Span get() {
            val composing = listOf(BaseInputConnection.getComposingSpanStart(editableText), BaseInputConnection.getComposingSpanEnd(editableText)).filter { it >= 0 }
            return Span((composing + selection.start).min(), (composing + selection.end).max())
        }

        override fun deleteSurroundingText(before: Int, after: Int) = isBackspace(before, after) || delete(before, after)

        override fun deleteSurroundingTextInCodePoints(before: Int, after: Int): Boolean {
            if (isBackspace(before, after)) return true
            val (text, edge) = editableText to edges
            // 一个表情占两个，先数清是几个字，再照一样的规矩删。
            fun at(from: Int, count: Int, none: Int) = try { Character.offsetByCodePoints(text, from, count) } catch (_: IndexOutOfBoundsException) { none }
            return delete(edge.start - at(edge.start, -before, 0), at(edge.end, after, text.length) - edge.end)
        }

        /** 换行写成两个字的，别只删掉半个。 */
        private fun delete(before: Int, after: Int): Boolean {
            val (start, end) = edges
            return super.deleteSurroundingText(if (editableText.isInBreak(start - before)) before + 1 else before, if (editableText.isInBreak(end + after)) after + 1 else after)
        }

        private fun isBackspace(before: Int, after: Int) = before == 1 && after == 0 && !isComposing && selection.isEmpty && (editor.backspacePair() || editor.press(TextKey.Backspace))
    }

    /** 刚拿来挑了一样的那个键。还按着没松开的，不能再当成打字。 */
    private var picked = 0

    override fun onKeyDown(code: Int, event: KeyEvent): Boolean {
        if (event.repeatCount > 0 && code == picked) return true
        picked = 0
        val key = when (code) {
            KeyEvent.KEYCODE_ENTER, KeyEvent.KEYCODE_NUMPAD_ENTER -> TextKey.Enter
            KeyEvent.KEYCODE_DEL -> TextKey.Backspace
            KeyEvent.KEYCODE_TAB -> if (event.isShiftPressed) TextKey.BackTab else TextKey.Tab
            else -> null
        }
        if (!event.isCtrlPressed && !event.isAltPressed && !event.isShiftPressed && !isComposing && editor.choosing.offers.isNotEmpty()) when (code) {
            KeyEvent.KEYCODE_DPAD_UP -> return editor.choosing.choose(Choosing.Step.Up)
            KeyEvent.KEYCODE_DPAD_DOWN -> return editor.choosing.choose(Choosing.Step.Down)
            KeyEvent.KEYCODE_ENTER, KeyEvent.KEYCODE_NUMPAD_ENTER, KeyEvent.KEYCODE_TAB -> return editor.choosing.choose(Choosing.Step.Accept).also { if (it) picked = code }
            KeyEvent.KEYCODE_ESCAPE -> return editor.choosing.choose(Choosing.Step.Cancel)
        }
        if (key != null && !isLocked && !event.isCtrlPressed && !event.isAltPressed) {
            if (key == TextKey.Backspace && selection.isEmpty && !isComposing && editor.backspacePair()) return true
            if (editor.press(key)) return true
            // Tab 不拿来换焦点。
            if (key == TextKey.Tab) editableText.replace(selection.start, selection.end, "\t")
            if (key == TextKey.Tab || key == TextKey.BackTab) return true
        }
        val ch = if (!isLocked && !isComposing && !event.isCtrlPressed && !event.isAltPressed) event.unicodeChar else 0
        if (ch > 0 && editor.typePaired(ch.toChar().toString())) return true
        return super.onKeyDown(code, event).also { if (event.isFromSource(InputDevice.SOURCE_KEYBOARD) && code in ARROWS) editor.hold() }
    }

    override fun onKeyShortcut(code: Int, event: KeyEvent): Boolean {
        if (Act.typed(editor, event)) return true
        return super.onKeyShortcut(code, event)
    }

    override fun onTextContextMenuItem(id: Int): Boolean = when (id) {
        android.R.id.undo -> true.also { editor.undo() }
        android.R.id.redo -> true.also { editor.redoStep() }
        android.R.id.copy -> super.onTextContextMenuItem(id).also { editor.copyRawSelection(context) }
        android.R.id.cut -> {
            val sel = selection
            val raw = if (!sel.isEmpty && sel.end <= editor.draft.text.length) editor.draft.text.substring(sel.start, sel.end) else null
            super.onTextContextMenuItem(id).also {
                if (raw != null) {
                    context.getSystemService(android.content.ClipboardManager::class.java)
                        ?.setPrimaryClip(ClipData.newPlainText(RAW_MD_CLIP_LABEL, raw))
                }
            }
        }
        // 只要字，别处带来的字体颜色不要；表里贴 TSV 自动铺开，带 HTML 自动转 Markdown，本应用拷来的保留原文。
        android.R.id.paste -> image()?.let(::take) != null || editor.pasteSmart(context, plainOnly = false) || super.onTextContextMenuItem(android.R.id.pasteAsPlainText)
        android.R.id.pasteAsPlainText -> editor.pasteSmart(context, plainOnly = true) || super.onTextContextMenuItem(id)
        else -> super.onTextContextMenuItem(id)
    }

    /** 剪贴板里的图，没有就是空的。 */
    private fun image(): ClipData? {
        val board = context.getSystemService(android.content.ClipboardManager::class.java)
        val isImage = board?.primaryClipDescription?.let { it.hasMimeType(IMAGES[0]) && !it.hasMimeType(ClipDescription.MIMETYPE_TEXT_PLAIN) } == true
        return if (isImage) board.primaryClip else null
    }

    /** 从别的应用拖文件进来：放在松手的地方。拖的是字，照系统的来。 */
    override fun onDragEvent(event: DragEvent): Boolean {
        val isTaking = !isLocked && !editor.card.isLoose && event.clipDescription?.mayHoldFiles() == true
        if (event.action != DragEvent.ACTION_DROP || !isTaking || event.files.isEmpty()) return super.onDragEvent(event) || isTaking && event.action != DragEvent.ACTION_DROP
        // 权限跟着这一屏走，读完也不用急着还。
        generateSequence(context) { (it as? ContextWrapper)?.baseContext }.filterIsInstance<Activity>().firstOrNull()?.requestDragAndDropPermissions(event)
        requestFocus()
        setSelection(getOffsetForPosition(event.x, event.y))
        event.files.forEach(takeImage)
        return true
    }

    private fun take(images: ClipData) {
        if (!isLocked) for (at in 0 until images.itemCount) images.getItemAt(at).uri?.let(takeImage)
    }

    // endregion

    // region 念给读屏的、交给系统的

    private val spoken: CharSequence get() = editableText.let { Cloak.cover(it, Cloak.folded(it)) }

    override fun onInitializeAccessibilityNodeInfo(info: AccessibilityNodeInfo) {
        super.onInitializeAccessibilityNodeInfo(info)
        info.text = spoken
    }

    override fun onPopulateAccessibilityEvent(event: AccessibilityEvent) {
        super.onPopulateAccessibilityEvent(event)
        val secrets = Cloak.folded(editableText).ifEmpty { return }
        val whole = Cloak.cover(editableText, secrets)
        event.text.replaceAll { if (it.length == whole.length) whole else it }
        // 改之前的那一份也带着账号，位置又对不上了，干脆不给。
        event.beforeText = null
    }

    /** 系统助手来看屏幕上有什么的时候。 */
    override fun onProvideStructure(structure: ViewStructure) {
        super.onProvideStructure(structure)
        structure.text = spoken
    }

    // endregion

    // region 点

    private var down = 0f to 0f

    /** 按住一张图不放是要改它的原文；按住双链是预览卡片；按住左边留白是段落块操作。 */
    private val press = Runnable {
        when (val now = target) {
            is PageTarget.Show -> {
                target = PageTarget.Done
                performHapticFeedback(HapticFeedbackConstants.LONG_PRESS)
                editor.enter(now.place)
            }
            is PageTarget.To -> if (!now.goal.isExternal) {
                target = PageTarget.Done
                performHapticFeedback(HapticFeedbackConstants.LONG_PRESS)
                editor.previewGoal(now.goal)
            }
            is PageTarget.Margin -> {
                target = PageTarget.Done
                performHapticFeedback(HapticFeedbackConstants.LONG_PRESS)
                editor.openBlockMenu(now.place)
            }
            else -> Unit
        }
    }

    @SuppressLint("ClickableViewAccessibility")
    override fun onTouchEvent(event: MotionEvent): Boolean {
        when (event.actionMasked) {
            MotionEvent.ACTION_DOWN -> {
                target = target(event.x, event.y)
                down = event.x to event.y
                if (target is PageTarget.Show && event.buttonState == MotionEvent.BUTTON_SECONDARY) {
                    val show = target as PageTarget.Show
                    val picTarget = editableText.row(show.place)?.look?.picture?.target
                    target = null
                    if (picTarget != null) {
                        editor.openImageOptions(picTarget, show.place)
                        return true
                    }
                }
                if (target is PageTarget.Show || (target is PageTarget.To && !(target as PageTarget.To).goal.isExternal) || target is PageTarget.Margin) {
                    postDelayed(press, ViewConfiguration.getLongPressTimeout().toLong())
                }
                // 点方框不是要把光标放过去，更不是要选字。
                if (target != null && target !is PageTarget.Margin) return true
            }
            MotionEvent.ACTION_MOVE, MotionEvent.ACTION_CANCEL, MotionEvent.ACTION_UP -> {
                val now = target ?: return super.onTouchEvent(event)
                val slop = ViewConfiguration.get(context).scaledTouchSlop
                val isStill = abs(event.x - down.first) < slop && abs(event.y - down.second) < slop
                if (event.actionMasked != MotionEvent.ACTION_MOVE || !isStill) removeCallbacks(press)
                if (event.actionMasked == MotionEvent.ACTION_CANCEL || !isStill) target = null
                if (now is PageTarget.Margin) {
                    if (event.actionMasked == MotionEvent.ACTION_UP) target = null
                    return super.onTouchEvent(event)
                }
                if (event.actionMasked == MotionEvent.ACTION_UP) {
                    target = null
                    if (isStill) hit(now)
                }
                return true
            }
        }
        return super.onTouchEvent(event)
    }

    private fun hit(target: PageTarget) {
        playSoundEffect(SoundEffectConstants.CLICK)
        when (target) {
            is PageTarget.Box -> editor.check(target.place)
            is PageTarget.To -> editor.follow(target.goal)
            is PageTarget.Ink -> editor.write(target.path)
            is PageTarget.Later -> editor.pictures.toggleFetch(target.target) { editor.model.trouble = it }
            is PageTarget.Show -> editor.enlarge(target.exhibit, target.place)
            is PageTarget.Margin, PageTarget.Done -> Unit
        }
    }

    private fun target(x: Float, y: Float): PageTarget? {
        val layout = layout ?: return null
        val (left, top) = x - totalPaddingLeft to y - totalPaddingTop
        if (top < 0 || top > layout.height) return null
        val line = layout.getLineForVertical(top.toInt())
        val start = editableText.line(layout.getLineStart(line)).start
        val look = editableText.row(start)?.look ?: return null
        val first = layout.getLineForOffset(start)
        if (look.bullet is LineLook.Bullet.Task && !isLocked) {
            val box = art?.box(look, layout.getLineBaseline(first).toFloat()) ?: return null
            box.inset(-editor.page.dp(10f), -(editor.page.dp(48f) - box.height()) / 2)
            if (box.contains(left, top)) return PageTarget.Box(start)
        }
        if (!isLocked && left < -editor.page.dp(2f)) return PageTarget.Margin(start)
        look.picture?.let { if (it.isInk && !isLocked && top < layout.getLineTop(first) + it.height && left < look.indent + it.width) return PageTarget.Ink(it.target) }
        // 还没取下来的附件，点一下就去取，再点一下停下。
        if (look.isFolded && look.picture?.isLater == true && art?.box(look, layout.getLineTop(first).toFloat(), layout.getLineBottom(first).toFloat())?.contains(left, top) == true) {
            return PageTarget.Later(look.picture.target)
        }
        // 露着原文的是在写它，点了还是放光标。
        if (look.isFolded && art?.box(look, layout.getLineTop(first).toFloat(), layout.getLineBottom(first).toFloat())?.contains(left, top) == true) editor.exhibit(look)?.let { return PageTarget.Show(it, start) }
        if (look.isFolded || left < layout.getLineLeft(line) || left > layout.getLineRight(line)) return null
        // 正在写的时候点链接，是要改它。
        if (isFocused && !isLocked) return null
        return goal(layout.getOffsetForHorizontal(line, left))?.let(PageTarget::To)
    }

    private fun goal(at: Int): Goal? = editableText.getSpans(at, at, Leads::class.java).firstOrNull()?.goal

    /** 写着的时候想打开链接、排字样、改块，都直接合进系统自己的选字菜单，不另画第二条叠在一起。 */
    private inner class LinkMenu : ActionMode.Callback {
        override fun onCreateActionMode(mode: ActionMode, menu: Menu) = true
        override fun onPrepareActionMode(mode: ActionMode, menu: Menu): Boolean {
            var isNew = false
            fun put(id: Int, name: String, isOn: Boolean) {
                if (isOn == (menu.findItem(id) != null)) return
                if (isOn) menu.add(Menu.NONE, id, 0, name) else menu.removeItem(id)
                isNew = true
            }
            val currentGoal = goal(selectionStart)
            val hasPicked = !selection.isEmpty && !isLocked
            put(OPEN, "打开链接", currentGoal != null)
            put(PREVIEW_LINK, "预览双链", currentGoal != null && !currentGoal.isExternal)
            put(EDIT_LINK, "编辑链接…", !isLocked && editor.linkAt(selectionStart) != null)
            put(FMT_BOLD, "加粗", hasPicked)
            put(FMT_ITALIC, "强调", hasPicked)
            put(FMT_UNDERLINE, "下划线", hasPicked)
            put(FMT_MARK, "划重点", hasPicked)
            put(FMT_CODE, "代码", hasPicked)
            put(FMT_LINK, "加链接", hasPicked && currentGoal == null)
            put(FMT_STRIKE, "删除线", hasPicked)
            put(BLOCK_MENU, "这一段…", !isLocked)
            val picTarget = editableText.row(selectionStart)?.look?.picture?.target
            put(IMG_OPTS, "图片大小…", picTarget != null)
            put(TITLE, "改标题，链接跟着改…", !isLocked && editor.heading >= 0)
            put(LARGE, "放大看", editor.exhibit(selectionStart) != null)
            for ((id, name, isOn) in editor.model.aide.offers(editor, selection)) put(id, name, isOn)
            return isNew
        }

        override fun onActionItemClicked(mode: ActionMode, item: MenuItem): Boolean {
            when (item.itemId) {
                TITLE -> return true.also { mode.finish(); editor.model.ask = AppModel.Ask.Retitle }
                LARGE -> return true.also { mode.finish(); editor.exhibit(selectionStart)?.let { editor.enlarge(it, selectionStart) } }
                PREVIEW_LINK -> return true.also { val g = goal(selectionStart); mode.finish(); if (g != null) editor.previewGoal(g) }
                EDIT_LINK -> return true.also { val pos = selectionStart; mode.finish(); editor.editLink(pos) }
                BLOCK_MENU -> return true.also { val pos = selectionStart; mode.finish(); editor.openBlockMenu(pos) }
                IMG_OPTS -> return true.also {
                    val pos = selectionStart
                    val pic = editableText.row(pos)?.look?.picture?.target
                    mode.finish()
                    if (pic != null) editor.openImageOptions(pic, pos)
                }
                FMT_BOLD -> return true.also { mode.finish(); editor.press(TextKey.Strong) }
                FMT_ITALIC -> return true.also { mode.finish(); editor.press(TextKey.Emphasis) }
                FMT_UNDERLINE -> return true.also { mode.finish(); editor.toggleUnderline() }
                FMT_MARK -> return true.also { mode.finish(); editor.press(TextKey.Highlight) }
                FMT_CODE -> return true.also { mode.finish(); editor.press(TextKey.Code) }
                FMT_LINK -> return true.also { mode.finish(); editor.press(TextKey.Link) }
                FMT_STRIKE -> return true.also { mode.finish(); editor.press(TextKey.Strike) }
            }
            // 收起菜单，选中的就没了，先拿走。
            if (editor.model.aide.pick(item.itemId, editor, selection)) return true.also { mode.finish() }
            if (item.itemId != OPEN) return false
            goal(selectionStart)?.let(editor.follow)
            mode.finish()
            return true
        }

        override fun onDestroyActionMode(mode: ActionMode) = Unit
    }

    // endregion

    private companion object {
        const val WORDS = InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_FLAG_MULTI_LINE or InputType.TYPE_TEXT_FLAG_CAP_SENTENCES
        val IMAGES = arrayOf("image/*")
        val ARROWS = setOf(KeyEvent.KEYCODE_DPAD_UP, KeyEvent.KEYCODE_DPAD_DOWN, KeyEvent.KEYCODE_DPAD_LEFT, KeyEvent.KEYCODE_DPAD_RIGHT, KeyEvent.KEYCODE_MOVE_HOME, KeyEvent.KEYCODE_MOVE_END)
        const val OPEN = 0x6d6b01
        const val TITLE = 0x6d6b03
        const val LARGE = 0x6d6b04
        const val PREVIEW_LINK = 0x6d6b05
        const val EDIT_LINK = 0x6d6b06
        const val BLOCK_MENU = 0x6d6b07
        const val IMG_OPTS = 0x6d6b08
        const val FMT_BOLD = 0x6d6b10
        const val FMT_ITALIC = 0x6d6b11
        const val FMT_UNDERLINE = 0x6d6b12
        const val FMT_MARK = 0x6d6b13
        const val FMT_CODE = 0x6d6b14
        const val FMT_LINK = 0x6d6b15
        const val FMT_STRIKE = 0x6d6b16
    }
}

/** 排字的规矩。 */
internal fun TextView.setType() {
    includeFontPadding = false
    breakStrategy = LineBreaker.BREAK_STRATEGY_SIMPLE
    hyphenationFrequency = Layout.HYPHENATION_FREQUENCY_NONE
    // 句号、逗号、后引号不许跑到行首。
    if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) lineBreakStyle = LineBreakConfig.LINE_BREAK_STYLE_STRICT
}

/** 字体、字号、颜色换成这个版面的。 */
internal fun TextView.dress(page: PageStyle) {
    // 篇末空着的那一行没有字可以挂样子，系统照这个字号给它高度，所以字号要大到正好是一行。
    paint.typeface = page.text()
    val natural = paint.apply { textSize = page.size }.fontMetricsInt.let { it.descent - it.ascent }
    setTextSize(android.util.TypedValue.COMPLEX_UNIT_PX, page.size * page.lineHeight / max(1, natural))
    typeface = page.text()
    setTextColor(page.color(Use.Ink))
    highlightColor = page.color(Use.Sel)
    if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
        for (handle in listOfNotNull(textSelectHandle, textSelectHandleLeft, textSelectHandleRight)) handle.mutate().setTint(page.color(Use.Accent))
    }
}

/** 点到了什么。 */
private sealed interface PageTarget {
    /** 任务前面的方框，这一行从第几个字开始。 */
    data class Box(val place: Int) : PageTarget
    data class To(val goal: Goal) : PageTarget
    data class Ink(val path: String) : PageTarget
    data class Later(val target: String) : PageTarget

    /** 画出来的图、图表、缩小了的公式，原文从第几个字开始。 */
    data class Show(val exhibit: Exhibit, val place: Int) : PageTarget

    /** 左边留白处长按调出段落块操作。 */
    data class Margin(val place: Int) : PageTarget

    /** 按住的时候已经算数了，抬手不用再管。 */
    data object Done : PageTarget
}
