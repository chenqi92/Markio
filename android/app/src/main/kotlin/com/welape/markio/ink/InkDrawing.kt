package com.welape.markio.ink

import android.graphics.Canvas
import android.graphics.Paint
import com.welape.markio.design.Look
import com.welape.markio.design.Use

/** 画好的一张手写。颜色跟着主题走，夜里看还是看得清。 */
class InkDrawing(file: InkFile) {
    private val top = file.top

    // 荧光笔压在字下面，先画。
    private val shapes = file.strokes.sortedBy { it.pen != InkFile.Pen.Marker }.map { it.pen to InkOutline.of(it.points).path }

    fun draw(canvas: Canvas, look: Look) {
        canvas.translate(0f, -top)
        for ((pen, path) in shapes) canvas.drawPath(path, paint.apply { color = color(pen, look) })
    }

    companion object {
        private val paint = Paint(Paint.ANTI_ALIAS_FLAG)

        fun color(pen: InkFile.Pen, look: Look) = look.argb(
            when (pen) {
                InkFile.Pen.Ink -> Use.Ink
                InkFile.Pen.Marker -> Use.Mark
                InkFile.Pen.Red -> Use.Need
            },
        )
    }
}
