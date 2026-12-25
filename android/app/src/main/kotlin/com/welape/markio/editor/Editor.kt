package com.welape.markio.editor

import android.graphics.RectF
import android.os.SystemClock
import android.text.Spannable
import android.view.View
import androidx.compose.runtime.Stable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import com.welape.markio.aide.Doing
import com.welape.markio.code.CodeView
import com.welape.markio.code.Flags
import com.welape.markio.code.Folds
import com.welape.markio.code.Moves
import com.welape.markio.code.caretsAt
import com.welape.markio.find.Finding
import com.welape.markio.library.Coding
import com.welape.markio.library.DocCard
import com.welape.markio.library.OpenedDoc
import com.welape.markio.library.PlaceID
import com.welape.markio.library.Rescue
import com.welape.markio.library.Rhythm
import com.welape.markio.library.SaveResult
import com.welape.markio.library.Session
import com.welape.markio.library.Trouble
import com.welape.markio.model.AppModel
import com.welape.markio.model.AppModel.Spot
import com.welape.markio.model.Unfinished
import com.welape.markio.text.CaretAction
import com.welape.markio.text.Carets
import com.welape.markio.text.Draft
import com.welape.markio.text.Finder
import com.welape.markio.text.Graphemes
import com.welape.markio.text.Heading
import com.welape.markio.text.LineIndex
import com.welape.markio.text.LineTool
import com.welape.markio.text.Links
import com.welape.markio.text.Merge
import com.welape.markio.text.PaintKind
import com.welape.markio.text.SourceInk
import com.welape.markio.text.Span
import com.welape.markio.text.TextChange
import com.welape.markio.text.TextCodec
import com.welape.markio.text.TextEdit
import com.welape.markio.text.TextKey
import com.welape.markio.text.Units
import com.welape.markio.text.analyze
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.delay
import kotlinx.coroutines.ensureActive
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

    /** 翻到这一处。`isTop` 是要它停在最上面，不然看得见就不动。 */
    fun show(range: Span, isTop: Boolean = false)

    /** 平滑跳到这一处（最多滑最后 0.6 屏、0.32 秒）。 */
    fun smoothJump(range: Span, isTop: Boolean = false)

    /** 取消正在滑的跳转与落点闪亮。 */
    fun cancelJump()

    /** 设置跳转落点的 `Use.Mark` 闪亮透明度。 */
    fun setFlash(range: Span?, alpha: Float)

    /** 最上面露着的那一行从哪个字开始。 */
    val seat: Int

    /** 停在哪一段。 */
    var perch: Perch

    /** 光标那一行摆到专注时该在的高度。 */
    fun hold()

    /** 专注和平常，末尾要空的地方不一样多。 */
    fun respace()

    /** 光标占着窗口里的哪一块，还没排好是空的。 */
    val caretBox: RectF?

    /** 找到的地方，`now` 是停在第几处。 */
    fun mark(hits: List<Span>, now: Int)

    /** 输入法里没定下来的，照现在的样子算数。 */
    fun finish()
    fun grab(isTyping: Boolean = true)
}

/** 一篇正开着的文档。文字以 `draft` 为准，屏幕上改了什么就告诉它，它说怎么涂就怎么涂。只在主线程上用。 */
@Stable
class Editor(val model: AppModel, opened: OpenedDoc, page: PageStyle) : Unfinished {
    /** 比界面活得久一点：这一屏已经退出去了，最后几个字还在存。 */
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
    override val doc = opened.card.id
    var card by mutableStateOf(opened.card); private set
    var canUndo by mutableStateOf(false); private set
    var canRedo by mutableStateOf(false); private set
    var headings by mutableStateOf(emptyList<Heading>()); private set

    /** 光标旁边列出来给人挑的。 */
    val choosing = Choosing(this, scope)

    /** 正文里改了标题，问一句链接要不要跟着改。 */
    internal val titles = Titles(this, scope)
    var count by mutableIntStateOf(opened.card.words); private set

    /** 正替这一篇写着的一件事，等人说换不换。 */
    var doing by mutableStateOf<Doing?>(null)

    /** 正在写，键盘或者笔在这里。 */
    var isWriting by mutableStateOf(false); private set

    /** 源码那一面开着键盘。 */
    var isTyping by mutableStateOf(false); private set
    val isActive get() = isWriting || isTyping
    var mode by mutableStateOf(ViewMode.Page); private set

    /** 光标在第几行第几个字，从 1 数起；选中了多少字。 */
    data class Where(val line: Int = 1, val column: Int = 1, val picked: Int = 0, val place: Int = 0)
    var caret by mutableStateOf(Where()); private set

    /** 正在后台算的一件大事，能停。 */
    var working by mutableStateOf<Job?>(null); private set
    val finding = Finding(this)

    /** 为什么没存进去，空的就是没事。字先留在应用自己这里，隔一会儿再试。 */
    var trouble by mutableStateOf<String?>(null); private set

    /** 是因为有的字存不进原来的编码，换成 UTF-8 就行。 */
    var isMisfit by mutableStateOf(false); private set

    /** 磁盘上是什么编码、怎么换行。存的时候照着来，不悄悄换。 */
    var coding by mutableStateOf(opened.coding); private set

    /** 在只看不改的来源里，或者单独打开的那个不让写。 */
    val isLocked get() = if (card.isLoose) isHeld else model.placeOf(card.place)?.isReadOnly == true
    private var isHeld by mutableStateOf(false)

    // 上次没存进去的，接着它写。
    private val last = opened.rescue
    val draft = (last?.text ?: opened.text).let { Draft(it, isPlain = !opened.card.isDoc || it.length > MOST_PAGE, language = tongue(opened.card)) }
    var page = page; private set

    /** 是 Markdown，不是别的文字文件。 */
    private val isDoc = opened.card.isDoc

    /** 能用哪几种看法。不是文档的、太大的只有源码。 */
    val modes = if (isDoc && !draft.isPlain) ViewMode.entries else listOf(ViewMode.Code)

    /** 这一篇是哪门语言，Markdown 是空的。 */
    val language = if (isDoc) null else SourceInk.language(opened.card.file)

