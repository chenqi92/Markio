package com.welape.markio.design

import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color

/** 玻璃怎么折光。边上一圈是弧的，越靠边折得越厉害；中间是平的，只有一点点模糊。 */
internal const val GLASS_SHADER = """
uniform shader content;
uniform float2 size;
uniform float radius;
uniform float depth;
uniform float bend;
uniform float shine;

float edge(float2 p) {
    float2 q = abs(p) - size * 0.5 + radius;
    return length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - radius;
}

half4 main(float2 at) {
    float2 p = at - size * 0.5;
    float d = edge(p);
    float near = clamp(1.0 + d / depth, 0.0, 1.0);
    if (near <= 0.0) return content.eval(at);
    float2 out_ = float2(edge(p + float2(1.0, 0.0)) - edge(p - float2(1.0, 0.0)), edge(p + float2(0.0, 1.0)) - edge(p - float2(0.0, 1.0)));
    out_ = out_ / max(length(out_), 0.0001);
    float slope = 1.0 - sqrt(1.0 - near * near);
    float2 shift = out_ * slope * bend;
    half4 color = content.eval(at - shift);
    // 红和蓝折得不一样多，边上才有一丝彩。
    color.r = content.eval(at - shift * 0.94).r;
    color.b = content.eval(at - shift * 1.06).b;
    float light = pow(abs(dot(out_, float2(-0.55, -0.835))), 3.0) * pow(near, 5.0) * shine;
    return half4(color.rgb + half3(light), 1.0);
}
"""

/** 描边：左上和右下亮，另外两头淡。 */
internal fun rimLight(isDark: Boolean): Brush {
    val bright = Color.White.copy(alpha = if (isDark) 0.34f else 0.95f)
    val faint = if (isDark) Color.White.copy(alpha = 0.08f) else Color.Black.copy(alpha = 0.07f)
    return Brush.linearGradient(0f to bright, 0.35f to faint, 0.65f to faint, 1f to bright)
}

/** 折射之前先糊开多少，单位 dp。再轻的话，底下的大字会和标签混在一起。 */
internal const val BLUR = 9f

internal inline fun glassValues(size: Size, radius: Float, density: Float, isDark: Boolean, set: (String, FloatArray) -> Unit) {
    set("size", floatArrayOf(size.width, size.height))
    set("radius", floatArrayOf(radius))
    set("depth", floatArrayOf(minOf(18 * density, size.minDimension / 2)))
    set("bend", floatArrayOf(minOf(26 * density, size.minDimension / 2)))
    set("shine", floatArrayOf(if (isDark) 0.35f else 0.6f))
}
