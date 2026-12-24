package com.welape.markio.text

/**
 * 快速打开时，打的几个字和一个名字像不像。
 *
 * 用空格分开的几个词都要对得上，先后不论。名字里有的比路径里有的好，开头的比中间的好，连着的比隔开的好。
 */
class Guess private constructor(
    /** 越大越像。 */
    val score: Int,
    /** 名字里对上的是哪几段，按 UTF-16 算。 */
    val marks: List<Span>,
) {
    private class Match(val score: Int, val marks: List<Span>)

    private enum class Kind { LOWER, UPPER, DIGIT, WIDE, MARK }

    companion object {
        /** 对不上就是空的。`words` 空着什么都对得上。 */
        fun of(words: String, name: String, path: String = ""): Guess? {
            val plain = fold(name)
            val place = fold(path)
            var score = 0
            val marks = ArrayList<Span>()
            for (word in words.words().map(::fold)) {
                val own = find(word, plain, name)
                if (own != null) {
                    score += own.score
                    marks.addAll(own.marks)
                } else {
                    score += (find(word, place, place) ?: return null).score / 5
                }
            }
            // 一样像的，名字短的在前。
            return Guess(score * 100 - minOf(name.length, 99), join(marks))
        }

        private fun find(word: String, text: String, raw: String): Match? {
            val at = whole(word, text, raw)
            if (at < 0) return apart(word, text, raw)
            val score = if (at == 0) (if (word.length == text.length) 1200 else 1000) else if (isHead(at, raw)) 800 else 600
            return Match(score, listOf(Span(at, at + word.length)))
        }

        /** 整个连着出现在哪里，词头上的优先。没有是 -1。 */
        private fun whole(word: String, text: String, raw: String): Int {
            var first = -1
            var at = text.indexOf(word)
            while (at >= 0) {
                if (at == 0 || isHead(at, raw)) return at
                if (first < 0) first = at
                at = text.indexOf(word, at + 1)
            }
            return first
        }

        /** 几个字隔着出现，先后不变。隔得越开越不像，落在词头上的好一些。 */
        private fun apart(word: String, text: String, raw: String): Match? {
            var score = 300
            var last = -1
            val marks = ArrayList<Span>()
            for (unit in word) {
                val next = text.indexOf(unit, last + 1)
                if (next < 0) return null
                if (last >= 0) score -= minOf(next - last - 1, 20) * 4
                if (next == 0 || isHead(next, raw)) score += 20
                marks.add(Span(next, next + 1))
                last = next
            }
            return Match(score.coerceIn(1, 500), marks)
        }

        /** 一个词从这里开始：前面是标点空格，或者大小写、中西文在这里换了。 */
        private fun isHead(at: Int, raw: String): Boolean {
            val before = kind(raw[at - 1])
            val now = kind(raw[at])
            return before != now && !(before == Kind.UPPER && now == Kind.LOWER)
        }

        private fun kind(unit: Char): Kind = when (unit) {
            in 'a'..'z' -> Kind.LOWER
            in 'A'..'Z' -> Kind.UPPER
            in '0'..'9' -> Kind.DIGIT
            in '\u0000'..'\u007F' -> Kind.MARK
            else -> Kind.WIDE
        }

        /** 只管英文大小写和全角的字母数字，每个字还占原来那么多。 */
        private fun fold(text: String): String = String(CharArray(text.length) { at -> text[at].let { if (it.code in 0xFF01..0xFF5E) it - 0xFEE0 else it }.asciiLower })

        private fun join(marks: List<Span>): List<Span> {
            val out = ArrayList<Span>()
            for (mark in marks.sortedWith(compareBy({ it.start }, { it.end }))) {
                val last = out.lastOrNull()
                if (last != null && mark.start <= last.end) out[out.size - 1] = Span(last.start, maxOf(last.end, mark.end)) else out.add(mark)
            }
            return out
        }
    }
}
