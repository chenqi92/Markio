package com.welape.markio.library

import com.welape.markio.text.Edits
import com.welape.markio.text.Finder
import com.welape.markio.text.Query
import com.welape.markio.text.Span
import com.welape.markio.text.TextCodec
import com.welape.markio.text.TextEdit
import com.welape.markio.text.Units

/** 改了哪些文件，没改哪些、为什么。 */
class ReplaceReport internal constructor(
    val changed: List<Changed>,
    val skipped: List<Skipped>,
    /** 怎么改回去。 */
    internal val undo: List<Undo>,
) {
    /** [count] 是改了几处。[at] 是照单子改的时候，单子上的第几处。 */
    data class Changed(val place: PlaceID, val path: String, val doc: DocID, val count: Int, val at: Int? = null)
    data class Skipped(val place: PlaceID, val path: String, val why: String, val at: Int? = null)

    /** [version] 是改完是哪一版，现在还是它才改回去。 */
    internal class Undo(val place: PlaceID, val path: String, val doc: DocID, val version: String, val edits: List<TextEdit>, /** 整篇是新建的，改回去就是扔进回收站。 */ val isMade: Boolean = false)

    /** 一共改了几处。 */
    val count: Int get() = changed.sumOf { it.count }
    val canUndo: Boolean get() = undo.isNotEmpty()
}

/** 提出来的一处改动，人点了头才写。路径是来源里的相对位置。 */
sealed interface Proposal {
    val place: PlaceID
    val path: String

    /** 一篇里的 [old] 换成 [new]，空的就是删掉。 */
    data class Edit(override val place: PlaceID, override val path: String, val doc: DocID, val old: String, val new: String) : Proposal

    /** 在末尾加一段。 */
    data class Append(override val place: PlaceID, override val path: String, val doc: DocID, val text: String) : Proposal

    /** 新建一篇。 */
    data class Create(override val place: PlaceID, override val path: String, val text: String) : Proposal
}

/** 换行照这个文件的来。 */
private fun fitted(words: String, text: String) = if ("\r\n" in text) words.replace("\r\n", "\n").replace("\n", "\r\n") else words

/** [old] 在 [text] 里的唯一一处。没有的、不止一处说不清是哪一处的，是空的。 */
internal fun only(old: String, text: String): Span? {
    val words = fitted(old, text).ifEmpty { return null }
    val at = text.indexOf(words)
    return if (at < 0 || text.indexOf(words, at + 1) >= 0) null else Span(at, at + words.length)
}

/** 几个文件一起换。每个文件重新读、重新找，已经对不上的整个跳过；旧的一版都留着，开着的那几篇会收到 [LibraryEvent.Incoming]。 */
internal class Replacing(private val sites: Sites, private val docs: Docs) {
    private val records get() = sites.records

    /** 要改的一个文件。[version] 是必须还是这一版；[edit] 说改哪几处，不能改就抛。 */
    class Rewrite(val place: PlaceID, val path: String, val doc: DocID?, val version: String? = null, val edit: (String) -> List<TextEdit>)

    suspend fun replace(files: List<FileHits>, query: Query, words: String, goesOn: () -> Boolean): ReplaceReport {
        val finder = Finder(query)
        return rewrite(files.filter { it.hits.isNotEmpty() }.map { file ->
            val wanted = file.hits.mapTo(HashSet()) { it.range }
            Rewrite(file.place, file.path, file.doc) { text ->
                val units = Units(text)
                val found = Aim.open(finder.all(units), text, units, file.path).filter { it.range in wanted }
                if (found.size < wanted.size) throw changed()
                finder.change(found, units, words).edits
            }
        }, goesOn)
    }

    /** 刚才那一次全部改回去。后来又改过的跳过，说出来。给出来的也能再撤销，就是重做。 */
    suspend fun undo(report: ReplaceReport): ReplaceReport {
        val (made, changed) = report.undo.partition { it.isMade }
        val back = rewrite(changed.map { one -> Rewrite(one.place, records.catalog.known(one.doc)?.path ?: one.path, one.doc, one.version) { one.edits } })
        val gone = ArrayList<ReplaceReport.Changed>()
        val kept = ArrayList<ReplaceReport.Skipped>()
        for (one in made) {
            val path = records.catalog.known(one.doc)?.takeIf { !it.isGone }?.path ?: one.path
            try {
                // 新建以后又写过的，就是人自己的了。
                if (docs.open(one.doc, isQuiet = true).version != one.version) throw changed()
                docs.trash(one.doc)
                gone += ReplaceReport.Changed(one.place, path, one.doc, 1)
            } catch (trouble: Trouble) {
                kept += ReplaceReport.Skipped(one.place, path, trouble.message)
            }
        }
        // 同一篇的几处，重做也要倒着来。
        return ReplaceReport(back.changed + gone, back.skipped + kept, back.undo.asReversed())
    }

    /** 照人点过头的单子改。同一篇的几处一起写，一处对不上不耽误别的。 */
    suspend fun carryOut(changes: List<Proposal>): ReplaceReport {
        val done = changes.mapIndexed { at, one ->
            val report = when (one) {
                is Proposal.Create -> make(one)
                is Proposal.Edit -> rewrite(listOf(Rewrite(one.place, one.path, one.doc) { text -> listOf(TextEdit(only(one.old, text) ?: throw changed(), fitted(one.new, text))) }))
                is Proposal.Append -> rewrite(listOf(Rewrite(one.place, one.path, one.doc) { text -> listOf(TextEdit(Span.at(text.length), fitted(tail(text) + one.text.trim('\n') + "\n", text))) }))
            }
            // 同一篇里的几处，照路径分不清没写成的是哪一处。
            ReplaceReport(report.changed.map { it.copy(at = at) }, report.skipped.map { it.copy(at = at) }, report.undo)
        }
        return ReplaceReport(done.flatMap { it.changed }, done.flatMap { it.skipped }, done.flatMap { it.undo }.asReversed())
    }

