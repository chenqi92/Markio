package com.welape.markio.editor

import android.net.Uri
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.PickVisualMediaRequest
import androidx.activity.result.contract.ActivityResultContracts.PickVisualMedia
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.asPaddingValues
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawing
import androidx.compose.foundation.layout.width
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.runtime.snapshotFlow
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.layout.onSizeChanged
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LifecycleEventEffect
import com.welape.markio.aide.TaskCard
import com.welape.markio.design.Backdrop
import com.welape.markio.design.Glyph
import com.welape.markio.design.Motion
import com.welape.markio.design.Use
import com.welape.markio.design.behindGlass
import com.welape.markio.design.look
import com.welape.markio.design.rememberBackdrop
import com.welape.markio.docs.DocStatsDialog
import com.welape.markio.find.FindBar
import com.welape.markio.ink.InkPad
import com.welape.markio.library.DocCard
import com.welape.markio.library.DocID
import com.welape.markio.library.OpenedDoc
import com.welape.markio.library.Trouble
import com.welape.markio.math.MathLayout
import com.welape.markio.model.AppModel
import com.welape.markio.model.AppModel.Spot
import com.welape.markio.platform.askAgain
import com.welape.markio.platform.browse
import com.welape.markio.shell.Action
import com.welape.markio.shell.GlassButtons
import com.welape.markio.shell.LocalDesk
import com.welape.markio.shell.NameDialog
import com.welape.markio.shell.Over
import com.welape.markio.shell.deskBottom
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext

/** 打开一篇，读到了再显示。`back` 是空的就不画返回：旁边已经有列表了。 */
@Composable
fun EditorScreen(model: AppModel, id: DocID, back: (() -> Unit)?) {
    val now = look
    val density = LocalDensity.current
    var editor by remember(id) { mutableStateOf<Editor?>(null) }
    LaunchedEffect(id) {
        model.finished()
        // 刚回到上次那一篇的时候，先等资料库看看它还在不在。
        snapshotFlow { model.isLoaded }.first { it }
        // 上次关的时候连底稿都没留下的，还在手上。
        val kept = model.keeping.find(id) as? Editor
        val opened = if (kept != null) null else model.take(id) ?: return@LaunchedEffect
        editor = kept ?: Editor(model, opened!!, PageStyle(now, 360 * density.density, true, density.density, density.fontScale))
    }
    Box(Modifier.fillMaxSize().background(now[Use.Page])) { editor?.let { EditorBody(it, back) } }
    val opened = editor
    DisposableEffect(opened) {
        onDispose {
            opened ?: return@onDispose
            opened.rest()
            // 标签还开着的、有写好了还没放进去的，只是先放一边，撤销、光标都留着；别的收掉。
            model.finish {
                if (model.tabs[opened.doc] != null || opened.doing?.isHolding == true) opened.settle() else opened.close()
                // 字都存好了，攒着的这时候推。
                model.library.depart(opened.doc)
            }
        }
    }
}

/** 读一篇来写。读不来就退出去，不留一张空白的纸。 */
private suspend fun AppModel.take(id: DocID): OpenedDoc? {
    try {
        return library.open(id).also {
            if ('$' in it.text) withContext(Dispatchers.Default) { MathLayout.warm() }
            note(it.card)
            // 只凭编号打开的，到这里才知道叫什么。
            if (isDesk && doc == id && tabs[id] == null) tabs.open(it.card, null)
            files.loadRecents()
        }
    } catch (trouble: Trouble) {
        val address = files.recents.firstOrNull { it.id == id && it.place == null }?.path
        if (trouble.code == Trouble.Code.NoPermission && address != null) askAgain(trouble, address) else this.trouble = trouble.message
    }
    if (doc == id) doc = null
    return null
}

/** 正写着的这一屏上面还能盖什么。 */
private sealed interface Cover {
    data object History : Cover
    data object Rename : Cover
    data object Line : Cover
    data object Stats : Cover
    data object QueryBuilder : Cover
    data object RichBlocks : Cover
    data class BlockMenu(val place: Int) : Cover
    data class CodeLanguage(val place: Int) : Cover
    data class EditLink(val link: com.welape.markio.text.Link) : Cover
    data class ImageOpts(val target: String, val place: Int) : Cover
    data class PreviewGoal(val goal: Goal) : Cover

    /** 改第几个标题。 */
    data class Retitle(val heading: Int) : Cover

    /** 标题在正文里改好了，链接跟着改。 */
    data class Follow(val offer: Titles.Offer) : Cover

