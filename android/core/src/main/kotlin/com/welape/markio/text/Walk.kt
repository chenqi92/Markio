package com.welape.markio.text

// 在文字里走：一个字、一个词、一行、一列。

/** 位置在这一行的第几列。汉字占两列，制表符到下一个 4 的倍数，选一列的时候照它对齐。 */
object Columns {
    /** `start` 是这一行的开头。 */
    fun of(place: Int, start: Int, text: Units): Int = text.column(place, start)
}

// region 一行

/** 这个位置所在的一行从哪里开始。 */
internal fun Units.lineStart(from: Int): Int {
    var at = from
    while (at > 0 && !isLineStart(at)) at--
    return at
}

/** 这一行到哪里为止，不含换行符。 */
internal fun Units.lineEnd(from: Int): Int {
    var at = from
    while (at < count && !this[at].isNewline) at++
    return at
}

/** `end` 是这一行的末尾，下一行从哪里开始。最后一行是 -1。 */
internal fun Units.lineAfter(end: Int): Int = if (end >= count) -1 else end + if (this[end] == '\r' && this[end + 1] == '\n') 2 else 1

/** 一对 `\r\n` 中间不算。 */
internal fun Units.isLineStart(at: Int): Boolean = at == 0 || this[at - 1] == '\n' || this[at - 1] == '\r' && this[at] != '\n'

// endregion
// region 一个字

/** 绝大多数的字都是一个位置一个，不用细看：半角的、希腊和俄文字母、汉字、假名、拼好的韩文、全角的。 */
private fun isSimple(unit: Char): Boolean = when (unit.code) {
    13 -> false
    in 0..0x2FF, in 0x370..0x482, in 0x48A..0x52F, in 0x3000..0x3029, in 0x3030..0x3098, in 0x309B..0x30FF, in 0x4E00..0x9FFF, in 0xAC00..0xD7A3, in 0xFF01..0xFF60 -> true
    else -> false
}

/** 看上去是一个字的，再长也不会超过这么多。 */
private const val LONGEST = 64

/** 从 `at` 开始的一个字到哪里为止：带附标的、拼出来的表情、`\r\n` 都算一个。 */
internal fun Units.after(at: Int): Int {
    if (at >= count) return count
    if (isSimple(this[at]) && (at + 1 == count || isSimple(this[at + 1]))) return at + 1
    return at + Graphemes.next(string(at, minOf(at + LONGEST, count)), 0)
}

/** 到 `at` 为止的一个字从哪里开始。 */
internal fun Units.before(at: Int): Int {
    if (at <= 1) return 0
    if (isSimple(this[at - 1]) && isSimple(this[at - 2])) return at - 1
    // 退到一个肯定是字的开头的地方，再往回数。
    var from = at - 1
    while (from > 0 && at - from < LONGEST && !(isSimple(this[from]) && isSimple(this[from - 1]))) from--
    if (from > 0 && this[from].isLowSurrogate()) from--
    while (true) {
        val next = after(from)
        if (next >= at) return from
        from = next
    }
}

/** 落在一个字中间的，退到这个字的前面。 */
internal fun Units.floor(at: Int): Int = if (at <= 0 || at >= count) at else before(at + 1)

/** 在占两个位置的字中间。 */
internal fun Units.isInside(at: Int): Boolean = at > 0 && this[at - 1].isHighSurrogate() && this[at].isLowSurrogate()

// endregion
// region 一个词

/** 西文的字：字母、数字、下划线，和写在它们上面的附标。连着的算一个词。 */
internal fun isWordy(code: Int): Boolean = (isAlphabetOrNumber(code) || isMark(code) || code == '_'.code) && !isHanOrKana(code)

/** 连着的同一类算一个词。汉字之间不分词：那要词典，几端的词典不一样。 */
private enum class Sort { BLANK, NEWLINE, WORD, HAN, SIGN }

private fun sort(code: Int): Sort = when {
    code == 10 || code == 13 -> Sort.NEWLINE
    isWhite(code) -> Sort.BLANK
    isWordy(code) -> Sort.WORD
    isHanOrKana(code) -> Sort.HAN
    else -> Sort.SIGN
}

/** 往后到词尾。先过空格；在行尾就只过换行。 */
internal fun Units.wordAfter(from: Int): Int {
    if (from >= count) return count
    if (this[from].isNewline) return after(from)
    var at = from
    while (at < count && sort(codeAt(at)) == Sort.BLANK) at++
    return if (at == count || this[at].isNewline) at else runEnd(at)
}

/** 往前到词头。先过空格；在行首就只过换行。 */
internal fun Units.wordBefore(from: Int): Int {
    if (from <= 0) return 0
    if (this[from - 1].isNewline) return before(from)
    var at = from
    while (at > 0 && sort(codeBefore(at)) == Sort.BLANK) at--
    return if (at == 0 || this[at - 1].isNewline) at else runStart(at)
}

