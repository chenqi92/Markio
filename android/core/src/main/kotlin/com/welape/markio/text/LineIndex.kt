package com.welape.markio.text

/**
 * 每一行从哪里开始，位置和行号互换。行号从 0 数起，位置按 UTF-16 算。
 *
 * 换行有 `\n`、`\r\n`、单独的 `\r` 三种。以换行结尾的，后面还有一行可以写字。
 */
class LineIndex(text: Units) {
    private var starts = IntArray(64)

    /** 至少有一行。 */
    var count = 1
        private set

    /** 全篇多少个字。 */
    var length = text.count
        private set

    init {
        collect(text, 1, length) {
            if (count == starts.size) starts = starts.copyOf(count * 2)
            starts[count++] = it
        }
    }

    /** 位置在第几行。 */
    fun line(at: Int): Int = after(at) - 1

    /** 头一个开头在 `at` 后面的是第几行。 */
    private fun after(at: Int): Int {
        var low = 0
        var high = count
        while (low < high) {
            val middle = (low + high) / 2
            if (starts[middle] > at) high = middle else low = middle + 1
        }
        return low
    }

    /** 这一行的开头。 */
    fun start(line: Int): Int = if (line in 0 until count) starts[line] else throw IndexOutOfBoundsException("一共 $count 行，没有第 $line 行")

    /** 这一行到哪里为止，含换行符。 */
    fun range(line: Int): Span = Span(start(line), if (line + 1 < count) starts[line + 1] else length)

    /** 一处改动：原来的 [range] 换成了 [count] 个字。 */
    class Change(val range: Span, val count: Int)

    /** 文字改过以后跟着改。`text` 是改完的；几处从前往后排，位置按改之前的算。 */
    internal fun edit(changes: List<Change>, text: Units) {
        if (changes.size == 1) return edit(changes[0], text)
        val out = IntArray(count + changes.sumOf { it.count })
        var size = 0
        var from = 0
        var shift = 0
        for (change in changes) {
            // 一处是不是行首，要看它前面一个字和后面一个字，所以两头都要重新看。
            val first = maxOf(from, after(maxOf(change.range.start, 1) - 1))
            for (line in from until first) out[size++] = starts[line] + shift
            from = maxOf(first, after(change.range.end))
            val start = change.range.start + shift
            // 两处挨着的，中间那个行首只算一次。
            collect(text, maxOf(start, 1), start + change.count) { if (out[size - 1] < it) out[size++] = it }
            shift += change.count - change.range.length
        }
        for (line in from until count) out[size++] = starts[line] + shift
        starts = out
        count = size
        length += shift
    }

    /** 只改一处的，不用另开一份。 */
    private fun edit(change: Change, text: Units) {
        val first = after(maxOf(change.range.start, 1) - 1)
        val last = maxOf(first, after(change.range.end))
        val shift = change.count - change.range.length
        val end = change.range.start + change.count
        var fresh = 0
        collect(text, maxOf(change.range.start, 1), end) { fresh++ }
        val now = first + fresh + count - last
        if (now > starts.size) starts = starts.copyOf(now + now / 8 + 64)
        System.arraycopy(starts, last, starts, first + fresh, count - last)
        if (shift != 0) for (line in first + fresh until now) starts[line] += shift
        var line = first
        collect(text, maxOf(change.range.start, 1), end) { starts[line++] = it }
        count = now
        length += shift
    }

    /** `from` 到 `to` 里哪些位置是一行的开头，两头都算。 */
    private inline fun collect(text: Units, from: Int, to: Int, found: (Int) -> Unit) = text.bare { chars, base ->
        for (at in from..minOf(to, text.count)) {
            val unit = chars[base + at - 1]
            if (unit <= '\r' && (unit == '\n' || unit == '\r' && (at == text.count || chars[base + at] != '\n'))) found(at)
        }
    }

    override fun equals(other: Any?): Boolean =
        other is LineIndex && other.count == count && other.length == length && (0 until count).all { starts[it] == other.starts[it] }

    override fun hashCode(): Int = count * 31 + length
}
