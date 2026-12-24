package com.welape.markio.find

import androidx.compose.runtime.Stable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import com.welape.markio.code.Moves
import com.welape.markio.editor.Editor
import com.welape.markio.text.Finder
import com.welape.markio.text.Hit
import com.welape.markio.text.Query
import com.welape.markio.text.Span
import com.welape.markio.text.TextChange
import com.welape.markio.text.TextEdit
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.delay
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

/** 在这一篇里找和换。几种看法共用这一条，找到的地方两面都标出来。 */
@Stable
class Finding(private val editor: Editor) {
    var isShown by mutableStateOf(false); private set
    var isReplacing by mutableStateOf(false)
    private var asked by mutableStateOf(Query(""))
    var query: Query
        get() = asked
        set(new) {
            if (new == asked) return
            asked = new
            look(isMoving = true)
        }
    var filler by mutableStateOf("")

    /** 只在这几个字里面找。 */
    var scope by mutableStateOf<Span?>(null); private set
    var hits by mutableStateOf(emptyList<Hit>()); private set

    /** 停在第几处，-1 是哪里都不在。 */
    var at by mutableIntStateOf(-1); private set

    /** 正则写错了，错在哪里。 */
    var failure by mutableStateOf<String?>(null); private set

    /** 找过了，没有就是真的没有。 */
    var isDone by mutableStateOf(false); private set

    /** 每加一，输入框就把键盘要过来。 */
    var calls by mutableIntStateOf(0); private set

    private val own = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)

    /** 从哪里开始找：打开这一条的时候光标在的地方。 */
    private var start = 0
    private var work: Job? = null

    /** 一句话说清找到了多少。 */
    val summary: String get() {
        failure?.let { return it }
        if (query.words.isEmpty() || !isDone && hits.isEmpty()) return ""
        if (hits.isEmpty()) return "没有"
        val count = if (hits.size >= MOST) "$MOST+" else "${hits.size}"
        return if (at >= 0) "第 ${at + 1} 处，共 $count 处" else "$count 处"
    }

    // region 开关

    fun open(isReplacing: Boolean) {
        val select = editor.selection
        start = select.start
        if (isReplacing && !editor.isLocked) this.isReplacing = true
        isShown = true
        calls++
        // 选中了一行以内的字，多半就是要找它。
        val picked = if (select.length in 1..200) editor.draft.units.string(select) else ""
        if (picked.isNotEmpty() && picked.none { it == '\n' || it == '\r' } && !query.isRegex) asked = query.copy(words = picked)
        look(isMoving = true)
    }

    fun close() {
        isShown = false
        work?.cancel()
        hits = emptyList()
        at = -1
        scope = null
        failure = null
        isDone = false
        mark()
        editor.grab()
    }

    /** 这一篇要收掉了，还没找完的不要了。 */
    fun stop() { work?.cancel() }

    fun toggleScope() {
        scope = if (scope != null) null else editor.selection.takeIf { !it.isEmpty } ?: return
        look(isMoving = false)
    }

    // endregion

    // region 找

    /** 停一下再找，长文在后台找。`isMoving` 是找到了就翻过去。 */
    private fun look(isMoving: Boolean, wait: Long = 40) {
        if (!isShown) return
        work?.cancel()
        isDone = false
        val query = query
        val finder = try { Finder(query) } catch (wrong: Finder.Failure) {
            failure = wrong.message
            hits = emptyList()
            at = -1
            return mark()
        }
        failure = null
        work = own.launch {
            delay(wait)
            val text = editor.draft.units.let { if (it.count > SHORT) it.copy() else it }
            val within = scope?.let(::listOf)
            val found = if (text.count <= SHORT) finder.all(text, within, MOST) else withContext(Dispatchers.Default) { val job = currentCoroutineContext(); finder.all(text, within, MOST) { job.ensureActive() } }
            hits = found
            isDone = true
            if (isMoving) {
                at = if (found.isEmpty()) -1 else found.indexOfFirst { it.range.start >= start }.coerceAtLeast(0)
                bring()
            } else {
                // 改过字，停在的那一处可能没了，也可能挪了。
                val select = editor.selection
                at = found.indexOfFirst { it.range == select }
                mark()
            }
        }
    }

    fun go(isBack: Boolean) {
        val select = hits.getOrNull(at)?.range ?: editor.selection
        at = Finder.next(select, hits, isBack) ?: return
        start = hits[at].range.start
        bring()
    }

    private fun bring() {
        mark()
        hits.getOrNull(at)?.let { editor.reveal(it.range, isPicked = true) }
    }

    /** 换了一种看法，新的一面也要标。 */
    fun mark() = editor.mark(hits.map { it.range }, at)

    /** 文字改了。没找完之前，标着的先跟着字挪。 */
    fun edited(moves: Moves) {
        if (!isShown) return
        scope = scope?.let(moves::span)
        hits = hits.filterNot { moves.touches(it.range) }.map { Hit(moves.span(it.range)) }
        at = -1
        mark()
        look(isMoving = false, wait = 120)
    }

    // endregion

    // region 换

    /** 换掉停着的这一处，去下一处。 */
    fun replace() {
        val range = hits.getOrNull(at)?.range ?: return go(isBack = false)
        val finder = try { Finder(query) } catch (_: Finder.Failure) { return }
        // 存着的分组可能是改之前的，照现在的字再认一遍。
        val (text, lines) = editor.draft.units to editor.draft.lines
        val near = Span(lines.start(lines.line(range.start)), lines.range(lines.line(maxOf(range.start, range.end - 1))).end)
        val hit = finder.all(text, listOf(near)).firstOrNull { it.range == range } ?: return look(isMoving = true)
        val new = finder.replacement(hit, text, filler)
        editor.change(TextChange(listOf(TextEdit(range, new))))
        start = range.start + new.length
        look(isMoving = true, wait = 0)
    }

    fun replaceAll() {
        val finder = try { Finder(query) } catch (_: Finder.Failure) { return }
        val (within, words) = scope?.let(::listOf) to filler
        editor.compute({ look(isMoving = false, wait = 0) }) { text, check -> finder.all(text, within, check = check).takeIf { it.isNotEmpty() }?.let { finder.change(it, text, words) } }
    }

    // endregion

    private companion object {
        /** 一篇里最多标这么多处，再多数得清也看不过来。 */
        const val MOST = 100_000

        /** 这么短的当场就找完，不用换线程。 */
        const val SHORT = 200_000
    }
}
