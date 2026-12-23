package com.welape.markio.editor

import android.annotation.SuppressLint
import android.content.ClipDescription
import android.content.Context
import android.graphics.Canvas
import android.graphics.ColorFilter
import android.graphics.Paint
import android.graphics.PixelFormat
import android.graphics.Rect
import android.graphics.drawable.Drawable
import android.graphics.text.LineBreakConfig
import android.net.Uri
import android.os.Build
import android.text.Editable
import android.text.InputType
import android.text.Spannable
import android.text.TextWatcher
import android.view.ActionMode
import android.view.KeyEvent
import android.view.Menu
import android.view.MenuItem
import android.view.MotionEvent
import android.view.ViewConfiguration
import android.view.inputmethod.BaseInputConnection
import android.view.inputmethod.EditorInfo
import android.view.inputmethod.InputConnection
import android.view.inputmethod.InputConnectionWrapper
import android.view.inputmethod.InputMethodManager
import android.widget.EditText
import androidx.core.view.ViewCompat
import com.welape.markio.design.Use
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
    /** 收到一张图：粘贴的、输入法发的、拖进来的。 */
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

    init {
        setEditableFactory(PageText.Maker)
        background = null
        gravity = android.view.Gravity.TOP or android.view.Gravity.START
        includeFontPadding = false
        inputType = InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_FLAG_MULTI_LINE or InputType.TYPE_TEXT_FLAG_CAP_SENTENCES
        imeOptions = EditorInfo.IME_FLAG_NO_FULLSCREEN or EditorInfo.IME_FLAG_NO_EXTRACT_UI
        importantForAutofill = IMPORTANT_FOR_AUTOFILL_NO
        breakStrategy = android.graphics.text.LineBreaker.BREAK_STRATEGY_SIMPLE
        hyphenationFrequency = android.text.Layout.HYPHENATION_FREQUENCY_NONE
        // 句号、逗号、后引号不许跑到行首。
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) lineBreakStyle = LineBreakConfig.LINE_BREAK_STYLE_STRICT
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) textCursorDrawable = Caret()
        customSelectionActionModeCallback = LinkMenu()
        customInsertionActionModeCallback = LinkMenu()
        ViewCompat.setOnReceiveContentListener(this, arrayOf("image/*")) { _, content ->
            val (images, rest) = content.partition { it.uri != null }.let { it.first to it.second }
            images?.clip?.let { clip -> for (at in 0 until clip.itemCount) clip.getItemAt(at).uri?.let(takeImage) }
            rest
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
        art = LineArt(page, editor.pictures::sight)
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
        pad()
    }

    /** 上下被栏和键盘盖住多少。末尾多留一截，最后一行能翻到屏幕中间来写。 */
    fun cover(top: Int, bottom: Int) {
        if (covered == top to bottom) return
        covered = top to bottom
        pad()
    }

    private fun pad() {
        val page = editor.page
        val side = page.margin.toInt()
        val rest = max(page.dp(96f), resources.displayMetrics.heightPixels * 0.4f).toInt()
        setPadding(side, covered.first + page.top.toInt(), side, covered.second + rest)
    }

    override fun redraw() = invalidate()

    override fun show(range: Span) {
        post {
            val layout = layout ?: return@post
            val (first, last) = layout.getLineForOffset(range.start) to layout.getLineForOffset(range.end)
            (parent as? PageScroller)?.show(layout.getLineTop(first) + totalPaddingTop, layout.getLineBottom(last) + totalPaddingTop)
        }
    }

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
        art.over(canvas, layout, from, to)
        canvas.restore()
        canvas.restore()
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
        if (isReady && editor != null) editor.selectionChanged()
    }

    override fun onAttachedToWindow() {
        super.onAttachedToWindow()
        if (!editor.isFresh) return
        editor.isFresh = false
        post {
            requestFocus()
            setSelection(length())
            context.getSystemService(InputMethodManager::class.java).showSoftInput(this, 0)
        }
    }

    override fun onFocusChanged(isFocused: Boolean, direction: Int, from: Rect?) {
        super.onFocusChanged(isFocused, direction, from)
        if (isReady) editor.write(isFocused)
    }

    override fun onCreateInputConnection(info: EditorInfo): InputConnection? = super.onCreateInputConnection(info)?.let(::Keys)

    /** 软键盘的回车和退格不走按键，走这里。 */
    private inner class Keys(inner: InputConnection) : InputConnectionWrapper(inner, true) {
        override fun commitText(text: CharSequence, position: Int): Boolean {
            if (text.toString() == "\n") {
                finishComposingText()
                if (editor.press(TextKey.Enter)) return true
            }
            return super.commitText(text, position)
        }

        override fun finishComposingText(): Boolean {
            wasComposing = false
            return super.finishComposingText()
        }

        override fun deleteSurroundingText(before: Int, after: Int) = isBackspace(before, after) || super.deleteSurroundingText(before, after)
        override fun deleteSurroundingTextInCodePoints(before: Int, after: Int) = isBackspace(before, after) || super.deleteSurroundingTextInCodePoints(before, after)

        private fun isBackspace(before: Int, after: Int) = before == 1 && after == 0 && !isComposing && selection.isEmpty && editor.press(TextKey.Backspace)
    }

    override fun onKeyDown(code: Int, event: KeyEvent): Boolean {
        val key = when (code) {
            KeyEvent.KEYCODE_ENTER, KeyEvent.KEYCODE_NUMPAD_ENTER -> TextKey.Enter
            KeyEvent.KEYCODE_DEL -> TextKey.Backspace
            KeyEvent.KEYCODE_TAB -> if (event.isShiftPressed) TextKey.BackTab else TextKey.Tab
            else -> null
        }
        if (key != null && !event.isCtrlPressed && !event.isAltPressed) {
            if (editor.press(key)) return true
            // Tab 不拿来换焦点。
            if (key == TextKey.Tab) editableText.replace(selection.start, selection.end, "\t")
            if (key == TextKey.Tab || key == TextKey.BackTab) return true
        }
        return super.onKeyDown(code, event)
    }

    override fun onKeyShortcut(code: Int, event: KeyEvent): Boolean {
        val isShift = event.isShiftPressed
        if (code == KeyEvent.KEYCODE_Z) return true.also { if (isShift) editor.redoStep() else editor.undo() }
        if (code == KeyEvent.KEYCODE_Y) return true.also { editor.redoStep() }
        val item = FormatItem.all.firstOrNull { it.key == code && it.isShift == isShift && it.isAlt == event.isAltPressed }
        if (item != null) return true.also { editor.press(item.does) }
        return super.onKeyShortcut(code, event)
    }

    override fun onTextContextMenuItem(id: Int): Boolean = when (id) {
        android.R.id.undo -> true.also { editor.undo() }
        android.R.id.redo -> true.also { editor.redoStep() }
        // 只要字，别处带来的字体颜色不要。图照样收。
        android.R.id.paste -> super.onTextContextMenuItem(if (hasImage()) id else android.R.id.pasteAsPlainText)
        else -> super.onTextContextMenuItem(id)
    }

    private fun hasImage(): Boolean {
        val board = context.getSystemService(android.content.ClipboardManager::class.java)
        return board?.primaryClipDescription?.let { it.hasMimeType("image/*") && !it.hasMimeType(ClipDescription.MIMETYPE_TEXT_PLAIN) } == true
    }

    // endregion

    // region 点

    private var down = 0f to 0f

    @SuppressLint("ClickableViewAccessibility")
    override fun onTouchEvent(event: MotionEvent): Boolean {
        when (event.actionMasked) {
            MotionEvent.ACTION_DOWN -> {
                target = target(event.x, event.y)
                down = event.x to event.y
                // 点方框不是要把光标放过去，更不是要选字。
                if (target != null) return true
            }
            MotionEvent.ACTION_MOVE, MotionEvent.ACTION_CANCEL, MotionEvent.ACTION_UP -> {
                val now = target ?: return super.onTouchEvent(event)
                val slop = ViewConfiguration.get(context).scaledTouchSlop
                val isStill = abs(event.x - down.first) < slop && abs(event.y - down.second) < slop
                if (event.actionMasked == MotionEvent.ACTION_CANCEL || !isStill) target = null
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
        playSoundEffect(android.view.SoundEffectConstants.CLICK)
        when (target) {
            is PageTarget.Box -> editor.check(target.place)
            is PageTarget.To -> editor.follow(target.goal)
            is PageTarget.Ink -> editor.write(target.path)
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
        if (look.bullet is LineLook.Bullet.Task) {
            val box = art?.box(look, layout.getLineBaseline(first).toFloat()) ?: return null
            box.inset(-editor.page.dp(10f), -(editor.page.dp(48f) - box.height()) / 2)
            if (box.contains(left, top)) return PageTarget.Box(start)
        }
        look.picture?.let { if (it.isInk && top < layout.getLineTop(first) + it.height && left < look.indent + it.width) return PageTarget.Ink(it.target) }
        if (look.isFolded || left < layout.getLineLeft(line) || left > layout.getLineRight(line)) return null
        // 正在写的时候点链接，是要改它。
        if (isFocused) return null
        return goal(layout.getOffsetForHorizontal(line, left))?.let(PageTarget::To)
    }

    private fun goal(at: Int): Goal? = editableText.getSpans(at, at, Leads::class.java).firstOrNull()?.goal

    /** 写着的时候想打开链接，从菜单里走。 */
    private inner class LinkMenu : ActionMode.Callback {
        override fun onCreateActionMode(mode: ActionMode, menu: Menu) = true
        override fun onPrepareActionMode(mode: ActionMode, menu: Menu): Boolean {
            val has = goal(selectionStart) != null
            if (has == (menu.findItem(OPEN) != null)) return false
            if (has) menu.add(Menu.NONE, OPEN, 0, "打开链接") else menu.removeItem(OPEN)
            return true
        }

        override fun onActionItemClicked(mode: ActionMode, item: MenuItem): Boolean {
            if (item.itemId != OPEN) return false
            goal(selectionStart)?.let(editor.follow)
            mode.finish()
            return true
        }

        override fun onDestroyActionMode(mode: ActionMode) = Unit
    }

    // endregion

    private companion object {
        const val OPEN = 0x6d6b01
    }
}

/** 点到了什么。 */
private sealed interface PageTarget {
    /** 任务前面的方框，这一行从第几个字开始。 */
    data class Box(val place: Int) : PageTarget
    data class To(val goal: Goal) : PageTarget
    data class Ink(val path: String) : PageTarget
}
