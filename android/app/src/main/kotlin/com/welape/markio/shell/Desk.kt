package com.welape.markio.shell

import androidx.compose.animation.AnimatedContent
import androidx.compose.animation.AnimatedVisibility
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.gestures.Orientation
import androidx.compose.foundation.gestures.draggable
import androidx.compose.foundation.gestures.rememberDraggableState
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.asPaddingValues
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.ime
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawing
import androidx.compose.foundation.layout.width
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.key
import androidx.compose.runtime.remember
import androidx.compose.runtime.snapshotFlow
import androidx.compose.runtime.staticCompositionLocalOf
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.input.pointer.PointerIcon
import androidx.compose.ui.input.pointer.pointerHoverIcon
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import com.welape.markio.aide.Panel
import com.welape.markio.aide.panelWidth
import com.welape.markio.design.Motion
import com.welape.markio.design.Use
import com.welape.markio.design.look
import com.welape.markio.library.DocID
import com.welape.markio.model.AppModel
import com.welape.markio.model.AppModel.Section
import com.welape.markio.side.SideBar
import com.welape.markio.side.SideState

/** 上面有标签页的那一屏，顶上不用再让开状态栏，也没有底栏。 */
val LocalDesk = staticCompositionLocalOf { false }

/** 平板、展开的折叠屏、拖大的窗口：侧栏，一排标签，正文，最底下一条。放不下时侧栏盖上来。 */
@Composable
fun Desk(model: AppModel, width: Dp, pages: @Composable (Section) -> Unit, editor: @Composable (DocID, (() -> Unit)?) -> Unit) {
    val side = model.side
    val aside = if (model.aide.isOpen) panelWidth(width) else 0.dp
    // 右边开着问的那一栏时，剩下的地方不够，侧栏就先收在一边。
    val isRoomy = width - aside >= 840.dp
    val safe = WindowInsets.safeDrawing.asPaddingValues()
    // 在摆侧栏之前就定下来，不让它先闪一下再收。
    remember(isRoomy) { side.fit(!isRoomy) }
    DisposableEffect(Unit) {
        model.isDesk = true
        // 折叠屏展开之前正看着的那一篇，也要有个标签。
        if (model.isLoaded) model.doc?.let { id -> model.find(id)?.let { if (model.tabs[id] == null) model.tabs.open(it, null) } }
        onDispose { model.isDesk = false }
    }
    // 重开时要照原样的那几样，变了就记下来。
    LaunchedEffect(Unit) { snapshotFlow { listOf(model.tabs.list, model.doc, side.view, side.isShown, side.width, side.tree.open, side.tree.place) }.collect { model.touched() } }
    val isOut = side.isOut
    val room = side.width.dp.coerceIn(SideState.LEAST.dp, minOf(SideState.MOST.dp, width * 0.5f))
    val density = LocalDensity.current.density
    Box(Modifier.fillMaxSize().background(look[Use.Bar])) {
        Row(Modifier.fillMaxSize()) {
            AnimatedVisibility(isRoomy && isOut, enter = Motion.expandSide(), exit = Motion.shrinkSide()) { SideBar(model, Modifier.width(room)) }
            Column(Modifier.weight(1f).fillMaxHeight()) {
                TabStrip(model, Modifier.padding(top = safe.calculateTopPadding()))
                // 键盘上来时，状态栏让到键盘底下去，地方留给字。
                Box(Modifier.weight(1f)) {
                    CompositionLocalProvider(LocalDesk provides true) {
                        val doc = model.doc
                        if (doc != null) {
                            key(doc) { editor(doc, null) }
                        } else {
                            Box(Modifier.fillMaxSize().background(look[Use.Page])) {
                                AnimatedContent(
                                    targetState = home(model.section),
                                    contentKey = { it },
                                    transitionSpec = {
                                        Motion.deskBookTransition(
                                            isEnteringBook = initialState == Section.Shelf && targetState is Section.OfBook,
                                            densityPxPerDp = density,
                                        )
                                    },
                                ) { targetSection ->
                                    pages(targetSection)
                                }
                            }
                        }
                    }
                }
                val isTyping = WindowInsets.ime.asPaddingValues().calculateBottomPadding() > 0.dp
                if (!isTyping) StatusBar(model, Modifier.padding(bottom = safe.calculateBottomPadding()))
            }
            if (model.aide.isOpen) {
                Box(Modifier.width(1.dp).fillMaxHeight().background(look[Use.Line]))
                Panel(model, isPage = false, Modifier.width(aside).fillMaxHeight().padding(top = safe.calculateTopPadding()))
            }
        }
        if (isRoomy && isOut) Edge(model, Modifier.padding(start = room - 10.dp))
        AnimatedVisibility(!isRoomy && isOut, enter = Motion.fadeEnter(Motion.QUICK_MS), exit = Motion.fadeExit(Motion.QUICK_MS)) {
            Box(Modifier.fillMaxSize().background(Color.Black.copy(alpha = 0.32f)).clickable(remember { MutableInteractionSource() }, null, onClickLabel = "收起侧栏") { side.put(false) })
        }
        AnimatedVisibility(!isRoomy && isOut, enter = Motion.enterHorizontal(Motion.QUICK_MS) { -it }, exit = Motion.exitHorizontal(Motion.QUICK_MS) { -it }) {
            SideBar(model, Modifier.width(maxOf(room, 300.dp)).clickable(remember { MutableInteractionSource() }, null) {})
        }
    }
}

/** 侧栏右边那条线，拖着改宽窄。 */
@Composable
private fun Edge(model: AppModel, modifier: Modifier) {
    val side = model.side
    val density = LocalDensity.current
    Box(
        modifier.width(20.dp).fillMaxHeight().pointerHoverIcon(PointerIcon(android.view.PointerIcon.TYPE_HORIZONTAL_DOUBLE_ARROW))
            .draggable(rememberDraggableState { side.width = (side.width + it / density.density).coerceIn(SideState.LEAST, SideState.MOST) }, Orientation.Horizontal),
        Alignment.Center,
    ) { Box(Modifier.width(1.dp).fillMaxHeight().background(look[Use.SideLine])) }
}

/** 没在看哪一篇的时候：书架，和从书架走进去的那几页。手机上那几页在侧栏里。 */
private fun home(section: Section) = when (section) {
    Section.Files, Section.Todos, Section.Search, is Section.InFolder -> Section.Shelf
    else -> section
}
