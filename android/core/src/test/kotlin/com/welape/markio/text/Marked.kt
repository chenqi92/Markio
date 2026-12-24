package com.welape.markio.text

/** 用例里带记号的文字：`‹…›` 是一段，`|` 是光标。 */
class Marked private constructor(val text: String, val ranges: List<Span>, val carets: List<Caret>) {
    companion object {
        /** 只有 `‹…›` 的，竖线是普通的字。 */
        fun spans(marked: String): Marked {
            val out = StringBuilder()
            val ranges = ArrayList<Span>()
            var open = 0
            for (unit in marked) when (unit) {
                '‹' -> open = out.length
                '›' -> ranges.add(Span(open, out.length))
                else -> out.append(unit)
            }
            return Marked(out.toString(), ranges, emptyList())
        }

        /** `|` 是光标，选中的一段里贴着哪一头，光标就在哪一头。 */
        fun carets(marked: String): Marked {
            val out = StringBuilder()
            val carets = ArrayList<Caret>()
            var open = -1
            var isBackward = false
            for (unit in marked) when (unit) {
                '‹' -> {
                    open = out.length
                    isBackward = false
                }
                '|' -> if (open >= 0) isBackward = open == out.length else carets.add(Caret(out.length))
                '›' -> {
                    carets.add(if (isBackward) Caret(out.length, open) else Caret(open, out.length))
                    open = -1
                }
                else -> out.append(unit)
            }
            return Marked(out.toString(), carets.map { it.range }, carets)
        }

        fun putCarets(carets: List<Caret>, text: String): String = carets.asReversed().fold(StringBuilder(text)) { out, caret ->
            val isBackward = caret.head < caret.anchor
            if (caret.range.isEmpty) return@fold out.insert(caret.head, "|")
            out.insert(caret.range.end, if (isBackward) "›" else "|›").insert(caret.range.start, if (isBackward) "‹|" else "‹")
        }.toString()

        fun putSpans(ranges: List<Span>, text: String): String =
            ranges.asReversed().fold(StringBuilder(text)) { out, range -> out.insert(range.end, "›").insert(range.start, "‹") }.toString()
    }
}

/** 随便放几个光标，有的选着一段。 */
fun Dice.carets(text: String): Carets = Carets.of(List(roll(1..4)) {
    val one = edge(text)
    val other = if (chance(0.5)) one else edge(text)
    Span(minOf(one, other), maxOf(one, other))
})

/** 随便改几处，从前往后排，互不重叠。 */
internal fun Dice.patches(text: String, most: Int, new: Dice.() -> String): List<Step.Patch> {
    val places = List(roll(1..most) * 2) { edge(text) }.sorted()
    val isInserting = chance(0.5)
    val out = ArrayList<Step.Patch>()
    for ((start, stop) in places.chunked(2)) {
        // 同一个地方插两次分不出先后。
        val last = out.lastOrNull()
        if (last != null && (start < last.end || start == last.at)) continue
        out.add(Step.Patch(start, text.substring(start, if (isInserting) start else stop), new()))
    }
    return out
}
