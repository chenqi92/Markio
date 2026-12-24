package com.welape.markio.math

import com.welape.markio.math.MathNode.Fenced
import com.welape.markio.math.MathNode.Fraction
import com.welape.markio.math.MathNode.Grid
import com.welape.markio.math.MathNode.Name
import com.welape.markio.math.MathNode.Roled
import com.welape.markio.math.MathNode.Row
import com.welape.markio.math.MathNode.Scripts
import com.welape.markio.math.MathNode.Sign
import com.welape.markio.math.MathNode.Space
import com.welape.markio.math.MathNode.Styled

/** 把 TeX 读成语法树。看不懂就抛 [Unknown]，由 [Formula.of] 接住。 */
internal class MathParser(words: String, private var depth: Int = 0) {
    /** 边打字边试，半个公式多半读不通，不留调用栈才快。 */
    class Unknown : Exception(null, null, false, false)

    private val source: IntArray = words.codePoints().toArray()
    private var at = 0
    private var font = ""
    var tag: String? = null; private set

    // region 一个一个记号

    private fun isLetter(it: Int) = it in 'a'.code..'z'.code || it in 'A'.code..'Z'.code
    private fun isNumber(it: Int) = it in '0'.code..'9'.code
    private fun has(place: Int, sign: Char) = place < source.size && source[place] == sign.code

    private fun skip() {
        while (at < source.size) {
            if (Character.isWhitespace(source[at]) || source[at] == 0xA0) at++
            else if (has(at, '%')) while (at < source.size && !has(at, '\n')) at++
            else return
        }
    }

    /** 下一个记号到哪里为止，命令带着开头的反斜杠。 */
    private fun end(): Int {
        skip()
        if (at >= source.size) return at
        if (!has(at, '\\') || at + 1 >= source.size) return at + 1
        var end = at + 1
        while (end < source.size && isLetter(source[end])) end++
        return maxOf(end, at + 2)
    }

    private fun text(from: Int, to: Int) = String(source, from, to - from)
    private fun token(): String { val end = end(); return text(at, end) }
    private fun next(): String { val end = end(); return text(at, end).also { at = end } }

    private fun take(token: String): Boolean {
        val end = end()
        if (token.isEmpty() || text(at, end) != token) return false
        at = end
        return true
    }

    /** 花括号里照原样的字。 */
    private fun raw(): String {
        if (!take("{")) throw Unknown()
        val from = at
        var open = 1
        while (at < source.size) {
            if (has(at, '\\')) at++ else if (has(at, '{')) open++ else if (has(at, '}') && --open == 0) return text(from, at).also { at++ }
            at++
        }
        throw Unknown()
    }

    // endregion

    // region 一串

    /** 方括号里的一段。 */
    private fun optional(): MathNode? {
        if (!take("[")) return null
        val inside = list("]")
        return if (take("]")) one(inside) else throw Unknown()
    }

    /** 往里一层。太深的不认，不能把栈用完。 */
    private fun enter() { if (++depth > DEEPEST) throw Unknown() }

    /** 命令后面的一样东西：花括号里的一组，或者一个记号。 */
    private fun argument(): MathNode {
        if (token().isEmpty()) throw Unknown()
        // `\hat \hat \hat…` 不写花括号也是一层套一层。
        enter()
        val node: MathNode
        if (take("{")) {
            val own = font
            node = one(list("}"))
            font = own
            if (!take("}")) throw Unknown()
        } else {
            node = atom() ?: MathNode.EMPTY
        }
        depth--
        return node
    }

    private fun one(nodes: List<MathNode>) = nodes.singleOrNull() ?: if (nodes.isEmpty()) MathNode.EMPTY else Row(nodes)

    /** 读到结束，`&` 分列，`\\` 分行。 */
    fun rows(end: String): List<List<MathNode>> {
        val rows = arrayListOf(ArrayList<MathNode>())
        while (true) {
            rows.last() += one(list(end))
            if (take("&")) continue
            if (take("\\\\") || take("\\cr") || take("\\newline")) {
                optional()
                rows += ArrayList<MathNode>()
                continue
            }
            if (token() != end) throw Unknown()
            if (rows.size > 1 && (rows.last().singleOrNull() as? Row)?.nodes?.isEmpty() == true) rows.removeAt(rows.size - 1)
            return rows
        }
    }

