package com.welape.markio.editor

import android.text.Editable
import android.text.Selection
import android.text.SpanWatcher
import android.text.Spannable
import android.text.SpannableStringBuilder
import android.text.TextWatcher
import android.text.style.ReplacementSpan
import com.welape.markio.text.Span
import kotlin.math.max
import kotlin.math.min

/**
 * 屏幕上的文字。一次给几行换样子，系统只重排一遍。
 *
 * 不这样的话，每挂上一个样子，系统就把那一段从头排一次：一行里有十来个，打一个字要排二三十遍。
 */
class PageText(text: CharSequence) : SpannableStringBuilder(text) {
    private val holds = ArrayList<Hold>()
    private var isRestyling = false
    private var isLayingOut = false

    /**
     * 系统在里面排版。
     *
     * 它见到替换字的样子，就当那一段会画出行外，往后每一帧都重画，长文里光标闪一下也要画完整篇。
     * 收起来的记号什么都不画，所以排版时问起来就说没有。
     */
    fun <T> layOut(work: () -> T): T {
        val was = isLayingOut
        isLayingOut = true
        try {
            return work()
        } finally {
            isLayingOut = was
        }
    }

    /** 换样子，`work` 里只许动 [Own]。返回动过的是哪一段，一个都没动就是空的。 */
    fun restyle(work: (Spannable) -> Unit): Span? {
        if (isRestyling) return null.also { work(this) }
        isRestyling = true
        touched = null
        try {
            work(this)
        } finally {
            isRestyling = false
        }
        val range = touched ?: return null
        val end = min(range.end, length)
        val start = min(range.start, end)
        for (hold in holds.filter { it.isLayout }) hold.onTextChanged(this, start, end - start, end - start)
        return Span(start, end)
    }

    /** 字删光了，样子还空挂在 `start` 到 `end` 之间，取下来。不取的话，下次在这里打字它又长出来。 */
    fun sweep(start: Int, end: Int) {
        val empty = getSpans(start, end, Own::class.java).filter { getSpanStart(it) == getSpanEnd(it) }
        if (empty.isNotEmpty()) restyle { text -> empty.forEach(text::removeSpan) }
    }

    private var touched: Span? = null

    private fun touch(start: Int, end: Int) {
        touched = touched?.let { Span(min(it.start, start), max(it.end, end)) } ?: Span(start, end)
    }

    /** 替系统的排版器和文本框听着：换样子的时候先不告诉它们，最后说一声就好。 */
    private inner class Hold(val watcher: TextWatcher) : TextWatcher by watcher, SpanWatcher {
        val isLayout = watcher.javaClass.name == LAYOUT
        private val spans = watcher as SpanWatcher

        override fun onTextChanged(text: CharSequence, start: Int, before: Int, count: Int) = tell { watcher.onTextChanged(text, start, before, count) }

        override fun onSpanAdded(text: Spannable, what: Any, start: Int, end: Int) =
            if (isHeld(what)) touch(start, end) else tell { spans.onSpanAdded(text, what, start, end) }

        override fun onSpanRemoved(text: Spannable, what: Any, start: Int, end: Int) =
            if (isHeld(what)) touch(start, end) else tell { spans.onSpanRemoved(text, what, start, end) }

        override fun onSpanChanged(text: Spannable, what: Any, oldStart: Int, oldEnd: Int, start: Int, end: Int) {
            if (isHeld(what)) return touch(min(oldStart, start), max(oldEnd, end))
            // 前面多了一个字，后面的样子全被推后一格，系统会一个个来说。改过的那一段它自己会排，别的没有变。
            if (what !is Own || isRestyling) tell { spans.onSpanChanged(text, what, oldStart, oldEnd, start, end) }
        }

        private fun isHeld(what: Any) = isLayout && isRestyling && what is Own
        private fun tell(work: () -> Unit) = if (isLayout) layOut(work) else work()
    }

    // region 系统拿出来的还得是它自己放进去的那个

    private fun real(what: Any?): Any? = if (what != null && isSystem(what.javaClass)) holds.firstOrNull { it.watcher === what } ?: what else what

    override fun setSpan(what: Any?, start: Int, end: Int, flags: Int) {
        // 按 End、输入法挪光标，系统都会停到两个字的换行中间。在那里打的字，存盘以后从中间断开，成了两行。
        if ((what === Selection.SELECTION_START || what === Selection.SELECTION_END) && isInBreak(start)) return super.setSpan(what, start - 1, start - 1, flags)
        if (what is TextWatcher && what is SpanWatcher && isSystem(what.javaClass) && real(what) === what) {
            val hold = Hold(what)
            holds.add(hold)
            return super.setSpan(hold, start, end, flags)
        }
        super.setSpan(real(what), start, end, flags)
    }

    override fun removeSpan(what: Any?) {
        val own = real(what)
        super.removeSpan(own)
        holds.remove(own)
    }

    override fun getSpanStart(what: Any?) = super.getSpanStart(real(what))
    override fun getSpanEnd(what: Any?) = super.getSpanEnd(real(what))
    override fun getSpanFlags(what: Any?) = super.getSpanFlags(real(what))

    @Suppress("UNCHECKED_CAST")
    override fun <T : Any?> getSpans(start: Int, end: Int, kind: Class<T>?): Array<T> {
        if (isLayingOut && kind == ReplacementSpan::class.java) {
            return super.getSpans(start, end, ReplacementSpan::class.java).filter { it !is Folded }.toTypedArray() as Array<T>
        }
        if (kind == null || !isSystem(kind)) return super.getSpans(start, end, kind)
        val found = super.getSpans(start, end, Hold::class.java).filter { kind.isInstance(it.watcher) }
        val out = java.lang.reflect.Array.newInstance(kind, found.size) as Array<Any?>
        for (at in found.indices) out[at] = found[at].watcher
        return out as Array<T>
    }

    override fun nextSpanTransition(start: Int, limit: Int, kind: Class<*>?) =
        super.nextSpanTransition(start, limit, if (kind != null && isSystem(kind)) Hold::class.java else kind)

    // endregion

    /** 系统换文字时照着做一份，还是这一种。 */
    object Maker : Editable.Factory() {
        override fun newEditable(source: CharSequence): Editable = source as? PageText ?: PageText(source)
    }

    private companion object {
        const val LAYOUT = "android.text.DynamicLayout\$ChangeWatcher"
        fun isSystem(kind: Class<*>) = kind.name == LAYOUT || kind.name == "android.widget.TextView\$ChangeWatcher"
    }
}

/** 这里是不是在两个字的换行中间。 */
internal fun CharSequence.isInBreak(at: Int) = at in 1 until length && this[at - 1] == '\r' && this[at] == '\n'
