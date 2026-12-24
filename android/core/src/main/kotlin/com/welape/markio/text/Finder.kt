package com.welape.markio.text

/** 要找什么。 */
data class Query(
    val words: String,
    val isRegex: Boolean = false,
    val isCaseSensitive: Boolean = false,
    /** 两头挨着字母、数字、下划线的不要。只管西文：汉字写在一起不分词，照普通的字找。 */
    val isWholeWord: Boolean = false,
)

/** 找到的一处。`^` 这样的写法找到的没有字，只是一个位置。[groups] 是正则里的 `$1`、`$2`……各是哪一段，没对上的是空的。 */
data class Hit(val range: Span, val groups: List<Span?> = emptyList())

/**
 * 在一篇里找和替换。
 *
 * 位置都按 UTF-16 算。哪个线程上都能用；`check` 隔一会儿叫一次，不要了就在里面抛，多半是 `coroutineContext.ensureActive()`。
 * 来回试得太多的正则，从找到的最后一处往后改成一行一行地找，还不行的那一行跳过。
 */
class Finder(private val query: Query) {
    /** 正则写错了，`message` 是给人看的一句话。 */
    class Failure(override val message: String) : Exception(message) {
        override fun equals(other: Any?): Boolean = other is Failure && other.message == message
        override fun hashCode(): Int = message.hashCode()
    }

    private val needle = if (query.isRegex || query.words.isEmpty()) null else Needle(query)
    private val machine = if (query.isRegex && query.words.isNotEmpty()) compile(query) else null

    // region 找

    /** 从前往后，互不重叠。`within` 是只在这几段里面找，`most` 是找到这么多处就停。 */
    fun all(text: Units, within: List<Span>? = null, most: Int = Int.MAX_VALUE, check: () -> Unit = {}): List<Hit> {
        val hits = ArrayList<Hit>()
        for (span in within ?: listOf(Span(0, text.count))) {
            if (hits.size >= most) break
            val start = span.start.coerceIn(0, text.count)
            val range = Span(start, span.end.coerceIn(start, text.count))
            check()
            needle?.find(text, range, most, hits, check)
            machine?.let { scan(it, text, range, most, hits, check) }
        }
        return hits
    }

    private fun scan(machine: Machine, text: Units, range: Span, most: Int, hits: ArrayList<Hit>, check: () -> Unit) {
        if (machine.find(text, range, most, hits, check)) return
        var at = maxOf(range.start, hits.lastOrNull()?.range?.end ?: 0)
        while (at < range.end && hits.size < most) {
            val next = text.lineAfter(text.lineEnd(at)).let { if (it < 0) text.count else it }
            machine.find(text, Span(at, minOf(next, range.end)), most, hits, check)
            at = next
        }
    }

    // endregion
    // region 换

    /** 这一处换成什么。正则里 `$1` 是第一组，`$0` 是整处，`$$` 是美元符号，`\n`、`\t` 是换行和制表符；不是正则就照字面。 */
    fun replacement(hit: Hit, text: Units, words: String): String = Filler(words, query.isRegex, text.newline).fill(hit, text)

    /** 这几处都换掉。`hits` 从前往后排。 */
    fun change(hits: List<Hit>, text: Units, words: String): TextChange {
        val filler = Filler(words, query.isRegex, text.newline)
        return TextChange(hits.asReversed().map { TextEdit(it.range, filler.fill(it, text)) })
    }

    // endregion

    companion object {
        /** 从选中的地方往后（往前）的下一处是第几个，到头了绕回去，一处都没有是空的。`hits` 是 [all] 给的。 */
        fun next(select: Span, hits: List<Hit>, isBackward: Boolean = false): Int? {
            if (hits.isEmpty()) return null
            // 正停在没有字的一处上，要再往前走，不然原地打转。
            if (isBackward) {
                val after = hits.partition { it.range.end > select.start || it.range == select }
                return if (after > 0) after - 1 else hits.size - 1
            }
            val after = hits.partition { it.range.start >= select.end && it.range != select }
            return if (after < hits.size) after else 0
        }

        private fun compile(query: Query): Machine {
            val reader = RuleReader(query.words, !query.isCaseSensitive)
            val rule = reader.read()
            val edge = Rule.At(Rule.Spot.EDGE)
            return Machine(if (query.isWholeWord) Rule.Row(listOf(edge, rule, edge)) else rule, reader.groups)
        }
    }
}

/** 前一半都不合 `isPast`、后一半都合的，后一半从第几个开始。 */
internal inline fun <T> List<T>.partition(isPast: (T) -> Boolean): Int {
    var low = 0
    var high = size
    while (low < high) {
        val middle = (low + high) / 2
        if (isPast(this[middle])) high = middle else low = middle + 1
    }
    return low
}

/** 照字面找的几个字。 */
private class Needle(query: Query) {
    private val isCaseBlind = !query.isCaseSensitive
    private val isWhole = query.isWholeWord

    /** 换行都写成 `\n`，不分大小写的都是小写。 */
    private val units = query.words.evenLines().let { if (isCaseBlind) CharArray(it.length) { at -> LetterCase.small[it[at].code] } else it.toCharArray() }

    /** 头一个、末一个是不是西文的字，不是就不用看外面。 */
    private val isHeadWordy = isWordy(query.words.codePointAt(0))
    private val isTailWordy = isWordy(query.words.codePointBefore(query.words.length))

