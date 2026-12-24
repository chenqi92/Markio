package com.welape.markio.aide

import androidx.compose.runtime.Stable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import com.welape.markio.ai.About
import com.welape.markio.ai.Aim
import com.welape.markio.ai.Answer
import com.welape.markio.ai.Assistant
import com.welape.markio.ai.Carried
import com.welape.markio.ai.Chat
import com.welape.markio.ai.Choice
import com.welape.markio.ai.Citations
import com.welape.markio.ai.Cite
import com.welape.markio.ai.Exchange
import com.welape.markio.ai.How
import com.welape.markio.ai.Proposed
import com.welape.markio.ai.Provider
import com.welape.markio.ai.Question
import com.welape.markio.ai.Route
import com.welape.markio.ai.Shared
import com.welape.markio.ai.Talk
import com.welape.markio.ai.Task
import com.welape.markio.editor.Editor
import com.welape.markio.editor.Goal
import com.welape.markio.library.DocID
import com.welape.markio.library.LocalNetwork
import com.welape.markio.library.ReplaceReport
import com.welape.markio.library.Trouble
import com.welape.markio.model.AppModel
import com.welape.markio.model.AppModel.Spot
import com.welape.markio.model.Done
import com.welape.markio.model.NOWHERE
import com.welape.markio.model.editor
import com.welape.markio.model.isPicture
import com.welape.markio.text.Span
import com.welape.markio.text.TextChange
import java.time.Instant
import java.util.UUID
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext

/** 问和改在界面上的样子：面板开没开，说到哪里了，带着什么去问。跟着应用活着，转屏、折叠都不断。只在主线程上用。 */
@Stable
class Aide(private val model: AppModel, val assistant: Assistant, private val scope: CoroutineScope) {
    private val talk = Talk(assistant, model.library)
    var choice by mutableStateOf(Choice()); private set

    /** 意思相近的也找得到。 */
    val near = Nearby(this, assistant, model.library, scope)

    /** 填好了，能问了。没填好之前，除了设置和面板，哪里都看不到它。 */
    val isReady get() = assistant.isReady(choice)
    val provider get() = Shared.provider(choice.provider)
    val modelName get() = if (isReady) choice.models[provider?.id]?.name else null

    /** 面板开着没有；挑模型、看以前的对话、添要带着的，各开着没有。 */
    var isOpen by mutableStateOf(false); private set
    var isChoosing by mutableStateOf(false)
    var isListing by mutableStateOf(false)
    var isAdding by mutableStateOf(false)
    var chat by mutableStateOf(Chat()); private set

    /** 说完了的几句，切好了直接拿去排。 */
    var rows by mutableStateOf(emptyList<Laid>()); private set

    /** 正在说的一条，和是在答哪一句。 */
    var live by mutableStateOf<Live?>(null); private set
    var asking by mutableStateOf<Question?>(null); private set

    /** 从点了发到停下来。要点头、在找笔记的时候也算。 */
    var isBusy by mutableStateOf(false); private set
    private var job: Job? = null

    /** 重来的时候要换掉的那一条。新的有字了才换，没有就还是它。 */
    private var fading by mutableStateOf<Exchange?>(null)

    /** 摆出来的几条。正重来着的，新的一出字，旧的就让开。 */
    val shown get() = if (fading != null && live?.parts.isNullOrEmpty().not()) rows.dropLast(1) else rows

    /** 刚才那一句怎么样了，念给看不见屏幕的人听。 */
    var told by mutableStateOf(""); private set

    /** 是人按的停，不是说完了，也不是换了别的对话。 */
    private var isHalted = false

    /** 正填着的一句。 */
    var words by mutableStateOf("")

    /** 让它自己翻笔记，也能提出来要改哪里。 */
    var isRoaming by mutableStateOf(false)
    private var own by mutableStateOf<List<About>?>(null)

    /** 头一次往一个地址发，等人点头。 */
    class Consent(val host: String, internal val answer: CompletableDeferred<Boolean>) { fun say(isYes: Boolean) { answer.complete(isYes) } }
    var consent by mutableStateOf<Consent?>(null); private set

