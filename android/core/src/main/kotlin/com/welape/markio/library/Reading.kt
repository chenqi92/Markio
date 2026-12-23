package com.welape.markio.library

import com.welape.markio.text.Block
import com.welape.markio.text.Graphemes
import com.welape.markio.text.Span
import com.welape.markio.text.TextCodec
import com.welape.markio.text.analyze
import com.welape.markio.text.isWhite
import com.welape.markio.text.words

/** 一篇读出来以后，目录和索引要用的东西。账号块不在里面。 */
internal class Reading(data: ByteArray) {
    class Mention(val target: String, val label: String?, val range: Span)
    class Task(val text: String, val mark: Int)

    val hash = Digest.version(data)
    var title: String? = null
        private set
    var excerpt = ""
        private set
    var words = 0
        private set
    var aliases: List<String> = emptyList()
        private set
    var blocks: List<Block> = emptyList()
        private set
    var links: List<Mention> = emptyList()
        private set
    var tags: List<String> = emptyList()
        private set
    var todos: List<Task> = emptyList()
        private set

    init {
        // 不是文字的、太大的，只记下是哪一版。
        if (data.size <= MOST_BYTES) decoded(data)?.let { take(it.text) }
    }

    private fun take(text: String) {
        val about = analyze(text)
        title = about.title?.takeIf { title -> !title.all { isWhite(it.code) } }
        words = count(text)
        aliases = about.front?.aliases.orEmpty()
        blocks = about.blocks.filter { it.kind != Block.Kind.CREDENTIAL && it.text.isNotEmpty() }
        links = about.links.filter { !it.isExternal && it.target.isNotEmpty() }.map { Mention(it.target, it.label, it.range) }
        tags = about.tags.map { it.name }
        todos = about.tasks.filter { !it.isDone }.map { Task(it.text, it.mark.start) }
        excerpt = opening()
    }

    /** 正文的开头。标题在列表上已经有了，代码和表格当摘要看不懂。 */
    private fun opening(): String {
        val out = StringBuilder()
        var count = 0
        for (block in blocks) {
            if (block.kind !in shown) continue
            val text = block.text.words().joinToString(" ")
            if (text.isEmpty()) continue
            if (count > 0) {
                out.append(' ')
                count++
            }
            var at = 0
            while (at < text.length && count < LONGEST) {
                val end = Graphemes.next(text, at)
                out.append(text, at, end)
                at = end
                count++
            }
            if (count >= LONGEST) break
        }
        return out.toString()
    }

    companion object {
        /** 再大的只有名字，不进搜索。 */
        const val MOST_BYTES = 8 shl 20
        private const val LONGEST = 160
        private val shown = setOf(Block.Kind.PARAGRAPH, Block.Kind.LIST_ITEM, Block.Kind.QUOTE, Block.Kind.CALLOUT)

        private fun count(text: String): Int {
            var count = 0
            var at = 0
            while (at < text.length) {
                if (!isWhite(text[at].code)) count++
                at = Graphemes.next(text, at)
            }
            return count
        }
    }
}

/** 不是文字、认不出编码的是空的。 */
internal fun decoded(data: ByteArray) = try {
    TextCodec.decode(data)
} catch (_: TextCodec.Failure) {
    null
}
