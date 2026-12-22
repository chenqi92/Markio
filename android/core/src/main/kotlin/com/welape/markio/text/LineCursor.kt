package com.welape.markio.text

/** 正在看的一行，和看到了哪里。制表符按 4 列一格算。 */
internal class LineCursor(private val text: Units, var next: Int = 0) {
    var start = 0
        private set

    /** 不含换行符。`next` 是下一行的开头。 */
    var end = 0
        private set

    var offset = 0
        private set
    var column = 0
        private set

    /** 从 `offset` 起第一个不是空白的字，和它在第几列。 */
    var head = 0
        private set
    private var headColumn = 0
    var isBlank = false
        private set

    /** 一个制表符只用掉了一半，剩下的列数要补成空格。 */
    var pad = 0
        private set

    val indent: Int get() = headColumn - column
    val headUnit: Char get() = if (head < end) text[head] else END

    /** 这一行是单独的 `$$`。 */
    val isMathFence: Boolean get() = indent < 4 && headUnit == '$' && text.run('$', head) == 2 && isBlankFrom(head + 2)

    fun copy(): LineCursor {
        val other = LineCursor(text, next)
        other.start = start
        other.end = end
        other.offset = offset
        other.column = column
        other.head = head
        other.headColumn = headColumn
        other.isBlank = isBlank
        other.pad = pad
        return other
    }

    fun read() {
        start = next
        var at = next
        while (at < text.count && !text[at].isNewline) at++
        end = at
        if (at < text.count) at += if (text[at] == '\r' && text[at + 1] == '\n') 2 else 1
        next = at
        // 文件开头的 BOM 不算内容。
        offset = if (start == 0 && text[0] == '\uFEFF') 1 else start
        column = 0
        head = start
        headColumn = 0
        pad = 0
        findHead()
    }

    private fun findHead() {
        if (head <= offset) {
            head = offset
            headColumn = column
            while (head < end) {
                headColumn += when (text[head]) {
                    ' ' -> 1
                    '\t' -> 4 - headColumn % 4
                    else -> break
                }
                head++
            }
        }
        isBlank = head >= end
    }

    /** 过去几个字。 */
    fun skipTo(place: Int) {
        while (offset < place && offset < end) {
            column += widthAt(offset)
            offset++
        }
        pad = 0
        findHead()
    }

    /** 过去几列。 */
    fun skipColumns(columns: Int) {
        var left = columns
        while (left > 0 && offset < end) {
            val width = widthAt(offset)
            val used = minOf(left, width)
            column += used
            left -= used
            pad = width - used
            if (pad == 0) offset++
        }
        findHead()
    }

    private fun widthAt(at: Int): Int = if (text[at] == '\t') 4 - column % 4 else 1

    /** 紧挨着的一个空格，或者制表符的一列。 */
    fun skipBlank() {
        if (offset < end && text[offset].isBlank) skipColumns(1)
    }

    fun skipQuoteMark(): Boolean {
        if (indent >= 4 || headUnit != '>') return false
        skipTo(head + 1)
        skipBlank()
        return true
    }

    /** 从 `from` 起到行尾都是空白。 */
    fun isBlankFrom(from: Int): Boolean = text.skipBlanks(from, end) == end
}
