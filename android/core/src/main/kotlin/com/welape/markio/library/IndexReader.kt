package com.welape.markio.library

import com.welape.markio.text.Block
import com.welape.markio.text.Span
import com.welape.markio.text.byCode
import com.welape.markio.text.words

/** 从索引里查。 */
internal class IndexReader(private val db: Database) {
    /** 命中最多的那一段。只有名字对得上的没有。 */
    class Hit(val doc: DocID, val block: Passage?)

    class Passage(val text: String, val range: Span, val marks: List<Span> = emptyList(), val lead: Int? = null)

    class Mention(val doc: DocID, val target: String, val range: Span, val block: Passage?)

    /** 空格隔开的几个词都要有。名字对得上的排在前面。 */
    fun search(query: String, limit: Int, place: PlaceID? = null): List<Hit> {
        val words = query.words().map(::Fold).filter { !it.isEmpty }
        if (words.isEmpty() || limit <= 0) return emptyList()
        val all = words.joinToString(" AND ") { it.phrase }
        val found = LinkedHashMap<Long, DocID>()
        for (match in listOf("names : ($all)", all)) {
            if (found.size >= limit) break
            db.rows(
                "SELECT docs.key, docs.doc FROM words JOIN docs ON docs.key = words.rowid WHERE words MATCH ? ${if (place == null) "" else "AND docs.place = ? "}" +
                    "ORDER BY bm25(words, 10.0, 1.0) LIMIT ?", *listOfNotNull<Any>(match, place, limit).toTypedArray(),
            ) { row -> row.id(1)?.let { found.putIfAbsent(row.long(0), it) } }
        }
        return found.entries.take(limit).map { (key, doc) -> Hit(doc, best(words, key)) }
    }

    private fun best(words: List<Fold>, key: Long): Passage? {
        var best: Passage? = null
        var most = 0
        for (block in passages("WHERE doc = ? ORDER BY seq", key)) {
            val folded = Fold(block.text)
            val marks = words.map(folded::ranges)
            val count = marks.count { it.isNotEmpty() }
            if (count <= most) continue
            most = count
            best = Passage(block.text, block.range, marks.flatten(), block.lead)
            if (count == words.size) break
        }
        return best
    }

    private fun passages(where: String, vararg values: Any?): List<Passage> =
        db.rows("SELECT text, start, end, lead FROM blocks $where", *values) {
            Passage(it.text(0), Span(it.int(1), it.int(2)), emptyList(), if (it.isNull(3)) null else it.int(3))
        }

    /** 索引里的一块。`clean` 是照整篇洗过的，没有要藏的是空的。 */
    class Bit(val text: String, val range: Span, val isHeading: Boolean, val clean: String? = null)

    /** 写着其中哪个词的文档，写得最多的在前。 */
    fun holding(words: List<String>, place: PlaceID?): List<Pair<Long, DocID>> {
        val any = words.map(::Fold).filter { !it.isEmpty }.joinToString(" OR ") { it.phrase }.ifEmpty { return emptyList() }
        return db.rows(
            "SELECT docs.key, docs.doc FROM words JOIN docs ON docs.key = words.rowid WHERE words MATCH ? ${if (place == null) "" else "AND docs.place = ? "}ORDER BY bm25(words, 3.0, 1.0)",
            *listOfNotNull<Any>(any, place).toTypedArray(),
        ) { row -> row.id(1)?.let { row.long(0) to it } }.filterNotNull()
    }

    /** 每一篇是照哪一版建的。 */
    fun states(): Map<DocID, String> = db.rows("SELECT doc, state FROM docs") { row -> row.id(0)?.let { it to row.text(1) } }.filterNotNull().toMap()
    fun key(doc: DocID): Long? = db.rows("SELECT key FROM docs WHERE doc = ?", doc) { it.long(0) }.firstOrNull()
    fun bits(doc: Long): List<Bit> = db.rows("SELECT text, start, end, kind, clean FROM blocks WHERE doc = ? ORDER BY seq", doc) { Bit(it.text(0), Span(it.int(1), it.int(2)), it.text(3) == Block.Kind.HEADING.code, it.maybe(4)) }

    /** 一共多少段，约莫的：一块差不多就是一段。 */
    fun count(place: PlaceID?): Int = (if (place == null) db.rows("SELECT COUNT(*) FROM blocks") { it.int(0) } else db.rows("SELECT COUNT(*) FROM blocks JOIN docs ON docs.key = blocks.doc WHERE docs.place = ?", place) { it.int(0) }).first()

    /** 最后一段名字对得上的链接。是不是真的指过来，还要看解析的结果。 */
    fun mentions(tails: Set<String>, place: PlaceID): List<Mention> = tails.sorted().flatMap { tail ->
        db.rows(
            "SELECT docs.doc, links.target, links.label, links.start, links.end, docs.key FROM links JOIN docs ON docs.key = links.doc " +
                "WHERE links.tail = ? AND docs.place = ? ORDER BY docs.key, links.start", tail, place,
        ) { row -> row.id(0)?.let { Triple(Mention(it, row.text(1), Span(row.int(3), row.int(4)), null), row.maybe(2), row.long(5)) } }
    }.filterNotNull().map { (mention, label, key) ->
        val range = mention.range
        val block = passages("WHERE doc = ? AND start <= ? AND end >= ? ORDER BY start DESC, seq DESC LIMIT 1", key, range.start, range.end).firstOrNull()
        val marked = block?.let { Passage(it.text, it.range, Fold(it.text).ranges(Fold(label ?: mention.target)).take(1), it.lead) }
        Mention(mention.doc, mention.target, range, marked)
    }

    /** 每个标签有几篇。大小写不同的算一个，用写得最多的那种写法。 */
    fun tags(): List<TagCount> {
        val counts = LinkedHashMap<String, TagCount>()
        db.rows("SELECT key, name, COUNT(*) FROM tags GROUP BY key, name ORDER BY COUNT(*) DESC, name") { row ->
            val known = counts[row.text(0)] ?: TagCount(row.text(1), 0)
            counts[row.text(0)] = known.copy(count = known.count + row.int(2))
        }
        return counts.values.sortedWith(compareByDescending<TagCount> { it.count }.thenBy(byCode) { it.name })
    }

    fun docs(tag: String): List<DocID> =
        db.rows("SELECT docs.doc FROM tags JOIN docs ON docs.key = tags.doc WHERE tags.key = ?", Index.tagKey(tag.trim('#', '/', ' '))) { it.id(0) }.filterNotNull()

    /** 没做完的事，同一篇里按先后排。 */
    fun todos(): Map<DocID, List<Reading.Task>> {
        val out = HashMap<DocID, ArrayList<Reading.Task>>()
        db.rows("SELECT docs.doc, todos.text, todos.mark FROM todos JOIN docs ON docs.key = todos.doc ORDER BY todos.doc, todos.mark") { row ->
            row.id(0)?.let { out.getOrPut(it) { ArrayList() }.add(Reading.Task(row.text(1), row.int(2))) }
        }
        return out
    }
}