    /** 正写着的是哪一面。对照的时候，另一面跟着它翻。 */
    private var side = Side.Page
    private var isAligning = false

    /** 离开屏幕的时候停在哪里、选着什么，新的一面摆好了照着放。 */
    private class Kept(val perch: Perch, val select: Span, val isActive: Boolean, val waiting: MutableSet<Side>)
    private var kept: Kept? = null

    /** 带书签的几行。换了看法也还在。 */
    private val flags = Flags()

    /** 有没有书签，菜单要跟着变。 */
    var hasFlags by mutableStateOf(false); private set

    /** 上次折着的几节，数好哪里能折了再照着折。 */
    private var folding: List<Int> = emptyList()
    val pictures = Pictures(model.library, opened.card, scope, { model.sight.allowedImageDomains }) { this.page.density }
    var surface: Surface? = null
        set(value) {
            field = value
            if (value != null) {
                isLeft = false
                value.fit(page)
                // 还不知道有多宽，先把字放上，量好了再摆：长文摆一遍要好一会儿。
                isLaid = false
                put(PageText(draft.text))
            }
        }

    /** 屏幕上的字照宽窄摆过样子了。 */
    private var isLaid = false
    var code: CodeView? = null
        set(value) {
            field = value
            if (value != null) { isLeft = false; refreshState() }
        }

    /** 刚新建的，纸一铺好就把光标放到最后。 */
    var isFresh = model.fresh == doc
        .also { model.fresh = null }

    /** 点了链接。 */
    var follow: (Goal) -> Unit = {}

    /** 长按站内双链预览小卡片，不离开当前篇。 */
    var previewGoal: (Goal) -> Unit = {}

    /** 调出某一段的块级操作弹层。 */
    var openBlockMenu: (Int) -> Unit = {}

    /** 调出链接编辑框。 */
    var editLink: (Int) -> Unit = {}

    /** 调出图片宽度与外链放行设置。 */
    var openImageOptions: (String, Int) -> Unit = { _, _ -> }

    /** 点了一张手写，要接着写。 */
    var write: (String) -> Unit = {}

    /** 要放大看一样画出来的，它的原文从第几个字开始。 */
    internal var enlarge: (Exhibit, Int) -> Unit = { _, _ -> }

    /** 磁盘上的是哪一版，它的文字是什么。别处改过时，拿它当两边的起点。 */
    private class Saved(val text: String, val version: String)

    private var saved = Saved(last?.base ?: opened.text, last?.version ?: opened.version)
    private val writing = Mutex()
    private val rhythm = Rhythm()

    /** 纸已经收走了，只等存好。 */
    private var isLeft = false

    /** 资料库里留着的那份底稿写的是什么。 */
    private var aside = last?.text

    /** 屏幕上涂的是哪一次。 */
    private var ticket = 0

    /** 正在照 `draft` 说的改，不用再报给它。 */
    private var isOwn = false

    /** 光标在放不下的表格里，那一行露着原文。 */
    private var openAt = nowhere

    /** 刚打的字到哪里为止。 */
    private var fresh = -1
    private var typedAt = 0L
    private var saving: Job? = null
    private var outlining: Job? = null
    private val deafen = model.listen(doc) { scope.launch { catchUp() } }

    init {
        pictures.onArrive = ::fitPicture
        pictures.onFadeTick = { surface?.redraw() }
        if (isDoc && !draft.isPlain && draft.text.length <= 262_144) {
            headings = analyze(draft.text).headings
        }
        restore(model.stances[doc])
        refreshState()
        model.keeping.join(this)
        if (card.isLoose) scope.launch { model.attempt { isHeld = !model.library.isWritable(doc) } }
        // 书架上已经说过没存进去，又没存成就不再弹一次。
        if (last != null && model.sight.savesItself) scope.launch { save(isQuiet = true) }
    }

    /** 改了名字、挪了地方。 */
    fun note(card: DocCard) { this.card = card }

    /** 这一篇要扔掉了。收起来的时候不再替它起名字，改了名就扔不着了。 */
    var isUnwanted = false

    /** 关掉之前把最后几个字存好。没存进去的，留下底稿也能关。连底稿都留不下就先不收，过一会儿再试；这期间再打开这一篇，还是它。 */
    suspend fun close() {
        isLeft = true
        saving?.cancel()
        working?.cancel()
        doing?.drop()
        finding.stop()
        settle()
        if (!isLeft || draft.text != saved.text && draft.text != aside) return
        saving?.cancel()
        deafen()
        model.keeping.leave(this)
        if (saved.text == draft.text && !isUnwanted) model.tidy(doc)
        scope.cancel()
    }

    private val styler get() = Styler(page, { source, isOpen -> model.diagrams.state(source, page.skin, page.size / page.density, isOpen, drawn) }) { target, reqPx -> pictures.picture(target, page.width, reqPx) }

    // region 从头摆好

    private fun redo() {
        val surface = surface ?: return
        val select = surface.selection
        val paint = draft.paint(0, if (isWriting) select else null)
        ticket = paint.ticket
        openAt = if (isWriting) select else nowhere
        isLaid = true
        put(PageText(styler.lay(paint.lines, draft.text, openAt)))
    }

    private fun put(text: PageText) {
        val surface = surface ?: return
        val select = surface.selection
        isOwn = true
        surface.renew(text, Span(minOf(select.start, text.length), minOf(select.end, text.length)))
        isOwn = false
    }

    /** 窗口宽窄、字号、主题变了，整篇重排。 */
    fun use(page: PageStyle) {
        if (page == this.page && isLaid) return
        this.page = page
        surface?.fit(page)
        redo()
    }

    // endregion

    // region 专注

    /** 开始专注的时候选着哪里、停在哪里、改过几次。没有动过，出来就回到那里。 */
    private class Came(val select: Span, val perch: Perch, val turn: Int)
    private var came: Came? = null

    /** 专注的时候正在写的那一段，别的画淡。空的就是都照平常画。 */
    val passage: Span? get() = if (model.sight.isFocusing && isWriting) (surface?.words as? Spannable)?.passage(selection.start) else null

