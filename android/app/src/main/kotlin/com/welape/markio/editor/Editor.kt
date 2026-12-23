package com.welape.markio.editor

import android.os.SystemClock
import android.text.Spannable
import androidx.compose.runtime.Stable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import com.welape.markio.library.DocCard
import com.welape.markio.library.OpenedDoc
import com.welape.markio.library.SaveResult
import com.welape.markio.model.AppModel
import com.welape.markio.text.Draft
import com.welape.markio.text.Heading
import com.welape.markio.text.Links
import com.welape.markio.text.Merge
import com.welape.markio.text.Span
import com.welape.markio.text.TextChange
import com.welape.markio.text.TextEdit
import com.welape.markio.text.TextKey
import com.welape.markio.text.analyze
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext

/** 编辑器要靠文本视图做的几件事。 */
interface Surface {
    val words: CharSequence
    val selection: Span

    /** 输入法里还有没定下来的字。 */
    val isComposing: Boolean

    /** 整篇换掉。 */
    fun renew(text: PageText, select: Span)

    /** 改文字，从后往前排好的。 */
    fun rewrite(edits: List<TextEdit>, select: Span)

    /** 只换样子，不动文字。 */
    fun restyle(work: (Spannable) -> Unit)

    /** 版面变了，边距、光标跟着变。 */
    fun fit(page: PageStyle)
    fun redraw()
    fun show(range: Span)
}

/** 一篇正开着的文档。文字以 `draft` 为准，屏幕上改了什么就告诉它，它说怎么涂就怎么涂。只在主线程上用。 */
@Stable
class Editor(val model: AppModel, opened: OpenedDoc, page: PageStyle) {
    /** 比界面活得久一点：这一屏已经退出去了，最后几个字还在存。 */
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
    val doc = opened.card.id
    var card by mutableStateOf(opened.card); private set
    var canUndo by mutableStateOf(false); private set
    var canRedo by mutableStateOf(false); private set
    var headings by mutableStateOf(emptyList<Heading>()); private set

    /** 光标前面打了 `[[`，后面跟着写了什么。 */
    var linking by mutableStateOf<String?>(null); private set
    var count by mutableIntStateOf(opened.card.words); private set

    /** 正在写，键盘或者笔在这里。 */
    var isWriting by mutableStateOf(false); private set

    val draft = Draft(opened.text)
    var page = page; private set
    val pictures = Pictures(model.library, opened.card, scope, page.density)
    var surface: Surface? = null
        set(value) {
            field = value
            if (value != null) {
                value.fit(page)
                redo()
            }
        }

    /** 点了链接。 */
    var follow: (Goal) -> Unit = {}

    /** 点了一张手写，要接着写。 */
    var write: (String) -> Unit = {}

    /** 磁盘上的是哪一版，它的文字是什么。别处改过时，拿它当两边的起点。 */
    private class Saved(val text: String, val version: String)

    private var saved = Saved(opened.text, opened.version)
    private val writing = Mutex()

    /** 屏幕上涂的是哪一次。 */
    private var ticket = 0

    /** 正在照 `draft` 说的改，不用再报给它。 */
    private var isOwn = false

    /** 光标在放不下的表格里，那一行露着原文。 */
    private var openRow = -1
    private var typedAt = 0L
    private var saving: Job? = null
    private var outlining: Job? = null
    private val deafen = model.listen(doc) { scope.launch { catchUp() } }

    init {
        pictures.onArrive = ::fitPicture
        refreshState()
    }

    /** 改了名字、挪了地方。 */
    fun note(card: DocCard) { this.card = card }

    /** 关掉之前把最后几个字存好。 */
    suspend fun close() {
        deafen()
        saving?.cancel()
        save()
        scope.cancel()
    }

    private val styler get() = Styler(page) { pictures.picture(it, page.width) }

    // region 从头摆好

    private fun redo() {
        val surface = surface ?: return
        val select = surface.selection
        val paint = draft.paint(0, if (isWriting) select else null)
        ticket = paint.ticket
        val text = draft.text
        openRow = text.line(select.end).start
        isOwn = true
        surface.renew(PageText(styler.lay(paint.lines, text, select)), Span(minOf(select.start, text.length), minOf(select.end, text.length)))
        isOwn = false
    }

