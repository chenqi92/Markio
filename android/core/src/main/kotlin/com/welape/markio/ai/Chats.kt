package com.welape.markio.ai

import com.welape.markio.library.DiskTree
import com.welape.markio.library.Json
import com.welape.markio.library.Proposal
import com.welape.markio.library.Trouble
import com.welape.markio.library.away
import com.welape.markio.library.uuid
import com.welape.markio.text.Span
import java.io.File
import java.time.Instant
import java.time.format.DateTimeParseException
import java.util.UUID
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock

/** 以前的对话，一次一个文件。没说过话的不存。 */
class Chats internal constructor(folder: File) {
    private val tree = DiskTree(folder.toPath())
    private val turn = Mutex()

    /** 名单上的一条。`spot` 是搜的时候对上的那几个字，前后带一点。 */
    data class Entry(val id: UUID, val name: String, val changed: Instant, val count: Int, val spot: String = "")

    /** 读过的，文件没变就不再读。 */
    private class Known(val stamp: String, val entry: Entry, val words: String)
    private var known = HashMap<UUID, Known>()

    /** 最近说过的在前。`words` 是要找的字，空着就是全部。 */
    suspend fun list(words: String = ""): List<Entry> = turn.withLock { away { all() } }.let { all ->
        val asked = words.trim().lowercase()
        if (asked.isEmpty()) all.map { it.entry } else away {
            all.mapNotNull { one ->
                val at = one.words.indexOf(asked, ignoreCase = true)
                when {
                    at >= 0 -> one.entry.copy(spot = one.words.substring(maxOf(0, at - 12), minOf(one.words.length, at + asked.length + 40)).replace(Regex("\\s+"), " ").trim())
                    one.entry.name.contains(asked, ignoreCase = true) -> one.entry
                    else -> null
                }
            }
        }
    }.sortedByDescending { it.changed }

    private fun all(): List<Known> {
        val files = try { tree.list("") } catch (_: Trouble) { return emptyList() }
        val next = HashMap<UUID, Known>()
        for (file in files) {
            val id = file.name.takeIf { it.endsWith(".json") }?.let { uuid(it.removeSuffix(".json")) } ?: continue
            next[id] = known[id]?.takeIf { it.stamp == file.stamp } ?: load(id)?.let { chat ->
                Known(file.stamp, Entry(chat.id, chat.title, chat.changed, chat.items.size), chat.items.joinToString("\n") { it.question.text + "\n" + it.answer.text })
            } ?: continue
        }
        known = next
        return next.values.toList()
    }

    suspend fun read(id: UUID): Chat? = turn.withLock { away { load(id) } }

    /** 说到一半就断了的，读回来是断了。看不懂的挪到一边留着，不会被盖掉。 */
    private fun load(id: UUID): Chat? = try {
        read(tree.read("$id.json").decodeToString()) ?: null.also { tree.move("$id.json", "$id-${System.currentTimeMillis()}.bad") }
    } catch (_: Trouble) {
        null
    }

    /** 先落到盘上再换名字，写不进去的抛出来，原来那一份还在。删掉了的不再写。 */
    suspend fun write(chat: Chat) = turn.withLock { away { save(chat) } }
    private fun save(chat: Chat) { if (chat.items.isNotEmpty() && chat.id !in gone) tree.replace("${chat.id}.json", written(chat).toByteArray()) }

    /** 删掉了的几次。手上还留着旧的一份、等着要存的，不能又存回来。 */
    private val gone = HashSet<UUID>()

    suspend fun rename(id: UUID, name: String) = turn.withLock { away { load(id)?.let { save(it.copy(name = name.trim())) }; Unit } }
    suspend fun remove(id: UUID) = turn.withLock {
        away {
            try { tree.remove("$id.json") } catch (trouble: Trouble) { if (trouble.code != Trouble.Code.NotFound) throw trouble }
            gone += id
        }
    }

