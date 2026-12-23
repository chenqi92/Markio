package com.welape.markio.ink

import android.util.Base64
import org.json.JSONArray
import org.json.JSONException
import org.json.JSONObject
import kotlin.math.max
import kotlin.math.round

/** 一张手写。文件是普通的 SVG，别的软件里也看得到；笔画的采样点存在里面，拿回来还能接着写。格式和苹果端一样。 */
class InkFile(val width: Float, val height: Float, val strokes: List<Stroke> = emptyList(), /** 认出来的字，搜得到这一张。 */ val text: String? = null) {
    /** `code` 是几端共用的叫法。 */
    enum class Pen(val code: String, val paint: String) {
        Ink("ink", "var(--ink)"), Marker("marker", "#f2c94c"), Red("red", "#c23b2a");

        companion object {
            fun of(code: String) = entries.firstOrNull { it.code == code } ?: Ink
        }
    }

    /**
     * 笔画上的一点。`time` 是从落笔算起的秒数，`width` 是笔画在这里多宽。
     *
     * 后面几个这里用不上，原样带着，回到 iPad 上还是原来那支笔写的样子。
     */
    data class Point(
        val x: Float, val y: Float, val time: Float, val width: Float, val height: Float = width,
        val opacity: Float = 1f, val force: Float = 1f, val azimuth: Float = 0f, val altitude: Float = 1.571f,
    )

    data class Stroke(val pen: Pen, val points: List<Point>)

    /** 从纸的哪里开始有字。上面空着的不放进正文，坐标不变，再打开时还在原来的位置。 */
    val top = max(0f, (strokes.minOfOrNull { stroke -> stroke.points.minOfOrNull { it.y - it.width / 2 } ?: height } ?: 0f) - 16)

    fun svg(): ByteArray {
        // 荧光笔压在字下面，先画。
        val shapes = strokes.sortedBy { it.pen != Pen.Marker }.joinToString("\n") {
            val opacity = if (it.pen == Pen.Marker) " fill-opacity=\".55\"" else ""
            "<path d=\"${InkOutline.of(it.points).svg()}\" fill=\"${it.pen.paint}\"$opacity/>"
        }
        val (w, h) = InkOutline.number(width) to InkOutline.number(height - top)
        return listOfNotNull(
            "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 ${InkOutline.number(top)} $w $h\" width=\"$w\" height=\"$h\">",
            text?.let { "<desc>${it.replace("&", "&amp;").replace("<", "&lt;").replace(">", "&gt;")}</desc>" },
            OPEN + Base64.encodeToString(json().toByteArray(), Base64.NO_WRAP) + CLOSE,
            "<style>:root{--ink:#1b1b1b}@media(prefers-color-scheme:dark){:root{--ink:#eee}}</style>",
            shapes.ifEmpty { null },
            "</svg>\n",
        ).joinToString("\n").toByteArray()
    }

    private fun json(): String {
        val data = JSONObject().put("width", width.toDouble()).put("height", height.toDouble())
        text?.let { data.put("text", it) }
        return data.put("strokes", JSONArray(strokes.map { stroke ->
            val values = JSONArray()
            for (p in stroke.points) for (v in floatArrayOf(p.x, p.y, p.time, p.width, p.height, p.opacity, p.force, p.azimuth, p.altitude)) values.put(round(v * 1000.0) / 1000)
            JSONObject().put("pen", stroke.pen.code).put("values", values)
        })).toString()
    }

    companion object {
        private const val OPEN = "<metadata id=\"markio-ink\">"
        private const val CLOSE = "</metadata>"

        /** 不是自己写的 SVG 返回空的。 */
        fun parse(svg: ByteArray): InkFile? {
            val text = String(svg)
            val from = text.indexOf(OPEN).takeIf { it >= 0 }?.plus(OPEN.length) ?: return null
            val to = text.indexOf(CLOSE, from).takeIf { it >= 0 } ?: return null
            return try {
                read(JSONObject(String(Base64.decode(text.substring(from, to), Base64.DEFAULT))))
            } catch (_: JSONException) {
                null
            } catch (_: IllegalArgumentException) {
                null
            }
        }

        private fun read(data: JSONObject): InkFile? {
            val (width, height) = data.getDouble("width").toFloat() to data.getDouble("height").toFloat()
            if (width <= 0 || height <= 0) return null
            val strokes = data.getJSONArray("strokes")
            return InkFile(width, height, List(strokes.length()) { at ->
                val stroke = strokes.getJSONObject(at)
                val values = stroke.getJSONArray("values")
                fun value(at: Int) = values.getDouble(at).toFloat()
                Stroke(Pen.of(stroke.getString("pen")), List(values.length() / 9) {
                    val i = it * 9
                    Point(value(i), value(i + 1), value(i + 2), value(i + 3), value(i + 4), value(i + 5), value(i + 6), value(i + 7), value(i + 8))
                })
            }, data.optString("text").ifEmpty { null })
        }
    }
}
