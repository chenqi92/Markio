package com.welape.markio.editor

import android.content.Intent
import android.net.Uri
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.PickVisualMediaRequest
import androidx.activity.result.contract.ActivityResultContracts.PickVisualMedia
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.slideInVertically
import androidx.compose.animation.slideOutVertically
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.asPaddingValues
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawing
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.unit.dp
import androidx.compose.ui.viewinterop.AndroidView
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LifecycleEventEffect
import com.welape.markio.design.Backdrop
import com.welape.markio.design.Glyph
import com.welape.markio.design.Use
import com.welape.markio.design.behindGlass
import com.welape.markio.design.look
import com.welape.markio.design.rememberBackdrop
import com.welape.markio.ink.InkPad
import com.welape.markio.library.DocCard
import com.welape.markio.library.DocID
import com.welape.markio.model.AppModel
import com.welape.markio.shell.Action
import com.welape.markio.shell.GlassButtons
import com.welape.markio.shell.NameDialog
import com.welape.markio.shell.Over
import kotlinx.coroutines.launch

/** 打开一篇，读到了再显示。`back` 是空的就不画返回：旁边已经有列表了。 */
@Composable
fun EditorScreen(model: AppModel, id: DocID, back: (() -> Unit)?) {
    val now = look
    val density = LocalDensity.current
    var editor by remember(id) { mutableStateOf<Editor?>(null) }
    LaunchedEffect(id) {
        model.finished()
        val opened = model.attempt { model.library.open(id) } ?: return@LaunchedEffect
        editor = Editor(model, opened, PageStyle(now, 360 * density.density, true, density.density, density.fontScale))
    }
    Box(Modifier.fillMaxSize().background(now[Use.Page])) { editor?.let { EditorBody(it, back) } }
    val opened = editor
    DisposableEffect(opened) { onDispose { opened?.let { model.finish(it::close) } } }
}

/** 正写着的这一屏上面还能盖什么。 */
private sealed interface Cover {
    data object Side : Cover
    data object History : Cover
    data object Rename : Cover

    /** `path` 是空的就是新的一张。 */
    data class Ink(val path: String?) : Cover
    data class Choose(val cards: List<DocCard>) : Cover
}

@Composable
private fun EditorBody(editor: Editor, back: (() -> Unit)?) {
    val now = look
    val model = editor.model
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    val backdrop = rememberBackdrop()
    var cover by remember { mutableStateOf<Cover?>(null) }
    var isMenu by remember { mutableStateOf(false) }
    fun take(image: Uri) { scope.launch { model.attempt { editor.attach(image, context.contentResolver) } } }
    val picker = rememberLauncherForActivityResult(PickVisualMedia()) { it?.let(::take) }
    fun pick() = picker.launch(PickVisualMediaRequest(PickVisualMedia.ImageOnly))

    DisposableEffect(editor) {
        editor.follow = { goal -> scope.launch { cover = follow(goal, editor) { context.startActivity(it) } ?: cover } }
        editor.write = { target -> scope.launch { model.attempt { model.library.locate(target, editor.doc) }?.let { cover = Cover.Ink(it) } } }
        onDispose { }
    }
    // 切出去就存，不等那一会儿。
    LifecycleEventEffect(Lifecycle.Event.ON_PAUSE) { model.finish(editor::save) }
    LaunchedEffect(editor, model.place) {
        editor.reveal(model.place ?: return@LaunchedEffect)
        model.place = null
    }

    LaunchedEffect(editor, model.docs) { model.card(editor.doc)?.let(editor::note) }

    val safe = WindowInsets.safeDrawing.asPaddingValues()
    val (top, bottom) = safe.calculateTopPadding() to safe.calculateBottomPadding()
    val density = LocalDensity.current
    val covered = with(density) { (top + BAR).roundToPx() to (bottom + if (editor.isWriting) 68.dp else 0.dp).roundToPx() }
    Box(Modifier.fillMaxSize().behindGlass(backdrop).background(now[Use.Page])) {
        AndroidView({ PageScroller(it, editor).apply { page.takeImage = ::take } }, Modifier.fillMaxSize()) { it.use(now, covered.first, covered.second) }
    }
    // 字滑到状态栏底下时淡下去，不和时间叠在一起。
    val paper = now[Use.Page]
    Spacer(Modifier.fillMaxWidth().height(top + 14.dp).background(Brush.verticalGradient(0f to paper, 0.6f to paper.copy(alpha = 0.9f), 1f to paper.copy(alpha = 0f))))
    Row(Modifier.fillMaxWidth().padding(top = top).height(BAR).padding(horizontal = 16.dp), Arrangement.SpaceBetween, Alignment.CenterVertically) {
        if (back == null) Spacer(Modifier) else GlassButtons(backdrop, Modifier, Action(Glyph.Back, "返回", back))
        Box {
            GlassButtons(backdrop, Modifier, Action(Glyph.Outline, "大纲和链接") { cover = Cover.Side }, Action(Glyph.More, "更多") { isMenu = true })
            EditorMenu(editor, isMenu, { isMenu = false }, ::pick, { cover = Cover.Ink(null) }, { cover = Cover.History }) { cover = Cover.Rename }
        }
    }
    WritingBars(editor, backdrop, Modifier.padding(bottom = bottom), ::pick) { cover = Cover.Ink(null) }

    val close = { cover = null }
    when (val open = cover) {
        null -> Unit
        Cover.Side -> SideSheet(editor, close)
        Cover.History -> HistorySheet(editor, close)
        Cover.Rename -> NameDialog("改名", editor.card.file.removeSuffix(".md"), close) { model.rename(editor.card, it) }
        is Cover.Ink -> Over { InkPad(editor, open.path, close) }
        is Cover.Choose -> AlertDialog(
            close, { TextButton(close) { Text("取消") } }, title = { Text("有几篇都叫这个名字") },
            text = { Column { for (card in open.cards) TextButton({ close(); model.show(card.id) }) { Text(card.path) } } },
        )
    }
}

/** 键盘上面浮着的：格式条，正打着双链时再加一条名字。 */
@Composable
private fun WritingBars(editor: Editor, backdrop: Backdrop, modifier: Modifier, pick: () -> Unit, ink: () -> Unit) = Box(Modifier.fillMaxSize(), Alignment.BottomCenter) {
    AnimatedVisibility(editor.isWriting, modifier, enter = slideInVertically { it } + fadeIn(), exit = slideOutVertically { it } + fadeOut()) {
        Column(Modifier.padding(horizontal = 12.dp, vertical = 8.dp), Arrangement.spacedBy(6.dp)) {
            editor.linking?.let { LinkSuggest(editor, it, backdrop) }
            FormatBar(editor, backdrop, pick, ink)
        }
    }
}

/** 点了链接：站外的交给浏览器，站内的翻过去。同名的有几篇就返回让人挑的那一页。 */
private suspend fun follow(goal: Goal, editor: Editor, start: (Intent) -> Unit): Cover? {
    val model = editor.model
    if (goal.isExternal) return null.also { model.attempt { start(Intent(Intent.ACTION_VIEW, Uri.parse(goal.target))) } }
    if (goal.target.isEmpty()) return null.also { editor.reveal(goal.anchor) }
    val cards = model.attempt { model.library.follow(goal.target, editor.doc) } ?: return null
    when (cards.size) {
        0 -> model.trouble = "找不到“${goal.target}”"
        1 -> model.show(cards[0].id)
        else -> return Cover.Choose(cards)
    }
    return null
}

private val BAR = 62.dp
