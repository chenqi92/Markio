package com.welape.markio.library

import com.welape.markio.ai.Cleaned
import com.welape.markio.text.Block
import com.welape.markio.text.FrontMatter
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
    var order: Int? = null
        private set
    var isPinned: Boolean = false
        private set
    var color: DocColor? = null
        private set
    var props: Map<String, FrontMatter.Value> = emptyMap()
        private set
    var blocks: List<Block> = emptyList()
        private set

    /** 里面有不能发的那几块，照整篇洗过的样子。只看这一块认不出来：前面的“密码”、表头都在别的块里。 */
    var clean: Map<Int, String> = emptyMap()
        private set
    /** 正文未剥离行内记号时，`block.text` 在 `raw[block.range]` 里的起始偏移，供搜索零读盘精准定位。 */
    var leads: Map<Int, Int> = emptyMap()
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
        about.front?.let { front ->
            val dict = LinkedHashMap<String, FrontMatter.Value>()
            for (field in front.fields) {
                if (field.key !in dict) dict[field.key] = field.value
            }
            props = dict
            order = extractInt(dict["order"])
            isPinned = extractBool(dict["pinned"])
            color = when (val c = dict["color"]) {
                is FrontMatter.Value.Text -> DocColor.fromTag(c.value)
                is FrontMatter.Value.Raw -> DocColor.fromTag(c.value)
                else -> null
            }
        }
        blocks = about.blocks.filter { it.kind != Block.Kind.CREDENTIAL && it.text.isNotEmpty() }
        val leadMap = HashMap<Int, Int>(blocks.size)
        blocks.forEachIndexed { idx, block ->
            verbatimLead(text, block)?.let { leadMap[idx] = it }
        }
        leads = leadMap
        val whole = Cleaned.Whole(text)
        clean = blocks.withIndex().filter { whole.hides(it.value.range) }.associate { it.index to whole.cut(it.value.range).text }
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
        private const val STOPS = "。！？!?；;"

        private fun verbatimLead(raw: String, block: Block): Int? {
            if (block.id != null) return null
            val start = block.range.start
            val end = block.range.end
            if (start < 0 || end > raw.length || end < start) return null
            val lead = (end - start) - block.text.length
            if (lead < 0) return null
            for (i in start until (start + lead)) {
                if (!isBlockPrefixChar(raw[i])) return null
            }
            return if (raw.regionMatches(start + lead, block.text, 0, block.text.length)) lead else null
        }

        private fun isBlockPrefixChar(ch: Char): Boolean = when (ch) {
            ' ', '\t', '#', '-', '*', '+', '>', '.', ')', '[', ']', 'x', 'X' -> true
            in '0'..'9' -> true
            else -> false
        }

        /** 没起名字时拿什么当名字：标题，没有就是第一行的头一句。 */
        fun opener(text: String): String? {
            val about = analyze(text)
            about.title?.let { if (it.isNotBlank()) return it }
            val block = about.blocks.firstOrNull { it.kind in shown && it.text.isNotBlank() } ?: return null
            // 块里的换行已经并掉了，回到原文只取第一行。
            val line = text.substring(block.range.start, block.range.end).lineSequence().first { it.isNotBlank() }.let { analyze(it).blocks.firstOrNull()?.text.orEmpty() }
            val words = line.ifEmpty { block.text }.dropWhile { it.isWhitespace() || it in STOPS }.takeWhile { it !in STOPS }
            return Graphemes.split(words).take(30).joinToString("")
        }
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

        private fun extractInt(value: FrontMatter.Value?): Int? = when (value) {
            is FrontMatter.Value.Number -> kotlin.math.round(value.value).toInt()
            is FrontMatter.Value.Text -> value.value.trim().toIntOrNull()
            is FrontMatter.Value.Raw -> value.value.trim().toIntOrNull()
            else -> null
        }

        private fun extractBool(value: FrontMatter.Value?): Boolean = when (value) {
            is FrontMatter.Value.Bool -> value.value
            is FrontMatter.Value.Text -> value.value.trim().lowercase(java.util.Locale.ROOT) in setOf("true", "是", "yes", "1")
            is FrontMatter.Value.Raw -> value.value.trim().lowercase(java.util.Locale.ROOT) in setOf("true", "是", "yes", "1")
            else -> false
        }
    }
}

/** 不是文字、认不出编码的是空的。 */
internal fun decoded(data: ByteArray) = try {
    TextCodec.decode(data)
} catch (_: TextCodec.Failure) {
    null
}