    /** 打了字、按了键，光标那一行回到老地方。 */
    fun hold() { if (model.sight.isFocusing && isWriting) surface?.hold() }

    /** 开始、结束专注。 */
    fun focused(isFocusing: Boolean) {
        val surface = surface ?: return
        val old = came
        came = if (isFocusing) Came(selection, surface.perch, turns) else null
        surface.respace()
        if (isFocusing) hold() else {
            if (old != null && old.select == selection && old.turn == turns) surface.perch = old.perch
        }
        surface.redraw()
    }

    // endregion

    // region 屏幕上改了什么

    /** `at` 往后的 `gone` 个字换成了 `new`。`isSameWord` 是拼音还没选定，又改了一次。 */
    fun heard(at: Int, gone: Int, new: String, isSameWord: Boolean) {
        if (isOwn || isLocked) return
        cancelJumpAndFlash()
        // 输入法常常把整个词重发一遍，只留真正变了的。
        val old = draft.units
        var head = 0
        while (head < gone && head < new.length && old[at + head] == new[head]) head++
        var tail = 0
        while (tail < gone - head && tail < new.length - head && old[at + gone - 1 - tail] == new[new.length - 1 - tail]) tail++
        val edit = TextEdit(Span(at + head, at + gone - tail), new.substring(head, new.length - tail))
        edited(listOf(edit), Side.Page) { draft.edit(edit.range, edit.text, isSameWord) }
        if (head + tail > 0) draft.touch(Span(at, at + new.length))
        fresh = at + new.length
        openAt = openAt.moved(Span(at, at + gone), new.length)
        typedAt = SystemClock.uptimeMillis()
    }

    fun textChanged() {
        if (isOwn) return
        cancelJumpAndFlash()
        hold()
        // 锁着的时候，别的应用从选字的菜单里也能换掉几个字。照原样摆回去。
        if (isLocked) return Unit.also { scope.launch(Dispatchers.Main) { redo() } }
        repaint()
        scheduleSave()
        noteCaret()
    }

    fun selectionChanged() {
        if (!isOwn && surface?.words?.length == draft.units.count) repaint()
        noteCaret()
    }

    fun write(isWriting: Boolean) {
        val now = isWriting && !isLocked
        if (now == this.isWriting) return
        this.isWriting = now
        if (now) lead(Side.Page)
        repaint()
        if (!now) scope.launch { settle() }
    }

    /** 源码那一面拿到、放下了键盘。 */
    fun typing(isTyping: Boolean) {
        val now = isTyping && !isLocked
        if (now == this.isTyping) return
        this.isTyping = now
        if (now) lead(Side.Code) else scope.launch { settle() }
    }

    // endregion

    // region 让屏幕改什么

    /** 回车、退格、加粗这一类。返回假就照系统平常的来。`place` 说的是别处而不是光标那里。 */
    fun press(key: TextKey, place: Int? = null): Boolean {
        if (isLocked || surface == null && code == null) return false
        cancelJumpAndFlash()
        val at = place?.let(Span::at) ?: selection
        val change = plan { draft.press(key, at) } ?: return false
        apply(if (place == null) change else change.copy(carets = emptyList()))
        scheduleSave()
        return true
    }

    /** 勾上，或者去掉勾。光标留在原来的地方。 */
    fun check(place: Int) = press(TextKey.Check, place)

    fun undo() { if (!isLocked) step(plan { draft.undo() }) }
    fun redoStep() { if (!isLocked) step(plan { draft.redo() }) }

    private fun step(change: TextChange?) {
        // 拼到一半的拼音，按撤销就是不要了。
        code?.finish()
        apply(change ?: return)
        change.select?.let(::bring)
        scheduleSave()
    }

    /** 别处算好的一处或几处改动，算一步撤销。 */
    fun change(change: TextChange) {
        if (isLocked || change.edits.isEmpty()) return
        finish()
        val before = selection
        apply(plan { change.also { draft.edit(it, listOf(before)) } }!!)
        scheduleSave()
    }

    /** 放回旧版本。 */
    fun replace(text: String) {
        if (!isLocked) apply(plan { draft.replace(text) } ?: return)
        scheduleSave()
    }

    /** 只换一处，光标停在新字后面，算一步撤销。 */
    fun put(edit: TextEdit) {
        apply(plan { draft.edit(edit.range, edit.text); TextChange(listOf(edit), Span.at(edit.range.start + edit.text.length)) }!!)
        scheduleSave()
    }

    /** 打的那几个字去掉，换成按 [key] 的样子。 */
    fun instead(key: TextKey?, typed: Span) {
        apply(plan { draft.instead(key, typed) }!!)
        scheduleSave()
    }

    fun reveal(spot: Spot) = when (spot) {
        is Spot.Words -> { reveal(spot.range, smooth = true); if (spot.isLit) flash(spot.range); Unit }
        is Spot.Top -> Span.at(minOf(spot.place, draft.units.count)).let { surface?.show(it, isTop = true); code?.show(it, isTop = true); Unit }
        // 刚打开的时候大纲还没算出来，直接在字里找。没有这一节就停在开头。
        is Spot.Heading -> {
            val headingsNow = headings.ifEmpty { analyze(draft.text).headings }
            val idx = Links.heading(spot.anchor, headingsNow)
            if (idx >= 0) revealHeading(headingsNow[idx])
            else Links.section(spot.anchor, draft.text)?.let { reveal(Span.at(it.start), smooth = true) }
            Unit
        }
    }

    /** 大纲或小节链接跳转：滑到顶部并整行亮一下标题。 */
    fun revealHeading(heading: Heading) {
        reveal(Span.at(heading.range.start), smooth = true, isTop = true)
        flash(heading.range)
    }

    /** 翻到这一处，光标也过去。`isPicked` 是连字一起选上。 */
    fun reveal(range: Span, isPicked: Boolean = false, smooth: Boolean = false, isTop: Boolean = false) {
        if (range.end > draft.units.count) return
        val select = if (isPicked) range else Span.at(range.start)
        // 还没摆好的，摆好了直接停在这里。
        kept?.let { old -> kept = Kept(old.perch, select, old.isActive, old.waiting) }
        surface?.rewrite(emptyList(), select)
        code?.pick(caretsAt(select), isShown = false)
        if (smooth) {
            surface?.smoothJump(range, isTop)
            code?.show(range, isTop)
        } else {
            surface?.show(range, isTop)
            code?.show(range, isTop)
        }
        noteCaret()
    }