    private fun list(end: String): List<MathNode> {
        enter()
        var nodes = ArrayList<MathNode>()
        while (true) {
            val next = token()
            if (next == end || next in STOPS) break
            if (next.isEmpty() || next == "}") throw Unknown()
            // a \over b 这种把前后分开的。
            if (next == "\\over" || next == "\\choose" || next == "\\atop") {
                next()
                val body = Fraction(one(nodes), one(list(end)), hasLine = next == "\\over", style = null)
                nodes = arrayListOf(if (next == "\\choose") Fenced(listOf(body), "(", emptyList(), ")") else body)
                break
            }
            scripted()?.let(nodes::add)
        }
        depth--
        return nodes
    }

    /** 一样东西连着它的上下标。 */
    private fun scripted(): MathNode? {
        val first = token()
        val own = if (first == "^" || first == "_" || first == "'") null else atom() ?: return null
        var isLimits = own != null && wantsLimits(own)
        while (true) if (take("\\limits")) isLimits = true else if (take("\\nolimits")) isLimits = false else break
        var below: MathNode? = null
        var above: MathNode? = null
        var hasPrime = false
        while (true) {
            if (take("_")) {
                if (below != null) throw Unknown()
                below = argument()
            } else if (take("^")) {
                if (above != null && !hasPrime) throw Unknown()
                val node = argument()
                above = above?.let { Row(listOf(it, node)) } ?: node
                hasPrime = false
            } else if (token() == "'") {
                if (above != null) throw Unknown()
                var primes = ""
                while (take("'")) primes += "′"
                above = Sign(primes, MathRole.ORDINARY)
                hasPrime = true
            } else {
                return if (below == null && above == null) own else Scripts(own ?: MathNode.EMPTY, below, above, isLimits)
            }
        }
    }

    private fun wantsLimits(node: MathNode) = when (node) {
        is Sign -> node.role == MathRole.LARGE && node.text !in "∫∬∭∮∯∰"
        is Name -> node.hasLimits
        is MathNode.Accent -> node.mark == "⏞" || node.mark == "⏟"
        is Roled -> node.role == MathRole.LARGE
        else -> false
    }

    // endregion

    // region 一样东西

    private fun letter(it: String, isUpright: Boolean = false) =
        Sign(if (font == "rm" || isUpright && font.isEmpty()) it else MathSigns.dress(it, font.ifEmpty { "it" }), MathRole.ORDINARY)

    /** 空的是换字体这种自己不占地方的。 */
    private fun atom(): MathNode? {
        val token = next()
        if (token == "{") { at--; return argument() }
        if (!token.startsWith('\\')) return plain(token)
        return if (token.length > 1) command(token.substring(1)) else throw Unknown()
    }

    /** 字母、数字、标点、汉字。 */
    private fun plain(it: String): MathNode {
        if (it.isEmpty()) throw Unknown()
        val first = it.codePointAt(0)
        if (isNumber(first) || it == "." && at < source.size && isNumber(source[at])) {
            val from = at - 1
            while (at < source.size && (isNumber(source[at]) || has(at, '.') && at + 1 < source.size && isNumber(source[at + 1]))) at++
            val digits = text(from, at)
            val own = if (font == "it" || font == "rm") "" else font
            return Sign(if (own.isEmpty()) digits else digits.map { digit -> MathSigns.dress("$digit", own) }.joinToString(""), MathRole.ORDINARY)
        }
        if (isLetter(first)) {
            // \mathrm{abc} 是一个词，不是三个字母。
            if (font != "rm") return letter(it)
            val from = at - 1
            while (at < source.size && isLetter(source[at])) at++
            return Sign(text(from, at), MathRole.ORDINARY)
        }
        when (it) {
            "(", "[" -> return Sign(it, MathRole.OPENING)
            ")", "]", "!", "?" -> return Sign(it, MathRole.CLOSING)
            "|", "/", "." -> return Sign(it, MathRole.ORDINARY)
            "-" -> return Sign("−", MathRole.BINARY)
            "*" -> return Sign("∗", MathRole.BINARY)
            "+" -> return Sign(it, MathRole.BINARY)
            "=", "<", ">", ":" -> return Sign(it, MathRole.RELATION)
            ",", ";" -> return Sign(it, MathRole.PUNCTUATION)
            "~" -> return Space(0.25)
            "$", "#", "\\", "^", "_", "&", "}" -> throw Unknown()
        }
        if (first in 'Α'.code..'Ω'.code) return letter(it, isUpright = true)
        if (first in 'α'.code..'ω'.code) return letter(it)
        val kind = Character.getType(first)
        if (kind == Character.MATH_SYMBOL.toInt()) return Sign(it, if (it in MathSigns.joined) MathRole.BINARY else if (it in MathSigns.related) MathRole.RELATION else MathRole.ORDINARY)
        if (first < 0x2600 && kind == Character.OTHER_SYMBOL.toInt()) return Sign(it, MathRole.ORDINARY)
        // 汉字和别的文字连着写在一起。
        val start = at - 1
        while (at < source.size && source[at] > 127 && Character.getType(source[at]) != Character.MATH_SYMBOL.toInt() && source[at] !in 'Α'.code..'ω'.code) at++
        return MathNode.Words(text(start, at), MathVoice.PLAIN)
    }

