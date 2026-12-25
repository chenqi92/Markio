package com.welape.markio.side

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.text.BasicText
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.DropdownMenu
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.rotate
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.stateDescription
import androidx.compose.ui.text.AnnotatedString
import androidx.compose.ui.text.SpanStyle
import androidx.compose.ui.text.buildAnnotatedString
import androidx.compose.ui.text.style.TextDecoration
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.text.withStyle
import androidx.compose.ui.unit.dp
import com.welape.markio.aide.Quotes
import com.welape.markio.aide.quotesFor
import com.welape.markio.design.Glyph
import com.welape.markio.design.Icon
import com.welape.markio.design.Look
import com.welape.markio.design.Motion
import com.welape.markio.design.Use
import com.welape.markio.design.Voice
import com.welape.markio.design.Words
import com.welape.markio.design.digits
import com.welape.markio.design.look
import com.welape.markio.design.style
import com.welape.markio.docs.glyph
import com.welape.markio.find.FindField
import com.welape.markio.find.Press
import com.welape.markio.find.QueryOptions
import com.welape.markio.find.Sweep
import com.welape.markio.find.Tool
import com.welape.markio.library.FileNode
import com.welape.markio.library.ReplaceReport
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.rememberScrollState
import com.welape.markio.model.AppModel
import com.welape.markio.model.folder
import com.welape.markio.model.name
import com.welape.markio.model.savedSearches
import com.welape.markio.model.toggleSavedSearch
import com.welape.markio.shell.Choice
import com.welape.markio.shell.Split

private val INKS = Triple(Use.SideWash, Use.SideWashInk, Use.SideInk2)
private val FIELD = Triple(Use.Page, Use.SideLine, Use.Ink)

/** 在很多文件里找和换。 */
@Composable
internal fun SearchPane(model: AppModel) {
    val sweep = model.side.sweep
    val focus = remember { FocusRequester() }
    LaunchedEffect(model.side.searching) { focus.requestFocus() }
    fun go(isBack: Boolean) { if (sweep.files.isEmpty()) sweep.look(isAgain = true) else sweep.walk(if (isBack) -1 else 1) }
    Column(Modifier.fillMaxSize()) {
        Column(Modifier.padding(horizontal = 10.dp).padding(bottom = 6.dp), Arrangement.spacedBy(6.dp)) {
            FindField("在文件里查找", sweep.query.words, { sweep.query = sweep.query.copy(words = it) }, Modifier.fillMaxWidth().focusRequester(focus), model.side.searching, ::go, {}, FIELD) {
                QueryOptions(sweep.query, Use.SideWash, Use.SideWashInk, Use.Ink2) { sweep.query = it }
            }
            if (sweep.isReplacing) FindField("换成", sweep.filler, { sweep.filler = it }, Modifier.fillMaxWidth(), 0, {}, {}, FIELD) {}
            if (sweep.isFiltering) FindField("*.md, 日记/**, !归档/**", sweep.glob, { sweep.glob = it }, Modifier.fillMaxWidth(), 0, {}, {}, FIELD) {}
            Row(verticalAlignment = Alignment.CenterVertically) {
                Box(Modifier.weight(1f)) { Reaches(model) }
                val qWords = sweep.query.words.trim()
                if (qWords.isNotEmpty()) {
                    val saved = qWords in model.savedSearches
                    Tool(if (saved) Glyph.Starred else Glyph.Star, if (saved) "取消存搜索" else "存下这次搜索", isPicked = saved, inks = INKS) {
                        model.toggleSavedSearch(qWords)
                    }
                }
                Tool(Glyph.Filter, "只看这些文件", isPicked = sweep.isFiltering, inks = INKS) { sweep.isFiltering = !sweep.isFiltering }
                Tool(Glyph.Replace, "替换", isPicked = sweep.isReplacing, inks = INKS) { sweep.isReplacing = !sweep.isReplacing }
            }
            if (sweep.query.words.isBlank() && model.savedSearches.isNotEmpty()) {
                Row(Modifier.fillMaxWidth().horizontalScroll(rememberScrollState()), Arrangement.spacedBy(6.dp)) {
                    for (savedQ in model.savedSearches) {
                        Box(
                            Modifier.clip(SHAPE)
                                .background(look[Use.SideWash])
                                .clickable { sweep.query = sweep.query.copy(words = savedQ) }
                                .padding(horizontal = 9.dp, vertical = 5.dp),
                        ) {
                            Words(savedQ, style(Voice.Ui, 12.5f, 500, Use.SideWashInk))
                        }
                    }
                }
            }
        }
        val report = sweep.report
        val quotes = quotesFor(model, if (report == null && !sweep.isReplacing && !sweep.query.isRegex) sweep.query.words else "")
        if (report == null && !sweep.isReplacing && !sweep.query.isRegex) Quotes(model, sweep.query.words, quotes, 16.dp, Use.SideInk, Use.SideInk2, Use.SideWash)
        if (report != null) ReportBox(sweep, report) else if (sweep.query.words.isNotEmpty() && !(quotes.isNotEmpty() && sweep.isDone && sweep.count == 0 && sweep.failure == null)) Summary(sweep)
        val list = rememberLazyListState()
        LaunchedEffect(sweep.lead) {
            val at = sweep.rows.indexOfFirst { it.id == sweep.lead }
            val seen = list.layoutInfo.visibleItemsInfo
            if (at >= 0 && seen.isNotEmpty() && (at <= seen.first().index || at >= seen.last().index - 1)) Motion.scrollList(list, maxOf(0, at - 3))
        }
        LazyColumn(Modifier.weight(1f).fillMaxWidth(), list, PaddingValues(bottom = 24.dp)) { items(sweep.rows, { it.id }, { it::class }) { Found(model, sweep, it) } }
    }
}

