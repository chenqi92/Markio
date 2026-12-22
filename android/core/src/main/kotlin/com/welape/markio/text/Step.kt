package com.welape.markio.text

/** 一次改动。几处从前往后排，位置都按改之前的算。 */
internal data class Step(val patches: List<Patch>) {
    data class Patch(val at: Int, val old: String, val new: String) {
        val end: Int get() = at + old.length
    }

    /** 改回去要怎么改。 */
    val inverse: Step
        get() {
            var shift = 0
            return Step(
                patches.map { patch ->
                    Patch(patch.at + shift, patch.new, patch.old).also { shift += patch.new.length - patch.old.length }
                },
            )
        }

    /** 给界面照着改的：从后往前排。 */
    val edits: List<TextEdit> get() = patches.asReversed().map { TextEdit(Span(it.at, it.end), it.new) }

    /** 改完以后，光标放在最后一处的后面。 */
    val caret: Span get() = Span.at(inverse.patches.lastOrNull()?.end ?: 0)

    /** 接着打的字并进来。碰不到一起就是空的。 */
    fun join(next: Patch): Step? {
        val last = patches.singleOrNull() ?: return null
        val end = last.at + last.new.length
        if (next.at > end || next.end < last.at) return null
        val before = maxOf(0, last.at - next.at)
        val after = maxOf(0, next.end - end)
        val old = next.old.take(before) + last.old + next.old.takeLast(after)
        val new = last.new.take(maxOf(0, next.at - last.at)) + next.new + last.new.takeLast(maxOf(0, end - next.end))
        return Step(listOf(Patch(minOf(last.at, next.at), old, new)))
    }

    companion object {
        /** 两处之间至少隔这么多个没变的字才算两处，不然一句话会被拆得零零碎碎。 */
        private const val APART = 3

        /** 逐字比的耗时随长度涨得快，超过这么多字就整块换。 */
        private const val MOST = 3000

        /** 从 `old` 到 `new` 的最小改动：先一行行地比，变了的几行里再一个字一个字地比。 */
        fun between(old: String, new: String): Step {
            val a = lines(old)
            val b = lines(new)
            val patches = ArrayList<Patch>()
            var at = 0
            var line = 0
            for (change in Diff.changes(a, b)) {
                while (line < change.old.start) at += a[line++].length
                val gone = join(a, change.old)
                closely(gone, join(b, change.new), at, patches)
                line = change.old.end
                at += gone.length
            }
            return Step(patches)
        }

        /** 含换行符。 */
        private fun lines(text: String): List<String> {
            val out = ArrayList<String>()
            var start = 0
            while (start < text.length) {
                val end = text.indexOf('\n', start).let { if (it < 0) text.length else it + 1 }
                out.add(text.substring(start, end))
                start = end
            }
            return out
        }

        private fun join(parts: List<String>, range: Span): String = parts.subList(range.start, range.end).joinToString("")

        private fun closely(old: String, new: String, start: Int, out: ArrayList<Patch>) {
            val a = Graphemes.split(old)
            val b = Graphemes.split(new)
            val isWhole = a.isEmpty() || b.isEmpty() || maxOf(a.size, b.size) > MOST
            val changes = if (isWhole) listOf(Diff.Change(Span(0, a.size), Span(0, b.size))) else merged(Diff.changes(a, b), a)
            var at = 0
            var place = start
            for (change in changes) {
                while (at < change.old.start) place += a[at++].length
                val gone = join(a, change.old)
                out.add(Patch(place, gone, join(b, change.new)))
                place += gone.length
                at = change.old.end
            }
        }

        private fun merged(changes: List<Diff.Change>, old: List<String>): List<Diff.Change> {
            val out = ArrayList<Diff.Change>()
            for (change in changes) {
                val last = out.lastOrNull()
                val isNear = last != null && change.old.start - last.old.end < APART &&
                    old.subList(last.old.end, change.old.start).none { isLineEnd(it[0]) }
                if (last != null && isNear) {
                    out[out.size - 1] = Diff.Change(Span(last.old.start, change.old.end), Span(last.new.start, change.new.end))
                } else {
                    out.add(change)
                }
            }
            return out
        }

        private fun isLineEnd(unit: Char): Boolean = unit in '\n'..'\r' || unit == '\u0085' || unit == '\u2028' || unit == '\u2029'
    }
}
