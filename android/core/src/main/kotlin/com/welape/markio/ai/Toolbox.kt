package com.welape.markio.ai

import com.welape.markio.library.Answered
import com.welape.markio.library.DocCard
import com.welape.markio.library.DocID
import com.welape.markio.library.Library
import com.welape.markio.library.OpenedDoc
import com.welape.markio.library.Paths
import com.welape.markio.library.Place
import com.welape.markio.library.PlaceID
import com.welape.markio.library.Proposal
import com.welape.markio.library.Scope
import com.welape.markio.library.TagCount
import com.welape.markio.library.Trouble
import com.welape.markio.library.holds
import com.welape.markio.library.only
import com.welape.markio.text.LineIndex
import com.welape.markio.text.Span
import com.welape.markio.text.Units
import java.util.Locale
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

/** 笔记对它来说叫什么：来源里的路径。来源不止一处时，前面带上来源的名字。 */
internal class Names(val places: List<Place>, val cards: List<DocCard>) {
    private val isMany = places.size > 1
    private val titles = places.associate { it.id to it.name }
    val ids by lazy { cards.mapTo(HashSet()) { it.id } }
    fun name(place: PlaceID, path: String) = if (isMany) Paths.join(titles[place].orEmpty(), path) else path
    fun name(card: DocCard) = if (card.isLoose) card.file else name(card.place, card.path)

    /** 它说的是哪一篇。扩展名、大小写、只写了名字，说得清是哪一篇就认。 */
    fun find(path: String): DocCard? {
        val clean = path.trim().removePrefix("[[").removeSuffix("]]").trim('/')
        fun plain(text: String) = text.lowercase(Locale.ROOT)
        val all = listOf<(DocCard) -> Boolean>(
            { name(it) == clean }, { name(it) == "$clean.md" }, { it.path == clean }, { plain(name(it)) == plain(clean) || plain(name(it)) == plain("$clean.md") }, { plain(it.stem) == plain(Paths.stem(clean)) && plain(it.path).endsWith(plain(clean).removeSuffix(".md") + ".md") },
        )
        return all.firstNotNullOfOrNull { test -> cards.filter(test).singleOrNull() }
    }

    /** 一个文件夹是哪一处的哪一层。空的是最外面。 */
    fun folder(path: String): Pair<PlaceID?, String> {
        val clean = path.trim().trim('/')
        if (!isMany) return places.firstOrNull()?.id to clean
        val place = places.firstOrNull { it.name == clean.substringBefore('/') } ?: return null to clean
        return place.id to clean.substringAfter('/', "")
    }

    fun isInside(card: DocCard, place: PlaceID?, folder: String) = (place == null || card.place == place) && (folder.isEmpty() || card.path.startsWith("$folder/"))
}

/** 让它自己翻笔记：它要哪样就照做，结果洗过再给它。要改的只记成单子，一个字都不写。[scope] 以外的对它来说没有。 */
class Toolbox(private val library: Library, private val nearness: Nearness? = null, private val scope: Scope = Scope.All) {
    /** `step` 是界面上说的一句，`result` 里数得出有几处没发。 */
    class Outcome(val result: Result, val step: String, val change: Proposal? = null)
    private class Refusal(message: String) : Exception(message)
    private class Reply(val text: Cleaned, val step: String, val change: Proposal? = null)

    /** 这一趟读过的，不用再读。 */
    private val opened = HashMap<DocID, OpenedDoc>()
    private val washed = HashMap<DocID, Cleaned.Whole>()
    private suspend fun open(card: DocCard) = opened[card.id] ?: library.open(card.id, isQuiet = true).also { opened[card.id] = it }

    suspend fun use(call: Call): Outcome {
        val step = "${Shared.tools.firstOrNull { it.name == call.name }?.let { STEPS[it.name] } ?: call.name}"
        return try {
            val reply = withContext(Dispatchers.Default) { answer(call) }
            Outcome(Result(call.id, reply.text), reply.step, reply.change)
        } catch (stop: CancellationException) {
            throw stop
        } catch (no: Refusal) {
            Outcome(Result(call.id, Cleaned.of(no.message.orEmpty()), isError = true), step)
        } catch (trouble: Trouble) {
            Outcome(Result(call.id, Cleaned.of(trouble.message), isError = true), step)
        }
    }

    private suspend fun names() = Names(library.places(), library.docs().filter(scope::holds))
    private fun Call.words(key: String) = input.words(key)

