package com.welape.markio.text

/** 语法树的一个节点。整棵树按出现的先后排成一列，嵌套再深也不用递归。 */
internal data class Node(
    var kind: Kind,
    /** 原文里的位置，从这一块的开头数起。 */
    var start: Int,
    var end: Int,
    /** 文字内容在哪里。链接、脚注、提示块是 `links`、`names` 里的下标，任务是方括号里那个字的位置。 */
    var from: Int = 0,
    var to: Int = 0,
    /** 这一种里再分的几样，看 [Kind] 的说明。 */
    var detail: Int = 0,
    /** 后代到哪个下标为止，不含。 */
    var stop: Int = 0,
    /** 内容不是照抄原文的（解过实体、去过缩进），`from` 到 `to` 指的是块里 `pool` 的一段。 */
    var isPooled: Boolean = false,
) {
    /** 勾上的任务、表头、单独成行的公式。 */
    val isOn: Boolean get() = detail != 0
}

internal enum class Kind {
    PARAGRAPH,

    /** `detail` 是第几级。 */
    HEADING,

    /** `CALLOUT` 的 `from` 是 `names` 里的类型名。 */
    QUOTE, CALLOUT, CALLOUT_TITLE,
    LIST, ITEM, TASK,

    /** `CELL` 的 `detail` 是 [PaintCell.Align] 的序号。 */
    TABLE, ROW, CELL,

    /** `INDENTED` 是缩进出来的代码，没有围栏。 */
    CODE, INDENTED, DIAGRAM, MATH, HTML, RULE, CREDENTIAL,

    /** `from` 是 `names` 里的名字。 */
    FOOTNOTE,
    COMMENT, BLOCK_ID,

    TEXT, SOFT_BREAK, HARD_BREAK, ESCAPE,
    CODE_SPAN, MATH_SPAN, HTML_SPAN,
    COMMENT_SPAN, BLOCK_ID_SPAN,
    STRONG, EMPHASIS, STRIKE, HIGHLIGHT,

    /** `from` 是 `links` 里的下标。 */
    LINK,
    FOOTNOTE_MARK;

    /** 里面可以再放段落、列表这些。 */
    val holdsBlocks: Boolean get() = this == QUOTE || this == CALLOUT || this == ITEM || this == TASK || this == FOOTNOTE

    /** 里面直接放文字的块。 */
    val isLeaf: Boolean
        get() = when (this) {
            PARAGRAPH, HEADING, CALLOUT_TITLE, TABLE, CODE, INDENTED, DIAGRAM, MATH, HTML, CREDENTIAL, COMMENT, BLOCK_ID -> true
            else -> false
        }
}

internal data class LinkNode(
    val kind: Link.Kind,
    val target: Target,
    /** 双链里写明的显示文字。普通链接的显示文字在子节点里。 */
    val label: String? = null,
    /** 目标在原文里的位置，从这一块的开头数起。 */
    val place: Span = Span.at(0),
    /** 引用式链接用的名字，目标写在定义那里。 */
    val definition: String? = null,
) {
    /** 双链显示成什么字。 */
    val shown: String
        get() {
            if (label != null) return label
            val anchor = target.anchor ?: return target.path
            return if (target.path.isEmpty()) anchor else "${target.path} > $anchor"
        }

    /** 是图片，或者嵌进来的图片文件，就给出目标。 */
    val picture: String?
        get() {
            val place = if (target.isExternal) target.url else target.path
            return when (kind) {
                Link.Kind.IMAGE -> place
                Link.Kind.EMBED -> place.takeIf { it.substringAfterLast('.', "").lowered() in pictures }
                else -> null
            }
        }

    private companion object {
        val pictures = setOf("png", "jpg", "jpeg", "gif", "webp", "avif", "heic", "svg", "bmp")
    }
}

/** 一条引用式链接的定义。`place` 从这一块的开头数起。 */
internal data class Definition(val name: String, val target: Target, val place: Span)

/** 看起来是账号块开头的一行：围栏的位置、字符和长度。 */
internal data class Stray(val at: Int, val mark: Char, val length: Int)

/** 全篇写了哪些定义：引用式链接和脚注。名字都过了 [foldName]。 */
internal data class Names(val links: Map<String, Target> = emptyMap(), val notes: Set<String> = emptySet())

/**
 * 顶层的一块，连同后面的空行。位置都从自己的开头数起，前面增减了字也不用动它。
 *
 * 每一块从头解析都是同一个结果，和前面写了什么无关：改一个字只要重算碰到的那一两块。
 * 例外只有三样，都记在这里：没有结尾的 `$$`、引用的名字、混在别处的账号块。
 */
internal class Chunk {
    val nodes = ArrayList<Node>()
    val links = ArrayList<LinkNode>()
    val names = ArrayList<String>()
    val pool = CharList()

    var length = 0

    /** 这里有一个 `$$` 到文末也没有结尾，后面补上了结尾就要重算。 */
    var hasOpenMath = false
    val definitions = ArrayList<Definition>()

    /** 脚注的名字。 */
    val notes = ArrayList<String>()

    /** 查过哪些名字，脚注的前面带 `^`。 */
    val asked = HashSet<String>()

    /** 没写对的账号块从哪里开始。 */
    var strays: List<Stray> = emptyList()
    var front: Front? = null

    private var painted: List<Row>? = null
    val isPainted: Boolean get() = painted != null

    /** 这一块画出来的每一行，用到时才算。`source` 是这一块自己的原文。 */
    fun rows(source: Units): List<Row> = painted ?: LookBuilder(this, source).build().also { painted = it }

    /** 直接的子节点，挨个给出下标。 */
    inline fun forChildren(parent: Int, body: (Int) -> Unit) {
        var at = parent + 1
        while (at < nodes[parent].stop) {
            body(at)
            at = nodes[at].stop
        }
    }

    /** 节点的文字内容，`source` 从这一块的开头数起。 */
    fun words(node: Node, source: Units): Units =
        if (node.isPooled) pool.view(node.from, node.to) else source.part(node.from, node.to - node.from)

    /** 整段只有一个 `$$…$$`。 */
    fun isFormula(at: Int): Boolean =
        nodes[at].kind == Kind.PARAGRAPH && nodes[at].stop == at + 2 && nodes[at + 1].kind == Kind.MATH_SPAN && nodes[at + 1].isOn
}

/** 画出来的一行，还没有算上光标和前后的空行。 */
internal class Row(
    /** 从块的开头数起。 */
    val start: Int,
    /** 不含换行符。 */
    val end: Int,
    /** 引用和列表的记号过去以后，里面的内容从哪里开始。 */
    val inner: Int,
    /** 位置都从行首数起，前面增减了字也还能比。`hidden` 和 `shown` 是空的。 */
    val line: PaintLine,
    val marks: List<Mark>,
) {
    val isBlank: Boolean get() = line.kind == PaintKind.Blank

    /**
     * 一段平时收起来的标记，从行首数起。光标碰到 `from` 到 `to`（含两端，从块的开头数起）才露出来，
     * `from` 比 `to` 大就是一直收着。
     */
    class Mark(val start: Int, val end: Int, val from: Int, val to: Int)
}