private fun Units.runEnd(from: Int): Int {
    val sort = sort(codeAt(from))
    var at = from
    while (at < count && sort(codeAt(at)) == sort) at += width(codeAt(at))
    return at
}

private fun Units.runStart(from: Int): Int {
    val sort = sort(codeBefore(from))
    var at = from
    while (at > 0 && sort(codeBefore(at)) == sort) at -= width(codeBefore(at))
    return at
}

/** 光标挨着的词，两边都是的取后面那个。 */
internal fun Units.word(at: Int): Span? {
    fun isWord(code: Int) = sort(code).let { it == Sort.WORD || it == Sort.HAN }
    if (at < count && isWord(codeAt(at))) {
        val isInside = at > 0 && sort(codeBefore(at)) == sort(codeAt(at))
        return Span(if (isInside) runStart(at) else at, runEnd(at))
    }
    return if (at > 0 && isWord(codeBefore(at))) Span(runStart(at), at) else null
}

// endregion
// region 一列

/** 制表符到下一个 4 的倍数。 */
internal const val TAB = 4

/** 从 `start` 到 `at` 占几列：汉字、表情两列，别的一列。`start` 是行首。 */
internal fun Units.column(at: Int, start: Int): Int {
    var column = 0
    var place = start
    while (place < at) {
        val next = after(place)
        column += width(place, next, column)
        place = next
    }
    return column
}

/** 这一行里第 `column` 列在哪里。落在一个字中间的，靠哪头近在哪头，一样近算前面。不够长就是行尾。 */
internal fun Units.place(column: Int, start: Int, end: Int): Int {
    var now = 0
    var place = start
    while (place < end && now < column) {
        val next = after(place)
        val width = width(place, next, now)
        if (now + width > column) return if (column - now <= now + width - column) place else next
        now += width
        place = next
    }
    return place
}

/** 从 `from` 到 `to` 的一个字占几列，`column` 是它前面有几列。 */
private fun Units.width(from: Int, to: Int, column: Int): Int {
    val unit = this[from]
    if (unit == '\t') return TAB - column % TAB
    if (unit.code < 0x300) return if (to > from + 1 && unit != '\r' && isPicture(from, to)) 2 else 1
    var at = from
    var isHidden = true
    while (at < to) {
        val code = codeAt(at)
        if (isDouble(code)) return 2
        if (!isHidden(code)) isHidden = false
        at += width(code)
    }
    return if (isPicture(from, to)) 2 else if (isHidden) 0 else 1
}

/** 后面跟着 U+FE0F 的画成表情。 */
private fun Units.isPicture(from: Int, to: Int): Boolean = find('\uFE0F', from, to) >= 0

/** 占两列的字：Unicode 的东亚宽度是 W 和 F 的，和国旗的两半。 */
internal fun isDouble(code: Int): Boolean = when (code) {
    in 0..0x10FF -> false
    in 0x1100..0x115F, in 0x231A..0x231B, in 0x2329..0x232A, in 0x23E9..0x23EC, 0x23F0, 0x23F3, in 0x25FD..0x25FE, in 0x2614..0x2615,
    in 0x2630..0x2637, in 0x2648..0x2653, 0x267F, in 0x268A..0x268F, 0x2693, 0x26A1, in 0x26AA..0x26AB, in 0x26BD..0x26BE, in 0x26C4..0x26C5, 0x26CE,
    0x26D4, 0x26EA, in 0x26F2..0x26F3, 0x26F5, 0x26FA, 0x26FD, 0x2705, in 0x270A..0x270B, 0x2728, 0x274C, 0x274E, in 0x2753..0x2755, 0x2757,
    in 0x2795..0x2797, 0x27B0, 0x27BF, in 0x2B1B..0x2B1C, 0x2B50, 0x2B55, in 0x2E80..0x303E, in 0x3041..0x3247, in 0x3250..0xA4C6, in 0xA960..0xA97C,
    in 0xAC00..0xD7A3, in 0xF900..0xFAFF, in 0xFE10..0xFE19, in 0xFE30..0xFE6B, in 0xFF01..0xFF60, in 0xFFE0..0xFFE6 -> true
    in 0x16FE0..0x18DF2, in 0x1AFF0..0x1B2FB, in 0x1D300..0x1D376, 0x1F004, 0x1F0CF, 0x1F18E, in 0x1F191..0x1F19A, in 0x1F1E6..0x1F265,
    in 0x1F300..0x1F64F, in 0x1F680..0x1F6FC, in 0x1F7E0..0x1F7F0, in 0x1F90C..0x1F9FF, in 0x1FA70..0x1FAF8, in 0x20000..0x3FFFD -> true
    else -> false
}

/** 看不见、不占地方的。 */
internal fun isHidden(code: Int): Boolean = isMark(code) || code >= 0x200B && Character.getType(code).toByte() == Character.FORMAT

// endregion
