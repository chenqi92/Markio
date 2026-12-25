package com.welape.markio.shell

import android.os.SystemClock
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.gestures.awaitEachGesture
import androidx.compose.foundation.gestures.awaitFirstDown
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.itemsIndexed
import androidx.compose.foundation.lazy.rememberLazyListState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.material3.DropdownMenu
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.derivedStateOf
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.alpha
import androidx.compose.ui.draw.clip
import androidx.compose.ui.hapticfeedback.HapticFeedbackType
import androidx.compose.ui.input.pointer.PointerType
import androidx.compose.ui.input.pointer.isSecondaryPressed
import androidx.compose.ui.input.pointer.isTertiaryPressed
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalHapticFeedback
import androidx.compose.ui.semantics.CustomAccessibilityAction
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.customActions
import androidx.compose.ui.semantics.onClick
import androidx.compose.ui.semantics.onLongClick
import androidx.compose.ui.semantics.role
import androidx.compose.ui.semantics.selected
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontStyle
import androidx.compose.ui.unit.dp
import com.welape.markio.design.Glyph
import com.welape.markio.design.Hairline
import com.welape.markio.design.Icon
import com.welape.markio.design.Motion
import com.welape.markio.design.Use
import com.welape.markio.design.Voice
import com.welape.markio.design.Words
import com.welape.markio.design.look
import com.welape.markio.design.pointerHover
import com.welape.markio.design.style
import com.welape.markio.docs.copy
import com.welape.markio.editor.Editor
import com.welape.markio.library.DocID
import com.welape.markio.model.AppModel
import com.welape.markio.model.Tabs
import com.welape.markio.model.Where
import com.welape.markio.model.closeTabs
import com.welape.markio.model.rooms
import com.welape.markio.model.showInTree
import com.welape.markio.model.turn
import com.welape.markio.openDocWindow
import com.welape.markio.side.SHAPE
import kotlinx.coroutines.withTimeoutOrNull

/** 开着的几篇排成一排，最左边是书架。收着侧栏的时候，前面多一个放出来的钮。 */
@Composable
internal fun TabStrip(model: AppModel, modifier: Modifier = Modifier) {
    val tabs = model.tabs
    // 同名的几篇，后面跟上在哪个文件夹。
    val notes = tabs.notes(model::rooms)
    val list = rememberLazyListState()
    var dragging by remember { mutableStateOf<DocID?>(null) }
    var isAll by remember { mutableStateOf(false) }
    LaunchedEffect(model.doc, tabs.list.size) {
        val at = tabs.list.indexOfFirst { it.id == model.doc }
        val seen = list.layoutInfo.visibleItemsInfo.firstOrNull { it.index == at }
        if (at >= 0 && (seen == null || seen.offset < 0 || seen.offset + seen.size > list.layoutInfo.viewportEndOffset)) Motion.scrollList(list, at)
    }
    Box(modifier.fillMaxWidth().background(look[Use.Sunk])) {
        Hairline(Modifier.align(Alignment.BottomStart))
        Row(Modifier.fillMaxWidth().height(TAB), verticalAlignment = Alignment.CenterVertically) {
            if (!model.side.isOut) Knob(Glyph.Menu, "放出侧栏", false) { model.side.put(true) }
            Knob(Glyph.Shelf, "书架", model.doc == null) { model.turn(null) }
            LazyRow(Modifier.weight(1f).fillMaxHeight(), list) {
                itemsIndexed(tabs.list, { _, tab -> tab.id.toString() }) { at, tab ->
                    TabCell(model, tab, notes[tab.id].orEmpty(), dragging == tab.id, with(Motion) { listItemMotion(tabs.list.size) }, { dragging = if (it) tab.id else null }) { x ->
                        // 拖过了旁边那个的一半，就和它换。
                        val rows = list.layoutInfo.visibleItemsInfo
                        val own = rows.firstOrNull { it.key == tab.id.toString() } ?: return@TabCell
                        val over = rows.firstOrNull { own.offset + x >= it.offset && own.offset + x < it.offset + it.size } ?: return@TabCell
                        if (over.index != at) tabs.move(tab.id, over.index)
                    }
                }
            }
            val isTight by remember { derivedStateOf { list.canScrollForward || list.canScrollBackward } }
            if (isTight) Box {
                Knob(Glyph.Down, "全部标签", false) { isAll = true }
                DropdownMenu(isAll, { isAll = false }) { for (tab in tabs.list) Choice(notes[tab.id]?.let { "${tab.name}（$it）" } ?: tab.name, isOn = tab.id == model.doc) { isAll = false; model.turn(tab.id) } }
            }
        }
    }
}