    /** 翻到看得见这里，光标不动。 */
    internal fun bring(range: Span) {
        surface?.show(range)
        code?.show(range)
    }

    /** 光标放进这一块里，露出原文来改。图表的第一行是围栏，停在它下面。 */
    internal fun enter(place: Int) {
        val words = surface?.words as? Spannable ?: return
        if (isLocked || place >= words.length) return
        val isFence = (words.look(place)?.kind as? PaintKind.Drawing)?.isFence == true
        reveal(Span.at(if (isFence) words.line(place).end else place))
        grab()
    }

    /** 这个字所在的那一块画出来是什么，不在图里的是空的。露着原文的时候，画在最后一行底下。 */
    internal fun exhibit(place: Int): Exhibit? {
        val words = surface?.words as? Spannable ?: return null
        var row = words.line(place)
        while (true) {
            val look = words.look(row.start) ?: return null
            exhibit(look, isAsked = true)?.let { return it }
            if ((look.kind as? PaintKind.Drawing)?.isLast != false || row.end >= words.length) return null
            row = words.line(row.end)
        }
    }

    /** 正文里所有可放大看的图片项，按正文出现顺序排列供左右方向键切换。 */
    internal fun pictureExhibits(): List<Pair<Exhibit, Int>> {
        val words = surface?.words as? Spannable ?: return emptyList()
        val rows = words.getSpans(0, words.length, Row::class.java)
            .map { row -> row to words.getSpanStart(row) }
            .sortedBy { it.second }
        val out = ArrayList<Pair<Exhibit, Int>>()
        for ((row, start) in rows) {
            if (row.look.picture != null && !row.look.picture.isInk && !row.look.picture.isLater) {
                exhibit(row.look)?.let { out += it to start }
            }
        }
        return out
    }

    /** 要被别的盖住一会儿。返回的那个叫一下，光标、键盘和看到的地方都还是原来那样。`isTyping` 是键盘正开着。 */
    internal fun stepAway(isTyping: Boolean): () -> Unit {
        val (page, view) = surface to code
        val (seat, isPage, isCode) = Triple(page?.perch, isWriting, this.isTyping)
        return {
            if (isCode) view?.grab(isTyping) else if (isPage) page?.grab(isTyping)
            if (page != null && seat != null) page.perch = seat
        }
    }

    /** 光标就在哪一个标题里，不在标题里是 -1。 */
    val heading get() = headings.indexOfFirst { caret.place in it.range.start..it.range.end }

    fun mark(hits: List<Span>, now: Int) {
        surface?.mark(hits, now)
        code?.mark(hits, now)
    }

    private var flashing: Job? = null

    fun cancelJumpAndFlash() {
        flashing?.cancel()
        flashing = null
        surface?.cancelJump()
        code?.setFlash(null, 0f)
    }

    /** 跳过来的那几个字或标题/待办整行亮一下：0.12 秒亮起、停 0.9 秒、0.4 秒退掉，颜色用 `Use.Mark`。 */
    private fun flash(range: Span) {
        if (range.start > draft.units.count) return
        flashing?.cancel()
        flashing = scope.launch {
            val reduced = com.welape.markio.design.Motion.isReduced
            val inMs = if (reduced) com.welape.markio.design.Motion.FADE_MS else com.welape.markio.design.Motion.FLASH_IN_MS
            val outMs = if (reduced) com.welape.markio.design.Motion.FADE_MS else com.welape.markio.design.Motion.FLASH_OUT_MS
            fun applyAlpha(a: Float) {
                surface?.setFlash(range, a)
                code?.setFlash(range, a)
            }
            try {
                // 若有 0.32 秒滑行，稍微让滑行先到位一点再亮起。
                if (!reduced) delay(60)
                animateFlashStep(0f, 1f, inMs, ::applyAlpha)
                delay(com.welape.markio.design.Motion.FLASH_HOLD_MS)
                animateFlashStep(1f, 0f, outMs, ::applyAlpha)
            } finally {
                applyAlpha(0f)
                surface?.setFlash(null, 0f)
                code?.setFlash(null, 0f)
            }
        }
    }

    private suspend fun animateFlashStep(from: Float, to: Float, durationMs: Int, apply: (Float) -> Unit) {
        if (durationMs <= 0) {
            apply(to)
            return
        }
        val start = SystemClock.uptimeMillis()
        apply(from)
        while (true) {
            val t = ((SystemClock.uptimeMillis() - start).toFloat() / durationMs).coerceIn(0f, 1f)
            apply(from + (to - from) * t)
            if (t >= 1f) break
            delay(16)
        }
    }

    /** 跳到第几行第几个字，都从 1 数起。过了头就停在末尾。 */
    fun go(line: Int, column: Int = 1) {
        val lines = draft.lines
        if (line > lines.count) return reveal(Span.at(lines.length))
        val range = lines.range(maxOf(line, 1) - 1)
        val words = draft.units.string(range).trimEnd('\n', '\r')
        var at = 0
        repeat(column - 1) { if (at < words.length) at = Graphemes.next(words, at) }
        reveal(Span.at(range.start + at))
        grab()
    }

    /** 哪几行带书签，各从第几个字开始。 */
    val flagStarts get() = flags.starts

    /** 加上或去掉书签。不说是哪一行就是光标在的那一行，从 0 数起。 */
    fun toggleFlag(line: Int = draft.lines.line(selection.start)) {
        flags.toggle(line, draft.lines, draft.units)
        flagged()
    }

    fun forgetFlags() {
        flags.clear()
        flagged()
    }

    private fun flagged() {
        hasFlags = !flags.isEmpty
        code?.invalidate()
    }