    fun find(text: Units, range: Span, most: Int, hits: ArrayList<Hit>, check: () -> Unit) {
        var at = range.start
        while (at < range.end && hits.size < most) {
            check()
            at = find(text, at, minOf(at + STRIDE, range.end), range.end, most, hits)
        }
    }

    /** 从 `from` 到 `stop` 之间开头的，不能超过 `end`。给出接着从哪里找。 */
    private fun find(text: Units, from: Int, stop: Int, end: Int, most: Int, hits: ArrayList<Hit>): Int = text.bare { chars, base ->
        val small = LetterCase.small
        val first = units[0]
        // 不分大小写的，头一个字大写、小写各是哪个，不用每个字都去查表。
        val hasReturn = first == '\n'
        var at = from
        while (at < stop) {
            val unit = chars[base + at]
            val isHead = if (isCaseBlind) small[unit.code] == first else unit == first
            val tail = if (isHead || hasReturn && unit == '\r') match(text, at, end) else -1
            if (tail < 0 || isWhole && !isApart(text, at, tail)) {
                at++
                continue
            }
            hits.add(Hit(Span(at, tail)))
            if (hits.size == most) return end
            at = tail
        }
        return at
    }

    /** 从 `start` 开始对得上的话，到哪里为止。对不上是 -1。 */
    private fun match(text: Units, start: Int, end: Int): Int {
        var at = start
        for (want in units) {
            if (at >= end) return -1
            val unit = text[at]
            if (want == '\n' && unit == '\r') {
                // 一对 \r\n 算一个换行，只露出一半的不算。
                val isPair = text[at + 1] == '\n'
                if (isPair && at + 1 == end) return -1
                at += if (isPair) 2 else 1
            } else {
                if ((if (isCaseBlind) LetterCase.small[unit.code] else unit) != want) return -1
                at++
            }
        }
        return at
    }

    private fun isApart(text: Units, from: Int, to: Int): Boolean =
        !(isHeadWordy && from > 0 && isWordy(text.codeBefore(from))) && !(isTailWordy && to < text.count && isWordy(text.codeAt(to)))

    private companion object {
        /** 看这么多字就问一次还要不要。 */
        const val STRIDE = 1 shl 20
    }
}

/** 一个字变成小写是哪个字。变了以后不止一个字的当作没有小写，前后的位置才对得上。 */
internal object LetterCase {
    // 只有 İ 变成小写是两个字。
    val small = CharArray(1 shl 16) { code -> if (code == 0x130 || code in 0xD800..0xDFFF) code.toChar() else Character.toLowerCase(code).toChar() }
}

/** 不管是哪种换行，都写成 `\n`。 */
internal fun String.evenLines(): String = if ('\r' in this) replace("\r\n", "\n").replace('\r', '\n') else this

/** 替换成什么，先拆好，一处一处地填。 */
private class Filler(words: String, isRegex: Boolean, newline: String) {
    /** 一段照写的字，后面跟着第几组。[group] 是 -1 的后面没有。 */
    private class Part(val words: String, val group: Int)

    private val parts = ArrayList<Part>()

    /** 新写的换行照这一篇原来的来。 */
    init {
        val units = words.evenLines()
        if (isRegex) split(units, newline) else parts.add(Part(units.replace("\n", newline), -1))
    }

    private fun split(units: String, newline: String) {
        val plain = StringBuilder()
        var at = 0
        while (at < units.length) {
            val unit = units[at]
            val next = units.getOrElse(at + 1) { END }
            at += 2
            when {
                unit == '\\' && next == 'n' -> plain.append(newline)
                unit == '\\' && next == 'r' -> {
                    plain.append('\r')
                    // 写明了 `\r\n` 的就是这两个。
                    if (units.startsWith("\\n", at)) {
                        plain.append('\n')
                        at += 2
                    }
                }
                unit == '\\' && next == 't' -> plain.append('\t')
                unit == '\\' && (next == '\\' || next == '$') || unit == '$' && next == '$' -> plain.append(next)
                unit == '$' && next.isAsciiDigit -> {
                    parts.add(Part(plain.toString(), next - '0'))
                    plain.clear()
                }
                else -> {
                    if (unit == '\n') plain.append(newline) else plain.append(unit)
                    at--
                }
            }
        }
        parts.add(Part(plain.toString(), -1))
    }

    fun fill(hit: Hit, text: Units): String {
        if (parts.size == 1) return parts[0].words
        val out = StringBuilder()
        // 两位的组号真有那么多组才算两位，不然后一个是普通的数字。
        var eaten = 0
        parts.forEachIndexed { index, part ->
            out.append(part.words, eaten, part.words.length)
            eaten = 0
            if (part.group < 0) return@forEachIndexed
            var number = part.group
            val digit = parts[index + 1].words.getOrElse(0) { END }
            if (digit.isAsciiDigit && number * 10 + (digit - '0') in 1..hit.groups.size) {
                number = number * 10 + (digit - '0')
                eaten = 1
            }
            when {
                number == 0 -> out.append(text.string(hit.range))
                number <= hit.groups.size -> hit.groups[number - 1]?.let { out.append(text.string(it)) }
                else -> out.append('$').append(number)
            }
        }
        return out.toString()
    }
}