    /** 窗口宽窄、字号、主题变了，整篇重排。 */
    fun use(page: PageStyle) {
        if (page == this.page) return
        this.page = page
        surface?.fit(page)
        redo()
    }

    // endregion

    // region 屏幕上改了什么

    /** `at` 往后的 `gone` 个字换成了 `new`。`isSameWord` 是拼音还没选定，又改了一次。 */
    fun heard(at: Int, gone: Int, new: String, isSameWord: Boolean) {
        if (isOwn) return
        // 输入法常常把整个词重发一遍，只留真正变了的。
        val old = draft.text
        var head = 0
        while (head < gone && head < new.length && old[at + head] == new[head]) head++
        var tail = 0
        while (tail < gone - head && tail < new.length - head && old[at + gone - 1 - tail] == new[new.length - 1 - tail]) tail++
        draft.edit(Span(at + head, at + gone - tail), new.substring(head, new.length - tail), isSameWord)
        typedAt = SystemClock.uptimeMillis()
    }

    fun textChanged() {
        if (isOwn) return
        repaint()
        scheduleSave()
    }

    fun selectionChanged() {
        if (!isOwn && surface?.words?.length == draft.text.length) repaint()
    }

    fun write(isWriting: Boolean) {
        if (isWriting == this.isWriting) return
        this.isWriting = isWriting
        repaint()
        if (!isWriting) scope.launch { save() }
    }

    // endregion

    // region 让屏幕改什么

    /** 回车、退格、加粗这一类。返回假就照系统平常的来。`place` 说的是别处而不是光标那里。 */
    fun press(key: TextKey, place: Int? = null): Boolean {
        val surface = surface ?: return false
        val change = draft.press(key, place?.let(Span::at) ?: surface.selection) ?: return false
        apply(if (place == null) change else change.copy(select = null))
        scheduleSave()
        return true
    }

    /** 勾上，或者去掉勾。光标留在原来的地方。 */
    fun check(place: Int) = press(TextKey.Check, place)

    fun undo() = step(draft.undo())
    fun redoStep() = step(draft.redo())

    private fun step(change: TextChange?) {
        apply(change ?: return)
        change.select?.let { surface?.show(it) }
        scheduleSave()
    }

    /** 放回旧版本。 */
    fun replace(text: String) {
        apply(draft.replace(text) ?: return)
        scheduleSave()
    }

    /** 把正打着的 `[[…` 换成连到这一篇的链接。 */
    fun link(card: DocCard) {
        val surface = surface ?: return
        val end = surface.selection.start
        val start = end - (linking ?: return).length
        val rest = if (surface.words.startsWith("]]", end)) 2 else 0
        val edit = TextEdit(Span(start, end + rest), card.file.removeSuffix(".md") + "]]")
        draft.edit(edit.range, edit.text)
        apply(TextChange(listOf(edit), Span.at(start + edit.text.length)))
        scheduleSave()
    }

    /** 翻到这个标题。 */
    fun reveal(anchor: String?) {
        val at = Links.heading(anchor ?: return, headings) ?: return
        reveal(Span.at(headings[at].range.start))
    }

    /** 翻到这一处，光标也过去。 */
    fun reveal(range: Span) {
        val surface = surface ?: return
        if (range.end > surface.words.length) return
        surface.rewrite(emptyList(), Span.at(range.start))
        surface.show(range)
    }

    private fun apply(change: TextChange) {
        val surface = surface ?: return
        // 没说选中哪里，光标就跟着原来的字走。
        val select = change.select ?: change.edits.fold(surface.selection) { now, edit -> now.following(edit) }
        isOwn = true
        surface.rewrite(change.edits, select)
        isOwn = false
        repaint()
        refreshState()
    }

    // endregion

    // region 涂

    private fun repaint() {
        val surface = surface ?: return
        val select = surface.selection
        // 只看不写的时候，记号全收着。
        val paint = draft.paint(ticket, if (isWriting) select else null)
        ticket = paint.ticket
        val row = surface.words.line(select.end).start
        if (paint.lines.isNotEmpty() || row != openRow) surface.restyle { text ->
            styler.lay(paint.lines, text, select)
            if (row != openRow) for (place in intArrayOf(openRow, row)) styler.reopen(place, text, select)
        }
        openRow = row
        noteLinking(select)
    }

