package com.welape.markio.docs

import androidx.compose.foundation.ExperimentalFoundationApi
import androidx.compose.foundation.clickable
import androidx.compose.foundation.combinedClickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.RowScope
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyListScope
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.pulltorefresh.PullToRefreshBox
import androidx.compose.material3.pulltorefresh.PullToRefreshDefaults
import androidx.compose.material3.pulltorefresh.rememberPullToRefreshState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.dp
import com.welape.markio.design.Glyph
import com.welape.markio.design.Hairline
import com.welape.markio.design.Icon
import com.welape.markio.design.SectionTitle
import com.welape.markio.design.Use
import com.welape.markio.design.Voice
import com.welape.markio.design.Words
import com.welape.markio.design.digits
import com.welape.markio.design.look
import com.welape.markio.design.style
import com.welape.markio.library.FileNode
import com.welape.markio.library.FileTree
import com.welape.markio.library.Place
import com.welape.markio.library.Recent
import com.welape.markio.model.AppModel
import com.welape.markio.model.AppModel.Section
import com.welape.markio.model.Files
import com.welape.markio.model.Where
import com.welape.markio.model.div
import com.welape.markio.model.key
import com.welape.markio.model.short
import com.welape.markio.places.PlaceMark
import com.welape.markio.places.PlaceMenu
import com.welape.markio.places.glyph
import com.welape.markio.platform.takesFiles
import com.welape.markio.shell.Action
import com.welape.markio.shell.Choice
import com.welape.markio.shell.Screen
import com.welape.markio.shell.Split
import kotlinx.coroutines.launch

/** 手机上的文件：一层一层点进去。最外面一层先是最近打开的。`folder` 空的就是最外面。 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun FilesScreen(model: AppModel, folder: Where?) {
    val files = model.files
    val here = folder ?: files.outside()
    var menu by remember { mutableStateOf("") }
    var isPulling by remember { mutableStateOf(false) }
    val scope = rememberCoroutineScope()
    val list = rememberLazyListState()
    LaunchedEffect(Unit) { files.watch(); files.loadRecents() }

    val room = (here ?: files.room())?.takeIf { model.isWritable(it.place) }
    fun make(isFolder: Boolean) {
        val at = room ?: return
        // 几处来源并排摆着的那一层放不了东西，先走进去。
        if (here == null) model.section = Section.InFolder(at)
        files.naming = Files.Naming.Fresh(at, isFolder)
    }
    val actions = listOfNotNull(Action(Glyph.Sort, "排列") { menu = "排列" }, room?.let { Action(Glyph.Add, "新建") { menu = "新建" } }, if (folder == null) Action(Glyph.More, "更多") { menu = "更多" } else null)
    Screen(folder?.let(files::title) ?: "文件", back = folder?.let { { model.back(); Unit } }, actions = actions, menu = {
        SortMenu(files, menu == "排列") { menu = "" }
        DropdownMenu(menu == "新建", { menu = "" }) {
            Choice("新建文档", Glyph.NewDoc) { menu = ""; make(false) }
            Choice("新建文件夹", Glyph.NewFolder) { menu = ""; make(true) }
        }
        OpenMenu(model, menu == "更多") { menu = "" }
    }) { around ->
        val nodes = here?.let(files::children).orEmpty()
        val recents = if (folder == null) files.recents.take(6) else emptyList()
        val isReady = model.isLoaded && (here == null || files.trees[here.place]?.isPartial == false)
        val fresh = files.naming as? Files.Naming.Fresh
        val isNaming = fresh != null && fresh.folder == here
        if (nodes.isEmpty() && recents.isEmpty() && here != null && isReady && !isNaming) Empty(Glyph.Folder, "还没有文件")
        val pull = rememberPullToRefreshState()
        PullToRefreshBox(
            isPulling, {
                isPulling = true
                scope.launch {
                    for (place in here?.let { listOf(it.place) } ?: model.places.map { it.id }) model.attempt { model.library.refresh(place) }
                    isPulling = false
                }
            }, Modifier.fillMaxSize().takesFiles(model) { room }, pull,
            indicator = {
                PullToRefreshDefaults.Indicator(pull, isPulling, Modifier.align(Alignment.TopCenter).padding(top = around.calculateTopPadding()), look[Use.Raised], look[Use.Accent])
            },
        ) {
            LazyColumn(Modifier.fillMaxSize(), list, around) {
                if (recents.isNotEmpty()) recent(model, recents)
                if (here == null) itemsIndexed(model.places, { _, place -> "源${place.id}" }) { at, place -> PlaceLine(model, place, at > 0) } else {
                    if (isNaming) item("起名") { NameRow(if (fresh.isFolder) Glyph.Folder else Glyph.Doc, if (fresh.isFolder) "文件夹的名字" else "文档的名字", "", { files.name(it) }) { files.naming = null } }
                    itemsIndexed(nodes, { _, node -> node.path }, { _, node -> node.isFolder }) { at, node -> FileLine(model, here.copy(path = node.path), node, at > 0 || isNaming) }
                }
            }
        }
        // 起名的那一行也许在屏幕外面。
        LaunchedEffect(isNaming) { if (isNaming) com.welape.markio.design.Motion.scrollList(list, if (recents.isEmpty()) 0 else recents.size + 2) }
    }
}

private fun LazyListScope.recent(model: AppModel, recents: List<Recent>) {
    item("最近") {
        Row(Modifier.fillMaxWidth().clickable(role = Role.Button) { model.section = Section.All }.padding(start = 20.dp, end = 14.dp, top = 8.dp).heightIn(min = 48.dp).semantics(mergeDescendants = true) { contentDescription = "最近，看全部" }, verticalAlignment = Alignment.CenterVertically) {
            SectionTitle("最近", Modifier.weight(1f))
            Words("全部", style(Voice.Ui, 14.5f, use = Use.Ink2))
            Icon(Glyph.Next, use = Use.Ink3, size = 20.dp)
        }
    }
    // 同名的几个，说在哪个文件夹。
    val twins = recents.groupBy { it.name }.filterValues { it.size > 1 }.keys
    itemsIndexed(recents, { _, one -> "近${one.id}" }) { at, one ->
        var isOpen by remember { mutableStateOf(false) }
        val own = one.place?.let { Where(it, one.path) }
        Box {
            Line(glyph(FileNode.Kind.of(own?.path ?: one.name)), one.name, isFolder = false, at > 0, { model.act { model.reopen(one) } }, { isOpen = true }) {
                if (one.name in twins && own != null && '/' in own.path) Words(own.path.substringBeforeLast('/').substringAfterLast('/'), style(Voice.Ui, 13.5f, use = Use.Ink3))
            }
            Box(Modifier.align(Alignment.BottomEnd)) {
                FileMenu(model, listOfNotNull(own), isOpen, extra = {
                    Choice("从最近里去掉", Glyph.Close) { isOpen = false; model.files.forgetRecent(one.id) }
                }) { isOpen = false }
            }
        }
    }
    item("文件") { SectionTitle("文件", Modifier.padding(start = 20.dp, top = 24.dp, bottom = 6.dp)) }
}

/** 一处来源，点进去是它最外面一层。 */
@Composable
private fun PlaceLine(model: AppModel, place: Place, isRuled: Boolean) {
    var isOpen by remember { mutableStateOf(false) }
    Box {
        Line(place.glyph, place.name, isFolder = true, isRuled, { model.section = Section.InFolder(Where(place.id, "")) }, { isOpen = true }) { PlaceMark(model.status[place.id]) }
        Box(Modifier.align(Alignment.BottomEnd)) { PlaceMenu(model, place, isOpen) { isOpen = false } }
    }
}

