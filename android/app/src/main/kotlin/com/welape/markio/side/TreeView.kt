package com.welape.markio.side

import android.os.SystemClock
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.focusable
import androidx.compose.foundation.gestures.awaitEachGesture
import androidx.compose.foundation.gestures.awaitFirstDown
import androidx.compose.foundation.gestures.scrollBy
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyListState
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.material3.DropdownMenu
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.rotate
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.focus.onFocusChanged
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.hapticfeedback.HapticFeedbackType
import androidx.compose.ui.input.key.Key
import androidx.compose.ui.input.key.KeyEvent
import androidx.compose.ui.input.key.KeyEventType
import androidx.compose.ui.input.key.isAltPressed
import androidx.compose.ui.input.key.isCtrlPressed
import androidx.compose.ui.input.key.isShiftPressed
import androidx.compose.ui.input.key.key
import androidx.compose.ui.input.key.onKeyEvent
import androidx.compose.ui.input.key.type
import androidx.compose.ui.input.key.utf16CodePoint
import androidx.compose.ui.input.pointer.PointerType
import androidx.compose.ui.input.pointer.isAltPressed
import androidx.compose.ui.input.pointer.isCtrlPressed
import androidx.compose.ui.input.pointer.isSecondaryPressed
import androidx.compose.ui.input.pointer.isShiftPressed
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.layout.onGloballyPositioned
import androidx.compose.ui.layout.positionInRoot
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalHapticFeedback
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.onClick
import androidx.compose.ui.semantics.onLongClick
import androidx.compose.ui.semantics.role
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.semantics.stateDescription
import androidx.compose.ui.unit.dp
import com.welape.markio.design.Glyph
import com.welape.markio.design.Icon
import com.welape.markio.design.Motion
import com.welape.markio.design.Use
import com.welape.markio.design.Voice
import com.welape.markio.design.Words
import com.welape.markio.design.look
import com.welape.markio.design.style
import com.welape.markio.docs.DocColorDot
import com.welape.markio.docs.FileMenu
import com.welape.markio.docs.FolderChoices
import com.welape.markio.docs.NameRow
import com.welape.markio.docs.SortMenu
import com.welape.markio.docs.glyph
import com.welape.markio.library.FileNode
import com.welape.markio.model.AppModel
import com.welape.markio.model.Files
import com.welape.markio.model.Where
import com.welape.markio.model.above
import com.welape.markio.model.editor
import com.welape.markio.model.key
import com.welape.markio.model.name
import com.welape.markio.model.showInTree
import com.welape.markio.openDocWindow
import com.welape.markio.places.PlaceChoices
import com.welape.markio.places.PlaceMark
import com.welape.markio.places.glyph
import com.welape.markio.shell.Choice
import com.welape.markio.platform.takesFiles
import com.welape.markio.shell.Split
import com.welape.markio.side.TreeState.Row as Line
import kotlinx.coroutines.launch
import kotlinx.coroutines.withTimeoutOrNull

