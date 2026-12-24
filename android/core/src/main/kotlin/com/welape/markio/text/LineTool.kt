package com.welape.markio.text

import java.util.Locale

/**
 * 一行一行的事：挪、删、排、去重。[code] 是用例里的写法。
 *
 * 没选中就对整篇，选中了只管碰到的行；挪、删、留、再来一行、接起来、加注释只管光标在的行。大小写只改选中的字。
 * 篇末换行后面的空行不算一行，结尾有没有换行、每个地方用的是哪种换行都不变。
 */
enum class LineTool(val code: String, /** 没选中的时候对整篇。 */ internal val isWhole: Boolean = true) {
    MOVE_UP("move_up", false), MOVE_DOWN("move_down", false), DUPLICATE("duplicate", false), DELETE("delete", false), JOIN("join", false),

    /** 只留下碰到的行，别的都删掉。 */
    KEEP("keep", false),
    SORT("sort"), SORT_DOWN("sort_down"), SORT_NUMBER("sort_number"), SORT_NUMBER_DOWN("sort_number_down"),
    SORT_LENGTH("sort_length"), SORT_LENGTH_DOWN("sort_length_down"), REVERSE("reverse"),
    UNIQUE("unique"), DROP_BLANK("drop_blank"), TRIM("trim"),
    UPPER("upper"), LOWER("lower"), TITLE("title"),
    TABS_TO_SPACES("tabs_to_spaces"), SPACES_TO_TABS("spaces_to_tabs"),
    COMMENT("comment", false);

    /**
     * 要改哪里，和改完以后的光标。没有要改的是空的。
     *
     * `carets` 从前往后排。大文件放在后台算，`check` 隔一会儿叫一次，不要了就在里面抛。`language` 是文件的扩展名或者语言的名字，加注释用。
     */
    fun change(text: Units, carets: List<Span>, language: String? = null, check: () -> Unit = {}): TextChange? {
        val inside = carets.map { Span(it.start.coerceIn(0, text.count), it.end.coerceIn(0, text.count)) }
        val (edits, places) = LineWork(text, inside, isWhole, check).run(this, language) ?: return null
        return if (edits.isEmpty()) null else TextChange(edits.asReversed(), Carets.of(places).ranges)
    }
}

/** `end` 不含换行符。 */
private class Line(val start: Int, val end: Int, val next: Int)

/** 改哪里，从前往后排；和改完以后的光标。 */
private data class Work(val edits: List<TextEdit>, val carets: List<Span>)

private class LineWork(private val text: Units, private val carets: List<Span>, isWhole: Boolean, private val check: () -> Unit) {
    /** 没选中，对整篇做的。 */
    private val isAll = isWhole && carets.all { it.isEmpty }

    /** 碰到的行，挨着的在一起。 */
    private val blocks = ArrayList<ArrayList<Line>>()

    init {
        for (start in Carets.touched(if (isAll) listOf(Span(0, text.count)) else carets, text)) {
            if (start >= text.count) continue
            val line = lineFrom(start)
            if (blocks.lastOrNull()?.last()?.next == start) blocks.last().add(line) else blocks.add(arrayListOf(line))
        }
    }

    private fun lineFrom(start: Int): Line = text.lineEnd(start).let { end -> Line(start, end, text.lineAfter(end).let { if (it < 0) end else it }) }

    /** 停在这几行里的光标。 */
    private fun own(block: List<Line>): List<Span> = carets.subList(carets.partition { it.start >= block[0].start }, carets.partition { it.start > block.last().end })

    /** 停在篇末空行上的，哪一行里都没有它。 */
    private val idle: Span? get() = carets.lastOrNull()?.takeIf { it.start > (blocks.lastOrNull()?.last()?.end ?: -1) }

    /** 一样一样地做，几十万行的中途不要了就停。 */
    private inline fun <T, U : Any> each(items: List<T>, body: (T) -> U?): List<U> {
        val out = ArrayList<U>()
        for (index in items.indices) {
            if (index % OFTEN == OFTEN - 1) check()
            body(items[index])?.let(out::add)
        }
        return out
    }

    private val all: List<Line> get() = blocks.singleOrNull() ?: blocks.flatten()

    /** 去掉两头的空白，全是空白的停在行首。 */
    private fun words(line: Line): Span = text.trimWhite(line.start, line.end).let { if (it.isEmpty) Span.at(line.start) else it }

