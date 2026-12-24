package com.welape.markio.code

import android.content.ClipData
import android.content.ClipboardManager
import android.graphics.Matrix
import android.os.Bundle
import android.text.InputType
import android.view.KeyCharacterMap
import android.view.KeyEvent
import android.view.inputmethod.BaseInputConnection
import android.view.inputmethod.CursorAnchorInfo
import android.view.inputmethod.EditorInfo
import android.view.inputmethod.ExtractedText
import android.view.inputmethod.ExtractedTextRequest
import android.view.inputmethod.InputConnection
import android.view.inputmethod.InputMethodManager
import androidx.core.view.inputmethod.EditorInfoCompat
import com.welape.markio.shell.Act
import com.welape.markio.text.CaretAction
import com.welape.markio.text.CaretStep
import com.welape.markio.text.Span
import kotlin.math.max
import kotlin.math.min

/** 源码那一面怎么收字：输入法、外接键盘、菜单里的拷贝粘贴。字都不经过系统的 Editable，几十兆的文件打字也不用抄一遍。 */
internal class CodeKeys(private val view: CodeView) {
    private val imm get() = view.context.getSystemService(InputMethodManager::class.java)
    private val text get() = view.text

    /** 输入法说“先别告诉我”的有几层。 */
    private var depth = 0
    private var isBehind = false

    /** 告诉过输入法什么。只有测试听。 */
    internal var told: ((Span, Span?) -> Unit)? = null

    /** 要一直看着整段文字的老输入法，和要知道光标在屏幕哪里的。 */
    private var watching: ExtractedTextRequest? = null
    private var isFollowing = false

    fun connect(info: EditorInfo): InputConnection {
        info.inputType = InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_FLAG_MULTI_LINE or InputType.TYPE_TEXT_FLAG_NO_SUGGESTIONS
        info.imeOptions = EditorInfo.IME_FLAG_NO_FULLSCREEN or EditorInfo.IME_FLAG_NO_EXTRACT_UI or EditorInfo.IME_ACTION_NONE
        info.initialSelStart = view.select.start
        info.initialSelEnd = view.select.end
        info.initialCapsMode = 0
        val from = max(0, view.select.start - NEAR)
        EditorInfoCompat.setInitialSurroundingSubText(info, text.string(from, min(text.count, view.select.end + NEAR)), from)
        depth = 0
        watching = null
        isFollowing = false
        return Wire()
    }

    /** 光标、字变了。输入法正一口气做几件事的，做完再说。 */
    fun tell() {
        if (depth > 0) return Unit.also { isBehind = true }
        isBehind = false
        val composing = view.composing
        told?.invoke(view.select, composing)
        imm?.updateSelection(view, view.select.start, view.select.end, composing?.start ?: -1, composing?.end ?: -1)
        watching?.let { imm?.updateExtractedText(view, it.token, extracted()) }
        if (isFollowing) follow()
    }

    private fun extracted() = ExtractedText().also {
        val from = max(0, view.select.start - NEAR)
        it.text = text.string(from, min(text.count, view.select.end + NEAR))
        it.startOffset = from
        it.partialStartOffset = -1
        it.partialEndOffset = -1
        it.selectionStart = view.select.start - from
        it.selectionEnd = view.select.end - from
    }

    /** 光标在屏幕的哪里，候选的那一条才跟得上。 */
    private fun follow() {
        val out = CursorAnchorInfo.Builder().setSelectionRange(view.select.start, view.select.end)
        view.composing?.let { out.setComposingText(it.start, text.string(it)) }
        val box = view.box(view.head)
        if (box != null) out.setInsertionMarkerLocation(box.left, box.top, box.top + view.style.base, box.bottom, CursorAnchorInfo.FLAG_HAS_VISIBLE_REGION)
        val at = IntArray(2).also(view::getLocationOnScreen)
        imm?.updateCursorAnchorInfo(view, out.setMatrix(Matrix().apply { setTranslate(at[0].toFloat(), at[1].toFloat()) }).build())
    }

    private fun replace(range: Span, new: String, isSameWord: Boolean, caret: Int) {
        view.editor.type(range, new, isSameWord)
        view.select(caret.coerceIn(0, text.count), caret.coerceIn(0, text.count), isShown = true)
    }

    /** 一口气做完再告诉输入法。做到一半的样子它看见了，会以为正拼着的词没了。 */
    private fun once(work: () -> Unit): Boolean {
        depth++
        try {
            work()
        } finally {
            depth--
        }
        if (depth == 0 && isBehind) tell()
        return true
    }

