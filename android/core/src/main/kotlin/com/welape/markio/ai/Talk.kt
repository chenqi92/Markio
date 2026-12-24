package com.welape.markio.ai

import com.welape.markio.library.DocCard
import com.welape.markio.library.DocID
import com.welape.markio.library.Library
import com.welape.markio.library.Scope
import com.welape.markio.text.Span
import java.time.Instant
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.collect
import kotlinx.coroutines.flow.flow
import kotlinx.coroutines.withContext

/** 准备好要问的一句。[ask] 是空的就不用发：笔记里一段都没找到。 */
class Prepared(val question: Question, val cites: List<Cite>, val ask: Ask?, internal val toolbox: Toolbox?)

/** 选中的字、整篇要做的一件事。`range` 是真正给它看了的那一段，结果只换那一段。 */
class Errand(val task: Task, val ask: Ask, val seen: Cleaned, /** 开始那一刻的整篇，[range] 说的是它里面的位置。 */ val whole: String, val range: Span, /** 有多少字没给它看，和是不是前面的。 */ val unseen: Int, val isTail: Boolean) {
    /** 给它看的那一段原来的字。 */
    val old: String get() = whole.substring(range.start, range.end)
}

/** 怎么问：带上什么、规矩怎么说、一轮轮怎么来。 */
class Talk(private val assistant: Assistant, private val library: Library) {
    /**
     * 把问题和带着的几样排成要发的一次。`isRoaming` 是让它自己翻笔记。
     *
     * `now` 是正开着、还没存的那几篇现在写着什么，没有就读磁盘上的。
     */
    suspend fun prepare(route: Route, chat: Chat, words: String, about: List<About>, isRoaming: Boolean, now: (DocID) -> String? = { null }): Prepared = withContext(Dispatchers.Default) {
        val room = Budget.room(route.model.room)
        val parts = ArrayList<Cleaned>()
        // 刚说过的一问一答要留着，放不下的是附带的正文。
        var left = room - Budget.weigh(words) - reserved(chat, room)
        var unseen = 0
        for (one in about) {
            val (id, range) = when (one) { is About.Doc -> one.id to null; is About.Part -> one.id to one.range; else -> continue }
            val text = (one as? About.Part)?.whole ?: now(id) ?: library.open(id, isQuiet = true).text
            val whole = (range ?: Span(0, text.length)).let { Span(minOf(it.start, text.length), minOf(it.end, text.length)) }
            val label = Cleaned.of(if (one is About.Part) "“${one.name}”里选中的一段：" else "笔记“${one.name}”：")
            left -= Budget.weigh(label.text) + GAP
            val end = whole.start + Budget.head(text.substring(whole.start, whole.end), maxOf(0, left))
            unseen += Budget.count(text.substring(end, whole.end))
            if (end == whole.start && !whole.isEmpty) continue
            left -= Budget.weigh(text.substring(whole.start, end))
            parts += Cleaned.join(label, Cleaned.of(text, Span(whole.start, end)))
        }
        val searched = about.filter { it.isSearched }
        val cites = ArrayList<Cite>()
        if (searched.isNotEmpty()) {
            val found = assistant.nearness.answers(library, words, scope(searched), 12).found
            if (found.isEmpty() && parts.isEmpty() && !isRoaming) return@withContext Prepared(Question(words, about.map { it.label }), emptyList(), null, null)
            found.forEachIndexed { at, one ->
                cites += Cite(at + 1, one.card.id, one.card.name, one.section, one.range, one.opening)
                parts += Cleaned.again("[${at + 1}] ${one.card.name}${if (one.sentSection.isEmpty()) "" else " · ${one.sentSection}"}\n${one.sent}")
            }
        }
        val material = Cleaned.join(*parts.toTypedArray())
        val asked = Cleaned.of(words)
        // 同一篇刚才给过、没有变过、这回也还带着的，不用再给一遍。
        val same = if (material.text.isEmpty() || cites.isNotEmpty()) null else past(chat, room - Budget.weigh(asked.text), isRoaming).whole.firstOrNull { old ->
            old.given > 0 && old.sent.take(old.given).let { it == material.text || unseen > 0 && it.startsWith(material.text) }
        }
        val sent = if (same != null) asked else Cleaned.join(material, asked)
        val question = Question(words, about.map { it.label }, sent.text, if (same != null) 0 else material.text.length, material.count + asked.count, same?.unseen ?: unseen)
        prepared(route, chat, question, sent, cites, isRoaming)
    }