    fun run(tool: LineTool, language: String?): Work? = when (tool) {
        LineTool.MOVE_UP -> moved(isDown = false)
        LineTool.MOVE_DOWN -> moved(isDown = true)
        LineTool.DUPLICATE -> duplicated()
        LineTool.DELETE -> deleted()
        LineTool.JOIN -> joined()
        LineTool.KEEP -> trailing(others())
        LineTool.SORT, LineTool.SORT_DOWN -> {
            val order = LetterOrder(BooleanArray(1 shl 16).also { used -> for (line in all) for (at in line.start until line.end) used[text[at].code] = true })
            sorted(isDown = tool == LineTool.SORT_DOWN) { one, other -> compare(one, other, order) }
        }
        LineTool.SORT_NUMBER, LineTool.SORT_NUMBER_DOWN -> sortedBy(isDown = tool == LineTool.SORT_NUMBER_DOWN, ::number)
        LineTool.SORT_LENGTH, LineTool.SORT_LENGTH_DOWN -> sortedBy(isDown = tool == LineTool.SORT_LENGTH_DOWN) { length(it).toDouble() }
        LineTool.REVERSE -> arranged(blocks.map { block -> IntArray(block.size) { block.size - 1 - it } })
        LineTool.UNIQUE -> kept { block ->
            val seen = HashSet<String>()
            each(block) { seen.add(text.string(it.start, it.end)) }
        }
        LineTool.DROP_BLANK -> kept { block -> each(block) { !text.isWhite(it.start, it.end) } }
        LineTool.TRIM -> trailing(each(all) { line -> words(line).end.let { if (it < line.end) TextEdit(Span(it, line.end), "") else null } })
        LineTool.UPPER -> lettered { cased(it, { unit -> if (unit in 'a'..'z') unit - 32 else unit }, ::uppered) }
        LineTool.LOWER -> lettered { cased(it, { unit -> unit.asciiLower }, String::lowered) }
        LineTool.TITLE -> lettered(::titled)
        LineTool.TABS_TO_SPACES -> trailing(each(all, ::spaces).flatten())
        LineTool.SPACES_TO_TABS -> trailing(each(all, ::tabs))
        LineTool.COMMENT -> commented(language)
    }

    private fun trailing(edits: List<TextEdit>): Work {
        val trail = Trail(edits)
        return Work(edits, carets.map { Span(trail.place(it.start), trail.place(it.end)) })
    }

    // region 换地方

    /** 几行按 `order` 重新排，每个位置上的换行符不动。[starts] 是每一行新的开头。 */
    private inner class Laid(lines: List<Line>, order: IntArray) {
        val starts = IntArray(order.size)
        val words: String

        init {
            val out = CharArray(lines.last().next - lines[0].start)
            var size = 0
            for (place in order.indices) {
                val line = lines[order[place]]
                starts[place] = size
                text.copyInto(out, size, line.start, line.end)
                size += line.end - line.start
                if (place + 1 == order.size) break
                text.copyInto(out, size, lines[place].end, lines[place].next)
                size += lines[place].next - lines[place].end
            }
            words = String(out, 0, size)
        }
    }

    /** 几行整个和上一行、下一行换位置，光标跟着走。 */
    private fun moved(isDown: Boolean): Work {
        val edits = ArrayList<TextEdit>()
        val out = ArrayList<Span>()
        for (block in blocks) {
            val last = block.last()
            val other = if (isDown) (if (last.next < text.count) lineFrom(last.next) else null) else if (block[0].start > 0) lineFrom(text.lineStart(text.before(block[0].start))) else null
            if (other == null) {
                out.addAll(own(block))
                continue
            }
            val lines = if (isDown) block + other else listOf(other) + block
            val laid = Laid(lines, if (isDown) IntArray(lines.size) { if (it == 0) block.size else it - 1 } else IntArray(lines.size) { if (it == block.size) 0 else it + 1 })
            val start = lines[0].start
            edits.add(TextEdit(Span(start, lines.last().end), laid.words))
            // 光标在原来的第几行，去找这一行现在在哪里。
            fun place(at: Int): Int {
                if (at >= last.next && at > last.end) return start + if (isDown) laid.words.length + lines.last().next - lines.last().end else laid.starts[block.size]
                val line = maxOf(0, block.partition { it.start > at } - 1)
                return start + laid.starts[if (isDown) line + 1 else line] + at - block[line].start
            }
            own(block).mapTo(out) { Span(place(it.start), place(it.end)) }
        }
        idle?.let(out::add)
        return Work(edits, out)
    }