private val TAB = 44.dp

@Composable
private fun Knob(glyph: Glyph, name: String, isOn: Boolean, act: () -> Unit) =
    Box(
        Modifier.width(48.dp).fillMaxHeight()
            .background(if (isOn) look[Use.Page] else look[Use.Sunk])
            .then(if (isOn) Modifier else Modifier.pointerHover(look[Use.Page].copy(alpha = 0.45f), SHAPE))
            .clickable(role = Role.Tab, onClick = act)
            .semantics { contentDescription = name; selected = isOn },
        Alignment.Center,
    ) {
        Icon(glyph, use = if (isOn) Use.Ink else Use.Ink2, size = 21.dp)
    }

@Composable
private fun TabCell(model: AppModel, tab: Tabs.Tab, folder: String, isDragging: Boolean, modifier: Modifier, grab: (Boolean) -> Unit, drag: (Float) -> Unit) {
    val isOn = model.doc == tab.id
    val editor = model.keeping.find(tab.id) as? Editor
    var isMenu by remember { mutableStateOf(false) }
    val haptic = LocalHapticFeedback.current
    val moving by rememberUpdatedState(drag)
    val close = { model.closeTabs(setOf(tab.id)) }
    Box(modifier.fillMaxHeight().alpha(if (isDragging) 0.55f else 1f)) {
        Row(
            Modifier.fillMaxHeight()
                .background(if (isOn) look[Use.Page] else look[Use.Sunk])
                .then(if (isOn) Modifier else Modifier.pointerHover(look[Use.Page].copy(alpha = 0.45f), SHAPE))
                .pointerInput(tab.id) {
                var tapped = 0L
                awaitEachGesture {
                    val down = awaitFirstDown()
                    val isMouse = down.type == PointerType.Mouse
                    if (isMouse && currentEvent.buttons.isTertiaryPressed) return@awaitEachGesture close()
                    if (isMouse && currentEvent.buttons.isSecondaryPressed) return@awaitEachGesture Unit.also { isMenu = true }
                    var isOver = false
                    val isQuick = withTimeoutOrNull(if (isMouse) Long.MAX_VALUE / 2 else viewConfiguration.longPressTimeoutMillis) {
                        while (true) {
                            val change = awaitPointerEvent().changes.firstOrNull { it.id == down.id }
                            if (change == null || change.isConsumed) return@withTimeoutOrNull false.also { isOver = true }
                            if (!change.pressed) return@withTimeoutOrNull true.also { change.consume() }
                            if ((change.position - down.position).getDistance() > viewConfiguration.touchSlop) return@withTimeoutOrNull false.also { isOver = !isMouse }
                        }
                        @Suppress("UNREACHABLE_CODE") false
                    }
                    if (isOver) return@awaitEachGesture
                    if (isQuick == true) {
                        val now = SystemClock.uptimeMillis()
                        if (now - tapped < viewConfiguration.doubleTapTimeoutMillis) model.tabs.keep(tab.id)
                        tapped = now
                        return@awaitEachGesture model.turn(tab.id)
                    }
                    haptic.performHapticFeedback(HapticFeedbackType.LongPress)
                    var isMoving = false
                    while (true) {
                        val change = awaitPointerEvent().changes.firstOrNull { it.id == down.id } ?: break
                        if (!isMoving && (change.position - down.position).getDistance() > viewConfiguration.touchSlop) { isMoving = true; grab(true) }
                        if (isMoving) moving(change.position.x)
                        change.consume()
                        if (!change.pressed) { if (!isMoving && !isMouse) isMenu = true; break }
                    }
                    if (isMoving) grab(false)
                }
            }.semantics(mergeDescendants = true) {
                role = Role.Tab
                selected = isOn
                contentDescription = "标签 ${tab.name}" + if (folder.isEmpty()) "" else "，$folder"
                onClick { model.turn(tab.id); true }
                onLongClick("更多") { isMenu = true; true }
                customActions = listOf(CustomAccessibilityAction("关掉") { close(); true })
            }.padding(start = 14.dp, end = 4.dp).widthIn(min = 84.dp, max = 240.dp),
            Arrangement.spacedBy(6.dp), Alignment.CenterVertically,
        ) {
            if (tab.isPinned) Icon(Glyph.Pin, use = Use.Ink3, size = 14.dp)
            Words(tab.name, style(Voice.Ui, 14.5f, if (isOn) 550 else 420, if (isOn) Use.Ink else Use.Ink2).let { if (tab.isPassing) it.copy(fontStyle = FontStyle.Italic) else it }, Modifier.weight(1f, fill = false), keepsTail = true)
            if (folder.isNotEmpty()) Words(folder, style(Voice.Ui, 12.5f, use = Use.Ink3), Modifier.widthIn(max = 90.dp))
            // 没存进去的是红的，没存的是圆点；正看着的是叉。
            val isWaiting = editor?.isWaiting == true
            Box(Modifier.size(if (isOn) 34.dp else 20.dp), Alignment.Center) {
                if (editor?.trouble != null) Icon(Glyph.Trouble, Modifier.semantics { contentDescription = "没存进去" }, Use.Bad, 16.dp)
                else if (isWaiting) Box(Modifier.size(7.dp).background(look[Use.Ink2], CircleShape).semantics { contentDescription = "还没存" })
                else if (isOn) Box(Modifier.size(32.dp).clip(SHAPE).clickable(role = Role.Button, onClick = close).semantics { contentDescription = "关掉标签" }, Alignment.Center) { Icon(Glyph.Close, use = Use.Ink2, size = 16.dp) }
            }
        }
        if (!isOn) Box(Modifier.align(Alignment.CenterEnd).width(1.dp).height(24.dp).background(look[Use.Line]))
        TabMenu(model, tab, isMenu) { isMenu = false }
    }
}

