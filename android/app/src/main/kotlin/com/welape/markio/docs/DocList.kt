package com.welape.markio.docs

import androidx.compose.foundation.ExperimentalFoundationApi
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.DropdownMenu
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.unit.dp
import com.welape.markio.design.Glyph
import com.welape.markio.design.Hairline
import com.welape.markio.design.Icon
import com.welape.markio.design.Use
import com.welape.markio.design.Voice
import com.welape.markio.design.Words
import com.welape.markio.design.digits
import com.welape.markio.design.look
import com.welape.markio.design.style
import com.welape.markio.library.DocCard
import com.welape.markio.model.AppModel
import com.welape.markio.model.AppModel.Section
import com.welape.markio.model.short
import com.welape.markio.places.glyph
import com.welape.markio.places.showsPlaces
import com.welape.markio.shell.Action
import com.welape.markio.shell.Choice
import com.welape.markio.shell.NameDialog
import com.welape.markio.shell.Screen
import com.welape.markio.shell.Split
import com.welape.markio.model.Book

/** 一行：题目、开头、什么时候、在哪里。 */
@Composable
fun DocRow(model: AppModel, card: DocCard, showsExcerpt: Boolean, modifier: Modifier = Modifier) = Pressable(model, card, modifier) {
    val now = look
    Row(Modifier.fillMaxWidth().padding(vertical = if (showsExcerpt) 11.dp else 14.dp), Arrangement.spacedBy(14.dp), Alignment.CenterVertically) {
        Column(Modifier.weight(1f), Arrangement.spacedBy(3.dp)) {
            Words(card.name, style(Voice.Text, now.skin.type.rowSize, 550))
            if (showsExcerpt && card.excerpt.isNotEmpty()) Words(card.excerpt, style(Voice.Ui, 13f, use = Use.Ink3))
        }
        if (card.original != null) Words("另一份", style(Voice.Ui, 12f, use = Use.Need), Modifier.border(1.dp, now[Use.Need], RoundedCornerShape(4.dp)).padding(6.dp, 2.dp))
        if (model.showsPlaces) model.placeOf(card.place)?.let { Icon(it.glyph, use = Use.Ink3, size = 17.dp) }
        Words(card.modified.short(), digits(13f))
    }
}

/** 文档那一栏里的一篇，题目下面有两行开头。 */
@Composable
private fun DocCell(model: AppModel, card: DocCard) = Pressable(model, card, if (model.doc == card.id) Modifier.background(look[Use.Wash]) else Modifier) {
    Column(Modifier.fillMaxWidth().padding(horizontal = 20.dp, vertical = 12.dp), Arrangement.spacedBy(4.dp)) {
        Row(horizontalArrangement = Arrangement.spacedBy(10.dp), verticalAlignment = Alignment.CenterVertically) {
            Words(card.name, style(Voice.Text, look.skin.type.rowSize, 600), Modifier.weight(1f))
            Words(card.modified.short(), digits(12.5f))
        }
        if (card.excerpt.isNotEmpty()) Words(card.excerpt, style(Voice.Ui, 13.5f, use = Use.Ink2, leading = 1.5f), lines = 2)
    }
}

/** 点了打开，按住出菜单。 */
@OptIn(ExperimentalFoundationApi::class)
@Composable
private fun Pressable(model: AppModel, card: DocCard, modifier: Modifier = Modifier, content: @Composable () -> Unit) {
    var isOpen by remember { mutableStateOf(false) }
    var isRenaming by remember { mutableStateOf(false) }
    Box(modifier.combinedClickable(onLongClickLabel = "更多", onLongClick = { isOpen = true }) { model.show(card.id) }) {
        content()
        Box(Modifier.align(Alignment.BottomEnd)) { DocMenu(model, card, isOpen, { isRenaming = true }) { isOpen = false } }
    }
    if (isRenaming) NameDialog("改名", card.file.removeSuffix(".md"), { isRenaming = false }) { model.rename(card, it) }
}

/** 长按能做的事。 */
@Composable
fun DocMenu(model: AppModel, card: DocCard, isOpen: Boolean, rename: () -> Unit, close: () -> Unit) {
    var isMoving by remember(isOpen) { mutableStateOf(false) }
    DropdownMenu(isOpen, close) {
        if (isMoving) {
            for (book in model.books.filter { it.place == card.place && it.id != Book.id(card) }) Choice(book.name, Glyph.Folder) {
                close()
                model.move(card, if (book.folder.isEmpty()) card.file else book.folder + "/" + card.file)
            }
        } else {
            Choice("改名", Glyph.Edit) { close(); rename() }
            if (model.books.any { it.place == card.place && it.id != Book.id(card) }) Choice("移到", Glyph.Move) { isMoving = true }
            Split()
            Choice("删除", Glyph.Bin, Use.Bad) { close(); model.trash(card) }
        }
    }
}

@Composable
fun DocList(model: AppModel, section: Section) {
    var tagged by remember(section) { mutableStateOf<List<DocCard>?>(null) }
    if (section is Section.OfTag) LaunchedEffect(section, model.docs) { tagged = model.attempt { model.library.docs(section.name) }.orEmpty() }
    val cards = if (section is Section.OfTag) tagged else model.docs(section)
    val title = when (section) {
        is Section.OfBook -> model.book(section.id)?.name.orEmpty()
        is Section.OfPlace -> model.placeOf(section.id)?.name.orEmpty()
        is Section.OfTag -> "#" + section.name
        else -> "文档"
    }
    val back = if (section == Section.All) null else ({ model.section = Section.Shelf })
    Screen(title, back = back, actions = listOf(Action(Glyph.Add, "新建", model::newDoc))) { room ->
        if (model.isLoaded && cards?.isEmpty() == true) Empty(Glyph.Doc, "还没有文档")
        LazyColumn(Modifier.fillMaxSize(), contentPadding = room) {
            itemsIndexed(cards.orEmpty(), { _, card -> card.id.toString() }) { at, card ->
                if (at > 0) Hairline(Modifier.padding(horizontal = 20.dp))
                DocCell(model, card)
            }
        }
    }
}

/** 什么都没有的时候。 */
@Composable
fun Empty(glyph: Glyph, text: String) = Column(Modifier.fillMaxSize(), Arrangement.spacedBy(12.dp, Alignment.CenterVertically), Alignment.CenterHorizontally) {
    Icon(glyph, use = Use.Ink3, size = 40.dp)
    Words(text, style(Voice.Ui, 16f, 500, Use.Ink2))
}
