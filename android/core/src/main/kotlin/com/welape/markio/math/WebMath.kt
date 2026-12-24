package com.welape.markio.math

import com.welape.markio.text.webSafe
import java.util.Base64

/** 公式写成 MathML，浏览器自己排。 */
object WebMath {
    fun of(formula: Formula, source: String, isDisplay: Boolean): String {
        var body = "<mrow>${write(formula.root, if (isDisplay) MathStyle.DISPLAY else MathStyle.TEXT)}</mrow>"
        formula.tag?.let { body = "<mtable displaystyle=\"true\" class=\"mk-tagged\"><mtr><mtd>$body</mtd><mtd><mtext>(${it.webSafe})</mtext></mtd></mtr></mtable>" }
        return "<math${if (isDisplay) " display=\"block\"" else ""}><semantics>$body<annotation encoding=\"application/x-tex\">${source.trim().webSafe}</annotation></semantics></math>"
    }

    /** 排它用的字体，装在页面里，没装数学字体的机器上看也一样。 */
    fun sheet() = "@font-face{font-family:\"Markio Math\";src:url(data:font/woff2;base64,${Base64.getEncoder().encodeToString(MathFont.web())}) format(\"woff2\")}"

    private fun em(width: Double) = "${Math.round(width * 1000) / 1000.0}em"

    /** 正好一个元素，能当底数、分子。 */
    private fun one(node: MathNode, now: MathStyle) = "<mrow>${write(node, now)}</mrow>"

    private fun write(node: MathNode, now: MathStyle): String {
        // 分子分母、根号里面，不比外面大。
        val inner = if (now == MathStyle.DISPLAY) MathStyle.TEXT else now
        return when (node) {
            is MathNode.Row -> spread(node.nodes, now)
            is MathNode.Sign -> sign(node.text, node.role, now)
            is MathNode.Name -> "<mi mathvariant=\"normal\">${node.text.webSafe}</mi>"
            is MathNode.Words -> {
                val voice = when (node.voice) { MathVoice.PLAIN -> ""; MathVoice.BOLD -> " class=\"mk-b\""; MathVoice.ITALIC -> " class=\"mk-i\""; MathVoice.SANS -> " class=\"mk-sf\""; MathVoice.MONO -> " class=\"mk-tt\"" }
                // 两头的空格浏览器会吃掉，换成不会断的。
                "<mtext$voice>${node.text.webSafe.replace(' ', '\u00A0')}</mtext>"
            }
            is MathNode.Space -> "<mspace width=\"${em(node.width)}\"/>"
            is MathNode.Fraction -> {
                val body = "<mfrac${if (node.hasLine) "" else " linethickness=\"0\""}>${one(node.top, inner)}${one(node.bottom, inner)}</mfrac>"
                node.style?.let { styled(it, body) } ?: body
            }
            is MathNode.Root -> node.index?.let { "<mroot>${one(node.inside, inner)}${one(it, MathStyle.TINY)}</mroot>" } ?: "<msqrt>${write(node.inside, inner)}</msqrt>"
            is MathNode.Scripts -> scripts(node, node.isLimits && now == MathStyle.DISPLAY, now)
            is MathNode.Fenced -> {
                val inside = node.parts.withIndex().joinToString("") { (at, part) -> (if (at > 0) fence(node.middles[at - 1], "infix") else "") + write(part, now) }
                "<mrow>${fence(node.left, "prefix")}$inside${fence(node.right, "postfix")}</mrow>"
            }
            is MathNode.Sized -> {
                val form = when (node.role) { MathRole.OPENING -> "prefix"; MathRole.CLOSING -> "postfix"; else -> "infix" }
                "<mo form=\"$form\" stretchy=\"true\" symmetric=\"true\" lspace=\"0\" rspace=\"0\" minsize=\"${em(node.height)}\" maxsize=\"${em(node.height)}\">${node.text.webSafe}</mo>"
            }
            is MathNode.Accent -> {
                val mark = "<mo stretchy=\"${node.isWide}\">${node.mark.webSafe}</mo>"
                if (node.isBelow) "<munder accentunder=\"true\">${one(node.base, now)}$mark</munder>" else "<mover accent=\"true\">${one(node.base, now)}$mark</mover>"
            }
            is MathNode.Arrow -> {
                fun pad(node: MathNode) = "<mpadded width=\"+1em\" lspace=\".5em\">${one(node, MathStyle.SCRIPT)}</mpadded>"
                val arrow = "<mo stretchy=\"true\" minsize=\"1.6em\">${node.mark.webSafe}</mo>"
                node.below?.let { "<munderover>$arrow${pad(it)}${pad(node.above)}</munderover>" } ?: "<mover>$arrow${pad(node.above)}</mover>"
            }
            is MathNode.Grid -> grid(node)
            is MathNode.Styled -> styled(node.style, write(node.inside, node.style))
            is MathNode.Roled -> one(node.inside, now)
            is MathNode.Phantom -> "<mphantom>${write(node.inside, now)}</mphantom>"
            is MathNode.Boxed -> "<mrow class=\"mk-boxed\">${write(node.inside, now)}</mrow>"
            is MathNode.Cancelled -> "<mrow class=\"mk-cancel\">${write(node.inside, now)}</mrow>"
        }
    }

    /** 算式里的运算、关系浏览器自己会空开，函数名两边要自己空。 */
    private fun spread(nodes: List<MathNode>, now: MathStyle) = buildString {
        var last: MathNode? = null
        for (node in nodes) {
            val before = last
            if (before != null && (isName(before) && isWordy(node) || isName(node) && (isWordy(before) || (before as? MathNode.Sign)?.role == MathRole.CLOSING))) append("<mspace width=\"0.167em\"/>")
            // 打头的、跟在别的运算后面的减号是负号，挨着后面的字。
            append(if (node is MathNode.Sign && node.role == MathRole.BINARY && (before == null || wantsMore(before))) sign(node.text, MathRole.ORDINARY, now) else write(node, now))
            last = node
        }
    }

    private fun isName(node: MathNode): Boolean = node is MathNode.Name || node is MathNode.Scripts && isName(node.base)

    /** 后面还等着东西，这时候来的减号不是在相减。 */
    private fun wantsMore(node: MathNode) = node is MathNode.Arrow || node is MathNode.Sign && when (node.role) {
        MathRole.BINARY, MathRole.RELATION, MathRole.OPENING, MathRole.PUNCTUATION, MathRole.LARGE -> true
        else -> false
    }

    /** 字母、数字、分式这些实在的东西。 */
    private fun isWordy(node: MathNode): Boolean = when (node) {
        is MathNode.Sign -> node.role == MathRole.ORDINARY
        is MathNode.Space, is MathNode.Row -> false
        is MathNode.Scripts -> isWordy(node.base) || isName(node.base)
        else -> true
    }

    private fun sign(text: String, role: MathRole, now: MathStyle): String {
        val safe = text.webSafe
        return when (role) {
            // 负号、撇号这些当普通的字，不让浏览器照运算空开。
            MathRole.ORDINARY, MathRole.INNER -> if (text.all { it.isDigit() || it == '.' }) "<mn>$safe</mn>" else "<mi mathvariant=\"normal\">$safe</mi>"
            MathRole.OPENING -> "<mo form=\"prefix\" stretchy=\"false\">$safe</mo>"
            MathRole.CLOSING -> "<mo form=\"postfix\" stretchy=\"false\">$safe</mo>"
            MathRole.BINARY, MathRole.RELATION -> "<mo form=\"infix\" stretchy=\"false\"${if (now >= MathStyle.SCRIPT) " lspace=\"0\" rspace=\"0\"" else ""}>$safe</mo>"
            MathRole.PUNCTUATION -> "<mo separator=\"true\">$safe</mo>"
            MathRole.LARGE -> "<mo movablelimits=\"false\">$safe</mo>"
        }
    }

    private fun fence(text: String, form: String) = if (text.isEmpty()) "" else "<mo form=\"$form\" fence=\"true\" stretchy=\"true\" symmetric=\"true\">${text.webSafe}</mo>"
    private fun styled(style: MathStyle, body: String) = "<mstyle displaystyle=\"${style == MathStyle.DISPLAY}\" scriptlevel=\"${maxOf(0, style.ordinal - 1)}\">$body</mstyle>"

    private fun scripts(node: MathNode.Scripts, isOver: Boolean, now: MathStyle): String {
        val below = node.below?.let { one(it, MathStyle.SCRIPT) }
        val above = node.above?.let { one(it, MathStyle.SCRIPT) }
        val name = when {
            below != null && above != null -> if (isOver) "munderover" else "msubsup"
            below != null -> if (isOver) "munder" else "msub"
            else -> if (isOver) "mover" else "msup"
        }
        return "<$name>${one(node.base, now)}${below.orEmpty()}${above.orEmpty()}</$name>"
    }

    private fun grid(node: MathNode.Grid) = buildString {
        val name = if (node.isDisplay && node.sides.size == 2 && node.sides[0] == MathSide.END) " class=\"mk-aligned\"" else if (node.isTight) " class=\"mk-tight\"" else ""
        append("<mtable${if (node.isDisplay) " displaystyle=\"true\"" else ""}$name>")
        for (cells in node.rows) {
            append("<mtr>")
            for ((at, cell) in cells.withIndex()) {
                val body = write(cell, if (node.isDisplay) MathStyle.DISPLAY else MathStyle.TEXT)
                append(when (node.sides[at % node.sides.size]) {
                    // 等号写在一列的开头时，前面补一个空的，浏览器才照中间的样子空开。
                    MathSide.START -> "<mtd class=\"mk-l\">${if (at > 0 && body.startsWith("<mo")) "<mrow></mrow>" else ""}$body</mtd>"
                    MathSide.END -> "<mtd class=\"mk-r\">$body</mtd>"
                    MathSide.CENTER -> "<mtd>$body</mtd>"
                })
            }
            append("</mtr>")
        }
        append("</mtable>")
    }
}
