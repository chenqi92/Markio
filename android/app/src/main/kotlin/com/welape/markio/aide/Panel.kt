package com.welape.markio.aide

import android.view.KeyEvent
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.asPaddingValues
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawing
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyListScope
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.BasicText
import androidx.compose.foundation.text.BasicTextField
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.text.selection.SelectionContainer
import androidx.compose.material3.Button
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateMapOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.rotate
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.input.key.onPreviewKeyEvent
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.platform.LocalClipboardManager
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.platform.LocalSoftwareKeyboardController
import androidx.compose.ui.semantics.LiveRegionMode
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.liveRegion
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.stateDescription
import androidx.compose.ui.text.AnnotatedString
import androidx.compose.ui.text.input.KeyboardCapitalization
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.compose.ui.viewinterop.AndroidView
import com.welape.markio.ai.About
import com.welape.markio.ai.Answer
import com.welape.markio.ai.Cite
import com.welape.markio.ai.How
import com.welape.markio.ai.Proposed
import com.welape.markio.ai.Question
import com.welape.markio.ai.Task
import com.welape.markio.design.Glyph
import com.welape.markio.design.Hairline
import com.welape.markio.design.Icon
import com.welape.markio.design.Use
import com.welape.markio.design.Voice
import com.welape.markio.design.Words
import com.welape.markio.design.digits
import com.welape.markio.design.look
import com.welape.markio.design.style
import com.welape.markio.editor.Goal
import com.welape.markio.editor.PageStyle
import com.welape.markio.find.Press
import com.welape.markio.find.Tool
import com.welape.markio.library.Proposal
import com.welape.markio.model.AppModel
import com.welape.markio.platform.browse
import com.welape.markio.model.editor
import com.welape.markio.shell.deskBottom

/** 宽屏右边那一栏多宽。正文一直看得见。 */
internal fun panelWidth(room: Dp) = (room * 0.4f).coerceIn(280.dp, 420.dp)

/** 问。手机上是一整页，宽屏上在右边一栏。 */
@Composable
fun Panel(model: AppModel, isPage: Boolean, modifier: Modifier = Modifier) {
    val aide = model.aide
    val now = look
    val safe = WindowInsets.safeDrawing.asPaddingValues()
    if (isPage) {
        val keyboard = LocalSoftwareKeyboardController.current
        val focus = LocalFocusManager.current
        // 底下那一页的键盘收起来，不盖着这一页。
        LaunchedEffect(Unit) { focus.clearFocus(true); keyboard?.hide() }
    }
    // 底下的正文不该再接到手指。不能写成能点的一整块，不然读屏的会把里面的字连成一条念。
    Column(modifier.background(now[Use.Page]).pointerInput(Unit) { detectTapGestures {} }.padding(top = if (isPage) safe.calculateTopPadding() else 0.dp, bottom = if (isPage) safe.calculateBottomPadding() else deskBottom())) {
        Top(aide, isPage)
        Told(aide.told)
        Hairline()
        BoxWithConstraints(Modifier.weight(1f).fillMaxWidth()) {
            val page = answerPage(maxWidth - EDGE * 2, model.sight.zoom)
            if (aide.rows.isEmpty() && aide.asking == null) Blank(model) else Talked(model, page)
        }
        if (aide.isReady) Asking(model)
    }
    if (aide.isListing) ChatsSheet(aide)
    if (aide.isAdding) AboutSheet(model)
}

/** 说完了的那一声。屏幕上不用写，看不见屏幕的人要听得到。 */
@Composable
internal fun Told(words: String) = Box(Modifier.size(1.dp).semantics { contentDescription = words; liveRegion = LiveRegionMode.Polite })

/** 回答排在多宽的地方，字比正文小一点。 */
@Composable
internal fun answerPage(width: Dp, zoom: Float): PageStyle {
    val now = look
    val density = LocalDensity.current
    return remember(now, width, density, zoom) { PageStyle(now, with(density) { (width + (AnswerView.SIDE * 2).dp).toPx() }, true, density.density, density.fontScale * zoom * SMALL) }
}