    /** `path` 是空的就是新的一张。 */
    data class Ink(val path: String?) : Cover

    /** 放大看，`place` 是它的原文从第几个字开始。 */
    data class Large(val exhibit: Exhibit, val place: Int) : Cover

    /** 同名的几篇，要翻到其中的哪里。 */
    data class Choose(val cards: List<DocCard>, val spot: Spot?) : Cover
}

@Composable
private fun EditorBody(editor: Editor, back: (() -> Unit)?) = BoxWithConstraints(Modifier.fillMaxSize()) {
    val now = look
    val model = editor.model
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    val backdrop = rememberBackdrop()
    var cover by remember { mutableStateOf<Cover?>(null) }
    var isMenu by remember { mutableStateOf(false) }
    var isState by remember { mutableStateOf(false) }
    val isNarrow = maxWidth < 600.dp
    // 一次拖来好几个的，照先后一个个放。
    val turn = remember { Mutex() }
    fun take(file: Uri) { scope.launch { turn.withLock { model.attempt { editor.attach(file, context.contentResolver) } } } }
    val picker = rememberLauncherForActivityResult(PickVisualMedia()) { it?.let(::take) }
    fun pick() = picker.launch(PickVisualMediaRequest(PickVisualMedia.ImageOnly))

    DisposableEffect(editor) {
        editor.follow = { goal -> scope.launch { cover = follow(goal, editor, context::browse) ?: cover } }
        editor.previewGoal = { goal -> cover = Cover.PreviewGoal(goal) }
        editor.openBlockMenu = { place -> cover = Cover.BlockMenu(place) }
        editor.editLink = { place -> editor.linkAt(place)?.let { cover = Cover.EditLink(it) } }
        editor.openImageOptions = { target, place -> cover = Cover.ImageOpts(target, place) }
        editor.choosing.reach = { extra ->
            when (extra) {
                FormatItem.Extra.Picture -> pick()
                FormatItem.Extra.Ink -> cover = Cover.Ink(null)
                FormatItem.Extra.Underline -> editor.toggleUnderline()
                FormatItem.Extra.QueryBuilder -> cover = Cover.QueryBuilder
            }
        }
        editor.write = { target -> scope.launch { model.attempt { model.library.locate(target, editor.doc) }?.let { cover = Cover.Ink(it) } } }
        editor.enlarge = { exhibit, place -> cover = Cover.Large(exhibit, place) }
        onDispose { }
    }
    // 切出去就存，不等那一会儿。
    LifecycleEventEffect(Lifecycle.Event.ON_PAUSE) { model.finish(editor::settle) }
    LaunchedEffect(editor, model.spot) {
        // 正在退场的那一篇也还在这里，别让它把话接了去。
        if (model.doc != editor.doc) return@LaunchedEffect
        editor.reveal(model.spot ?: return@LaunchedEffect)
        model.spot = null
    }
    LaunchedEffect(editor, model.docs, model.find(editor.doc)) { model.find(editor.doc)?.let(editor::note) }
    LaunchedEffect(editor, model.historyOf) {
        if (model.historyOf != editor.doc) return@LaunchedEffect
        model.historyOf = null
        cover = Cover.History
    }
    LaunchedEffect(editor, model.ask) {
        cover = when (model.ask) {
            AppModel.Ask.Line -> Cover.Line
            AppModel.Ask.History -> Cover.History
            AppModel.Ask.Rename -> Cover.Rename
            AppModel.Ask.Retitle -> editor.heading.takeIf { it >= 0 }?.let(Cover::Retitle)
            AppModel.Ask.Stats -> Cover.Stats
            AppModel.Ask.QueryBuilder -> Cover.QueryBuilder
            AppModel.Ask.RichBlocks -> Cover.RichBlocks
            null -> return@LaunchedEffect
        }
        model.ask = null
    }

    val safe = WindowInsets.safeDrawing.asPaddingValues()
    // 平板上面是标签页，顶上不用再让。
    val top = if (back == null) 0.dp else safe.calculateTopPadding()
    val bottom = if (LocalDesk.current) deskBottom() else safe.calculateBottomPadding()
    val density = LocalDensity.current
    var finder by remember { mutableIntStateOf(0) }
    var propsHeight by remember { mutableIntStateOf(0) }
    var asking by remember { mutableIntStateOf(0) }
    val finding = editor.finding
    val showsProps = editor.mode != ViewMode.Code && editor.card.isDoc
    val covered = with(density) { (top + BAR).roundToPx() + (if (finding.isShown) finder else 0) + (if (showsProps) propsHeight else 0) to (bottom + if (editor.isActive) 68.dp else 0.dp).roundToPx() }
    // 卡片浮上来，正改着的那一段还要看得见。
    val doing = editor.doing
    LaunchedEffect(doing) { if (doing != null) { delay(120); editor.bring(doing.place) } }
    // 卡片再长也留一半给正文。
    val most = ((maxHeight - top - bottom) * 0.5f).coerceIn(180.dp, 420.dp)
    val hasSide = !isNarrow && model.showsOutline
    Box(Modifier.fillMaxSize().padding(end = if (hasSide) SIDE else 0.dp)) {
        Box(Modifier.fillMaxSize().behindGlass(backdrop).background(now[Use.Page])) {
            Sides(editor, covered, if (editor.titles.offer == null && doing == null) 0 else asking, model.sight.zoom, model.sight.isWrapped, model.sight.showsBlanks, ::take)
        }
        // 字滑到状态栏底下时淡下去，不和时间叠在一起。
        val paper = now[Use.Page]
        Spacer(Modifier.fillMaxWidth().height(top + 14.dp).background(Brush.verticalGradient(0f to paper, 0.6f to paper.copy(alpha = 0.9f), 1f to paper.copy(alpha = 0f))))
        if (finding.isShown) FindBar(finding, editor.isLocked, isNarrow, Modifier.padding(top = top + BAR).onSizeChanged { finder = it.height })
        if (showsProps) {
            Box(Modifier.padding(top = top + BAR + with(density) { (if (finding.isShown) finder else 0).toDp() }).onSizeChanged { propsHeight = it.height }) {
                FrontMatterPropsBar(editor)
            }
        }
        Row(Modifier.fillMaxWidth().padding(top = top).height(BAR).padding(horizontal = 16.dp), Arrangement.SpaceBetween, Alignment.CenterVertically) {
            if (back == null) Spacer(Modifier) else GlassButtons(backdrop, Modifier, Action(Glyph.Back, "返回", back))
            Row(horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                if (!isNarrow && editor.modes.size > 1) GlassButtons(backdrop, Modifier, *editor.modes.map { mode -> Action(mode.glyph, mode.title, true, if (editor.mode == mode) Use.Accent else Use.BarInk) { editor.turn(mode) } }.toTypedArray())
                Box {
                    // 没存进去、锁着的时候才有。
                    val state = when {
                        editor.trouble != null -> Action(Glyph.Trouble, "没存进去", true, Use.Bad) { isState = true }
                        editor.isLocked -> Action(Glyph.Locked, "只看不改") { isState = true }
                        else -> null
                    }
                    val unsaved = if (editor.isUnsaved && state == null) Action(Glyph.Check, "存", true, Use.Accent) { model.finish(editor::save) } else null
                    val richBtn = if (hasRichBlocks(editor.draft.text)) Action(Glyph.All, "嵌入与查询") { cover = Cover.RichBlocks } else null
                    val ask = if (model.aide.isReady) Action(Glyph.Chat, "问", true, if (model.isDesk && model.aide.isOpen) Use.Accent else Use.BarInk) { model.aide.put(!model.aide.isOpen) } else null
                    GlassButtons(backdrop, Modifier, *listOfNotNull(state, unsaved, richBtn, ask, Action(Glyph.Outline, "大纲和链接") { model.toggleOutline(isNarrow) }, Action(Glyph.More, "更多") { isMenu = true }).toTypedArray())
                    StateMenu(editor, isState && state != null) { isState = false }
                    EditorMenu(editor, isMenu, isNarrow, { isMenu = false }, ::pick, { cover = Cover.Ink(null) }, { cover = Cover.History }, { cover = Cover.Rename }) { cover = Cover.Line }
                }
            }
        }
        WritingBars(editor, backdrop, isNarrow, most, Modifier.padding(bottom = bottom), ::pick, { cover = Cover.Ink(null) }, { asking = it }, { cover = Cover.Follow(it) }) { cover = Cover.Line }
    }
    if (!isNarrow) OfferList(editor, covered.first, covered.second)
    if (hasSide) Row(Modifier.align(Alignment.TopEnd).width(SIDE).fillMaxHeight()) {
        Spacer(Modifier.width(1.dp).fillMaxHeight().background(now[Use.Line]))
        SidePane(editor, Modifier.fillMaxSize()) { cover = Cover.Retitle(it) }
    }

    val close = { cover = null }
    if (isNarrow && model.showsPhoneOutline) SideSheet(editor, { model.showsPhoneOutline = false; cover = Cover.Retitle(it) }) { model.showsPhoneOutline = false }
    when (val open = cover) {
        null -> Unit
        Cover.History -> HistorySheet(editor, close)
        Cover.Rename -> NameDialog("改名", editor.card.stem, close) { model.rename(editor.card, it) }
        Cover.Line -> LineDialog(editor, close)
        Cover.Stats -> DocStatsDialog(editor, close)
        Cover.QueryBuilder -> QueryBuilderDialog(editor, close)
        Cover.RichBlocks -> DocRichBlocksSheet(editor, close)
        is Cover.BlockMenu -> BlockActionSheet(editor, open.place, { cover = Cover.CodeLanguage(open.place) }, close)
        is Cover.CodeLanguage -> CodeLanguageDialog(editor, open.place, close)
        is Cover.EditLink -> LinkEditDialog(editor, open.link, close)
        is Cover.ImageOpts -> ImageOptionsDialog(editor, open.target, open.place, close)
        is Cover.PreviewGoal -> WikilinkPreviewDialog(editor, open.goal, close)
        is Cover.Retitle -> RetitleSheet(editor, open.heading, null, close)
        is Cover.Follow -> RetitleSheet(editor, open.offer.at, open.offer, close)
        is Cover.Ink -> Over { InkPad(editor, open.path, close) }
        is Cover.Large -> Over { CloseupPage(editor, open.exhibit, open.place, close) }
        is Cover.Choose -> AlertDialog(
            close, { TextButton(close) { Text("取消") } }, title = { Text("有几篇都叫这个名字") },
            text = { Column { for (card in open.cards) TextButton({ close(); model.show(card.id, open.spot) }) { Text(card.path) } } },
        )
    }
}

