package com.welape.markio.text

/**
 * 编辑器照着画的样子：每一行是什么，行里哪几个字是什么，哪些标记这会儿收着。
 *
 * 文字还是原文，一个不多一个不少，样子只是附在上面，光标、选区、输入法都不用换算位置。
 * 位置一律按 UTF-16 算。
 */
data class PaintLine(
    /** 含换行符。 */
    val range: Span,
    val kind: PaintKind,
    /** 在几层引用里。 */
    val quote: Int = 0,
    /** 在第几层列表里。同一项后面几行也算，要缩到一样的位置。 */
    val level: Int = 0,
    /** 列表项的第一行才有。 */
    val bullet: PaintBullet? = null,
    /** 按起点排好，不出这一行。可以套着：链接里的粗体两样都要。 */
    val runs: List<PaintRun> = emptyList(),
    /** 这会儿收起来的几段，互不重叠。换行符不会在里面。 */
    val hidden: List<Span> = emptyList(),
    /** 光标碰着、正露出来的标记，画得比正文淡。 */
    val shown: List<Span> = emptyList(),
    /** 表格的一行里，每一格的内容在哪里。竖线和两边的空格一直收着，由界面对齐。 */
    val cells: List<PaintCell> = emptyList(),
)

sealed interface PaintKind {
    /** 隔开上下两段的空行，画成段距就好。 */
    data object Gap : PaintKind

    /** 真的空着的一行，光标可以停在这里写。 */
    data object Blank : PaintKind
    data object Body : PaintKind
    data class Heading(val level: Int) : PaintKind

    /** 代码的内容。画不出来的图表也照代码来。 */
    data object Code : PaintKind

    /** 围栏那一行。 */
    data object Fence : PaintKind

    /** 排不出来的公式，照原文放着。 */
    data object Math : PaintKind

    /** 单独一段的公式、图表。收着的时候画成一张图，光标进去才露出原文，图移到原文下面。 */
    data class Drawing(
        val isDiagram: Boolean,
        val source: String,
        /** 是不是这一块的头一行、末一行。收着的时候图画在头一行，露着的时候画在末一行下面。 */
        val isFirst: Boolean,
        val isLast: Boolean,
        /** 这一行是围栏。 */
        val isFence: Boolean,
        /** 露着原文。 */
        val isOpen: Boolean = false,
    ) : PaintKind
    data object TableHead : PaintKind
    data object TableRule : PaintKind
    data object Table : PaintKind

    /** 分隔线。 */
    data object Rule : PaintKind

    /** 整段只有一张图。`target` 是解码后的目标，`label` 是说明文字。 */
    data class Picture(val target: String, val label: String) : PaintKind

    /** 提示块的第一行。 */
    data class Callout(val kind: String) : PaintKind

    /** 文档开头的属性。 */
    data object Front : PaintKind
    data object Html : PaintKind
    data object Footnote : PaintKind

    /** 账号块。光标不在里面时整行都收着，由界面遮住。 */
    data object Credential : PaintKind
}

/** `range` 把后面的空格也算在内，正文从这里往后开始。 */
data class PaintBullet(val kind: Kind, val range: Span) {
    sealed interface Kind {
        data object Dot : Kind
        data object Number : Kind

        /** `mark` 是方括号里那个字的位置，勾选只改它。 */
        data class Task(val isDone: Boolean, val mark: Int) : Kind
    }
}

data class PaintRun(val range: Span, val kind: Kind) {
    sealed interface Kind {
        data object Strong : Kind
        data object Emphasis : Kind
        data object Strike : Kind
        data object Highlight : Kind
        data object Code : Kind
        data object Math : Kind

        /** 排得出来的公式，整个收着。 */
        data class Formula(val source: String) : Kind
        data object Html : Kind
        data object Tag : Kind
        data object Footnote : Kind

        /** 代码里分颜色的几个字。 */
        data class Ink(val ink: CodeInk) : Kind

        /** 夹在字里的图。 */
        data class Image(val target: String) : Kind

        /** `isExternal` 的 `target` 是完整网址，其余的交给链接规则去找。 */
        data class Link(val target: String, val anchor: String?, val isExternal: Boolean) : Kind
    }
}

data class PaintCell(val range: Span, val align: Align) {
    enum class Align { START, CENTER, END }
}

/** 屏幕上要重新涂的几行。 */
data class Paint(
    /** 涂完以后屏幕上是哪一次，下次带着它来，只给变了的。 */
    val ticket: Int,
    val lines: List<PaintLine>,
)

/** 把 `range` 换成 `text`。 */
data class TextEdit(val range: Span, val text: String)

/** 一次按键、一次撤销要改的地方。 */
data class TextChange(
    /** 从后往前，互不重叠，挨个改过去位置不会错。 */
    val edits: List<TextEdit>,
    /** 改完以后光标都在哪里，从前往后排。空的就让光标跟着原来的字走。 */
    val carets: List<Span> = emptyList(),
) {
    constructor(edits: List<TextEdit>, select: Span?) : this(edits, listOfNotNull(select))

    /** 只要一个的地方用。 */
    val select: Span? get() = carets.firstOrNull()
}

/** 有特别意思的按键和按钮。 */
sealed interface TextKey {
    data object Enter : TextKey
    data object Backspace : TextKey
    data object Tab : TextKey
    data object BackTab : TextKey
    data object Strong : TextKey
    data object Emphasis : TextKey
    data object Strike : TextKey
    data object Highlight : TextKey
    data object Code : TextKey
    data object Link : TextKey
    data object Body : TextKey
    data class Heading(val level: Int) : TextKey
    data object Dots : TextKey
    data object Numbers : TextKey
    data object Tasks : TextKey
    data object Quote : TextKey

    /** 勾上或去掉选区起点那一行的任务。 */
    data object Check : TextKey

    /** 另起一段放进去：一张图、一张手写、一个表格。 */
    data class Insert(val block: String) : TextKey

    /** 也是另起一段放进去，光标停在里面第 `caret` 个字，接着写。 */
    data class Open(val block: String, val caret: Int) : TextKey
}

/** 整行往后挪 `by` 个字，行里的位置跟着挪。 */
fun PaintLine.shifted(by: Int): PaintLine {
    if (by == 0) return this
    return copy(
        range = range.shifted(by),
        bullet = bullet?.let { PaintBullet(it.kind.shifted(by), it.range.shifted(by)) },
        runs = runs.map { PaintRun(it.range.shifted(by), it.kind) },
        hidden = hidden.map { it.shifted(by) },
        shown = shown.map { it.shifted(by) },
        cells = cells.map { PaintCell(it.range.shifted(by), it.align) },
    )
}

private fun PaintBullet.Kind.shifted(by: Int): PaintBullet.Kind =
    if (this is PaintBullet.Kind.Task) PaintBullet.Kind.Task(isDone, mark + by) else this
