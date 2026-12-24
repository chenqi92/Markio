package com.welape.markio.text

/** 往哪里走。删到哪里也用它。`code` 是用例里的写法。 */
enum class CaretStep(val code: String) {
    LEFT("left"), RIGHT("right"), UP("up"), DOWN("down"), TOP("top"), BOTTOM("bottom"),
    WORD_LEFT("word_left"), WORD_RIGHT("word_right"), LINE_START("line_start"), LINE_END("line_end"),
}

/** 源码视图里能对光标做的事。 */
sealed interface CaretAction {
    data class Move(val step: CaretStep) : CaretAction

    /** 按住 Shift 走：光标动，另一头不动。 */
    data class Select(val step: CaretStep) : CaretAction

    /** 键盘上打的。单个的括号、引号自动成对，选中了就包起来。 */
    data class Type(val words: String) : CaretAction

    /** 原样放进去。几行正好对几个光标，就一行一个。 */
    data class Paste(val words: String) : CaretAction

    /** 有选中的只删选中的。 */
    data class Delete(val step: CaretStep) : CaretAction
    data object Enter : CaretAction
    data object Tab : CaretAction
    data object BackTab : CaretAction

    /** 每个光标的上一行、下一行也加一个。 */
    data object AddAbove : CaretAction
    data object AddBelow : CaretAction

    /** 从一个角拖到另一个角，行和列都从 0 数起，列可以超过这一行的长短。 */
    data class Column(val line: Int, val column: Int, val toLine: Int, val toColumn: Int) : CaretAction

    /** 没选中就选中光标挨着的词，选中了就把下一处一样的也选上。 */
    data object Next : CaretAction

    /** 一样的全选上。 */
    data object All : CaretAction

    /** 跨几行的选区拆成每行一个。 */
    data object Split : CaretAction

    /** 回到一个。本来就是一个的，不再选着。 */
    data object Single : CaretAction

    /** 全选。 */
    data object Everything : CaretAction
}

/** 一个光标。[anchor] 是选区不动的那一头，[head] 是光标。[column] 是上下走的时候原本在第几列，经过短的一行也还记得，-1 是没记。 */
data class Caret(val anchor: Int, val head: Int = anchor, internal val column: Int = -1) {
    val range: Span get() = Span(minOf(anchor, head), maxOf(anchor, head))
}

/** 做完一个动作：要改哪里，和光标现在都在哪里。只挪光标的没有要改的。 */
class Acted(val change: TextChange, val carets: Carets)

/**
 * 一篇里的几个光标。从前往后排，互不重叠，至少有一个。
 *
 * [main] 是最后加上的是第几个，画面跟着它走，回到一个时留下它。
 */
class Carets private constructor(val all: List<Caret>, val main: Int, /** 从光标挨着的词选起的，接着找的也得是整个词。 */ private val isWord: Boolean) {
    val ranges: List<Span> get() = all.map { it.range }

    override fun equals(other: Any?): Boolean = other is Carets && other.all == all && other.main == main && other.isWord == isWord
    override fun hashCode(): Int = all.hashCode() * 31 + main

    /** 选中的字，几段的一段一行，拷贝时用。 */
    fun words(text: Units): String = ranges.filter { !it.isEmpty }.joinToString("\n") { text.string(it) }

    /** 文字在别处改短了，留着的光标不能出界。 */
    fun clamped(count: Int): Carets =
        if (all.last().range.end <= count) this else settle(all.map { Caret(minOf(it.anchor, count), minOf(it.head, count)) }, main)

    /** 做一个动作。`language` 是文件的扩展名或者语言的名字。 */
    fun act(action: CaretAction, text: Units, language: String? = null): Acted =
        clamped(text.count).act(action, text, Source(language)) { LineIndex(text) }.let { (edits, carets) -> Acted(TextChange(edits.asReversed(), carets.ranges), carets) }

