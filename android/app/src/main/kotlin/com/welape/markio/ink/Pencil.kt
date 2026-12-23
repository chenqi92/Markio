package com.welape.markio.ink

import com.welape.markio.ink.InkFile.Pen
import com.welape.markio.ink.InkFile.Point
import kotlin.math.hypot
import kotlin.math.min

/** 正写着的一笔。笔照压感定粗细；手指没有压感，照快慢：慢的粗，快的细，和真笔一样。 */
internal class Pencil(val pen: Pen, private val hasPressure: Boolean, private val began: Long) {
    val points = ArrayList<Point>()

    fun add(x: Float, y: Float, time: Long, pressure: Float, azimuth: Float, altitude: Float) {
        val seconds = (time - began) / 1000f
        val last = points.lastOrNull()
        val far = if (last == null) 0f else hypot(x - last.x, y - last.y)
        if (last != null && far < 0.4f) return
        val force = pressure.coerceIn(0f, 1f)
        val aim = when {
            pen == Pen.Marker -> 18f
            hasPressure -> 1.2f + 3.6f * force
            // 刚落笔还不知道快慢。
            last == null -> 2.6f
            else -> 4f - 2.2f * min(1f, far / ((seconds - last.time) * 1000).coerceAtLeast(1f) / 1.6f)
        }
        val width = if (last == null || pen == Pen.Marker) aim else last.width * 0.65f + aim * 0.35f
        points += Point(x, y, seconds, width, force = if (hasPressure) force else 1f, azimuth = azimuth, altitude = altitude)
    }

    fun stroke() = InkFile.Stroke(pen, points)
}
