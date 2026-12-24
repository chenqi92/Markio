package com.welape.markio.design

import androidx.compose.foundation.Image
import androidx.compose.foundation.background
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.text.BasicText
import androidx.compose.runtime.Composable
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.ColorFilter
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontFamily
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.LineHeightStyle
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp

enum class Voice { Text, Heading, Ui, Mono }

/** 主题里写的是一串候选字体，这台机器上有哪个用哪个。最后一个总是通用的类别。 */
fun Skin.family(voice: Voice): FontFamily = Typefaces.find(names(voice))

internal fun Skin.names(voice: Voice) = when (voice) {
    Voice.Text -> fonts.text
    Voice.Heading -> fonts.heading
    Voice.Ui -> fonts.ui
    Voice.Mono -> fonts.mono
}

@Composable
fun style(voice: Voice, size: Float, weight: Int = 400, use: Use = Use.Ink, leading: Float = 1.4f): TextStyle {
    val now = look
    return TextStyle(
        color = now[use], fontSize = size.sp, fontWeight = FontWeight(weight), fontFamily = now.skin.family(voice),
        lineHeight = (size * leading).sp, platformStyle = Typefaces.style,
        lineHeightStyle = LineHeightStyle(LineHeightStyle.Alignment.Center, LineHeightStyle.Trim.None),
    )
}

/** 篇数、时间这些数字，宽窄一样，上下对得齐。 */
@Composable
fun digits(size: Float, use: Use = Use.Ink3): TextStyle =
    style(if (look.skin.slots.digits == "mono") Voice.Mono else Voice.Ui, size, use = use).copy(fontFeatureSettings = "tnum")

@Composable
fun Words(text: String, style: TextStyle, modifier: Modifier = Modifier, lines: Int = 1, /** 放不下时省中间的，文件名的尾巴常常才分得出是哪一个。 */ keepsTail: Boolean = false) =
    BasicText(text, modifier, style, maxLines = lines, overflow = if (keepsTail) TextOverflow.MiddleEllipsis else TextOverflow.Ellipsis)

/** 小节的标题：最近、需要你。 */
@Composable
fun SectionTitle(text: String, modifier: Modifier = Modifier) = Words(
    text, style(Voice.Heading, 18f, look.skin.type.headingWeight, Use.Heading), modifier.fillMaxWidth().semantics { heading() },
)

/** 行和行之间的线，粗细颜色跟着主题。 */
@Composable
fun Hairline(modifier: Modifier = Modifier, use: Use = Use.Line) =
    Box(modifier.fillMaxWidth().height(look.skin.line).background(look[use]))

@Composable
fun Icon(glyph: Glyph, modifier: Modifier = Modifier, use: Use = Use.Ink2, size: Dp = 24.dp) =
    Image(glyph.image, null, modifier.size(size), colorFilter = ColorFilter.tint(look[use]))