    /** 去下一个、上一个书签。 */
    fun goFlag(isBack: Boolean) {
        val here = draft.lines.run { start(line(selection.start)) }
        reveal(Span.at(flags.next(here, isBack) ?: return))
        grab()
    }

    /** 带书签的几行删掉，或者只留下它们。 */
    fun runOnFlags(tool: LineTool) {
        val rows = flags.starts.map(Span::at)
        if (rows.isNotEmpty()) compute { text, check -> tool.change(text, rows, tongue(card), check) }
    }

    // endregion

    // region 两面

    /** 正写着的那一面选着哪里。 */
    val selection: Span get() = when {
        kept?.waiting?.contains(side) == true -> kept!!.select
        side == Side.Code -> code?.select ?: surface?.selection
        else -> surface?.selection ?: code?.select
    } ?: Span.at(0)
    private val isComposing get() = surface?.isComposing == true || code?.composing != null

    /** 键盘回到正写着的那一面。 */
    fun grab() {
        val page = surface.takeIf { side == Side.Page || code == null }
        if (page != null) page.grab() else code?.grab()
    }

    /** 换一种看法。停在哪里、选着什么都照旧。 */
    fun turn(next: ViewMode) {
        if (next == mode || next !in modes) return
        finish()
        keepPlace()
        side = if (next == ViewMode.Code || next == ViewMode.Both && side == Side.Code) Side.Code else Side.Page
        if (next == ViewMode.Code) surface = null
        if (next == ViewMode.Page) code = null
        // 留在屏幕上的那一面不会再说摆好了。
        kept?.let { old ->
            if (surface != null) old.waiting -= Side.Page
            if (code != null) old.waiting -= Side.Code
            if (old.waiting.isEmpty()) kept = null
        }
        mode = next
    }

    private fun keepPlace() {
        // 上一次还没摆好又换了，照上一次记下的来。
        kept?.let { if (side in it.waiting) { it.waiting += Side.entries; return } }
        folding = code?.folds?.shut?.toList() ?: folding
        kept = Kept(perch ?: Perch(), selection, isActive, Side.entries.toMutableSet())
    }
    private val perch: Perch? get() = if (side == Side.Code) code?.perch ?: surface?.perch else surface?.perch ?: code?.perch

    /** 这一屏要收掉了：换了标签，或者退出去了。 */
    fun rest() {
        finish()
        keepPlace()
        // 后看的排在后面，记不下的时候先丢早的。
        val now = stance
        model.stances.remove(doc)
        model.stances[doc] = now
        surface = null
        code = null
    }

    private fun show(select: Span) {
        isOwn = true
        surface?.rewrite(emptyList(), select)
        isOwn = false
    }

    /** 窗口拖窄了、换了看法，这一面收掉了。剩下的那一面接着写。 */
    fun drop(view: View) {
        if (view === surface) {
            if (side == Side.Page && code != null) { code?.pick(caretsAt(selection), isShown = false); side = Side.Code }
            if (code == null) keepPlace()
            surface = null
        } else if (view === code) {
            folding = code?.folds?.shut?.toList() ?: folding
            if (side == Side.Code && surface != null) { show(selection); side = Side.Page }
            if (surface == null) keepPlace()
            code = null
        }
    }

    /** 新的一面摆上来了，照离开的时候放好；半路添上来的照旁边那一面。 */
    fun ready(own: Side) {
        val now = kept ?: Kept(perch ?: Perch(), selection, false, mutableSetOf(own)).takeIf { own != side } ?: return
        if (!now.waiting.remove(own)) return
        when (own) {
            Side.Code -> code?.run { pick(caretsAt(now.select).clamped(draft.units.count), isShown = false); perch = now.perch }
            Side.Page -> surface?.run { rewrite(emptyList(), now.select); perch = now.perch }
        }
        if (mode != ViewMode.Both || now.waiting.isEmpty()) kept = null
        if (finding.isShown) finding.mark()
        if (own == side && now.isActive && !isLocked) grab()
        noteCaret()
    }

    /** 现在停在哪里、用哪种看法，重开时照着放回来。 */
    val stance: Session.Tab get() {
        val waiting = kept?.takeIf { side in it.waiting }
        val view = when (mode) { ViewMode.Code -> Session.View.SOURCE; ViewMode.Both -> Session.View.BOTH; ViewMode.Page -> Session.View.PAGE }
        return Session.Tab(
            doc, if (card.isLoose) null else card.place, card.path, view, listOf(waiting?.select ?: selection), (waiting?.perch ?: perch)?.place ?: 0, code?.folds?.shut?.sorted() ?: folding,
        )
    }

    private fun restore(last: Session.Tab?) {
        val view = when (last?.view) { Session.View.SOURCE -> ViewMode.Code; Session.View.BOTH -> ViewMode.Both; Session.View.PAGE -> ViewMode.Page; null -> model.sight.view }
        // 太大的先看源码，想看排好的自己换。
        mode = if (view !in modes || view != ViewMode.Code && draft.units.count > MOST_PAGE * 2 / 5) ViewMode.Code else view
        side = if (mode == ViewMode.Page) Side.Page else Side.Code
        if (last == null) return
        folding = last.folded
        val count = draft.units.count
        val select = last.select.firstOrNull() ?: Span.at(0)
        kept = Kept(Perch(minOf(last.top, count)), Span(minOf(select.start, count), minOf(select.end, count)), false, Side.entries.toMutableSet())
    }

    /** 人在这一面翻、写，另一面跟着它。 */
    fun lead(own: Side) {
        cancelJumpAndFlash()
        if (side == own) return
        // 光标是两面共用的一个，换到这一面，它也过来。
        val now = selection
        side = own
        if (own == Side.Code) code?.pick(caretsAt(now), isShown = false) else show(now)
        noteCaret()
    }

    fun scrolled(own: Side) {
        if (own != side || mode != ViewMode.Both || isAligning) return
        val (from, page) = code to surface
        if (from == null || page == null) return
        isAligning = true
        if (own == Side.Code) page.perch = from.perch else from.perch = page.perch
        isAligning = false
    }

    /** 输入法里没定下来的，照现在的样子算数。换一面、整篇换掉之前都要先收，不然两面的字对不上。 */
    fun finish() {
        surface?.finish()
        code?.finish()
    }

