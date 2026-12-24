package com.welape.markio.text

/** 一次改动。几处从前往后排，位置都按改之前的算。 */
internal data class Step(
    val patches: List<Patch>,
    /** 改之前、改之后光标都在哪里。空的是没说，就放在最后一处改动的后面。 */
    val before: List<Span> = emptyList(),
    val after: List<Span> = emptyList(),
) {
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
                after, before,
            )
        }

    /** 给界面照着改的：从后往前排。 */
    val edits: List<TextEdit> get() = patches.asReversed().map { TextEdit(Span(it.at, it.end), it.new) }

    /** 改完以后光标都在哪里。 */
    val carets: List<Span> get() = after.ifEmpty { listOf(Span.at(inverse.patches.lastOrNull()?.end ?: 0)) }

    /** 占多少地方。 */
    val weight: Int get() = patches.sumOf { it.old.length + it.new.length }

    /** 接着打的字并进来，几个光标就一处接一处。有一处碰不到一起就是空的。 */
    fun join(next: Step): Step? {
        if (patches.size != next.patches.size) return null
        val joined = ArrayList<Patch>(patches.size)
        var shift = 0
        var edge = 0
        patches.forEachIndexed { index, last ->
            val patch = next.patches[index]
            val start = last.at + shift
            val end = start + last.new.length
            // 往前删到上一处里面去了，也分不清是谁的。
            if (patch.at < edge || patch.at > end || patch.end < start) return null
            val grown = last.new.length - last.old.length
            if (index + 1 < patches.size && patch.end > patches[index + 1].at + shift + grown) return null
            val before = maxOf(0, start - patch.at)
            val after = maxOf(0, patch.end - end)
            val old = patch.old.take(before) + last.old + patch.old.takeLast(after)
            val new = last.new.take(maxOf(0, patch.at - start)) + patch.new + last.new.takeLast(maxOf(0, end - patch.end))
            joined.add(Patch(last.at - before, old, new))
            shift += grown
            edge = maxOf(end, patch.end)
        }
        return Step(joined, before, next.after)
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
            // 一个字再长也有个头，明显超过的不用拆开来数。
            val isLong = maxOf(old.length, new.length) > MOST * 8
            val a = if (isLong) listOf(old) else Graphemes.split(old)
            val b = if (isLong) listOf(new) else Graphemes.split(new)
            val isWhole = isLong || a.isEmpty() || b.isEmpty() || maxOf(a.size, b.size) > MOST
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