/** 文件树：收藏、最近、一层层的文件夹。点一下看，点两下固定住，按住出菜单，按住拖动是挪地方。 */
@Composable
internal fun TreeView(model: AppModel) {
    val tree = model.side.tree
    val files = model.files
    val list = rememberLazyListState()
    val focus = remember { FocusRequester() }
    var menu by remember { mutableStateOf<String?>(null) }
    var isSorting by remember { mutableStateOf(false) }
    val drag = remember { Dragging(model, list) }
    val typed = remember { Letters() }
    LaunchedEffect(files.trees, files.stars, files.recents, files.order, files.showsExtras, files.naming, model.places) { tree.build() }
    // 停在最上面的，上面多出“最近”“收藏”来也还停在最上面，不被顶下去。
    remember(tree.rows) { if (list.firstVisibleItemIndex == 0 && list.firstVisibleItemScrollOffset == 0) list.requestScrollToItem(0) }
    // 跟着正开着的那一篇：换了标签，树自动展开到它。
    val now = model.doc?.let(model::find)?.takeIf { !it.isLoose }?.let { Where(it.place, it.path) }
    LaunchedEffect(now, model.isLoaded) { if (now != null && files.followsDoc && now.key !in tree.picked) tree.reveal(now) }
    var reached by remember { mutableIntStateOf(0) }
    LaunchedEffect(tree.goal, tree.rows) {
        // 去过了就不再去：名单随时会换，人也许已经翻到别处了。
        val goal = tree.goal?.takeIf { it.turn != reached } ?: return@LaunchedEffect
        val at = tree.rows.indexOfFirst { it.id == goal.id }
        if (at >= 0) reached = goal.turn
        val seen = list.layoutInfo.visibleItemsInfo
        if (at >= 0 && (seen.isEmpty() || at <= seen.first().index || at >= seen.last().index - 1)) Motion.scrollList(list, maxOf(0, at - 3))
    }
    Box(
        Modifier.fillMaxSize().takesFiles(model, drag::hover, drag::folder).onGloballyPositioned { drag.origin = it.positionInRoot() }.focusRequester(focus).onFocusChanged { model.isInTree = it.hasFocus }
            .onKeyEvent { press(it, model, typed) { id -> menu = id } }.focusable(),
    ) {
        LazyColumn(Modifier.fillMaxSize(), list, PaddingValues(top = 2.dp, bottom = 60.dp)) {
            items(tree.rows, { it.id }, { it::class }) { row ->
                Box(Modifier.fillMaxWidth()) {
                    TreeLine(model, row, drag, { focus.requestFocus() }) { menu = row.id }
                    Box(Modifier.align(Alignment.BottomEnd)) { TreeMenu(model, row, menu == row.id) { menu = null } }
                }
            }
        }
        // 树底下空着的地方，和右下角的一个钮，管整棵树怎么排。
        Box(Modifier.align(Alignment.BottomEnd).padding(8.dp)) {
            Box(Modifier.size(42.dp).clip(SHAPE).background(look[Use.Side]).clickable(role = Role.Button) { isSorting = true }.semantics { contentDescription = "排列" }, Alignment.Center) { Icon(Glyph.Sort, use = Use.SideInk2, size = 20.dp) }
            SortMenu(files, isSorting, {
                Choice("跟着正开着的那一篇", isOn = files.followsDoc) { isSorting = false; files.followsDoc = !files.followsDoc }
                Choice("全部收起") { isSorting = false; tree.shutAll() }
            }) { isSorting = false }
        }
        drag.label?.let { (text, at) ->
            Box(Modifier.padding(start = 40.dp).align(Alignment.TopStart).padding(top = with(LocalDensity.current) { maxOf(0f, at - 24f).toDp() }).background(look[Use.Raised], SHAPE).border(1.dp, look[Use.Accent], SHAPE).padding(10.dp, 6.dp)) {
                Words(text, style(Voice.Ui, 13.5f, 550))
            }
        }
    }
}

/** 连着打的几个字，隔一会儿就从头算。 */
private class Letters {
    private var text = ""
    private var at = 0L
    fun add(letter: Char): String {
        val now = SystemClock.uptimeMillis()
        text = if (now - at < 800) text + letter else "$letter"
        at = now
        return text
    }
}

private fun press(event: KeyEvent, model: AppModel, typed: Letters, menu: (String) -> Unit): Boolean {
    val tree = model.side.tree
    if (event.type != KeyEventType.KeyDown || model.files.naming != null || event.isCtrlPressed || event.isAltPressed) return false
    when (event.key) {
        Key.DirectionUp -> tree.move(-1, event.isShiftPressed)
        Key.DirectionDown -> tree.move(1, event.isShiftPressed)
        Key.DirectionRight -> tree.goIn()
        Key.DirectionLeft -> tree.goOut()
        Key.MoveHome -> tree.moveToEnd(false)
        Key.MoveEnd -> tree.moveToEnd(true)
        Key.Enter, Key.NumPadEnter -> when (val row = tree.leadRow) {
            is Line.File -> if (row.node.isFolder) tree.toggle(row.own) else { model.files.open(row.own); model.editor?.grab() }
            is Line.Source -> tree.toggle(row.own)
            else -> open(model, row ?: return false, isPassing = false)
        }
        Key.F2 -> model.renamePicked()
        Key.Delete -> tree.chosen.takeIf { it.isNotEmpty() }?.let { model.files.trash(it) } ?: return false
        Key.Menu -> tree.lead?.let(menu)
        else -> {
            val unit = event.utf16CodePoint
            if (unit <= 32 || Character.isISOControl(unit)) return false
            tree.jump(typed.add(unit.toChar()))
        }
    }
    return true
}