@Composable
private fun Top(aide: Aide, isPage: Boolean) = Row(Modifier.fillMaxWidth().height(54.dp).padding(horizontal = 6.dp), verticalAlignment = Alignment.CenterVertically) {
    if (isPage) Tool(Glyph.Back, "返回") { aide.put(false) }
    Row(
        Modifier.weight(1f).clip(RoundedCornerShape(8.dp)).clickable(role = Role.Button, onClickLabel = "以前的对话") { aide.isListing = true }.heightIn(min = 44.dp).padding(horizontal = 8.dp),
        Arrangement.spacedBy(2.dp), Alignment.CenterVertically,
    ) {
        Words(aide.asking?.takeIf { aide.chat.items.isEmpty() }?.text ?: aide.chat.title, style(Voice.Ui, 15.5f, 600), Modifier.weight(1f, fill = false))
        Icon(Glyph.Down, use = Use.Ink3, size = 18.dp)
    }
    aide.modelName?.let { name ->
        Box(Modifier.widthIn(max = 124.dp).clip(RoundedCornerShape(8.dp)).clickable(role = Role.Button, onClickLabel = "换模型") { aide.isChoosing = true }.heightIn(min = 44.dp).padding(horizontal = 8.dp), Alignment.Center) {
            Words(name, style(Voice.Ui, 13f, use = Use.Ink2), keepsTail = true)
        }
    }
    Tool(Glyph.Add, "新的对话", aide.chat.items.isNotEmpty() || aide.isBusy) { aide.fresh() }
    if (!isPage) Tool(Glyph.Close, "收起") { aide.put(false) }
}

/** 还没说过话的时候：没选好就去选，选好了列出能对这一篇做的几件。 */
@OptIn(ExperimentalLayoutApi::class)
@Composable
private fun Blank(model: AppModel) = Column(Modifier.fillMaxSize().padding(EDGE), Arrangement.spacedBy(16.dp, Alignment.CenterVertically), Alignment.CenterHorizontally) {
    val aide = model.aide
    if (!aide.isReady) {
        Icon(Glyph.Chat, use = Use.Ink3, size = 40.dp)
        Words("先选一个模型", style(Voice.Ui, 16f, 500, Use.Ink2))
        Button({ aide.isChoosing = true }) { Text("选模型") }
        return@Column
    }
    val editor = model.editor ?: return@Column Icon(Glyph.Chat, use = Use.Ink3, size = 40.dp)
    FlowRow(Modifier.widthIn(max = 460.dp), Arrangement.spacedBy(8.dp, Alignment.CenterHorizontally), Arrangement.spacedBy(8.dp)) {
        for (task in aide.tasks(editor)) Press(task.name, !aide.isBusy) { if (task.on == Task.On.PAGE) aide.ask(task) else aide.start(task, editor) }
    }
}

// region 说过的话

/** 从下往上摆：新来的字自己把前面的顶上去，正往回翻着看的时候不会被拽走。 */
@Composable
private fun Talked(model: AppModel, page: PageStyle) {
    val aide = model.aide
    val list = rememberLazyListState()
    val open = remember(aide.chat.id) { mutableStateMapOf<String, Boolean>() }
    val context = LocalContext.current
    val live = aide.live
    val asking = aide.asking
    val rows = aide.shown
    // 又问了一句，回到最底下。
    LaunchedEffect(asking) { if (asking != null) list.scrollToItem(0) }
    fun follow(goal: Goal, answer: Answer?) = aide.follow(goal, answer) { model.act { context.browse(it) } }
    LazyColumn(Modifier.fillMaxSize(), list, PaddingValues(horizontal = EDGE, vertical = 12.dp), reverseLayout = true, verticalArrangement = Arrangement.Top) {
        item("末尾", "末尾") { Spacer(Modifier.height(4.dp)) }
        if (asking != null) {
            val at = rows.size
            item("$at:完", "忙") { if (live == null || live.parts.isEmpty() && !live.isThinking) Waiting() else Spacer(Modifier.height(1.dp)) }
            if (live != null) {
                parts(at, live.parts, page, model, isGrowing = true) { follow(it, null) }
                steps(at, live.steps, true) {}
                thoughts(at, live.hasThought, live.isThinking, live.seconds, live.thoughts, live.isUnfolded) { live.isUnfolded = !live.isUnfolded }
            }
            item("$at:问", "问") { Asked(asking) }
        }
        for (at in rows.indices.reversed()) {
            val one = rows[at]
            val answer = one.exchange.answer
            if (at == rows.lastIndex && at > 0) item("一共", "一共") { Words("一共 ${usage(aide.chat.read, aide.chat.wrote)}", digits(12.5f), Modifier.padding(top = 10.dp)) }
            item("$at:完", "完") { Ended(aide, one, at == rows.lastIndex) }
            if (one.cites.isNotEmpty()) item("$at:出处", "出处") { Cites(one) { aide.jump(it) } }
            for (index in one.changes.indices.reversed()) item("$at:改$index", "改") { Change(aide, one, index) }
            parts(at, one.parts, page, model, isGrowing = false) { follow(it, answer) }
            steps(at, answer.steps, open["$at:步"] == true) { open["$at:步"] = open["$at:步"] != true }
            thoughts(at, answer.thinking.isNotBlank(), false, answer.seconds, one.thoughts, open["$at:想"] == true) { open["$at:想"] = open["$at:想"] != true }
            item("$at:问", "问") { Asked(one.exchange.question) }
        }
    }
}

