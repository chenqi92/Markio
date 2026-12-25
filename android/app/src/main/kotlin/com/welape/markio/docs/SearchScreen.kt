package com.welape.markio.docs

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.BasicText
import androidx.compose.foundation.text.BasicTextField
import androidx.compose.foundation.text.KeyboardActions
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.horizontalScroll
import androidx.compose.foundation.rememberScrollState
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.graphics.SolidColor
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.AnnotatedString
import androidx.compose.ui.text.SpanStyle
import androidx.compose.ui.text.buildAnnotatedString
import androidx.compose.ui.text.input.ImeAction
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import com.welape.markio.aide.Quotes
import com.welape.markio.aide.quotesFor
import com.welape.markio.design.Glyph
import com.welape.markio.design.Hairline
import com.welape.markio.design.Icon
import com.welape.markio.design.Use
import com.welape.markio.design.Voice
import com.welape.markio.design.Words
import com.welape.markio.design.look
import com.welape.markio.design.style
import com.welape.markio.library.Found
import com.welape.markio.library.PlaceID
import com.welape.markio.model.AppModel
import com.welape.markio.model.Book
import com.welape.markio.model.savedSearches
import com.welape.markio.model.toggleSavedSearch
import com.welape.markio.shell.Action
import com.welape.markio.shell.Choice
import com.welape.markio.shell.Screen
import com.welape.markio.side.TagsPane
import java.time.Instant
import java.time.temporal.ChronoUnit
import kotlinx.coroutines.delay

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun SearchScreen(model: AppModel) {
    val words = model.words
    var filterPlace by remember { mutableStateOf<PlaceID?>(null) }
    var filterBook by remember { mutableStateOf<String?>(null) }
    var filterDays by remember { mutableIntStateOf(0) }
    var showsAllTagsSheet by remember { mutableStateOf(false) }

    LaunchedEffect(words, model.docs, filterPlace) {
        val query = words.trim()
        if (query.isEmpty()) model.found = null else {
            delay(120)
            model.found = model.attempt { model.library.search(query, place = filterPlace) }.orEmpty()
        }
    }
    val quotes = quotesFor(model, words)
    val saved = model.savedSearches
    val isSaved = words.trim().isNotEmpty() && words.trim() in saved

    Screen(
        "搜索",
        actions = buildList {
            if (words.trim().isNotEmpty()) {
                add(Action(if (isSaved) Glyph.Starred else Glyph.Star, if (isSaved) "取消存搜索" else "存下这次搜索") { model.toggleSavedSearch(words) })
            }
            if (model.tags.isNotEmpty()) {
                add(Action(Glyph.Tag, "管理全部标签") { showsAllTagsSheet = true })
            }
        },
    ) { room ->
        val cutoff = if (filterDays > 0) Instant.now().minus(filterDays.toLong(), ChronoUnit.DAYS) else null
        val hits = model.found?.filter { hit ->
            (filterBook == null || Book.id(hit.card) == filterBook) &&
                (cutoff == null || hit.card.modified.isAfter(cutoff))
        }
        if (hits?.isEmpty() == true && quotes.isEmpty()) Empty(Glyph.Search, "没有找到“${words.trim()}”")
        LazyColumn(Modifier.fillMaxSize(), contentPadding = room) {
            item("输入") { SearchField(words, "搜索全部来源") { model.words = it } }
            if (words.trim().isNotEmpty() || filterPlace != null || filterBook != null || filterDays > 0) {
                item("筛选") {
                    SearchFilterRow(
                        model = model,
                        filterPlace = filterPlace,
                        onPlace = { filterPlace = it },
                        filterBook = filterBook,
                        onBook = { filterBook = it },
                        filterDays = filterDays,
                        onDays = { filterDays = it },
                    )
                }
            }
            if (words.trim().isEmpty() && saved.isNotEmpty()) {
                item("存的搜索") {
                    LazyRow(Modifier.padding(bottom = 8.dp), contentPadding = PaddingValues(horizontal = 16.dp)) {
                        items(saved, { "saved-$it" }) { q ->
                            Box(
                                Modifier.padding(horizontal = 4.dp)
                                    .height(34.dp)
                                    .background(look[Use.Sunk], RoundedCornerShape(17.dp))
                                    .clickable { model.words = q }
                                    .padding(horizontal = 12.dp),
                                Alignment.Center,
                            ) {
                                Row(horizontalArrangement = Arrangement.spacedBy(5.dp), verticalAlignment = Alignment.CenterVertically) {
                                    Icon(Glyph.Starred, use = Use.Accent, size = 14.dp)
                                    Words(q, style(Voice.Ui, 13.5f, 500, Use.Ink))
                                }
                            }
                        }
                    }
                }
            }
            item("答案") { Quotes(model, words, quotes) }
            if (hits != null) itemsIndexed(hits, { at, _ -> at }) { at, hit ->
                if (at > 0) Hairline(Modifier.padding(horizontal = 20.dp))
                FoundRow(hit) { model.show(hit) }
            } else {
                if (model.tags.isNotEmpty()) item("标签") { Tags(model) { showsAllTagsSheet = true } }
                itemsIndexed(model.docs.filter { it.opened != null }.sortedByDescending { it.opened }.take(12), { _, card -> card.id.toString() }) { at, card ->
                    if (at > 0) Hairline(Modifier.padding(horizontal = 20.dp))
                    DocRow(model, card, false, Modifier.padding(horizontal = 20.dp))
                }
            }
        }
    }

    if (showsAllTagsSheet) {
        ModalBottomSheet(
            { showsAllTagsSheet = false },
            sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true),
            containerColor = look[Use.Side],
        ) {
            Box(Modifier.fillMaxWidth().height(480.dp)) {
                TagsPane(model)
            }
        }
    }
}

