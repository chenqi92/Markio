package com.welape.markio.library

import kotlin.math.hypot
import kotlin.math.max
import kotlin.math.min
import kotlin.math.pow

/**
 * 纯按封面矢量路径数据（M/L/Q/C/Z）与主题调色板数据计算书名落点底色，
 * 并保证最终书名字色满足 WCAG >= 4.5 对比度，完全不看主题名。
 */
object CoverContrast {
    data class RGB(val r: Double, val g: Double, val b: Double) {
        fun clamped() = RGB(r.coerceIn(0.0, 1.0), g.coerceIn(0.0, 1.0), b.coerceIn(0.0, 1.0))

        fun mixed(other: RGB, share: Double): RGB {
            val s = share.coerceIn(0.0, 1.0)
            return RGB(r + (other.r - r) * s, g + (other.g - g) * s, b + (other.b - b) * s).clamped()
        }

        val luminance: Double
            get() {
                fun lin(v: Double): Double = if (v <= 0.04045) v / 12.92 else ((v + 0.055) / 1.055).pow(2.4)
                return 0.2126 * lin(r) + 0.7152 * lin(g) + 0.0722 * lin(b)
            }

        fun contrast(other: RGB): Double {
            val l1 = luminance + 0.05
            val l2 = other.luminance + 0.05
            return max(l1, l2) / min(l1, l2)
        }

        fun toArgb(): Int {
            val ri = (r.coerceIn(0.0, 1.0) * 255.0 + 0.5).toInt()
            val gi = (g.coerceIn(0.0, 1.0) * 255.0 + 0.5).toInt()
            val bi = (b.coerceIn(0.0, 1.0) * 255.0 + 0.5).toInt()
            return (0xFF shl 24) or (ri shl 16) or (gi shl 8) or bi
        }

        companion object {
            val BLACK = RGB(0.0, 0.0, 0.0)
            val WHITE = RGB(1.0, 1.0, 1.0)

            fun fromHex(hex: String?): RGB {
                var digits = (hex ?: "").trim().removePrefix("#")
                if (digits.length == 3) {
                    digits = buildString(6) { for (c in digits) { append(c); append(c) } }
                }
                val v = if (digits.length == 6) digits.toIntOrNull(16) else null
                if (v == null) return RGB(1.0, 0.0, 1.0)
                return RGB(
                    ((v ushr 16) and 0xFF) / 255.0,
                    ((v ushr 8) and 0xFF) / 255.0,
                    (v and 0xFF) / 255.0,
                )
            }

            fun fromArgb(argb: Int): RGB = RGB(
                ((argb ushr 16) and 0xFF) / 255.0,
                ((argb ushr 8) and 0xFF) / 255.0,
                (argb and 0xFF) / 255.0,
            )
        }
    }

    data class MarkSpec(
        val d: String,
        val fill: String? = null,
        val fillAlpha: Double = 1.0,
        val evenOdd: Boolean = false,
        val clip: String? = null,
    )

    data class TitleSpot(val x: Double, val y: Double, val prefersPaper: Boolean)

    fun titleSpot(style: String): TitleSpot = when (style) {
        "thread" -> TitleSpot(30.0, 80.0, prefersPaper = false)
        "exercise" -> TitleSpot(75.0, 70.0, prefersPaper = false)
        "glaze" -> TitleSpot(75.0, 182.0, prefersPaper = false)
        "photogram" -> TitleSpot(60.0, 190.0, prefersPaper = true)
        "plate" -> TitleSpot(60.0, 170.0, prefersPaper = false)
        "cloth" -> TitleSpot(60.0, 45.0, prefersPaper = true)
        "block" -> TitleSpot(60.0, 175.0, prefersPaper = false)
        else -> TitleSpot(60.0, 175.0, prefersPaper = false)
    }

    fun ground(
        marks: List<MarkSpec>,
        px: Double,
        py: Double,
        cover: RGB,
        paper: RGB,
        ink: RGB,
        lamp: RGB,
        page: RGB,
    ): RGB {
        var acc = page
        for (mark in marks) {
            val fill = mark.fill ?: continue
            if (mark.clip != null && !containsPoint(mark.clip, px, py, evenOdd = false)) continue
            if (!containsPoint(mark.d, px, py, evenOdd = mark.evenOdd)) continue
            if (fill == "burn") {
                val dist = hypot(px - 75.0, py - 92.0) / 143.0
                if (dist > 0.62) {
                    val t = ((dist - 0.62) / (1.0 - 0.62)).coerceIn(0.0, 1.0)
                    acc = acc.mixed(RGB.BLACK, 0.26 * t)
                }
                continue
            }
            val base = when (fill) {
                "c" -> cover
                "paper" -> paper
                "ink" -> ink
                "lamp" -> lamp
                "glaze" -> paper.mixed(cover, 0.38)
                "paperLight" -> paper.mixed(RGB.WHITE, 0.22)
                else -> RGB.fromHex(fill)
            }
            acc = acc.mixed(base, mark.fillAlpha)
        }
        return acc
    }

