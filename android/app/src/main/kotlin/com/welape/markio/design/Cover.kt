package com.welape.markio.design

import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxScope
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.offset
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.BasicText
import androidx.compose.runtime.Composable
import androidx.compose.runtime.remember
import androidx.compose.runtime.staticCompositionLocalOf
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clipToBounds
import androidx.compose.ui.draw.drawBehind
import androidx.compose.ui.draw.shadow
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.drawscope.scale
import androidx.compose.ui.graphics.luminance
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.text.TextStyle
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.LineHeightStyle
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.em
import com.welape.markio.model.Book

val LocalCovers = staticCompositionLocalOf<CoverArt> { error("封面的数据还没读进来") }

/** 一本书的封面。 */
@Composable
fun Cover(book: Book, modifier: Modifier = Modifier) {
    val now = look
    val art = LocalCovers.current
    val marks = remember(now.skin.id, book.color) { art.marks(now.skin.slots.cover, book.color) }
    val color = now.cover(book.color)
    BoxWithConstraints(
        modifier.aspectRatio(CoverArt.WIDTH / CoverArt.HEIGHT)
            .shadow(6.dp, RoundedCornerShape(now.skin.shape.radius.coerceAtMost(6.dp)), clip = false, ambientColor = SHADE, spotColor = SHADE)
            .clipToBounds()
            .drawBehind { scale(size.width / CoverArt.WIDTH, size.height / CoverArt.HEIGHT, Offset.Zero) { drawCover(marks, color, now) } },
    ) { CoverTitle(book, marks, color, maxWidth / 100) }
}

private val SHADE = Color.Black.copy(alpha = 0.5f)

private fun readableTitleColor(marks: List<CoverArt.Mark>, color: Color, now: Look, px: Double, py: Double, prefersPaper: Boolean): Color {
    val specs = marks.map(CoverArt.Mark::toSpec)
    val c = com.welape.markio.library.CoverContrast.RGB(color.red.toDouble(), color.green.toDouble(), color.blue.toDouble())
    val paperC = now[Use.CoverPaper].let { com.welape.markio.library.CoverContrast.RGB(it.red.toDouble(), it.green.toDouble(), it.blue.toDouble()) }
    val inkC = now[Use.CoverInk].let { com.welape.markio.library.CoverContrast.RGB(it.red.toDouble(), it.green.toDouble(), it.blue.toDouble()) }
    val lampC = now[Use.Lamp].let { com.welape.markio.library.CoverContrast.RGB(it.red.toDouble(), it.green.toDouble(), it.blue.toDouble()) }
    val pageC = now[Use.Page].let { com.welape.markio.library.CoverContrast.RGB(it.red.toDouble(), it.green.toDouble(), it.blue.toDouble()) }
    val bg = com.welape.markio.library.CoverContrast.ground(specs, px, py, c, paperC, inkC, lampC, pageC)
    val fg = com.welape.markio.library.CoverContrast.readable(
        ground = bg,
        preferred = if (prefersPaper) paperC else inkC,
        fallback = if (prefersPaper) inkC else paperC,
    )
    return Color(fg.r.toFloat(), fg.g.toFloat(), fg.b.toFloat(), 1f)
}

/** 书名印在哪里、多大，跟着封面的画法走；字色按矢量底色保证对比度 >= 4.5，不看主题名。`unit` 是封面宽度的百分之一。 */
@Composable
private fun BoxScope.CoverTitle(book: Book, marks: List<CoverArt.Mark>, color: Color, unit: Dp) {
    val now = look
    val style = now.skin.slots.cover
    val spot = com.welape.markio.library.CoverContrast.titleSpot(style)
    val titleOn = remember(now, book.color, style) { readableTitleColor(marks, color, now, spot.x, spot.y, spot.prefersPaper) }
    when (style) {
        // 每个字一格，不管哪种字体都不会撑出书签。
        "thread" -> {
            val letters = book.name.take(8)
            val size = minOf(12.5f, 78 / (letters.length * 1.18f))
            Box(Modifier.offset(unit * 8.67f, unit * 8.67f).size(unit * 22.67f, unit * 89.33f), Alignment.Center) {
                Column { for (letter in letters) Box(Modifier.size(unit * 22.67f, unit * size * 1.18f), Alignment.Center) { Print("$letter", unit, size, 600, titleOn) } }
            }
        }
        "exercise" -> Row(Modifier.offset(unit * 15, unit * 38.67f)) {
            for (letter in book.name.take(5)) Box(Modifier.size(unit * 14.27f, unit * 16.67f), Alignment.Center) { Print("$letter", unit, 12f, 400, titleOn) }
        }
        "glaze" -> Print(book.name, unit, 11f, 500, titleOn, Modifier.align(Alignment.BottomCenter).padding(unit * 4, 0.dp, unit * 4, unit * 9.4f), spacing = 0.06f)
        "photogram" -> Print(book.name, unit, 10.5f, 500, titleOn, Modifier.align(Alignment.BottomStart).padding(unit * 7, 0.dp, unit * 7, unit * 3.6f), spacing = 0.06f)
        "plate" -> {
            val countOn = remember(now, book.color, style) { readableTitleColor(marks, color, now, 30.0, 30.0, prefersPaper = false) }
            Print("%03d".format(book.count), unit, 9.3f, 500, countOn, Modifier.offset(unit * 11.3f, unit * 16.5f), Voice.Mono)
            Print(book.name, unit, 13.5f, 650, titleOn, Modifier.align(Alignment.BottomStart).padding(unit * 11.5f, 0.dp, unit * 8, unit * 14))
        }
        "cloth" -> {
            val size = if (book.name.length > 8) 14f else 19f
            Print(book.lines(74.0 / size), unit, size, 800, titleOn, Modifier.padding(unit * 16, unit * 13, unit * 8, 0.dp), lines = 3)
        }
        "block" -> {
            Print(book.glyph, unit, 52f, 800, titleOn, Modifier.offset(unit * 9, unit * 6))
            Print(book.name, unit, 15f, 700, titleOn, Modifier.align(Alignment.BottomStart).padding(unit * 11, 0.dp, unit * 8, unit * 10))
        }
        else -> {
            Print(book.glyph, unit, 50f, 800, color, Modifier.offset(unit * 12, unit * 15))
            Print(book.name, unit, 11.5f, 600, titleOn, Modifier.align(Alignment.BottomStart).padding(unit * 13, 0.dp, unit * 10, unit * 12))
        }
    }
}

/** 印在封面上的字跟着封面大小走，不跟系统字号：放大了会印到封面外面去，书名在封面底下另有一份可读的。 */
@Composable
private fun Print(text: String, unit: Dp, size: Float, weight: Int, color: Color, modifier: Modifier = Modifier, voice: Voice = Voice.Heading, spacing: Float = 0f, lines: Int = 1) {
    val type = TextStyle(
        color = color, fontSize = with(LocalDensity.current) { (unit * size).toSp() }, fontWeight = FontWeight(weight), fontFamily = look.skin.family(voice),
        letterSpacing = spacing.em, lineHeight = 1.18.em, platformStyle = Typefaces.style,
        lineHeightStyle = LineHeightStyle(LineHeightStyle.Alignment.Center, LineHeightStyle.Trim.None),
    )
    BasicText(text, modifier, type, maxLines = lines, overflow = TextOverflow.Ellipsis)
}