@Composable
private fun SearchFilterRow(
    model: AppModel,
    filterPlace: PlaceID?,
    onPlace: (PlaceID?) -> Unit,
    filterBook: String?,
    onBook: (String?) -> Unit,
    filterDays: Int,
    onDays: (Int) -> Unit,
) {
    var openMenu by remember { mutableStateOf("") }
    val now = look
    Row(
        Modifier.fillMaxWidth().horizontalScroll(rememberScrollState()).padding(horizontal = 20.dp).padding(bottom = 10.dp),
        horizontalArrangement = Arrangement.spacedBy(8.dp),
    ) {
        if (model.places.size > 1) {
            Box {
                val label = filterPlace?.let { model.placeOf(it)?.name } ?: "全部来源"
                FilterChipButton(label, isActive = filterPlace != null) { openMenu = "place" }
                DropdownMenu(openMenu == "place", { openMenu = "" }) {
                    Choice("全部来源", isOn = filterPlace == null) { openMenu = ""; onPlace(null) }
                    for (p in model.places) Choice(p.name, isOn = filterPlace == p.id) { openMenu = ""; onPlace(p.id) }
                }
            }
        }
        if (model.books.size > 1) {
            Box {
                val label = filterBook?.let { model.book(it)?.name } ?: "全部文集"
                FilterChipButton(label, isActive = filterBook != null) { openMenu = "book" }
                DropdownMenu(openMenu == "book", { openMenu = "" }) {
                    Choice("全部文集", isOn = filterBook == null) { openMenu = ""; onBook(null) }
                    for (b in model.books) Choice(b.name, isOn = filterBook == b.id) { openMenu = ""; onBook(b.id) }
                }
            }
        }
        Box {
            val label = when (filterDays) { 7 -> "近 7 天"; 30 -> "近 30 天"; else -> "不限时间" }
            FilterChipButton(label, isActive = filterDays > 0) { openMenu = "days" }
            DropdownMenu(openMenu == "days", { openMenu = "" }) {
                Choice("不限时间", isOn = filterDays == 0) { openMenu = ""; onDays(0) }
                Choice("近 7 天", isOn = filterDays == 7) { openMenu = ""; onDays(7) }
                Choice("近 30 天", isOn = filterDays == 30) { openMenu = ""; onDays(30) }
            }
        }
    }
}

@Composable
private fun FilterChipButton(title: String, isActive: Boolean, act: () -> Unit) {
    val now = look
    Row(
        Modifier.height(34.dp)
            .background(now[if (isActive) Use.Wash else Use.Sunk], RoundedCornerShape(17.dp))
            .clickable(role = Role.Button, onClick = act)
            .padding(horizontal = 12.dp),
        Arrangement.spacedBy(4.dp),
        Alignment.CenterVertically,
    ) {
        Words(title, style(Voice.Ui, 13f, if (isActive) 600 else 450, if (isActive) Use.WashInk else Use.Ink2))
        Icon(Glyph.Down, use = if (isActive) Use.WashInk else Use.Ink3, size = 14.dp)
    }
}