    /** 图取来了，用到它的那几行照真正的大小重排。 */
    private fun fitPicture(target: String) {
        surface?.restyle { text ->
            for (row in text.getSpans(0, text.length, Row::class.java)) {
                if (row.look.picture?.target == target) text.set(styler.fit(row.look), text.getSpanStart(row), page)
            }
        }
        surface?.redraw()
    }

    private fun noteLinking(select: Span) {
        linking = if (select.isEmpty && isWriting) before(select.start) else null
    }

    private fun before(end: Int): String? {
        val words = surface?.words ?: return null
        val open = words.lastIndexOf("[[", end - 2).takeIf { it >= 0 && end - it <= 42 } ?: return null
        return words.substring(open + 2, end).takeIf { it.none { letter -> letter == '\n' || letter == ']' || letter == '|' } }
    }

    // endregion

    // region 图和手写

    /** 图改过了，重新取一遍。 */
    fun refreshPictures() {
        pictures.forget()
        redo()
    }

    /** 先把文件放好，再在光标那里写上一行。附件放在这一篇旁边，引用照相对路径写，换别的软件打开也看得到。 */
    suspend fun attach(bytes: ByteArray, name: String, folder: String): String {
        val path = model.library.attach(bytes, name, if (card.folder.isEmpty()) folder else "${card.folder}/$folder", card.place)
        press(TextKey.Insert(Links.picture(path, card.path)))
        return path
    }

    // endregion

    // region 存

    private fun scheduleSave() {
        refreshState()
        saving?.cancel()
        saving = scope.launch {
            delay(800)
            // 存到一半不许被下一次打字取消。
            scope.launch { save() }
        }
    }

    /** 一次只存一份，存的时候又写了字就接着再存。 */
    suspend fun save() = writing.withLock {
        model.attempt {
            while (draft.text != saved.text) {
                val text = draft.text
                when (val result = model.library.save(doc, text, saved.version)) {
                    is SaveResult.Written -> saved = Saved(text, result.version)
                    is SaveResult.ChangedOnDisk -> {
                        if (isBusy) break
                        takeIn(result.text, result.version)
                    }
                }
            }
        }
        if (draft.text != saved.text && isBusy) scheduleSave()
    }

    /** 正打着拼音，这时候把字换了，输入法就乱了。停下来一会儿就不算。 */
    private val isBusy get() = surface?.isComposing == true && SystemClock.uptimeMillis() - typedAt < 1500

    /** 别处改过这一篇，并进来。 */
    private suspend fun catchUp() {
        pictures.forget()
        while (isBusy) delay(300)
        writing.withLock {
            model.attempt {
                val fresh = model.library.open(doc)
                card = fresh.card
                if (fresh.version != saved.version) takeIn(fresh.text, fresh.version)
            }
        }
        scheduleSave()
    }

    /** 两边改的合成一份。合不到一起，我写的留在这里，别处的另存一份，两份都在。 */
    private suspend fun takeIn(theirs: String, version: String) {
        when (val merged = Merge.text(saved.text, draft.text, theirs)) {
            is Merge.Result.Merged -> {
                saved = Saved(theirs, version)
                draft.replace(merged.text)?.let(::apply)
            }
            else -> {
                model.library.setAside(doc, theirs)
                saved = Saved(theirs, version)
            }
        }
    }

    private fun refreshState() {
        canUndo = draft.canUndo
        canRedo = draft.canRedo
        outlining?.cancel()
        outlining = scope.launch {
            delay(300)
            val text = draft.text
            val (found, words) = withContext(Dispatchers.Default) { analyze(text).headings to text.count { !it.isWhitespace() && !it.isLowSurrogate() } }
            headings = found
            count = words
        }
    }

    // endregion
}

/** 前面的字多了少了，选区跟着挪；选中的字被换掉了，就停在换过的后面。 */
private fun Span.following(edit: TextEdit): Span {
    val (start, end) = edit.range
    fun move(place: Int) = when {
        place <= start -> place
        place >= end -> place + edit.text.length - (end - start)
        else -> start + edit.text.length
    }
    return Span(move(this.start), maxOf(move(this.start), move(this.end)))
}
