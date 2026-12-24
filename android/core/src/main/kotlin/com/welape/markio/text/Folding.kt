package com.welape.markio.text

/** 能折叠的一段，都是行号。小三角画在 [line] 这一行，它一直露在外面；[first] 到 [last] 收起来，末尾的空行不收，折上以后还隔着一点。 */
data class Folding(val line: Int, val first: Int, val last: Int) {
    companion object {
        /**
         * 一篇里全部能折叠的，按行号排。Markdown 按标题，别的按缩进。
         *
         * 大文件放在后台算，`check` 隔一会儿叫一次，不要了就在里面抛。`lines` 是这一份文字的 [Draft.lines]。
         */
        fun all(text: Units, lines: LineIndex, language: String?, check: () -> Unit = {}): List<Folding> =
            (if (Source(language).isMarkdown) headings(text, lines, check) else indents(text, lines, check)).sortedBy { it.line }

        private class Open(val line: Int, val first: Int, val depth: Int)

        /** 每一行管着下面缩进比它多的。 */
        private fun indents(text: Units, lines: LineIndex, check: () -> Unit): List<Folding> {
            val folds = ArrayList<Folding>()
            val opens = ArrayList<Open>()
            var last = 0
            fun close(depth: Int) {
                while (opens.isNotEmpty() && opens.last().depth >= depth) {
                    val open = opens.removeAt(opens.size - 1)
                    if (last > open.line) folds.add(Folding(open.line, open.first, last))
                }
            }
            for (line in 0 until lines.count) {
                if (line % 4096 == 0) check()
                var at = lines.start(line)
                var width = 0
                while (text[at].isBlank) width += if (text[at++] == '\t') TAB - width % TAB else 1
                // 空行不管在哪一层。
                if (at >= text.count || text[at].isNewline) continue
                close(width)
                opens.add(Open(line, line + 1, width))
                last = line
            }
            close(0)
            return folds
        }

        /** 只认块，不看行内的，和排版视图认出来的标题一样。 */
        private fun headings(text: Units, lines: LineIndex, check: () -> Unit): List<Folding> {
            val folds = ArrayList<Folding>()
            val opens = ArrayList<Open>()
            fun close(next: Int, level: Int) {
                var last = next - 1
                while (last > 0 && lines.range(last).let { text.trim(it.start, it.end).isEmpty }) last--
                while (opens.isNotEmpty() && opens.last().depth >= level) {
                    val open = opens.removeAt(opens.size - 1)
                    if (last >= open.first) folds.add(Folding(open.line, open.first, last))
                }
            }
            val parser = BlockParser(text)
            var at = Front.read(text)?.body ?: 0
            while (at < text.count) {
                check()
                val sketch = parser.parse(at)
                val node = sketch.nodes.firstOrNull()
                if (node != null && node.kind == Kind.HEADING) {
                    val line = lines.line(node.start)
                    close(line, node.detail)
                    opens.add(Open(line, lines.line(maxOf(node.start, node.end - 1)) + 1, node.detail))
                }
                at += sketch.chunk.length
            }
            close(lines.count, 0)
            return folds
        }
    }
}
