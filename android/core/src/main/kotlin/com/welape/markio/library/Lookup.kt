package com.welape.markio.library

import com.welape.markio.text.Links
import com.welape.markio.text.Span
import com.welape.markio.text.byCode
import com.welape.markio.text.isSameText
import kotlinx.coroutines.launch

/** 从目录和索引里查。 */
internal class Lookup(private val sites: Sites) {
    private val catalog get() = sites.records.catalog

    /** 正文里写的目标对应哪个文件。 */
    suspend fun locate(target: String, from: DocID): String? {
        val row = catalog.row(from) ?: throw Docs.gone()
        if (target.isEmpty()) return row.path
        // 多数是照着相对位置写的，直接去看一眼最快，也不用等名单。
        val spots = Links.places(target, row.path).filter(::isSound)
        return sites.folder(row.place).run { folder -> spots.firstOrNull { folder.item(it) != null } } ?: resolve(target, row).firstOrNull()
    }

    private fun isSound(path: String): Boolean = try {
        Paths.check(path)
        true
    } catch (_: Trouble) {
        false
    }

    /** 正文里写的链接指向哪几篇，近的在前。 */
    suspend fun follow(target: String, from: DocID): List<DocCard> {
        val row = catalog.row(from) ?: throw Docs.gone()
        return resolve(target, row).mapNotNull { path -> catalog.row(path, row.place)?.let { catalog.card(it.id) } }
    }

    private suspend fun resolve(target: String, row: Catalog.Row): List<String> {
        val found = Links.resolve(target, row.path, catalog.links(row.place))
        if (found.isNotEmpty() || sites.site(row.place).isSurveyed) return found
        // 刚打开应用，附件的名单还没有。
        sites.keeper.surveyed(row.place)
        return Links.resolve(target, row.path, catalog.links(row.place))
    }

    /** 问索引，查得久也不挡着别人开、存。它坏了会自己重新建，`isWaiting` 是要等它建好再问一遍。 */
    suspend fun <T> ask(isWaiting: Boolean = false, work: (IndexReader) -> T): T {
        val index = sites.records.index
        try {
            val found = away { index.read(work) }
            if (!index.takeEmptied()) return found
        } catch (failure: Database.Failure) {
            index.takeEmptied()
            if (!isWaiting) throw unusable(failure)
        }
        for (place in sites.places) if (isWaiting) tried { sites.keeper.survey(place.id) } else sites.scope.launch { tried { sites.keeper.survey(place.id) } }
        return try {
            away { index.read(work) }
        } catch (failure: Database.Failure) {
            throw unusable(failure)
        }
    }

    private suspend fun tried(work: suspend () -> Unit) = try {
        work()
    } catch (_: Trouble) {
        // 没看成的原因已经写在状态里。
    }

    private fun unusable(failure: Database.Failure) = Trouble(Trouble.Code.Other, "搜索暂时用不了：${failure.message}", failure)

    suspend fun search(query: String, limit: Int, place: PlaceID?): List<Found> {
        val words = query.trim().split(Regex("\\s+")).filter { it.isNotEmpty() }.map(::Fold).filter { !it.isEmpty }
        val decodedCache = HashMap<DocID, String?>()
        return ask { it.search(query, limit, place) }.mapNotNull { hit ->
            val card = catalog.card(hit.doc) ?: return@mapNotNull null
            hit.block?.let { block ->
                val exact = if (block.lead != null && block.marks.isNotEmpty()) {
                    val first = block.marks.minBy { it.start }
                    Span(block.range.start + block.lead + first.start, block.range.start + block.lead + first.end)
                } else {
                    val raw = if (decodedCache.containsKey(card.id)) {
                        decodedCache[card.id]
                    } else {
                        val loaded = try {
                            sites.folder(card.place).run { folder -> com.welape.markio.text.TextCodec.decode(folder.read(card.path)).text }
                        } catch (_: Exception) {
                            null
                        }
                        decodedCache[card.id] = loaded
                        loaded
                    }
                    raw?.let { exactMatchRange(it, block.range, words) }
                }
                found(card, block, block.range, exact)
            } ?: Found(card, card.excerpt, emptyList(), null)
        }
    }

