package com.welape.markio.shelf

import androidx.compose.foundation.ExperimentalFoundationApi
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.combinedClickable
import androidx.compose.material3.DropdownMenu
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.interaction.collectIsPressedAsState
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyListScope
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.rotate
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
import com.welape.markio.design.Motion
import com.welape.markio.design.SectionTitle
import com.welape.markio.design.Use
import com.welape.markio.design.Voice
import com.welape.markio.design.Words
import com.welape.markio.design.digits
import com.welape.markio.design.look
import com.welape.markio.design.pointerHover
import com.welape.markio.design.style
import com.welape.markio.docs.DocRow
import com.welape.markio.docs.shelfTimelineItems
import com.welape.markio.editor.Editor
import com.welape.markio.library.DocCard
import com.welape.markio.model.AppModel
import com.welape.markio.model.AppModel.Section
import com.welape.markio.model.Book
import com.welape.markio.model.PlaceTask
import com.welape.markio.model.broken
import com.welape.markio.model.complaint
import com.welape.markio.model.short
import com.welape.markio.model.steps
import com.welape.markio.places.ClashSheet
import com.welape.markio.places.HeldRow
import com.welape.markio.places.PlaceRow
import com.welape.markio.places.glyph
import com.welape.markio.places.showsPlaces
import com.welape.markio.shell.Action
import com.welape.markio.shell.Choice
import com.welape.markio.shell.NameDialog
import com.welape.markio.shell.Screen
import com.welape.markio.shell.Split

@Composable
fun ShelfScreen(model: AppModel) {
    var isMore by remember { mutableStateOf(false) }
    var clash by remember { mutableStateOf<DocCard?>(null) }
    var showsAll by rememberSaveable { mutableStateOf(false) }
    var showsTimeline by rememberSaveable { mutableStateOf(false) }
    Screen(
        if (showsTimeline) "时间线" else "书架", under = Use.Page,
        actions = listOfNotNull(
            if (model.aide.isReady) Action(Glyph.Chat, "问") { model.aide.put(!model.aide.isOpen) } else null,
            Action(if (showsTimeline) Glyph.Shelf else Glyph.History, if (showsTimeline) "回书架" else "时间线") { showsTimeline = !showsTimeline },
            Action(Glyph.Add, "新建", isPrimary = true, label = "新建", act = model::newDoc),
            Action(Glyph.More, "更多") { isMore = true },
        ),
        menu = { ShelfMenu(model, isMore) { isMore = false } },
    ) { room ->
        if (model.isLoaded) BoxWithConstraints(Modifier.fillMaxSize()) {
            val isWide = maxWidth >= 760.dp
            val margin = if (maxWidth < 500.dp) 20.dp else 32.dp
            val count = ((maxWidth - margin * 2) / 150.dp).toInt().coerceIn(3, 6)
            if (model.books.isEmpty() && model.docs.isEmpty()) {
                BlankVolume(model, Modifier.align(Alignment.Center).padding(room))
            } else if (showsTimeline) {
                LazyColumn(contentPadding = room) {
                    shelfTimelineItems(model, margin)
                }
            } else {
                LazyColumn(contentPadding = room) {
                    if (model.books.isNotEmpty()) {
                        if (isWide) grid(model, margin, count, (this@BoxWithConstraints.maxWidth - margin * 2 + 32.dp) / count, showsAll) { showsAll = !showsAll } else item("封面") { Strip(model, margin) }
                    }
                    // 正开着、只是还没按存的，标签上有个点就够了。
                    val rescues = model.rescues.filter { one -> model.keeping.find(one.id).let { it == null || (it as? Editor)?.trouble != null } }
                    val held = model.places.filter { !model.status[it.id]?.held.isNullOrEmpty() }
                    if (rescues.isNotEmpty() || model.broken.isNotEmpty() || model.clashes.isNotEmpty() || held.isNotEmpty()) {
                        item("需要你") { SectionTitle("需要你", Modifier.padding(horizontal = margin).padding(top = 30.dp)) }
                        items(rescues, { "没存${it.id}" }) { one ->
                            NeedRow(Glyph.Trouble, "“${one.name}”还没存进去", Modifier.padding(horizontal = margin)) { model.resume(one) }
                        }
                        items(model.broken, { "坏了${it.id}" }) { place ->
                            NeedRow(place.glyph, model.complaint(place), Modifier.padding(horizontal = margin)) { model.placing = PlaceTask.Mend(place) }
                        }
                        items(model.clashes, { "另一份${it.id}" }) { copy ->
                            NeedRow(Glyph.Clash, "《${model.clashName(copy)}》两边都改过", Modifier.padding(horizontal = margin)) { clash = copy }
                        }
                        items(held, { "少了${it.id}" }) { HeldRow(model, it, Modifier.padding(horizontal = margin)) }
                    }
                    if (isWide) item("两栏") {
                        Row(Modifier.padding(horizontal = margin).padding(top = 30.dp), Arrangement.spacedBy(56.dp)) {
                            Column(Modifier.weight(1f)) {
                                if (model.docs.isNotEmpty()) SectionTitle("最近", Modifier.padding(bottom = 4.dp))
                                model.docs.take(10).forEachIndexed { at, card ->
                                    if (at > 0) Hairline()
                                    DocRow(model, card, showsExcerpt = true)
                                }
                            }
                            Sources(model, Modifier.width(300.dp))
                        }
                    } else {
                        recent(model, margin)
                        shelfSyncFooter(model, margin)
                    }
                }
            }
        }
    }
    clash?.let { ClashSheet(model, it) { clash = null } }
}

