package com.welape.markio.text

internal object Table {
    /** 一行分成几格，两头的竖线不算。`\|` 不隔开。 */
    fun cells(text: Units, from: Int, to: Int): List<Span> {
        val end = text.trim(from, to).end
        val cells = ArrayList<Span>()
        var at = if (from < end && text[from] == '|') from + 1 else from
        while (at < end) {
            val start = at
            while (at < end && text[at] != '|') at += if (text[at] == '\\') 2 else 1
            at = minOf(at, end)
            cells.add(Span(start, at))
            at++
        }
        return cells
    }

    /** `| :-- | --: |` 这一行说明各列怎么对齐。不是这样的行返回空的。 */
    fun aligns(text: Units, from: Int, to: Int): List<PaintCell.Align>? {
        for (at in from until to) {
            val unit = text[at]
            if (unit != '-' && unit != '|' && unit != ':' && !unit.isBlank) return null
        }
        val aligns = cells(text, from, to).map { cell ->
            val inner = text.trim(cell.start, cell.end)
            if (inner.isEmpty) return null
            val left = text[inner.start] == ':'
            val right = text[inner.end - 1] == ':'
            val first = inner.start + if (left) 1 else 0
            val dashes = inner.end - first - if (right) 1 else 0
            if (dashes <= 0 || text.run('-', first) != dashes) return null
            if (left && right) PaintCell.Align.CENTER else if (right) PaintCell.Align.END else PaintCell.Align.START
        }
        return aligns.ifEmpty { null }
    }
}

/** 提示块的第一行：类型，和标题从哪里开始。 */
internal class Callout(val kind: String, val title: Int) {
    companion object {
        /** `> [!tip]- 标题`，`quote` 是 `>` 的位置。 */
        fun header(text: Units, quote: Int, end: Int): Callout? {
            val open = if (text[quote + 1] == ' ') quote + 2 else quote + 1
            if (open + 2 >= end || text[open] != '[' || text[open + 1] != '!') return null
            val close = text.find(']', open + 2, end)
            if (close <= open + 2) return null
            var title = close + 1
            if (title < end && (text[title] == '+' || text[title] == '-')) title++
            if (title < end && !isWhite(text.codeAt(title))) return null
            return Callout(kind(text.string(open + 2, close).substringBefore('|')), minOf(title + 1, end))
        }

        /** GitHub 和 Obsidian 的写法合成同一套名字。认不出的原样留着，界面按普通提示画。 */
        fun kind(name: String): String = when (val key = name.lowered().words().joinToString("-")) {
            "hint" -> "tip"
            "check", "done" -> "success"
            "help", "faq" -> "question"
            "attention" -> "warning"
            "fail", "missing" -> "failure"
            "error" -> "danger"
            "cite" -> "quote"
            "summary", "tldr" -> "abstract"
            else -> key
        }
    }
}

/** 放服务器地址、账号、密码的代码块。 */
internal object Credential {
    private val names = setOf("server", "conn", "connection", "credential", "credentials", "cred", "secret")

    /** 开头的字母数字是不是账号块的名字。`server{1}`、`server:prod` 也算，宁可多藏。 */
    fun isNamed(text: Units, from: Int, to: Int): Boolean {
        val start = text.skipBlanks(from, to)
        var at = start
        while (at < to && (text[at].isAsciiWord || text[at] == '-' || text[at] == '_')) at++
        return at - start in 4..11 && text.string(start, at).lowered() in names
    }

    /** 一行是不是账号块的开头。前面的缩进、引用和列表符号都不看，怎么嵌套都认得出。 */
    fun opener(text: Units, from: Int, to: Int): Stray? {
        val fence = fence(text, from, to) ?: return null
        val info = fence.at + fence.length
        // 反引号后面还有反引号的是一行之内的代码，不是围栏。
        if (fence.mark == '`' && text.find('`', info, to) >= 0) return null
        return fence.takeIf { isNamed(text, info, to) }
    }

    /** 一行里打头的围栏。 */
    private fun fence(text: Units, from: Int, to: Int): Stray? {
        for (at in from until to) {
            when (val unit = text[at]) {
                ' ', '\t', '>', '-', '*', '+', '.', ')', in '0'..'9' -> continue
                '`', '~' -> {
                    val length = text.run(unit, at)
                    return if (length >= 3) Stray(at, unit, length) else null
                }
                else -> return null
            }
        }
        return null
    }

    /**
     * 没写对的账号块：上一个代码块忘了结尾，包在 HTML 里，缩进多了，开头那一行被别的写法吞掉。
     * 照普通内容处理会把密码带进搜索和发布页，所以从它的开头藏到结尾。
     */
    fun strays(openers: List<Stray>, sketch: Sketch): List<Stray> {
        val found = ArrayList<Stray>()
        var next = 0
        sketch.nodes.forEachIndexed { index, node ->
            if (!node.kind.isLeaf) return@forEachIndexed
            while (next < openers.size && openers[next].at < node.end) {
                val opener = openers[next++]
                val fence = sketch.fences.firstOrNull { it.node == index }
                if (fence != null && opener.at >= node.start) {
                    // 用更长的、或者另一种围栏包起来，而且写完整的，是在演示写法。
                    val isQuoted = fence.isClosed && (fence.mark != opener.mark || fence.length > opener.length)
                    if (opener.at == node.start || isQuoted) continue
                }
                found.add(opener)
            }
        }
        while (next < openers.size) found.add(openers[next++])
        return found.map { it.copy(at = it.at - sketch.start) }
    }

    /** 从 `opener` 藏到哪里：结尾那一行的行尾，没有结尾就到文末。 */
    fun end(opener: Stray, text: Units): Int {
        val line = LineCursor(text, opener.at)
        line.read()
        while (line.next < text.count) {
            line.read()
            val fence = fence(text, line.start, line.end) ?: continue
            if (fence.mark == opener.mark && fence.length >= opener.length && line.isBlankFrom(fence.at + fence.length)) return line.end
        }
        return Int.MAX_VALUE
    }
}
