package com.welape.markio.ai

import com.welape.markio.library.Answered
import com.welape.markio.library.Answers
import com.welape.markio.library.Digest
import com.welape.markio.library.DocID
import com.welape.markio.library.Library
import com.welape.markio.library.Scope
import com.welape.markio.library.Trouble
import com.welape.markio.library.holds
import com.welape.markio.text.Ranker
import com.welape.markio.text.Span
import java.io.File
import java.nio.ByteBuffer
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeoutOrNull

/** 换算意思的是哪一家的哪个模型。`address` 是答应把整个库发过去的那个地址，换了就要重新答应。`isPaused` 是人按了停，重开以后也不自己接着发。 */
data class Near(val provider: String, val address: String, val model: Model, val isPaused: Boolean = false)

/**
 * 字面不一样、意思相近的也找得到：每一段请对面换算成一串数，存在本机，问的时候比谁最像。
 *
 * 打开就是答应把整个库发给那一家，所以默认关着，打开前要问。改了哪段重算哪段，随时能停、能清。
 */
class Nearness internal constructor(home: File, private val assistant: Assistant) {
    sealed interface State {
        data object Off : State

        /** 算了几篇，一共几篇。 */
        data class Working(val done: Int, val total: Int) : State

        /** `left` 是它不收、还没算成的几篇。 */
        data class Done(val count: Int, val left: Int = 0) : State

        /** `isPassing` 是断网、太忙这些，过一会儿自己会好的。 */
        data class Failed(val why: String, val isPassing: Boolean = false) : State
    }

    private val store = Vectors(File(home, "vectors.db"))
    private val turn = Mutex()
    private val now = MutableStateFlow<State>(State.Off)
    val state: StateFlow<State> = now.asStateFlow()

    /** 刚问过的那一句，接着问同一句不用再发。 */
    @Volatile private var last: Triple<String, String, FloatArray>? = null

    /** 把变过的几段换算好。没开的什么也不做。取消就停在那里，算好的都留着。没做成的抛出来，[state] 里也写着。 */
    suspend fun build(library: Library): Unit = turn.withLock {
        withContext(Dispatchers.Default) {
            if (assistant.choice.value.near == null) return@withContext
            try {
                fill(library, assistant.nearRoute())
            } catch (stop: CancellationException) {
                throw stop
            } catch (error: Exception) {
                val trouble = error as? Trouble ?: Trouble(Trouble.Code.Other, "没算成：${error.message}", error)
                now.value = State.Failed(trouble.message, trouble.isAway)
                throw trouble
            }
        }
    }

    private suspend fun fill(library: Library, route: Route) {
        store.belong(owner(route))
        val wanted = library.editions()
        val known = store.states()
        store.forget(known.keys - wanted.keys)
        val todo = wanted.filter { (doc, state) -> known[doc] != state }.toList()
        // 单独一段也不收的先记着，后面还有算得成的，才说得准是这一段不行。接连都不收，多半是账户的事，不能当成都算过了。
        val refused = ArrayList<Long>()
        val waiting = ArrayList<Triple<DocID, String, List<Long>>>()
        fun settle() = waiting.removeAll { (doc, state, marks) -> marks.none(refused::contains).also { if (it) store.settle(doc, state, marks) } }
        fun skip() { store.put(refused.map { it to FloatArray(0) }); refused.clear() }
        var hasMade = false
        var done = wanted.size - todo.size
        now.value = State.Working(done, wanted.size)
        var most = MOST_PARTS
        for (some in todo.chunked(DOCS)) {
            currentCoroutineContext().ensureActive()
            val pieces = library.passages(some.map { it.first })
            val marks = pieces.map { mark(it) to it }
            val missing = store.missing(marks.map { it.first })
            var left = marks.filter { it.first in missing }.distinctBy { it.first }.map { (mark, piece) -> mark to words(piece) }
            while (left.isNotEmpty()) {
                currentCoroutineContext().ensureActive()
                var size = 0
                val batch = left.take(most).takeWhile { (_, words) -> (size == 0 || size + Budget.weigh(words.text) <= MOST_BATCH).also { size += Budget.weigh(words.text) } }
                try {
                    store.put(batch.map { it.first }.zip(assistant.sender.vectors(route, batch.map { it.second })))
                    skip()
                    hasMade = true
                } catch (no: Sender.TooMany) {
                    // 各家一次收几段不一样，嫌多就少给一点。
                    if (batch.size > 1) { most = batch.size / 2; continue }
                    refused += batch[0].first
                    if (store.isBlank) throw Trouble(Trouble.Code.BadServer, "它不会算这个，换一个模型。${no.message}")
                    if (refused.size == MOST_REFUSED) throw Trouble(Trouble.Code.Other, no.message.orEmpty())
                }
                left = left.drop(batch.size)
            }
            // 几段都回来了，这一篇才算做完。
            val own = marks.groupBy({ it.second.card.id }, { it.first })
            some.mapTo(waiting) { (doc, state) -> Triple(doc, state, own[doc].orEmpty()) }
            settle()
            done += some.size
            now.value = State.Working(done, wanted.size)
        }
        // 后面再没有别的了：这一趟算成过，就是剩下这几段不行。一段都没成的说不准，留着跟下一趟一起看。
        if (hasMade && refused.isNotEmpty()) { skip(); settle() }
        store.sweep(waiting.flatMap { it.third })
        now.value = State.Done(wanted.size - waiting.size, waiting.size)
    }

