package com.welape.markio.text

/** 两边都改过的一篇合成一份。 */
object Merge {
    sealed interface Result {
        data class Merged(val text: String) : Result

        /** 同一处改得不一样，合不到一起，两份都要留。 */
        data object Clash : Result
    }

    /** `base` 是分开之前的那一份。两边各自新建的没有。 */
    fun text(base: String?, mine: String, theirs: String): Result {
        if (isSameText(mine, theirs)) return Result.Merged(mine)
        val own = Plain(mine)
        val their = Plain(theirs)
        if (base == null) return twins(own, their)
        val old = Plain(base)
        val lines = Weave(isLoose = false, ::settleLines).run(old.lines, own.lines, their.lines) ?: return Result.Clash
        var text = lines.joinToString("\n")
        if ((if (own.isOpen == old.isOpen) their else own).isOpen) text = text.removeSuffix("\n")
        if (FrontKeys.isBroken(text, own.text, their.text)) return Result.Clash
        // 换行符谁改过就听谁的，都改过听自己的。
        return Result.Merged((if (own.isCRLF == old.isCRLF) their else own).write(text))
    }

    /** 没有共同的起点，多半出自同一个模板的才合：相同的行要过半。 */
    private fun twins(mine: Plain, theirs: Plain): Result {
        val own = solid(mine.lines)
        val smaller = minOf(own, solid(theirs.lines))
        if (smaller == 0) return Result.Merged(if (own == 0) theirs.write(theirs.text) else mine.write(mine.text))
        val shared = kept(mine.lines, theirs.lines)
        if (solid(shared) * 2 <= smaller) return Result.Clash
        return text(shared.joinToString("\n"), mine.text, theirs.write(theirs.text))
    }

    private fun solid(lines: List<String>): Int = lines.count { !isBlank(it) }

    /** `lines` 里按顺序还留在 `other` 里的那些。 */
    internal fun kept(lines: List<String>, other: List<String>): List<String> {
        val out = ArrayList<String>()
        var at = 0
        for (change in changes(lines, other)) {
            out += lines.subList(at, change.old.start)
            at = change.old.end
        }
        return out + lines.subList(at, lines.size)
    }

    internal fun isBlank(line: String): Boolean = line.all { isWhite(it.code) }

    /** 重音合写、拆写的算同一行。 */
    internal fun changes(old: List<String>, new: List<String>): List<Diff.Change> = Diff.changes(old.map(String::canon), new.map(String::canon))

    internal fun isSame(a: List<String>, b: List<String>): Boolean = a.size == b.size && a.indices.all { isSameText(a[it], b[it]) }

    private fun settleLines(base: List<String>, mine: List<String>, theirs: List<String>): List<String>? {
        // 一边删一边改，留下改过的。
        if (mine.all(::isBlank)) return theirs
        if (theirs.all(::isBlank)) return mine
        if (base.all(::isBlank)) return both(mine, theirs)
        val old = words(base.joinToString("\n"))
        val own = words(mine.joinToString("\n"))
        val their = words(theirs.joinToString("\n"))
        // 改掉一大半的已经是另一句话，逐词拼出来不通。
        if (kept(old, own).size * 2 < old.size || kept(old, their).size * 2 < old.size) return null
        return Weave(isLoose = true, ::settleWords).run(old, own, their)?.joinToString("")?.split('\n')
    }

    /** 接在同一个词后面写的，一边正好包着另一边就用长的。 */
    private fun settleWords(base: List<String>, mine: List<String>, theirs: List<String>): List<String>? {
        if (base.isNotEmpty()) return null
        val shared = minOf(mine.size, theirs.size)
        if (!isSame(mine.subList(0, shared), theirs.subList(0, shared))) return null
        return if (mine.size >= theirs.size) mine else theirs
    }

    /** 在同一处各加各的：一样的行留一遍，其余都留，对方的在前。 */
    private fun both(mine: List<String>, theirs: List<String>): List<String> {
        val out = ArrayList<String>()
        var at = 0
        for (change in changes(theirs, mine)) {
            out += theirs.subList(at, change.old.end)
            out += mine.subList(change.new.start, change.new.end)
            at = change.old.end
        }
        return out + theirs.subList(at, theirs.size)
    }

    /** 字母数字连着的算一个词，其余一个字算一个。 */
    internal fun words(text: String): List<String> {
        val out = ArrayList<String>()
        var start = 0
        var at = 0
        while (at < text.length) {
            var end = Graphemes.next(text, at)
            if (isWord(text, at, end)) while (end < text.length && isWord(text, end, Graphemes.next(text, end))) end++
            start = at
            out.add(text.substring(start, end))
            at = end
        }
        return out
    }

    private fun isWord(text: String, at: Int, end: Int): Boolean = end == at + 1 && text[at].isAsciiWord
}