private val ViewMode.glyph get() = when (this) { ViewMode.Code -> Glyph.Code; ViewMode.Both -> Glyph.Both; ViewMode.Page -> Glyph.Text }

/** 键盘上面浮着的：格式条，正打着双链时再加一条名字，改了标题时问一句，`asking` 听它有多高。 */
@Composable
private fun WritingBars(editor: Editor, backdrop: Backdrop, isNarrow: Boolean, most: Dp, modifier: Modifier, pick: () -> Unit, ink: () -> Unit, asking: (Int) -> Unit, follow: (Titles.Offer) -> Unit, line: () -> Unit) = Box(Modifier.fillMaxSize(), Alignment.BottomCenter) {
    Column(modifier, horizontalAlignment = Alignment.CenterHorizontally) {
        val doing = editor.doing
        if (doing != null) Box(Modifier.onSizeChanged { asking(it.height) }.padding(start = 12.dp, end = 12.dp, top = 8.dp, bottom = if (editor.isActive) 0.dp else 8.dp)) { TaskCard(doing, most) }
        else editor.titles.offer?.let { offer -> Box(Modifier.onSizeChanged { asking(it.height) }.padding(start = 12.dp, end = 12.dp, top = 8.dp, bottom = if (editor.isActive) 0.dp else 8.dp)) { TitleOffer(offer, { follow(offer) }, editor.titles::forget) } }
        AnimatedVisibility(editor.isActive, enter = Motion.enterVertical(), exit = Motion.exitVertical()) {
            Column(Modifier.padding(horizontal = 12.dp, vertical = 8.dp), Arrangement.spacedBy(6.dp)) {
                if (isNarrow) OfferStrip(editor.choosing, backdrop)
                FormatBar(editor, backdrop, pick, ink, line)
            }
        }
    }
}

/** 点了链接：站外的交给浏览器，站内的翻过去。同名的有几篇就返回让人挑的那一页。 */
private suspend fun follow(goal: Goal, editor: Editor, browse: (String) -> Unit): Cover? {
    val model = editor.model
    if (goal.isExternal) return null.also { model.attempt { browse(goal.target) } }
    val spot = goal.anchor?.let(Spot::Heading)
    if (goal.target.isEmpty()) return null.also { spot?.let(editor::reveal) }
    val cards = model.attempt { model.library.follow(goal.target, editor.doc) } ?: return null
    when (cards.size) {
        0 -> model.trouble = "找不到“${goal.target}”"
        1 -> model.show(cards[0].id, spot)
        else -> return Cover.Choose(cards, spot)
    }
    return null
}

private val BAR = 62.dp
private val SIDE = 270.dp