private fun LazyListScope.recent(model: AppModel, margin: Dp) {
    if (model.docs.isEmpty()) return
    val shown = model.docs.take(12)
    item("最近") { SectionTitle("最近", Modifier.padding(horizontal = margin).padding(top = 30.dp, bottom = 4.dp)) }
    itemsIndexed(shown, { _, card -> card.id.toString() }) { at, card ->
        Column(with(Motion) { listItemMotion(shown.size) }.padding(horizontal = margin)) {
            if (at > 0) Hairline()
            DocRow(model, card, showsExcerpt = false)
        }
    }
}

/** 手机书架底栏：平静交代远端同步状态（本地文件夹来源不显示）。 */
private fun LazyListScope.shelfSyncFooter(model: AppModel, margin: Dp) {
    val remotes = model.places.filter { it.origin.isRemote }
    if (remotes.isEmpty()) return
    val statuses = remotes.mapNotNull { model.status[it.id] }
    val steps = statuses.firstNotNullOfOrNull { it.steps }
    val isSyncing = statuses.any { it.isSyncing }
    val latest = statuses.mapNotNull { it.lastSynced }.maxOrNull()
    val summary = when {
        steps != null -> "正在同步 $steps"
        isSyncing -> "正在同步"
        latest != null -> "上次同步 ${latest.short()}"
        else -> null
    } ?: return
    item("同步状态") {
        Words(summary, digits(12.5f, Use.Ink3), Modifier.padding(horizontal = margin).padding(top = 24.dp, bottom = 8.dp))
    }
}

/** 书架空着时立在架上的空白封面，点一下新建第一篇。 */
@Composable
private fun BlankVolume(model: AppModel, modifier: Modifier = Modifier) {
    val now = look
    val touch = remember { MutableInteractionSource() }
    val isPressed by touch.collectIsPressedAsState()
    val lift by Motion.animateOffsetDp(if (isPressed) (-5).dp else 0.dp, Motion.QUICK_MS, zeroWhenReduced = true)
    val radius = RoundedCornerShape(now.skin.shape.radius.coerceAtMost(6.dp))
    Column(
        modifier
            .width(148.dp)
            .clickable(touch, null, role = Role.Button, onClick = model::newDoc)
            .semantics { contentDescription = "新建第一篇" },
        horizontalAlignment = Alignment.CenterHorizontally,
    ) {
        Box(
            Modifier.fillMaxWidth()
                .aspectRatio(CoverArt.WIDTH / CoverArt.HEIGHT)
                .offset(y = lift)
                .background(now[Use.CoverPaper], radius)
                .border(1.dp, now[Use.Edge], radius)
                .pointerHover(now[Use.Wash].copy(alpha = 0.35f), radius),
            Alignment.Center,
        ) {
            Column(horizontalAlignment = Alignment.CenterHorizontally, verticalArrangement = Arrangement.spacedBy(8.dp)) {
                Icon(Glyph.Add, use = Use.Ink2, size = 24.dp)
                Words("新建第一篇", style(Voice.Ui, 13.5f, 550, Use.Ink2))
            }
        }
    }
}

/** 封面立在架子上，架子两头一直伸到屏幕外面。书多了放两层，封面小一点，一眼看得到六本。 */
@Composable
private fun Strip(model: AppModel, margin: Dp) {
    val isTall = model.books.size > 4
    val gap = if (isTall) 9.dp else 14.dp
    val each = if (isTall) 118.dp else 154.dp
    val board = (each - gap * 2) * (CoverArt.HEIGHT / CoverArt.WIDTH)
    Box(Modifier.padding(top = 20.dp).height(if (isTall) board * 2 + TIER + 32.dp else Dp.Unspecified)) {
        Hairline(Modifier.offset(y = board), Use.Edge)
        if (isTall) Hairline(Modifier.offset(y = board + TIER + board), Use.Edge)
        // 新来的书排到前面时，还停在最左边。
        LazyRow(contentPadding = PaddingValues(horizontal = margin - gap)) {
            itemsIndexed(model.books.chunked(if (isTall) 2 else 1)) { _, pair ->
                Column { for (book in pair) Volume(model, book, gap, Modifier.width(each).height(if (isTall) board + TIER else Dp.Unspecified)) }
            }
        }
    }
}

/** 一层书底下写字的地方，连着上面那层到下面那层的空当。 */
private val TIER = 52.dp

