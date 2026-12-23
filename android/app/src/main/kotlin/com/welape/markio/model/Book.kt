package com.welape.markio.model

import androidx.compose.runtime.Immutable
import com.welape.markio.library.DocCard
import com.welape.markio.library.Place
import com.welape.markio.library.PlaceID

/** 书架上的一本：来源里最外层的一个文件夹。没放进文件夹的那些，合成一本，用来源的名字。 */
@Immutable
data class Book(
    val id: String,
    val place: PlaceID,
    val folder: String,
    val name: String,
    val count: Int,
    /** 用第几种封皮颜色。定下来就不变，加了新的也不会让别的跟着换颜色。 */
    val color: Int,
) {
    /** 封面上的大字。 */
    val glyph get() = name.firstOrNull { it.isLetterOrDigit() }?.toString() ?: "记"

    /** 印在封面上分几行。几行差不多长，“帮助中心”分成两个两个，不把最后一个字单独留下。`room` 是一行放得下几个汉字。 */
    fun lines(room: Double): String {
        // 汉字一个一个断，西文整个词断。
        val words = mutableListOf<String>()
        for (letter in name) {
            val end = words.lastOrNull()?.last()
            if (end != null && letter < WIDE && end < WIDE && end != ' ') words[words.lastIndex] += letter else words += "$letter"
        }
        fun wrap(room: Double): List<String> {
            val lines = mutableListOf("")
            var used = 0.0
            for (word in words) {
                val width = word.sumOf { if (it < WIDE) 0.6 else 1.0 }
                if (used > 0 && used + width > room + 0.001) {
                    lines += ""
                    used = 0.0
                }
                lines[lines.lastIndex] += word
                used += width
            }
            return lines.map { it.trim() }
        }
        var best = wrap(room)
        if (best.size == 1) return name
        var narrower = room - 0.25
        while (narrower >= 1) {
            val next = wrap(narrower)
            if (next.size != best.size) break
            best = next
            narrower -= 0.25
        }
        return best.joinToString("\n")
    }

    companion object {
        private const val WIDE = '\u2E80'

        fun id(card: DocCard) = "${card.place}/${top(card)}"

        private fun top(card: DocCard) = card.path.substringBefore('/', "")

        /** 常写的排在前面。 */
        fun sort(docs: List<DocCard>, places: List<Place>, memory: Memory): List<Book> {
            val groups = docs.groupBy(::id)
            val colors = colors(groups.keys, memory)
            return groups.map { (id, cards) ->
                val folder = top(cards[0])
                val name = folder.ifEmpty { places.firstOrNull { it.id == cards[0].place }?.name ?: "随手记" }
                Book(id, cards[0].place, folder, name, cards.size, colors.getValue(id))
            }
        }

        private fun colors(ids: Set<String>, memory: Memory): Map<String, Int> {
            val known = memory.bookColors
            val fresh = ids - known.keys
            if (fresh.isEmpty()) return known
            val next = (known.values.maxOrNull() ?: -1) + 1
            return (known + fresh.withIndex().associate { (at, id) -> id to next + at }).also { memory.bookColors = it }
        }
    }
}