    fun readable(ground: RGB, preferred: RGB, fallback: RGB, minimum: Double = 4.5): RGB {
        if (preferred.contrast(ground) >= minimum) return preferred
        if (fallback.contrast(ground) >= minimum) return fallback
        val start = if (preferred.contrast(ground) >= fallback.contrast(ground)) preferred else fallback
        val pole = if (RGB.WHITE.contrast(ground) >= RGB.BLACK.contrast(ground)) RGB.WHITE else RGB.BLACK
        var lo = 0.0
        var hi = 1.0
        repeat(16) {
            val mid = (lo + hi) * 0.5
            if (start.mixed(pole, mid).contrast(ground) >= minimum) hi = mid else lo = mid
        }
        return start.mixed(pole, hi)
    }

    /** 将 M/L/Q/C/Z 绝对路径离散为折线段并按射线缠绕数 / 奇偶规则判定点是否在多边形内。 */
    fun containsPoint(d: String, px: Double, py: Double, evenOdd: Boolean): Boolean {
        val segments = ArrayList<DoubleArray>()
        var startX = 0.0
        var startY = 0.0
        var curX = 0.0
        var curY = 0.0
        fun addSeg(x1: Double, y1: Double, x2: Double, y2: Double) {
            if (x1 != x2 || y1 != y2) segments += doubleArrayOf(x1, y1, x2, y2)
        }
        for (step in Regex("[MLCQZ][^MLCQZ]*").findAll(d)) {
            val cmd = step.value[0]
            val nums = step.value.drop(1).trim().split(Regex("\\s+")).mapNotNull { it.toDoubleOrNull() }
            when (cmd) {
                'M' -> if (nums.size >= 2) {
                    curX = nums[0]; curY = nums[1]
                    startX = curX; startY = curY
                }
                'L' -> if (nums.size >= 2) {
                    addSeg(curX, curY, nums[0], nums[1])
                    curX = nums[0]; curY = nums[1]
                }
                'Q' -> if (nums.size >= 4) {
                    val (cx, cy, ex, ey) = nums
                    var lx = curX; var ly = curY
                    for (s in 1..12) {
                        val t = s / 12.0
                        val mt = 1.0 - t
                        val nx = mt * mt * curX + 2 * mt * t * cx + t * t * ex
                        val ny = mt * mt * curY + 2 * mt * t * cy + t * t * ey
                        addSeg(lx, ly, nx, ny)
                        lx = nx; ly = ny
                    }
                    curX = ex; curY = ey
                }
                'C' -> if (nums.size >= 6) {
                    val c1x = nums[0]; val c1y = nums[1]
                    val c2x = nums[2]; val c2y = nums[3]
                    val ex = nums[4]; val ey = nums[5]
                    var lx = curX; var ly = curY
                    for (s in 1..16) {
                        val t = s / 16.0
                        val mt = 1.0 - t
                        val nx = mt * mt * mt * curX + 3 * mt * mt * t * c1x + 3 * mt * t * t * c2x + t * t * t * ex
                        val ny = mt * mt * mt * curY + 3 * mt * mt * t * c1y + 3 * mt * t * t * c2y + t * t * t * ey
                        addSeg(lx, ly, nx, ny)
                        lx = nx; ly = ny
                    }
                    curX = ex; curY = ey
                }
                'Z' -> {
                    addSeg(curX, curY, startX, startY)
                    curX = startX; curY = startY
                }
            }
        }
        if (curX != startX || curY != startY) {
            addSeg(curX, curY, startX, startY)
        }
        var winding = 0
        var crossings = 0
        for (seg in segments) {
            val x1 = seg[0]; val y1 = seg[1]; val x2 = seg[2]; val y2 = seg[3]
            if ((y1 > py) != (y2 > py)) {
                val xHit = x1 + (py - y1) * (x2 - x1) / (y2 - y1)
                if (xHit > px) {
                    crossings++
                    winding += if (y2 > y1) 1 else -1
                }
            }
        }
        return if (evenOdd) (crossings and 1) == 1 else winding != 0
    }
}
