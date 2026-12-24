package com.welape.markio.editor

import android.net.Uri
import androidx.compose.foundation.background
import androidx.compose.foundation.gestures.Orientation
import androidx.compose.foundation.gestures.draggable
import androidx.compose.foundation.gestures.rememberDraggableState
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.width
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.input.pointer.PointerIcon
import androidx.compose.ui.input.pointer.pointerHoverIcon
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.unit.dp
import androidx.compose.ui.viewinterop.AndroidView
import com.welape.markio.code.CodeStyle
import com.welape.markio.code.CodeView
import com.welape.markio.design.Use
import com.welape.markio.design.look

/** 每一面最少留多宽；不到这么宽就只给源码。 */
private val LEAST = 280.dp
private val ENOUGH = 760.dp

/** 左边源码，右边排好的，中间那条线能拖。`covered` 是上下被栏和键盘盖住多少像素，`raised` 是键盘上面又临时多出来一条，盖住多少。 */
@Composable
internal fun Sides(editor: Editor, covered: Pair<Int, Int>, raised: Int, zoom: Float, isWrapped: Boolean, showsBlanks: Boolean, take: (Uri) -> Unit, modifier: Modifier = Modifier) = BoxWithConstraints(modifier.fillMaxSize()) {
    val now = look
    val density = LocalDensity.current
    val mode = if (editor.mode == ViewMode.Both && maxWidth < ENOUGH) ViewMode.Code else editor.mode
    var share by rememberSaveable { mutableFloatStateOf(0.5f) }
    val room = maxWidth
    val left = (room * share).coerceIn(LEAST, maxOf(LEAST, room - LEAST))
    if (mode != ViewMode.Page) Box(Modifier.fillMaxHeight().width(if (mode == ViewMode.Both) left else room)) {
        val style = remember(now, density, zoom, isWrapped, showsBlanks) { CodeStyle(now, density.density, density.fontScale * zoom, isWrapped, showsBlanks) }
        AndroidView({ context -> CodeView(context, editor).also { it.use(style, covered.first, covered.second); editor.code = it } }, Modifier.fillMaxSize(), onRelease = editor::drop) {
            it.use(style, covered.first, covered.second)
            it.raise(raised)
            it.lock(editor.isLocked)
        }
    }
    if (mode != ViewMode.Code) Box(Modifier.fillMaxHeight().width(if (mode == ViewMode.Both) room - left else room).align(Alignment.TopEnd)) {
        AndroidView({ PageScroller(it, editor).apply { page.takeImage = take } }, Modifier.fillMaxSize(), onRelease = { editor.drop(it.page) }) {
            it.use(now, covered.first, covered.second, zoom)
            it.raise(raised)
            it.page.lock(editor.isLocked)
        }
    }
    if (mode == ViewMode.Both) Box(
        Modifier.offset(x = left - 10.dp).width(21.dp).fillMaxHeight().pointerHoverIcon(PointerIcon(android.view.PointerIcon.TYPE_HORIZONTAL_DOUBLE_ARROW))
            .draggable(rememberDraggableState { share = ((left + with(density) { it.toDp() }) / room).coerceIn(LEAST / room, 1 - LEAST / room) }, Orientation.Horizontal),
        Alignment.Center,
    ) { Box(Modifier.width(1.dp).fillMaxHeight().background(now[Use.Line])) }
}