/** 在哪里找。 */
@Composable
private fun Reaches(model: AppModel) {
    val sweep = model.side.sweep
    var isOpen by remember { mutableStateOf(false) }
    fun name(reach: Sweep.Reach) = when (reach) {
        Sweep.Reach.All -> "全部来源"
        is Sweep.Reach.OfPlace -> model.placeOf(reach.id)?.name ?: "全部来源"
        is Sweep.Reach.OfFolder -> reach.own.path
        Sweep.Reach.Tabs -> "开着的标签"
    }
    val now = sweep.reach
    Row(Modifier.clip(SHAPE).clickable(role = Role.Button) { isOpen = true }.semantics(mergeDescendants = true) { contentDescription = "在哪里找：${name(now)}" }.padding(horizontal = 6.dp).heightIn(min = 38.dp), Arrangement.spacedBy(3.dp), Alignment.CenterVertically) {
        Words(name(now), style(Voice.Ui, 13.5f, use = Use.SideInk2), Modifier.weight(1f, fill = false))
        Icon(Glyph.Down, use = Use.SideInk2, size = 16.dp)
    }
    DropdownMenu(isOpen, { isOpen = false }) {
        fun pick(reach: Sweep.Reach) { isOpen = false; sweep.reach = reach }
        Choice("全部来源", isOn = now == Sweep.Reach.All) { pick(Sweep.Reach.All) }
        for (place in model.places) Sweep.Reach.OfPlace(place.id).let { Choice(place.name, isOn = now == it) { pick(it) } }
        if (now is Sweep.Reach.OfFolder) Choice(now.own.path, isOn = true) { isOpen = false }
        Split()
        Choice("开着的标签", isOn = now == Sweep.Reach.Tabs) { pick(Sweep.Reach.Tabs) }
    }
}

@Composable
private fun Summary(sweep: Sweep) = Row(Modifier.fillMaxWidth().padding(horizontal = 16.dp).heightIn(min = 40.dp), Arrangement.spacedBy(8.dp), Alignment.CenterVertically) {
    val failure = sweep.failure
    val words = when {
        failure != null -> failure
        sweep.isWriting -> "正在替换"
        sweep.isPaused -> "太多了，先列 ${sweep.count} 处"
        sweep.count > 0 -> "${sweep.files.size} 个文件，${sweep.count} 处"
        sweep.isDone -> "没有找到"
        else -> ""
    }
    Words(words, style(Voice.Ui, 13f, use = if (failure == null) Use.SideInk2 else Use.Bad), Modifier.weight(1f), lines = 3)
    if (sweep.isRunning || sweep.isWriting) CircularProgressIndicator(Modifier.size(14.dp), look[Use.SideInk2], 2.dp)
    if (sweep.isWriting) Press("停") { sweep.halt() } else if (sweep.isPaused) Press("接着找") { sweep.more() } else if (sweep.isRunning && sweep.count > 0) Press("停") { sweep.stop() }
    if (sweep.isReplacing && !sweep.isWriting) Press("全部替换", sweep.canReplace) { sweep.replaceAll() }
}

/** 改完了说一声：改了多少，哪些没改，能撤销。 */
@Composable
internal fun ReportBox(sweep: Sweep, report: ReplaceReport) = Column(Modifier.fillMaxWidth().padding(horizontal = 16.dp).padding(bottom = 8.dp), Arrangement.spacedBy(4.dp)) {
    Row(Modifier.heightIn(min = 40.dp), Arrangement.spacedBy(8.dp), Alignment.CenterVertically) {
        Words(if (report.changed.isEmpty()) "一处也没改" else "改了 ${report.changed.size} 个文件里的 ${report.count} 处", style(Voice.Ui, 13.5f, 600, Use.SideInk), Modifier.weight(1f), lines = 2)
        if (report.canUndo) Press("撤销", !sweep.isWriting) { sweep.undo() }
        Tool(Glyph.Close, "收起这句", inks = INKS) { sweep.forget() }
    }
    for (one in report.skipped.take(6)) Words("${one.path.substringAfterLast('/')}：${one.why}", style(Voice.Ui, 12.5f, use = Use.SideInk2), lines = 2)
    if (report.skipped.size > 6) Words("还有 ${report.skipped.size - 6} 个没改", style(Voice.Ui, 12.5f, use = Use.SideInk2))
}

