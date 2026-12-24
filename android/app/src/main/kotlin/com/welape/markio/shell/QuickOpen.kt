package com.welape.markio.shell

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawing
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.layout.windowInsetsPadding
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.BasicText
import androidx.compose.foundation.text.BasicTextField
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.shadow
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.input.key.Key
import androidx.compose.ui.input.key.KeyEventType
import androidx.compose.ui.input.key.key
import androidx.compose.ui.input.key.onPreviewKeyEvent
import androidx.compose.ui.input.key.type
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.selected
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.AnnotatedString
import androidx.compose.ui.text.SpanStyle
import androidx.compose.ui.text.TextRange
import androidx.compose.ui.text.buildAnnotatedString
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.input.TextFieldValue
import androidx.compose.ui.text.style.TextDecoration
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import com.welape.markio.design.Glyph
import com.welape.markio.design.Hairline
import com.welape.markio.design.Icon
import com.welape.markio.design.Use
import com.welape.markio.design.Voice
import com.welape.markio.design.Words
import com.welape.markio.design.look
import com.welape.markio.design.style
import com.welape.markio.docs.glyph
import com.welape.markio.editor.place
import com.welape.markio.library.DocID
import com.welape.markio.library.FileNode
import com.welape.markio.library.Session.Side.View
import com.welape.markio.library.TagCount
import com.welape.markio.model.AppModel
import com.welape.markio.model.Where
import com.welape.markio.model.editor
import com.welape.markio.model.folder
import com.welape.markio.model.look
import com.welape.markio.text.Guess
import com.welape.markio.text.Span
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

/** 能打开的一个文件。`recent` 是最近打开过的排第几。 */
internal class Findable(val id: DocID?, val own: Where?, val name: String, val recent: Int?)

/** 列出来的一条。 */
internal class QuickItem(val id: String, val name: AnnotatedString, val note: String, val glyph: Glyph, val run: () -> Unit)

/** 快速打开：打几个字找文件；`>` 做一件事，`:` 跳到第几行，`#` 跳到哪一节，`@` 找标签。 */
@Composable
internal fun QuickOpen(model: AppModel, start: String, hands: Act.Hands) {
    var text by remember(start) { mutableStateOf(TextFieldValue(start, TextRange(start.length))) }
    var files by remember { mutableStateOf<List<Findable>?>(null) }
    var items by remember { mutableStateOf(emptyList<QuickItem>()) }
    var at by remember { mutableIntStateOf(0) }
    val focus = remember { FocusRequester() }
    val list = rememberLazyListState()
    LaunchedEffect(Unit) {
        focus.requestFocus()
        // 几万个文件的名单，打开时备一次。
        model.files.watch()
        model.files.loadRecents()
        files = gather(model)
    }
    LaunchedEffect(text.text, files) {
        items = look(model, hands, text.text, files.orEmpty())
        at = 0
    }
    LaunchedEffect(at) { if (items.isNotEmpty()) list.scrollToItem(maxOf(0, at - 6)) }
    fun run(item: QuickItem?) { item ?: return; model.quick = null; item.run() }
    val now = look
    val shape = RoundedCornerShape(now.skin.shape.radiusLarge.coerceIn(8.dp, 18.dp))
    Box(Modifier.fillMaxSize().clickable(remember { MutableInteractionSource() }, null, onClickLabel = "收起") { model.quick = null }.windowInsetsPadding(WindowInsets.safeDrawing).padding(16.dp), Alignment.TopCenter) {
        Column(
            Modifier.padding(top = 36.dp).widthIn(max = 600.dp).fillMaxWidth().shadow(24.dp, shape, ambientColor = Color.Black.copy(alpha = 0.2f)).clip(shape).background(now[Use.Raised]).border(1.dp, now[Use.Line], shape)
                .clickable(remember { MutableInteractionSource() }, null) {},
        ) {
            Box(Modifier.fillMaxWidth().padding(horizontal = 18.dp).heightIn(min = 54.dp), Alignment.CenterStart) {
                if (text.text.isEmpty()) Words("文件名", style(Voice.Ui, 18f, use = Use.Ink3))
                BasicTextField(
                    text, { text = it }, Modifier.fillMaxWidth().focusRequester(focus).semantics { contentDescription = "快速打开" }.onPreviewKeyEvent {
                        if (it.type != KeyEventType.KeyDown) false else when (it.key) {
                            Key.DirectionUp -> true.also { at = maxOf(0, at - 1) }
                            Key.DirectionDown -> true.also { at = minOf(items.size - 1, at + 1).coerceAtLeast(0) }
                            Key.Enter, Key.NumPadEnter -> true.also { run(items.getOrNull(at)) }
                            Key.Escape -> true.also { model.quick = null }
                            else -> false
                        }
                    },
                    textStyle = style(Voice.Ui, 18f), singleLine = true, cursorBrush = SolidColor(now[Use.Accent]),
                    keyboardOptions = KeyboardOptions(autoCorrectEnabled = false, imeAction = ImeAction.Go), keyboardActions = KeyboardActions { run(items.getOrNull(at)) },
                )
            }
            if (items.isNotEmpty()) Hairline()
            LazyColumn(Modifier.heightIn(max = 460.dp), list, PaddingValues(vertical = if (items.isEmpty()) 0.dp else 6.dp)) {
                itemsIndexed(items, { _, item -> item.id }) { index, item ->
                    val isOn = index == at
                    Row(
                        Modifier.fillMaxWidth().padding(horizontal = 6.dp).clip(RoundedCornerShape(8.dp)).background(if (isOn) now[Use.Wash] else now[Use.Raised]).clickable(role = Role.Button) { run(item) }.semantics { selected = isOn }.padding(horizontal = 12.dp).heightIn(min = 44.dp),
                        Arrangement.spacedBy(11.dp), Alignment.CenterVertically,
                    ) {
                        Icon(item.glyph, use = if (isOn) Use.WashInk else Use.Ink2, size = 19.dp)
                        BasicText(item.name, Modifier.weight(1f), style(Voice.Ui, 15.5f, use = if (isOn) Use.WashInk else Use.Ink), maxLines = 1, overflow = TextOverflow.Ellipsis)
                        Words(item.note, style(Voice.Ui, 13f, use = if (isOn) Use.WashInk else Use.Ink3), Modifier.widthIn(max = 260.dp))
                    }
                }
            }
        }
    }
}

