package com.welape.markio.design

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.runtime.Composable
import androidx.compose.runtime.Stable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.draw.drawBehind
import androidx.compose.ui.draw.drawWithContent
import androidx.compose.ui.draw.shadow
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.RenderEffect
import androidx.compose.ui.graphics.drawscope.translate
import androidx.compose.ui.graphics.layer.GraphicsLayer
import androidx.compose.ui.graphics.layer.drawLayer
import androidx.compose.ui.graphics.rememberGraphicsLayer
import androidx.compose.ui.layout.onGloballyPositioned
import androidx.compose.ui.layout.positionInRoot
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp

/**
 * 玻璃只用在浮着的东西上：底栏、搜索钮、格式条。纸面、列表、弹窗都不用，字底下要干净。
 *
 * 安卓 13 起能折射，12 只能模糊，再老的就是实色。
 */
@Stable
class Backdrop internal constructor(internal val layer: GraphicsLayer) {
    internal var origin by mutableStateOf(Offset.Zero)
}

@Composable
fun rememberBackdrop(): Backdrop {
    val layer = rememberGraphicsLayer()
    return remember(layer) { Backdrop(layer) }
}

/** 会从玻璃底下滑过去的内容。玻璃本身不能放在这里面。 */
fun Modifier.behindGlass(backdrop: Backdrop): Modifier = this
    .onGloballyPositioned { backdrop.origin = it.positionInRoot() }
    .drawWithContent {
        backdrop.layer.record { this@drawWithContent.drawContent() }
        drawLayer(backdrop.layer)
    }

/** 一块浮着的玻璃。`radius` 比一半高度大就是两头全圆。 */
@Composable
fun Modifier.glass(backdrop: Backdrop, radius: Dp): Modifier {
    val now = look
    val shape = RoundedCornerShape(radius)
    val base = now[Use.Bar]
    val lens = rememberGraphicsLayer()
    val floating = shadow(14.dp, shape, ambientColor = Color.Black.copy(alpha = 0.10f), spotColor = Color.Black.copy(alpha = 0.22f))
    if (!GlassEffect.isAvailable) return floating.background(base, shape).border(now.skin.line, now[Use.Line], shape).clip(shape)

    var origin by remember { mutableStateOf(Offset.Zero) }
    val held = remember { HeldEffect() }
    // 底下是什么都得看得清上面的字，所以主题的底色要留住大半。
    val tint = base.copy(alpha = if (now.isDark) 0.66f else 0.62f)
    return floating
        .onGloballyPositioned { origin = it.positionInRoot() }
        .clip(shape)
        .drawBehind {
            val round = minOf(radius.toPx(), size.minDimension / 2)
            lens.renderEffect = held.get(size, round, density, now.isDark)
            lens.record {
                val shift = backdrop.origin - origin
                // 内容没铺到的地方是页面的底色，不然模糊出来一圈黑。
                drawRect(now[Use.Page])
                translate(shift.x, shift.y) { drawLayer(backdrop.layer) }
            }
            drawLayer(lens)
            drawRect(tint)
        }
        .border(0.7.dp, GlassEffect.rim(now.isDark), shape)
}

/** 大小没变就用同一个，滑动的时候不必每一帧重新编译。 */
private class HeldEffect {
    private var key: List<Any>? = null
    private var effect: RenderEffect? = null

    fun get(size: Size, radius: Float, density: Float, isDark: Boolean): RenderEffect? {
        val now = listOf(size, radius, density, isDark)
        if (now != key) {
            key = now
            effect = GlassEffect.lens(size, radius, density, isDark)
        }
        return effect
    }
}