    /** 关掉了：算好的都不要，文件也删掉。先把正在算的停下来再叫它。 */
    internal suspend fun clear() = withContext(NonCancellable) {
        turn.withLock {
            withContext(Dispatchers.IO) { store.clear() }
            last = null
            now.value = State.Off
        }
    }

    /** 照字面找到的和意思相近的合着排。没开、连不上、太慢、存着的坏了，就只照字面的来。 */
    suspend fun answers(library: Library, question: String, scope: Scope = Scope.All, most: Int = 12): Answers = withContext(Dispatchers.Default) {
        val plain = library.answers(question, scope, most)
        val docs = if (scope == Scope.All) null else if (assistant.choice.value.near == null) return@withContext plain else library.docs().filter(scope::holds).mapTo(HashSet()) { it.id }
        val near = try { alike(library, question, docs) } catch (stop: CancellationException) { throw stop } catch (_: Exception) { emptyList() }
        if (near.isEmpty()) return@withContext plain
        val merged = merge(plain.found, near).take(most)
        Answers(merged, if (plain.match == Ranker.Match.NOTHING && merged.isNotEmpty()) Ranker.Match.MAYBE else plain.match)
    }

    /** 和这句话像的几段，最像的在前。 */
    private suspend fun alike(library: Library, question: String, docs: Set<DocID>?): List<Answered> {
        val asked = question.trim()
        if (asked.isEmpty() || assistant.choice.value.near == null) return emptyList()
        val like = withTimeoutOrNull(PATIENCE) {
            val route = assistant.nearRoute()
            val key = owner(route)
            val vector = last?.takeIf { it.first == asked && it.second == key }?.third ?: assistant.sender.vectors(route, listOf(Cleaned.of(asked, Span(0, Budget.head(asked, MOST_SIZE)))), isPatient = false).first().also { last = Triple(asked, key, it) }
            store.near(key, vector, MOST_NEAR, docs)
        }.orEmpty()
        if (like.isEmpty()) return emptyList()
        return library.passages(store.holding(like.keys).filter { docs == null || it in docs }).mapNotNull { one -> like[mark(one)]?.let { it to one } }.sortedByDescending { it.first }.map { it.second }
    }

    private companion object {
        /** 一次看几篇，一次发几段、一共多少，一段最多给它看多少。长的后面多半是同一件事。 */
        const val DOCS = 20
        const val MOST_PARTS = 32
        const val MOST_BATCH = 12_000
        const val MOST_SIZE = 1_500
        const val MOST_NEAR = 60
        const val MOST_REFUSED = 3

        /** 问的时候最多等它这么久。 */
        const val PATIENCE = 6_000L

        /** 算这些数的是谁，段落是照什么样子发的。 */
        fun owner(route: Route) = "2 ${route.provider.id} ${route.base} ${route.model.id}"

        /** 发出去的一段：题目、小节、正文。用的是照整篇洗过的那一份。 */
        fun plain(piece: Answered): String = piece.card.name + (if (piece.sentSection.isEmpty()) "" else " › ${piece.sentSection}") + "\n" + piece.sent.removePrefix(piece.sentSection.ifEmpty { piece.card.name } + "\n")
        fun words(piece: Answered): Cleaned = plain(piece).let { Cleaned.of(it, Span(0, Budget.head(it, MOST_SIZE))) }

        /** 照内容认这一段。 */
        fun mark(piece: Answered): Long = ByteBuffer.wrap(Digest.sha256(plain(piece).toByteArray())).getLong()

        /** 两份名次合成一份。两边的分数没法直接比，只看各排第几：都靠前的最前，只在一边靠前的也上得来。 */
        fun merge(plain: List<Answered>, near: List<Answered>): List<Answered> {
            val all = LinkedHashMap<Triple<DocID, String, String>, Answered>()
            for (list in listOf(plain, near)) list.forEachIndexed { at, one ->
                val key = Triple(one.card.id, one.section, one.text)
                val share = 1.0 / (CALM + at + 1)
                all[key] = all[key]?.let { it.copy(score = it.score + share) } ?: one.copy(score = share)
            }
            return all.values.sortedWith(compareByDescending<Answered> { it.score }.thenBy { it.card.path }.thenBy { it.range.start })
        }

        const val CALM = 60
    }
}
