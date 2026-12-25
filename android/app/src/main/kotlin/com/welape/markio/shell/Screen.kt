package com.welape.markio.shell

import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.asPaddingValues
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.ime
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawing
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.Stable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.setValue
import androidx.compose.runtime.staticCompositionLocalOf
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.dp
import com.welape.markio.design.Backdrop
import com.welape.markio.design.Glyph
import com.welape.markio.design.Use
import com.welape.markio.design.Voice
import com.welape.markio.design.Words
import com.welape.markio.design.behindGlass
import com.welape.markio.design.look
import com.welape.markio.design.rememberBackdrop
import com.welape.markio.design.style

/** 底栏在每一屏的外面，但它透出来的是眼下这一屏的内容。 */
@Stable
class Stage {
    var backdrop by mutableStateOf<Backdrop?>(null)

    /** 盖住整个窗口的一页，侧栏也盖住。 */
    var over by mutableStateOf<(@Composable () -> Unit)?>(null)
}

val LocalStage = staticCompositionLocalOf { Stage() }

/** 盖住整个窗口。这一处不在了，它也就不在了。 */
@Composable
fun Over(content: @Composable () -> Unit) {
    val stage = LocalStage.current
    val latest by rememberUpdatedState(content)
    DisposableEffect(stage) {
        stage.over = { latest() }
        onDispose { stage.over = null }
    }
}

class Action(val glyph: Glyph, val name: String, val isOn: Boolean, val use: Use, val isPrimary: Boolean = false, val label: String? = null, val act: () -> Unit) {
    constructor(glyph: Glyph, name: String, isOn: Boolean, act: () -> Unit) : this(glyph, name, isOn, Use.BarInk, false, null, act)
    constructor(glyph: Glyph, name: String, act: () -> Unit) : this(glyph, name, true, act)
    constructor(glyph: Glyph, name: String, isPrimary: Boolean, label: String? = null, act: () -> Unit) : this(glyph, name, true, Use.BarInk, isPrimary, label, act)
}

/** 平板上键盘上来时，状态栏收掉了，要让开的是键盘；平常下面什么都没盖着。 */
@Composable
internal fun deskBottom() = if (WindowInsets.ime.asPaddingValues().calculateBottomPadding() > 0.dp) WindowInsets.safeDrawing.asPaddingValues().calculateBottomPadding() else 0.dp

/** 一屏：题目和按钮同一行，浮在内容上面，内容从底下滑过去。`content` 拿到的是四周要让开多少。 */
@Composable
fun Screen(
    title: String,
    under: Use = Use.List,
    back: (() -> Unit)? = null,
    leading: (@Composable () -> Unit)? = null,
    actions: List<Action> = emptyList(),
    menu: @Composable () -> Unit = {},
    content: @Composable (PaddingValues) -> Unit,
) {
    val stage = LocalStage.current
    val isDesk = LocalDesk.current
    val backdrop = rememberBackdrop()
    DisposableEffect(backdrop) {
        stage.backdrop = backdrop
        onDispose { if (stage.backdrop === backdrop) stage.backdrop = null }
    }
    val safe = WindowInsets.safeDrawing.asPaddingValues()
    // 平板上面是标签页，下面是状态栏，都已经让开了。
    val top = if (isDesk) 0.dp else safe.calculateTopPadding()
    val room = PaddingValues(top = top + BAR, bottom = if (isDesk) deskBottom() + 24.dp else safe.calculateBottomPadding() + 90.dp)
    val paper = look[under]
    Box(Modifier.fillMaxSize().background(paper)) {
        Box(Modifier.fillMaxSize().behindGlass(backdrop).background(paper)) { content(room) }
        // 字滑到题目底下时淡下去，不和题目叠在一起。
        Box(Modifier.fillMaxWidth().height(top + BAR + 6.dp).background(Brush.verticalGradient(0f to paper, 0.72f to paper.copy(alpha = 0.94f), 1f to paper.copy(alpha = 0f))))
        Row(Modifier.fillMaxWidth().padding(top = top).height(BAR).padding(horizontal = 16.dp), verticalAlignment = Alignment.CenterVertically) {
            val lead = back?.let { Action(Glyph.Back, "返回", it) }
            if (lead != null) GlassButtons(backdrop, Modifier.padding(end = 12.dp), lead)
            if (leading != null) Box(Modifier.padding(start = if (lead == null) 4.dp else 0.dp, end = 8.dp)) { leading() }
            Words(
                title, style(Voice.Heading, if (lead == null) 25f else 20f, look.skin.type.headingWeight.coerceAtLeast(500), Use.Heading),
                Modifier.weight(1f).padding(start = if (lead == null && leading == null) 4.dp else 0.dp).semantics { heading() },
            )
            Box {
                if (actions.isNotEmpty()) GlassButtons(backdrop, Modifier, *actions.toTypedArray())
                menu()
            }
        }
    }
}

private val BAR = 62.dp