    private fun command(name: String): MathNode? {
        symbol(name)?.let { return it }
        MathSigns.styled[name]?.let { return dressed(name, it) }
        MathSigns.accents[name]?.let { return MathNode.Accent(argument(), it, isWide = false, isBelow = false) }
        MathSigns.wides[name]?.let { return MathNode.Accent(argument(), it, isWide = true, isBelow = false) }
        MathSigns.unders[name]?.let { return MathNode.Accent(argument(), it, isWide = true, isBelow = true) }
        MathSigns.arrows[name]?.let { mark -> val below = optional(); return MathNode.Arrow(mark, argument(), below) }
        return reach(name) ?: alone(name)
    }

    /** 一个命令就是一个字，或者一段空。 */
    private fun symbol(name: String): MathNode? {
        MathSigns.letters[name]?.let { return letter(it) }
        MathSigns.signs[name]?.let { return if (it == "…" || it == "⋯" || it == "⋱") Sign(it, MathRole.INNER) else letter(it, isUpright = true) }
        MathSigns.joins[name]?.let { return Sign(it, MathRole.BINARY) }
        MathSigns.relations[name]?.let { return Sign(it, MathRole.RELATION) }
        MathSigns.larges[name]?.let { return Sign(it, MathRole.LARGE) }
        MathSigns.functions[name]?.let { return Name(MathSigns.spaced[name] ?: name, it) }
        MathSigns.opens[name]?.let { return Sign(it, MathRole.OPENING) }
        MathSigns.closes[name]?.let { return Sign(it, MathRole.CLOSING) }
        return MathSigns.spaces[name]?.let(::Space)
    }

    private fun dressed(name: String, own: String): MathNode? {
        val was = font
        font = own
        // \bf 这种管到这一组结束，\mathbf 只管后面一样。
        if (!name.startsWith("math") && name != "boldsymbol" && name != "bm" && name != "symbf" && name != "pmb") return null
        return argument().also { font = was }
    }

    private fun delimiter(): String {
        val token = next()
        val name = token.removePrefix("\\")
        if (token == ".") return ""
        if (token == "\\|") return "‖"
        return MathSigns.opens[name] ?: MathSigns.closes[name] ?: MathSigns.fences[name] ?: throw Unknown()
    }

