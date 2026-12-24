package com.welape.markio.code

import com.welape.markio.text.LineIndex
import com.welape.markio.text.Span
import com.welape.markio.text.TextEdit
import com.welape.markio.text.Units
import java.util.TreeMap

/** 带书签的几行。记着各从哪里开始，前面的字多了少了就跟着挪；那一行写着什么也记着，整行挪走了靠它找。 */
class Flags {
    private var all = TreeMap<Int, String>()
    val starts: Set<Int> get() = all.keys
    val isEmpty get() = all.isEmpty()

    private fun words(line: Int, lines: LineIndex, text: Units) = text.string(lines.range(line)).trimEnd('\n', '\r')

    /** 加上，有了就去掉。 */
    fun toggle(line: Int, lines: LineIndex, text: Units) {
        val start = lines.start(line)
        if (all.remove(start) == null) all[start] = words(line, lines, text)
    }

    fun clear() = all.clear()

    /** 从 `here` 那一行往下、往上的头一个，到底了绕回去。 */
    fun next(here: Int, isBack: Boolean): Int? = if (isBack) all.lowerKey(here) ?: all.keys.lastOrNull() else all.higherKey(here) ?: all.keys.firstOrNull()

    /** 改过几处。`lines`、`text` 是改完以后的。 */
    fun move(edits: List<TextEdit>, lines: LineIndex, text: Units) {
        if (all.isEmpty()) return
        val sorted = edits.sortedBy { it.range.start }
        val moves = Moves(edits)
        val next = TreeMap<Int, String>()
        fun put(line: Int) { next[lines.start(line)] = words(line, lines, text) }
        for ((start, words) in all) {
            val end = start + words.length
            val own = sorted.firstOrNull { it.range.end > start }
            // 只换了这一行里的字，还是这一行。
            if (own == null || own.range.start > start || own.range.end < end || own.range == Span(start, end)) {
                // 正好在行首插进整行，它往下让。
                val isPushed = sorted.any { it.range.isEmpty && it.range.start == start && it.text.endsWith('\n') }
                put(lines.line(minOf(moves.place(start, isAfter = isPushed), text.count)))
                continue
            }
            // 整行换过了：换上去的里面有一样的一行，就是它挪了地方；没有，那一行就是没了。
            val last = moves.place(own.range.end, isAfter = true)
            val found = (lines.line(last - own.text.length)..lines.line(last)).firstOrNull { lines.start(it) !in next && words(it, lines, text) == words }
            if (found != null) put(found)
        }
        all = next
    }
}