    private suspend fun answer(call: Call): Reply {
        val names = names()
        fun card(): DocCard = names.find(call.words("path")) ?: throw Refusal("没有“${call.words("path")}”这一篇")
        return when (call.name) {
            "search_notes" -> search(call.words("query"), call.words("folder"), call.words("tag"), names)
            "read_note" -> read(card(), (call.input["from"] as? Number)?.toInt() ?: 1, names)
            "list_notes" -> list(call.words("folder"), names)
            "list_tags" -> tags(names).take(MOST_ROWS).let { tags -> Reply(Cleaned.of(tags.joinToString("\n") { "#${it.name} ${it.count} 篇" }.ifEmpty { "一个标签都没有" }), "看了标签") }
            "list_tasks" -> tasks(call.words("folder"), names)
            "edit_note" -> edit(card(), call.words("old"), call.words("new"), names)
            "append_note" -> card().let { card ->
                writable(card.place, names)
                propose(Proposal.Append(card.place, card.path, card.id, sound(call.words("text"))), "想在“${card.name}”末尾加一段")
            }
            "create_note" -> create(call.words("path"), sound(call.words("text")), names)
            else -> throw Refusal("没有“${call.name}”这样工具")
        }
    }

    private suspend fun search(query: String, folder: String, tag: String, names: Names): Reply {
        if (query.isBlank()) throw Refusal("要找什么没有写")
        val tagged = tag.trim().trimStart('#').ifEmpty { null }?.let { library.docs(it).mapTo(HashSet()) { card -> card.id } }
        val within = if (folder.isBlank() && tagged == null) scope else names.folder(folder).let { (place, path) -> Scope.OfDocs(names.cards.filter { names.isInside(it, place, path) && (tagged == null || it.id in tagged) }.map { it.id }) }
        val found = (nearness?.answers(library, query, within, 8) ?: library.answers(query, within, 8)).found
        val text = Cleaned.join(*found.map { one -> Cleaned.again(head(one, names) + "\n" + one.sent) }.toTypedArray())
        return Reply(if (found.isEmpty()) Cleaned.of("没有找到。换个说法再试试") else text, "找“${query.trim().take(20)}”")
    }

    /** 只数得到能翻的那几篇，别处才有的标签不说。 */
    private suspend fun tags(names: Names): List<TagCount> =
        if (scope == Scope.All) library.tags() else library.tags().mapNotNull { one -> library.docs(one.name).count { it.id in names.ids }.let { if (it > 0) one.copy(count = it) else null } }

    /** 在哪一篇、哪一节、第几行。 */
    private suspend fun head(one: Answered, names: Names): String {
        val line = try { open(one.card).let { doc -> line(doc.text, one.range.start) } } catch (_: Trouble) { null }
        return listOfNotNull(names.name(one.card), one.sentSection.ifEmpty { null }?.let { "“$it”" }, line?.let { "第 $it 行" }).joinToString("，")
    }

    private fun line(text: String, at: Int) = (0 until minOf(at, text.length)).count { text[it] == '\n' } + 1

    private suspend fun read(card: DocCard, from: Int, names: Names): Reply {
        val text = open(card).text
        val lines = LineIndex(Units(text))
        val first = (from - 1).coerceIn(0, maxOf(0, lines.count - 1))
        val start = lines.start(first)
        var end = start + Budget.head(text.substring(start), ONCE)
        // 停在一行的末尾，接着读的时候才对得上。
        var last = if (end >= text.length) lines.count - 1 else lines.line(end)
        if (end < text.length && lines.start(last) > start) { end = lines.start(last); last-- }
        val head = "${names.name(card)}，第 ${first + 1} 到 ${last + 1} 行，共 ${lines.count} 行"
        val rest = if (end < text.length) Cleaned.of("后面还有，从第 ${last + 2} 行接着读") else null
        return Reply(Cleaned.join(Cleaned.of(head), Cleaned.of(text, Span(start, end)), rest), "读“${card.name}”")
    }

    private fun list(folder: String, names: Names): Reply {
        val (place, path) = names.folder(folder)
        val rows = if (names.places.size > 1 && folder.isBlank()) names.places.filter { one -> scope == Scope.All || names.cards.any { it.place == one.id } }.map { it.name + "/" } else {
            val all = names.cards.filter { names.isInside(it, place, path) }
            val depth = if (path.isEmpty()) 0 else path.length + 1
            val folders = all.filter { '/' in it.path.substring(depth) }.map { it.path.substring(0, depth) + it.path.substring(depth).substringBefore('/') }.distinct().sorted()
            folders.map { names.name(place ?: names.places.first().id, it) + "/" } + all.filter { '/' !in it.path.substring(depth) }.sortedBy { it.path }.map(names::name)
        }
        val more = if (rows.size > MOST_ROWS) "\n还有 ${rows.size - MOST_ROWS} 个没列" else ""
        return Reply(Cleaned.of(rows.take(MOST_ROWS).joinToString("\n").ifEmpty { "这里什么都没有" } + more), if (folder.isBlank()) "看有哪些笔记" else "看“${folder.trim()}”里有什么")
    }