/** 一个文件或者文件夹。点了打开，按住出菜单，往左划能改名、删除。 */
@Composable
private fun FileLine(model: AppModel, own: Where, node: FileNode, isRuled: Boolean) {
    val files = model.files
    if ((files.naming as? Files.Naming.Old)?.own == own) return NameRow(glyph(node.kind), "名字", files.nameToEdit(own), { files.name(it) }) { files.naming = null }
    var isOpen by remember(own.key) { mutableStateOf(false) }
    val swipes = if (!model.isWritable(own.place)) emptyList() else listOf(
        Action(Glyph.Edit, "改名", true, Use.Accent) { files.naming = Files.Naming.Old(own) }, Action(Glyph.Bin, "删除", true, Use.Bad) { files.trash(listOf(own)) },
    )
    Box {
        Swipe(swipes) {
            Line(glyph(node.kind), node.name, node.isFolder, isRuled, { if (node.isFolder) model.section = Section.InFolder(own) else files.open(own) }, { isOpen = true }) {
                if (files.isStarred(own)) Icon(Glyph.Starred, Modifier.semantics { contentDescription = "收藏了" }, Use.Lamp, 16.dp)
                if (node.isAway || node.isLater) Icon(Glyph.Get, Modifier.semantics { contentDescription = "还没下载" }, Use.Ink3, 17.dp)
                if (!node.isFolder) Words(node.modified.short(), digits(13f))
            }
        }
        Box(Modifier.align(Alignment.BottomEnd)) { FileMenu(model, listOf(own), isOpen) { isOpen = false } }
    }
}

@OptIn(ExperimentalFoundationApi::class)
@Composable
private fun Line(glyph: Glyph, name: String, isFolder: Boolean, isRuled: Boolean, act: () -> Unit, more: () -> Unit, trailing: @Composable RowScope.() -> Unit) = Box {
    if (isRuled) Hairline(Modifier.padding(start = 56.dp, end = 20.dp))
    Row(
        Modifier.fillMaxWidth().combinedClickable(role = Role.Button, onLongClickLabel = "更多", onLongClick = more, onClick = act).padding(start = 20.dp, end = if (isFolder) 12.dp else 20.dp).heightIn(min = 52.dp).padding(vertical = 8.dp),
        Arrangement.spacedBy(8.dp), Alignment.CenterVertically,
    ) {
        Box(Modifier.width(28.dp), Alignment.CenterStart) { Icon(glyph, use = if (isFolder) Use.Accent else Use.Ink2, size = 22.dp) }
        Words(name, style(Voice.Ui, 16.5f, if (isFolder) 550 else 400), Modifier.weight(1f), keepsTail = true)
        trailing()
        if (isFolder) Icon(Glyph.Next, use = Use.Ink3, size = 20.dp)
    }
}

/** 怎么排，图片和别的文件列不列。 */
@Composable
fun SortMenu(files: Files, isOpen: Boolean, extra: @Composable () -> Unit = {}, close: () -> Unit) = DropdownMenu(isOpen, close) {
    for ((order, name) in listOf(FileTree.Order.NAME to "按名字", FileTree.Order.NAME_DOWN to "按名字倒过来", FileTree.Order.MODIFIED to "新改的在前")) Choice(name, isOn = files.order == order) { close(); files.order = order }
    Split()
    Choice("显示附件", isOn = files.showsExtras) { close(); files.showsExtras = !files.showsExtras }
    extra()
}

/** 每一种文件用什么图标。 */
fun glyph(kind: FileNode.Kind) = when (kind) {
    FileNode.Kind.FOLDER -> Glyph.Folder
    FileNode.Kind.DOC -> Glyph.Doc
    FileNode.Kind.TEXT -> Glyph.Code
    FileNode.Kind.PICTURE -> Glyph.Image
    FileNode.Kind.OTHER -> Glyph.File
}