private fun open(model: AppModel, row: Line, isPassing: Boolean) {
    when (row) {
        is Line.Starred -> if (row.star.isFolder) model.showInTree(Where(row.star.place, row.star.path)).also { model.side.tree.set(Where(row.star.place, row.star.path), true) } else model.files.open(Where(row.star.place, row.star.path), isPassing = isPassing)
        is Line.Seen -> model.act { model.reopen(row.one, isPassing) }
        is Line.File -> if (row.node.isFolder) model.side.tree.toggle(row.own) else model.files.open(row.own, isPassing = isPassing)
        is Line.Source -> model.side.tree.toggle(row.own)
        else -> Unit
    }
}

@Composable
private fun TreeLine(model: AppModel, row: Line, drag: Dragging, focus: () -> Unit, menu: () -> Unit) {
    val tree = model.side.tree
    val files = model.files
    if (row is Line.Head) return Row(
        Modifier.fillMaxWidth().clickable(role = Role.Button) { tree.toggle(row.part) }.semantics { stateDescription = if (row.isOpen) "展开着" else "收着" }.padding(start = 18.dp, end = 14.dp).heightIn(min = 34.dp),
        Arrangement.spacedBy(4.dp), Alignment.CenterVertically,
    ) {
        Words(row.part.title, style(Voice.Ui, 13f, 600, Use.SideInk2))
        Icon(Glyph.Next, Modifier.rotate(if (row.isOpen) 90f else 0f), Use.SideInk2, 16.dp)
    }
    if (row is Line.Fresh) return Box(Modifier.background(look[Use.Side])) {
        NameRow(if (row.isFolder) Glyph.Folder else Glyph.Doc, if (row.isFolder) "文件夹的名字" else "文档的名字", "", { files.name(it) }, Modifier.padding(start = 16.dp + 14.dp * minOf(row.depth, 9), end = 12.dp).heightIn(min = HEIGHT), 15f, 22.dp) { files.naming = null }
    }
    if (row is Line.File && (files.naming as? Files.Naming.Old)?.own == row.own) return NameRow(
        glyph(row.node.kind), "名字", files.nameToEdit(row.own), { files.name(it) }, Modifier.padding(start = 16.dp + 14.dp * minOf(row.depth, 9), end = 12.dp).heightIn(min = HEIGHT), 15f, 22.dp,
    ) { files.naming = null }
    val now = model.doc?.let(model::find)?.let { Where(it.place, it.path) }
    val isPicked = row.id in tree.picked || tree.picked.isEmpty() && tree.isNow(row, model.doc, now)
    val isGoal = drag.goal == row.id
    val latest by rememberUpdatedState(row)
    val scope = rememberCoroutineScope()
    val haptic = LocalHapticFeedback.current
    val context = LocalContext.current
    fun openApart(target: Line) {
        when (target) {
            is Line.Seen -> context.openDocWindow(target.one.id)
            is Line.Starred -> if (!target.star.isFolder) model.act {
                val id = model.library.id(target.star.path, target.star.place)
                context.openDocWindow(id)
            }
            is Line.File -> if (!target.node.isFolder) model.act {
                val id = model.library.id(target.own.path, target.own.place)
                context.openDocWindow(id)
            }
            else -> Unit
        }
    }
    val gesture = Modifier.pointerInput(row.id) {
        var tapped = 0L
        awaitEachGesture {
            val down = awaitFirstDown()
            val event = currentEvent
            val isMouse = down.type == PointerType.Mouse
            val isAlt = event.keyboardModifiers.isAltPressed
            if (isMouse && event.buttons.isSecondaryPressed) {
                focus()
                if (latest.id !in tree.picked) tree.pick(latest.id)
                down.consume()
                return@awaitEachGesture menu()
            }
            val reach = if (event.keyboardModifiers.isShiftPressed) TreeState.Reach.Extend else if (event.keyboardModifiers.isCtrlPressed) TreeState.Reach.Toggle else TreeState.Reach.Only
            var isOver = false
            var last = down.position
            // 鼠标按着就能拖；手指要先按住一会儿，不然是在翻。
            val isQuick = withTimeoutOrNull(if (isMouse) Long.MAX_VALUE / 2 else viewConfiguration.longPressTimeoutMillis) {
                while (true) {
                    val change = awaitPointerEvent().changes.firstOrNull { it.id == down.id } ?: return@withTimeoutOrNull false.also { isOver = true }
                    last = change.position
                    if (!change.pressed) return@withTimeoutOrNull true.also { if (change.isConsumed) isOver = true else change.consume() }
                    if (change.isConsumed) return@withTimeoutOrNull false.also { isOver = true }
                    if ((change.position - down.position).getDistance() > viewConfiguration.touchSlop) return@withTimeoutOrNull false.also { isOver = !isMouse }
                }
                @Suppress("UNREACHABLE_CODE") false
            }
            if (isOver) return@awaitEachGesture
            if (isQuick == true) {
                focus()
                if (reach != TreeState.Reach.Only) return@awaitEachGesture tree.pick(latest.id, reach)
                tree.pick(latest.id)
                val time = SystemClock.uptimeMillis()
                val isDouble = time - tapped < viewConfiguration.doubleTapTimeoutMillis
                tapped = time
                if (isAlt) {
                    if (isDouble) openApart(latest)
                    return@awaitEachGesture
                }
                // 点两下是固定住，不再是看一眼。
                if (isDouble) model.doc?.let(model.tabs::keep) else open(model, latest, isPassing = true)
                return@awaitEachGesture
            }
            // 按住了：先选中它，松手出菜单，拖动就挪。
            haptic.performHapticFeedback(HapticFeedbackType.LongPress)
            focus()
            if (latest.id !in tree.picked) tree.pick(latest.id)
            var isDragging = false
            while (true) {
                val change = awaitPointerEvent().changes.firstOrNull { it.id == down.id } ?: break
                if (!isDragging && (change.position - last).getDistance() > viewConfiguration.touchSlop) isDragging = drag.begin(latest)
                if (isDragging) drag.move(change.position, latest.id) { by -> scope.launch { drag.list.scrollBy(by) } }
                change.consume()
                if (!change.pressed) {
                    if (isDragging) drag.drop() else if (!isMouse) menu()
                    break
                }
            }
            if (isDragging) drag.end()
        }
    }
    val open = { tree.pick(row.id); open(model, row, isPassing = true) }
    SideLine(
        row.name,
        gesture.semantics(mergeDescendants = true) {
            role = Role.Button
            onClick { open(); true }
            onLongClick("更多") { tree.pick(row.id); menu(); true }
            if (row is Line.File && row.node.isFolder || row is Line.Source) stateDescription = if (if (row is Line.File) row.isOpen else (row as Line.Source).isOpen) "展开着" else "收着"
        }.then(if (isGoal) Modifier.border(1.5.dp, look[Use.Accent], SHAPE) else Modifier),
        row.depth, isPicked,
        icon = { use ->
            when (row) {
                is Line.Source -> Icon(Glyph.Next, Modifier.rotate(if (row.isOpen) 90f else 0f), use, 18.dp)
                is Line.File -> if (row.node.isFolder) Icon(Glyph.Next, Modifier.rotate(if (row.isOpen) 90f else 0f), use, 18.dp) else Icon(glyph(row.node.kind), use = use, size = 18.dp)
                is Line.Starred -> Icon(if (row.star.isFolder) Glyph.Folder else glyph(FileNode.Kind.of(row.star.path)), use = use, size = 18.dp)
                is Line.Seen -> Icon(glyph(FileNode.Kind.of(if (row.one.place == null) row.one.name else row.one.path)), use = use, size = 18.dp)
                else -> Unit
            }
        },
    ) { use ->
        when (row) {
            is Line.Source -> PlaceMark(model.status[row.place.id], use)
            is Line.File -> {
                val docCard = if (row.node.kind == FileNode.Kind.DOC) model.docs.firstOrNull { it.place == row.own.place && it.path == row.own.path } else null
                DocColorDot(docCard?.color)
                if (docCard?.isPinned == true) Icon(Glyph.Pin, use = Use.Accent, size = 14.dp)
                if (row.node.isAway || row.node.isLater) Icon(Glyph.Get, Modifier.semantics { contentDescription = "还没下载" }, use, 16.dp)
            }
            is Line.Starred -> if (row.name in tree.twins) Whereabouts(row.star.path.substringBeforeLast('/', "").substringAfterLast('/'), use)
            is Line.Seen -> if (row.name in tree.twins && row.one.place != null) Whereabouts(row.one.path.substringBeforeLast('/', "").substringAfterLast('/'), use)
            else -> Unit
        }
    }
}

