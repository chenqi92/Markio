package com.welape.markio.ai

import com.welape.markio.library.DocID
import com.welape.markio.library.PlaceID
import com.welape.markio.library.Proposal
import com.welape.markio.text.Span
import java.time.Instant
import java.util.UUID

/** 问的时候带着什么。`name` 是标签上写的字。 */
sealed interface About {
    val name: String

    /** 问话上面写着的：带了什么去问。 */
    val label: String get() = when (this) { is Part -> "“$name”里选中的"; is Tag -> "#$name"; else -> name }

    data class Doc(val id: DocID, override val name: String) : About

    /** 选中的几个字。`whole` 是选的那一刻的整篇：后来又打了字，位置和认密钥都还照它。`sent` 是问过以后留下的，只有洗过的那几个字，没有整篇。 */
    data class Part(val id: DocID, override val name: String, val range: Span, val whole: String? = null, val sent: String? = null) : About
    data class Folder(val place: PlaceID, val path: String, override val name: String) : About
    data class Tag(override val name: String) : About
    data object All : About { override val name = "整个库" }

    /** 要先从里面找几段出来的，不是整篇放进去的。 */
    val isSearched get() = this is Folder || this is Tag || this === All
}

data class Question(
    val text: String,
    /** 带着的那几样叫什么。 */
    val about: List<String> = emptyList(),
    /** 真正发出去的样子，已经洗过。空的是没有发。 */
    val sent: String = "",
    /** 前面多少个字是附带的正文，后面才是问的话。 */
    val given: Int = 0,
    /** 有几处没发，后面多少字没给它看，前面几句没带上。 */
    val hidden: Int = 0,
    val unseen: Int = 0,
    val dropped: Int = 0,
    val date: Instant = Instant.now(),
    /** 当时带着的，重来、接着说都照它，不看现在开着哪一篇。空的是没有记下来，和什么都没带是两回事。 */
    val from: List<About>? = emptyList(),
    /** 正文没有再给一遍，是在哪一问里给过的。 */
    val leans: Instant? = null,
    /** 前面有几次附着的正文没带上。 */
    val bare: Int = 0,
    /** 接着上一问说的。 */
    val isMore: Boolean = false,
)

/** 回答里 `[3]` 指的是哪一段。`opening` 是那一段开头的几十个字，跳过去之前拿它核对。 */
data class Cite(val number: Int, val doc: DocID, val name: String, val section: String, val range: Span, val opening: String = "")

/** 提出来的一处改动，人怎么说的。 */
data class Proposed(val change: Proposal, val state: State = State.WAITING, /** 没改成是为什么。 */ val why: String = "") {
    /** [WRITING] 是正往笔记里写。应用没了、读回来还是它的，说不准写进去没有，不能再点。 */
    enum class State { WAITING, WRITING, DONE, REFUSED, FAILED }
}

data class Answer(
    val text: String = "",
    val thinking: String = "",
    /** 想了几秒。 */
    val seconds: Int = 0,
    val from: Source = Source("", ""),
    /** 空的是还在说。 */
    val how: How? = null,
    val failure: Failure? = null,
    val read: Int = 0,
    val wrote: Int = 0,
    /** 做到了哪一步，照先后。 */
    val steps: List<String> = emptyList(),
    /** 翻出来的笔记里有几处没发。 */
    val hidden: Int = 0,
    val cites: List<Cite> = emptyList(),
    val proposals: List<Proposed> = emptyList(),
    /** 接着往下问的时候，要带回去的几句。 */
    val turns: List<Turn> = emptyList(),
)

data class Exchange(val question: Question, val answer: Answer) {
    /** 一个字都没说，也没有做完的一轮，那就没有能接着的，只能重来。 */
    val canGoOn: Boolean get() = answer.how == How.LONG && (answer.text.isNotBlank() || isTooled)

