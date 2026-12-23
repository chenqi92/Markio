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

    companion object {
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