    /** 里面还要再读一层的命令。空的是不认得。 */
    private fun reach(name: String): MathNode? = when (name) {
        "frac", "binom" -> divided(name == "frac", null)
        "dfrac", "cfrac", "dbinom" -> divided(name != "dbinom", MathStyle.DISPLAY)
        "tfrac", "tbinom" -> divided(name == "tfrac", MathStyle.TEXT)
        "sqrt" -> { val index = optional(); MathNode.Root(argument(), index) }
        "left" -> fence()
        "begin" -> surroundings()
        "substack" -> stack()
        "overset", "stackrel", "underset" -> noted(name)
        // 管到这一组结束。
        "displaystyle" -> Styled(MathStyle.DISPLAY, rest())
        "textstyle" -> Styled(MathStyle.TEXT, rest())
        "scriptstyle" -> Styled(MathStyle.SCRIPT, rest())
        "scriptscriptstyle" -> Styled(MathStyle.TINY, rest())
        "textcolor" -> { raw(); argument() }
        "pmod" -> Row(listOf(Space(0.6), Sign("(", MathRole.OPENING), Name("mod", false), Space(0.33), argument(), Sign(")", MathRole.CLOSING)))
        "pod" -> Row(listOf(Space(0.6), Sign("(", MathRole.OPENING), argument(), Sign(")", MathRole.CLOSING)))
        "phantom", "hphantom", "vphantom" -> MathNode.Phantom(argument())
        "boxed", "fbox" -> MathNode.Boxed(argument())
        "cancel", "bcancel", "xcancel" -> MathNode.Cancelled(argument())
        "mathop" -> Roled(argument(), MathRole.LARGE)
        "mathbin" -> Roled(argument(), MathRole.BINARY)
        "mathrel" -> Roled(argument(), MathRole.RELATION)
        "mathopen" -> Roled(argument(), MathRole.OPENING)
        "mathclose" -> Roled(argument(), MathRole.CLOSING)
        "mathpunct" -> Roled(argument(), MathRole.PUNCTUATION)
        "mathord", "mathinner", "smash", "ensuremath" -> Roled(argument(), MathRole.ORDINARY)
        else -> null
    }

    private fun divided(hasLine: Boolean, style: MathStyle?): MathNode {
        val top = argument()
        val body = Fraction(top, argument(), hasLine, style)
        return if (hasLine) body else Fenced(listOf(body), "(", emptyList(), ")")
    }

    private fun noted(name: String): MathNode {
        val note = argument()
        val own = argument()
        val body = Scripts(own, if (name == "underset") note else null, if (name == "underset") null else note, isLimits = true)
        return if (name == "stackrel") Roled(body, MathRole.RELATION) else body
    }

    private fun stack(): MathNode {
        if (!take("{")) throw Unknown()
        val rows = rows("}")
        return if (take("}")) Grid(rows, listOf(MathSide.CENTER), isTight = true, isDisplay = false) else throw Unknown()
    }

    /** 里面不会再套着别的。空的是不占地方的。 */
    private fun alone(name: String): MathNode? {
        for ((end, role) in SIZED) if (name.endsWith(end)) MathSigns.sizes[name.dropLast(end.length)]?.let { return MathNode.Sized(delimiter(), it, role) }
        return when (name) {
            "text", "textrm", "mbox", "hbox", "textnormal" -> said(raw(), MathVoice.PLAIN)
            "textbf" -> said(raw(), MathVoice.BOLD)
            "textit" -> said(raw(), MathVoice.ITALIC)
            "textsf" -> said(raw(), MathVoice.SANS)
            "texttt" -> said(raw(), MathVoice.MONO)
            "operatorname", "operatornamewithlimits" -> {
                val isOver = take("*") || name != "operatorname"
                val words = raw().replace("\\,", " ").replace("\\ ", " ").replace("\\-", "-").replace("{", "").replace("}", "")
                if ('\\' in words) throw Unknown() else Name(words, isOver)
            }
            "|", "Vert" -> Sign("‖", MathRole.ORDINARY)
            "vert" -> Sign("|", MathRole.ORDINARY)
            "backslash" -> Sign("\\", MathRole.ORDINARY)
            "%", "$", "#", "&", "_" -> Sign(name, MathRole.ORDINARY)
            "not" -> {
                val token = next()
                val plain = (if (token.startsWith('\\')) MathSigns.relations[token.substring(1)] else token.takeIf { it == "=" || it == "<" || it == ">" }) ?: throw Unknown()
                Sign(MathSigns.crossed[plain] ?: (plain + '\u0338'), MathRole.RELATION)
            }
            "bmod", "mod" -> Roled(Name("mod", false), MathRole.BINARY)
            "tag" -> {
                take("*")
                val words = raw()
                if ('\\' in words) throw Unknown()
                tag = words
                null
            }
            "color", "label", "hspace", "vspace", "mspace", "hskip", "kern", "mkern" -> { raw(); null }
            "nonumber", "notag", "allowbreak", "nobreak", "hline", "/", "-", "relax", "bigskip" -> null
            else -> throw Unknown()
        }
    }