    /** 去连家里的机器之前问系统，和带人去系统设置。界面在的时候由它来接。 */
    var reach: suspend (String) -> Boolean = { true }
    var openSettings: () -> Unit = {}

    init { scope.launch { assistant.choice.collect { choice = it } } }

    suspend fun begin() {
        assistant.begin()
        choice = assistant.choice.value
        near.begin()
        if (isLost) model.said = "选中的那几个字没有带上"
        isLost = false
    }
    internal suspend fun <T> attempt(work: suspend () -> T): T? = model.attempt(work)
    internal fun say(trouble: String) { model.trouble = trouble }

    // region 面板

    fun put(isOpen: Boolean) {
        this.isOpen = isOpen
        // 右边只有一栏，和大纲换着用。
        if (isOpen && model.isDesk) model.editor?.showsSide = false
    }

    /** 按了几次快捷键，面板开了就把键盘放到要问的那一格。 */
    var calls by mutableIntStateOf(0); private set

    /** 快捷键：没开就开，开着就收，键盘回到正文。 */
    fun toggle() {
        put(!isOpen)
        if (isOpen) calls++ else model.editor?.grab()
    }

    /** 换一家说话。整个库的字不再往原来那一家发，算到一半的也停下。 */
    suspend fun choose(provider: Provider) {
        assistant.choose(provider)
        near.recheck()
    }

    /** 不用模型了。正说着的停下，后台往外发的也停下。 */
    suspend fun rest() {
        assistant.rest()
        job?.cancel()
        near.recheck()
    }

    /** 存密钥，空的是去掉。去掉了，靠它在后台算的也停下。 */
    suspend fun setKey(provider: Provider, key: String?) {
        assistant.setKey(provider, key)
        near.recheck()
    }

    /** 换了地址。答应过的是原来那一处，新的一处不接着发。 */
    suspend fun move(provider: Provider, base: String): String = assistant.setBase(provider, base).also { near.recheck() }

    /** 正看着的那一篇，选中了字就是选中的那几个字。 */
    private val here: About? get() {
        val card = model.doc?.let(model::find)?.takeIf { !it.isPicture } ?: return null
        val editor = model.editor
        return if (editor != null && editor.caret.picked > 0) About.Part(card.id, card.name, editor.selection) else About.Doc(card.id, card.name)
    }

    /** 带着什么。没动过就是正看着的那一篇。 */
    val about: List<About> get() = own ?: listOfNotNull(here)
    fun carry(one: About) { own = if (one === About.All) listOf(one) else (about.filter { it != one && it !== About.All } + one).map(::held) }
    fun drop(one: About) { own = (about - one).map(::held) }

    /** 选中的几个字，连那一刻的整篇一起记下来。后来又打了字，位置和认密钥都还照它。问过以后留下的已经洗好了，不用。 */
    private fun held(one: About): About = if (one is About.Part && one.whole == null && one.sent == null) one.copy(whole = now(one.id)) else one
    private fun now(id: DocID): String? = (model.keeping.find(id) as? Editor)?.draft?.text

    /** 开着的几篇都带上。 */
    fun carryTabs() = tabs.forEach(::carry)
    val tabs get() = model.tabs.list.mapNotNull { model.find(it.id) }.filter { !it.isPicture }.map { About.Doc(it.id, it.name) }

    /** 跳去看出处之前在哪一篇，是不是从面板走的。只有一整页的才用。 */
    private var trail: Triple<DocID?, DocID, Boolean>? = null

    /** 从面板、卡片跳过去看的，返回就回来。没开着面板的，不把它弹出来。 */
    fun comeBack(): Boolean {
        val (from, to, isPanel) = trail ?: return false
        trail = null
        if (model.isDesk || model.doc != to) return false
        if (from == null) model.doc = null else if (from != to) model.show(from)
        put(isPanel)
        return true
    }

    // endregion

    // region 发之前

    /** 该问的都问过才给：没选好的先去选，头一次去的地址要点头，家里的机器要系统点头。空的就是不发。 */
    suspend fun permitted(): Route? {
        val route = assistant.route() ?: return null.also { isChoosing = true }
        if (!assistant.isAllowed(route)) {
            val asked = Consent(route.host, CompletableDeferred())
            consent?.say(false)
            consent = asked
            val isYes = try { asked.answer.await() } finally { if (consent === asked) consent = null }
            if (!isYes) return null
            assistant.allow(route)
        }
        return route.takeIf { isReachable(it.base) }
    }