/** 换行符统一以后的一份。 */
private class Plain(raw: String) {
    val text: String

    /** 最后总有一个空的，末行有没有换行都一样比。 */
    val lines: List<String>

    /** 末行没有换行。 */
    val isOpen: Boolean
    val isCRLF: Boolean

    init {
        val returns = raw.count { it == '\r' }
        text = if (returns == 0) raw else raw.replace("\r\n", "\n")
        val parts = text.split('\n')
        isCRLF = returns > 0 && returns * 2 > parts.size - 1
        isOpen = parts.last().isNotEmpty()
        lines = if (isOpen) parts + "" else parts
    }

    fun write(text: String): String = if (isCRLF) text.replace("\n", "\r\n") else text
}

/**
 * 按共同的那一份的顺序把两边的改动编到一起，碰上的交给 `settle`。它也没办法就是空的。
 *
 * `isLoose` 时头尾相接也算碰上。
 */
private class Weave(
    private val isLoose: Boolean,
    private val settle: (base: List<String>, mine: List<String>, theirs: List<String>) -> List<String>?,
) {
    /** 一边还没编进去的改动。 */
    private class Side(val base: List<String>, val new: List<String>) {
        private val changes = ArrayDeque(Merge.changes(base, new))
        val next: Diff.Change? get() = changes.firstOrNull()

        /** 和 `span` 碰上、已经拿出来的。 */
        val taken = ArrayList<Diff.Change>()

        fun take(): Diff.Change = changes.removeAt(0).also(taken::add)

        /** 这一边在 `span` 这一段上最后的样子。 */
        fun settled(span: Span): List<String> {
            val out = ArrayList<String>()
            var at = span.start
            for (change in taken) {
                out += base.subList(at, change.old.start)
                out += new.subList(change.new.start, change.new.end)
                at = change.old.end
            }
            return out + base.subList(at, span.end)
        }
    }

    fun run(base: List<String>, mine: List<String>, theirs: List<String>): List<String>? {
        val left = Side(base, mine)
        val right = Side(base, theirs)
        val out = ArrayList<String>()
        var at = 0
        while (true) {
            left.taken.clear()
            right.taken.clear()
            var span = first(left, right)?.take()?.old ?: break
            out += base.subList(at, span.start)
            // 把真正碰上的都并进来。
            while (true) {
                val side = listOf(left, right).firstOrNull { side -> side.next?.let { meets(span, it.old) } == true } ?: break
                span = Span(span.start, maxOf(span.end, side.take().old.end))
            }
            val own = left.settled(span)
            val their = right.settled(span)
            out += when {
                Merge.isSame(own, their) || right.taken.isEmpty() -> own
                left.taken.isEmpty() -> their
                else -> settle(base.subList(span.start, span.end), own, their) ?: return null
            }
            at = span.end
        }
        return out + base.subList(at, base.size)
    }

    /** 先轮到哪一边。同一个地方，插入的排在改动前面。 */
    private fun first(left: Side, right: Side): Side? {
        val a = left.next?.old ?: return right.takeIf { it.next != null }
        val b = right.next?.old ?: return left
        return if (compareValuesBy(a, b, Span::start, Span::end) <= 0) left else right
    }

    /** 头尾相接不算碰上：任务列表里相邻两行各勾各的很常见。两边插在同一点算。 */
    private fun meets(a: Span, b: Span): Boolean = when {
        isLoose -> a.start <= b.end && b.start <= a.end
        a.isEmpty && b.isEmpty -> a.start == b.start
        else -> a.start < b.end && b.start < a.end
    }
}

/** 两边各加了同一个键，逐行合会留下两个，属性就读不出来了。 */
private object FrontKeys {
    private const val FENCE = "---\n"

    fun isBroken(merged: String, mine: String, theirs: String): Boolean {
        val own = keys(mine)
        val their = keys(theirs)
        val all = keys(merged)
        if (own == null || their == null) {
            // 只有一边有属性，另一边又不是空的，多半是一边加上、一边删掉，合完有没有都行，但不能只剩半截。
            return all == null && merged.startsWith(FENCE) && !(mine.startsWith(FENCE) && theirs.startsWith(FENCE))
        }
        if (all == null) return true
        return isSound(own) && isSound(their) && !isSound(all) || !all.containsAll(own intersect their.toSet())
    }

    private fun isSound(keys: List<String>): Boolean = keys.toSet().size == keys.size

    /** 开头属性里最外一层的键。没有属性的是空的。 */
    private fun keys(text: String): List<String>? {
        if (!text.startsWith(FENCE)) return null
        val out = ArrayList<String>()
        for (line in text.split('\n').drop(1)) {
            if (line == "---") return out
            if (line.isEmpty() || line[0] in " \t#-" || ':' !in line) continue
            out.add(line.substringBefore(':').canon())
        }
        return null
    }
}