    internal companion object {
        fun written(chat: Chat): String = Json.write(mapOf("id" to chat.id, "name" to chat.name, "made" to chat.made, "changed" to chat.changed, "items" to chat.items.map { (question, answer) ->
            mapOf(
                "question" to mapOf(
                    "text" to question.text, "about" to question.about, "sent" to question.sent, "given" to question.given, "hidden" to question.hidden, "unseen" to question.unseen, "dropped" to question.dropped, "date" to question.date,
                    "from" to question.from?.mapNotNull(Carried::fields), "leans" to question.leans, "bare" to question.bare, "isMore" to question.isMore,
                ),
                "answer" to mapOf(
                    "text" to answer.text, "thinking" to answer.thinking, "seconds" to answer.seconds, "from" to write(answer.from), "how" to answer.how?.name,
                    "say" to answer.failure?.say, "more" to answer.failure?.more, "read" to answer.read, "wrote" to answer.wrote, "steps" to answer.steps, "hidden" to answer.hidden,
                    "cites" to answer.cites.map { mapOf("number" to it.number, "doc" to it.doc, "name" to it.name, "section" to it.section, "range" to listOf(it.range.start, it.range.end), "opening" to it.opening) },
                    "proposals" to answer.proposals.map { write(it.change) + mapOf("state" to it.state.name, "why" to it.why) }, "turns" to answer.turns.mapNotNull(::write),
                ),
            )
        }))

        private fun write(from: Source) = listOf(from.provider, from.model)
        private fun write(change: Proposal): Map<String, Any?> = mapOf("place" to change.place, "path" to change.path) + when (change) {
            is Proposal.Edit -> mapOf("doc" to change.doc, "old" to change.old, "new" to change.new)
            is Proposal.Append -> mapOf("doc" to change.doc, "text" to change.text)
            is Proposal.Create -> mapOf("text" to change.text)
        }

        private fun write(turn: Turn): Map<String, Any?>? = when (turn) {
            is Turn.Asked -> null
            is Turn.Said -> mapOf(
                "from" to write(turn.from), "text" to turn.text, "calls" to turn.calls.map { mapOf("id" to it.id, "name" to it.name, "input" to it.input, "extra" to it.extra) }, "content" to turn.content, "keep" to turn.keep,
            )
            is Turn.Did -> mapOf("results" to turn.results.map { mapOf("id" to it.id, "text" to it.text.text, "isError" to it.isError) })
        }

        /** 看不懂的是空的。要带回去的那几句，数也照原来的写法留着。 */
        fun read(text: String): Chat? {
            val all = map(Json.read(text, isExact = true))
            return try {
                val items = ArrayList<Exchange>()
                for (one in list(all["items"]).map(::map)) items += Exchange(question(map(one["question"]), items.lastOrNull()?.question), answer(map(one["answer"])))
                Chat(uuid(all.words("id"))!!, all.words("name"), Instant.parse(all.words("made")), Instant.parse(all.words("changed")), items)
            } catch (_: DateTimeParseException) {
                null
            } catch (_: RuntimeException) {
                // 少了的、种类不对的，都算读不懂。
                null
            }
        }

        private fun question(it: Map<String, Any?>, before: Question?): Question {
            val (text, about) = it.words("text") to list(it["about"]).map { one -> "$one" }
            // 从前只写了带着的叫什么，不能当成什么都没带。那时候的“接着说”连这个都没有写，跟着上一问。
            val isBare = "from" !in it && about.isEmpty() && !(text == "接着说" && before != null && before.from == null)
            return Question(text, about, it.words("sent"), it.number("given"), it.number("hidden"), it.number("unseen"), it.number("dropped"), Instant.parse(it.words("date")),
                if (isBare) emptyList() else (it["from"] as? List<*>)?.map { one -> Carried.about(map(one)) }, (it["leans"] as? String)?.let(Instant::parse), it.number("bare"), it["isMore"] == true)
        }

        private fun answer(it: Map<String, Any?>) = Answer(
            it.words("text"), it.words("thinking"), it.number("seconds"), source(it["from"]), (it["how"] as? String)?.let(How::valueOf) ?: How.CUT, (it["say"] as? String)?.let { say -> Failure(say, it["more"] as? String) },
            it.number("read"), it.number("wrote"), list(it["steps"]).map { one -> "$one" }, it.number("hidden"),
            list(it["cites"]).map(::map).map { Cite(it.number("number"), uuid(it.words("doc"))!!, it.words("name"), it.words("section"), list(it["range"]).let { (start, end) -> Span((start as Number).toInt(), (end as Number).toInt()) }, it.words("opening")) },
            list(it["proposals"]).map(::map).map { Proposed(proposal(it), Proposed.State.valueOf(it.words("state")), it.words("why")) },
            // 存着的是洗过的，再洗一遍还是它，也还是只有洗过的才发得出去。
            list(it["turns"]).map(::map).map { turn(it) },
        )

        private fun source(value: Any?) = list(value).let { Source(it[0] as String, it[1] as String) }
        private fun proposal(it: Map<String, Any?>): Proposal {
            val place = uuid(it.words("place"))!!
            val doc = uuid(it.words("doc"))
            return if (doc == null) Proposal.Create(place, it.words("path"), it.words("text")) else if ("old" in it) Proposal.Edit(place, it.words("path"), doc, it.words("old"), it.words("new")) else Proposal.Append(place, it.words("path"), doc, it.words("text"))
        }

        private fun turn(it: Map<String, Any?>): Turn = if ("results" in it) Turn.Did(list(it["results"]).map(::map).map { Result(it.words("id"), Cleaned.again(it.words("text")), it["isError"] == true) }) else Turn.Said(
            source(it["from"]), it.words("text"), list(it["calls"]).map(::map).map { Call(it.words("id"), it.words("name"), map(it["input"]), map(it["extra"])) }, list(it["content"]).map(::map), map(it["keep"]),
        )

        private fun Map<String, Any?>.number(key: String) = (get(key) as? Number)?.toInt() ?: 0
    }
}