/** 架子的板是一整条，从左到右，没放满的一层也到头。 */
private fun LazyListScope.grid(model: AppModel, margin: Dp, count: Int, each: Dp, showsAll: Boolean, toggle: () -> Unit) {
    // 书太多就先摆两层，不把“最近”挤到底下去。
    val rows = model.books.chunked(count)
    val isLong = rows.size > 2
    // 不拿书当记号：新来的书排到前面时，列表还停在顶上。
    items(if (isLong && !showsAll) rows.take(2) else rows) { row ->
        Box(Modifier.padding(horizontal = margin - 16.dp).padding(top = 20.dp).fillMaxWidth()) {
            Hairline(Modifier.offset(y = (each - 32.dp) * (CoverArt.HEIGHT / CoverArt.WIDTH)), Use.Edge)
            Row { for (book in row) Volume(model, book, 16.dp, Modifier.width(each)) }
        }
    }
    if (isLong) item("全部") {
        Row(Modifier.fillMaxWidth().padding(horizontal = margin - 12.dp).padding(top = 4.dp), Arrangement.End) {
            Row(Modifier.clickable(role = Role.Button, onClick = toggle).height(48.dp).padding(horizontal = 12.dp), Arrangement.spacedBy(4.dp), Alignment.CenterVertically) {
                Words(if (showsAll) "收起" else "全部 ${model.books.size} 本", style(Voice.Ui, 14f, 500, Use.Ink2))
                Icon(Glyph.Next, Modifier.rotate(if (showsAll) -90f else 90f), size = 18.dp)
            }
        }
    }
}

/** 立在架子上的一本，下面写着有几篇。按下去时抽出来一点，长按出整本文集菜单。 */
@OptIn(ExperimentalFoundationApi::class)
@Composable
private fun Volume(model: AppModel, book: Book, gap: Dp, modifier: Modifier) {
    val touch = remember { MutableInteractionSource() }
    val isPressed by touch.collectIsPressedAsState()
    val lift by Motion.animateOffsetDp(if (isPressed) (-5).dp else 0.dp, Motion.QUICK_MS, zeroWhenReduced = true)
    val isSyncing = model.status[book.place]?.isSyncing == true
    var isMenuOpen by remember { mutableStateOf(false) }
    var isRenaming by remember { mutableStateOf(false) }
    val canWrite = model.placeOf(book.place)?.isReadOnly == false

    Column(
        modifier.combinedClickable(
            interactionSource = touch,
            indication = null,
            onLongClickLabel = "文集菜单",
            onLongClick = { isMenuOpen = true },
            onClick = { model.section = Section.OfBook(book.id) },
        ).clearAndSetSemantics { contentDescription = "${book.name}，${book.count} 篇"; role = Role.Button },
    ) {
        Box(Modifier.padding(horizontal = gap).fillMaxWidth().offset(y = lift)) {
            Cover(book, Modifier.fillMaxWidth())
            if (isSyncing) {
                Box(Modifier.align(Alignment.BottomStart).fillMaxWidth().height(2.dp).background(look[Use.Accent].copy(alpha = 0.85f)))
            }
            DropdownMenu(isMenuOpen, { isMenuOpen = false }) {
                if (canWrite) {
                    Choice("在这里新建", Glyph.Add) {
                        isMenuOpen = false
                        model.section = Section.OfBook(book.id)
                        model.newDoc()
                    }
                    if (book.folder.isNotEmpty()) {
                        Choice("改名…", Glyph.Edit) {
                            isMenuOpen = false
                            isRenaming = true
                        }
                    }
                }
                if (book.place in model.serverSites) {
                    Choice("公开到网站…", Glyph.Globe) {
                        isMenuOpen = false
                        model.serverBookPublishTarget = com.welape.markio.docs.ServerBookPublishTarget(book.place, book.folder)
                    }
                }
                Choice("导出电子书 (.epub)…", Glyph.Shelf) {
                    isMenuOpen = false
                    model.exportingBookEpub = book
                }
                Choice("导出成网站…", Glyph.Globe) {
                    isMenuOpen = false
                    model.siteExportScope = com.welape.markio.docs.SiteExportScope.OfBook(book)
                }
                if (canWrite && book.folder.isNotEmpty()) {
                    Split()
                    Choice("删除", Glyph.Bin, Use.Bad) {
                        isMenuOpen = false
                        model.files.trash(listOf(com.welape.markio.model.Where(book.place, book.folder)), isSure = false)
                    }
                }
            }
        }
        Row(Modifier.padding(horizontal = gap).padding(top = 10.dp).fillMaxWidth(), Arrangement.SpaceBetween, Alignment.CenterVertically) {
            Words("${book.count} 篇", digits(13f, Use.Ink2))
            // 来源都一样时不用说在哪里。
            if (model.showsPlaces) model.placeOf(book.place)?.let { Icon(it.glyph, use = Use.Ink3, size = 16.dp) }
        }
    }
    if (isRenaming) {
        NameDialog("改名", book.name, { isRenaming = false }) { next ->
            model.files.rename(com.welape.markio.model.Where(book.place, book.folder), next)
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