    /** 家里的机器，系统让不让连。不让的说清楚，带人去改。 */
    suspend fun isReachable(base: String): Boolean = reach(base).also { if (!it) model.complain(LocalNetwork.BARRED, AppModel.Remedy("去设置") { openSettings() }) }

    // endregion

    // region 问

    /** 要问的一次。`isMore` 是接着上一问说；`again` 是再问一遍的那一条，照它那时候发的原样；`instead` 是答上来了要换掉的那一条。 */
    private class Wish(val words: String, val shown: String, val about: List<About>?, val isRoaming: Boolean, val isMore: Boolean = false, val again: Exchange? = null, val instead: Exchange? = null)

    /** 问一句。`shown` 是界面上写的，和真的问的可以不一样。 */
    fun ask(words: String = this.words, shown: String = words, about: List<About> = this.about) = go(Wish(words.trim(), shown.trim(), about, isRoaming))

    private fun go(wish: Wish) {
        if (wish.words.isEmpty() || isBusy) return
        isBusy = true
        isHalted = false
        told = ""
        // 等人点头的时候还能接着打字，带着的几个字照点“发”的这一刻。
        val held = wish.about?.map(::held)
        job = scope.launch {
            try {
                model.attempt { speak(wish, held) }
            } finally {
                if (isHalted) told = "停下了"
                isBusy = false
                live = null
                asking = null
                fading = null
            }
        }
    }

    /** 整篇要做的事，当成一句话来问。 */
    fun ask(task: Task) { model.doc?.let(model::find)?.let { go(Wish(task.saying(), task.name, listOf(About.Doc(it.id, it.name)), isRoaming)) } }

    /** 太长断了的，接着说。带着的还是那几样：正文还在前面的不再给，翻过笔记的还在原来的范围里接着翻。不知道原来是什么范围的，不许再翻。 */
    fun goOn() { rows.lastOrNull()?.exchange?.let { go(Wish("接着说", "接着说", it.question.from, it.question.from != null && (isRoaming || it.isTooled), isMore = true)) } }

    private suspend fun speak(wish: Wish, about: List<About>?) {
        val route = permitted() ?: return
        // 找的、读的是磁盘上的，手上的先存好。等人按存的，照现在写着的给。
        model.keeping.saveAll()
        val now = about.orEmpty().mapNotNull { one -> (one as? About.Doc)?.id }.associateWith(::now)
        val before = chat.without(wish.instead)
        val prepared = wish.again?.let { talk.again(route, before, it, wish.isRoaming) } ?: talk.prepare(route, before, wish.words, about, wish.isRoaming, wish.isMore, now::get)
        // 真要发了才从格子里拿走，前面哪一步没成，话都还在。
        if (wish.again == null && words.trim() == wish.words) words = ""
        val question = prepared.question.copy(text = wish.shown)
        if (prepared.ask == null) return keep(before, Exchange(question, Answer(NOTHING, how = How.DONE)), wish.instead)
        val live = Live(route.source, prepared.cites)
        fading = wish.instead
        asking = question
        this.live = live
        var answer: Answer? = null
        try {
            answer = live.listen(talk.speak(route, prepared)) { part -> if (part.isSaid) model.finish { save(chat.takeIf { it.id == before.id && asking === question }?.with(Exchange(question, part), wish.instead) ?: return@finish, isLast = false) } }
        } finally {
            // 按了停、出了错，已经出来的字都留着。
            withContext(NonCancellable) { keep(before, Exchange(question, answer ?: live.answer()), wish.instead, live, isOver = answer != null) }
        }
    }

    /** 说了话，或者提了要改哪里。光想没说的，和没回答一样。 */
    private val Answer.isSaid get() = text.isNotBlank() || proposals.isNotEmpty()

    /** 日期是一问的记号：改过、重新读过的都还认得。 */
    private infix fun Exchange.isSame(other: Exchange?) = question.date == other?.question?.date
    private fun Chat.without(one: Exchange?) = if (one == null) this else copy(items = items.filterNot { it isSame one })

