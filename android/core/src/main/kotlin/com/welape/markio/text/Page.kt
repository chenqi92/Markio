package com.welape.markio.text

/**
 * 按下回车、退格、Tab，点了加粗、标题这些按钮，文字该怎么改。
 *
 * 没有特别的就返回空的，照系统平常的来。回车是另起一段，不是换行：Markdown 里只换一行，前后还是同一段。
 */
internal class Page(document: Document) {
    val text = document.text
    private val screen = Screen(document, 0, null)

    /** 每一块的第一行是全篇第几行，最后多一个总数。 */
    private val firsts = IntArray(document.chunks.size + 1).also {
        for (chunk in document.chunks.indices) it[chunk + 1] = it[chunk] + screen.rowCount(chunk)
    }

    /** 一行的样子，位置按整篇算。 */
    class Line(
        val look: PaintLine,
        /** 引用、列表的记号过去以后，内容从哪里开始。 */
        val inner: Int,
        /** 不含换行符。 */
        val tail: Int,
    ) {
        val start: Int get() = look.range.start
        val kind: PaintKind get() = look.kind
        val quote: Int get() = look.quote
        val level: Int get() = look.level
        val bullet: PaintBullet? get() = look.bullet

        /** 正文是原样照抄的，里面的记号不当记号。 */
        val isVerbatim: Boolean
            get() = when (kind) {
                PaintKind.Code, PaintKind.Credential, PaintKind.Fence, PaintKind.Front, PaintKind.Html, PaintKind.Math -> true
                else -> false
            }
        val isTable: Boolean get() = kind == PaintKind.TableHead || kind == PaintKind.TableRule || kind == PaintKind.Table
        val isBlank: Boolean get() = kind == PaintKind.Gap || kind == PaintKind.Blank
    }

    val count: Int get() = firsts[firsts.size - 1]

    operator fun get(at: Int): Line {
        val chunk = minOf(firsts.lastAt(at), firsts.size - 2)
        return screen.line(chunk, at - firsts[chunk])
    }

    fun line(at: Int): Int {
        val chunk = screen.chunk(at)
        return firsts[chunk] + screen.row(at, chunk)
    }

    /** 选区要在文字里面，不能切开一个字。 */
    private fun holds(select: Span): Boolean {
        fun isWhole(at: Int) = at == text.count || at < text.count && !text[at].isLowSurrogate()
        return select.start >= 0 && isWhole(select.start) && isWhole(select.end)
    }

    /** 引用、列表记号和缩进过去以后，什么都没写。 */
    fun isEmpty(line: Line): Boolean = text.trim(line.inner, line.tail).start >= line.tail

    /** 换行符照这一篇原来的写法。 */
    val newline: String
        get() {
            val first = text.find('\n', 0, text.count)
            return if (first > 0 && text[first - 1] == '\r') "\r\n" else "\n"
        }

    /** 从行首到 `to`，引用的记号照抄，别的都换成空格：下一行用它开头，还在同一层里。 */
    fun margin(line: Line, to: Int): String = text.string(line.start, to).replace(notMargin, " ")

    // region 列表

    /** 列表里的一项，连同它下面的，到哪一行为止（不含）。 */
    fun itemEnd(at: Int): Int {
        val line = this[at]
        var end = at + 1
        while (end < count) {
            val next = this[end]
            val isInside = next.level > line.level || next.level == line.level && next.bullet == null
            if (next.quote < line.quote || !isInside) break
            end++
        }
        return end
    }

    /** 同一个列表里的上一项，没有就是 -1。 */
    fun itemBefore(at: Int): Int {
        val line = this[at]
        for (before in at - 1 downTo 0) {
            val other = this[before]
            if (other.level < line.level || other.quote < line.quote) return -1
            if (other.level == line.level && other.bullet != null) return before
        }
        return -1
    }

    /** 这一行所在的那一项，从哪一行开始。不在列表里就是 -1。 */
    fun itemOf(at: Int): Int {
        val level = this[at].level
        if (level == 0) return -1
        return (at downTo 0).firstOrNull { this[it].level == level && this[it].bullet != null } ?: -1
    }

    // endregion

    fun press(key: TextKey, select: Span): Typed? {
        if (!holds(select)) return null
        return when (key) {
            TextKey.Enter -> enter(select)
            TextKey.Backspace -> backspace(select)
            TextKey.Tab -> tab(select, isDeeper = true)
            TextKey.BackTab -> tab(select, isDeeper = false)
            TextKey.Strong -> toggle(Style.STRONG, select)
            TextKey.Emphasis -> toggle(Style.EMPHASIS, select)
            TextKey.Strike -> toggle(Style.STRIKE, select)
            TextKey.Highlight -> toggle(Style.HIGHLIGHT, select)
            TextKey.Code -> toggle(Style.CODE, select)
            TextKey.Link -> link(select)
            TextKey.Check -> check(select.start)
            is TextKey.Insert -> insert(key.block, select)
            TextKey.Body, is TextKey.Heading, TextKey.Dots, TextKey.Numbers, TextKey.Tasks, TextKey.Quote -> setBlock(key, select)
        }
    }

    private companion object {
        val notMargin = Regex("[^>\t]")
    }
}

/** 一次按键要改的地方：从前往后，互不重叠，位置都按改之前的算。 */
internal class Typed(val edits: List<TextEdit>, val select: Span) {
    companion object {
        /** 光标跟着文字走。 */
        fun keeping(edits: List<TextEdit>, select: Span): Typed {
            val sorted = edits.inOrder()
            val start = follow(sorted, select.start)
            return Typed(sorted, Span(start, maxOf(start, follow(sorted, select.end))))
        }

        /** 只挪光标。 */
        fun go(select: Span): Typed = Typed(emptyList(), select)

        /** 换掉一处，光标停在新字后面。 */
        fun put(text: String, range: Span): Typed = Typed(listOf(TextEdit(range, text)), Span.at(range.start + text.length))

        /** 改完以后，原来在 `at` 的光标到了哪里。正好插在光标上的，光标在新字后面。 */
        private fun follow(edits: List<TextEdit>, at: Int): Int {
            var shift = 0
            for ((range, text) in edits) {
                if (range.end <= at) {
                    shift += text.length - range.length
                } else if (range.start < at) {
                    return range.start + shift + text.length
                }
            }
            return at + shift
        }
    }
}

/** 从前往后排，同一处的保持原来的先后。 */
internal fun List<TextEdit>.inOrder(): List<TextEdit> = sortedWith(compareBy({ it.range.start }, { it.range.end }))