@Composable
private fun TabMenu(model: AppModel, tab: Tabs.Tab, isOpen: Boolean, close: () -> Unit) = DropdownMenu(isOpen, close) {
    val context = LocalContext.current
    val tabs = model.tabs
    val own = Where(tab.place, tab.path)
    fun then(act: () -> Unit): () -> Unit = { close(); act() }
    Choice("关掉", Glyph.Close, act = then { model.closeTabs(setOf(tab.id)) })
    for ((name, which) in listOf("关掉别的" to Tabs.Others.Rest, "关掉左边的" to Tabs.Others.Left, "关掉右边的" to Tabs.Others.Right, "全部关掉" to Tabs.Others.All)) {
        val ids = tabs.ids(which, tab.id)
        if (ids.isNotEmpty()) Choice(name, act = then { model.closeTabs(ids) })
    }
    val same = tabs.ids(Tabs.Others.All).filterTo(HashSet()) { (model.keeping.find(it) as? Editor)?.canUndo != true }
    if (same.isNotEmpty() && tabs.list.size > 1) Choice("关掉没改过的", act = then { model.closeTabs(same) })
    Split()
    Choice(if (tab.isPinned) "不再固定" else "固定在最前", Glyph.Pin, act = then { tabs.pin(tab.id, !tab.isPinned) })
    Choice("在新窗口打开", Glyph.Out, act = then { context.openDocWindow(tab.id) })
    if (tab.isPassing) Choice("留着这个标签", Glyph.Check, act = then { tabs.keep(tab.id) })
    if (tab.isLoose) return@DropdownMenu
    Split()
    // 单独打开的文件不在哪个来源里，树里没有它。
    Choice("在树里显示", Glyph.Folder, act = then { model.showInTree(own) })
    if (model.isWritable(tab.place)) Choice("改名", Glyph.Edit, act = then { model.startRenaming(own) })
    Choice("拷贝路径", Glyph.Copy, act = then { context.copy(tab.path) })
}