    /** 重来的时候旧的那条又点了头写进笔记的，两条都留着。 */
    private fun Chat.with(one: Exchange, instead: Exchange?) = without(instead?.takeIf { old -> items.none { it isSame old && it.isWritten } }).without(one).let { it.copy(items = it.items + one, changed = Instant.now()) }

    /** `isOver` 是自己说完的，不是叫停的。 */
    private suspend fun keep(before: Chat, one: Exchange, instead: Exchange?, live: Live? = null, isOver: Boolean = true) {
        val answer = one.answer
        // 翻满了还没说话的，读到的都留着，好接着说。
        val isPartly = one.canGoOn && !answer.isSaid
        // 重来的一个字都没有，还是原来那一条，说一句是为什么。
        if (instead != null && instead.answer.isSaid && !answer.isSaid && !isPartly) {
            if (answer.how != How.DONE) ending(answer)?.let { model.trouble = listOfNotNull(it.first, answer.failure?.more).joinToString("\n") }
            return
        }
        // 只翻了没说话的，换不掉原来那条说过话的，两条都在。
        change(before, live?.parts?.let { withContext(Dispatchers.Default) { Laid(one, it) } }) { it.with(one, instead.takeIf { old -> !isPartly || old?.answer?.isSaid != true }) }
        // 换了别的对话才停下的，不念。
        if (isOver && chat.id == before.id) told = ending(answer)?.first ?: "答完了"
    }

    /** 对话里的改动一件件来：一边在说，一边点了头，两样都留得住。 */
    private val turning = Mutex()

    /** 改一次对话，再存下来。已经换了别的对话的，改存着的那一份。 */
    private suspend fun change(of: Chat, fresh: Laid? = null, write: suspend (Chat) -> Unit = { save(it) }, work: (Chat) -> Chat) = turning.withLock {
        val next = work(if (chat.id == of.id) chat else assistant.chats.read(of.id) ?: of)
        if (chat.id == of.id) turn(next, fresh)
        write(if (chat.id == of.id) chat else next)
    }

    /** 换成这一份。没排过的在后台切好了再摆上来；切的时候又换了别的对话，就不摆了。 */
    private suspend fun turn(next: Chat, fresh: Laid? = null, from: UUID = next.id) {
        val old = rows + listOfNotNull(fresh)
        val new = withContext(Dispatchers.Default) { next.items.map { item -> old.firstOrNull { it.exchange === item } ?: Laid(item) } }
        if (chat.id != from) return
        // 切的时候改过名的，照新的名字。
        chat = if (from == next.id) next.copy(name = chat.name) else next
        rows = new
        if (from == next.id && fresh != null) { live = null; asking = null; fading = null }
    }

    /** 存下来。没存进去的要说，对话只在这里有。说到一半的先不说，说完还要再存一次。 */
    private suspend fun save(next: Chat, isLast: Boolean = true) {
        try {
            assistant.chats.write(next)
        } catch (trouble: Trouble) {
            if (isLast) model.complain("这次对话没存进去：${trouble.message}", AppModel.Remedy("再试") { model.act { model.trouble = null; save(if (chat.id == next.id) chat else next) } })
        }
    }

    /** 停下来。已经出来的字留着。 */
    fun stop() {
        isHalted = true
        job?.cancel()
    }

    /** 切走的时候，说到一半的先存下来。没被系统收走的话，它接着说。 */
    suspend fun pause() {
        val part = Exchange(asking ?: return, live?.answer() ?: return)
        // 重来的还没有字，存着的还是原来那一条。
        if (fading?.answer?.isSaid != true || part.answer.isSaid) save(chat.with(part, fading))
    }

    /** 再问一遍，照那时候发的原样。最后一句的换掉原来的回答；前面的、改动已经写进笔记的，另起一问，原来的都还在。 */
    fun redo(one: Exchange) {
        val isKept = one.isWritten || one.answer.proposals.indices.any { Nth(chat.id, one.question.date, it) in writing } || rows.lastOrNull()?.exchange?.isSame(one) != true
        val instead = one.takeIf { !isKept }
        // 改动已经写进去的，笔记不是那时候的样子了，重新给一遍。
        val again = one.takeIf { !it.isWritten }
        val question = one.question
        val task = Shared.tasks.firstOrNull { it.name == question.text && it.on == Task.On.PAGE }
        // 带的是当时带着的。现在开着哪一篇、标签上摆着什么，都不算。
        go(Wish(task?.saying() ?: question.text, question.text, question.from, isRoaming, question.isMore, again, instead))
    }