    /** 要改的从前往后排。行号用到才算。 */
    internal fun act(action: CaretAction, text: Units, source: Source, lines: () -> LineIndex): Pair<List<TextEdit>, Carets> = when (action) {
        is CaretAction.Move -> none to settle(all.map { moved(it, action.step, text, isSelecting = false) }, main)
        is CaretAction.Select -> none to settle(all.map { moved(it, action.step, text, isSelecting = true) }, main)
        is CaretAction.Type -> put(all.map { source.type(action.words, it, text) })
        is CaretAction.Paste -> put(pasted(action.words, text))
        is CaretAction.Delete -> put(all.map { Swap(if (it.range.isEmpty) reach(it.head, action.step, text) else it.range, "") })
        CaretAction.Enter -> text.newline.let { newline -> put(all.map { source.enter(it.range, text, newline) }) }
        CaretAction.Tab -> tab(text, source, isDeeper = true)
        CaretAction.BackTab -> tab(text, source, isDeeper = false)
        CaretAction.AddAbove -> none to add(CaretStep.UP, text)
        CaretAction.AddBelow -> none to add(CaretStep.DOWN, text)
        is CaretAction.Column -> none to box(text, lines(), action)
        CaretAction.Next, CaretAction.All -> none to seek(action == CaretAction.All, text)
        CaretAction.Split -> none to settle(all.flatMap { split(it, text) }, all.take(main + 1).sumOf { split(it, text).size } - 1)
        CaretAction.Single -> none to all[main].let { own -> of(if (all.size > 1 || own.range.isEmpty) own else Caret(own.head)) }
        CaretAction.Everything -> none to of(Caret(0, text.count))
    }

    // region 改

    /** 从前往后一处一处换。两个光标要删的叠在一起，就当一处删。 */
    private fun put(swaps: List<Swap>): Pair<List<TextEdit>, Carets> {
        val tidy = ArrayList<Swap>(swaps.size)
        var own = 0
        swaps.forEachIndexed { index, swap ->
            var range = swap.range
            // 往前删的一段，可能把前面好几处都盖住了。
            while (tidy.isNotEmpty() && range.start < tidy.last().range.end) {
                val last = tidy.removeAt(tidy.size - 1).range
                range = Span(minOf(last.start, range.start), maxOf(last.end, range.end))
            }
            tidy.add(if (range === swap.range) swap else Swap(range, swap.text, swap.anchor, swap.head))
            own = if (index == main) tidy.size - 1 else minOf(own, tidy.size - 1)
        }
        var shift = 0
        val carets = tidy.map { swap ->
            val start = swap.range.start + shift
            shift += swap.text.length - swap.range.length
            Caret(start + swap.anchor, start + swap.head)
        }
        return tidy.filter { !it.range.isEmpty || it.text.isNotEmpty() }.map { TextEdit(it.range, it.text) } to settle(carets, own)
    }

    private fun pasted(words: String, text: Units): List<Swap> {
        val plain = words.evenLines()
        val lines = plain.split('\n').let { if (it.size > 1 && it.last().isEmpty()) it.dropLast(1) else it }
        if (all.size > 1 && lines.size == all.size) return all.mapIndexed { index, caret -> Swap(caret.range, lines[index]) }
        val whole = plain.replace("\n", text.newline)
        return all.map { Swap(it.range, whole) }
    }

    private fun tab(text: Units, source: Source, isDeeper: Boolean): Pair<List<TextEdit>, Carets> {
        val unit = source.unit(all[0].head, text)
        val isWide = all.any { text.lineEnd(it.range.start) < it.range.end }
        if (isDeeper && !isWide) {
            return put(all.map { caret ->
                val at = caret.range.start
                Swap(caret.range, if (unit == "\t") unit else " ".repeat(unit.length - text.column(at, text.lineStart(at)) % unit.length))
            })
        }
        val edits = touched(ranges, text).mapNotNull { start ->
            val inner = text.skipBlanks(start, text.lineEnd(start))
            if (isDeeper) return@mapNotNull if (inner < text.count && !text[inner].isNewline) TextEdit(Span.at(start), unit) else null
            if (inner == start) return@mapNotNull null
            val width = if (text[start] == '\t') 1 else minOf(text.run(' ', start), if (unit == "\t") TAB else unit.length)
            TextEdit(Span(start, start + width), "")
        }
        // 改的不是光标那里，光标跟着原来的字走。
        val trail = Trail(edits)
        return edits to settle(all.map { Caret(trail.place(it.anchor), trail.place(it.head)) }, main)
    }

    // endregion
    // region 加几个