    /** 读完这一组剩下的。 */
    private fun rest(): MathNode {
        enter()
        val nodes = ArrayList<MathNode>()
        while (true) {
            val next = token()
            if (next.isEmpty() || next == "}" || next == "]" || next in STOPS) break
            scripted()?.let(nodes::add)
        }
        depth--
        return one(nodes)
    }

    /** 公式里的一段话，里面还能再写 `$…$`。 */
    private fun said(text: String, voice: MathVoice): MathNode {
        val nodes = ArrayList<MathNode>()
        text.split('$').forEachIndexed { index, part ->
            if (part.isEmpty()) return@forEachIndexed
            // 里面写得不对，就当平常的字。
            val inner = if (index % 2 == 1) try { one(MathParser(part, depth + 1).list("")) } catch (_: Unknown) { null } else null
            nodes += inner ?: MathNode.Words(UNSAID.fold(part) { words, (from, to) -> words.replace(from, to) }, voice)
        }
        return one(nodes)
    }

    private fun fence(): MathNode {
        val left = delimiter()
        val own = font
        val parts = ArrayList<MathNode>()
        val middles = ArrayList<String>()
        while (true) {
            parts += one(list("\\right"))
            if (take("\\middle")) { middles += delimiter(); continue }
            if (!take("\\right")) throw Unknown()
            font = own
            return Fenced(parts, left, middles, delimiter())
        }
    }

    /** `\begin{…}` 到 `\end{…}`。 */
    private fun surroundings(): MathNode {
        val name = raw()
        val plain = name.removeSuffix("*")
        val sides = if (plain == "array") raw().mapNotNull { when (it) { 'l' -> MathSide.START; 'c' -> MathSide.CENTER; 'r' -> MathSide.END; else -> null } } else emptyList()
        if (plain == "alignat" || plain == "alignedat") raw()
        val own = font
        enter()
        val rows = rows("\\end")
        depth--
        font = own
        if (!take("\\end") || raw() != name) throw Unknown()
        fun made(each: List<MathSide>, isTight: Boolean = false, isDisplay: Boolean = false) = Grid(rows, each.ifEmpty { listOf(MathSide.CENTER) }, isTight, isDisplay)
        fun wrap(left: String, right: String, side: MathSide? = null) = Fenced(listOf(made(listOfNotNull(side))), left, emptyList(), right)
        return when (plain) {
            "matrix", "array" -> made(sides)
            "smallmatrix" -> made(emptyList(), isTight = true)
            "pmatrix" -> wrap("(", ")")
            "bmatrix" -> wrap("[", "]")
            "Bmatrix" -> wrap("{", "}")
            "vmatrix" -> wrap("|", "|")
            "Vmatrix" -> wrap("‖", "‖")
            "cases", "dcases" -> wrap("{", "", MathSide.START)
            "rcases" -> wrap("", "}", MathSide.START)
            "align", "aligned", "split", "alignat", "alignedat", "eqnarray", "flalign" -> made(listOf(MathSide.END, MathSide.START), isDisplay = true)
            "gather", "gathered", "equation", "multline" -> made(emptyList(), isDisplay = true)
            else -> throw Unknown()
        }
    }

    // endregion

    companion object {
        const val MOST = 20_000

        /** 一层套一层最多这么深，再深栈就不够了。 */
        const val DEEPEST = 48
        private val STOPS = setOf("&", "\\\\", "\\cr", "\\newline", "\\end", "\\right", "\\middle")
        private val SIZED = listOf("l" to MathRole.OPENING, "r" to MathRole.CLOSING, "m" to MathRole.RELATION, "" to MathRole.ORDINARY)
        private val UNSAID = listOf("\\ " to " ", "\\," to " ", "\\{" to "{", "\\}" to "}", "\\%" to "%", "\\_" to "_", "\\&" to "&", "\\#" to "#", "~" to " ")
    }
}
