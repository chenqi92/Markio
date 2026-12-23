package com.welape.markio.shell

import androidx.compose.animation.AnimatedVisibility
import androidx.compose.animation.expandHorizontally
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.shrinkHorizontally
import androidx.compose.animation.slideInHorizontally
import androidx.compose.animation.slideOutHorizontally
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.width
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.key
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.runtime.staticCompositionLocalOf
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import com.welape.markio.design.Use
import com.welape.markio.design.look
import com.welape.markio.docs.BinScreen
import com.welape.markio.docs.DocList
import com.welape.markio.docs.SearchScreen
import com.welape.markio.docs.TodoScreen
import com.welape.markio.library.DocID
import com.welape.markio.model.AppModel
import com.welape.markio.model.AppModel.Section
import com.welape.markio.shelf.ShelfScreen

/** 宽的地方左上角是开关侧栏的按钮。窄的地方没有侧栏，是空的。 */
val LocalSide = staticCompositionLocalOf<(() -> Unit)?> { null }

/** 平板、展开的折叠屏、拖大的窗口。放得下就侧栏、列表、正文并排；放不下，侧栏盖上来，正文和列表一次看一样。 */
@Composable
fun Desk(model: AppModel, width: Dp, editor: @Composable (DocID, (() -> Unit)?) -> Unit) {
    val isRoomy = width >= 840.dp
    var isOpen by remember(isRoomy) { mutableStateOf(isRoomy) }
    val room = if (isRoomy && isOpen) width - SIDE else width
    val isSplit = room >= 640.dp && model.section != Section.Shelf
    DisposableEffect(isSplit) {
        model.isSplit = isSplit
        onDispose { model.isSplit = false }
    }
    fun go(section: Section) {
        model.section = section
        if (!isSplit || section == Section.Shelf) model.doc = null
        if (!isRoomy) isOpen = false
    }
    CompositionLocalProvider(LocalSide provides { isOpen = !isOpen }) {
        Box(Modifier.fillMaxSize()) {
            Row(Modifier.fillMaxSize()) {
                AnimatedVisibility(isRoomy && isOpen, enter = expandHorizontally(), exit = shrinkHorizontally()) {
                    Row {
                        Sidebar(model, Modifier.width(SIDE - 1.dp), ::go)
                        Box(Modifier.width(1.dp).fillMaxHeight().background(look[Use.SideLine]))
                    }
                }
                val doc = model.doc
                if (isSplit || doc == null) Box(if (isSplit) Modifier.width(if (room >= 900.dp) 310.dp else room * 0.4f) else Modifier.weight(1f)) { Middle(model) }
                if (isSplit) Box(Modifier.width(1.dp).fillMaxHeight().background(look[Use.Line]))
                if (doc != null) Box(Modifier.weight(1f)) { key(doc) { editor(doc, if (isSplit) null else ({ model.doc = null })) } }
                else if (isSplit) {
                    Spacer(Modifier.weight(1f).fillMaxHeight().background(look[Use.Page]))
                    LaunchedEffect(model.section, model.docs) { model.showFirst() }
                }
            }
            AnimatedVisibility(!isRoomy && isOpen, enter = fadeIn(), exit = fadeOut()) {
                Box(Modifier.fillMaxSize().background(Color.Black.copy(alpha = 0.32f)).clickable(remember { MutableInteractionSource() }, null, onClickLabel = "收起侧栏") { isOpen = false })
            }
            AnimatedVisibility(!isRoomy && isOpen, enter = slideInHorizontally { -it }, exit = slideOutHorizontally { -it }) {
                Sidebar(model, Modifier.width(SIDE + 30.dp).clickable(remember { MutableInteractionSource() }, null) {}, ::go)
            }
        }
    }
}

@Composable
private fun Middle(model: AppModel) = when (val section = model.section) {
    Section.Shelf -> ShelfScreen(model)
    Section.Todos -> TodoScreen(model)
    Section.Search -> SearchScreen(model)
    Section.Bin -> BinScreen(model)
    else -> key(section) { DocList(model, section) }
}

private val SIDE = 246.dp
