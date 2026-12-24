package com.welape.markio.text

import kotlin.math.ln

/** 按字面给段落打分，挑出能回答一句话的几段。标题里的词更重。`others` 是别处还有几段，都没有问到的词。和服务端是同一套。 */
class Ranker(passages: List<Passage>, others: Int = 0) {
    data class Passage(val title: String, val section: String, val text: String)

    /** [cover] 是问题里要紧的词，这一段里有几成。 */
    data class Found(val passage: Int, val score: Double, val cover: Double)

    /** 找到的能不能当答案。按字面找，问法和写法差得远时盖得少，中间留一档：摆出来让人自己看。 */
    enum class Match { NOTHING, MAYBE, CLEAR }

    private class Place(val passage: Int, val weight: Double)

    private val places = HashMap<String, ArrayList<Place>>()
    private val lengths = DoubleArray(passages.size)
    private val average: Double
    private val all = passages.size + others

    init {
        for ((at, one) in passages.withIndex()) {
            val weights = HashMap<String, Double>()
            for ((text, weight) in listOf(one.text to 1.0, one.section to 1.2, one.title to 1.6)) for (word in Terms.set(text)) weights[word] = (weights[word] ?: 0.0) + weight
            for ((word, weight) in weights) places.getOrPut(word) { ArrayList(1) } += Place(at, weight)
            lengths[at] = weights.size.toDouble()
        }
        average = lengths.sum().let { if (it > 0) it / passages.size else 1.0 }
    }

    fun find(question: String, most: Int): List<Found> {
        val sums = HashMap<Int, DoubleArray>()
        var total = 0.0
        for (word in Terms.of(question)) {
            val here = places[word].orEmpty()
            // 越少见的词越说明问题。哪里都没有的最少见，正说明没写过。
            val rare = ln(1 + (all - here.size + 0.5) / (here.size + 0.5))
            total += rare
            for (one in here) {
                val sum = sums.getOrPut(one.passage) { DoubleArray(2) }
                sum[0] += rare * one.weight * 2.2 / (one.weight + 1.2 * (0.4 + 0.6 * lengths[one.passage] / average))
                sum[1] += rare
            }
        }
        return sums.map { (at, sum) -> Found(at, sum[0], sum[1] / total) }.sortedWith(compareByDescending<Found> { it.score }.thenBy { it.passage }).take(most)
    }

    companion object {
        fun judge(found: List<Found>): Match = judge(found.maxOfOrNull { it.cover } ?: 0.0)
        fun judge(cover: Double) = if (cover >= 0.45) Match.CLEAR else if (cover >= 0.2) Match.MAYBE else Match.NOTHING
    }
}

/** 引出来的一小截，`isHit` 是问到的字。 */
data class Quote(val text: String, val isHit: Boolean = false) {
    companion object {
        /** 从一段里截出最相关的一两句，标出问到的字。`most` 是最多多少字。 */
        fun of(text: String, question: String, most: Int): List<Quote> {
            val asked = Terms.set(question)
            val chars = text.codes()
            val hits = BooleanArray(chars.size)
            for (term in Terms.split(Terms.fold(chars))) if (term.word in asked) hits.fill(true, term.from, term.to)
            val (from, to) = window(chars, hits, most)
            val out = ArrayList<Quote>()
            if (from > 0) out += Quote("…")
            var i = from
            while (i < to) {
                var end = i + 1
                while (end < to && hits[end] == hits[i]) end++
                out += Quote(String(chars, i, end - i), hits[i])
                i = end
            }
            if (to < chars.size) out += Quote("…")
            return out
        }

        /** 选问到的字最多的一截，头尾落在句子边上。 */
        private fun window(chars: IntArray, hits: BooleanArray, most: Int): Pair<Int, Int> {
            if (chars.size <= most) return 0 to chars.size
            val starts = arrayListOf(0)
            for (i in 0 until chars.size - 1) if (endsSentence(chars, i)) starts += i + 1
            // 先累加好，几万字的一段也不用反复数。
            val sums = IntArray(hits.size + 1)
            for (i in hits.indices) sums[i + 1] = sums[i] + if (hits[i]) 1 else 0
            fun count(from: Int, to: Int) = sums[to] - sums[from]
            // 一样多时取靠后的，问到的字离开头近。
            var best = 0
            var highest = 0
            for (from in starts) count(from, minOf(chars.size, from + most)).let { if (it > 0 && it >= highest) { best = from; highest = it } }
            var end = minOf(chars.size, best + most)
            // 截在最后一个句子结束的地方，一句都放不下才从中间断。
            if (end < chars.size) starts.firstOrNull { it > best + most / 3 && it <= end && count(best, it) == count(best, end) }?.let { end = it }
            while (best < end && isSpace(chars[best])) best++
            return best to end
        }

        private fun endsSentence(chars: IntArray, at: Int) = chars[at] in ENDS || chars[at] == '.'.code && isSpace(chars[at + 1])
        private fun isSpace(code: Int) = isWhite(code)
        private val ENDS = "。！？；!?;\n".codes().toHashSet()
    }
}