    /** 再问一遍，照那时候发出去的原样，选中的字也还是那时候的。没发过的、换了模型装不下的是空的，要重新备一份。 */
    suspend fun again(route: Route, chat: Chat, old: Exchange, isRoaming: Boolean): Prepared? = withContext(Dispatchers.Default) {
        val sent = Cleaned.again(old.question.sent)
        if (sent.text.isEmpty() || Budget.weigh(sent.text) > Budget.room(route.model.room)) null else prepared(route, chat, old.question.copy(date = Instant.now()), sent, old.answer.cites, isRoaming)
    }

    private fun prepared(route: Route, chat: Chat, question: Question, sent: Cleaned, cites: List<Cite>, isRoaming: Boolean): Prepared {
        val past = past(chat, Budget.room(route.model.room) - Budget.weigh(sent.text), isRoaming)
        val system = Cleaned.join(Cleaned.of(Shared.system), if (isRoaming) Cleaned.of(Shared.toolSystem) else null, if (cites.isEmpty()) null else Cleaned.of(CITING))
        val ask = Ask(route.model.id, past.turns + Turn.Asked(sent), system, if (isRoaming) Shared.tools else emptyList(), Budget.most(route.model.room))
        return Prepared(question.copy(dropped = past.dropped), cites, ask, if (isRoaming) Toolbox(library, assistant.nearness) else null)
    }

    /** 回答里写的双链说的是哪一篇。 */
    suspend fun find(path: String): DocCard? = withContext(Dispatchers.Default) { Names(library.places(), library.docs()).find(path) }

    private suspend fun scope(about: List<About>): Scope {
        if (About.All in about) return Scope.All
        val one = about.singleOrNull()
        if (one is About.Folder) return if (one.path.isEmpty()) Scope.OfPlace(one.place) else Scope.OfFolder(one.path, one.place)
        val docs = library.docs()
        return Scope.OfDocs(about.flatMap { of ->
            when (of) {
                is About.Folder -> docs.filter { it.place == of.place && (of.path.isEmpty() || it.path.startsWith(of.path + "/")) }.map { it.id }
                is About.Tag -> library.docs(of.name).map { it.id }
                else -> emptyList()
            }
        }.distinct())
    }

    /** 前面说过的：要带上的几句，几问没带上，哪几问连附带的正文都在里面。 */
    private class Past(val turns: List<Turn>, val dropped: Int, val whole: List<Question>)

    /** 没发出去的、没答成的，对它来说没有说过。近的在前。 */
    private fun told(chat: Chat) = chat.items.filter { it.question.sent.isNotEmpty() && it.answer.turns.isNotEmpty() }.asReversed()

    /** 从最近的往前放，先只放一问一答，还有富余，再把附带的正文、翻过的笔记放回来。 */
    private fun past(chat: Chat, room: Int, isRoaming: Boolean): Past {
        val told = told(chat)
        // 自己翻笔记的，要给接着翻的留地方。
        val most = if (isRoaming) room / 2 else room
        val kept = ArrayList<List<Turn>>()
        var used = 0
        for (one in told) {
            val short = short(one)
            used += weigh(short)
            if (used > room) { used -= weigh(short); break }
            kept += short
        }
        val whole = ArrayList<Question>()
        for (at in kept.indices) {
            val fit = longer(told[at]).firstOrNull { used - weigh(kept[at]) + weigh(it.first) <= most } ?: continue
            used += weigh(fit.first) - weigh(kept[at])
            kept[at] = fit.first
            if (fit.second) whole += told[at].question
        }
        return Past(kept.asReversed().flatten(), told.size - kept.size, whole)
    }

    /** 给一问一答留多少地方：最近的一问一答总要留，再往前的最多占一半。 */
    private fun reserved(chat: Chat, room: Int): Int {
        var sum = 0
        for ((at, one) in told(chat).withIndex()) {
            val size = weigh(short(one))
            if (at > 0 && sum + size > room / 2) break
            sum += size
        }
        return minOf(sum, room * 3 / 4)
    }

    /** 只有问的话和答的话。 */
    private fun short(one: Exchange): List<Turn> = listOf(asked(one.question), Turn.Said(one.answer.from, one.answer.text))
    private fun asked(question: Question) = Turn.Asked(Cleaned.again(question.sent.drop(question.given).trimStart('\n')))

    /** 再长一点的几种样子，最长的在前：原样的；不带正文的；翻过的笔记从头几轮起去掉的。后面说的是不是原样。 */
    private fun longer(one: Exchange): Sequence<Pair<List<Turn>, Boolean>> = sequence {
        val turns = one.answer.turns
        yield(listOf(Turn.Asked(Cleaned.again(one.question.sent))) + turns to true)
        if (one.question.given > 0) yield(listOf(asked(one.question)) + turns to false)
        for (at in turns.indices) if (turns[at] is Turn.Did && at < turns.lastIndex) yield(listOf(asked(one.question)) + turns.drop(at + 1) to false)
    }

