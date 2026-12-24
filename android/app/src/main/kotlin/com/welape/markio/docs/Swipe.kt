package com.welape.markio.docs

import androidx.compose.animation.core.spring
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.gestures.AnchoredDraggableDefaults
import androidx.compose.foundation.gestures.AnchoredDraggableState
import androidx.compose.foundation.gestures.DraggableAnchors
import androidx.compose.foundation.gestures.Orientation
import androidx.compose.foundation.gestures.anchoredDraggable
import androidx.compose.foundation.gestures.animateTo
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxHeight
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.width
import androidx.compose.runtime.Composable
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.semantics.CustomAccessibilityAction
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.customActions
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.IntOffset
import androidx.compose.ui.unit.dp
import com.welape.markio.design.Icon
import com.welape.markio.design.Use
import com.welape.markio.design.Voice
import com.welape.markio.design.Words
import com.welape.markio.design.look
import com.welape.markio.design.style
import com.welape.markio.shell.Action
import kotlin.math.roundToInt
import kotlinx.coroutines.launch

/** 往左划，露出后面的几个钮。读屏的人从“操作”里找得到同样的几样。 */
@Composable
fun Swipe(actions: List<Action>, content: @Composable () -> Unit) {
    if (actions.isEmpty()) return content()
    val wide = with(LocalDensity.current) { WIDTH.toPx() * actions.size }
    val state = remember(wide) { AnchoredDraggableState(false, DraggableAnchors { false at 0f; true at -wide }) }
    val scope = rememberCoroutineScope()
    val paper = look[Use.List]
    Box(Modifier.semantics { customActions = actions.map { CustomAccessibilityAction(it.name) { it.act(); true } } }) {
        // 没划开的时候不在那里，读屏、键盘都走不到。
        if (state.offset < -1f) Row(Modifier.matchParentSize(), Arrangement.End) {
            for (action in actions) Column(
                Modifier.width(WIDTH).fillMaxHeight().background(look[action.use]).clickable(role = Role.Button) { scope.launch { state.animateTo(false) }; action.act() },
                Arrangement.Center, Alignment.CenterHorizontally,
            ) {
                Icon(action.glyph, use = Use.OnAccent, size = 20.dp)
                Words(action.name, style(Voice.Ui, 12.5f, 500, Use.OnAccent))
            }
        }
        Box(
            Modifier.offset { IntOffset(state.offset.roundToInt(), 0) }
                .anchoredDraggable(state, Orientation.Horizontal, flingBehavior = AnchoredDraggableDefaults.flingBehavior(state, { it * 0.5f }, spring())).background(paper),
        ) { content() }
    }
}

private val WIDTH = 76.dp
