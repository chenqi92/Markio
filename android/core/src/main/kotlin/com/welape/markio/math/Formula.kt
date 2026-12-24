package com.welape.markio.math

/** 一个 TeX 公式。看不懂的写法整个不认，界面就照原文放着。`tag` 是写在最右边的编号。 */
class Formula private constructor(val root: MathNode, val tag: String?) {
    companion object {
        /** 认不出来就是空的。 */
        fun of(source: String): Formula? {
            if (source.length > MathParser.MOST || source.isBlank()) return null
            val parser = MathParser(source)
            return try {
                val rows = parser.rows("")
                val only = rows.singleOrNull()?.singleOrNull()
                Formula(only ?: MathNode.Grid(rows, listOf(MathSide.END, MathSide.START), isTight = false, isDisplay = true), parser.tag)
            } catch (_: MathParser.Unknown) {
                null
            }
        }
    }
}

/** 两样东西挨着时空多少，由它们各是什么定。 */
enum class MathRole { ORDINARY, LARGE, BINARY, RELATION, OPENING, CLOSING, PUNCTUATION, INNER }

enum class MathStyle { DISPLAY, TEXT, SCRIPT, TINY }

enum class MathSide { START, CENTER, END }

enum class MathVoice { PLAIN, BOLD, ITALIC, SANS, MONO }

/** 公式的语法树。字母已经换成数学字母区里的，照着画就好。 */
sealed interface MathNode {
    data class Row(val nodes: List<MathNode>) : MathNode
    data class Sign(val text: String, val role: MathRole) : MathNode

    /** sin、lim 这些。 */
    data class Name(val text: String, val hasLimits: Boolean) : MathNode
    data class Words(val text: String, val voice: MathVoice) : MathNode

    /** 按字号算。 */
    data class Space(val width: Double) : MathNode
    data class Fraction(val top: MathNode, val bottom: MathNode, val hasLine: Boolean, val style: MathStyle?) : MathNode
    data class Root(val inside: MathNode, val index: MathNode?) : MathNode

    /** `isLimits` 是写在正上正下，行里的公式除外。 */
    data class Scripts(val base: MathNode, val below: MathNode?, val above: MathNode?, val isLimits: Boolean) : MathNode

    /** 跟着里面长高的括号，中间也可以有几根。 */
    data class Fenced(val parts: List<MathNode>, val left: String, val middles: List<String>, val right: String) : MathNode
    data class Sized(val text: String, val height: Double, val role: MathRole) : MathNode
    data class Accent(val base: MathNode, val mark: String, val isWide: Boolean, val isBelow: Boolean) : MathNode
    data class Arrow(val mark: String, val above: MathNode, val below: MathNode?) : MathNode
    data class Grid(val rows: List<List<MathNode>>, val sides: List<MathSide>, val isTight: Boolean, val isDisplay: Boolean) : MathNode
    data class Styled(val style: MathStyle, val inside: MathNode) : MathNode
    data class Roled(val inside: MathNode, val role: MathRole) : MathNode
    data class Phantom(val inside: MathNode) : MathNode
    data class Boxed(val inside: MathNode) : MathNode
    data class Cancelled(val inside: MathNode) : MathNode

    companion object { val EMPTY: MathNode = Row(emptyList()) }
}