    private fun add(step: CaretStep, text: Units): Carets {
        val out = ArrayList(all)
        var own = main
        all.forEachIndexed { index, caret ->
            val start = text.lineStart(caret.head)
            val column = if (caret.column >= 0) caret.column else text.column(caret.head, start)
            out[index] = caret.copy(column = column)
            val head = vertical(start, step, column, text)
            if (head < 0) return@forEachIndexed
            val line = text.lineStart(caret.anchor)
            val anchor = if (caret.range.isEmpty) head else vertical(line, step, text.column(caret.anchor, line), text).let { if (it < 0) head else it }
            out.add(Caret(anchor, head, column))
            // 往下加的画面跟着最下面那个，往上加的跟着最上面那个。
            if (step == CaretStep.DOWN || own < all.size) own = out.size - 1
        }
        return settle(out, own)
    }

    /** 两个角之间，每一行的这几列。不够长的行跳过。 */
    private fun box(text: Units, lines: LineIndex, action: CaretAction.Column): Carets {
        val first = action.line.coerceIn(0, lines.count - 1)
        val last = action.toLine.coerceIn(0, lines.count - 1)
        val out = (if (first <= last) first..last else first downTo last).mapNotNull { line ->
            val start = lines.start(line)
            val end = text.lineEnd(start)
            // 左边那一列够不到的不要。
            if (text.column(end, start) < minOf(action.column, action.toColumn)) return@mapNotNull null
            Caret(text.place(action.column, start, end), text.place(action.toColumn, start, end))
        }
        return if (out.isEmpty()) of(Caret(text.lineEnd(lines.start(last)))) else settle(out, out.size - 1)
    }

    // endregion
    // region 一样的

    private fun seek(isAll: Boolean, text: Units): Carets {
        val words = all.map { caret -> if (caret.range.isEmpty) text.word(caret.head)?.let { Caret(it.start, it.end) } ?: caret else caret }
        if (words != all) {
            val chosen = settle(words, main, isWord = all[main].range.isEmpty)
            return if (isAll) chosen.find(true, text) else chosen
        }
        return find(isAll, text)
    }

    private fun find(isAll: Boolean, text: Units): Carets {
        val own = all[main]
        if (own.range.isEmpty) return this
        val finder = Finder(Query(text.string(own.range), isCaseSensitive = true, isWholeWord = isWord))
        // 只在还没选上的几段里找。从最后加的那个往后，到底了绕回来。
        if (isAll) {
            val hits = finder.all(text, listOf(Span(0, own.range.start), Span(own.range.end, text.count)))
            return settle(hits.map { Caret(it.range.start, it.range.end) } + own, hits.size, isWord)
        }
        val held = ranges
        val gaps = (0..held.size).map { Span(if (it == 0) 0 else held[it - 1].end, if (it < held.size) held[it].start else text.count) }
        val next = finder.all(text, gaps.drop(main + 1) + gaps.take(main + 1), most = 1).firstOrNull() ?: return this
        return settle(all + Caret(next.range.start, next.range.end), all.size, isWord)
    }

    // endregion