/** 正拖着的几个，和要放到哪一行。 */
private class Dragging(private val model: AppModel, val list: LazyListState) {
    var goal by mutableStateOf<String?>(null); private set
    var label by mutableStateOf<Pair<String, Float>?>(null); private set
    var origin = Offset.Zero
    private var files = emptyList<Where>()
    private var into: Where? = null

    fun begin(row: Line): Boolean {
        files = (if (row is Line.File) model.side.tree.chosen else emptyList()).filter { model.isWritable(it.place) }
        return files.isNotEmpty()
    }

    /** `at` 是从 `id` 那一行的左上角量起的。 */
    fun move(at: Offset, id: String, scroll: (Float) -> Unit) {
        val rows = list.layoutInfo.visibleItemsInfo
        val y = (rows.firstOrNull { it.key == id }?.offset ?: return) + at.y
        label = (if (files.size == 1) files[0].name else "${files.size} 个") to y
        val near = 40f
        if (y < near) scroll(-12f) else if (y > list.layoutInfo.viewportEndOffset - near) scroll(12f)
        val over = rows.firstOrNull { y >= it.offset && y < it.offset + it.size }?.key
        val row = model.side.tree.rows.firstOrNull { it.id == over }
        into = folder(row)?.takeIf { model.files.canMove(files, it) }
        goal = into?.key
    }

