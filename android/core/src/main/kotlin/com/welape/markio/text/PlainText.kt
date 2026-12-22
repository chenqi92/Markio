package com.welape.markio.text

/** 一块里去掉标记以后的纯文字，给搜索、标题、任务列表用。`text` 是这一块的原文，从它的开头数起。 */
internal class PlainText(private val chunk: Chunk, private val text: Units) {
    private val out = CharList()

    /** 后面接的字和前面的隔着原文里折的一行。 */
    private var isBroken = false

    /** 节点 `at` 里的文字，不含脚注编号和 HTML 标签。算锚点时图片的说明也不算：GitHub 只看显示出来的字。 */
    fun string(at: Int, isAnchor: Boolean = false): String {
        out.clear()
        isBroken = false
        var next = at
        val stop = chunk.nodes[at].stop
        while (next < stop) {
            val node = chunk.nodes[next++]
            when (node.kind) {
                Kind.TEXT, Kind.ESCAPE, Kind.CODE_SPAN, Kind.MATH_SPAN, Kind.MATH, Kind.CODE, Kind.INDENTED, Kind.DIAGRAM ->
                    push(chunk.words(node, text))
                Kind.SOFT_BREAK -> isBroken = true
                Kind.HARD_BREAK -> separate(' ')
                Kind.HTML_SPAN -> if (text.has("<br", node.start)) separate(' ')
                Kind.ROW -> separate('\n')
                Kind.CELL -> separate('\t')
                Kind.LINK -> {
                    val link = chunk.links[node.from]
                    val isPicture = link.kind == Link.Kind.IMAGE || link.kind == Link.Kind.EMBED
                    val isWiki = link.kind == Link.Kind.WIKI || link.kind == Link.Kind.EMBED
                    if (isWiki && !(isAnchor && isPicture)) push(Units(link.shown))
                    if (isWiki || isAnchor && isPicture) next = node.stop
                }
                else -> {}
            }
        }
        return out.string()
    }

    private fun push(words: Units) {
        if (words.count == 0) return
        // 原文里为了好编辑折的行，中文之间接回去不能留空格，否则一个词被拆成两半，搜不到也读不顺。
        if (isBroken && !out.isEmpty) {
            val last = out.view().codeBefore(out.count)
            if (!(joinsWithoutSpace(last) && joinsWithoutSpace(words.codeAt(0)))) out.add(' ')
        }
        isBroken = false
        out.add(words, 0, words.count)
    }

    private fun separate(mark: Char) {
        isBroken = false
        // 第一行、每行第一格前面不用隔开。
        if (!out.isEmpty && !(mark == '\t' && out.last == '\n')) out.add(mark)
    }
}