    companion object {
        private val none = emptyList<TextEdit>()

        /** 光标在每一段的末尾。 */
        fun of(ranges: List<Span>): Carets = if (ranges.isEmpty()) of(Caret(0)) else settle(ranges.map { Caret(it.start, it.end) }, ranges.size - 1)

        fun of(vararg carets: Caret): Carets = settle(carets.toList(), carets.size - 1)

        fun of(carets: List<Caret>, main: Int): Carets = if (carets.isEmpty()) of(Caret(0)) else settle(carets, main)

        /** 排好，碰到一起的并成一个：重叠的、光标正好贴着选区的。 */
        private fun settle(carets: List<Caret>, main: Int, isWord: Boolean = false): Carets {
            val out = ArrayList<Caret>(carets.size)
            var own = 0
            for (index in carets.indices.sortedWith(compareBy({ carets[it].range.start }, { carets[it].range.end }))) {
                val caret = carets[index]
                val range = caret.range
                val before = out.lastOrNull()
                val last = before?.range
                if (last != null && (range.start < last.end || range.start == last.end && (range.isEmpty || last.isEmpty))) {
                    val end = maxOf(last.end, range.end)
                    val column = if (last == range) caret.column else -1
                    out[out.size - 1] = if (before.head < before.anchor || caret.head < caret.anchor) Caret(end, last.start, column) else Caret(last.start, end, column)
                } else {
                    out.add(caret)
                }
                if (index == main) own = out.size - 1
            }
            return Carets(out, own, isWord)
        }

        /** 碰到的几行各从哪里开始。选到下一行开头为止的，不算碰到下一行。 */
        internal fun touched(ranges: List<Span>, text: Units): List<Int> {
            val starts = ArrayList<Int>()
            for (range in ranges) {
                var start = text.lineStart(range.start)
                while (true) {
                    if (starts.isEmpty() || start > starts.last()) starts.add(start)
                    val next = text.lineAfter(text.lineEnd(start))
                    if (next < 0 || next >= range.end) break
                    start = next
                }
            }
            return starts
        }

        // 走

        private fun moved(caret: Caret, step: CaretStep, text: Units, isSelecting: Boolean): Caret {
            val range = caret.range
            var head = caret.head
            if (!isSelecting && !range.isEmpty) {
                when (step) {
                    CaretStep.LEFT -> return Caret(range.start)
                    CaretStep.RIGHT -> return Caret(range.end)
                    CaretStep.UP -> head = range.start
                    CaretStep.DOWN -> head = range.end
                    else -> Unit
                }
            }
            var column = -1
            if (step == CaretStep.UP || step == CaretStep.DOWN) {
                val start = text.lineStart(head)
                column = if (caret.column >= 0) caret.column else text.column(head, start)
                head = vertical(start, step, column, text).let { if (it >= 0) it else if (step == CaretStep.UP) 0 else text.count }
            } else {
                head = place(head, step, text)
            }
            return Caret(if (isSelecting) caret.anchor else head, head, column)
        }

        /** 上一行、下一行的这一列在哪里。没有这一行是 -1。 */
        private fun vertical(start: Int, step: CaretStep, column: Int, text: Units): Int {
            val line = if (step == CaretStep.DOWN) text.lineAfter(text.lineEnd(start)) else if (start > 0) text.lineStart(text.before(start)) else -1
            return if (line < 0) -1 else text.place(column, line, text.lineEnd(line))
        }

        private fun place(at: Int, step: CaretStep, text: Units): Int = when (step) {
            CaretStep.LEFT -> text.before(at)
            CaretStep.RIGHT -> text.after(at)
            CaretStep.WORD_LEFT -> text.wordBefore(at)
            CaretStep.WORD_RIGHT -> text.wordAfter(at)
            CaretStep.LINE_START -> {
                // 先到缩进后面，已经在那里就到最前面。
                val start = text.lineStart(at)
                val inner = text.skipBlanks(start, text.lineEnd(start))
                if (at == inner) start else inner
            }
            CaretStep.LINE_END -> text.lineEnd(at)
            CaretStep.TOP, CaretStep.UP -> 0
            CaretStep.BOTTOM, CaretStep.DOWN -> text.count
        }

        /** 从光标往那边删，删掉哪一段。 */
        private fun reach(at: Int, step: CaretStep, text: Units): Span {
            if (step == CaretStep.LEFT && Source.isPair(at, text)) return Span(at - 1, at + 1)
            val end = when (step) {
                CaretStep.LINE_START -> if (text.isLineStart(at)) text.before(at) else text.lineStart(at)
                CaretStep.LINE_END -> text.lineEnd(at).let { if (it == at) text.after(at) else it }
                else -> place(at, step, text)
            }
            return Span(minOf(at, end), maxOf(at, end))
        }

        private fun split(caret: Caret, text: Units): List<Caret> {
            val range = caret.range
            if (text.lineEnd(range.start) >= range.end) return listOf(caret)
            return touched(listOf(range), text).map { start ->
                val from = maxOf(start, range.start)
                val to = minOf(text.lineEnd(start), range.end)
                if (caret.head < caret.anchor) Caret(to, from) else Caret(from, to)
            }
        }
    }
}

/** 改完以后，原来在一处的光标到了哪里。正好插在光标上的，光标在新字后面。几处从前往后排，互不重叠。 */
internal class Trail(private val edits: List<TextEdit>) {
    /** 每一处前面一共多了几个字，最后多一个总数。 */
    private val shifts = IntArray(edits.size + 1).also { shifts ->
        edits.forEachIndexed { index, edit -> shifts[index + 1] = shifts[index] + edit.text.length - edit.range.length }
    }

    fun place(at: Int): Int {
        val next = edits.partition { it.range.end > at }
        if (next == edits.size || edits[next].range.start >= at) return at + shifts[next]
        return edits[next].range.start + shifts[next] + edits[next].text.length
    }
}