    /** 重新排过的几段。选中的整行选着，没选中的光标还在第几行第几个字。 */
    private fun arranged(orders: List<IntArray>): Work {
        val edits = ArrayList<TextEdit>()
        var out = if (isAll) carets else blocks.map { Span(it[0].start, it.last().end) }
        blocks.forEachIndexed { index, block ->
            val order = orders[index]
            if (order.indices.all { order[it] == it }) return@forEachIndexed
            val start = block[0].start
            val end = block.last().end
            val laid = Laid(block, order)
            if (isAll) out = carets.map { caret ->
                // 原来在第几行第几个字，换完还在新的那一行的第几个字。
                val line = maxOf(0, block.partition { it.start > caret.start } - 1)
                val now = block[order[line]]
                Span.at(start + laid.starts[line] + text.floor(now.start + minOf(caret.start - block[line].start, now.end - now.start)) - now.start)
            }
            if (!text.isSame(start, end, laid.words)) edits.add(TextEdit(Span(start, end), laid.words))
        }
        return Work(edits, out)
    }

    // endregion
    // region 排序

    /** 一样的照原来的先后。`isDown` 的只是反过来比，一样的还是照原来的先后。 */
    private fun sorted(isDown: Boolean, compare: (Line, Line) -> Int): Work {
        var seen = 0
        return arranged(blocks.map { block ->
            block.indices.sortedWith { one, other ->
                if (++seen % OFTEN == 0) check()
                val order = compare(block[one], block[other])
                if (isDown) -order else order
            }.toIntArray()
        })
    }

    /** 按每行算出来的一个数排，没有数的放最后。 */
    private fun sortedBy(isDown: Boolean, value: (Line) -> Double?): Work {
        var seen = 0
        return arranged(blocks.map { block ->
            val values = DoubleArray(block.size) {
                if (it % OFTEN == OFTEN - 1) check()
                value(block[it]) ?: Double.NaN
            }
            block.indices.sortedWith { one, other ->
                if (++seen % OFTEN == 0) check()
                val a = values[one]
                val b = values[other]
                when {
                    a.isNaN() || b.isNaN() -> a.isNaN().compareTo(b.isNaN())
                    a == b -> 0
                    else -> if ((a < b) == isDown) 1 else -1
                }
            }.toIntArray()
        })
    }

    private fun compare(one: Line, other: Line, order: LetterOrder): Int {
        val length = one.end - one.start
        val rest = other.end - other.start
        var first = -1
        for (at in 0 until minOf(length, rest)) {
            val a = text[one.start + at]
            val b = text[other.start + at]
            if (a == b) continue
            if (order[a] != order[b]) return order[a].compareTo(order[b])
            if (first < 0) first = at
        }
        if (length != rest) return length - rest
        // 只差大小写的，大写在前。
        return if (first < 0) 0 else text[one.start + first] - text[other.start + first]
    }

    /** 这一行头一个数。挨在字后面的横线不是负号，汉字后面的也不是。 */
    private fun number(line: Line): Double? {
        val start = (line.start until line.end).firstOrNull { text[it].isAsciiDigit } ?: return null
        val sign = start - 1
        val before = if (sign > line.start) text.codeBefore(sign) else ' '.code
        val isMinus = sign >= line.start && text[sign] == '-' && !isWordy(before) && !isHanOrKana(before)
        var at = start
        fun digits() {
            while (at < line.end && text[at].isAsciiDigit) at++
        }
        digits()
        if (at + 1 < line.end && text[at] == '.' && text[at + 1].isAsciiDigit) {
            at++
            digits()
        }
        return text.string(start, at).toDouble().let { if (isMinus) -it else it }
    }

    /** 看上去有几个字。 */
    private fun length(line: Line): Int {
        var at = line.start
        var count = 0
        while (at < line.end) {
            at = text.after(at)
            count++
        }
        return count
    }

    // endregion
    // region 增减

    private fun duplicated(): Work {
        var shift = 0
        val out = ArrayList<Span>()
        val newline = text.newline
        val edits = blocks.map { block ->
            val last = block.last()
            val copy = text.string(block[0].start, last.next).let { if (last.next > last.end) it else newline + it }
            // 光标到新的那几行上。
            shift += copy.length
            own(block).mapTo(out) { it.shifted(shift) }
            TextEdit(Span.at(last.next), copy)
        }
        idle?.let { out.add(it.shifted(shift)) }
        return Work(edits, out)
    }