    // endregion

    // region 对话

    fun fresh() {
        job?.cancel()
        live = null
        asking = null
        fading = null
        told = ""
        chat = Chat()
        rows = emptyList()
        own = null
        isListing = false
    }

    fun open(id: UUID) = model.act {
        val was = chat.id
        if (id == was) return@act Unit.also { isListing = false }
        // 正说着的先停好、存好，不然它会把自己又摆回来。
        halt()
        assistant.chats.read(id)?.let { turn(it, from = was) }
        own = null
        told = ""
        isListing = false
    }

    private suspend fun halt() { job?.let { it.cancel(); it.join() } }

    fun rename(id: UUID, name: String, done: () -> Unit) = model.act {
        assistant.chats.rename(id, name)
        if (chat.id == id) chat = chat.copy(name = name.trim())
        done()
    }

    fun remove(id: UUID, done: () -> Unit) = model.act {
        if (chat.id == id) {
            // 不停好，它会把自己又存回来。
            halt()
            chat = Chat()
            rows = emptyList()
        }
        assistant.chats.remove(id)
        done()
    }

    fun saveChat(id: UUID) = store {
        val one = (if (chat.id == id) chat else assistant.chats.read(id)) ?: return@store null
        isListing = false
        one.title to one.written()
    }

    // endregion

    // region 一条回答能做的

    /** 放到光标处，选着字的放在它后面，不盖掉。没有开着能写的就放不了。 */
    val canInsert get() = model.editor?.isLocked == false

    /** 刚放好的那一条。手快连着点的第二下，不再放一份。 */
    var placed by mutableStateOf<Answer?>(null); private set

    fun insert(answer: Answer) {
        if (placed === answer) return
        val editor = model.editor ?: return
        // 换行照这一篇的，存盘的时候才不用再补。
        val edit = Aim.insert(plain(answer), editor.draft.text, editor.selection, editor.draft.isPlain).let { it.copy(text = editor.fitted(it.text)) }
        val lead = edit.text.length - edit.text.trimStart('\r', '\n').length
        val end = edit.range.start + edit.text.trimEnd('\r', '\n').length
        editor.change(TextChange(listOf(edit), Span.at(end)))
        if (!model.isDesk) put(false)
        editor.bring(Span(edit.range.start + lead, end))
        placed = answer
        scope.launch {
            delay(PLACED)
            if (placed === answer) placed = null
        }
    }

    /** 抄出去的样子：编号换成指到那一篇的双链。 */
    fun plain(answer: Answer): String = Citations.links(answer.text, answer.cites).trim()

    fun saveAsNote(one: Exchange) = store {
        val text = plain(one.answer)
        (text.lineSequence().firstOrNull { it.startsWith("# ") }?.drop(2)?.trim() ?: one.question.text.lineSequence().first().trim().take(30)) to text + "\n"
    }

    /** 正在存成新的一篇。存好之前再点一下，不能又建一篇。 */
    var isStoring by mutableStateOf(false); private set

    private fun store(make: suspend () -> Pair<String, String>?) {
        if (isStoring) return
        isStoring = true
        model.act {
            try {
                val (name, text) = make() ?: return@act
                val room = model.files.room() ?: return@act Unit.also { model.trouble = NOWHERE }
                val card = model.library.create(room.place, room.path, name, text)
                model.refresh()
                show(card.id, null)
            } finally {
                isStoring = false
            }
        }
    }

    private fun show(doc: DocID, at: Spot?) {
        if (!model.isDesk) { trail = Triple(model.doc, doc, isOpen); put(false) }
        model.show(doc, at)
    }

