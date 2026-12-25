package com.welape.markio.docs

import androidx.compose.foundation.ExperimentalFoundationApi
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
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
import androidx.compose.ui.draw.rotate
import androidx.compose.ui.semantics.Role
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
import com.welape.markio.library.BookSortMode
import com.welape.markio.library.ChapterOrder
import com.welape.markio.library.DocCard
import com.welape.markio.model.AppModel
import com.welape.markio.model.AppModel.Section
import com.welape.markio.model.PlaceTask
import com.welape.markio.model.Where
import com.welape.markio.model.bookSortMode
import com.welape.markio.model.reorderBookChapter
import com.welape.markio.model.setBookSortMode
import com.welape.markio.model.short
import com.welape.markio.places.glyph
import com.welape.markio.places.showsPlaces
import com.welape.markio.shell.Action
import com.welape.markio.shell.Choice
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
            Row(horizontalArrangement = Arrangement.spacedBy(6.dp), verticalAlignment = Alignment.CenterVertically) {
                DocColorDot(card.color)
                if (card.isPinned) Icon(Glyph.Pin, use = Use.Accent, size = 14.dp)
                Words(card.name, style(Voice.Text, now.skin.type.rowSize, 550), Modifier.weight(1f, fill = false))
            }
            if (showsExcerpt && card.excerpt.isNotEmpty()) Words(card.excerpt, style(Voice.Ui, 13f, use = Use.Ink3))
        }
        if (card.original != null) Words("另一份", style(Voice.Ui, 12f, use = Use.Need), Modifier.border(1.dp, now[Use.Need], RoundedCornerShape(4.dp)).padding(6.dp, 2.dp))
        if (model.showsPlaces) model.placeOf(card.place)?.let { Icon(it.glyph, use = Use.Ink3, size = 17.dp) }
        Words(card.modified.short(), digits(13f))
    }
}

