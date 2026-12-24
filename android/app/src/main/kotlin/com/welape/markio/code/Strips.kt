package com.welape.markio.code

import android.graphics.text.LineBreaker
import android.text.SpannableString
import android.text.Spanned
import android.text.StaticLayout
import android.text.TextDirectionHeuristics
import android.text.style.ForegroundColorSpan
import android.text.style.TabStopSpan
import com.welape.markio.text.LineIndex
import com.welape.markio.text.Span
import com.welape.markio.text.Units
import kotlin.math.min

/** 第几行的第几截。太长的一行切成几截来排，几兆字的一行也不用整行排完才看得见。 */
data class Bit(val line: Int, val part: Int = 0) : Comparable<Bit> {
    override fun compareTo(other: Bit) = compareValuesBy(this, other, Bit::line, Bit::part)
}

/** 排好的一截。`from` 是从这一行的第几个字开始。 */
internal class Strip(val words: SpannableString, val layout: StaticLayout, val from: Int, lineHeight: Int) {
    val height = layout.lineCount * lineHeight
}

/** 只排看得见的几十行，排过的留着，改了哪行重排哪行。 */
internal class Strips {
    private var kept = HashMap<Bit, Strip>()
    private var style: CodeStyle? = null
    private var width = 0

    /** 不折行的时候，见过的最宽一行。 */
    var widest = 0f; private set

    fun use(style: CodeStyle, width: Int) {
        if (style == this.style && (width == this.width || !style.isWrapped)) return
        this.style = style
        this.width = width
        clear()
    }

    fun clear() { kept.clear(); widest = 0f }

    /** 一行里的字，不算换行。 */
    fun content(line: Int, text: Units, lines: LineIndex): Span {
        val range = lines.range(line)
        var end = range.end
        while (end > range.start && (text[end - 1] == '\n' || text[end - 1] == '\r')) end--
        return Span(range.start, end)
    }

    fun parts(content: Span) = if (content.length <= PART) 1 else (content.length + PART - 1) / PART
    fun part(content: Span, at: Int) = min((at - content.start) / PART, parts(content) - 1).coerceAtLeast(0)

    /** 第几截是哪几个字。一对半个字不切开。 */
    private fun cut(content: Span, part: Int, text: Units): Span {
        fun edge(at: Int) = if (at >= content.end) content.end else if (at > content.start && text[at].isLowSurrogate()) at - 1 else at
        return Span(edge(content.start + part * PART), edge(content.start + (part + 1) * PART))
    }

    fun strip(bit: Bit, text: Units, lines: LineIndex, ink: (Span, SpannableString) -> Unit): Strip = kept.getOrPut(bit) {
        val style = style!!
        val content = content(bit.line, text, lines)
        val range = cut(content, bit.part, text)
        val words = SpannableString(text.string(range))
        val isLong = parts(content) > 1
        val room = if (style.isWrapped || isLong) width else ENDLESS
        if ('\t' in words) {
            val tab = style.cell * CodeStyle.TAB
            for (stop in 1..min(400, (room / tab).toInt() + 1)) words.setSpan(TabStopSpan.Standard((stop * tab).toInt()), 0, words.length, Spanned.SPAN_INCLUSIVE_INCLUSIVE)
        }
        ink(range, words)
        val layout = StaticLayout.Builder.obtain(words, 0, words.length, style.paint, room).setIncludePad(false).setTextDirection(TextDirectionHeuristics.LTR)
            .setLineSpacing((style.lineHeight - style.natural).toFloat(), 1f).setBreakStrategy(LineBreaker.BREAK_STRATEGY_SIMPLE).build()
        if (room == ENDLESS) widest = maxOf(widest, layout.getLineWidth(0))
        Strip(words, layout, range.start - content.start, style.lineHeight)
    }

    /** `first` 到 `last` 行改过了，后面的整个挪 `shift` 行。 */
    fun edited(first: Int, last: Int, shift: Int) {
        val next = HashMap<Bit, Strip>()
        for ((bit, strip) in kept) if (bit.line < first) next[bit] = strip else if (bit.line > last) next[bit.copy(line = bit.line + shift)] = strip
        kept = next
    }

    /** 看不见的太多了就丢掉。 */
    fun trim(seen: ClosedRange<Bit>) { if (kept.size > 400) kept.keys.retainAll { it in seen } }

    /** 颜色变了，字没变，不用重排。 */
    fun repaint(range: IntRange, text: Units, lines: LineIndex, ink: (Span, SpannableString) -> Unit) {
        for ((bit, strip) in kept) if (bit.line in range) {
            for (old in strip.words.getSpans(0, strip.words.length, ForegroundColorSpan::class.java)) strip.words.removeSpan(old)
            val start = lines.start(bit.line) + strip.from
            ink(Span(start, start + strip.words.length), strip.words)
        }
    }

    private companion object {
        const val PART = 2_000
        const val ENDLESS = 1 shl 20
    }
}
