package com.welape.markio.editor

import com.welape.markio.drawing.DiagramState
import com.welape.markio.drawing.Maths
import com.welape.markio.text.PaintKind
import com.welape.markio.text.PaintLine
import com.welape.markio.text.PaintRun
import kotlin.math.ceil
import kotlin.math.max
import kotlin.math.min
import kotlin.math.round

/** 公式和图表各占多大。`diagram` 问图表画好了没有，给的是原文，和光标在不在里面。 */
internal class Figures(private val page: PageStyle, private val diagram: (String, Boolean) -> DiagramState) {
    /** 这一行上画什么。画不出来的图表换成平常的代码，照原文放着。 */
    fun of(line: PaintLine): Pair<PaintLine, Figure?> {
        val drawing = line.kind as? PaintKind.Drawing ?: return line to null
        val room = page.width - line.quote * page.quoteStep - line.level * page.step - if (drawing.isOpen) 2 * page.dp(INSET) else 0f
        val isShown = if (drawing.isOpen) drawing.isLast else drawing.isFirst
        fun fitted(sight: Figure.Sight, width: Float, height: Float): Figure {
            val scale = min(1f, room / max(1f, width))
            return Figure(sight, width * scale, height * scale, scale, drawing.isOpen)
        }
        if (!drawing.isDiagram) {
            if (!isShown) return line to null
            val own = Maths.of(drawing.source, page.size * 1.08f, isDisplay = true, page.skin) ?: return line to null
            return line to fitted(Figure.Sight.Formula(own), own.width, own.height)
        }
        return when (val state = diagram(drawing.source, drawing.isOpen)) {
            is DiagramState.Ready -> line to if (isShown) fitted(Figure.Sight.Diagram(state.drawing), page.dp(state.drawing.width), page.dp(state.drawing.height)) else null
            // 还没画过的，边写边等，底下先不占地方。
            DiagramState.Loading -> line to if (isShown && !drawing.isOpen) Figure(Figure.Sight.Waiting, room, page.lineHeight * 4) else null
            DiagramState.Broken -> (if (drawing.isOpen) line else line.copy(kind = if (drawing.isFence) PaintKind.Fence else PaintKind.Code, hidden = emptyList(), shown = emptyList())) to null
        }
    }

    /** 图上下都要空一点。印着横线的纸上占整数行。`less` 是收着的几行自己占掉的。 */
    fun room(figure: Figure?, less: Float = 0f): Float {
        if (figure == null) return 0f
        val height = figure.height + (if (figure.isPreview) 2 else 1) * round(page.size * 0.5f)
        return max(0f, (if (page.isRuled) ceil(height / page.lineHeight) * page.lineHeight else ceil(height)) - less)
    }

    /** 收着的行内公式，排成多大。`size` 是旁边的字多大，`room` 是一行有多宽。 */
    fun sum(run: PaintRun, size: Float, room: Float): Sum? {
        val own = Maths.of((run.kind as PaintRun.Kind.Formula).source, size * 1.05f, isDisplay = false, page.skin) ?: return null
        val side = page.dp(2f)
        return Sum(own, min(1f, (room - 2 * side) / max(1f, own.width)), side)
    }

    companion object {
        /** 成片的底色里，图离两边多远。 */
        const val INSET = 16f
    }
}