/** 带着的几样写成字：存进对话、被系统收走以前记下来，都用它。没洗过的整篇绝不写，还没洗过的选中的字也不写。 */
object Carried {
    fun write(all: List<About>): String = Json.write(all.mapNotNull(::fields))

    /** 读不懂的是空的。 */
    fun read(text: String): List<About>? = try {
        (Json.read(text) as? List<*>)?.map { about(map(it)) }
    } catch (_: RuntimeException) {
        null
    }

    internal fun fields(one: About): Map<String, Any?>? = when (one) {
        is About.Doc -> mapOf("kind" to "doc", "id" to one.id, "name" to one.name)
        is About.Part -> one.sent?.let { mapOf("kind" to "part", "id" to one.id, "name" to one.name, "range" to listOf(one.range.start, one.range.end), "sent" to it) }
        is About.Folder -> mapOf("kind" to "folder", "place" to one.place, "path" to one.path, "name" to one.name)
        is About.Tag -> mapOf("kind" to "tag", "name" to one.name)
        About.All -> mapOf("kind" to "all")
    }

    internal fun about(it: Map<String, Any?>): About = when (val kind = it["kind"]) {
        "doc" -> About.Doc(uuid(it.words("id"))!!, it.words("name"))
        "part" -> About.Part(uuid(it.words("id"))!!, it.words("name"), list(it["range"]).let { (start, end) -> Span((start as Number).toInt(), (end as Number).toInt()) }, sent = it.words("sent"))
        "folder" -> About.Folder(uuid(it.words("place"))!!, it.words("path"), it.words("name"))
        "tag" -> About.Tag(it.words("name"))
        "all" -> About.All
        else -> error("不认识 $kind")
    }
}