    /** 点了回答里的链接。`[3]` 跳到那一段亮一下，双链翻到那一篇，站外的交给 `browse`。 */
    fun follow(goal: Goal, answer: Answer?, browse: (String) -> Unit) {
        val number = Citations.number(goal.target)
        when {
            number != null -> answer?.cites?.firstOrNull { it.number == number }?.let(::jump)
            goal.isExternal -> browse(goal.target)
            else -> model.act {
                val card = talk.find(goal.target) ?: return@act Unit.also { model.trouble = "找不到“${goal.target}”" }
                show(card.id, goal.anchor?.let(Spot::Heading))
            }
        }
    }

    /** 跳到出处。先对一遍，后来挪了位置的跟过去；找不到了只翻到那一篇，说一声。 */
    fun jump(cite: Cite) = model.act {
        if (model.find(cite.doc) == null) return@act Unit.also { model.trouble = "这一篇不在了" }
        val text = now(cite.doc) ?: model.library.open(cite.doc, isQuiet = true).text
        val range = withContext(Dispatchers.Default) { Citations.find(cite, text) }
        show(cite.doc, range?.let { Spot.Words(it, isLit = true) })
        if (range == null) model.said = "这一段后来改过了"
    }

    /** 哪次对话、哪一问提的第几处。 */
    private data class Nth(val chat: UUID, val date: Instant, val at: Int)

    /** 正往笔记里写的几处。写完、记下来之前不能再点。 */
    private var writing by mutableStateOf(emptySet<Nth>())
    fun isWriting(at: Exchange, index: Int) = Nth(chat.id, at.question.date, index) in writing

    /** 还能点的几处，照现在的样子算，不照屏幕上那一刻的。 */
    private fun waiting(at: Exchange, some: List<Int>): List<Nth> {
        val now = chat.items.firstOrNull { it isSame at } ?: return emptyList()
        return some.filter { now.answer.proposals.getOrNull(it)?.state == Proposed.State.WAITING }.map { Nth(chat.id, at.question.date, it) } - writing
    }

    /** 提出来的几处，点了头的写进去。写之前核对，写完能一起撤销。 */
    fun accept(at: Exchange, some: List<Int>) {
        val mine = waiting(at, some).ifEmpty { return }
        val of = chat
        writing += mine
        model.act {
            try {
                val changes = mine.map { at.answer.proposals[it.at].change }
                model.keeping.saveAll()
                note(of, at, mine.map { it.at })
                val report = model.library.carryOut(changes)
                // 照单子上的第几处认：同一篇里的几处路径一样，写的时候也许又改过名。
                val miss = report.skipped.associate { mine[it.at!!].at to it.why }
                val made = report.changed.associate { mine[it.at!!].at to it.doc }
                mark(of, at, mine.map { it.at }) { index, one -> miss[index].let { if (it == null) one.copy(state = Proposed.State.DONE) else one.copy(state = Proposed.State.FAILED, why = it) } }
                model.done = Done(report, after = { next, isBack -> turned(of, at, made, report, next, isBack) })
            } finally {
                writing -= mine.toSet()
            }
            model.refresh()
        }
    }

    /** 写之前先记下正在写，写到一半没了的，重开以后不会再写一遍。记不下来就不写。 */
    private suspend fun note(of: Chat, at: Exchange, some: List<Int>) = try {
        mark(of, at, some, assistant.chats::write) { _, one -> one.copy(state = Proposed.State.WRITING) }
    } catch (trouble: Trouble) {
        mark(of, at, some, {}) { _, one -> one.copy(state = Proposed.State.WAITING) }
        throw Trouble(trouble.code, "这次对话存不下来，先没有写：${trouble.message}", trouble)
    }

    /** 撤销、重做过以后，哪几处真的变了。`made` 是写成了的第几处，写进了哪一篇。一篇里的几处要都撤成了才算，没撤成的还是写好了的。 */
    private suspend fun turned(of: Chat, at: Exchange, made: Map<Int, DocID>, first: ReplaceReport, next: ReplaceReport, isBack: Boolean) {
        fun docs(report: ReplaceReport) = report.changed.groupingBy { it.doc }.eachCount()
        val (then, now) = docs(first) to docs(next)
        val moved = made.filter { (_, doc) -> now[doc] == then[doc] }.keys.toList()
        mark(of, at, moved) { _, one -> one.copy(state = if (isBack) Proposed.State.WAITING else Proposed.State.DONE) }
    }

