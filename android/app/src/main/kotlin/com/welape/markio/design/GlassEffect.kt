package com.welape.markio.design

import android.graphics.RenderEffect as SystemEffect
import android.graphics.RuntimeShader
import android.graphics.Shader
import android.os.Build
import androidx.annotation.RequiresApi
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.RenderEffect
import androidx.compose.ui.graphics.asComposeRenderEffect

internal object GlassEffect {
    val isAvailable = Build.VERSION.SDK_INT >= Build.VERSION_CODES.S

    fun rim(isDark: Boolean) = rimLight(isDark)

    fun lens(size: Size, radius: Float, density: Float, isDark: Boolean): RenderEffect? = when {
        size.minDimension <= 0f -> null
        Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU -> refract(size, radius, density, isDark)
        Build.VERSION.SDK_INT >= Build.VERSION_CODES.S -> blur(16 * density)
        else -> null
    }?.asComposeRenderEffect()

    @RequiresApi(Build.VERSION_CODES.S)
    private fun blur(radius: Float) = SystemEffect.createBlurEffect(radius, radius, Shader.TileMode.CLAMP)

    @RequiresApi(Build.VERSION_CODES.TIRAMISU)
    private fun refract(size: Size, radius: Float, density: Float, isDark: Boolean): SystemEffect {
        val shader = RuntimeShader(GLASS_SHADER)
        glassValues(size, radius, density, isDark) { name, values ->
            if (values.size == 2) shader.setFloatUniform(name, values[0], values[1]) else shader.setFloatUniform(name, values[0])
        }
        return SystemEffect.createChainEffect(SystemEffect.createRuntimeShaderEffect(shader, "content"), blur(BLUR * density))
    }
}