    /** 别的应用拖着文件从上面过。 */
    fun hover(at: Offset?) { goal = at?.let(::folder)?.key }

    /** 窗口里这个地方是哪个文件夹。空着的地方放进正看着的那一个。 */
    fun folder(at: Offset): Where? {
        val y = at.y - origin.y
        val over = list.layoutInfo.visibleItemsInfo.firstOrNull { y >= it.offset && y < it.offset + it.size }?.key
        return (folder(model.side.tree.rows.firstOrNull { it.id == over }) ?: model.files.room())?.takeIf { model.isWritable(it.place) }
    }

    /** 停在文件上，就是放进它旁边那个文件夹。 */
    private fun folder(row: Line?) = when (row) { is Line.Source -> row.own; is Line.File -> if (row.node.isFolder) row.own else row.own.above; else -> null }

    fun drop() { into?.let { model.files.move(files, it) } }
    fun end() { goal = null; label = null; into = null; files = emptyList() }
}

@Composable
private fun TreeMenu(model: AppModel, row: Line, isOpen: Boolean, close: () -> Unit) {
    val tree = model.side.tree
    when (row) {
        is Line.File -> FileMenu(model, tree.chosen.takeIf { row.own in it } ?: listOf(row.own), isOpen, close = close)
        is Line.Starred -> FileMenu(model, listOf(Where(row.star.place, row.star.path)), isOpen, close = close)
        is Line.Seen -> FileMenu(model, listOfNotNull(row.one.place?.let { Where(it, row.one.path) }), isOpen, extra = { Choice("从最近里去掉", Glyph.Close) { close(); model.files.forgetRecent(row.one.id) } }, close = close)
        is Line.Source -> DropdownMenu(isOpen, close) {
            FolderChoices(model, row.own, close)
            Split()
            PlaceChoices(model, row.place, close)
        }
        else -> Unit
    }
}