    fun refuse(at: Exchange, index: Int) {
        val mine = waiting(at, listOf(index)).ifEmpty { return }
        val of = chat
        writing += mine
        model.act { try { mark(of, at, listOf(index)) { _, one -> one.copy(state = Proposed.State.REFUSED) } } finally { writing -= mine.toSet() } }
    }

    private suspend fun mark(of: Chat, at: Exchange, some: List<Int>, write: suspend (Chat) -> Unit = { save(it) }, work: (Int, Proposed) -> Proposed) {
        if (some.isEmpty()) return
        change(of, write = write) { now ->
            now.copy(items = now.items.map { item -> if (item isSame at) item.copy(answer = item.answer.copy(proposals = item.answer.proposals.mapIndexed { index, one -> if (index in some) work(index, one) else one })) else item })
        }
    }

    // endregion

    // region 选中的字

    /** 要对一段字做点什么，还没挑是哪一件。 */
    class Picking(val editor: Editor, val select: Span)
    var picking by mutableStateOf<Picking?>(null)

    /** 对这一段做一件事，写好了等人说换不换。 */
    fun start(task: Task, editor: Editor, select: Span = editor.selection) {
        picking = null
        editor.doing?.drop()
        editor.doing = Doing(this, editor, task, select, talk, scope)
        if (!model.isDesk) put(false)
    }

    /** 能对这一篇做的几件。锁着的只列看的。 */
    fun tasks(editor: Editor) = Shared.tasks.filter { !editor.isLocked || it.put != Task.Put.REPLACE }

    /** 选中了字，系统的菜单里添的几项。 */
    fun offers(editor: Editor, select: Span): List<Triple<Int, String, Boolean>> {
        val isOn = isReady && !select.isEmpty
        return listOf(Triple(POLISH, "改写", isOn && !editor.isLocked), Triple(TRANSLATE, "翻译", isOn), Triple(MORE, "更多改法…", isOn))
    }

    /** 点了菜单里的一项，是这里管的就返回真。 */
    fun pick(id: Int, editor: Editor, select: Span): Boolean {
        when (id) {
            POLISH -> start(Shared.task("polish")!!, editor, select)
            TRANSLATE -> start(Shared.task("translate")!!, editor, select)
            MORE -> picking = Picking(editor, select)
            else -> return false
        }
        return true
    }

    // endregion

    /** 被系统收走以前开着的样子。选中的几个字只记有过：没洗过的不能交给系统存。 */
    fun kept(): List<String> {
        val carried = own ?: about.takeIf { all -> isOpen && all.any { it is About.Part } }
        return listOf("$isOpen", "${chat.id}", words, "$isRoaming", carried?.let { all -> Carried.write(all.filter { it !is About.Part }) }.orEmpty(), "${carried?.any { it is About.Part } == true}")
    }

    /** 选中的几个字没带回来，等人看得见了说一声。 */
    private var isLost = false

    fun restore(kept: List<String>) {
        // 应用还活着的，它自己都记得。
        if (model.isLoaded || chat.items.isNotEmpty() || isOpen || isBusy) return
        val (isOpen, id, words, isRoaming) = kept
        // 上一版没有记带着什么，说不准点掉过没有，就什么都不带。
        val carried = kept.getOrNull(4)
        this.isOpen = isOpen.toBoolean()
        this.words = words
        this.isRoaming = isRoaming.toBoolean()
        // 点掉过的、带着的都照旧。读不懂的当成什么都没带，不能退回整篇。
        own = if (carried == null) emptyList() else if (carried.isEmpty()) null else Carried.read(carried).orEmpty()
        isLost = kept.getOrNull(5).toBoolean()
        scope.launch { model.attempt { assistant.chats.read(UUID.fromString(id)) }?.let { if (chat.items.isEmpty() && !isBusy) turn(it, from = chat.id) } }
    }

    private companion object {
        const val NOTHING = "笔记里没有写过这个。"

        /** “放好了”写多久，这么久以后再点才算又要放一份。 */
        const val PLACED = 1_500L
        const val POLISH = 0x6d6b11
        const val TRANSLATE = 0x6d6b12
        const val MORE = 0x6d6b13
    }
}