    /** 自己翻过笔记，接着说也要能翻。 */
    val isTooled: Boolean get() = answer.turns.any { it is Turn.Did }

    /** 用工具的那几轮去掉，只剩问的和答的。 */
    internal val plain: Exchange get() = if (answer.turns.hasTools) copy(answer = answer.copy(turns = listOf(Turn.Said(answer.from, answer.text)))) else this

    /** 有改动已经写进笔记了，这一条不能拿掉，不然就没有地方看了。说不准写没写的也算。 */
    val isWritten: Boolean get() = answer.proposals.any { it.state == Proposed.State.DONE || it.state == Proposed.State.WRITING }
}

/** 一次对话。只在这台设备上，不同步。 */
data class Chat(val id: UUID = UUID.randomUUID(), val name: String = "", val made: Instant = Instant.now(), val changed: Instant = made, val items: List<Exchange> = emptyList()) {
    val read get() = items.sumOf { it.answer.read }
    val wrote get() = items.sumOf { it.answer.wrote }

    /** 没起过名字的，拿第一句当名字。 */
    val title: String get() = name.ifEmpty { items.firstOrNull()?.question?.text?.lineSequence()?.firstOrNull { it.isNotBlank() }?.trim()?.let { if (it.length > 30) it.take(29) + "…" else it } ?: "新的对话" }

    /** 存成一篇笔记的样子。 */
    fun written(): String = "# $title\n" + items.joinToString("") { (question, answer) ->
        "\n## ${question.text.trim().replace(Regex("\\s*\\n\\s*"), " ")}\n\n" + Citations.links(answer.text.trim(), answer.cites).ifEmpty { "（没有回答）" } + "\n"
    }
}

/** 正在说的一条回答：一件件听着，随时能要一份现在的样子。 */
class Speaking(private val from: Source, private val cites: List<Cite> = emptyList(), private val now: () -> Long = System::nanoTime) {
    val text = StringBuilder()
    val thinking = StringBuilder()
    private val turns = ArrayList<Turn>()
    private val steps = ArrayList<String>()
    private val proposals = ArrayList<Proposed>()
    private var began = 0L
    private var thought = 0L

    /** 这一轮说的从第几个字开始，半路停了要照它补一句。 */
    private var start = 0
    private var how: How? = null
    private var failure: Failure? = null
    private var read = 0
    private var wrote = 0
    private var hidden = 0
    val seconds: Int get() = ((if (thought > 0) thought else if (began > 0) now() - began else 0) / 1_000_000_000).toInt()
    val isOver get() = how != null

    /** 比上次看的时候多做了一步，或者多提了一处。 */
    fun isStepped(steps: Int, proposals: Int) = this.steps.size != steps || this.proposals.size != proposals

    fun hear(one: Heard) {
        when (one) {
            is Heard.Thinking -> { if (began == 0L) began = now(); thinking.append(one.text) }
            is Heard.Text -> { if (began > 0 && thought == 0L) thought = maxOf(1, now() - began); text.append(one.text) }
            is Heard.Usage -> { read = one.read; wrote = one.wrote }
            is Heard.Step -> { steps += one.what; hidden += one.hidden }
            is Heard.Proposing -> proposals += Proposed(one.change)
            is Heard.Kept -> { turns += one.turn; start = text.length }
            is Heard.Using -> Unit
            is Heard.End -> { if (one.said.text.isNotBlank()) turns += one.said; how = one.how; failure = one.failure }
        }
    }

    /** 人按了停，或者没等到说完。已经出来的字留着。 */
    fun stop(how: How = How.DONE) {
        if (this.how != null) return
        text.substring(start).trim().let { if (it.isNotEmpty()) turns += Turn.Said(from, it) }
        this.how = how
    }

    fun answer() = Answer(text.toString(), thinking.toString(), seconds, from, how, failure, read, wrote, steps.toList(), hidden, cites, proposals.toList(), turns.toList())
}