/** 文档那一栏里的一篇，题目下面有两行开头。 */
@Composable
private fun DocCell(
    model: AppModel,
    card: DocCard,
    modifier: Modifier = Modifier,
    moveUp: (() -> Unit)? = null,
    moveDown: (() -> Unit)? = null,
) {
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
            Row(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalAlignment = Alignment.CenterVertically) {
                DocColorDot(card.color)
                if (card.isPinned) Icon(Glyph.Pin, use = Use.Accent, size = 14.dp)
                Words(card.name, style(Voice.Text, look.skin.type.rowSize, 600), Modifier.weight(1f))
                if (moveUp != null) {
                    Box(Modifier.size(28.dp).clickable(role = Role.Button, onClick = moveUp), Alignment.Center) {
                        Icon(Glyph.Up, use = Use.Ink3, size = 17.dp)
                    }
                }
                if (moveDown != null) {
                    Box(Modifier.size(28.dp).clickable(role = Role.Button, onClick = moveDown), Alignment.Center) {
                        Icon(Glyph.Down, use = Use.Ink3, size = 17.dp)
                    }
                }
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
    var bookSort by remember(section) {
        mutableStateOf(if (section is Section.OfBook) model.bookSortMode(section.id) else BookSortMode.Recent)
    }
    var isSortMenu by remember { mutableStateOf(false) }
    var collapsedChapters by remember(section) { mutableStateOf(emptySet<String>()) }

    val actions = buildList {
        if (section is Section.OfBook) {
            add(Action(Glyph.Sort, "排序") { isSortMenu = true })
        }
        if (section is Section.OfPlace) {
            add(Action(Glyph.Paperclip, "附件") { model.attachmentsPlace = section.id })
        }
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
        menu = {
            if (section is Section.OfBook) {
                DropdownMenu(isSortMenu, { isSortMenu = false }) {
                    Choice("最近改的在前", isOn = bookSort == BookSortMode.Recent) {
                        isSortMenu = false; bookSort = BookSortMode.Recent; model.setBookSortMode(section.id, BookSortMode.Recent)
                    }
                    Choice("按章节与名字", isOn = bookSort == BookSortMode.Name) {
                        isSortMenu = false; bookSort = BookSortMode.Name; model.setBookSortMode(section.id, BookSortMode.Name)
                    }
                    Choice("自己排顺序", isOn = bookSort == BookSortMode.Custom) {
                        isSortMenu = false; bookSort = BookSortMode.Custom; model.setBookSortMode(section.id, BookSortMode.Custom)
                    }
                    if (currentBook != null) {
                        com.welape.markio.shell.Split()
                        if (currentBook.place in model.serverSites) {
                            Choice("公开到网站…", Glyph.Globe) {
                                isSortMenu = false
                                model.serverBookPublishTarget = ServerBookPublishTarget(currentBook.place, currentBook.folder)
                            }
                        }
                        Choice("导出电子书 (.epub)…", Glyph.Shelf) {
                            isSortMenu = false
                            model.exportingBookEpub = currentBook
                        }
                        Choice("导出成网站…", Glyph.Globe) {
                            isSortMenu = false
                            model.siteExportScope = SiteExportScope.OfBook(currentBook)
                        }
                    }
                }
            }
        },
    ) { room ->
        if (cards?.isEmpty() == true) Empty(Glyph.Doc, "还没有文档")
        // 取来了再摆，不然一开始是空的，记着的位置就没了。少于 40 篇才做增删重排位移动画。
        if (cards != null) {
            if (currentBook != null) {
                val chapters = remember(cards, currentBook.folder, bookSort) {
                    ChapterOrder.chapters(cards, currentBook.folder, bookSort)
                }
                val canReorder = bookSort == BookSortMode.Custom && currentPlace?.isReadOnly != true
                LazyColumn(Modifier.fillMaxSize(), contentPadding = room) {
                    for (chapter in chapters) {
                        val hasHeader = chapter.subfolder.isNotEmpty()
                        val isCollapsed = hasHeader && chapter.subfolder in collapsedChapters
                        if (hasHeader) {
                            item("chap-${chapter.subfolder}") {
                                Row(
                                    Modifier.fillMaxWidth()
                                        .clickable {
                                            collapsedChapters = if (isCollapsed) collapsedChapters - chapter.subfolder else collapsedChapters + chapter.subfolder
                                        }
                                        .padding(horizontal = 20.dp, vertical = 10.dp),
                                    Arrangement.SpaceBetween,
                                    Alignment.CenterVertically,
                                ) {
                                    Row(horizontalArrangement = Arrangement.spacedBy(6.dp), verticalAlignment = Alignment.CenterVertically) {
                                        Icon(Glyph.Next, Modifier.rotate(if (isCollapsed) 0f else 90f), Use.Ink3, 17.dp)
                                        Words(chapter.subfolder, style(Voice.Ui, 13.5f, 650, Use.Ink2))
                                    }
                                    Words("${chapter.docs.size} 篇", digits(12f, Use.Ink3))
                                }
                            }
                        }
                        if (!isCollapsed) {
                            itemsIndexed(chapter.docs, { _, card -> card.id.toString() }) { at, card ->
                                val rowMod = with(Motion) { listItemMotion(cards.size) }
                                Column(rowMod) {
                                    if (at > 0 || hasHeader) Hairline(Modifier.padding(horizontal = 20.dp))
                                    DocCell(
                                        model = model,
                                        card = card,
                                        moveUp = if (canReorder && at > 0 && card.isPinned == chapter.docs[at - 1].isPinned) {
                                            { model.reorderBookChapter(chapter.docs, card.id, at - 1) }
                                        } else null,
                                        moveDown = if (canReorder && at < chapter.docs.lastIndex && card.isPinned == chapter.docs[at + 1].isPinned) {
                                            { model.reorderBookChapter(chapter.docs, card.id, at + 1) }
                                        } else null,
                                    )
                                }
                            }
                        }
                    }
                }
            } else {
                val sorted = remember(cards) { ChapterOrder.sort(cards, BookSortMode.Recent) }
                LazyColumn(Modifier.fillMaxSize(), contentPadding = room) {
                    itemsIndexed(sorted, { _, card -> card.id.toString() }) { at, card ->
                        val rowMod = with(Motion) { listItemMotion(sorted.size) }
                        Column(rowMod) {
                            if (at > 0) Hairline(Modifier.padding(horizontal = 20.dp))
                            DocCell(model, card)
                        }
                    }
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
