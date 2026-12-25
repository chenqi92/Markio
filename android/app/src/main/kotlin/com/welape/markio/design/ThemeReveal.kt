package com.welape.markio.design

import android.app.Activity
import android.graphics.Bitmap
import android.graphics.Canvas
import androidx.compose.foundation.Canvas as ComposeCanvas
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.Stable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.runtime.staticCompositionLocalOf
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Rect
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.graphics.PathFillType
import androidx.compose.ui.graphics.asImageBitmap
import androidx.compose.ui.graphics.drawscope.clipPath
import kotlin.math.hypot
import kotlin.math.max

/**
 * 换主题或切换日夜时：从点击处以圆形向四角扩开（0.42 秒），
 * 系统开启移除动画时退化为 0.15 秒淡入淡出，无扩张位移。
 */
@Stable
class ThemeTransitioner {
    class Snapshot(val bitmap: Bitmap, val origin: Offset, val reduced: Boolean)

    var active by mutableStateOf<Snapshot?>(null)
        private set
    var progress by mutableFloatStateOf(0f)
        private set

    fun trigger(activity: Activity?, tapInRoot: Offset?, applyTheme: () -> Unit) {
        val decor = activity?.window?.decorView
        if (decor == null || decor.width <= 0 || decor.height <= 0) {
            applyTheme()
            return
        }
        val bmp = try {
            Bitmap.createBitmap(decor.width, decor.height, Bitmap.Config.ARGB_8888).also {
                decor.draw(Canvas(it))
            }
        } catch (_: Throwable) {
            null
        }
        val origin = tapInRoot ?: Offset(decor.width / 2f, decor.height / 2f)
        val reduced = Motion.isReduced
        applyTheme()
        if (bmp != null) {
            active?.bitmap?.recycle()
            progress = 0f
            active = Snapshot(bmp, origin, reduced)
        }
    }

    internal suspend fun play(snapshot: Snapshot) {
        val ms = if (snapshot.reduced) Motion.FADE_MS else Motion.THEME_MS
        try {
            if (snapshot.reduced) {
                val start = System.nanoTime()
                val totalNs = ms * 1_000_000L
                while (true) {
                    val t = ((System.nanoTime() - start).toFloat() / totalNs).coerceIn(0f, 1f)
                    progress = t
                    if (t >= 1f) break
                    kotlinx.coroutines.delay(16)
                }
            } else {
                Motion.animateFloat(0f, 1f, ms) { progress = it }
            }
        } finally {
            if (active === snapshot) {
                active = null
            }
        }
    }
}

val LocalThemeTransitioner = staticCompositionLocalOf { ThemeTransitioner() }

@Composable
fun ThemeRevealOverlay(transitioner: ThemeTransitioner) {
    val snap = transitioner.active ?: return
    LaunchedEffect(snap) {
        transitioner.play(snap)
    }
    val progress = transitioner.progress
    val img = snap.bitmap.asImageBitmap()
    ComposeCanvas(Modifier.fillMaxSize()) {
        if (snap.reduced) {
            drawImage(img, alpha = (1f - progress).coerceIn(0f, 1f))
        } else {
            val maxDx = max(snap.origin.x, size.width - snap.origin.x)
            val maxDy = max(snap.origin.y, size.height - snap.origin.y)
            val maxRadius = hypot(maxDx, maxDy)
            val radius = maxRadius * progress
            val mask = Path().apply {
                fillType = PathFillType.EvenOdd
                addRect(Rect(0f, 0f, size.width, size.height))
                addOval(Rect(snap.origin.x - radius, snap.origin.y - radius, snap.origin.x + radius, snap.origin.y + radius))
            }
            clipPath(mask) {
                drawImage(img)
            }
        }
    }
}
