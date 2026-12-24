package com.welape.markio.text

/** 两份放在一起给人看，哪里不一样。 */
object Compare {
    /** `new` 里要标出来的几段。改动小的只标改过的词，改掉一大半的整行标，只差空白和换行的不标。 */
    fun marks(old: String, new: String): List<Span> {
        val was = old.split('\n')
        val now = new.split('\n')
        val starts = now.runningFold(0) { at, line -> at + line.length + 1 }
        val out = ArrayList<Span>()
        for (change in Merge.changes(was, now)) {
            if (change.new.isEmpty) continue
            val after = now.subList(change.new.start, change.new.end).joinToString("\n")
            val before = was.subList(change.old.start, change.old.end).joinToString("\n")
            for (part in parts(before, after)) solid(after, part).mapTo(out) { it.shifted(starts[change.new.start]) }
        }
        return out
    }

    /** 并在一起看时的一截。 */
    data class Piece(val text: String, val kind: Kind) {
        enum class Kind { SAME, GONE, NEW }
    }

    /** 旧的新的并成一份，照先后：没变的，去掉的，新添的。改动小的只拆改过的词，改掉一大半的先整段旧的再整段新的，不拆碎。 */
    fun merged(old: String, new: String): List<Piece> {
        val out = ArrayList<Piece>()
        fun add(text: String, kind: Piece.Kind) {
            if (text.isEmpty()) return
            if (out.lastOrNull()?.kind == kind) out[out.size - 1] = Piece(out.last().text + text, kind) else out += Piece(text, kind)
        }
        // 一行连着它的换行，接起来才是原样。
        val was = old.split(Regex("(?<=\\n)"))
        val now = new.split(Regex("(?<=\\n)"))
        var (i, j) = 0 to 0
        fun same(until: Int) { while (i < until) { add(was[i], Piece.Kind.SAME); i++; j++ } }
        for (change in Merge.changes(was, now)) {
            same(change.old.start)
            val before = was.subList(change.old.start, change.old.end).joinToString("")
            val after = now.subList(change.new.start, change.new.end).joinToString("")
            val (a, b) = Merge.words(before) to Merge.words(after)
            val parts = Merge.changes(a, b)
            if ((b.size - parts.sumOf { it.new.length }) * 2 < maxOf(a.size, b.size)) { add(before, Piece.Kind.GONE); add(after, Piece.Kind.NEW) } else {
                var at = 0
                for (part in parts) {
                    add(a.subList(at, part.old.start).joinToString(""), Piece.Kind.SAME)
                    add(a.subList(part.old.start, part.old.end).joinToString(""), Piece.Kind.GONE)
                    add(b.subList(part.new.start, part.new.end).joinToString(""), Piece.Kind.NEW)
                    at = part.old.end
                }
                add(a.subList(at, a.size).joinToString(""), Piece.Kind.SAME)
            }
            i = change.old.end
            j = change.new.end
        }
        same(was.size)
        return out
    }

    /** 这几行里改过的，位置从这几行开头算起。 */
    private fun parts(old: String, new: String): List<Span> {
        val was = Merge.words(old)
        val now = Merge.words(new)
        val changes = Merge.changes(was, now)
        val kept = now.size - changes.sumOf { it.new.length }
        if (kept * 2 < maxOf(was.size, now.size)) return listOf(Span(0, new.length))
        val starts = now.runningFold(0) { at, word -> at + word.length }
        return changes.map { Span(starts[it.new.start], starts[it.new.end]) }
    }

    /** 一行一段，两头的空白去掉，剩不下字的不要。 */
    private fun solid(text: String, range: Span): List<Span> {
        val out = ArrayList<Span>()
        var at = range.start
        while (at < range.end) {
            val end = text.indexOf('\n', at).takeIf { it in 0 until range.end } ?: range.end
            val first = (at until end).firstOrNull { text[it] !in BLANK }
            if (first != null) out += Span(first, (at until end).last { text[it] !in BLANK } + 1)
            at = end + 1
        }
        return out
    }

    private const val BLANK = "\t\r \u3000"
}