    private fun exactMatchRange(raw: String, block: Span, words: List<Fold>): Span? {
        if (words.isEmpty()) return null
        val start = block.start.coerceIn(0, raw.length)
        val end = block.end.coerceIn(start, raw.length)
        if (start >= end) return null
        val slice = raw.substring(start, end)
        val direct = Fold(slice)
        words.flatMap(direct::ranges).minByOrNull { it.start }?.let { first ->
            return Span(start + first.start, start + first.end)
        }
        // 词中间夹着 `**`、`_`、`~`、`` ` ``、`=` 时，剥掉行内记号再映射回原文 UTF-16 位置。
        val clean = StringBuilder(slice.length)
        val startMap = IntArray(slice.length)
        val endMap = IntArray(slice.length)
        var cleanLen = 0
        var i = 0
        while (i < slice.length) {
            val ch = slice[i]
            if (ch == '*' || ch == '_' || ch == '~' || ch == '`' || ch == '=') {
                i++
                continue
            }
            if (ch.isHighSurrogate() && i + 1 < slice.length && slice[i + 1].isLowSurrogate()) {
                clean.append(ch).append(slice[i + 1])
                startMap[cleanLen] = i
                endMap[cleanLen] = i + 1
                cleanLen++
                startMap[cleanLen] = i + 1
                endMap[cleanLen] = i + 2
                cleanLen++
                i += 2
            } else {
                clean.append(ch)
                startMap[cleanLen] = i
                endMap[cleanLen] = i + 1
                cleanLen++
                i++
            }
        }
        val cleanFold = Fold(clean.toString())
        val mapped = words.flatMap(cleanFold::ranges).minByOrNull { it.start } ?: return null
        if (mapped.start >= cleanLen || mapped.end - 1 >= cleanLen || mapped.end <= mapped.start) return null
        return Span(start + startMap[mapped.start], start + endMap[mapped.end - 1])
    }

    suspend fun backlinks(id: DocID): List<Found> {
        val row = catalog.row(id) ?: throw Docs.gone()
        val tails = (listOf(row.path) + row.aliases).mapTo(HashSet(), Index::tail)
        val mentions = ask { it.mentions(tails, row.place) }
        val names = catalog.links(row.place)
        val known = HashMap<Pair<String, String>, Boolean>()
        return mentions.mapNotNull { mention ->
            val card = catalog.card(mention.doc)
            if (mention.doc == id || card == null) return@mapNotNull null
            // 光名字一样不算，要真的指过来。
            val isHere = known.getOrPut(card.path to mention.target) { Links.resolve(mention.target, card.path, names).any { isSameText(it, row.path) } }
            if (!isHere) null else mention.block?.let { found(card, it, mention.range) } ?: Found(card, mention.target, emptyList(), mention.range)
        }.sortedWith(compareByDescending<Found> { it.card.modified }.thenBy(byCode) { it.card.path }.thenBy { it.range?.start ?: 0 })
    }

    suspend fun tags(): List<TagCount> = ask { it.tags() }

    suspend fun docs(tag: String): List<DocCard> {
        val ids = ask { it.docs(tag) }.toSet()
        return catalog.cards().filter { it.id in ids }
    }

    suspend fun todos(limit: Int): List<Todo> {
        val all = ask { it.todos() }
        return catalog.cards().asSequence().flatMap { card -> all[card.id].orEmpty().asSequence().map { Todo(card, it.text, it.mark) } }.take(limit).toList()
    }

    private companion object {
        /** 太长的段落只留第一处命中的前后。 */
        const val BEFORE = 24
        const val MOST = 160

        fun found(card: DocCard, block: IndexReader.Passage, range: Span, wordRange: Span? = null): Found {
            val text = block.text
            val marks = block.marks.sortedBy { it.start }
            var start = maxOf(0, (marks.firstOrNull()?.start ?: 0) - BEFORE)
            if (start < 8 || text.length <= MOST) start = 0
            var end = minOf(text.length, start + MOST)
            // 别把一个字从中间切开。
            if (start > 0 && text[start].isLowSurrogate()) start += 1
            if (end < text.length && text[end].isLowSurrogate()) end -= 1
            val lead = if (start > 0) "…" else ""
            val snippet = lead + text.substring(start, end) + if (end < text.length) "…" else ""
            val shown = marks.filter { it.start >= start && it.end <= end }.map { it.shifted(lead.length - start) }
            return Found(card, snippet.replace('\n', ' '), shown, range, wordRange)
        }
    }
}
