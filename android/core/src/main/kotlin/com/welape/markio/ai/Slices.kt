package com.welape.markio.ai

/** 一长串回答切成几截各自排版。前面的定下来就不再动，边出边排只动最后一截，再长也不会越来越慢。 */
class Slices(text: String = "") {
    /** 定下来的几截，头尾没有空行。 */
    var closed = emptyList<String>()
        private set
    private val open = StringBuilder()

    /** 还在长的那一截。 */
    val tail: String get() = open.trimEnd('\n').toString()
    val all: List<String> get() = closed + listOf(tail).filter { it.isNotBlank() }

    init { add(text) }

    fun add(more: String) {
        open.append(if (open.isEmpty()) more.trimStart('\n') else more)
        if (open.length < MOST || '\n' !in more && open.length - open.lastIndexOf("\n") <= LONG) return
        while (open.length >= MOST) {
            val at = seam() ?: return
            closed = closed + open.substring(0, at).trim('\n')
            open.delete(0, at)
            open.delete(0, open.indexOfFirst { it != ' ' }.coerceAtLeast(0))
        }
    }

    /** 从哪里切开：空行后面、不在代码和公式里、下一行顶着头写的地方。取不小于 [LEAST] 的头一处。一段就特别长的，在句子后面切。 */
    private fun seam(): Int? {
        var fence = ""
        var isBlank = false
        var at = 0
        while (at < open.length) {
            val end = open.indexOf("\n", at).let { if (it < 0) open.length else it }
            val line = open.substring(at, end).trim()
            if (isBlank && fence.isEmpty() && at >= LEAST && line.isNotEmpty() && !open[at].isWhitespace()) return at
            if (fence.isEmpty() && end - at > LONG && line.first().isLetter()) sentence(at, end)?.let { return it }
            val sign = line.takeWhile { it == line.firstOrNull() }
            if (fence.isEmpty()) { if (sign.length >= 3 && sign[0] in "`~" || line.startsWith("$$") && !(line.length > 3 && line.endsWith("$$"))) fence = if (line.startsWith("$$")) "$$" else sign }
            else if (if (fence == "$$") line.endsWith("$$") else line.length == sign.length && sign.startsWith(fence)) fence = ""
            isBlank = line.isEmpty()
            at = end + 1
        }
        return null
    }

    /** 一段里哪句话后面能切：加粗、代码、公式、括号都收了尾，后面接着的是字。 */
    private fun sentence(from: Int, to: Int): Int? {
        var depth = 0
        val inside = HashSet<String>()
        fun flip(sign: String) { if (!inside.remove(sign)) inside += sign }
        var at = from - 1
        while (++at < to - 1) {
            when (open[at]) {
                '*' -> if (open[at + 1] == '*') { flip("**"); at++ } else flip("*")
                '`' -> flip("`")
                '$' -> flip("$")
                in "([（【" -> depth++
                in ")]）】" -> depth--
            }
            if (at - from < LEAST || depth != 0 || inside.isNotEmpty() || at + 1 >= to) continue
            val isEnd = open[at] in "。！？；" || open[at] in ".!?;" && open[at + 1] == ' '
            val next = (at + 1 until to).firstOrNull { open[it] != ' ' } ?: return null
            if (isEnd && open[next].isLetter()) return at + 1
        }
        return null
    }

    private companion object {
        const val MOST = 1_600
        const val LEAST = 700
        const val LONG = 1_200
    }
}
