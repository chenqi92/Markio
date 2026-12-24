package com.welape.markio.library

import com.welape.markio.ai.Cleaned
import com.welape.markio.text.Quote
import com.welape.markio.text.Ranker
import com.welape.markio.text.Span
import com.welape.markio.text.Terms

/** 能回答一句话的几段，最合适的在前。`match` 是能不能当答案。 */
data class Answers(val found: List<Answered>, val match: Ranker.Match) {
    companion object { val none = Answers(emptyList(), Ranker.Match.NOTHING) }
}

data class Answered(
    val card: DocCard,
    /** 在哪一节，没有小节是空的。 */
    val section: String,
    val text: String,
    /** 问到的字最多的那一块在原文的哪里，跳过去用。 */
    val range: Span,
    val score: Double,
    /** 问到的词盖住几成。 */
    val cover: Double,
    /** 能发出去的样子：小节和正文，建索引的时候照整篇洗过。[section]、[text] 是给人在本机上看的，不能发。 */
    val sentSection: String = section,
    val sent: String = text,
    /** [range] 那一块开头的几十个字，跳过去之前拿它核对。 */
    val opening: String = "",
) {
    /** 截出最相关的一两句。在哪一节另外写着，开头的标题不用再念一遍。 */
    fun quote(question: String, most: Int = 90): List<Quote> = Quote.of(text.removePrefix(section + "\n").ifBlank { text }, question, most)
}

/** 照字面找能回答问题的段落。先从索引里挑出写着这些词的文档，只有它们才一段段打分，库再大也快。 */
internal class Answering(private val sites: Sites, private val lookup: Lookup) {
    /** `sentSection` 是小节的名字里有不能发的，换掉以后的样子。 */
    private class Piece(val card: DocCard, val section: String, val blocks: List<IndexReader.Bit>, val sentSection: String? = null) {
        val text = blocks.joinToString("\n") { it.text }
        val sent = blocks.joinToString("\n") { it.clean ?: it.text }

        fun answered(best: IndexReader.Bit, score: Double = 0.0, cover: Double = 0.0) = Answered(
            card, section, text, best.range, score, cover, if (section.isEmpty()) "" else sentSection ?: section, sent, opening(best),
        )

        /** 藏掉了东西、又说不清藏在哪里的，不留。 */
        private fun opening(bit: IndexReader.Bit) = Cleaned.of(bit.text).let { if (bit.clean != null && it.count == 0) "" else it.opening.take(OPENING) }
    }

    suspend fun find(question: String, scope: Scope, most: Int): Answers {
        val asked = Terms.of(question)
        if (asked.isEmpty()) return Answers.none
        val place = when (scope) { is Scope.OfPlace -> scope.place; is Scope.OfFolder -> scope.place; else -> null }
        val only = (scope as? Scope.OfDocs)?.docs?.toHashSet()
        val cards = sites.records.catalog.cards().filter { card -> if (only != null) card.id in only else scope.holds(card) }.associateBy { it.id }
        val (count, docs) = lookup.ask { reader ->
            reader.count(place) to reader.holding(asked, place).mapNotNull { (key, id) -> cards[id]?.let { it to key } }.take(MOST_DOCS).map { (card, key) -> card to reader.bits(key) }
        }
        return away { rank(question, asked, docs, count, most) }
    }

    /** 每一篇索引的是哪一版。目录里已经没有的不算。 */
    suspend fun editions(): Map<DocID, String> {
        val known = sites.records.catalog.cards().filter { !it.isLoose }.mapTo(HashSet()) { it.id }
        return lookup.ask { it.states() }.filterKeys { it in known }
    }

    /** 这几篇切成的一段段。 */
    suspend fun passages(docs: Collection<DocID>): List<Answered> {
        val cards = docs.mapNotNull { sites.records.catalog.card(it) }
        val bits = lookup.ask { reader -> cards.mapNotNull { card -> reader.key(card.id)?.let { card to reader.bits(it) } } }
        return away {
            bits.flatMap { (card, bits) -> cut(card, bits) }.filter { it.text.isNotBlank() }.map { piece -> piece.answered(piece.blocks.firstOrNull { !it.isHeading } ?: piece.blocks.first()) }
        }
    }

    private fun rank(question: String, asked: List<String>, docs: List<Pair<DocCard, List<IndexReader.Bit>>>, count: Int, most: Int): Answers {
        // 数字后面跟着单位，中间常有空格，只认数字。
        val signs = asked.map { word -> word.takeWhile { it in "0123456789.," }.ifEmpty { word } }
        fun holds(text: String): Boolean {
            val codes = Terms.fold(text.codePoints().toArray())
            return String(codes, 0, codes.size).let { plain -> signs.any { it in plain } }
        }
        val pieces = docs.flatMap { (card, bits) -> cut(card, bits).let { all -> if (holds(card.name)) all else all.filter { holds(it.section) || holds(it.text) } } }
        val found = Ranker(pieces.map { Ranker.Passage(it.card.name, it.section, it.text) }, maxOf(0, count - pieces.size)).find(question, most)
        return Answers(found.map { one -> pieces[one.passage].let { it.answered(best(it, asked), one.score, one.cover) } }, Ranker.judge(found))
    }

    private fun best(piece: Piece, asked: List<String>): IndexReader.Bit = piece.blocks.maxBy { bit -> Terms.set(bit.text).let { words -> asked.count { it in words } } - if (bit.isHeading) 0.5 else 0.0 }

    /** 一小节里挨着的几块凑到差不多长。和服务端切得一样。 */
    private fun cut(card: DocCard, bits: List<IndexReader.Bit>): List<Piece> {
        val out = ArrayList<Piece>()
        val now = ArrayList<IndexReader.Bit>()
        var section = ""
        var sent: String? = null
        var size = 0
        fun flush() {
            if (now.isNotEmpty()) out += Piece(card, section.takeIf { it != card.name }.orEmpty(), now.toList(), sent)
            now.clear()
            size = 0
        }
        for (bit in bits) {
            val long = bit.text.codePointCount(0, bit.text.length)
            if (bit.isHeading || size + long > ROOM) flush()
            if (bit.isHeading) { section = bit.text.trim(); sent = bit.clean?.trim('#', ' ', '\n') }
            size += long
            now += bit
        }
        flush()
        // 只有题目没有正文的也要找得到。
        if (bits.isEmpty()) out += Piece(card, "", listOf(IndexReader.Bit("", Span.at(0), false)))
        return out
    }

    private companion object {
        const val ROOM = 260

        /** 引用记下原文开头多少个字。 */
        const val OPENING = 60

        /** 一个词写在几千篇里的，后面那些也不会更像。 */
        const val MOST_DOCS = 300
    }
}