    /** 源码那一面做一个动作，返回光标到了哪里。 */
    fun act(action: CaretAction, carets: Carets): Carets {
        val isWriting = when (action) {
            is CaretAction.Type, is CaretAction.Paste, is CaretAction.Delete, CaretAction.Enter, CaretAction.Tab, CaretAction.BackTab -> true
            else -> false
        }
        if (!isWriting) return draft.act(action, carets).carets
        if (isLocked) return carets
        var after = carets
        val change = plan { draft.act(action, carets).also { after = it.carets }.change } ?: return after
        if (change.edits.isNotEmpty()) { apply(change, Side.Code); scheduleSave() }
        return after
    }

    /** 源码那一面的输入法换了几个字。 */
    fun type(range: Span, new: String, isSameWord: Boolean) {
        if (isLocked) return
        cancelJumpAndFlash()
        typedAt = SystemClock.uptimeMillis()
        apply(plan { draft.edit(range, new, isSameWord); TextChange(listOf(TextEdit(range, new))) }!!, Side.Code)
        scheduleSave()
    }

    /** 从外面贴进来的，换行照这一篇的来。 */
    fun fitted(words: String) = Coding(newline = if (coding.newline == TextCodec.Newline.CRLF) TextCodec.Newline.CRLF else TextCodec.Newline.LF).unify(words)

    // endregion

    // region 改一处，两面都要跟上

    /** 改之前源码那一面是什么样，改完要靠它算哪几行变了。 */
    private var before: ((List<TextEdit>) -> CodeView.Before)? = null

    /** `work` 去改 [draft]。改之前先替源码那一面记下样子：行号改完就不是原来的了。 */
    private fun plan(work: () -> TextChange?): TextChange? {
        val view = code
        val lines = view?.lines
        val old = if (view == null || lines == null) null else Old(view)
        val change = work()
        before = old?.let { { edits -> it.before(edits) } }
        return change
    }

    /** 改之前的行号。一处改动的先后几行，改完照样能从改动里推出来，所以只记总数和改动落在哪一行。 */
    private inner class Old(private val view: CodeView) {
        private val count = view.lines.count
        private val top = view.lines.start(view.top.line)
        private val hidden = view.folds.hidden(view.lines)
        fun before(edits: List<TextEdit>): CodeView.Before {
            // 改动前面的字没动，头一行的行号改完还是它；末一行照换行多了几个往回推。
            val first = view.lines.line(edits.minOf { it.range.start })
            val end = edits.maxBy { it.range.end }.let { last -> last.range.start + last.text.length + edits.filter { it.range.start < last.range.start }.sumOf { it.text.length - it.range.length } }
            return CodeView.Before(count, first, view.lines.line(minOf(end, draft.units.count)) + count - view.lines.count, top, hidden)
        }
    }

    /** 屏幕上已经改了的那一面不用再改。 */
    private fun edited(edits: List<TextEdit>, by: Side, work: () -> Unit) {
        plan { work(); null }
        spread(edits, by, null)
    }

    private fun spread(edits: List<TextEdit>, by: Side?, select: Span?) {
        val moves = Moves(edits)
        kept?.let { kept = Kept(Perch(moves.place(it.perch.place), it.perch.part), moves.span(it.select), it.isActive, it.waiting) }
        code?.let { view -> before?.let { ask -> view.changed(edits, (select ?: if (by == Side.Code) view.select.let(moves::span) else null)?.let(::caretsAt), ask(edits)) } }
        before = null
        flags.move(edits, draft.lines, draft.units)
        flagged()
        finding.edited(moves)
        doing?.moved(moves)
    }

    private fun apply(change: TextChange, by: Side? = null) {
        surface?.let { surface ->
            // 没说选中哪里，光标就跟着原来的字走。
            val select = change.select?.takeIf { by != Side.Code } ?: change.edits.fold(surface.selection) { now, edit -> now.following(edit) }
            isOwn = true
            surface.rewrite(change.edits, select)
            isOwn = false
            openAt = change.edits.fold(openAt) { at, edit -> at.moved(edit.range, edit.text.length) }
            change.select?.takeIf { it.isEmpty }?.let { fresh = it.start }
        }
        spread(change.edits, by, change.select)
        repaint()
        if (by != Side.Code) hold()
        refreshState()
        noteCaret()
    }

    private var counting: Job? = null

    /** 光标在第几行。连着动的时候只数最后一次。 */
    fun noteCaret() {
        if (counting != null) return
        counting = scope.launch {
            delay(40)
            counting = null
            val (select, lines, text) = Triple(selection, draft.lines, draft.units)
            val end = minOf(select.end, text.count)
            val line = lines.line(end)
            val start = lines.start(line)
            // 几兆字的一行不一个个数。
            fun length(range: Span) = if (range.length > 100_000) range.length else text.string(range).let { words -> Graphemes.split(words).count { it != "\n" && it != "\r\n" && it != "\r" } }
            caret = Where(line + 1, length(Span(start, end)) + 1, length(Span(minOf(select.start, end), end)), end)
            titles.touched()
            model.touched()
        }
    }

    // endregion

    // region 一整篇的事

    /** 排序、去重这一类。 */
    fun run(tool: LineTool) {
        val carets = listOf(selection)
        compute { text, check -> tool.change(text, carets, tongue(card), check) }
    }

    /** 整篇看一遍算出来的一处或几处改动，算一步撤销。长的在后台算，能停；算的时候字又变了就不算数。 */
    fun compute(then: () -> Unit = {}, make: (Units, () -> Unit) -> TextChange?) {
        if (isLocked || working != null) return
        finish()
        if (draft.units.count <= 200_000) {
            try { make(draft.units) {}?.let(::change) } catch (failure: Finder.Failure) { model.trouble = failure.message }
            return then()
        }
        working = scope.launch {
            try {
                val text = draft.units.copy()
                val turn = turns
                val change = withContext(Dispatchers.Default) { val job = currentCoroutineContext(); make(text) { job.ensureActive() } }
                if (turn != turns) model.trouble = "刚才又改了几个字，再来一次" else change?.let(::change)
                then()
            } finally {
                working = null
            }
        }
    }

