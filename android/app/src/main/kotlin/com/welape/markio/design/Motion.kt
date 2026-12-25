package com.welape.markio.design

import android.animation.ValueAnimator
import android.widget.ScrollView
import androidx.compose.animation.ContentTransform
import androidx.compose.animation.EnterTransition
import androidx.compose.animation.ExitTransition
import androidx.compose.animation.core.AnimationSpec
import androidx.compose.animation.core.Easing
import androidx.compose.animation.core.FastOutSlowInEasing
import androidx.compose.animation.core.FiniteAnimationSpec
import androidx.compose.animation.core.Spring
import androidx.compose.animation.core.animate
import androidx.compose.animation.core.animateColorAsState
import androidx.compose.animation.core.animateDpAsState
import androidx.compose.animation.core.snap
import androidx.compose.animation.core.spring
import androidx.compose.animation.core.tween
import androidx.compose.animation.expandHorizontally
import androidx.compose.animation.fadeIn
import androidx.compose.animation.fadeOut
import androidx.compose.animation.scaleIn
import androidx.compose.animation.scaleOut
import androidx.compose.animation.shrinkHorizontally
import androidx.compose.animation.slideInHorizontally
import androidx.compose.animation.slideInVertically
import androidx.compose.animation.slideOutHorizontally
import androidx.compose.animation.slideOutVertically
import androidx.compose.animation.togetherWith
import androidx.compose.foundation.background
import androidx.compose.foundation.gestures.AnchoredDraggableState
import androidx.compose.foundation.gestures.animateTo
import androidx.compose.foundation.gestures.snapTo
import androidx.compose.foundation.hoverable
import androidx.compose.foundation.interaction.MutableInteractionSource
import androidx.compose.foundation.interaction.collectIsHoveredAsState
import androidx.compose.foundation.lazy.LazyItemScope
import androidx.compose.foundation.lazy.LazyListState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.runtime.Composable
import androidx.compose.runtime.State
import androidx.compose.runtime.getValue
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.ui.Modifier
import androidx.compose.ui.composed
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Shape
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp

/**
 * 全应用唯一的动画门禁：
 * - 系统开启“移除动画 / 减弱动态效果”时：不移动、不缩放，只留 150ms 淡入淡出，滚动直接到位。
 * - 正常动画时长严格落在 120ms 至 420ms 之间，随时可打断。
 */
object Motion {
    const val HOVER_MS = 120
    const val FLASH_IN_MS = 120
    const val FADE_MS = 150
    const val IMAGE_MS = 180
    const val QUICK_MS = 200
    const val OPEN_MS = 280
    const val LIST_MS = 280
    const val JUMP_MS = 320
    const val FLASH_HOLD_MS = 900L
    const val FLASH_OUT_MS = 400
    const val THEME_MS = 420

    var overrideReduced: Boolean? = null

    val isReduced: Boolean
        get() = overrideReduced ?: !ValueAnimator.areAnimatorsEnabled()

    val allowsScrollAnimation: Boolean
        get() = !isReduced

    fun clamped(ms: Int): Int = ms.coerceIn(120, 420)

    fun <T> fadeSpec(ms: Int = OPEN_MS, easing: Easing = FastOutSlowInEasing): FiniteAnimationSpec<T> =
        tween(durationMillis = if (isReduced) FADE_MS else clamped(ms), easing = easing)

    fun <T> moveSpec(ms: Int = OPEN_MS): FiniteAnimationSpec<T> =
        if (isReduced) snap() else tween(durationMillis = clamped(ms), easing = FastOutSlowInEasing)

    fun <T> dragSpring(): AnimationSpec<T> =
        if (isReduced) snap() else spring(dampingRatio = 0.78f, stiffness = Spring.StiffnessMediumLow)

    @Composable
    fun animateOffsetDp(target: Dp, ms: Int = QUICK_MS, zeroWhenReduced: Boolean = false): State<Dp> {
        if (isReduced && zeroWhenReduced) return rememberUpdatedState(0.dp)
        return animateDpAsState(targetValue = target, animationSpec = moveSpec(ms), label = "offsetDp")
    }

    @Composable
    fun animatePillDp(target: Dp): State<Dp> =
        animateDpAsState(
            targetValue = target,
            animationSpec = if (isReduced) snap() else spring(dampingRatio = 0.78f, stiffness = Spring.StiffnessMediumLow),
            label = "pillDp",
        )

    suspend fun animateFloat(from: Float, to: Float, ms: Int = QUICK_MS, onValue: (Float) -> Unit) {
        if (isReduced) {
            onValue(to)
            return
        }
        animate(from, to, animationSpec = tween(clamped(ms), easing = FastOutSlowInEasing)) { v, _ -> onValue(v) }
    }

    suspend fun <T> settleAnchor(state: AnchoredDraggableState<T>, target: T) {
        if (isReduced) state.snapTo(target) else state.animateTo(target)
    }

    suspend fun scrollList(list: LazyListState, index: Int) {
        if (isReduced) list.scrollToItem(index) else list.animateScrollToItem(index)
    }

    fun scrollViewTo(scroller: ScrollView, y: Int) {
        if (isReduced) scroller.scrollTo(0, y) else scroller.smoothScrollTo(0, y)
    }

