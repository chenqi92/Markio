package com.welape.markio.text

/**
 * 认一段内容里的强调、链接、代码和公式，结果接在 `chunk.nodes` 后面。`start` 是这一块在整篇里的起点。
 *
 * 先从头到尾扫一遍，把整段的（代码、公式、双链）记成 `pieces`，成对的（强调、链接）记成
 * `marks`，剩下的空隙就是文字。最后按位置排成树。
 */
internal class InlineParser(private val source: Units, val names: Names, val chunk: Chunk, private val start: Int) {
    /** 正在认的内容。多半就是原文里的一段；分了几行、去掉过前缀的才另抄一份。 */
    var text = source

    /** 另抄的那一份。空的就是没有抄，`text` 从原文的 `shift` 开始。 */
    private var content: Content? = null
    private var shift = 0
    var at = 0

    val pieces = ArrayList<Piece>()
    val marks = ArrayList<Mark>()
    val signs = ArrayList<Sign>()
    var lastSign = -1
    val brackets = ArrayList<Bracket>()

    /** 每种记号往前找到哪里为止。 */
    val floors = IntArray(24)

    /** 外面这几个方括号里面已经有链接了，不能再当链接。 */
    var deadBrackets = 0
    val entities = ArrayList<Found>()
    var hasMail = false
        private set

    /** 找过一遍没有结尾的几种写法，后面不用再找。 */
    private var ticks: Map<Int, Int>? = null
    val unclosed = HashSet<Char>()

    /** 不能再分的一段。`start` 到 `end` 是它占的地方，`from`、`to` 是内容。 */
    class Piece(val kind: Kind, val start: Int, val end: Int, val from: Int, val to: Int, val link: Int = 0, val detail: Int = 0)

    /** 有头有尾、里面还有东西的一段。`node` 是排树时它在 `chunk.nodes` 里的下标。 */
    class Mark(val kind: Kind, val start: Int, val from: Int, val to: Int, val end: Int, val link: Int = 0) {
        var node = 0
    }

    /** `signs` 是开始时已经有几个强调记号。 */
    class Bracket(val isImage: Boolean, val start: Int, val from: Int, val signs: Int) {
        var hasInner = false
    }

    /** 解出来的一个实体。 */
    class Found(val start: Int, val end: Int, val text: String)

    val isCopied: Boolean get() = content != null

    /** `text` 里的位置换成块里的。 */
    fun origin(at: Int): Int = (content?.origin(at) ?: (shift + at)) - start

    fun origin(from: Int, to: Int): Span {
        val start = origin(from)
        return Span(start, if (from >= to) start else origin(to - 1) + 1)
    }

    fun parse(segments: List<Segment>) {
        if (segments.isEmpty()) return
        val whole = if (Content.isContiguous(segments, source)) {
            content = null
            shift = segments[0].from
            source.part(shift, segments[segments.size - 1].to - shift)
        } else {
            Content(segments, source).also { content = it }.text
        }
        text = whole.part(0, whole.trim(0, whole.count).end)
        at = 0
        lastSign = -1
        deadBrackets = 0
        hasMail = false
        ticks = null
        pieces.clear()
        marks.clear()
        signs.clear()
        brackets.clear()
        entities.clear()
        unclosed.clear()
        while (at < text.count) {
            val unit = text[at]
            if (unit.code < 128 && special[unit.code]) step(unit) else at++
        }
        pairSigns(0)
        trailingBlockId()
        emit()
    }

    private fun step(unit: Char) {
        val start = at
        when (unit) {
            '\n' -> lineBreak()
            '\\' -> backslash()
            '`' -> if (!code()) at = start + text.run(unit, start)
            '%' -> if (!comment()) at = start + 1
            '$' -> if (!math()) at = maxOf(at, start + 1)
            '&' -> {
                val entity = Entity.scan(text, at, text.count)
                at += entity?.length ?: 1
                if (entity != null) entities.add(Found(start, at, entity.text))
            }
            '<' -> if (!angle()) at = start + 1
            '*', '_', '~', '=' -> sign(unit)
            '[' -> if (text[at + 1] != '[' || !wiki(isEmbed = false)) openBracket(isImage = false)
            '!' -> if (text[at + 1] != '[' || text[at + 2] == '^') {
                at++
            } else if (text[at + 2] != '[' || !wiki(isEmbed = true)) {
                openBracket(isImage = true)
            }
            ']' -> closeBracket()
            ':', 'w' -> if (!bareLink()) at = start + 1
            else -> {
                hasMail = true
                at++
            }
        }
    }

    // region 换行和转义

    /** 前面已经认出来的到哪里为止，往回看不能越过它。 */
    val floor: Int get() = maxOf(pieces.lastOrNull()?.end ?: 0, entities.lastOrNull()?.end ?: 0)

    private fun lineBreak() {
        val floor = floor
        val newline = at
        var start = at
        while (start > floor && text[start - 1].isSpace) start--
        val isHard = at > 1 && text[at - 1] == ' ' && text[at - 2] == ' '
        at = text.skipBlanks(at + 1, text.count)
        pieces.add(Piece(if (isHard) Kind.HARD_BREAK else Kind.SOFT_BREAK, start, at, newline, newline + 1))
    }

    private fun backslash() {
        val start = at
        val next = text[at + 1]
        if (next == '\n') {
            at = text.skipBlanks(at + 2, text.count)
            pieces.add(Piece(Kind.HARD_BREAK, start, at, start + 1, start + 2))
        } else if (next.isPunctuation) {
            at += 2
            pieces.add(Piece(Kind.ESCAPE, start, at, start + 1, at))
        } else {
            at++
        }
    }

