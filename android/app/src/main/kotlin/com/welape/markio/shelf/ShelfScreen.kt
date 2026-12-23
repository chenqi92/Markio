package com.welape.markio.shelf

import androidx.compose.animation.core.animateDpAsState
import androidx.compose.foundation.clickable
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.interaction.collectIsPressedAsState
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyListScope
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.lazy.items
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.clearAndSetSemantics
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.role
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import com.welape.markio.design.Cover
import com.welape.markio.design.CoverArt
import com.welape.markio.design.Glyph
import com.welape.markio.design.Hairline
import com.welape.markio.design.Icon
import com.welape.markio.design.SectionTitle
import com.welape.markio.design.Use
import com.welape.markio.design.Voice
import com.welape.markio.design.Words
import com.welape.markio.design.digits
import com.welape.markio.design.style
import com.welape.markio.docs.DocRow
import com.welape.markio.library.DocCard
import com.welape.markio.model.AppModel
import com.welape.markio.model.AppModel.Section
import com.welape.markio.model.Book
import com.welape.markio.places.ClashSheet
import com.welape.markio.places.HeldRow
import com.welape.markio.places.PlaceRow
import com.welape.markio.places.glyph
import com.welape.markio.shell.Action
import com.welape.markio.shell.Screen

@Composable
fun ShelfScreen(model: AppModel) {
    var isMore by remember { mutableStateOf(false) }
    var clash by remember { mutableStateOf<DocCard?>(null) }
    Screen(
        "书架", under = Use.Page,
        actions = listOf(Action(Glyph.Add, "新建", model::newDoc), Action(Glyph.More, "更多") { isMore = true }),
        menu = { ShelfMenu(model, isMore) { isMore = false } },
    ) { room ->
        if (model.isLoaded) BoxWithConstraints {
            val isWide = maxWidth >= 760.dp
            val margin = if (maxWidth < 500.dp) 20.dp else 32.dp
            val count = ((maxWidth - margin * 2) / 150.dp).toInt().coerceIn(3, 6)
            LazyColumn(contentPadding = room) {
                if (isWide) grid(model, margin, count, (this@BoxWithConstraints.maxWidth - margin * 2 + 32.dp) / count) else item("封面") { Strip(model, margin) }
                val held = model.places.filter { !model.status[it.id]?.held.isNullOrEmpty() }
                if (model.clashes.isNotEmpty() || held.isNotEmpty()) {
                    item("需要你") { SectionTitle("需要你", Modifier.padding(horizontal = margin).padding(top = 30.dp)) }
                    items(model.clashes, { "另一份${it.id}" }) { copy ->
                        NeedRow(Glyph.Clash, "《${model.clashName(copy)}》两边都改过", Modifier.padding(horizontal = margin)) { clash = copy }
                    }
                    items(held, { "少了${it.id}" }) { HeldRow(model, it, Modifier.padding(horizontal = margin)) }
                }
                if (isWide) item("两栏") {
                    Row(Modifier.padding(horizontal = margin).padding(top = 30.dp), Arrangement.spacedBy(56.dp)) {
                        Column(Modifier.weight(1f)) {
                            SectionTitle("最近", Modifier.padding(bottom = 4.dp))
                            model.docs.take(10).forEachIndexed { at, card ->
                                if (at > 0) Hairline()
                                DocRow(model, card, showsExcerpt = true)
                            }
                        }
                        Sources(model, Modifier.width(300.dp))
                    }
                } else recent(model, margin)
            }
        }
    }
    clash?.let { ClashSheet(model, it) { clash = null } }
}

private fun LazyListScope.recent(model: AppModel, margin: Dp) {
    if (model.docs.isEmpty()) return
    item("最近") { SectionTitle("最近", Modifier.padding(horizontal = margin).padding(top = 30.dp, bottom = 4.dp)) }
    itemsIndexed(model.docs.take(12), { _, card -> card.id.toString() }) { at, card ->
        Column(Modifier.padding(horizontal = margin)) {
            if (at > 0) Hairline()
            DocRow(model, card, showsExcerpt = false)
        }
    }
}

/** 一排封面立在架子上，架子两头一直伸到屏幕外面。 */
@Composable
private fun Strip(model: AppModel, margin: Dp) {
    Box(Modifier.padding(top = 20.dp)) {
        Hairline(Modifier.offset(y = 126.dp * (CoverArt.HEIGHT / CoverArt.WIDTH)), Use.Edge)
        LazyRow(contentPadding = PaddingValues(horizontal = margin - 14.dp)) {
            items(model.books, Book::id) { Volume(model, it, 14.dp, Modifier.width(154.dp)) }
        }
    }
}

/** 架子的板是一整条，从左到右，没放满的一层也到头。 */
private fun LazyListScope.grid(model: AppModel, margin: Dp, count: Int, each: Dp) {
    items(model.books.chunked(count), { it[0].id }) { row ->
        Box(Modifier.padding(horizontal = margin - 16.dp).padding(top = 20.dp).fillMaxWidth()) {
            Hairline(Modifier.offset(y = (each - 32.dp) * (CoverArt.HEIGHT / CoverArt.WIDTH)), Use.Edge)
            Row { for (book in row) Volume(model, book, 16.dp, Modifier.width(each)) }
        }
    }
}

/** 立在架子上的一本，下面写着有几篇。按下去时抽出来一点。 */
@Composable
private fun Volume(model: AppModel, book: Book, gap: Dp, modifier: Modifier) {
    val touch = remember { MutableInteractionSource() }
    val isPressed by touch.collectIsPressedAsState()
    val lift by animateDpAsState(if (isPressed) (-5).dp else 0.dp)
    Column(
        modifier.clickable(touch, null) { model.section = Section.OfBook(book.id) }
            .clearAndSetSemantics { contentDescription = "${book.name}，${book.count} 篇"; role = Role.Button },
    ) {
        Cover(book, Modifier.padding(horizontal = gap).fillMaxWidth().offset(y = lift))
        Row(Modifier.padding(horizontal = gap).padding(top = 10.dp).fillMaxWidth(), Arrangement.SpaceBetween, Alignment.CenterVertically) {
            Words("${book.count} 篇", digits(13f, Use.Ink2))
            model.placeOf(book.place)?.let { Icon(it.glyph, use = Use.Ink3, size = 16.dp) }
        }
    }
}

@Composable
private fun Sources(model: AppModel, modifier: Modifier) = Column(modifier) {
    SectionTitle("来源", Modifier.padding(bottom = 4.dp))
    model.places.forEachIndexed { at, place ->
        if (at > 0) Hairline()
        PlaceRow(model, place, Modifier.clickable { model.section = Section.OfPlace(place.id) })
    }
}

/** 等人拿主意的一件事。 */
@Composable
fun NeedRow(glyph: Glyph, title: String, modifier: Modifier = Modifier, act: () -> Unit) {
    Row(Modifier.clickable(role = Role.Button, onClick = act).then(modifier).fillMaxWidth().padding(vertical = 13.dp), Arrangement.spacedBy(12.dp), Alignment.CenterVertically) {
        Icon(glyph, use = Use.Need, size = 22.dp)
        Words(title, style(Voice.Ui, 15f, 550), Modifier.weight(1f), lines = 2)
        Icon(Glyph.Next, use = Use.Ink3, size = 20.dp)
    }
}