private suspend fun gather(model: AppModel): List<Findable> {
    val (trees, recents) = model.files.trees to model.files.recents
    return withContext(Dispatchers.Default) {
        val ranks = HashMap<Where, Int>()
        recents.forEachIndexed { at, one -> one.place?.let { ranks.putIfAbsent(Where(it, one.path), at) } }
        val out = ArrayList<Findable>()
        recents.forEachIndexed { at, one -> if (one.place == null) out += Findable(one.id, null, one.name, at) }
        for ((place, tree) in trees) for (node in tree.files()) if (node.kind != FileNode.Kind.OTHER) Where(place, node.path).let { out += Findable(node.doc, it, node.name, ranks[it]) }
        out
    }
}

private const val MOST = 60

internal suspend fun look(model: AppModel, hands: Act.Hands, text: String, files: List<Findable>): List<QuickItem> {
    val rest = text.drop(1).trim()
    return when (text.firstOrNull()) {
        '>', '》' -> Act.all.filter { it.need.holds(model) }.mapNotNull { act -> Guess.of(rest, act.name)?.let { act to it } }.let { all -> if (rest.isEmpty()) all else all.sortedByDescending { it.second.score } }
            .map { (act, guess) -> QuickItem(">${act.name}", marked(act.name, guess.marks), act.key?.label.orEmpty(), if (act.isOn?.invoke(model) == true) Glyph.Check else Glyph.Next) { act.run(hands) } }
        ':', '：' -> {
            val editor = model.editor ?: return emptyList()
            val (line, column) = place(rest) ?: return emptyList()
            listOf(QuickItem(":", AnnotatedString("第 $line 行" + if (column > 1) "，第 $column 个字" else ""), "共 ${editor.draft.lines.count} 行", Glyph.Forward) { model.leaving(); editor.go(line, column) })
        }
        '#' -> model.editor?.let { editor ->
            editor.headings.mapIndexedNotNull { at, heading ->
                val guess = Guess.of(rest, heading.text) ?: return@mapIndexedNotNull null
                QuickItem("#$at", AnnotatedString("    ".repeat(maxOf(0, heading.level - 1))) + marked(heading.text, guess.marks), "", Glyph.Heading) { model.leaving(); editor.reveal(Span.at(heading.range.start)); editor.grab() }
            }
        }.orEmpty()
        '@' -> model.tags.mapNotNull { tag -> Guess.of(rest, tag.name)?.let { tag to it } }.sortedWith(compareByDescending<Pair<TagCount, Guess>> { it.second.score }.thenByDescending { it.first.count }).take(MOST)
            .map { (tag, guess) -> QuickItem("@${tag.name}", marked(tag.name, guess.marks), "${tag.count} 篇", Glyph.Tag) { if (model.isDesk) { model.side.tag = tag.name; model.look(View.TAGS) } else { model.doc = null; model.section = AppModel.Section.OfTag(tag.name) } } }
        else -> documents(model, text.trim(), files)
    }
}

/** 没打字时只列最近打开的；打了字的按像不像排，最近开过的往前靠。 */
private suspend fun documents(model: AppModel, words: String, files: List<Findable>): List<QuickItem> {
    val best = withContext(Dispatchers.Default) {
        files.asSequence().filter { words.isNotEmpty() || it.recent != null }.mapNotNull { file ->
            val guess = Guess.of(words, file.name, file.own?.path.orEmpty()) ?: return@mapNotNull null
            val more = file.recent?.let { if (words.isEmpty()) 1_000_000 - it * 1_000 else maxOf(0, 40 - it) * 400 } ?: 0
            Triple(file, guess, guess.score + more)
        }.sortedWith(compareByDescending<Triple<Findable, Guess, Int>> { it.third }.thenBy { it.first.own?.path }).take(MOST).toList()
    }
    val showsPlaces = model.places.size > 1
    fun note(own: Where) = listOfNotNull(model.placeOf(own.place)?.name?.takeIf { showsPlaces }, own.folder.ifEmpty { null }).joinToString(" / ")
    val items = best.map { (file, guess) ->
        QuickItem(file.own?.let { "${it.place}/${it.path}" } ?: "${file.id}", marked(file.name, guess.marks), file.own?.let(::note).orEmpty(), glyph(FileNode.Kind.of(file.own?.path ?: file.name))) {
            if (file.own != null) model.files.open(file.own) else model.act { model.files.recents.firstOrNull { it.id == file.id }?.let { model.reopen(it) } }
        }
    }
    val room = model.files.room()
    if (words.isEmpty() || room == null || best.any { it.first.name == words }) return items
    return items + QuickItem("+", AnnotatedString("新建“$words”"), note(room), Glyph.Add) { model.files.make(words, room, isFolder = false) }
}

private fun marked(name: String, marks: List<Span>) = buildAnnotatedString {
    append(name)
    for (mark in marks) if (mark.end <= name.length) addStyle(SpanStyle(textDecoration = TextDecoration.Underline), mark.start, mark.end)
}
