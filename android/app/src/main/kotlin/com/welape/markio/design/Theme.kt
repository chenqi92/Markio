package com.welape.markio.design

import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Shapes
import androidx.compose.material3.darkColorScheme
import androidx.compose.material3.lightColorScheme
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.remember
import androidx.compose.ui.unit.dp

/** 菜单、弹窗、输入框用系统的组件，颜色和圆角换成主题的。 */
@Composable
fun Themed(look: Look, content: @Composable () -> Unit) {
    val colors = remember(look) {
        val base = if (look.isDark) darkColorScheme() else lightColorScheme()
        base.copy(
            primary = look[Use.Accent], onPrimary = look[Use.OnAccent],
            secondary = look[Use.Accent], onSecondary = look[Use.OnAccent],
            secondaryContainer = look[Use.Wash], onSecondaryContainer = look[Use.WashInk],
            background = look[Use.Page], onBackground = look[Use.Ink],
            surface = look[Use.Raised], onSurface = look[Use.Ink],
            surfaceVariant = look[Use.Sunk], onSurfaceVariant = look[Use.Ink2],
            surfaceContainerLowest = look[Use.Page], surfaceContainerLow = look[Use.Raised], surfaceContainer = look[Use.Raised],
            surfaceContainerHigh = look[Use.Raised], surfaceContainerHighest = look[Use.Sunk],
            surfaceTint = look[Use.Raised], outline = look[Use.Edge], outlineVariant = look[Use.Line],
            error = look[Use.Bad], onError = look[Use.Page],
        )
    }
    val shapes = remember(look.skin) {
        val small = RoundedCornerShape(look.skin.shape.radius.coerceIn(2.dp, 12.dp))
        val large = RoundedCornerShape((look.skin.shape.radiusLarge * 1.6f).coerceIn(4.dp, 28.dp))
        Shapes(small, small, small, large, large)
    }
    MaterialTheme(colors, shapes = shapes) { CompositionLocalProvider(LocalLook provides look, content = content) }
}