    private inner class Wire : BaseInputConnection(view, true) {
        /** 正写着的那几个字，没有就是选中的。 */
        private val room get() = view.composing ?: view.select

        /** 照输入法说的停在新字的前面还是后面。 */
        private fun after(start: Int, length: Int, position: Int) = if (position > 0) start + length + position - 1 else start + position

        override fun commitText(words: CharSequence, position: Int) = once {
            // 剪贴板那一条贴进来的，换行照这一篇的来。
            val new = "$words".let { if (it.length > 1 && '\n' in it) view.editor.fitted(it) else it }
            // 回车、成对的括号有自己的规矩，拼音选定的字照原样放。
            if (view.composing == null && position == 1) {
                if (new == "\n") return@once Unit.also { view.act(CaretAction.Enter) }
                if (new.length == 1 && new[0] in PAIRS) return@once Unit.also { view.act(CaretAction.Type(new)) }
            }
            val range = room
            val isSame = view.composing != null
            view.composing = null
            if (range.isEmpty && new.isEmpty()) tell() else replace(range, new, isSame, after(range.start, new.length, position))
        }

        override fun setComposingText(words: CharSequence, position: Int) = once {
            val new = "$words"
            val range = room
            val isSame = view.composing != null
            if (!(range.isEmpty && new.isEmpty())) view.editor.type(range, new, isSame)
            view.composing = Span(range.start, range.start + new.length).takeIf { !it.isEmpty }
            after(range.start, new.length, position).coerceIn(0, text.count).let { view.select(it, it, isShown = true) }
        }

        override fun setComposingRegion(start: Int, end: Int): Boolean {
            val (from, to) = min(start, end).coerceIn(0, text.count) to max(start, end).coerceIn(0, text.count)
            view.composing = if (from < to) Span(from, to) else null
            view.invalidate()
            tell()
            return true
        }

        override fun finishComposingText(): Boolean {
            if (view.composing != null) { view.composing = null; view.invalidate(); tell() }
            return true
        }

        /** 删字从哪两头算起：正写着的几个字不算在里面。 */
        private val edges get() = view.composing.let { Span(min(view.select.start, it?.start ?: Int.MAX_VALUE), max(view.select.end, it?.end ?: 0)) }

        override fun deleteSurroundingText(before: Int, after: Int) = once {
            if (before == 1 && after == 0 && view.composing == null && view.select.isEmpty) return@once Unit.also { view.act(CaretAction.Delete(CaretStep.LEFT)) }
            val composing = view.composing
            val (from, to) = edges
            val caret = view.carets.all[0]
            var end = min(text.count, to + max(0, after))
            if (isInside(end)) end++
            if (end > to) view.editor.type(Span(to, end), "", false)
            var start = max(0, from - max(0, before))
            if (isInside(start)) start--
            if (start < from) {
                view.editor.type(Span(start, from), "", false)
                view.composing = composing?.shifted(start - from)
                view.select(caret.anchor + start - from, caret.head + start - from, isShown = true)
            } else tell()
        }

        override fun deleteSurroundingTextInCodePoints(before: Int, after: Int): Boolean {
            val (from, to) = edges
            var start = from
            repeat(before) { if (start > 0) start -= if (start > 1 && text[start - 1].isLowSurrogate() && text[start - 2].isHighSurrogate()) 2 else 1 }
            var end = to
            repeat(after) { if (end < text.count) end += if (end + 1 < text.count && text[end].isHighSurrogate() && text[end + 1].isLowSurrogate()) 2 else 1 }
            return deleteSurroundingText(from - start, end - to)
        }

        override fun setSelection(start: Int, end: Int): Boolean {
            if (start !in 0..text.count || end !in 0..text.count) return true
            fun whole(at: Int) = if (isInside(at)) at - 1 else at
            view.select(whole(start), whole(end), isShown = true)
            return true
        }

        /** 在一对半个字、两个字的换行中间，不能从这里拆开。 */
        private fun isInside(at: Int) = at in 1 until text.count && (text[at - 1].isHighSurrogate() && text[at].isLowSurrogate() || text[at - 1] == '\r' && text[at] == '\n')

        override fun getTextBeforeCursor(length: Int, flags: Int) = text.string(max(0, view.select.start - length.coerceIn(0, MOST)), view.select.start)
        override fun getTextAfterCursor(length: Int, flags: Int) = text.string(view.select.end, min(text.count, view.select.end + length.coerceIn(0, MOST)))
        override fun getSelectedText(flags: Int): CharSequence? = view.select.takeIf { !it.isEmpty && it.length <= MOST }?.let(text::string)
        override fun getCursorCapsMode(modes: Int) = 0
        override fun getExtractedText(request: ExtractedTextRequest?, flags: Int): ExtractedText {
            if (request != null && flags and InputConnection.GET_EXTRACTED_TEXT_MONITOR != 0) watching = request
            return extracted()
        }

        override fun beginBatchEdit() = true.also { depth++ }
        override fun endBatchEdit(): Boolean {
            if (depth > 0 && --depth == 0 && isBehind) tell()
            return depth > 0
        }

        override fun performContextMenuAction(id: Int) = menu(id)
        override fun performEditorAction(action: Int) = view.act(CaretAction.Enter)
        override fun performPrivateCommand(action: String?, data: Bundle?) = false
        override fun requestCursorUpdates(mode: Int): Boolean {
            isFollowing = mode and InputConnection.CURSOR_UPDATE_MONITOR != 0
            if (mode and InputConnection.CURSOR_UPDATE_IMMEDIATE != 0) follow()
            return true
        }

        override fun closeConnection() {
            super.closeConnection()
            depth = 0
            watching = null
            isFollowing = false
        }
    }