    private fun deleted(): Work {
        val edits = blocks.map { block ->
            val last = block.last()
            val start = block[0].start
            // 最后一行自己没有换行符，就把上一行的去掉。
            TextEdit(Span(if (last.next == last.end && start > 0) text.before(start) else start, last.next), "")
        }
        val trail = Trail(edits)
        return Work(edits, carets.map { caret ->
            if (caret == idle) return@map Span.at(trail.place(caret.end))
            // 留在同一列：下面那一行，没有就上面那一行。
            val block = blocks[blocks.partition { it[0].start > caret.start } - 1]
            val last = block.last()
            val at = minOf(caret.end, last.end)
            val column = text.column(at, text.lineStart(at))
            val start = if (last.next > last.end) last.next else if (block[0].start > 0) text.lineStart(text.before(block[0].start)) else text.count
            Span.at(trail.place(text.place(column, start, text.lineEnd(start))))
        })
    }

    /** 没碰到的那几行都去掉。 */
    private fun others(): List<TextEdit> {
        val last = blocks.lastOrNull()?.last() ?: return emptyList()
        val gaps = blocks.mapIndexedTo(ArrayList()) { index, block -> Span(if (index == 0) 0 else blocks[index - 1].last().next, block[0].start) }
        // 末尾去掉的几行，最后一行没有换行符的话，留下的那一行也不要有。
        gaps.add(Span(if (text[text.count - 1].isNewline) last.next else last.end, text.count))
        return gaps.filter { !it.isEmpty }.map { TextEdit(it, "") }
    }

    /** 只留下 `keeps` 说要的几行。 */
    private inline fun kept(keeps: (List<Line>) -> List<Boolean>): Work {
        val edits = ArrayList<TextEdit>()
        val ends = ArrayList<Int>()
        for (block in blocks) {
            val isKept = keeps(block)
            val last = block.last()
            var gone = -1
            block.forEachIndexed { index, line ->
                if (!isKept[index]) {
                    if (gone < 0) gone = line.start
                } else if (gone >= 0) {
                    edits.add(TextEdit(Span(gone, line.start), ""))
                    gone = -1
                }
            }
            val end = isKept.lastIndexOf(true).let { if (it < 0) -1 else block[it].end }
            // 末尾去掉的几行，最后一行没有换行符的话，留下的那一行也不要有。
            if (gone >= 0) edits.add(TextEdit(Span(if (last.next == last.end && end >= 0) end else gone, last.next), ""))
            ends.add(end)
        }
        val trail = Trail(edits)
        if (isAll) return Work(edits, carets.map { Span.at(trail.place(it.start)) })
        return Work(edits, blocks.mapIndexed { index, block ->
            val start = trail.place(block[0].start)
            Span(start, if (ends[index] < 0) start else maxOf(start, trail.place(ends[index])))
        })
    }

    private fun joined(): Work {
        val edits = ArrayList<TextEdit>()
        val junctions = HashMap<Int, Int>()
        for (block in blocks) {
            val lines = if (block.size > 1) block else if (block[0].next < text.count) block + lineFrom(block[0].next) else continue
            var end = words(lines[0]).end
            if (block.size == 1) junctions[block[0].start] = end
            for (line in lines.drop(1)) {
                val words = words(line)
                if (words.isEmpty) continue
                val isTight = end == lines[0].start || joinsWithoutSpace(text.codeBefore(end)) && joinsWithoutSpace(text.codeAt(words.start))
                edits.add(TextEdit(Span(end, words.start), if (isTight) "" else " "))
                end = words.end
            }
            if (end < lines.last().end) edits.add(TextEdit(Span(end, lines.last().end), ""))
        }
        val trail = Trail(edits)
        return Work(edits, carets.map { caret ->
            // 没选中的，光标停在接缝那里。
            val junction = if (caret.isEmpty) junctions[text.lineStart(caret.start)] else null
            if (junction != null) return@map Span.at(trail.place(junction))
            val start = trail.place(caret.start)
            Span(start, maxOf(start, trail.place(caret.end)))
        })
    }

    // endregion
    // region 改字

    /** 大小写。选中的只改选中的字；没选中就一行行地改，光标还在那一行的第几个字。 */
    private fun lettered(change: (Span) -> String): Work {
        val ranges = if (isAll) all.map { Span(it.start, it.end) } else carets.filter { !it.isEmpty }
        val edits = each(ranges) { range -> change(range).let { if (text.isSame(range.start, range.end, it)) null else TextEdit(range, it) } }
        val trail = Trail(edits)
        // 有选中的，没选中的那几个不在改动里，跟着原来的字走。
        if (!isAll) return Work(edits, carets.map { Span(trail.place(it.start), trail.place(it.end)) })
        var last = -1
        var line = text
        return Work(edits, carets.map { caret ->
            val start = text.lineStart(caret.start)
            // 几个光标在同一行的，这一行只摆一次。
            if (start != last) {
                last = start
                line = edits.getOrNull(edits.partition { it.range.start >= start })?.takeIf { it.range.start == start }?.let { Units(it.text) } ?: text.part(start, text.lineEnd(start) - start)
            }
            Span.at(trail.place(start) + line.floor(minOf(caret.start - start, line.count)))
        })
    }

