package com.welape.markio.ai

import com.welape.markio.library.Json
import com.welape.markio.text.Block
import com.welape.markio.text.analyze
import java.util.Locale
import java.util.regex.Pattern

/** 一篇里哪几处不能发。什么算密钥只看 `ai/secrets.json`，几端同一张表。 */
internal object Holes {
    class Hole(val start: Int, val end: Int, val isAccount: Boolean = false)

    /**
     * 一条规则。一篇里多数的行用不着每条都跑：要有数字的，没有数字的行不看；值写在冒号、竖线后面的，没有这两样的行不看。
     * 都是从规则自己的写法里看出来的，看不出来的照旧整篇跑，表改了也不会漏。
     */
    class Rule(val name: String, val pattern: String, private val hide: Int, private val needs: Map<String, Int>, private val stop: String) {
        private val regex = Pattern.compile(tame(pattern))

        private val needsDigit = (needs["digit"] ?: 0) > 0
        private val needsBar = "\\|[ \\t]*(" in pattern
        private val needsColon = "[:：=＝][ \\t\u3000]*(" in pattern

        /** 能一行行挑着看的：不跨行，又说得出哪些行不用看。开头那一格是“前面不是字母”，换行也算，和一行的开头是一回事。 */
        val isPicky: Boolean = (needsDigit || needsBar || needsColon) && pattern.replaceFirst(LEAD, "").let { rest -> CROSSING.none { it in rest } && CLASS.findAll(rest).all { "\\r\\n" in it.value } }
        private fun fits(line: Line): Boolean = (!needsDigit || line.hasDigit) && (!needsBar || line.hasBar) && (!needsColon || line.hasColon)

        private fun isEnough(words: String) = needs.all { (kind, least) ->
            val range = when (kind) { "digit" -> '0'..'9'; "upper" -> 'A'..'Z'; "lower" -> 'a'..'z'; else -> error("不认识 $kind") }
            words.count { it in range } >= least
        }

        /** 找出来的都放进 [out]。`lines` 是空的就整篇跑。 */
        fun find(text: String, lines: List<Line>?, out: MutableList<Hole>) {
            val matcher = regex.matcher(text)
            fun take() {
                while (matcher.find()) {
                    val (start, end) = matcher.start(hide) to matcher.end(hide)
                    if (start < 0 || end < text.length && text[end] in stop || !isEnough(text.substring(start, end))) continue
                    out += Hole(start, end)
                }
            }
            if (lines == null) return take()
            for (line in lines) if (fits(line)) { matcher.region(line.start, line.end); take() }
        }

        companion object {
            /**
             * 换一种写法，认出来的一样。安卓上的正则每多吃一个就记一笔，嵌在文里的一张图是一行上百万字，记满了就抛出来。
             *
             * 只有“一种字、有多少吃多少”不用一笔笔记，别的都改成它：`[a]{16,}` 是 `[a]{16}[a]*`；中间夹着空格的几个字，先认够个数，再一口吃到最后一个不是空格的。
             */
            fun tame(pattern: String): String = SPACED.replace(pattern) { found ->
                val (set, count) = found.destructured
                set + "[ \\t]*$set".repeat(count.toInt()) + "(?:[ \\t${set.drop(1)}*$set)?"
            }.replace(ENDLESS) { found -> val (set, count) = found.destructured; "$set{$count}$set*" }

            private const val SET = """(\[(?:\\.|[^\]\\])+])"""
            private val SPACED = Regex(SET + """\(\?:\[ \\t]\*\1\)\{(\d+),\}""")
            private val ENDLESS = Regex(SET + """\{(\d+),\}""")
            private val LEAD = Regex("^(?:\\(\\?i\\))?\\(\\?:\\^\\|\\[\\^[^\\]]*]\\)")
            private val CROSSING = listOf("\\s", "\\S", "\\z", "\\W", "\\D")
            private val CLASS = Regex("\\[\\^[^\\]]*]")
        }
    }

    class Line(val start: Int, val end: Int, val hasDigit: Boolean, val hasColon: Boolean, val hasBar: Boolean)