    fun scrollViewBy(scroller: ScrollView, dy: Int) {
        if (isReduced) scroller.scrollBy(0, dy) else scroller.smoothScrollBy(0, dy)
    }

    fun stopScrollView(scroller: ScrollView) {
        scroller.smoothScrollBy(0, 0)
    }

    fun fadeEnter(ms: Int = OPEN_MS): EnterTransition = fadeIn(fadeSpec(ms))
    fun fadeExit(ms: Int = OPEN_MS): ExitTransition = fadeOut(fadeSpec(ms))

    fun enterVertical(divisor: Int = 1, ms: Int = QUICK_MS): EnterTransition =
        if (isReduced) fadeEnter(FADE_MS)
        else slideInVertically(tween(clamped(ms), easing = FastOutSlowInEasing)) { it / divisor } + fadeIn(tween(clamped(ms)))

    fun exitVertical(divisor: Int = 1, ms: Int = QUICK_MS): ExitTransition =
        if (isReduced) fadeExit(FADE_MS)
        else slideOutVertically(tween(clamped(ms), easing = FastOutSlowInEasing)) { it / divisor } + fadeOut(tween(clamped(ms)))

    fun enterHorizontal(ms: Int = OPEN_MS, initialOffsetX: (Int) -> Int): EnterTransition =
        if (isReduced) fadeEnter(FADE_MS)
        else slideInHorizontally(tween(clamped(ms), easing = FastOutSlowInEasing), initialOffsetX) + fadeIn(tween(clamped(ms)))

    fun exitHorizontal(ms: Int = OPEN_MS, targetOffsetX: (Int) -> Int): ExitTransition =
        if (isReduced) fadeExit(FADE_MS)
        else slideOutHorizontally(tween(clamped(ms), easing = FastOutSlowInEasing), targetOffsetX) + fadeOut(tween(clamped(ms)))

    fun expandSide(ms: Int = QUICK_MS): EnterTransition =
        if (isReduced) fadeEnter(FADE_MS) else expandHorizontally(tween(clamped(ms), easing = FastOutSlowInEasing))

    fun shrinkSide(ms: Int = QUICK_MS): ExitTransition =
        if (isReduced) fadeExit(FADE_MS) else shrinkHorizontally(tween(clamped(ms), easing = FastOutSlowInEasing))

    /** 手机上从书架点开封面放大成列表、返回缩回（0.28 秒），减弱动态效果时仅 0.15 秒淡入淡出。 */
    fun phoneNavTransition(way: Int, isCoverZoom: Boolean): ContentTransform {
        if (isReduced || way == 0) {
            return fadeEnter(if (isReduced) FADE_MS else QUICK_MS) togetherWith fadeExit(if (isReduced) FADE_MS else QUICK_MS)
        }
        if (isCoverZoom) {
            val enter = if (way > 0) {
                scaleIn(tween(OPEN_MS, easing = FastOutSlowInEasing), initialScale = 0.90f) + fadeIn(tween(OPEN_MS))
            } else {
                scaleIn(tween(OPEN_MS, easing = FastOutSlowInEasing), initialScale = 1.04f) + fadeIn(tween(OPEN_MS))
            }
            val exit = if (way > 0) {
                scaleOut(tween(OPEN_MS, easing = FastOutSlowInEasing), targetScale = 1.04f) + fadeOut(tween(OPEN_MS))
            } else {
                scaleOut(tween(OPEN_MS, easing = FastOutSlowInEasing), targetScale = 0.90f) + fadeOut(tween(OPEN_MS))
            }
            return enter togetherWith exit
        }
        return enterHorizontal(OPEN_MS) { it / 4 * way } togetherWith exitHorizontal(OPEN_MS) { -it / 4 * way }
    }

    /** 宽屏从书架进文集列表：12dp 位移 + 淡入 0.28 秒。 */
    fun deskBookTransition(isEnteringBook: Boolean, densityPxPerDp: Float): ContentTransform {
        if (isReduced || !isEnteringBook) {
            return fadeEnter(if (isReduced) FADE_MS else OPEN_MS) togetherWith fadeExit(if (isReduced) FADE_MS else OPEN_MS)
        }
        val shift = (12f * densityPxPerDp).toInt()
        return enterHorizontal(OPEN_MS) { -shift } togetherWith fadeExit(OPEN_MS)
    }

    fun LazyItemScope.listItemMotion(totalCount: Int): Modifier =
        if (isReduced || totalCount >= 40) Modifier
        else Modifier.animateItem(
            fadeInSpec = tween(LIST_MS),
            placementSpec = tween(LIST_MS, easing = FastOutSlowInEasing),
            fadeOutSpec = tween(LIST_MS),
        )
}

/** 指针悬停 0.12 秒底色反馈。 */
fun Modifier.pointerHover(wash: Color, shape: Shape = RoundedCornerShape(7.dp)): Modifier = composed {
    val interaction = remember { MutableInteractionSource() }
    val hovered by interaction.collectIsHoveredAsState()
    val tint by animateColorAsState(
        targetValue = if (hovered) wash else Color.Transparent,
        animationSpec = Motion.fadeSpec(Motion.HOVER_MS),
        label = "pointerHover",
    )
    this.hoverable(interaction).background(tint, shape)
}