private fun LazyListScope.parts(at: Int, parts: List<String>, page: PageStyle, model: AppModel, isGrowing: Boolean, follow: (Goal) -> Unit) {
    for (index in parts.indices.reversed()) item("$at:答$index", "答") { Part(parts[index], page, model, isGrowing && index == parts.lastIndex, follow) }
}

/** 排好的一截。 */
@Composable
internal fun Part(text: String, page: PageStyle, model: AppModel, isGrowing: Boolean, follow: (Goal) -> Unit) =
    AndroidView({ AnswerView(it, model.diagrams) }, Modifier.fillMaxWidth().padding(vertical = 3.dp), onReset = {}) {
        it.follow = follow
        it.show(text, page, isGrowing)
    }

private fun LazyListScope.steps(at: Int, steps: List<String>, isOpen: Boolean, toggle: () -> Unit) {
    if (steps.isEmpty()) return
    if (isOpen) for (index in steps.indices.reversed()) item("$at:步$index", "步") { Words(steps[index], style(Voice.Ui, 13.5f, use = Use.Ink2), Modifier.padding(vertical = 3.dp), lines = 2) }
    item("$at:步", "折") { Fold("翻了 ${steps.size} 次", isOpen, toggle) }
}

private fun LazyListScope.thoughts(at: Int, hasThought: Boolean, isThinking: Boolean, seconds: Int, thoughts: List<String>, isOpen: Boolean, toggle: () -> Unit) {
    if (!hasThought) return
    if (isOpen) for (index in thoughts.indices.reversed()) item("$at:想$index", "想") { SelectionContainer { BasicText(thoughts[index], Modifier.padding(vertical = 3.dp), style(Voice.Ui, 13.5f, use = Use.Ink2, leading = 1.55f)) } }
    item("$at:想", "折") { Fold(if (isThinking) "正在想，$seconds 秒" else "想了 ${seconds.coerceAtLeast(1)} 秒", isOpen, toggle) }
}

/** 收着的一行，点开看。 */
@Composable
private fun Fold(name: String, isOpen: Boolean, toggle: () -> Unit) = Row(
    Modifier.clip(RoundedCornerShape(8.dp)).clickable(role = Role.Button, onClick = toggle).semantics { stateDescription = if (isOpen) "展开着" else "收着" }.heightIn(min = 40.dp).padding(end = 8.dp),
    Arrangement.spacedBy(2.dp), Alignment.CenterVertically,
) {
    Icon(Glyph.Next, Modifier.rotate(if (isOpen) 90f else 0f), Use.Ink3, 18.dp)
    Words(name, digits(13.5f, Use.Ink2))
}

@Composable
private fun Waiting() = Box(Modifier.heightIn(min = 40.dp).semantics { contentDescription = "正在等回答"; liveRegion = LiveRegionMode.Polite }, Alignment.CenterStart) { CircularProgressIndicator(Modifier.size(16.dp), look[Use.Ink3], 2.dp) }

