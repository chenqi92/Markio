package com.welape.markio.text

/** 正则写的是什么，一层套一层。 */
internal sealed interface Rule {
    /** 一个字，占一个或两个位置。 */
    class Letter(val test: Letters, /** 就是这一个字的，直接比。 */ val only: Char? = null, val isCaseBlind: Boolean = false) : Rule

    /** `\n`：碰上 `\r\n` 也认，这一篇用的是哪种换行，写的人看不出来。`isAny` 是 `\R`，哪种都行。 */
    class Break(val isAny: Boolean) : Rule

    /** 只看位置，不占字。 */
    class At(val spot: Spot) : Rule
    class Row(val items: List<Rule>) : Rule
    class Choice(val items: List<Rule>) : Rule
    class Group(val number: Int, val inner: Rule) : Rule
    class Times(val inner: Rule, val least: Int, val most: Int, val way: Way) : Rule

    /** 往前、往后看一眼。 */
    class Look(val inner: Rule, val isBehind: Boolean, val isNot: Boolean) : Rule

    /** 对上了就不再换别的试法。 */
    class Firm(val inner: Rule) : Rule

    /** 和前面第几组一样。 */
    class Same(val number: Int, val isCaseBlind: Boolean) : Rule

    enum class Way { MOST, LEAST, FIRM }

    enum class Spot {
        LINE_START, LINE_END, TEXT_START, TEXT_END,

        /** 末尾，或者末尾那个换行前面。 */
        LAST_LINE_END, WORD, NOT_WORD,

        /** 整个词的一头：两边不都是西文的字。 */
        EDGE,
    }

    companion object {
        const val ENDLESS = Int.MAX_VALUE
    }
}

/** 一个字算不算在里面。问过的记着，同一个字不再细算。 */
internal class Letters(private val test: (Int) -> Boolean) {
    private val narrow = BooleanArray(128) { test(it) }
    private var wide: ByteArray? = null

    fun has(unit: Char): Boolean {
        val code = unit.code
        if (code < 128) return narrow[code]
        val known = wide ?: ByteArray(1 shl 16).also { wide = it }
        val answer = known[code]
        if (answer != UNKNOWN) return answer == YES
        return test(code).also { known[code] = if (it) YES else NO }
    }

    fun holds(code: Int): Boolean = if (code < 0x10000) has(code.toChar()) else test(code)

    private companion object {
        const val UNKNOWN: Byte = 0
        const val YES: Byte = 1
        const val NO: Byte = 2
    }
}

/** 一段正则最少最多占几个位置。`most` 是空的就是没有头。 */
internal class Reach(val least: Int, val most: Int?)

internal fun Rule.reach(): Reach = when (this) {
    is Rule.Letter -> if (only != null) Reach(1, 1) else Reach(1, 2)
    is Rule.Break -> Reach(1, 2)
    is Rule.At, is Rule.Look -> Reach(0, 0)
    is Rule.Row -> items.map { it.reach() }.let { all -> Reach(all.sumOf { it.least }, all.fold(0 as Int?) { sum, it -> sum?.let { a -> it.most?.let { b -> a + b } } }) }
    is Rule.Choice -> items.map { it.reach() }.let { all -> Reach(all.minOf { it.least }, if (all.any { it.most == null }) null else all.maxOf { it.most!! }) }
    is Rule.Group -> inner.reach()
    is Rule.Firm -> inner.reach()
    is Rule.Same -> Reach(0, null)
    is Rule.Times -> inner.reach().let { one ->
        val longest = one.most?.toLong()?.times(most)
        Reach((one.least.toLong() * least).coerceAtMost(Int.MAX_VALUE.toLong()).toInt(), if (longest == 0L) 0 else if (most == Rule.ENDLESS || longest == null || longest > 1 shl 20) null else longest.toInt())
    }
}

/** 第一个字可能是哪些，拿来跳过不用试的地方。`null` 是说不准，哪里都要试。 */
internal fun Rule.heads(): Letters? {
    val tests = ArrayList<(Int) -> Boolean>()

    /** 不占字也能过去的返回真，还要看后面的。 */
    fun collect(rule: Rule): Boolean? {
        when (rule) {
            is Rule.Letter -> tests.add(rule.test::holds)
            is Rule.Break -> tests.add { it in 10..13 || rule.isAny && (it == 0x85 || it == 0x2028 || it == 0x2029) }
            is Rule.At, is Rule.Look -> return true
            is Rule.Row -> {
                for (item in rule.items) if (!(collect(item) ?: return null)) return false
                return true
            }
            is Rule.Choice -> {
                var isOpen = false
                for (item in rule.items) if (collect(item) ?: return null) isOpen = true
                return isOpen
            }
            is Rule.Group -> return collect(rule.inner)
            is Rule.Firm -> return collect(rule.inner)
            is Rule.Times -> return (collect(rule.inner) ?: return null) || rule.least == 0
            is Rule.Same -> return null
        }
        return false
    }
    // 占两个位置的字先看见的是前半个，都放过去细看。
    return if (collect(this) != false) null else Letters { code -> code in 0xD800..0xDFFF || tests.any { it(code) } }
}
