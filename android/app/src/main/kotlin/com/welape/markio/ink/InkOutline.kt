package com.welape.markio.ink

import android.graphics.Path
import kotlin.math.PI
import kotlin.math.atan2
import kotlin.math.cos
import kotlin.math.hypot
import kotlin.math.max
import kotlin.math.min
import kotlin.math.round
import kotlin.math.sin
import kotlin.math.tan

/** 一笔的外形，一段段的线。画到屏幕上和写进 SVG 用同一份。 */
class InkOutline private constructor(private val steps: List<Step>) {
    /** `a`、`b` 是控制点，直线没有。 */
    private class Step(val kind: Char, val points: FloatArray)

    val path = Path().also { path ->
        for (step in steps) {
            val p = step.points
            when (step.kind) {
                'M' -> path.moveTo(p[0], p[1])
                'L' -> path.lineTo(p[0], p[1])
                'Q' -> path.quadTo(p[0], p[1], p[2], p[3])
                'C' -> path.cubicTo(p[0], p[1], p[2], p[3], p[4], p[5])
                else -> path.close()
            }
        }
    }

    fun svg() = steps.joinToString("") { it.kind + it.points.joinToString(" ", transform = ::number) }

    companion object {
        /** 把一串有粗细的点变成一笔的外形：两边各走一遍，两头收圆。 */
        fun of(points: List<InkFile.Point>): InkOutline {
            val steps = ArrayList<Step>()
            val first = points.firstOrNull() ?: return InkOutline(steps)
            val thin = ArrayList<InkFile.Point>().apply { add(first) }
            for (point in points) if (hypot(point.x - thin.last().x, point.y - thin.last().y) > 0.6f) thin += point
            if (thin.size == 1) {
                val r = radius(first)
                steps += Step('M', floatArrayOf(first.x + r, first.y))
                arc(first.x, first.y, r, 0f, 2 * PI.toFloat(), steps)
                steps += Step('Z', FloatArray(0))
                return InkOutline(steps)
            }
            val left = FloatArray(thin.size * 2)
            val right = FloatArray(thin.size * 2)
            for ((at, point) in thin.withIndex()) {
                val from = thin[max(0, at - 1)]
                val to = thin[min(thin.size - 1, at + 1)]
                val length = max(0.001f, hypot(to.x - from.x, to.y - from.y))
                val dx = -(to.y - from.y) / length * radius(point)
                val dy = (to.x - from.x) / length * radius(point)
                left[2 * at] = point.x + dx
                left[2 * at + 1] = point.y + dy
                right[2 * (thin.size - 1 - at)] = point.x - dx
                right[2 * (thin.size - 1 - at) + 1] = point.y - dy
            }
            val last = thin.last()
            val turn = atan2(last.y - thin[thin.size - 2].y, last.x - thin[thin.size - 2].x)
            val start = atan2(thin[1].y - first.y, thin[1].x - first.x)
            val half = PI.toFloat() / 2
            steps += Step('M', floatArrayOf(left[0], left[1]))
            smooth(left, steps)
            arc(last.x, last.y, radius(last), turn + half, -2 * half, steps)
            smooth(right, steps)
            arc(first.x, first.y, radius(first), start - half, -2 * half, steps)
            steps += Step('Z', FloatArray(0))
            return InkOutline(steps)
        }

        private fun radius(point: InkFile.Point) = max(0.3f, min(point.width, point.height) / 2)

        /** 采样点当控制点，中点当端点，折线就顺了。 */
        private fun smooth(points: FloatArray, steps: MutableList<Step>) {
            for (at in 2 until points.size step 2) {
                val (x, y) = points[at - 2] to points[at - 1]
                steps += Step('Q', floatArrayOf(x, y, (x + points[at]) / 2, (y + points[at + 1]) / 2))
            }
            steps += Step('L', floatArrayOf(points[points.size - 2], points[points.size - 1]))
        }

        /** 一段圆弧，每四分之一圈一段曲线。 */
        private fun arc(x: Float, y: Float, r: Float, from: Float, sweep: Float, steps: MutableList<Step>) {
            val count = round(kotlin.math.abs(sweep) / (PI.toFloat() / 2)).toInt().coerceAtLeast(1)
            val each = sweep / count
            val k = 4f / 3 * tan(each / 4) * r
            for (at in 0 until count) {
                val (a, b) = from + each * at to from + each * (at + 1)
                steps += Step('C', floatArrayOf(
                    x + r * cos(a) - k * sin(a), y + r * sin(a) + k * cos(a),
                    x + r * cos(b) + k * sin(b), y + r * sin(b) - k * cos(b),
                    x + r * cos(b), y + r * sin(b),
                ))
            }
        }

        fun number(value: Float): String {
            val short = round(value * 10) / 10
            return if (short == round(short)) short.toInt().toString() else short.toString()
        }
    }
}