    /** 字改过几次。 */
    private var turns = 0

    // endregion

    // region 涂

    private fun repaint() {
        val surface = surface?.takeIf { isLaid } ?: return
        val select = surface.selection
        // 只看不写的时候，记号全收着，哪一行都不用露出原文。
        val paint = draft.paint(ticket, if (isWriting) select else null)
        ticket = paint.ticket
        val caret = if (isWriting) select else nowhere
        val last = openRows(openAt, surface.words)
        val now = openRows(caret, surface.words)
        if (paint.lines.isNotEmpty() || now != last) surface.restyle { text ->
            styler.lay(paint.lines, text, caret)
            if (now != last) for (place in last + now) styler.reopen(place, text, caret)
        }
        openAt = caret
        noteChoosing(select)
    }

    /** 光标两头各在哪一行，放不下的表格里这两行露着原文。 */
    private fun openRows(caret: Span, words: CharSequence) = if (caret.start < 0) emptySet() else setOf(words.line(caret.start).start, words.line(caret.end).start)

    /** 图取来了，用到它的那几行照真正的大小重排。 */
    private fun fitPicture(target: String) {
        surface?.restyle { text ->
            for (row in text.getSpans(0, text.length, Row::class.java)) {
                if (row.look.picture?.target == target) text.set(styler.fit(row.look), text.getSpanStart(row), page)
            }
        }
        surface?.redraw()
    }

    /** 图表画好了、画不成了，写着它的那一块重新摆。 */
    private val drawn: (String) -> Unit = drawn@{ source ->
        val rows = (surface?.words as? Spannable)?.let { text -> text.getSpans(0, text.length, Row::class.java).filter { (it.look.kind as? PaintKind.Drawing)?.source == source }.map { Span(text.getSpanStart(it), text.getSpanEnd(it)) } }.orEmpty()
        if (rows.isEmpty()) return@drawn
        val lines = rows.flatMap(draft::paintedLines)
        surface?.restyle { styler.lay(lines, it, openAt) }
        surface?.redraw()
    }

    /** 正打着要挑的，列出来。代码、账号、文档属性里写的不算。 */
    private fun noteChoosing(select: Span) {
        val words = surface?.words ?: return
        val isPlain = when ((words as? Spannable)?.look(words.line(select.start).start)?.block) {
            LineLook.Block.Code, LineLook.Block.Credential, LineLook.Block.Front -> false
            else -> true
        }
        choosing.note(words, select, fresh, isWriting && isPlain)
    }

    // endregion

    // region 图和手写

    /** 图改过了，重新取一遍。 */
    fun refreshPictures() {
        pictures.forget()
        redo()
    }

    /** 先把文件放好，再在光标那里写上一行。附件放在这一篇旁边，引用照相对路径写，换别的软件打开也看得到。 */
    suspend fun attach(bytes: ByteArray, name: String, folder: String, isPicture: Boolean = true): String {
        val path = model.library.attach(bytes, name, if (card.folder.isEmpty()) folder else "${card.folder}/$folder", card.place)
        press(TextKey.Insert(if (isPicture) Links.picture(path, card.path) else Links.file(path, card.path)))
        return path
    }

    // endregion

    // region 存

    /** 停笔一小会儿就存，一直不停笔也最多隔五秒。 */
    private fun scheduleSave() {
        turns++
        refreshState()
        if (!isWaiting) { isWaiting = true; model.tabs.keep(doc) }
        saveIn(rhythm.typed(SystemClock.uptimeMillis(), isComposing))
    }

    /** 有字还没写进文件。 */
    var isWaiting by mutableStateOf(last != null); private set

    private fun saveIn(millis: Long) {
        saving?.cancel()
        saving = scope.launch {
            delay(millis)
            // 存到一半不许被下一次打字取消。
            scope.launch { if (isLeft) close() else settle() }
        }
    }

    /** 有字没存，又不会自己存：标签上一直有个点，关的时候要问一句。 */
    val isUnsaved get() = isWaiting && !model.sight.savesItself

    override suspend fun settle() = if (model.sight.savesItself) save() else keepAside()

    /** 等人按存的，先留一份底稿：应用被系统收走了，重开还在。 */
    private suspend fun keepAside() = writing.withLock {
        rhythm.saved()
        val now = rescue
        // 又改回去了，就没有要存的。
        if (now.text == saved.text) return@withLock calm()
        if (now.text == aside) return@withLock
        try {
            model.library.rescue(now)
            aside = now.text
        } catch (trouble: Trouble) {
            model.tellOnce(trouble.message.orEmpty())
        }
    }

    /** 不要了，回到上次存的样子。 */
    suspend fun discard() = writing.withLock {
        saving?.cancel()
        finish()
        plan { draft.replace(saved.text) }?.let(::apply)
        calm()
        refreshState()
    }

    suspend fun save() = save(isQuiet = false)

    /** 一次只存一份，存的时候又写了字就接着再存。 */
    private suspend fun save(isQuiet: Boolean) = writing.withLock {
        rhythm.saved()
        try {
            while (draft.text != saved.text) {
                val text = draft.text
                when (val result = model.library.save(doc, text, saved.version, coding)) {
                    is SaveResult.Written -> saved = Saved(text, result.version)
                    is SaveResult.ChangedOnDisk -> {
                        if (isBusy) break
                        takeIn(result.text, result.version)
                    }
                }
            }
            if (draft.text == saved.text) calm()
        } catch (stop: CancellationException) {
            throw stop
        } catch (error: Exception) {
            isMisfit = (error as? Trouble)?.code == Trouble.Code.Unencodable
            return@withLock keep(error.message ?: "没存进去", isQuiet)
        }
        if (draft.text != saved.text && isBusy) scheduleSave()
    }

