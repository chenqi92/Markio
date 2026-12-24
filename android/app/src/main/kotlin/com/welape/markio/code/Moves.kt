package com.welape.markio.code

import com.welape.markio.text.Span
import com.welape.markio.text.TextEdit

/** 几处改动。原来的位置，改完在哪里。 */
class Moves(edits: List<TextEdit>) {
    private val all = edits.sortedBy { it.range.start }

    /** 在哪里就跟着哪里的字走。里面的字被换掉了，就停在换过的后面。`isAfter` 是正好在这里插进字时，让它们排在前面。 */
    fun place(at: Int, isAfter: Boolean = false): Int {
        var shift = 0
        for ((range, text) in all) {
            if (at < range.start || at == range.start && (range.length > 0 || !isAfter)) break
            if (at < range.end) return range.start + shift + text.length
            shift += text.length - range.length
        }
        return at + shift
    }

    fun span(old: Span) = place(old.start).let { Span(it, maxOf(it, place(old.end))) }

    /** 从这里开始的一行还在不在，在的话现在从哪里开始。 */
    fun line(start: Int): Int? {
        // 前面那个换行没了，这一行就接到上一行去了。
        for ((range, text) in all) if (range.start < start && start <= range.end && !(range.end == start && text.endsWith('\n'))) return null
        return place(start, isAfter = all.any { (range, text) -> range.isEmpty && range.start == start && text.endsWith('\n') })
    }

    fun touches(range: Span) = all.any { (own, _) -> own.start < range.end && own.end > range.start || own.isEmpty && own.start > range.start && own.start < range.end }
    val isEmpty get() = all.isEmpty()
}
