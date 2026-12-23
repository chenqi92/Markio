package com.welape.markio.ink

import androidx.activity.compose.BackHandler
import androidx.compose.foundation.background
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.asPaddingValues
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawing
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.selection.selectable
import androidx.compose.foundation.selection.selectableGroup
import androidx.compose.foundation.selection.toggleable
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.remember
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.dp
import androidx.compose.ui.viewinterop.AndroidView
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LifecycleEventEffect
import com.welape.markio.design.Backdrop
import com.welape.markio.design.Glyph
import com.welape.markio.design.Icon
import com.welape.markio.design.Use
import com.welape.markio.design.behindGlass
import com.welape.markio.design.glass
import com.welape.markio.design.look
import com.welape.markio.design.rememberBackdrop
import com.welape.markio.editor.Editor
import com.welape.markio.shell.Action
import com.welape.markio.shell.GlassButtons

/** 写一张手写。`path` 是已经有的那一张，空的就是新的一张。走开就存，和写字一样，不用想着存没存。 */
@Composable
internal fun InkPad(editor: Editor, path: String?, close: () -> Unit) {
    val sheet = remember { InkSheet(editor, path) }
    val board = sheet.board
    val now = look
    val leave: () -> Unit = { editor.model.finish { if (sheet.save()) close() } }
    LaunchedEffect(sheet) { if (!sheet.load()) close() }
    LifecycleEventEffect(Lifecycle.Event.ON_PAUSE) { editor.model.finish { sheet.save() } }
    BackHandler(onBack = leave)

    val safe = WindowInsets.safeDrawing.asPaddingValues()
    val (top, bottom) = safe.calculateTopPadding() to safe.calculateBottomPadding()
    val covered = with(LocalDensity.current) { (top + BAR).roundToPx() to (bottom + BAR).roundToPx() }
    val backdrop = rememberBackdrop()
    val strokes = board.strokes
    Box(Modifier.fillMaxSize().background(now[Use.Page])) {
        Box(Modifier.fillMaxSize().behindGlass(backdrop).background(now[Use.Page])) {
            if (sheet.isLoaded) AndroidView({ InkCanvas(it, board) }, Modifier.fillMaxSize()) { it.use(now, strokes, covered.first, covered.second) }
        }
        Row(Modifier.fillMaxWidth().padding(top = top).height(BAR).padding(horizontal = 16.dp), Arrangement.SpaceBetween, Alignment.CenterVertically) {
            GlassButtons(backdrop, Modifier, Action(Glyph.Back, "写好了", leave))
            GlassButtons(backdrop, Modifier, Action(Glyph.Undo, "撤销", board.canUndo, board::undo), Action(Glyph.Redo, "重做", board.canRedo, board::redo))
        }
        Pens(board, backdrop, Modifier.align(Alignment.BottomCenter).padding(bottom = bottom + 14.dp))
    }
}

/** 下面一排笔，手指能不能写也在这里。 */
@Composable
private fun Pens(board: InkBoard, backdrop: Backdrop, modifier: Modifier) = Row(
    modifier.height(56.dp).glass(backdrop, 28.dp).padding(horizontal = 5.dp).selectableGroup(), Arrangement.spacedBy(2.dp), Alignment.CenterVertically,
) {
    for (tool in InkBoard.Tool.entries) {
        val isOn = tool == board.tool
        val use = if (isOn && tool != InkBoard.Tool.Red) Use.Accent else if (tool == InkBoard.Tool.Red) Use.Need else Use.BarInk
        Box(
            Modifier.pick(isOn).selectable(isOn, remember { MutableInteractionSource() }, null, role = Role.RadioButton) { board.tool = tool }.semantics { contentDescription = tool.title },
            Alignment.Center,
        ) { Icon(tool.glyph, use = use, size = 26.dp) }
    }
    Box(Modifier.padding(horizontal = 5.dp).size(1.dp, 26.dp).background(look[Use.Edge]))
    Box(
        Modifier.pick(board.usesFinger).toggleable(board.usesFinger, remember { MutableInteractionSource() }, null, role = Role.Switch) { board.usesFinger = it }
            .semantics { contentDescription = "手指也能写" },
        Alignment.Center,
    ) { Icon(Glyph.Finger, use = if (board.usesFinger) Use.Accent else Use.BarInk, size = 26.dp) }
}

@Composable
private fun Modifier.pick(isOn: Boolean) = size(54.dp, 46.dp).background(if (isOn) look[Use.BarInk].copy(alpha = 0.09f) else androidx.compose.ui.graphics.Color.Transparent, CircleShape)

private val BAR = 62.dp
