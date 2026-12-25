package com.welape.markio.editor

import com.welape.markio.design.Glyph
import com.welape.markio.design.Use
import com.welape.markio.drawing.DiagramDrawing
import com.welape.markio.drawing.MathDrawing
import com.welape.markio.text.PaintCell
import com.welape.markio.text.PaintKind
import com.welape.markio.text.PaintLine

/** 一行怎么画，挂在这一行的文字上，排版和画的时候取用。生成以后不再变。 */
data class LineLook(
    val kind: PaintKind = PaintKind.Body,
    val block: Block? = null,
    val quote: Int = 0,
    /** 正文从纸的左边缩进多少。 */
    val indent: Float = 0f,
    /** 这一片的底色从哪里开始，比正文靠左。 */
    val edge: Float = 0f,
    /** 右边让开多少。 */
    val tail: Float = 0f,
    /** 一行多高，基线离顶上多远。 */
    val height: Float = 0f,
    val baseline: Float = 0f,
    /** 正文多大的字，画项目符号用。 */
    val size: Float = 0f,
    val ink: Int = 0,
    val bullet: Bullet? = null,
    /** 整行的原文都收着，只看得到画出来的东西。 */
    val isFolded: Boolean = false,
    val above: Float = 0f,
    val below: Float = 0f,
    val picture: Picture? = null,
    val figure: Figure? = null,

    /** 行里夹着公式，有的比一行高。 */
    val hasSums: Boolean = false,
    val cells: List<Cell> = emptyList(),
    /** 格子放不下，字由我们自己折行画。 */
    val isWrapped: Boolean = false,
    /** 表格的一行原本是什么，位置从行首算起。自己折行的时候样子都换掉了，重新放得下时照它恢复。 */
    val plain: PaintLine? = null,
    /** 是不是这一片的头一行、末一行。 */
    val isFirst: Boolean = true,
    val isLast: Boolean = true,
    /** 大标题印在一条通栏的色带上。 */
    val isBand: Boolean = false,
) {
    /** 连成一片的几行共用一块底，或者一条竖线。 */
    sealed interface Block {
        data object Code : Block
        data object Front : Block
        data object Credential : Block
        data object Table : Block
        data object Quote : Block
        data class Callout(val kind: String) : Block
    }

    sealed interface Bullet {
        data class Dot(val level: Int) : Bullet
        data class Number(val text: String) : Bullet
        data class Task(val isDone: Boolean) : Bullet
    }

    /** 表格的一格，位置从行首算起。`left` 是这一格的左边。 */
    data class Cell(
        val start: Int,
        val end: Int,
        val align: PaintCell.Align,
        /** 带着样子的内容。放不下、要自己折行画时，原文收起来了，照这一份画。 */
        val words: CharSequence = "",
        val left: Float = 0f,
        val width: Float = 0f,
    )

    data class Picture(
        val target: String,
        val label: String = "",
        val width: Float = 0f,
        val height: Float = 0f,
        val requestedWidthDp: Int? = null,
        val isInk: Boolean = false,
        val isLater: Boolean = false,
        val laterName: String = "",
        val percent: Int? = null,
    )
}

/** 单独一段的公式、图表画成的样子。`isPreview` 是正露着原文，这是底下的样子。 */
data class Figure(val sight: Sight, val width: Float, val height: Float, val scale: Float = 1f, val isPreview: Boolean = false) {
    sealed interface Sight {
        data class Formula(val drawing: MathDrawing) : Sight
        data class Diagram(val drawing: DiagramDrawing) : Sight

        /** 正画着，先占个地方。 */
        data object Waiting : Sight
    }
}

/** 一个链接指向哪里。 */
data class Goal(val target: String, /** 要翻到哪个标题。 */ val anchor: String?, val isExternal: Boolean)

/** 提示块的几种。 */
class Callout(val name: String, val glyph: Glyph, val ink: Use, val ground: Use) {
    companion object {
        fun of(kind: String) = when (kind) {
            "tip" -> TIP
            "important" -> IMPORTANT
            "warning" -> WARNING
            "caution" -> CAUTION
            else -> NOTE
        }

        private val TIP = Callout("提示", Glyph.Tip, Use.Ok, Use.Sunk)
        private val IMPORTANT = Callout("重要", Glyph.Important, Use.Accent, Use.Wash)
        private val WARNING = Callout("注意", Glyph.Warning, Use.Need, Use.NeedWash)
        private val CAUTION = Callout("小心", Glyph.Trouble, Use.Bad, Use.NeedWash)
        private val NOTE = Callout("说明", Glyph.Note, Use.WashInk, Use.Wash)
    }
}
