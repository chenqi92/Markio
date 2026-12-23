package com.welape.markio.shell

import androidx.compose.foundation.ExperimentalFoundationApi
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.asPaddingValues
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawing
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.selected
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.dp
import com.welape.markio.design.Glyph
import com.welape.markio.design.Icon
import com.welape.markio.design.Use
import com.welape.markio.design.Voice
import com.welape.markio.design.Words
import com.welape.markio.design.digits
import com.welape.markio.design.look
import com.welape.markio.design.style
import com.welape.markio.library.Place
import com.welape.markio.model.AppModel
import com.welape.markio.model.AppModel.Section
import com.welape.markio.model.Book
import com.welape.markio.places.AddPlace
import com.welape.markio.places.PlaceMark
import com.welape.markio.places.PlaceMenu
import com.welape.markio.places.glyph
import com.welape.markio.settings.SettingsSheet
import com.welape.markio.shelf.LocalWardrobe

@Composable
fun Sidebar(model: AppModel, modifier: Modifier = Modifier, go: (Section) -> Unit) {
    var isSetting by remember { mutableStateOf(false) }
    val safe = WindowInsets.safeDrawing.asPaddingValues()
    val now = model.section
    LazyColumn(
        modifier.fillMaxHeight().background(look[Use.Side]),
        contentPadding = PaddingValues(start = 8.dp, end = 8.dp, top = safe.calculateTopPadding() + 12.dp, bottom = safe.calculateBottomPadding() + 20.dp),
    ) {
        for ((section, name, glyph) in listOf(Triple(Section.Search, "搜索", Glyph.Search), Triple(Section.Shelf, "书架", Glyph.Shelf), Triple(Section.All, "文档", Glyph.Doc), Triple(Section.Todos, "待办", Glyph.Todo))) {
            item(name) { SideRow(name, now == section, { go(section) }, { Icon(glyph, use = it, size = 20.dp) }) }
        }
        item("今日笔记") { SideRow("今日笔记", false, model::today, { Icon(Glyph.Today, use = it, size = 20.dp) }) }
        item("回收站") { SideRow("回收站", now == Section.Bin, { go(Section.Bin) }, { Icon(Glyph.Bin, use = it, size = 20.dp) }) }
        item("设置") { SideRow("设置", false, { isSetting = true }, { Icon(Glyph.Settings, use = it, size = 20.dp) }) }
        if (model.books.isNotEmpty()) item("文集") { SideTitle("文集") }
        items(model.books, { "书" + it.id }) { book ->
            val section = Section.OfBook(book.id)
            SideRow(book.name, now == section, { go(section) }, { Spine(book) }) { use -> Words("${book.count}", digits(12.5f, use)) }
        }
        item("来源") { SideTitle("来源") }
        items(model.places, { "源" + it.id }) { place -> PlaceSide(model, place, now, go) }
        item("添加来源") { AddPlace(model) { open -> SideRow("添加来源", false, open, { Icon(Glyph.Add, use = it, size = 20.dp) }) } }
        if (model.tags.isNotEmpty()) item("标签") { SideTitle("标签") }
        items(model.tags.take(30), { "签" + it.name }) { tag ->
            val section = Section.OfTag(tag.name)
            SideRow(tag.name, now == section, { go(section) }, { Icon(Glyph.Tag, use = it, size = 20.dp) }) { use -> Words("${tag.count}", digits(12.5f, use)) }
        }
    }
    if (isSetting) SettingsSheet(model, LocalWardrobe.current) { isSetting = false }
}

/** 点了看这一处的文档，按住出菜单。 */
@OptIn(ExperimentalFoundationApi::class)
@Composable
private fun PlaceSide(model: AppModel, place: Place, now: Section, go: (Section) -> Unit) {
    var isOpen by remember { mutableStateOf(false) }
    val section = Section.OfPlace(place.id)
    Box {
        SideRow(place.name, now == section, { go(section) }, { Icon(place.glyph, use = it, size = 20.dp) }, { isOpen = true }) { PlaceMark(model.status[place.id]) }
        PlaceMenu(model, place, isOpen) { isOpen = false }
    }
}

@Composable
private fun SideTitle(name: String) = Words(name, style(Voice.Ui, 12.5f, 550, Use.SideInk2), Modifier.padding(start = 10.dp, top = 20.dp, bottom = 6.dp).semantics { heading() })

@OptIn(ExperimentalFoundationApi::class)
@Composable
private fun SideRow(name: String, isOn: Boolean, act: () -> Unit, icon: @Composable (Use) -> Unit, more: (() -> Unit)? = null, end: @Composable (Use) -> Unit = {}) {
    val shape = RoundedCornerShape(minOf(look.skin.shape.radius, 10.dp))
    Row(
        Modifier.fillMaxWidth().height(42.dp).clip(shape).background(if (isOn) look[Use.SideWash] else look[Use.Side])
            .combinedClickable(role = Role.Button, onLongClickLabel = "更多", onLongClick = more, onClick = act).semantics { selected = isOn }.padding(horizontal = 10.dp),
        Arrangement.spacedBy(11.dp), Alignment.CenterVertically,
    ) {
        Box(Modifier.width(20.dp), Alignment.Center) { icon(if (isOn) Use.SideWashInk else Use.SideInk2) }
        Words(name, style(Voice.Ui, 14.5f, if (isOn) 600 else 450, if (isOn) Use.SideWashInk else Use.SideInk), Modifier.weight(1f))
        end(if (isOn) Use.SideWashInk else Use.SideInk2)
    }
}

/** 侧栏里的一小本，只看得到书脊和封皮的颜色。 */
@Composable
private fun Spine(book: Book) = Box(Modifier.size(13.dp, 18.dp).clip(RoundedCornerShape(1.dp, 2.5.dp, 2.5.dp, 1.dp)).background(look.cover(book.color))) {
    Column(Modifier.padding(start = 2.5.dp).width(1.dp).fillMaxHeight().background(look[Use.CoverPaper].copy(alpha = 0.45f))) {}
}
