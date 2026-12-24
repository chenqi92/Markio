package com.welape.markio.text

/** 一个光标要换掉的一段，和改完以后它在新字里的哪里。不写就停在新字后面。 */
internal class Swap(val range: Span, val text: String, val anchor: Int = text.length, val head: Int = anchor)

/** 源码视图里打字的规矩：括号引号成对、回车接缩进、一格有多宽。`name` 是文件的扩展名或者语言的名字。 */
internal class Source(name: String?) {
    private val language = name?.lowered()

    val isMarkdown: Boolean get() = language == "markdown" || language == "md"

    /** 加注释前后写什么。没有单行写法的包起来，后一个不是空的；不认识的语言没有。 */
    val comment: Pair<String, String>?
        get() {
            if (isMarkdown) return "<!--" to "-->"
            val rules = CodeLanguage.named(language ?: return null) ?: return null
            // 和 scss 是同一套颜色，可是只认包起来的写法。
            if (language != "css") rules.line.firstOrNull()?.let { return it to "" }
            return rules.block
        }

    // region 成对

    /** 打了几个字。只有单个的括号和引号特别，别的照原样。 */
    fun type(words: String, caret: Caret, text: Units): Swap {
        val range = caret.range
        val at = range.start
        val plain = Swap(range, words)
        val sign = words.singleOrNull() ?: return plain
        val isQuote = sign in QUOTES
        val close = brackets[sign]
        if (!range.isEmpty) {
            val end = close ?: if (isQuote || isMarkdown && sign in MARKS) sign else return plain
            // 包起来以后还选着，光标在原来那一头。
            return Swap(range, sign + text.string(range) + end, caret.anchor - at + 1, caret.head - at + 1)
        }
        val isOver = Swap(Span.at(at), "", 1)
        val near = near(at, text)
        if (isQuote) {
            // 正在引号里面，再打一个就是出去。
            if (at < text.count && text[at] == sign && isInside(sign, near.start, at, text)) return isOver
            val isAlone = at > near.start && (text[at - 1] == sign || text[at - 1] == '\\' || isWordy(text.codeBefore(at)))
            return if (isAlone || !hasRoom(at, text)) plain else Swap(Span.at(at), "$sign$sign", 1)
        }
        if (close != null) {
            val (opens, closes) = loose(sign, close, at, near, text)
            return if (closes > opens || !hasRoom(at, text)) plain else Swap(Span.at(at), "$sign$close", 1)
        }
        val open = opens[sign]
        if (open != null && at < text.count && text[at] == sign) {
            val (opens, closes) = loose(open, sign, at, near, text)
            return if (closes >= opens) isOver else plain
        }
        return plain
    }

    // endregion
    // region 回车

    fun enter(range: Span, text: Units, newline: String): Swap {
        val at = range.start
        val start = text.lineStart(at)
        val indent = text.string(start, text.skipBlanks(start, at))
        val plain = Swap(range, newline + indent)
        // Markdown 里多缩进几格就成了代码。
        if (isMarkdown) return plain
        var last = at
        while (last > start && text[last - 1].isBlank) last--
        val close = (if (last > start) text[last - 1] else return plain).let { if (it in "([{") brackets.getValue(it) else return plain }
        val deeper = newline + indent + unit(at, text)
        if (range.end >= text.count || text[range.end] != close) return Swap(range, deeper)
        return Swap(range, deeper + newline + indent, deeper.length)
    }

    /** 一格缩进怎么写：看附近的行，用制表符的就是制表符，不然看上下两行最少差几格。 */
    fun unit(near: Int, text: Units): String {
        var line = text.lineStart(near)
        repeat(NEAR_LINES) { if (line > 0) line = text.lineStart(text.before(line)) }
        // 一篇的第一行和顶着头写的比，从中间看起的没有上一行。
        var last = if (line == 0) 0 else -1
        var least = Int.MAX_VALUE
        var seen = 0
        while (line >= 0 && seen++ < NEAR_LINES * 2) {
            val end = text.lineEnd(line)
            val inner = text.skipBlanks(line, end)
            if (text.find('\t', line, inner) >= 0) return "\t"
            if (inner < end) {
                // 差一格的多半是为了对齐。
                val step = Math.abs(inner - line - last)
                if (last >= 0 && step > 1) least = minOf(least, step)
                last = inner - line
            }
            line = text.lineAfter(end)
        }
        return " ".repeat(if (least <= 8) least else TAB)
    }

    // endregion

    companion object {
        private const val QUOTES = "\"'`"

        /** Markdown 里选中后也能包起来的记号。 */
        private const val MARKS = "*_~=$"
        private val brackets = listOf("()", "[]", "{}", "（）", "「」", "『』", "【】", "《》", "〈〉", "“”", "‘’").associate { it[0] to it[1] }
        private val opens = brackets.entries.associate { (open, close) -> close to open }

        /** 后面是这些的，照样补上另一半。 */
        private val stops = (opens.keys + QUOTES.toList() + ",;.:!?，。；：！？、".toList()).toSet()

        private const val NEAR_LINES = 50

        /** 光标正在空的一对中间。 */
        fun isPair(at: Int, text: Units): Boolean {
            if (at <= 0 || at >= text.count) return false
            val open = text[at - 1]
            if (open in QUOTES) return text[at] == open && isInside(open, near(at, text).start, at, text)
            return brackets[open] == text[at]
        }

        /** 前面的引号是单数。 */
        private fun isInside(sign: Char, from: Int, at: Int, text: Units): Boolean = (from until at).count { text[it] == sign } % 2 == 1

        /** 配不配得上只看这一行，再长也只看前后这么多字。 */
        private fun near(at: Int, text: Units): Span {
            val most = 2000
            var from = at
            var to = at
            while (from > 0 && at - from < most && !text[from - 1].isNewline) from--
            while (to < text.count && to - at < most && !text[to].isNewline) to++
            return Span(from, to)
        }

        /** 光标前面有几个没收尾的，后面有几个多出来的收尾。 */
        private fun loose(open: Char, close: Char, at: Int, near: Span, text: Units): Pair<Int, Int> {
            var opens = 0
            var depth = 0
            var closes = 0
            for (place in near.start until at) if (text[place] == open) opens++ else if (text[place] == close && opens > 0) opens--
            for (place in at until near.end) if (text[place] == open) depth++ else if (text[place] == close) if (depth > 0) depth-- else closes++
            return opens to closes
        }

        /** 后面紧跟着字的，多半是想从这里括起来，不补。 */
        private fun hasRoom(at: Int, text: Units): Boolean = at == text.count || text[at].isSpace || text[at] in stops
    }
}