    private suspend fun make(one: Proposal.Create): ReplaceReport = try {
        sites.writable(one.place)
        val path = Paths.check(one.path)
        if (sites.folder(one.place).run { it.has(path) }) throw Trouble(Trouble.Code.Exists, "已经有同名的了")
        val card = docs.create(one.place, Paths.folder(path), Paths.stem(path), one.text)
        val version = docs.open(card.id, isQuiet = true).version
        ReplaceReport(listOf(ReplaceReport.Changed(one.place, card.path, card.id, 1)), emptyList(), listOf(ReplaceReport.Undo(one.place, card.path, card.id, version, emptyList(), isMade = true)))
    } catch (trouble: Trouble) {
        ReplaceReport(emptyList(), listOf(ReplaceReport.Skipped(one.place, one.path, trouble.message)), emptyList())
    }

    /** 加在末尾之前，和上面隔开一行。 */
    private fun tail(text: String) = if (text.isBlank()) "" else "\n".repeat(2 - text.takeLastWhile { it == '\n' || it == '\r' }.count { it == '\n' }.coerceAtMost(2))


    /** 全库改一个标签，`#项目` 改了，`#项目/甲` 跟着改。代码、公式、网址里的不是标签，不动。 */
    suspend fun retag(old: String, new: String): ReplaceReport {
        val retag = Retag(old, new)
        for (place in sites.places) {
            try {
                sites.keeper.surveyed(place.id)
            } catch (_: Trouble) {
                // 够不着的来源，改的时候会说。
            }
        }
        val ids = Lookup(sites).ask(isWaiting = true) { it.docs(old) }.toSet()
        return rewrite(records.catalog.cards().filter { it.id in ids }.map { Rewrite(it.place, it.path, it.id, edit = retag::edits) })
    }

    /** 一个个改。停下来了，没改到的也说出来。 */
    suspend fun rewrite(jobs: List<Rewrite>, goesOn: () -> Boolean = { true }): ReplaceReport {
        val changed = ArrayList<ReplaceReport.Changed>()
        val skipped = ArrayList<ReplaceReport.Skipped>()
        val undo = ArrayList<ReplaceReport.Undo>()
        for (job in jobs) {
            try {
                if (!goesOn()) throw Trouble(Trouble.Code.Other, "停下了，还没改到")
                val done = rewrite(job) ?: continue
                changed.add(ReplaceReport.Changed(done.place, done.path, done.doc, done.edits.size))
                undo.add(done)
            } catch (trouble: Trouble) {
                skipped.add(ReplaceReport.Skipped(job.place, job.path, trouble.message))
            }
        }
        for (place in changed.map { it.place }.distinct()) if (sites.find(place) != null) docs.wrote(place)
        return ReplaceReport(changed, skipped, undo)
    }

    /** 没有要改的是空的。 */
    private suspend fun rewrite(job: Rewrite): ReplaceReport.Undo? {
        val lone = job.doc?.let(sites.lones::find)
        val folder = lone?.folder ?: sites.writable(job.place)
        val id = job.doc ?: docs.id(job.path, job.place)
        val path = lone?.name ?: records.catalog.known(id)?.takeIf { !it.isGone }?.path ?: throw gone()
        if (sites.rescues.find(id) != null) throw Trouble(Trouble.Code.Other, "还有没存进去的字")
        val reading = docs.codings[id]
        val done = folder.run {
            repeat(4) { _ ->
                val item = it.item(path) ?: throw gone()
                if (item.isAway) throw Trouble(Trouble.Code.Other, "还没下载到这台设备上")
                Docs.checkSize(item.size)
                val old = it.read(path)
                val next = apply(job, old, reading, path) ?: return@run null
                records.keep(old, id, isAlways = true)
                try {
                    it.write(next.data, path, Digest.version(old))
                } catch (_: Folder.Changed) {
                    return@repeat
                }
                val version = Digest.version(next.data)
                if (lone != null) lone.version = version else records.note(path, next.data, job.place, id, it)
                return@run ReplaceReport.Undo(job.place, path, id, version, next.back)
            }
            throw Trouble(Trouble.Code.Other, "一直有人在改")
        } ?: return null
        // 也许正在哪个窗口里开着。
        sites.hub.tell(LibraryEvent.Incoming(id))
        return done
    }

    /** 改完的样子，和怎么改回去。 */
    private class Next(val data: ByteArray, val back: List<TextEdit>)

    /** 原来是什么编码还是什么编码，存不下的不硬来。 */
    private fun apply(job: Rewrite, old: ByteArray, reading: TextCodec.Encoding?, path: String): Next? {
        if (job.version != null && Digest.version(old) != job.version) throw changed()
        val read = Coding.readHinted(reading, old, path)
        val edits = job.edit(read.text).sortedBy { it.range.start }
        if (edits.isEmpty()) return null
        val new = try {
            Edits.apply(edits, read.text)
        } catch (_: Edits.Failure) {
            throw changed()
        }
        if (new == read.text) return null
        var shift = 0
        val back = edits.map { (range, words) ->
            val from = range.start + shift
            shift += words.length - range.length
            TextEdit(Span(from, from + words.length), read.text.substring(range.start, range.end))
        }
        return Next(Coding(read.coding.encoding, TextCodec.Newline.MIXED).data(new), back)
    }

    private companion object {
        fun changed() = Trouble(Trouble.Code.Other, "后来又改过")
        fun gone() = Trouble(Trouble.Code.NotFound, "不在了")
    }
}