    /** 只有半角字母和汉字的不用查表，日志、代码差不多都是。 */
    private inline fun cased(range: Span, plain: (Char) -> Char, change: (String) -> String): String {
        val isPlain = (range.start until range.end).all { at -> text[at].code.let { it < 0x80 || it in 0x3000..0x9FFF || it in 0xFF01..0xFF20 } }
        return if (isPlain) String(CharArray(range.length) { plain(text[range.start + it]) }) else change(text.string(range))
    }

    /** 一个字一个字地变，不看前后。 */
    private fun uppered(words: String): String = buildString(words.length) { words.forEachCode { append(upper(it)) } }

    private fun upper(code: Int): String = String(Character.toChars(code)).uppercase(Locale.ROOT)

    /** 每个词的头一个字母大写，别的不动。`don't` 是一个词。 */
    private fun titled(range: Span): String {
        val out = StringBuilder(range.length)
        var isInside = false
        var isAfterWord = false
        var at = range.start
        while (at < range.end) {
            val code = text.codeAt(at)
            val next = at + width(code)
            val isWordy = isWordy(code)
            if (isWordy && !isInside) out.append(title(code)) else out.append(text.string(at, next))
            isInside = isWordy || isAfterWord && (code == '\''.code || code == 0x2019)
            isAfterWord = isWordy
            at = next
        }
        return out.toString()
    }

    private fun title(code: Int): String {
        val whole = upper(code)
        // 变成两个字的，只有头一个大写：`ß` 是 `Ss`。
        return if (Character.toTitleCase(code) != code || whole.length <= width(code)) String(Character.toChars(Character.toTitleCase(code))) else whole.take(1) + whole.drop(1).lowered()
    }

    private fun spaces(line: Line): List<TextEdit>? {
        var at = text.find('\t', line.start, line.end)
        if (at < 0) return null
        val edits = ArrayList<TextEdit>()
        var column = 0
        var from = line.start
        while (at >= 0) {
            column += text.column(at, from)
            val width = TAB - column % TAB
            edits.add(TextEdit(Span(at, at + 1), " ".repeat(width)))
            column += width
            from = at + 1
            at = text.find('\t', from, line.end)
        }
        return edits
    }

    /** 只换行首的，字中间的空格是对齐用的。 */
    private fun tabs(line: Line): TextEdit? {
        val inner = text.skipBlanks(line.start, line.end)
        val width = text.column(inner, line.start)
        val new = "\t".repeat(width / TAB) + " ".repeat(width % TAB)
        return if (text.isSame(line.start, inner, new)) null else TextEdit(Span(line.start, inner), new)
    }

    // endregion
    // region 注释

    private fun commented(language: String?): Work? {
        val (open, close) = Source(language).comment ?: return null
        // 空行不加，也不看它。
        val lines = each(all) { line -> words(line).let { if (it.isEmpty) null else Span(text.skipBlanks(line.start, line.end), it.end) } }
        fun has(sign: String, at: Int, end: Int) = at + sign.length <= end && text.isSame(at, at + sign.length, sign)
        val isDone = lines.all { has(open, it.start, it.end) && it.length >= open.length + close.length && has(close, it.end - close.length, it.end) }
        val margin = lines.minOfOrNull { it.start - text.lineStart(it.start) } ?: 0
        return trailing(lines.flatMap { line ->
            if (!isDone) {
                val at = text.lineStart(line.start) + margin
                return@flatMap listOfNotNull(TextEdit(Span.at(at), "$open "), if (close.isEmpty()) null else TextEdit(Span.at(line.end), " $close"))
            }
            val tail = line.end - close.length
            var inner = line.start + open.length
            if (inner < tail && text[inner] == ' ') inner++
            val outer = if (close.isNotEmpty() && tail > inner && text[tail - 1] == ' ') tail - 1 else tail
            listOfNotNull(TextEdit(Span(line.start, inner), ""), if (close.isEmpty()) null else TextEdit(Span(outer, line.end), ""))
        })
    }

    // endregion

    private companion object {
        /** 隔这么多行问一声还要不要。 */
        const val OFTEN = 4096
    }
}
