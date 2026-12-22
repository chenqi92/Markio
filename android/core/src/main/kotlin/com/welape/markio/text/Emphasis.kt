package com.welape.markio.text

// 强调、删除线、高亮的配对，算法和 CommonMark 的一样，挨着中日韩文字时放宽。

/** 一串同样的记号。配成对的从中间往外用掉，剩下 `lo` 到 `hi` 是文字。`before`、`after` 是前后两个记号的下标。 */
internal class Sign(
    val unit: Char, var lo: Int, var hi: Int, val canOpen: Boolean, val canClose: Boolean, var before: Int,
) {
    /** 原来有多长。 */
    val length = hi - lo
    var after = -1
}

internal fun InlineParser.sign(unit: Char) {
    val start = at
    val length = text.run(unit, at)
    at += length
    // `~` 最多两个，`==` 正好两个。
    if (unit == '~' && length > 2 || unit == '=' && length != 2) return
    val sides = Sides(text, start, at)
    var canOpen = sides.isLeft
    var canClose = sides.isRight
    when (unit) {
        '_' -> {
            canOpen = sides.isLeft && (!sides.isRight || isSign(sides.base))
            canClose = sides.isRight && (!sides.isLeft || isSign(sides.after))
        }
        // “3~5 天，8~10 天”是范围，不是删除线。
        '~' -> if (length == 1 && start > 0 && isAlphabetOrNumber(text.codeBefore(start))) canOpen = false
        // “x==1 且 y==2”是比较，不是高亮。
        '=' -> if (start > 0 && text[start - 1].isAsciiWord && text[at].isAsciiWord) canOpen = false
    }
    if (!canOpen && !canClose) return
    signs.add(Sign(unit, start, at, canOpen, canClose, lastSign))
    if (lastSign >= 0) signs[lastSign].after = signs.size - 1
    lastSign = signs.size - 1
}

/** 记号前后是什么字，能不能在这里开始、结束。中间隔着的 `~`、`=` 不算。 */
private class Sides(private val text: Units, start: Int, end: Int) {
    private val before: Int
    private val twoBefore: Int
    val after: Int

    init {
        var at = skipBack(start)
        val first = if (at < 0) EDGE else text.codeBefore(at)
        before = first
        at = if (at >= 0 && isSelector(first)) skipBack(at - width(first)) else -1
        twoBefore = if (at < 0) EDGE else text.codeBefore(at)
        after = codeAfter(end)
    }

    /** 选字形用的附加符本身不显示，看它前面那个字。 */
    private val isSelected = isSelector(before)
    val base = if (isSelected) twoBefore else before

    /**
     * “这是**重点。**下一句”按标准规则不会加粗，中文里到处是这种写法，所以记号里外有一边是
     * 中日韩文字时，标点不再碍事。
     */
    private val isQuote = before == 0xFE01 && (base == 0x2018 || base == 0x2019 || base == 0x201C || base == 0x201D)
    val isLeft: Boolean
        get() {
            val isNearWide = isWide(base) || isQuote || before in 0xE0100..0xE01EF
            return !isWhite(after) && (!isSign(after) || isWhite(before) || isWide(after) || isNearWide || isSign(base))
        }
    val isRight: Boolean
        get() = !isWhite(before) && (isWide(after) || isWide(base) || isQuote || !isSign(base) || isWhite(after) || isSign(after))

    /** 往前跳过 `~`、`=`，前面没有字了是 -1。 */
    private fun skipBack(from: Int): Int {
        val floor = maxOf(0, from - FARTHEST)
        var at = from
        while (at > floor && isIgnored(text[at - 1])) at--
        return if (at > floor) at else -1
    }

    private fun codeAfter(from: Int): Int {
        val end = minOf(text.count, from + FARTHEST)
        var at = from
        while (at < end && isIgnored(text[at])) at++
        return if (at < end) text.codeAt(at) else EDGE
    }

    private fun isIgnored(unit: Char): Boolean = unit == '~' || unit == '='

    private fun isSelector(code: Int): Boolean = code in 0xFE00..0xFE0E

    private companion object {
        /** 开头前面、结尾后面当成换行。 */
        const val EDGE = '\n'.code

        /** 一长串记号不能每个都从头看起。 */
        const val FARTHEST = 64
    }
}

/** 从第 `bottom` 个记号往后配对，配完的都不再用。 */
internal fun InlineParser.pairSigns(bottom: Int) {
    if (lastSign < bottom) return
    // 找过一次没有的，下次不再往前翻那么远。
    floors.fill(bottom)
    var closer = lastSign
    while (signs[closer].before >= bottom) closer = signs[closer].before
    while (closer >= 0) {
        val close = signs[closer]
        if (!close.canClose) {
            closer = close.after
            continue
        }
        val floor = "~_*=".indexOf(close.unit) * 6 + (if (close.canOpen) 3 else 0) + close.length % 3
        var opener = close.before
        while (opener >= floors[floor] && !matches(signs[opener], close)) opener = signs[opener].before
        if (opener >= floors[floor] && opener >= 0) {
            closer = pair(opener, closer)
        } else {
            floors[floor] = closer
            if (!close.canOpen) remove(closer)
            closer = close.after
        }
    }
    dropSigns(bottom)
}

/** 只留前 `bottom` 个记号还能用。 */
private fun InlineParser.dropSigns(bottom: Int) {
    while (lastSign >= bottom) lastSign = signs[lastSign].before
    if (lastSign >= 0) signs[lastSign].after = -1
}

internal fun InlineParser.forgetSigns(bottom: Int) {
    dropSigns(bottom)
    signs.subList(bottom, signs.size).clear()
}

private fun matches(open: Sign, close: Sign): Boolean {
    if (!open.canOpen || open.unit != close.unit) return false
    // 一个 `~` 和两个 `~~` 不能凑成一对。
    if (open.unit == '~') return open.length == close.length
    // 既能开头又能结尾的，两边长度加起来是 3 的倍数就不配：`***a*b**`。
    val isOdd = (close.canOpen || open.canClose) && (open.length + close.length) % 3 == 0
    return !isOdd || open.length % 3 == 0 && close.length % 3 == 0
}

/** 配成一对，返回接着看哪一个。 */
private fun InlineParser.pair(opener: Int, closer: Int): Int {
    val open = signs[opener]
    val close = signs[closer]
    val width = if (open.hi - open.lo >= 2 && close.hi - close.lo >= 2) 2 else 1
    // 中间的都没配上，只是文字。
    open.after = closer
    close.before = opener
    val kind = when (open.unit) {
        '~' -> Kind.STRIKE
        '=' -> Kind.HIGHLIGHT
        else -> if (width == 1) Kind.EMPHASIS else Kind.STRONG
    }
    marks.add(InlineParser.Mark(kind, open.hi - width, open.hi, close.lo, close.lo + width))
    open.hi -= width
    close.lo += width
    if (open.hi == open.lo) remove(opener)
    if (close.hi != close.lo) return closer
    remove(closer)
    return close.after
}

private fun InlineParser.remove(at: Int) {
    val sign = signs[at]
    if (sign.before >= 0) signs[sign.before].after = sign.after
    if (sign.after >= 0) signs[sign.after].before = sign.before else lastSign = sign.before
}