@Composable
private fun Asked(question: Question) = Column(Modifier.fillMaxWidth().padding(top = 18.dp, bottom = 8.dp), Arrangement.spacedBy(5.dp), Alignment.End) {
    val now = look
    if (question.about.isNotEmpty()) Words(question.about.joinToString("、"), style(Voice.Ui, 12.5f, use = Use.Ink3), Modifier.padding(start = 40.dp), lines = 2)
    SelectionContainer(Modifier.padding(start = 40.dp).background(now[Use.Sunk], RoundedCornerShape(now.skin.shape.radiusLarge.coerceIn(8.dp, 16.dp))).padding(horizontal = 14.dp, vertical = 9.dp)) {
        BasicText(question.text, style = style(Voice.Ui, 15.5f, leading = 1.5f))
    }
    val notes = listOfNotNull(
        "有 ${question.hidden} 处没发".takeIf { question.hidden > 0 }, "后面 ${"%,d".format(question.unseen)} 字没给它看".takeIf { question.unseen > 0 }, "前面 ${question.dropped} 句没带上".takeIf { question.dropped > 0 },
    )
    if (notes.isNotEmpty()) Words(notes.joinToString("，"), style(Voice.Ui, 13f, use = Use.Need), lines = 2)
}

/** 怎么停的，能再做什么。 */
internal fun ending(answer: Answer, canGoOn: Boolean = false): Pair<String, String?>? = when (answer.how) {
    How.LONG -> "太长，到这里断了" to if (canGoOn) "接着说" else "重来"
    How.REFUSED -> "这一段它不肯答" to null
    How.FAILED -> (answer.failure?.say ?: "没做成") to "再试"
    How.CUT -> (answer.failure?.say ?: "连接断了") to "再试"
    else -> null
}

internal fun usage(read: Int, wrote: Int) = "读 %,d 写 %,d".format(read, wrote)

@OptIn(ExperimentalLayoutApi::class)
@Composable
private fun Ended(aide: Aide, one: Laid, isLast: Boolean) = Column(Modifier.fillMaxWidth(), Arrangement.spacedBy(6.dp)) {
    val answer = one.exchange.answer
    val notes = listOfNotNull("有 ${answer.hidden} 处没发".takeIf { answer.hidden > 0 }, one.exchange.question.bare.let { "太长，前面 $it 次附着的正文没带上".takeIf { _ -> it > 0 } })
    for (note in notes) Words(note, style(Voice.Ui, 13f, use = Use.Need), Modifier.padding(top = 4.dp), lines = 2)
    ending(answer, one.exchange.canGoOn)?.let { (words, next) ->
        Row(Modifier.padding(top = 6.dp), Arrangement.spacedBy(10.dp), Alignment.CenterVertically) {
            Column(Modifier.weight(1f, fill = false)) {
                Words(words, style(Voice.Ui, 14f, 500, if (answer.how == How.FAILED) Use.Bad else Use.Need), lines = 3)
                answer.failure?.more?.let { Words(it, style(Voice.Ui, 12.5f, use = Use.Ink3), lines = 4) }
            }
            if (next != null && isLast) Press(next, !aide.isBusy) { if (one.exchange.canGoOn) aide.goOn() else aide.redo(one.exchange) }
        }
    }
    @Suppress("DEPRECATION") val board = LocalClipboardManager.current
    FlowRow(itemVerticalAlignment = Alignment.CenterVertically) {
        @Composable fun Do(name: String, isOn: Boolean = true, act: () -> Unit) = Box(
            Modifier.heightIn(min = 44.dp).clip(RoundedCornerShape(8.dp)).clickable(enabled = isOn, role = Role.Button, onClick = act).alpha(if (isOn) 1f else 0.4f).padding(end = 14.dp), Alignment.Center,
        ) { Words(name, style(Voice.Ui, 13.5f, 500, Use.Accent)) }
        if (answer.text.isNotBlank()) {
            Do("拷贝") { board.setText(AnnotatedString(aide.plain(answer))) }
            if (aide.canInsert) Do(if (aide.placed === answer) "放好了" else "放到光标处") { aide.insert(answer) }
            Do("存成新的一篇", !aide.isStoring) { aide.saveAsNote(one.exchange) }
        }
        Do("重来", !aide.isBusy) { aide.redo(one.exchange) }
        if (answer.read + answer.wrote > 0) Words(usage(answer.read, answer.wrote), digits(12.5f), Modifier.padding(start = 4.dp))
    }
}

