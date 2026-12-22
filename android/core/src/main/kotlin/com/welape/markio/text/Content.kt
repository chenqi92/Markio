package com.welape.markio.text

/** 叶子块里的一行内容，去掉了前面的引用记号和缩进。 */
internal data class Segment(
    val from: Int,
    val to: Int,
    /** 切开一个制表符时补上的空格。 */
    val pad: Int = 0,
    /** 后面接着换行。表格里 `\|` 前后是同一行的两段。 */
    val endsLine: Boolean = true,
)

/** 几行内容接成一段，记着每个字原来在哪里。行和行之间是一个 `\n`，不管原来怎么换行。 */
internal class Content(segments: List<Segment>, text: Units) {
    private val units = CharList()

    /** 第几段从 `units` 的哪里开始，对应原文的哪里。 */
    private val starts = IntArray(segments.size)
    private val origins = IntArray(segments.size)

    /** 上次找到了第几段。多半是从前往后问的，不用每次从头找。 */
    private var near = 0

    init {
        segments.forEachIndexed { index, segment ->
            units.add(' ', segment.pad)
            starts[index] = units.count
            origins[index] = segment.from
            units.add(text, segment.from, segment.to)
            if (segment.endsLine) units.add('\n')
        }
    }

    val text: Units = units.view()

    fun origin(at: Int): Int {
        if (starts.isEmpty()) return at
        if (at < starts[near]) near = 0
        if (near + 8 < starts.size && starts[near + 8] <= at) near = starts.lastAt(at)
        while (near + 1 < starts.size && starts[near + 1] <= at) near++
        return origins[near] + at - starts[near]
    }

    companion object {
        /** 原文里本来就连着的，不用抄一遍。 */
        fun isContiguous(segments: List<Segment>, text: Units): Boolean {
            var end = NONE
            for (segment in segments) {
                if (segment.pad > 0) return false
                if (end != NONE && (end + 1 != segment.from || text[end] != '\n')) return false
                end = if (segment.endsLine) segment.to else APART
            }
            return true
        }

        private const val NONE = -1

        /** 后面不管接什么都不算连着。 */
        private const val APART = -9
    }
}

/** 从小到大排好的，最后一个不超过 `value` 的在第几个。 */
internal fun IntArray.lastAt(value: Int): Int {
    var low = 0
    var high = size
    while (high - low > 1) {
        val middle = (low + high) / 2
        if (this[middle] <= value) low = middle else high = middle
    }
    return low
}

/** 链接写法里的几个部分，规则和 CommonMark 一样。 */
internal object LinkScan {
    /** 方括号里的名字，返回 `]` 后面的位置，不是就返回 -1。里面不能再有方括号。 */
    fun label(text: Units, at: Int): Int {
        if (text[at] != '[') return -1
        var end = at + 1
        while (end < text.count && end - at <= 1000) {
            end += when (text[end]) {
                ']' -> return end + 1
                '[' -> return -1
                '\\' -> if (text[end + 1].isPunctuation) 2 else 1
                else -> 1
            }
        }
        return -1
    }

    /** 地址在 `place`，不含尖括号；`end` 是整个写法的结尾。 */
    class Destination(val place: Span, val end: Int)

    fun destination(text: Units, at: Int): Destination? {
        if (at >= text.count) return null
        if (text[at] == '<') return angled(text, at)
        var end = at
        var depth = 0
        while (end < text.count) {
            val unit = text[end]
            if (unit == '\\' && text[end + 1].isPunctuation) {
                end += 2
                continue
            }
            if (unit == '(') {
                depth++
                if (depth > 32) return null
            } else if (unit == ')') {
                if (depth == 0) break
                depth--
            } else if (unit <= ' ' && unit != END || unit == '\u007f') {
                if (end == at) return null
                break
            }
            end++
        }
        return if (depth == 0) Destination(Span(at, end), end) else null
    }

    private fun angled(text: Units, at: Int): Destination? {
        var end = at + 1
        while (end < text.count) {
            when (text[end]) {
                '>' -> return Destination(Span(at + 1, end), end + 1)
                '<', '\n' -> return null
                '\\' -> end += 2
                else -> end++
            }
        }
        return null
    }

    /** 引号里的标题，返回后面的位置，不是就返回 -1。 */
    fun title(text: Units, at: Int): Int {
        val open = text[at]
        if (open != '"' && open != '\'' && open != '(') return -1
        val close = if (open == '(') ')' else open
        var end = at + 1
        while (end < text.count) {
            val unit = text[end]
            if (unit == '\\' && text[end + 1].isPunctuation) {
                end += 2
                continue
            }
            if (unit == close) return end + 1
            if (unit == '(' && open == '(') return -1
            end++
        }
        return -1
    }

    fun skipSpaces(text: Units, from: Int): Int {
        var at = from
        while (at < text.count && text[at].isSpace) at++
        return at
    }

    /** `end` 是整个定义的结尾，换行符后面。 */
    class Found(val key: String, val place: Span, val end: Int)

    /** `[名字]: 目标 '标题'`。 */
    fun definition(text: Units, at: Int): Found? {
        val label = label(text, at)
        if (label < 0 || text[label] != ':') return null
        val key = foldName(text.string(at + 1, label - 1))
        if (key.isEmpty()) return null
        val found = destination(text, skipLine(text, label + 1)) ?: return null
        var end = text.skipBlanks(found.end, text.count)
        val next = skipLine(text, found.end)
        val title = if (next > found.end) title(text, next) else -1
        if (title >= 0) {
            val after = text.skipBlanks(title, text.count)
            if (after >= text.count || text[after] == '\n') end = after
        }
        if (end < text.count && text[end] != '\n') return null
        return Found(key, found.place, minOf(end + 1, text.count))
    }

    /** 空白，中间最多换一行。 */
    private fun skipLine(text: Units, at: Int): Int {
        val end = text.skipBlanks(at, text.count)
        return if (text[end] == '\n') text.skipBlanks(end + 1, text.count) else end
    }
}
