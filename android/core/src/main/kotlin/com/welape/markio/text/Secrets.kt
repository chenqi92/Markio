package com.welape.markio.text

/** 账号块只给自己看，要给出去的那一份里没有。 */
object Secrets {
    /** 去掉账号块。没有的原样还回来。 */
    fun strip(text: String): String = cuts(analyze(text), text).let { if (it.isEmpty()) text else Edits.put(it.sortedByDescending { edit -> edit.range.start }, text) }

    internal fun cuts(analysis: Analysis, text: String) = analysis.blocks.filter { it.kind == Block.Kind.CREDENTIAL }.map { TextEdit(withBlanks(it.range, text), "") }

    /** 去掉一块，连同后面空着的几行，不留一大片空白。 */
    private fun withBlanks(range: Span, text: String): Span {
        var end = range.end
        var at = range.end
        while (at < text.length && text[at].isSpace) if (text[at++].isNewline) end = at
        return Span(range.start, if (at == text.length) at else end)
    }
}