    // endregion
    // region 代码和公式

    /** 从 `from` 起找一样长的一串反引号，返回它的开头，没有就是 -1。 */
    private fun closingTicks(length: Int, from: Int): Int {
        ticks?.let { if ((it[length] ?: -1) < from) return -1 }
        val seen = HashMap<Int, Int>()
        var tick = text.find('`', from, text.count)
        while (tick >= 0) {
            val run = text.run('`', tick)
            if (run == length) return tick
            seen[run] = tick
            tick = text.find('`', tick + run, text.count)
        }
        if (ticks == null) ticks = seen
        return -1
    }

    private fun comment(): Boolean {
        if (text[at + 1] != '%') return false
        val close = findPercentClose(text, at + 2, text.count)
        if (close < 0) return false
        val start = at
        at = close + 2
        pieces.add(Piece(Kind.COMMENT_SPAN, start, at, start + 2, close))
        return true
    }

    private fun trailingBlockId() {
        val end = text.count
        var minPos = floor
        for (m in marks) if (m.end > minPos) minPos = m.end
        var i = end
        while (i > minPos && isBlockIdChar(text[i - 1])) i--
        if (i == end || i <= minPos || text[i - 1] != '^') return
        val caret = i - 1
        if (caret > minPos && text[caret - 1].isSpace) {
            var ws = caret - 1
            while (ws > minPos && text[ws - 1].isSpace) ws--
            if (ws == 0) return
            pieces.add(Piece(Kind.BLOCK_ID_SPAN, ws, end, caret + 1, end))
        } else if (pieces.isNotEmpty()) {
            val last = pieces[pieces.size - 1]
            if ((last.kind == Kind.SOFT_BREAK || last.kind == Kind.HARD_BREAK) && last.end == caret && last.start > 0) {
                pieces[pieces.size - 1] = Piece(Kind.BLOCK_ID_SPAN, last.start, end, caret + 1, end)
            }
        }
    }

    private fun code(): Boolean {
        val start = at
        val length = text.run('`', at)
        val close = closingTicks(length, at + length)
        if (close < 0) return false
        at = close + length
        val inner = inner(start + length, close)
        pieces.add(Piece(Kind.CODE_SPAN, start, at, inner.start, inner.end))
        return true
    }

    /** 两头各有一个空格的，那是为了隔开反引号，不算内容。 */
    private fun inner(from: Int, to: Int): Span {
        fun isGap(at: Int) = text[at] == ' ' || text[at] == '\n'
        val isPadded = to - from > 1 && isGap(from) && isGap(to - 1) && (from until to).any { !isGap(it) }
        return if (isPadded) Span(from + 1, to - 1) else Span(from, to)
    }

    private fun math(): Boolean {
        val start = at
        val length = text.run('$', at)
        if (length == 1 && text[at + 1] == '`') {
            val ticks = text.run('`', at + 1)
            val from = at + 1 + ticks
            val close = closingTicks(ticks, from)
            if (close < 0 || text[close + ticks] != '$') return false
            at = close + ticks + 1
            val inner = inner(from, close)
            pieces.add(Piece(Kind.MATH_SPAN, start, at, inner.start, inner.end))
            return true
        }
        val from = at + length
        val close = if (length <= 2) closingDollars(length, from) else -1
        val isMath = close >= 0 && if (length == 2) text.trim(from, close).start < close else !isProse(from, close)
        if (!isMath) {
            // 只当前面这几个是文字，后面的可能是真公式的开头。
            at = from
            return false
        }
        at = close + length
        pieces.add(Piece(Kind.MATH_SPAN, start, at, from, close, detail = if (length == 2) 1 else 0))
        return true
    }

    private fun closingDollars(length: Int, from: Int): Int {
        if (length == 1 && text[from].isSpace) return -1
        var at = from
        while (true) {
            val sign = text.find('$', at, text.count)
            if (sign < 0 || length == 1 && text[sign - 1].isSpace) return -1
            var slashes = sign
            while (slashes > from && text[slashes - 1] == '\\') slashes--
            if ((sign - slashes) % 2 == 1) {
                at = sign + 1
                continue
            }
            // `$5 和 $10`：后面跟着数字的不是结尾。
            if (length == 1 && text[sign + 1].isAsciiDigit) return -1
            val run = minOf(length, text.run('$', sign))
            if (run == length) return sign
            at = sign + run
        }
    }

    /**
     * 两个 `$` 之间的是不是一句普通的话：“$5，比 US$ 便宜”。
     *
     * 有任何 TeX 记号就当公式；没有记号而夹着中文标点，或者以数字开头又含汉字的，当普通文字。
     * `$速度$`、`$10 km$` 这类拿不准的仍算公式。
     */
    private fun isProse(from: Int, to: Int): Boolean {
        var at = from
        var first = END
        var hasSign = false
        var hasWord = false
        while (at < to) {
            val unit = text[at]
            // `\$5` 写的就是钱，不是 TeX 命令。
            if (unit == '\\' && at + 1 < to && text[at + 1] == '$') {
                at += 2
                continue
            }
            if (first == END) first = unit
            if (unit in "\\^_={}<>") return false
            if (unit.code >= 128) {
                val code = text.codeAt(at)
                hasSign = hasSign || isCjkPunctuation(code)
                hasWord = hasWord || isHanOrKana(code) || isHangul(code)
            }
            at++
        }
        return hasSign || hasWord && first.isAsciiDigit
    }

    // endregion

    private companion object {
        /** 停下来看一眼的字，别的一路跳过去。 */
        val special = BooleanArray(128).also { for (unit in "\n\\&<*_~=$%[]!:w@`") it[unit.code] = true }
    }
}