    /** 没存进去：整篇先留一份，再说是为什么。同一件事只说一次，之后只留着题目旁边的记号。 */
    private suspend fun keep(why: String, isQuiet: Boolean) {
        val now = try {
            val rescue = rescue
            model.library.rescue(rescue)
            aside = rescue.text
            why
        } catch (worse: Trouble) {
            "$why。${worse.message}"
        }
        // 搬家换过去的那一下，等等就好。
        if (card.place in model.moving) return saveIn(2_000)
        if (now != trouble && !isQuiet) {
            if (isMisfit) model.complain(now, AppModel.Remedy(TO_UTF8) { model.finish { recode(coding.copy(encoding = TextCodec.Encoding.UTF8)) } }) else model.trouble = now
        }
        trouble = now
        // 编码的事，等多久都好不了，要人来定。
        if (!isLocked && !isMisfit) saveIn(30_000)
    }

    /** 改存成别的编码、别的换行，马上写进文件。有字存不下就说清楚是哪一个，文件不动。 */
    suspend fun recode(new: Coding) {
        if (new == coding || isLocked) return
        writing.withLock {
            model.attempt {
                while (true) {
                    val text = draft.text
                    when (val result = model.library.save(doc, text, saved.version, new)) {
                        is SaveResult.Written -> {
                            coding = new
                            saved = Saved(text, result.version)
                            return@attempt calm()
                        }
                        is SaveResult.ChangedOnDisk -> takeIn(result.text, result.version)
                    }
                }
            }
        }
        if (draft.text != saved.text) scheduleSave()
    }

    /** 认错了编码，照人说的重新读。没存的字先存好；读不通就还是原来的样子。 */
    suspend fun reread(encoding: TextCodec.Encoding) {
        save()
        writing.withLock {
            if (draft.text != saved.text) return@withLock model.tellOnce("“${card.name}”还有没存的字，存好了再换编码")
            model.attempt {
                val fresh = model.library.reopen(doc, encoding)
                // 读的时候又写了字，这一份就不算。
                if (draft.text != saved.text) return@attempt
                coding = fresh.coding
                saved = Saved(fresh.text, fresh.version)
                titles.reset()
                plan { draft.replace(fresh.text) }?.let(::apply)
            }
        }
    }

    /** 存成了，留着的那份就不要了。 */
    private suspend fun calm() {
        isWaiting = false
        trouble = null
        isMisfit = false
        titles.touched()
        if (aside == null) return
        try {
            model.library.forgetRescue(doc)
            aside = null
        } catch (_: Trouble) {
            // 下次存好了再删。
        }
    }

    private val rescue get() = Rescue(card, draft.text, saved.text, saved.version)

    /** 照现在的样子在 [place] 里另存一份，返回新的那一篇。没存进去的字都在那一份里了，这一篇回到磁盘上的样子。 */
    suspend fun copy(place: PlaceID): DocCard {
        if (trouble == null) return model.library.create(place, "", card.file.removeSuffix(".md"), draft.text)
        val mine = rescue
        val copy = model.library.rebuild(mine, place)
        writing.withLock {
            // 另存的这会儿又写了字的，那一份里没有，不能跟着去掉。
            if (draft.text != mine.text) return@withLock
            plan { draft.replace(saved.text) }?.let(::apply)
            calm()
        }
        return copy
    }

    /** 正打着拼音，这时候把字换了，输入法就乱了。停下来一会儿就不算。 */
    private val isBusy get() = !isLeft && isComposing && SystemClock.uptimeMillis() - typedAt < 1500

    /** 别处改过这一篇，并进来。 */
    private suspend fun catchUp() {
        pictures.forget()
        while (isBusy) delay(300)
        writing.withLock {
            model.attempt {
                val fresh = model.library.open(doc, isQuiet = true)
                card = fresh.card
                coding = fresh.coding
                if (fresh.version != saved.version) takeIn(fresh.text, fresh.version)
            }
        }
        // 只是跟上了，没有要存的，就不算动过它。
        if (draft.text != saved.text) scheduleSave() else { calm(); refreshState() }
    }

    /** 两边改的合成一份。合不到一起，我写的留在这里，别处的另存一份，两份都在。 */
    private suspend fun takeIn(theirs: String, version: String) {
        when (val merged = Merge.text(saved.text, draft.text, theirs)) {
            is Merge.Result.Merged -> {
                saved = Saved(theirs, version)
                titles.reset()
                plan { draft.replace(merged.text) }?.let(::apply)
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
            // 大文件停久一点再数，不和打字抢。
            delay(if (draft.units.count > 1_000_000) 1_500 else 300)
            val text = draft.units.copy()
            val (isPlain, isFolding) = draft.isPlain to (code != null)
            val (folds, found, words) = withContext(Dispatchers.Default) {
                val job = currentCoroutineContext()
                val folds = if (isFolding) Folds.find(text, LineIndex(text), tongue(card)) { job.ensureActive() } else null
                var words = 0
                for (at in 0 until text.count) if (text[at].let { !it.isWhitespace() && !it.isLowSurrogate() }) words++
                Triple(folds, if (isPlain) emptyList() else analyze(text.string()).headings, words)
            }
            if (folds != null) code?.run {
                know(folds)
                if (folding.isNotEmpty()) { fold(folding.filterTo(HashSet()) { start -> folds.any { it.start == start } }); folding = emptyList() }
            }
            headings = found
            count = words
            titles.look()
        }
    }

    /** 大纲是照现在的字数出来的，不是正等着重数。 */
    internal val isOutlined get() = outlining?.isActive != true

    // endregion
}

/** 超过这么多字的不解析，只当一串字。 */
internal const val MOST_PAGE = 5_000_000

/** 成对、缩进、加注释、折叠照哪门语言来。 */
internal fun tongue(card: DocCard) = if (card.isDoc) "markdown" else card.file.substringAfterLast('.')

/** 存不下的时候给人的办法。 */
internal const val TO_UTF8 = "改存成 UTF-8"

/** 不在写的时候，光标哪里都不在。 */
private val nowhere = Span.at(-1)

/** 这一处原来的字，`range` 换成 `count` 个字以后到了哪里。 */
private fun Span.moved(range: Span, count: Int): Span {
    fun move(place: Int) = if (place >= range.end) place + count - range.length else minOf(place, range.start + count)
    return Span(move(start), move(end))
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