/** 手机上没有侧栏，标签在这里；点最后一项打开完整的层级标签树（支持改名与合并）。 */
@Composable
private fun Tags(model: AppModel, onManageAll: () -> Unit) {
    val now = look
    LazyRow(Modifier.padding(bottom = 6.dp), contentPadding = PaddingValues(horizontal = 16.dp)) {
        items(model.tags.take(30), { it.name }) { tag ->
            Box(
                Modifier.height(48.dp).clickable(remember { MutableInteractionSource() }, null, role = Role.Button) { model.section = AppModel.Section.OfTag(tag.name) }
                    .semantics { contentDescription = "标签 ${tag.name}，${tag.count} 篇" }.padding(horizontal = 4.dp),
                Alignment.Center,
            ) {
                Box(Modifier.height(36.dp).background(now[Use.Sunk], RoundedCornerShape(now.skin.shape.radius.coerceAtMost(18.dp))).padding(horizontal = 13.dp), Alignment.Center) {
                    Words("#${tag.name}", style(Voice.Ui, 14.5f, 500, Use.Ink2))
                }
            }
        }
        item("管理全部标签") {
            Box(
                Modifier.height(48.dp).clickable(role = Role.Button, onClick = onManageAll).padding(horizontal = 4.dp),
                Alignment.Center,
            ) {
                Box(Modifier.height(36.dp).background(now[Use.Wash], RoundedCornerShape(now.skin.shape.radius.coerceAtMost(18.dp))).padding(horizontal = 13.dp), Alignment.Center) {
                    Words("管理全部 (${model.tags.size})", style(Voice.Ui, 14f, 600, Use.WashInk))
                }
            }
        }
    }
}

/** 找东西的那一格。`isEager` 是一出来就要键盘。 */
@Composable
internal fun SearchField(words: String, label: String, isEager: Boolean = true, /** 按了回车。没有要做的就只收键盘。 */ go: (() -> Unit)? = null, change: (String) -> Unit) = Row(
    Modifier.padding(horizontal = 20.dp).padding(top = 6.dp, bottom = 12.dp).fillMaxWidth().height(48.dp).background(look[Use.Sunk], CircleShape).padding(horizontal = 15.dp),
    Arrangement.spacedBy(10.dp), Alignment.CenterVertically,
) {
    val focus = remember { FocusRequester() }
    // 点开一条再退回来的，要看的是结果，别跳出键盘盖住。
    LaunchedEffect(Unit) { if (isEager && words.isEmpty()) focus.requestFocus() }
    Icon(Glyph.Search, use = Use.Ink3, size = 22.dp)
    Box(Modifier.weight(1f)) {
        if (words.isEmpty()) Words(label, style(Voice.Ui, 16f, use = Use.Ink3), Modifier.clearAndSetSemantics {})
        BasicTextField(
            words, change, Modifier.fillMaxWidth().focusRequester(focus).semantics { contentDescription = label }, textStyle = style(Voice.Ui, 16f), singleLine = true,
            keyboardOptions = KeyboardOptions(imeAction = ImeAction.Search), keyboardActions = KeyboardActions(onSearch = go?.let { act -> { act() } }), cursorBrush = SolidColor(look[Use.Accent]),
        )
    }
    if (words.isNotEmpty()) Box(Modifier.size(32.dp).clickable(role = Role.Button) { change("") }.semantics { contentDescription = "清空" }, Alignment.Center) {
        Icon(Glyph.Close, use = Use.Ink3, size = 20.dp)
    }
}

/** 找到的一处，命中的字垫着荧光。 */
@Composable
fun FoundRow(found: Found, side: Dp = 20.dp, act: () -> Unit) {
    val now = look
    Column(Modifier.fillMaxWidth().clickable(onClick = act).padding(horizontal = side, vertical = 12.dp), Arrangement.spacedBy(4.dp)) {
        val marked = buildAnnotatedString {
            append(found.snippet)
            for (mark in found.marks) if (mark.end <= found.snippet.length) addStyle(SpanStyle(now[Use.Ink], background = now[Use.Mark]), mark.start, mark.end)
        }
        // 命中的就是标题时，标在标题上，底下换成开头几句。
        val isTitle = found.snippet == found.card.name
        val below = if (isTitle) AnnotatedString(found.card.excerpt) else marked
        BasicText(if (isTitle) marked else AnnotatedString(found.card.name), style = style(Voice.Text, now.skin.type.rowSize, 600), maxLines = 1, overflow = TextOverflow.Ellipsis)
        if (below.isNotEmpty()) BasicText(below, style = style(Voice.Ui, 14f, use = Use.Ink2, leading = 1.55f), maxLines = if (isTitle) 2 else 3, overflow = TextOverflow.Ellipsis)
    }
}
