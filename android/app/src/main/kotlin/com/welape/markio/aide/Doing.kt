package com.welape.markio.aide

import androidx.compose.runtime.Stable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import com.welape.markio.ai.Aim
import com.welape.markio.ai.Answer
import com.welape.markio.ai.Cleaned
import com.welape.markio.ai.Errand
import com.welape.markio.ai.How
import com.welape.markio.ai.Shared
import com.welape.markio.ai.Source
import com.welape.markio.ai.Slices
import com.welape.markio.ai.Talk
import com.welape.markio.ai.Task
import com.welape.markio.ai.Tidy
import com.welape.markio.code.Moves
import com.welape.markio.editor.Editor
import com.welape.markio.text.Compare
import com.welape.markio.text.Span
import com.welape.markio.text.TextChange
import com.welape.markio.text.TextEdit
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

/** 对一段字做的一件事：正在写，写好了，等人说换不换。等的时候照样能打字，不碰输入法手里的。 */
@Stable
class Doing(private val aide: Aide, val editor: Editor, val task: Task, private var select: Span, private val talk: Talk, private val scope: CoroutineScope) {
    var live by mutableStateOf<Live?>(null); private set

    /** 写好了的。`words` 收拾过，`fitted` 是没发的几处也放回去了、真要写进去的。 */
    class Made(val answer: Answer, val words: String, val fitted: String?, val parts: List<String>, /** 只有换掉的才有。 */ val rows: List<List<Compare.Piece>>)
    var made by mutableStateOf<Made?>(null); private set

    /** 有几处没发，多少字没给它看，没看的是不是前面的。 */
    var errand by mutableStateOf<Errand?>(null); private set

    /** 为什么放不进去，只能拷贝。空的就是能放。 */
    var why by mutableStateOf<String?>(null); private set

    /** 人写的要求，和翻译成什么。 */
    var words by mutableStateOf("")
    var language by mutableStateOf(aide.choice.language.ifEmpty { Shared.languages[0] }); private set
    val needsWords get() = task.needsWords && live == null && made == null

    /** 能不能放在后面。 */
    val canPut get() = editor.doing === this && !editor.isLocked && why == null && !made?.fitted.isNullOrBlank() && !isNothing && task.put != Task.Put.SHOW

    /** 能不能换掉原来的：全给它看过了才行，不然没看过的那些就没了。 */
    val canReplace get() = canPut && task.put == Task.Put.REPLACE && errand?.unseen == 0

    /** 一件都没有的时候它只说“没有”，那不是要放进去的字。 */
    val isNothing get() = task.id == "tasks" && made?.words?.trim(' ', '\n', '。', '.', '“', '”') == "没有"

    /** 真正给它看了的那一段，后来打了字跟着挪。再来一次的还是它。 */
    private var range: Span? = null

    /** 是哪一段，卡片出来了要让它露着。 */
    val place: Span get() = range ?: select
    private var job: Job? = null

    init { if (!task.needsWords) run() }

    fun run() {
        if (task.needsWords && words.isBlank()) return
        job?.cancel()
        made = null
        why = null
        val live = Live(Source("", ""))
        this.live = live
        // 等人点头的时候还能接着打字，照点的这一刻的整篇和位置。
        val whole = editor.draft.text
        val (from, aim) = select to range
        job = scope.launch {
            var isOver = false
            try {
                aide.attempt {
                    val route = aide.permitted() ?: return@attempt
                    val errand = withContext(Dispatchers.Default) {
                        // 再来一次的，还是原来那一段。
                        val passage = aim ?: Aim.range(task, whole, from)
                        if (passage.isEmpty) null else Talk.errand(route, task, whole, passage, language, words.trim())
                    } ?: return@attempt aide.say("这里还没有字")
                    range = Aim.locate(whole, errand.range, editor.draft.text)
                    this@Doing.errand = errand
                    settle(live.listen(talk.run(route, errand)), errand)
                    isOver = true
                }
            } finally {
                if (this@Doing.live === live) {
                    this@Doing.live = null
                    // 没点头、没连上：没有东西可看，收起来。自己写要求的留着，写的话不丢。
                    if (!isOver && made == null && !task.needsWords) drop()
                }
            }
        }
    }

    private suspend fun settle(said: Answer, errand: Errand, isStopped: Boolean = false) {
        val made = withContext(Dispatchers.Default) {
            val words = if (task.put == Task.Put.SHOW) said.text.trim() else Tidy.of(said.text, errand.old, isAfter = task.put != Task.Put.REPLACE)
            val back = errand.seen.restore(words)
            // 只是另写一段的，没发的那几处本来就可以不在里面；写着记号又对不上的，不能放进笔记。
            Made(said, words, back ?: words.takeIf { task.put != Task.Put.REPLACE && !Cleaned.isSigned(it) }, Slices(words).all, if (task.put == Task.Put.REPLACE && words.isNotEmpty()) Marked.rows(errand.seen.text, words) else emptyList())
        }
        why = when {
            task.put == Task.Put.SHOW || said.text.isBlank() -> null
            isStopped || said.how != How.DONE -> "没写完，只能拷贝"
            made.fitted == null -> "没发的那几处放不回去，只能拷贝"
            else -> null
        }
        this.made = made
    }

    fun translate(to: String) {
        if (to == language) return
        language = to
        scope.launch { aide.attempt { aide.assistant.setLanguage(to) } }
        run()
    }

    /** 停下来，已经出来的留着看。一个字都没有的就收起来。 */
    fun halt() {
        val now = live ?: return
        val errand = errand
        live = null
        job?.cancel()
        val said = now.answer().copy(how = How.DONE)
        if (errand == null || said.text.isBlank()) return if (task.needsWords) Unit else drop()
        job = scope.launch { settle(said, errand, isStopped = true) }
    }

    /** 不要了。 */
    fun drop() {
        live = null
        job?.cancel()
        if (editor.doing === this) editor.doing = null
    }

    /** 等的时候又打了字，那一段跟着挪。 */
    internal fun moved(moves: Moves) {
        select = moves.span(select)
        range = range?.let(moves::span)
    }

    /** 换掉原来那一段，一步撤销。原文已经不是那样了就不换。 */
    fun replace() { if (canReplace) put { place, new -> TextEdit(place, new) } }

    /** 放在后面，原来的不动。 */
    fun after() = put { place, new -> Aim.after(task, new, editor.draft.text, place, editor.draft.isPlain) }

    private fun put(make: (Span, String) -> TextEdit) {
        // 放好了就收起来了，连着点的第二下什么都不做。
        if (!canPut) return
        val (new, errand) = (made?.fitted ?: return) to (errand ?: return)
        editor.finish()
        val place = Aim.locate(errand.whole, errand.range, editor.draft.text) ?: return Unit.also { why = "原文改过了，对不上，只能拷贝" }
        val edit = make(place, new)
        // 停在新字上，看得见改了哪里。
        val shown = Span(edit.range.start + edit.text.length - edit.text.trimStart('\n').length, edit.range.start + edit.text.trimEnd('\n').length)
        editor.change(TextChange(listOf(edit), Span.at(shown.end)))
        editor.bring(shown)
        drop()
    }
}
