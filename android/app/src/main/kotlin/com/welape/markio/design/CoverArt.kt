package com.welape.markio.design

import androidx.compose.ui.graphics.Brush
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.Path
import androidx.compose.ui.graphics.PathFillType
import androidx.compose.ui.graphics.StrokeCap
import androidx.compose.ui.graphics.drawscope.DrawScope
import androidx.compose.ui.graphics.drawscope.Stroke
import androidx.compose.ui.graphics.drawscope.clipPath
import androidx.compose.ui.graphics.lerp
import androidx.compose.ui.geometry.Offset
import org.json.JSONObject

/** 八种封面的画法。路径是数据，和主题放在一起，各平台画出来一个样；颜色在画的时候才定。 */
class CoverArt(text: String) {
    /** 解开了的一笔，画很多次只解一次。 */
    class Mark(data: JSONObject) {
        val rawD: String = data.getString("d")
        val rawClip: String? = data.optString("clip").takeIf { it.isNotEmpty() }
        val evenOdd: Boolean = data.optBoolean("evenOdd")
        val path = marks(rawD).apply { if (evenOdd) fillType = PathFillType.EvenOdd }
        val clip = rawClip?.let(::marks)
        val fill = data.optString("fill").takeIf { it.isNotEmpty() }
        val fillAlpha = data.optDouble("fillAlpha", 1.0).toFloat()
        val stroke = data.optString("stroke").takeIf { it.isNotEmpty() }
        val strokeAlpha = data.optDouble("strokeAlpha", 1.0).toFloat()
        val width = data.optDouble("width", 1.0).toFloat()
        val isRound = data.optBoolean("round")

        fun toSpec() = com.welape.markio.library.CoverContrast.MarkSpec(
            d = rawD,
            fill = fill,
            fillAlpha = fillAlpha.toDouble(),
            evenOdd = evenOdd,
            clip = rawClip,
        )
    }

    private val styles = JSONObject(text).getJSONObject("styles")
    private val opened = HashMap<String, List<Mark>>()

    /** 同一本书每次画出来都一样，相邻的几本不重样。 */
    fun marks(style: String, index: Int): List<Mark> {
        val variants = styles.optJSONArray(style) ?: return emptyList()
        val at = index % variants.length()
        return opened.getOrPut("$style$at") { variants.getJSONArray(at).let { all -> List(all.length()) { Mark(all.getJSONObject(it)) } } }
    }

    companion object {
        const val WIDTH = 150f
        const val HEIGHT = 204f

        /** 只认绝对坐标的 M L C Q Z，数据里就这五种。 */
        internal fun marks(text: String): Path {
            val path = Path()
            for (step in Regex("[MLCQZ][^MLCQZ]*").findAll(text)) {
                val n = step.value.drop(1).split(' ').mapNotNull(String::toFloatOrNull)
                when (step.value[0]) {
                    'M' -> path.moveTo(n[0], n[1])
                    'L' -> path.lineTo(n[0], n[1])
                    'Q' -> path.quadraticTo(n[0], n[1], n[2], n[3])
                    'C' -> path.cubicTo(n[0], n[1], n[2], n[3], n[4], n[5])
                    'Z' -> path.close()
                }
            }
            return path
        }
    }
}

/** 照 150×204 的尺寸画，外面自己缩放。`color` 是这本书的颜色。 */
fun DrawScope.drawCover(marks: List<CoverArt.Mark>, color: Color, look: Look) {
    fun paint(name: String) = when (name) {
        "c" -> color
        "paper" -> look[Use.CoverPaper]
        "ink" -> look[Use.CoverInk]
        "lamp" -> look[Use.Lamp]
        "glaze" -> lerp(look[Use.CoverPaper], color, 0.38f)
        "paperLight" -> lerp(look[Use.CoverPaper], Color.White, 0.22f)
        else -> hex(name)
    }
    for (mark in marks) {
        val draw: DrawScope.() -> Unit = {
            when (mark.fill) {
                null -> {}
                // 晒印四角压暗，中间保持原色。
                "burn" -> drawPath(
                    mark.path,
                    Brush.radialGradient(0.62f to Color.Transparent, 1f to Color.Black.copy(alpha = 0.26f), center = Offset(75f, 92f), radius = 143f),
                )
                else -> drawPath(mark.path, paint(mark.fill), alpha = mark.fillAlpha)
            }
            mark.stroke?.let {
                drawPath(mark.path, paint(it), mark.strokeAlpha, Stroke(mark.width, cap = if (mark.isRound) StrokeCap.Round else StrokeCap.Butt))
            }
        }
        mark.clip?.let { clipPath(it) { draw() } } ?: draw()
    }
}