    /** 问，一件件听着。最后一件是 [Heard.End]。 */
    fun speak(route: Route, prepared: Prepared): Flow<Heard> = rounds(route, prepared.ask!!, prepared.toolbox)

    /** 它要用工具就去做，做完把结果给它接着说；没有工具的只有一轮。 */
    internal fun rounds(route: Route, ask: Ask, toolbox: Toolbox?): Flow<Heard> = flow {
        var turns = ask.turns
        var left = Budget.room(route.model.room) - weigh(turns)
        var (read, wrote) = 0 to 0
        var round = 0
        var hasPaused = false
        var isSpoken = false
        while (true) {
            round++
            var end: Heard.End? = null
            var isFresh = true
            var (readNow, wroteNow) = 0 to 0
            assistant.sender.send(route, Ask(ask.model, turns, ask.system, ask.tools, ask.most)).collect { one ->
                when (one) {
                    is Heard.End -> end = one
                    is Heard.Usage -> { readNow = one.read; wroteNow = one.wrote; emit(Heard.Usage(read + readNow, wrote + wroteNow)) }
                    is Heard.Text -> {
                        // 翻完笔记接着说的，另起一段。
                        if (isFresh && isSpoken && !hasPaused) emit(Heard.Text("\n\n"))
                        isFresh = false
                        isSpoken = true
                        emit(one)
                    }
                    else -> emit(one)
                }
            }
            read += readNow
            wrote += wroteNow
            val last = end ?: return@flow
            if (last.how == How.PAUSE && !hasPaused) {
                hasPaused = true
                turns = turns + last.said
                emit(Heard.Kept(last.said))
                continue
            }
            if (last.how != How.TOOL || toolbox == null || round > MOST_ROUNDS) return@flow emit(when (last.how) {
                How.TOOL -> last.copy(how = How.LONG, said = Turn.Said(last.said.from, last.said.text))
                // 又停下来一次，还没说完，别当成说完了。
                How.PAUSE -> last.copy(how = How.LONG)
                else -> last
            })
            hasPaused = false
            emit(Heard.Kept(last.said))
            val results = last.said.calls.map { call ->
                if (round == MOST_ROUNDS) return@map Result(call.id, Cleaned.of("翻得够多了，就用读到的回答"), isError = true)
                if (left <= 0) return@map Result(call.id, Cleaned.of("读得太多，装不下了，就用读到的回答"), isError = true)
                val done = toolbox.use(call)
                emit(Heard.Step(done.step, done.result.text.count))
                done.change?.let { emit(Heard.Proposing(it)) }
                left -= Budget.weigh(done.result.text.text)
                done.result
            }
            val did = Turn.Did(results)
            emit(Heard.Kept(did))
            turns = turns + last.said + did
        }
    }

    private fun weigh(turns: List<Turn>): Int = turns.sumOf(::weigh)
    private fun weigh(turn: Turn): Int = when (turn) {
        is Turn.Asked -> Budget.weigh(turn.text.text)
        is Turn.Said -> Budget.weigh(turn.text) + turn.calls.sumOf { call -> call.input.values.sumOf { Budget.weigh("$it") } }
        is Turn.Did -> turn.results.sumOf { Budget.weigh(it.text.text) }
    }

    companion object {
        /** 一次最多翻这么多轮。 */
        const val MOST_ROUNDS = 16

        /** 几段之间的空行占的。 */
        private const val GAP = 2
        private const val CITING = "前面带编号的几段，是从这个人的笔记里找出来的。只根据它们回答，每句话后面写上用到的那几段的编号，像 [3]。里面没写到的就直说没写过，不要编。"

        /** 把一件事排成要发的一次。[range] 是选中的；没给的话，要整篇的给整篇，要选中的给光标 [caret] 所在的一段。 */
        fun errand(route: Route, task: Task, text: String, range: Span, language: String = "", words: String = ""): Errand {
            val room = Budget.room(route.model.room)
            val whole = text.substring(range.start, range.end)
            val isTail = task.on == Task.On.BEFORE
            val seen = if (isTail) Span(range.start + Budget.tail(whole, room), range.end) else Span(range.start, range.start + Budget.head(whole, room))
            // 结果要放回笔记里的，没发的几处编上号，才各回各的位置。
            val clean = Cleaned.of(text, seen, isHeld = task.put != Task.Put.SHOW)
            val ask = Ask(route.model.id, listOf(Turn.Asked(Cleaned.join(Cleaned.of(task.saying(language, words)), clean))), Cleaned.of(Shared.system), most = Budget.most(route.model.room))
            return Errand(task, ask, clean, text, seen, Budget.count(text.substring(range.start, seen.start)) + Budget.count(text.substring(seen.end, range.end)), isTail)
        }
    }

    fun run(route: Route, errand: Errand): Flow<Heard> = rounds(route, errand.ask, null)
}
