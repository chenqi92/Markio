package com.welape.markio.ai

import com.welape.markio.text.Span

/**
 * 洗过的字：账号块、像密钥的长串都换掉了。能发出去的只有它，而它只有这里造得出来。
 *
 * 换掉的那几处只留在这里，不写进文件，也不进日志。
 */
class Cleaned private constructor(
    val text: String, private val gone: List<Gone>,
    /** 换掉了几处，界面上要说。 */
    val count: Int = gone.size,
    /** 编号排在前面的几处，是人写的要求里的。 */
    private val spare: List<Gone> = emptyList(),
) {
    private class Gone(val isAccount: Boolean, val old: String)

    /** 头一处记号之前的字。 */
    val opening: String get() = SIGNS.find(text)?.let { text.substring(0, it.range.first) } ?: text

    /** 模型改过的文字里，没发出去的那几处照编号放回原来的字。少了、重了、种类不对的是空的，那就不能拿去换掉原文。要求里的那几处可以不在，写了几处都行。 */
    fun restore(text: String): String? {
        val all = spare + gone
        val signs = SIGNS.findAll(text).toList()
        // 只有一处的时候才许不写编号。
        val numbers = signs.map { it.groupValues[2].toIntOrNull() ?: if (all.size == 1) 1 else 0 }
        if (numbers.any { it !in 1..all.size } || numbers.filter { it > spare.size }.sorted() != List(gone.size) { spare.size + it + 1 }) return null
        val out = StringBuilder(text)
        for ((sign, number) in signs.zip(numbers).asReversed()) {
            val one = all[number - 1]
            if (one.isAccount != (sign.groupValues[1] == NO_ACCOUNT)) return null
            out.replace(sign.range.first, sign.range.last + 1, one.old)
        }
        return out.toString()
    }

    /** 一整篇，先认好哪几处不能发，再一段段取。只看选中的几个字认不出来：前面的“密码：”、外面的围栏都不在里面。 */
    class Whole(val text: String) {
        private val holes = Holes.of(text)

        /** [range] 里有没有不能发的。 */
        fun hides(range: Span): Boolean = holes.any { it.start < range.end && range.start < it.end }

        private fun inside(range: Span) = holes.filter { it.start < range.end && range.start < it.end }

        /** 取一段。`isHeld` 是结果还要放回原处的，换掉不止一处就编上号。 */
        fun cut(range: Span = Span(0, text.length), isHeld: Boolean = false): Cleaned = cut(range, if (isHeld && inside(range).size > 1) 1 else null)

        /** 人写的要求和要改的那一段一起取，没发的几处照先后一起编号。各编各的，放回去的就会是旧的那个。 */
        fun cut(range: Span, asked: String, isHeld: Boolean): Pair<Cleaned, Cleaned> {
            val ask = Whole(asked)
            val isMany = isHeld && ask.holes.size + inside(range).size > 1
            val first = ask.cut(Span(0, asked.length), if (isMany) 1 else null)
            return first to cut(range, if (isMany) ask.holes.size + 1 else null, first.gone)
        }

        /** `first` 是头一处编几号，空的是不编。 */
        private fun cut(range: Span, first: Int?, spare: List<Gone> = emptyList()): Cleaned {
            val own = inside(range)
            val out = StringBuilder(range.length)
            val gone = ArrayList<Gone>(own.size)
            var at = range.start
            for (hole in own) {
                val (start, end) = maxOf(hole.start, range.start) to minOf(hole.end, range.end)
                gone += Gone(hole.isAccount, text.substring(start, end))
                out.append(text, at, start).append(sign(hole.isAccount, first?.let { it + gone.size - 1 }))
                at = end
            }
            return Cleaned(out.append(text, at, range.end).toString(), gone, spare = spare)
        }
    }

    companion object {
        private const val NO_ACCOUNT = "这里有一段账号信息"
        private const val NO_SECRET = "像是密钥"
        private val SIGNS = Regex("［($NO_ACCOUNT|$NO_SECRET)(?: (\\d{1,4}))?，没有发送］")
        val ACCOUNT = sign(isAccount = true)
        val SECRET = sign(isAccount = false)
        private fun sign(isAccount: Boolean, number: Int? = null) = "［${if (isAccount) NO_ACCOUNT else NO_SECRET}${if (number == null) "" else " $number"}，没有发送］"

        /** 里面有没有我们自己放的记号。 */
        fun isSigned(text: String): Boolean = SIGNS.containsMatchIn(text)

        /** 洗 [text] 里 [range] 这一段。要给整篇。 */
        fun of(text: String, range: Span = Span(0, text.length), isHeld: Boolean = false): Cleaned = Whole(text).cut(range, isHeld)

        /** 存着的、早先洗过的。再洗一遍，里面已经有的记号也算进换掉的几处。 */
        fun again(text: String): Cleaned = of(text).let { Cleaned(it.text, it.gone, SIGNS.findAll(it.text).count()) }

        /** 几段接成一段，中间空一行。空的不算。 */
        fun join(vararg parts: Cleaned?): Cleaned = parts.filterNotNull().filter { it.text.isNotEmpty() }.let { some -> Cleaned(some.joinToString("\n\n") { it.text }, some.flatMap { it.gone }, some.sumOf { it.count }) }
    }
}