    // region 菜单

    fun menu(id: Int): Boolean {
        val board = view.context.getSystemService(ClipboardManager::class.java)
        when (id) {
            android.R.id.selectAll -> view.pick(caretsAt(Span(0, text.count)), isShown = false)
            android.R.id.copy, android.R.id.cut -> {
                if (view.select.isEmpty) return false
                val words = text.string(view.select)
                try {
                    board.setPrimaryClip(ClipData.newPlainText(null, words))
                } catch (_: RuntimeException) {
                    // 系统的剪贴板放不下几兆字，说一声，别一声不吭。
                    view.editor.model.trouble = "选中的太多，剪贴板放不下"
                    return true
                }
                if (id == android.R.id.cut && view.isFree) view.act(CaretAction.Delete(CaretStep.LEFT))
            }
            android.R.id.paste, android.R.id.pasteAsPlainText -> {
                if (!view.isFree) return false
                val words = board.primaryClip?.takeIf { it.itemCount > 0 }?.getItemAt(0)?.coerceToText(view.context)?.toString().orEmpty()
                if (words.isNotEmpty()) view.act(CaretAction.Paste(view.editor.fitted(words)))
            }
            android.R.id.undo -> view.editor.undo()
            android.R.id.redo -> view.editor.redoStep()
            else -> return false
        }
        return true
    }

    // endregion

    // region 外接键盘

    fun shortcut(code: Int, event: KeyEvent): Boolean {
        if (Act.typed(view.editor, event)) return true
        if (event.isAltPressed) return false
        when (code) {
            KeyEvent.KEYCODE_A -> menu(android.R.id.selectAll)
            KeyEvent.KEYCODE_C -> menu(android.R.id.copy)
            KeyEvent.KEYCODE_X -> menu(android.R.id.cut)
            KeyEvent.KEYCODE_V -> menu(android.R.id.paste)
            else -> return false
        }
        return true
    }

    /** 按了两下才成一个字的重音，前面那一下。 */
    private var accent = 0

    fun press(code: Int, event: KeyEvent): Boolean {
        val (isShift, isCtrl) = event.isShiftPressed to event.isCtrlPressed
        if (event.isAltPressed && code != KeyEvent.KEYCODE_ENTER && event.unicodeChar == 0) return false
        fun go(step: CaretStep) = view.act(if (isShift) CaretAction.Select(step) else CaretAction.Move(step))
        val step = when (code) {
            KeyEvent.KEYCODE_DPAD_LEFT -> if (isCtrl) CaretStep.WORD_LEFT else CaretStep.LEFT
            KeyEvent.KEYCODE_DPAD_RIGHT -> if (isCtrl) CaretStep.WORD_RIGHT else CaretStep.RIGHT
            KeyEvent.KEYCODE_DPAD_UP -> CaretStep.UP
            KeyEvent.KEYCODE_DPAD_DOWN -> CaretStep.DOWN
            KeyEvent.KEYCODE_MOVE_HOME -> if (isCtrl) CaretStep.TOP else CaretStep.LINE_START
            KeyEvent.KEYCODE_MOVE_END -> if (isCtrl) CaretStep.BOTTOM else CaretStep.LINE_END
            else -> null
        }
        if (step != null) return go(step)
        when (code) {
            KeyEvent.KEYCODE_PAGE_UP -> return true.also { view.page(-1, isShift) }
            KeyEvent.KEYCODE_PAGE_DOWN -> return true.also { view.page(1, isShift) }
        }
        if (!view.isFree) return false
        when (code) {
            KeyEvent.KEYCODE_DEL -> return view.act(CaretAction.Delete(if (isCtrl) CaretStep.WORD_LEFT else CaretStep.LEFT))
            KeyEvent.KEYCODE_FORWARD_DEL -> return view.act(CaretAction.Delete(if (isCtrl) CaretStep.WORD_RIGHT else CaretStep.RIGHT))
            KeyEvent.KEYCODE_ENTER, KeyEvent.KEYCODE_NUMPAD_ENTER -> return if (isCtrl) false else view.act(CaretAction.Enter)
            KeyEvent.KEYCODE_TAB -> return if (isCtrl) false else view.act(if (isShift) CaretAction.BackTab else CaretAction.Tab)
        }
        if (isCtrl || event.isMetaPressed) return false
        val unit = event.unicodeChar
        if (unit and KeyCharacterMap.COMBINING_ACCENT != 0) return true.also { accent = unit and KeyCharacterMap.COMBINING_ACCENT_MASK }
        if (unit == 0 || Character.isISOControl(unit)) return false
        val whole = if (accent != 0) KeyCharacterMap.getDeadChar(accent, unit).takeIf { it != 0 } ?: unit else unit
        accent = 0
        return view.act(CaretAction.Type(String(Character.toChars(whole))))
    }

    // endregion

    private companion object {
        const val PAIRS = "()[]{}\"'`（）「」『』“”‘’《》【】"

        /** 光标前后给输入法多少字，够它联想就行。 */
        const val NEAR = 1_000

        /** 一次最多交出去这么多，再多过不了进程。 */
        const val MOST = 200_000
    }
}