/** 用到了哪几段，写在回答下面，手指也好点。 */
@Composable
private fun Cites(one: Laid, jump: (Cite) -> Unit) = Column(Modifier.fillMaxWidth().padding(top = 8.dp)) {
    for (cite in one.cites) Row(Modifier.fillMaxWidth().clip(RoundedCornerShape(8.dp)).clickable(role = Role.Button) { jump(cite) }.heightIn(min = 40.dp), Arrangement.spacedBy(8.dp), Alignment.CenterVertically) {
        Words("${cite.number}", digits(13f, Use.Link))
        Words(if (cite.section.isEmpty()) cite.name else "${cite.name} · ${cite.section}", style(Voice.Ui, 13.5f, use = Use.Ink2), Modifier.weight(1f))
    }
}

/** 它提出来的一处改动，点了头才写。 */
@OptIn(ExperimentalLayoutApi::class)
@Composable
private fun Change(aide: Aide, one: Laid, index: Int) {
    val now = look
    val (proposal, rows) = one.changes[index]
    val change = proposal.change
    val shape = RoundedCornerShape(now.skin.shape.radiusLarge.coerceIn(8.dp, 16.dp))
    var isWhole by remember(one, index) { mutableStateOf(false) }
    val waiting = one.changes.indices.filter { one.changes[it].first.state == Proposed.State.WAITING }
    val isWriting = aide.isWriting(one.exchange, index)
    Column(Modifier.fillMaxWidth().padding(vertical = 6.dp).border(1.dp, now[Use.Line], shape).padding(horizontal = 14.dp, vertical = 10.dp), Arrangement.spacedBy(6.dp)) {
        Row(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalAlignment = Alignment.CenterVertically) {
            Icon(if (change is Proposal.Create) Glyph.Add else Glyph.Pen, use = Use.Ink3, size = 18.dp)
            Words(change.path.removeSuffix(".md"), style(Voice.Ui, 14f, 600), Modifier.weight(1f), keepsTail = true)
        }
        for (row in if (isWhole) rows.take(MOST_ROWS) else rows.take(FEW_ROWS)) MarkedRow(row, Modifier.fillMaxWidth())
        if (!isWhole && rows.size > FEW_ROWS) Press("还有 ${rows.size - FEW_ROWS} 行") { isWhole = true }
        when (proposal.state) {
            Proposed.State.WAITING -> FlowRow(Modifier.padding(top = 4.dp), Arrangement.spacedBy(8.dp), Arrangement.spacedBy(8.dp)) {
                Press("写进去", !isWriting) { aide.accept(one.exchange, listOf(index)) }
                Press("不要", !isWriting, Use.Ink2) { aide.refuse(one.exchange, index) }
                if (waiting.size > 1 && index == waiting.last()) Press("${waiting.size} 处都写进去", !isWriting) { aide.accept(one.exchange, waiting) }
            }
            // 写到一半应用没了的，说不准写进去没有，让人自己看。
            Proposed.State.WRITING -> if (isWriting) Words("正在写", style(Voice.Ui, 13.5f, 500, Use.Ink2)) else Words("上次写到一半，先看看那一篇", style(Voice.Ui, 13.5f, 500, Use.Bad), lines = 3)
            Proposed.State.DONE -> Words("写好了", style(Voice.Ui, 13.5f, 500, Use.Ok))
            Proposed.State.REFUSED -> Words("没要", style(Voice.Ui, 13.5f, 500, Use.Ink3))
            Proposed.State.FAILED -> Words(proposal.why.ifEmpty { "没改成" }, style(Voice.Ui, 13.5f, 500, Use.Bad), lines = 3)
        }
    }
}

// endregion

// region 下面写字的地方