    /** 一行一行，换行不算在里面。 */
    fun lines(text: String): List<Line> {
        val out = ArrayList<Line>()
        var start = 0
        var (digit, colon, bar) = Triple(false, false, false)
        for (at in 0..text.length) {
            val one = if (at < text.length) text[at] else '\n'
            when (one) {
                in '0'..'9' -> digit = true
                ':', '：', '=', '＝' -> colon = true
                '|' -> bar = true
                '\n' -> {
                    out += Line(start, if (at > start && text[at - 1] == '\r') at - 1 else at, digit, colon, bar)
                    start = at + 1
                    digit = false
                    colon = false
                    bar = false
                }
            }
        }
        return out
    }

    private val table by lazy { map(Json.read(Shared.words("secrets.json"), isExact = true)) }
    val rules by lazy {
        list(table["rules"]).map(::map).map { Rule(it.words("name"), it.words("pattern"), (it["hide"] as Number).toInt(), map(it["needs"]).mapValues { (_, count) -> (count as Number).toInt() }, it.words("stop")) }
    }

    /** 表格里哪些列名的整列要换掉。 */
    private val columns by lazy { list(table["columns"]).map { it as String } }

    /** 照先后，叠着的并成一处。 */
    fun of(text: String): List<Hole> {
        val lines = lines(text)
        val all = ArrayList(accounts(text) + cells(text, lines))
        for (rule in rules) rule.find(text, if (rule.isPicky) lines else null, all)
        if (all.isEmpty()) return emptyList()
        all.sortWith(compareBy({ it.start }, { -it.end }))
        val out = ArrayList<Hole>()
        for (one in all) {
            val last = out.lastOrNull()
            if (last == null || one.start >= last.end) out += one else out[out.lastIndex] = Hole(last.start, maxOf(last.end, one.end), last.isAccount || one.isAccount)
        }
        return out
    }

    /** 账号块。没有围栏就没有，不用把整篇解析一遍。 */
    private fun accounts(text: String): List<Hole> = if ("```" !in text && "~~~" !in text) emptyList() else analyze(text).blocks.filter { it.kind == Block.Kind.CREDENTIAL }.map { block ->
        // 块后面的换行留着，没写结尾的一直藏到文末。
        val own = text.substring(block.range.start, block.range.end).trimEnd('\r', '\n')
        Hole(block.range.start, if (isClosed(own)) block.range.start + own.length else if (text.substring(block.range.end).isBlank()) text.length else block.range.end, isAccount = true)
    }

    private fun isClosed(block: String): Boolean = '\n' in block && block.substringAfterLast('\n').trim().let { last -> last.length >= 3 && (last.all { it == '`' } || last.all { it == '~' }) }

    /** 表格里“密码”那一列。 */
    private fun cells(text: String, lines: List<Line>): List<Hole> {
        val out = ArrayList<Hole>()
        var head: List<Hole>? = null
        var hidden: List<Int>? = null
        for (line in lines) {
            // 没有竖线的不是表格。
            if (!line.hasBar) { head = null; hidden = null; continue }
            val row = row(text, line.start, line.end)
            val names = head
            val inside = hidden
            when {
                inside != null -> for (index in inside) row.getOrNull(index)?.let { cell -> if (text.substring(cell.start, cell.end).count { it in '!'..'~' } >= LEAST) out += cell }
                names != null && DIVIDER.matches(text.substring(line.start, line.end)) -> hidden = names.indices.filter { index -> text.substring(names[index].start, names[index].end).lowercase(Locale.ROOT).let { name -> columns.any { it in name } } }
                else -> head = row
            }
        }
        return out
    }

    /** 一行按竖线切开，头尾的空白不算。 */
    private fun row(text: String, start: Int, end: Int): List<Hole> {
        val out = ArrayList<Hole>()
        var from = start
        for (bar in start..end) {
            if (bar < end && (text[bar] != '|' || bar > start && text[bar - 1] == '\\')) continue
            var (left, right) = from to bar
            while (left < right && (text[left] == ' ' || text[left] == '\t')) left++
            while (right > left && (text[right - 1] == ' ' || text[right - 1] == '\t')) right--
            out += Hole(left, right)
            from = bar + 1
        }
        // 最前面那根竖线左边只有空白和引用的记号，不算一格。
        return if (text.substring(out[0].start, out[0].end).all { it in "> \t" }) out.drop(1) else out
    }

    /** 一格里至少几个西文字符才算。 */
    private const val LEAST = 4
    private val DIVIDER = Regex("[ \\t>]*\\|?[ \\t]*:?-+:?[ \\t]*(?:\\|[ \\t]*:?-+:?[ \\t]*)*+\\|?[ \\t]*")
}
