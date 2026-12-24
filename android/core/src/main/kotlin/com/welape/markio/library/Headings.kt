package com.welape.markio.library

import com.welape.markio.text.Edits
import com.welape.markio.text.Heading
import com.welape.markio.text.Hit
import com.welape.markio.text.Natural
import com.welape.markio.text.Reheading
import com.welape.markio.text.Span
import com.welape.markio.text.TextCodec
import com.welape.markio.text.TextEdit
import com.welape.markio.text.Units
import com.welape.markio.text.analyze
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive

/** 一个标题要换说法，动到哪些地方。先给人看，去掉不要的再换。 */
class Retitling internal constructor(
    /** 标题在的那一篇排最前面。 */
    val files: List<File>,
    val left: List<Left>,
) {
    /** 要改的一处。 */
    data class Line(
        /** 去掉这一处时用它。 */
        val id: String,
        /** 在哪一行，这一行现在什么样，要换掉的是哪几个字。 */
        val hit: FileHits.Found,
        /** 换成什么。 */
        val new: String,
        /** 标题自己。去掉它就什么都不改。 */
        val isHeading: Boolean,
    )

    /** [version] 是看的时候是哪一版，改的时候得还是它。 */
    class File internal constructor(val place: PlaceID, val path: String, val doc: DocID, val lines: List<Line>, internal val version: String)

    /** 该跟着改、却改不了的一篇，说为什么。 */
    data class Left(val path: String, val doc: DocID, val why: String)

    /** 要跟着改的链接有几处，标题自己不算。 */
    val links: Int get() = files.sumOf { file -> file.lines.count { !it.isHeading } }
}

/** 标题换了说法，指着它的链接一起换。 */
internal class Headings(private val sites: Sites, private val docs: Docs, private val replacing: Replacing) {
    private val catalog get() = sites.records.catalog

    /** 改之前有哪些标题，改完全文是什么样，标题自己要改哪几个字（已经改好的是空的）。 */
    private class Plan(val before: List<Heading>, val after: String, val own: TextEdit?)

    /** 第几个标题改叫 `name`，要动哪里。什么都不写。 */
    suspend fun plan(id: DocID, at: Int, name: String): Retitling = plan(id) { text ->
        try {
            val edits = Edits.setHeading(at, name, text)
            Plan(analyze(text).headings, Edits.apply(edits, text), edits.firstOrNull())
        } catch (failure: Edits.Failure) {
            throw when (failure.reason) {
                Edits.Failure.Reason.STALE -> Trouble(Trouble.Code.Other, "这个标题已经不在了", failure)
                Edits.Failure.Reason.UNSUPPORTED -> Trouble(Trouble.Code.Other, "写了好几行的标题，请在正文里改", failure)
                Edits.Failure.Reason.INVALID -> Trouble(Trouble.Code.InvalidName, "标题不能这样写", failure)
            }
        }
    }

    /** 标题已经在文件里改好了，`was` 是改之前的那些标题。认不出改的是哪一个，或者没有要跟着改的，就是空的。 */
    suspend fun plan(id: DocID, was: List<Heading>): Retitling = plan(id) { Plan(was, it, null) }

    private suspend fun plan(id: DocID, plan: (String) -> Plan): Retitling {
        val place = catalog.known(id)?.place ?: throw Docs.gone()
        val folder = sites.writable(place)
        // 名单不全，会把有歧义的链接当成没有歧义。
        sites.keeper.surveyed(place)
        val known = catalog.known(id)?.takeIf { !it.isGone } ?: throw Docs.gone()
        val names = catalog.links(place)
        val tails = (listOf(known.path) + catalog.row(id)?.aliases.orEmpty()).mapTo(HashSet(), Index::tail)
        val others = Lookup(sites).ask(isWaiting = true) { it.mentions(tails, place) }.map { it.doc }.distinct().filter { it != id }
            .mapNotNull(catalog::row).sortedWith { a, b -> Natural.compare(a.path, b.path) }
        val busy = sites.rescues.list().mapTo(HashSet()) { it.id }
        val codings = HashMap(docs.codings)
        val files = ArrayList<Retitling.File>()
        val left = ArrayList<Retitling.Left>()

        val job = folder.run {
            val data = it.read(known.path)
            val text = Coding.readHinted(codings[id], data, known.path).text
            val now = plan(text)
            val job = Reheading.of(known.path, now.before, analyze(now.after).headings, names) ?: return@run null
            // 按改完的样子算的，挪回现在的位置。写在标题自己里面的不动。
            var edits = job.change(now.after, known.path).edits
            now.own?.let { own ->
                val end = own.range.start + own.text.length
                val shift = own.text.length - own.range.length
                edits = edits.filter { one -> one.range.end <= own.range.start || one.range.start >= end }
                    .map { one -> if (one.range.start >= end) TextEdit(one.range.shifted(-shift), one.text) else one } + own
            }
            file(known.path, id, place, edits, text, data, now.own?.range)?.let(files::add)
            job
        } ?: return Retitling(files, left)
        for (row in others) {
            currentCoroutineContext().ensureActive()
            fun leave(why: String) {
                left.add(Retitling.Left(row.path, row.id, why))
            }
            try {
                folder.run {
                    val item = it.item(row.path) ?: return@run
                    if (item.isAway) return@run leave("还没下载到这台设备上")
                    val data = it.read(row.path)
                    val text = Coding.readHinted(codings[row.id], data, row.path).text
                    val change = job.change(text, row.path)
                    if (change.edits.isEmpty() && change.left.isEmpty()) return@run
                    if (row.id in busy) return@run leave("还有没存进去的字")
                    if (change.left.isNotEmpty()) leave("有 ${change.left.size} 处写不进去")
                    file(row.path, row.id, place, change.edits, text, data, null)?.let(files::add)
                }
            } catch (trouble: Trouble) {
                leave(trouble.message)
            }
        }
        return Retitling(files, left)
    }

    private fun file(path: String, id: DocID, place: PlaceID, edits: List<TextEdit>, text: String, data: ByteArray, heading: Span?): Retitling.File? {
        if (edits.isEmpty()) return null
        val sorted = edits.sortedBy { it.range.start }
        val hits = Aim.show(sorted.map { Hit(it.range) }, Units(text))
        val lines = sorted.mapIndexed { index, edit -> Retitling.Line("$id:${edit.range.start}", hits[index], edit.text, edit.range == heading) }
        return Retitling.File(place, path, id, lines, Digest.version(data))
    }

    /**
     * 照看过的改，`leaving` 是去掉的几处。看过以后又变了的跳过，说出来。
     *
     * 先改标题在的那一篇，它没改成就一处都不动。
     */
    suspend fun apply(plan: Retitling, leaving: Set<String>): ReplaceReport {
        val jobs = plan.files.mapNotNull { file ->
            val edits = file.lines.filter { it.id !in leaving }.map { TextEdit(it.hit.range, it.new) }
            if (edits.isEmpty()) null else Replacing.Rewrite(file.place, file.path, file.doc, file.version) { edits }
        }
        val heading = plan.files.firstOrNull()?.lines?.firstOrNull { it.isHeading } ?: return replacing.rewrite(jobs)
        if (heading.id in leaving) return ReplaceReport(emptyList(), emptyList(), emptyList())
        val first = replacing.rewrite(jobs.take(1))
        if (first.skipped.isNotEmpty()) return first
        val rest = replacing.rewrite(jobs.drop(1))
        return ReplaceReport(first.changed + rest.changed, rest.skipped, first.undo + rest.undo)
    }
}