@Composable
private fun Found(model: AppModel, sweep: Sweep, row: Sweep.Row) {
    var isOpen by remember { mutableStateOf(false) }
    when (row) {
        is Sweep.Row.OfFile -> Box {
            SideLine(
                row.file.own.name, Modifier.semantics { stateDescription = if (row.isOpen) "展开着" else "收着" }, isStrong = true, act = { sweep.fold(row.id) }, more = { isOpen = true },
                icon = { Icon(Glyph.Next, Modifier.rotate(if (row.isOpen) 90f else 0f), it, 18.dp) },
            ) { use ->
                Whereabouts(row.file.own.folder, use)
                Words("${row.file.lines.size}", digits(12.5f, use))
                if (sweep.isReplacing) Drop("这个文件不换") { sweep.drop(row.file) }
            }
            DropdownMenu(isOpen, { isOpen = false }) {
                Choice("打开", glyph(FileNode.Kind.of(row.file.own.path))) { isOpen = false; sweep.open(row.file, null) }
                if (sweep.isReplacing) Choice("这个文件不换", Glyph.Close) { isOpen = false; sweep.drop(row.file) }
                Split()
                Choice("全部收起") { isOpen = false; sweep.foldAll(true) }
                Choice("全部展开") { isOpen = false; sweep.foldAll(false) }
            }
        }
        is Sweep.Row.OfLine -> {
            val isOn = sweep.lead == row.id
            val new = if (sweep.isReplacing) row.line.hit?.replaced(sweep.query, sweep.filler) else null
            Row(
                Modifier.fillMaxWidth().padding(horizontal = 8.dp).clip(SHAPE).then(if (isOn) Modifier.background(look[Use.SideWash]) else Modifier).clickable(role = Role.Button) { sweep.open(row.file, row.line) }.padding(start = 30.dp, end = 2.dp).heightIn(min = 38.dp),
                verticalAlignment = Alignment.CenterVertically,
            ) {
                BasicText(marked(row.line, new, look), Modifier.weight(1f).padding(vertical = 6.dp), style(Voice.Ui, 14f, use = if (isOn) Use.SideWashInk else Use.SideInk2), maxLines = 2, overflow = TextOverflow.Ellipsis)
                if (new != null) Drop("这一处不换") { sweep.drop(row.line, row.file) }
            }
        }
        is Sweep.Row.SkippedHead -> SideLine("${row.count} 个没能找", act = sweep::toggleSkipped, icon = { Icon(Glyph.Next, Modifier.rotate(if (row.isOpen) 90f else 0f), it, 18.dp) })
        is Sweep.Row.Skipped -> SideLine(row.own.name.ifEmpty { model.placeOf(row.own.place)?.name.orEmpty() }, depth = 1, icon = { Icon(glyph(FileNode.Kind.of(row.own.path)), use = it, size = 17.dp) }) { Whereabouts(row.why, it) }
    }
}

/** 不换这一处、这个文件的小叉。 */
@Composable
private fun Drop(name: String, act: () -> Unit) = Box(Modifier.size(38.dp).clip(SHAPE).clickable(role = Role.Button, onClick = act).semantics { contentDescription = name }, Alignment.Center) { Icon(Glyph.Close, use = Use.SideInk2, size = 16.dp) }

/** 命中的标出来；要换的时候旧的划掉，新的标出来。侧栏窄，前面太长就从命中的地方附近说起。 */
internal fun marked(line: Sweep.Line, new: String?, now: Look): AnnotatedString = buildAnnotatedString {
    val text = line.text
    val lead = text.indexOfFirst { it != ' ' && it != '\t' }.coerceAtLeast(0)
    val first = line.marks.firstOrNull()?.start ?: 0
    var from = lead
    // 汉字算两格，前面最多留这么宽。
    var room = if (new == null) 26 else 16
    var at = first
    while (at > lead && room > 0) room -= if (text[--at] < '\u2E80') 1 else 2
    if (at > lead) { if (text[at].isLowSurrogate()) at++; append("…"); from = at }
    for (mark in line.marks) {
        if (mark.start < from || mark.end > text.length) continue
        append(text, from, mark.start)
        if (new == null) withStyle(SpanStyle(now[Use.Ink], background = now[Use.Mark])) { append(text, mark.start, mark.end) } else {
            withStyle(SpanStyle(now[Use.Bad], textDecoration = TextDecoration.LineThrough)) { append(text, mark.start, mark.end) }
            withStyle(SpanStyle(now[Use.Ink], background = now[Use.Mark])) { append(new) }
        }
        from = mark.end
    }
    append(text, minOf(from, text.length), text.length)
}
