package com.welape.markio.code

import com.welape.markio.text.Folding
import com.welape.markio.text.LineIndex
import com.welape.markio.text.Span
import com.welape.markio.text.Units

/** 能折的一节：标题那一行从哪里开始，藏起来的最后一行从哪里开始。记着是第几个字，前面改了就跟着挪。 */
data class Section(val start: Int, val last: Int)

/** 哪几节能折、哪几节折着，和因此看不见的是哪几行。 */
class Folds {
    var all = emptyList<Section>(); private set

    /** 折着的几节，各从第几个字开始。大的里面可以还有小的。 */
    var shut = emptySet<Int>(); private set

    /** 看不见的几段行号，互不重叠，从前往后。 */
    var veils = emptyList<IntRange>(); private set

    fun know(found: List<Section>, lines: LineIndex) {
        all = found
        set(shut.filterTo(HashSet()) { start -> found.any { it.start == start } }, lines)
    }

    fun set(new: Set<Int>, lines: LineIndex) {
        shut = new
        val out = ArrayList<IntRange>()
        for (one in all) if (one.start in new) {
            val range = lines.line(one.start) + 1..lines.line(one.last)
            if (range.first > (out.lastOrNull()?.last ?: -1)) out += range
        }
        veils = out
    }

    /** 改了几处以后跟上。`old` 是改之前的行号。改到藏着的字上，那一节就打开。 */
    fun move(moves: Moves, old: List<Span>, lines: LineIndex) {
        if (all.isEmpty()) return
        val open = shut.filterIndexed { at, _ -> moves.touches(old[at]) }.toSet()
        val left = shut - open
        val next = HashSet<Int>()
        all = all.mapNotNull { one ->
            val start = moves.line(one.start) ?: return@mapNotNull null
            val last = moves.line(one.last)?.takeIf { it > start } ?: return@mapNotNull null
            if (one.start in left) next += start
            Section(start, last)
        }
        set(next, lines)
    }

    /** 每一节藏着的是哪些字，次序和 [shut] 一样。改字之前先问好。 */
    fun hidden(lines: LineIndex): List<Span> = shut.map { start ->
        val one = all.first { it.start == start }
        Span(lines.range(lines.line(one.start)).end, lines.range(lines.line(one.last)).end)
    }

    private fun veil(line: Int): IntRange? {
        var low = 0
        var high = veils.size
        while (low < high) {
            val middle = (low + high) / 2
            if (veils[middle].last < line) low = middle + 1 else high = middle
        }
        return veils.getOrNull(low)?.takeIf { line in it }
    }

    fun isHidden(line: Int) = veil(line) != null

    /** 藏着的就换成管着它的那一行。 */
    fun shown(line: Int) = veil(line)?.let { it.first - 1 } ?: line
    fun next(line: Int) = (line + 1).let { next -> veil(next)?.let { it.last + 1 } ?: next }
    fun previous(line: Int) = shown(line - 1)

    fun section(start: Int): Section? = all.binarySearchBy(start) { it.start }.let { if (it >= 0) all[it] else null }

    companion object {
        /** 后台数。`lines` 是这一份字自己的。 */
        fun find(text: Units, lines: LineIndex, language: String?, check: () -> Unit) =
            Folding.all(text, lines, language, check).map { Section(lines.start(it.line), lines.start(it.last)) }
    }
}