@Composable
private fun Asking(model: AppModel) = Column(Modifier.fillMaxWidth()) {
    val aide = model.aide
    val now = look
    Hairline()
    Row(Modifier.horizontalScroll(rememberScrollState()).padding(horizontal = 10.dp).padding(top = 6.dp), Arrangement.spacedBy(6.dp), Alignment.CenterVertically) {
        for (one in aide.about) Chip(if (one is About.Part) "选中的 ${one.range.length} 字" else if (one is About.Tag) "#${one.name}" else one.name, "不带 ${one.name}", Glyph.Close) { aide.drop(one) }
        Chip("", "带上别的", Glyph.Add) { aide.isAdding = true }
        Chip("自己翻笔记", if (aide.isRoaming) "自己翻笔记，开着" else "自己翻笔记，关着", null, aide.isRoaming) { aide.isRoaming = !aide.isRoaming }
    }
    Row(Modifier.padding(horizontal = 10.dp, vertical = 8.dp), Arrangement.spacedBy(8.dp), Alignment.Bottom) {
        val focus = remember { FocusRequester() }
        LaunchedEffect(aide.calls) { if (aide.calls > 0) focus.requestFocus() }
        Box(Modifier.weight(1f).heightIn(min = 46.dp).background(now[Use.Sunk], RoundedCornerShape(23.dp)).padding(horizontal = 16.dp, vertical = 11.dp), Alignment.CenterStart) {
            if (aide.words.isEmpty()) Words("问", style(Voice.Ui, 16f, use = Use.Ink3))
            BasicTextField(
                aide.words, { aide.words = it },
                Modifier.fillMaxWidth().focusRequester(focus).semantics { contentDescription = "要问的话" }.onPreviewKeyEvent {
                    val key = it.nativeKeyEvent
                    // 外接键盘的回车就是发，按着 Shift 是换行。
                    val isSend = (key.keyCode == KeyEvent.KEYCODE_ENTER || key.keyCode == KeyEvent.KEYCODE_NUMPAD_ENTER) && !key.isShiftPressed && key.flags and KeyEvent.FLAG_SOFT_KEYBOARD == 0
                    // 按住不放的，只算一次。
                    if (isSend && key.action == KeyEvent.ACTION_DOWN && key.repeatCount == 0) aide.ask()
                    isSend
                },
                textStyle = style(Voice.Ui, 16f, leading = 1.45f), maxLines = 6, cursorBrush = SolidColor(now[Use.Accent]), keyboardOptions = KeyboardOptions(KeyboardCapitalization.Sentences),
            )
        }
        val isOn = aide.isBusy || aide.words.isNotBlank()
        Box(
            Modifier.size(46.dp).clip(CircleShape).background(now[Use.Accent].copy(alpha = if (isOn) 1f else 0.35f)).clickable(enabled = isOn, role = Role.Button) { if (aide.isBusy) aide.stop() else aide.ask() }
                .semantics { contentDescription = if (aide.isBusy) "停" else "发" },
            Alignment.Center,
        ) { Icon(if (aide.isBusy) Glyph.Stop else Glyph.Send, use = Use.OnAccent, size = 22.dp) }
    }
}

/** 带着的一样，点一下拿掉。 */
@Composable
private fun Chip(name: String, label: String, glyph: Glyph?, isOn: Boolean = false, act: () -> Unit) {
    val now = look
    val shape = RoundedCornerShape(now.skin.shape.radius.coerceAtMost(16.dp))
    Box(Modifier.heightIn(min = 44.dp).clickable(remember { MutableInteractionSource() }, null, role = Role.Button, onClick = act).semantics(mergeDescendants = true) { contentDescription = label }, Alignment.Center) {
        Row(Modifier.height(32.dp).background(if (isOn) now[Use.Wash] else now[Use.Sunk], shape).padding(horizontal = 10.dp), Arrangement.spacedBy(5.dp), Alignment.CenterVertically) {
            if (name.isNotEmpty()) Words(name, style(Voice.Ui, 13.5f, 500, if (isOn) Use.WashInk else Use.Ink2), Modifier.widthIn(max = 190.dp))
            if (glyph != null) Icon(glyph, use = Use.Ink3, size = 16.dp)
        }
    }
}

// endregion

private val EDGE = 16.dp
private const val SMALL = 0.94f
private const val FEW_ROWS = 8
private const val MOST_ROWS = 400
