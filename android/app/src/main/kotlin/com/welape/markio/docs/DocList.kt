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
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.unit.dp
import com.welape.markio.design.Cover
import com.welape.markio.design.Glyph
import com.welape.markio.design.Hairline
import com.welape.markio.design.Icon
import com.welape.markio.design.Motion
import com.welape.markio.design.Use
import com.welape.markio.design.Voice
import com.welape.markio.design.Words
import com.welape.markio.design.digits
import com.welape.markio.design.look
import com.welape.markio.design.pointerHover
import com.welape.markio.design.style
import com.welape.markio.library.DocCard
import com.welape.markio.model.AppModel
import com.welape.markio.model.AppModel.Section
import com.welape.markio.model.PlaceTask
import com.welape.markio.model.Where
import com.welape.markio.model.short
import com.welape.markio.places.glyph
import com.welape.markio.places.showsPlaces
import com.welape.markio.shell.Action
import com.welape.markio.shell.NameDialog
import com.welape.markio.shell.Screen

/** 一行：题目、开头、什么时候、在哪里。 */
@Composable
fun DocRow(model: AppModel, card: DocCard, showsExcerpt: Boolean, modifier: Modifier = Modifier) = Pressable(
    model,
    card,
    modifier.pointerHover(look[Use.Wash].copy(alpha = 0.45f), RoundedCornerShape(minOf(look.skin.shape.radius, 7.dp))),
) {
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
private fun DocCell(model: AppModel, card: DocCard, modifier: Modifier = Modifier) {
    val isCurrent = model.doc == card.id
    Pressable(
        model,
        card,
        modifier.then(
            if (isCurrent) Modifier.background(look[Use.Wash])
            else Modifier.pointerHover(look[Use.Wash].copy(alpha = 0.45f), RoundedCornerShape(0.dp)),
        ),
    ) {
        Column(Modifier.fillMaxWidth().padding(horizontal = 20.dp, vertical = 12.dp), Arrangement.spacedBy(4.dp)) {
            Row(horizontalArrangement = Arrangement.spacedBy(10.dp), verticalAlignment = Alignment.CenterVertically) {
                Words(card.name, style(Voice.Text, look.skin.type.rowSize, 600), Modifier.weight(1f))
                Words(card.modified.short(), digits(12.5f))
            }
            if (card.excerpt.isNotEmpty()) Words(card.excerpt, style(Voice.Ui, 13.5f, use = Use.Ink2, leading = 1.5f), lines = 2)
        }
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
        Box(Modifier.align(Alignment.BottomEnd)) { FileMenu(model, listOf(Where(card.place, card.path)), isOpen, rename = { isRenaming = true }) { isOpen = false } }
    }
    if (isRenaming) NameDialog("改名", card.stem, { isRenaming = false }) { model.files.rename(Where(card.place, card.path), it) }
}

@Composable
fun DocList(model: AppModel, section: Section) {
    var tagged by remember(section) { mutableStateOf<List<DocCard>?>(null) }
    if (section is Section.OfTag) LaunchedEffect(section, model.docs) { tagged = model.attempt { model.library.docs(section.name) } ?: tagged.orEmpty() }
    val cards = if (section is Section.OfTag) tagged else model.docs(section).takeIf { model.isLoaded }
    val currentBook = (section as? Section.OfBook)?.let { model.book(it.id) }
    val title = when (section) {
        is Section.OfBook -> currentBook?.name.orEmpty()
        is Section.OfPlace -> model.placeOf(section.id)?.name.orEmpty()
        is Section.OfTag -> "#" + section.name
        else -> "文档"
    }
    val back: () -> Unit = { model.back() }
    val currentPlace = model.placeOf(section)
    val actions = buildList {
        if (section is Section.OfPlace && currentPlace?.origin?.isRemote == true) {
            add(Action(Glyph.Filter, "同步设置") { model.placing = PlaceTask.Settings(currentPlace) })
        }
        if (currentPlace?.isReadOnly != true) {
            add(Action(Glyph.Add, "新建", model::newDoc))
        }
    }
    Screen(
        title,
        back = back,
        leading = currentBook?.let { b -> { Cover(b, Modifier.width(20.dp)) } },
        actions = actions,
    ) { room ->
        if (cards?.isEmpty() == true) Empty(Glyph.Doc, "还没有文档")
        // 取来了再摆，不然一开始是空的，记着的位置就没了。少于 40 篇才做增删重排位移动画。
        if (cards != null) LazyColumn(Modifier.fillMaxSize(), contentPadding = room) {
            itemsIndexed(cards, { _, card -> card.id.toString() }) { at, card ->
                val rowMod = with(Motion) { listItemMotion(cards.size) }
                Column(rowMod) {
                    if (at > 0) Hairline(Modifier.padding(horizontal = 20.dp))
                    DocCell(model, card)
                }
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