    private suspend fun tasks(folder: String, names: Names): Reply {
        val (place, path) = if (folder.isBlank()) null to "" else names.folder(folder)
        val all = library.todos().filter { names.isInside(it.card, place, path) && (scope == Scope.All || it.card.id in names.ids) }
        val rows = all.take(MOST_TASKS).map { one ->
            val text = try { open(one.card).text } catch (_: Trouble) { null }
            val line = text?.let { line(it, one.mark) }
            "- [ ] ${text?.let { hidden(one.card, it, one.mark) } ?: one.text}（${names.name(one.card)}${if (line == null) "" else "，第 $line 行"}）"
        }
        val more = if (all.size > MOST_TASKS) "\n还有 ${all.size - MOST_TASKS} 件没列" else ""
        return Reply(Cleaned.again(rows.joinToString("\n").ifEmpty { "没有没做完的" } + more), "看待办")
    }

    /** 这一行照整篇看有不能发的，给换掉以后的样子。没有是空的。 */
    private fun hidden(card: DocCard, text: String, mark: Int): String? {
        val whole = washed.getOrPut(card.id) { Cleaned.Whole(text) }
        val start = minOf(mark + 2, text.length)
        val row = Span(start, text.indexOf('\n', start).let { if (it < 0) text.length else it })
        return if (whole.hides(row)) whole.cut(row).text.trim() else null
    }

    // region 只是提出来

    private suspend fun edit(card: DocCard, old: String, new: String, names: Names): Reply {
        writable(card.place, names)
        if (old.isEmpty()) throw Refusal("old 是空的")
        val text = library.open(card.id, isQuiet = true).also { opened[card.id] = it }.text
        if (only(old, text) == null) throw Refusal(if (old.replace("\r\n", "\n") in text.replace("\r\n", "\n")) "这几个字在“${card.name}”里不止一处，多带几个前后的字" else "“${card.name}”里没有这几个字，先读一遍，照原文一字不差地写")
        if (old == new) throw Refusal("和原来一样，没有要改的")
        return propose(Proposal.Edit(card.place, card.path, card.id, old, sound(new)), "想改“${card.name}”里的一处")
    }

    private suspend fun create(path: String, text: String, names: Names): Reply {
        val clean = path.trim().trim('/').let { if (Paths.isDoc(it)) it else "$it.md" }
        val (place, own) = names.folder(clean)
        val goal = place?.takeIf { names.places.first { one -> one.id == it }.isReadOnly.not() } ?: if (names.places.size > 1 && place == null) names.places.firstOrNull { !it.isReadOnly }?.id else null
        if (goal == null) throw Refusal("那里只看不改，换个地方")
        Paths.check(own)
        if (library.docs().any { it.place == goal && it.path.equals(own, ignoreCase = true) }) throw Refusal("已经有“$path”了，换个名字")
        return propose(Proposal.Create(goal, own, text), "想新建“${Paths.stem(own)}”")
    }

    /** 我们自己放的记号不能写进笔记，不然账号就真的被盖掉了。 */
    private fun sound(text: String) = if (Cleaned.isSigned(text)) throw Refusal("里面有没发给你的账号或密钥，绕开那几个字再提") else text
    private fun writable(place: PlaceID, names: Names) { if (names.places.firstOrNull { it.id == place }?.isReadOnly != false) throw Refusal("这个来源只看不改") }
    private fun propose(change: Proposal, step: String) = Reply(Cleaned.of("已经摆给他看了，改不改由他点头"), step, change)

    // endregion

    private companion object {
        /** 一次最多读多少字，后面的叫它接着读。 */
        const val ONCE = 8_000
        const val MOST_ROWS = 300
        const val MOST_TASKS = 80
        val STEPS = mapOf("search_notes" to "没找成", "read_note" to "没读到", "list_notes" to "没看成", "list_tags" to "没看成", "list_tasks" to "没看成", "edit_note" to "没提成", "append_note" to "没提成", "create_note" to "没提成")
    }
}
