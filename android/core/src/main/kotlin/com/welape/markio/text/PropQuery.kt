package com.welape.markio.text

import java.util.Locale
import kotlin.math.abs
import kotlin.math.roundToLong

/**
 * 按属性查：代码块写 ```` ```查询 ````，排成表、清单或看板。
 * 规则和用例在 `dialect/view.json`。
 */
object PropQuery {
    enum class LayoutKind(val label: String) {
        Table("表"), List("清单"), Board("看板")
    }

    data class DocEntry(val path: String, val props: Map<String, FrontMatter.Value>)

    data class BoardGroup(val key: String, val paths: kotlin.collections.List<String>)

    data class Evaluation(
        val paths: kotlin.collections.List<String> = emptyList(),
        val layout: LayoutKind = LayoutKind.Table,
        val columns: kotlin.collections.List<String> = emptyList(),
        val groupBy: String? = null,
        val groups: kotlin.collections.List<BoardGroup> = emptyList(),
        val errorLine: Int? = null,
    )

    fun run(queryText: String, docs: kotlin.collections.List<DocEntry>, today: String): Evaluation {
        val todayYmd = CalendarDay.parse(today) ?: CalendarDay(2026, 1, 1)
        var layout = LayoutKind.Table
        var columns: kotlin.collections.List<String> = emptyList()
        var groupBy: String? = null
        var sortSpec: Pair<String, Boolean>? = null
        var limit: Int? = null
        val filters = ArrayList<Filter>()

        val rawLines = queryText.replace("\r\n", "\n").split('\n')
        for ((idx, rawLine) in rawLines.withIndex()) {
            val lineNo = idx + 1
            val trimmed = rawLine.trim()
            if (trimmed.isEmpty()) continue

            for (clause in splitByConjunction(trimmed)) {
                when (val parsed = parseClause(clause, todayYmd)) {
                    is Clause.Layout -> {
                        layout = parsed.kind
                        if (parsed.by != null) groupBy = parsed.by
                    }
                    is Clause.Columns -> {
                        layout = LayoutKind.Table
                        columns = parsed.cols
                    }
                    is Clause.Sort -> sortSpec = parsed.key to parsed.desc
                    is Clause.Limit -> limit = parsed.n
                    is Clause.Where -> filters.add(parsed.filter)
                    Clause.Invalid -> return Evaluation(errorLine = lineNo)
                }
            }
        }

        var matched = docs.filter { doc -> filters.all { evaluateFilter(it, doc) } }

        matched = if (sortSpec != null) {
            val (sortKey, desc) = sortSpec
            matched.sortedWith { a, b ->
                val va = lookupValue(sortKey, a)
                val vb = lookupValue(sortKey, b)
                when {
                    va == null && vb == null -> compareDefaultPath(a.path, b.path)
                    va == null -> 1
                    vb == null -> -1
                    else -> {
                        val cmp = compareValues(va, vb)
                        if (cmp != 0) (if (desc) -cmp else cmp) else compareDefaultPath(a.path, b.path)
                    }
                }
            }
        } else {
            matched.sortedWith { a, b -> compareDefaultPath(a.path, b.path) }
        }

        if (limit != null) matched = matched.take(maxOf(0, limit))

        val outPaths = matched.map { it.path }
        val groups = ArrayList<BoardGroup>()
        if (layout == LayoutKind.Board && groupBy != null) {
            val orderKeys = ArrayList<String>()
            val buckets = LinkedHashMap<String, MutableList<String>>()
            val emptyBucket = ArrayList<String>()
            for (doc in matched) {
                val values = stringValues(lookupValue(groupBy, doc))
                if (values.isEmpty()) {
                    emptyBucket.add(doc.path)
                } else {
                    for (v in values) {
                        buckets.getOrPut(v) {
                            orderKeys.add(v)
                            ArrayList()
                        }.add(doc.path)
                    }
                }
            }
            for (k in orderKeys) groups.add(BoardGroup(k, buckets[k].orEmpty()))
            if (emptyBucket.isNotEmpty()) groups.add(BoardGroup("", emptyBucket))
        }

        return Evaluation(outPaths, layout, columns, groupBy, groups, errorLine = null)
    }

    private sealed interface Clause {
        data class Layout(val kind: LayoutKind, val by: String?) : Clause
        data class Columns(val cols: kotlin.collections.List<String>) : Clause
        data class Sort(val key: String, val desc: Boolean) : Clause
        data class Limit(val n: Int) : Clause
        data class Where(val filter: Filter) : Clause
        data object Invalid : Clause
    }

    private enum class Op { Eq, Neq, Gt, Gte, Lt, Lte, Contains }

    private sealed interface Filter {
        data class FromFolder(val folder: String) : Filter
        data class Has(val key: String) : Filter
        data class Missing(val key: String) : Filter
        data class Compare(val key: String, val op: Op, val rhs: String) : Filter
    }

    private fun splitByConjunction(line: String): kotlin.collections.List<String> {
        val parts = ArrayList<String>()
        var inQuote = false
        var start = 0
        var i = 0
        while (i < line.length) {
            if (line[i] == '"') {
                inQuote = !inQuote
                i++
                continue
            }
            if (!inQuote && line[i] == '且') {
                val leftSpace = i > start && line[i - 1].isWhitespace()
                val rightSpace = i + 1 < line.length && line[i + 1].isWhitespace()
                if (leftSpace && rightSpace) {
                    val piece = line.substring(start, i).trim()
                    if (piece.isNotEmpty()) parts.add(piece)
                    start = i + 1
                }
            }
            i++
        }
        val tail = line.substring(start).trim()
        if (tail.isNotEmpty()) parts.add(tail)
        return if (parts.isEmpty()) listOf(line) else parts
    }

    private fun normalizeOperatorsOutsideQuotes(s: String): String {
        val sb = StringBuilder(s.length)
        var inQuote = false
        for (ch in s) {
            if (ch == '"') {
                inQuote = !inQuote
                sb.append(ch)
                continue
            }
            if (inQuote) {
                sb.append(ch)
                continue
            }
            when (ch) {
                '＞' -> sb.append('>')
                '＜' -> sb.append('<')
                '＝' -> sb.append('=')
                '！' -> sb.append('!')
                else -> sb.append(ch)
            }
        }
        return sb.toString()
    }

    private fun tokenize(s: String): kotlin.collections.List<String>? {
        val tokens = ArrayList<String>()
        var i = 0
        while (i < s.length) {
            while (i < s.length && s[i].isWhitespace()) i++
            if (i >= s.length) break
            if (s[i] == '"') {
                i++
                val start = i
                while (i < s.length && s[i] != '"') i++
                if (i >= s.length) return null
                tokens.add(s.substring(start, i))
                i++
            } else {
                val op = opStart(s, i)
                if (op != null) {
                    tokens.add(op)
                    i += op.length
                } else {
                    val start = i
                    while (i < s.length && !s[i].isWhitespace() && s[i] != '"' && opStart(s, i) == null) i++
                    tokens.add(s.substring(start, i))
                }
            }
        }
        return tokens
    }

    private fun opStart(s: String, i: Int): String? {
        if (i + 1 < s.length) {
            val two = s.substring(i, i + 2)
            if (two == ">=" || two == "<=" || two == "!=") return two
        }
        val one = s[i]
        return if (one == '=' || one == '>' || one == '<') one.toString() else null
    }

    private fun parseClause(raw: String, today: CalendarDay): Clause {
        val tokens = tokenize(normalizeOperatorsOutsideQuotes(raw)) ?: return Clause.Invalid
        if (tokens.isEmpty()) return Clause.Invalid

        when (tokens[0]) {
            "清单" -> return if (tokens.size == 1) Clause.Layout(LayoutKind.List, null) else Clause.Invalid
            "表" -> return if (tokens.size == 1) Clause.Layout(LayoutKind.Table, null) else Clause.Invalid
            "看板" -> return if (tokens.size == 2) Clause.Layout(LayoutKind.Board, tokens[1]) else Clause.Invalid
            "列" -> {
                val cols = tokens.drop(1)
                return if (cols.isNotEmpty()) Clause.Columns(cols) else Clause.Invalid
            }
            "来自" -> return if (tokens.size == 2) Clause.Where(Filter.FromFolder(tokens[1].trim('/'))) else Clause.Invalid
            "没有" -> return if (tokens.size == 2) Clause.Where(Filter.Missing(tokens[1])) else Clause.Invalid
            "排序" -> {
                if (tokens.size == 2) return Clause.Sort(tokens[1], false)
                if (tokens.size == 3 && (tokens[2] == "倒" || tokens[2] == "降" || tokens[2].lowercase(Locale.ROOT) == "desc")) {
                    return Clause.Sort(tokens[1], true)
                }
                return Clause.Invalid
            }
            "最多" -> {
                val n = if (tokens.size == 2) tokens[1].toIntOrNull() else null
                return if (n != null && n >= 0) Clause.Limit(n) else Clause.Invalid
            }
        }

        if (tokens.size == 1) {
            val key = tokens[0]
            if (key in setOf("=", "!=", ">", ">=", "<", "<=", "包含")) return Clause.Invalid
            return Clause.Where(Filter.Has(key))
        }
        if (tokens.size != 3) return Clause.Invalid
        val (lhs, opToken, rhsRaw) = Triple(tokens[0], tokens[1], tokens[2])
        if (rhsRaw in setOf("=", "!=", ">", ">=", "<", "<=")) return Clause.Invalid
        val op = when (opToken) {
            "=" -> Op.Eq
            "!=" -> Op.Neq
            ">" -> Op.Gt
            ">=" -> Op.Gte
            "<" -> Op.Lt
            "<=" -> Op.Lte
            "包含" -> Op.Contains
            else -> return Clause.Invalid
        }
        return Clause.Where(Filter.Compare(lhs, op, resolveRelativeDate(rhsRaw, today)))
    }

    private fun resolveRelativeDate(token: String, today: CalendarDay): String {
        if (token == "今天") return today.formatted
        if (token == "昨天") return today.addingDays(-1).formatted
        if (token == "明天") return today.addingDays(1).formatted
        if (token.startsWith("今天+") || token.startsWith("今天-")) {
            val sign = if (token[2] == '-') -1 else 1
            val days = token.substring(3).toIntOrNull()
            if (days != null) return today.addingDays(sign * days).formatted
        }
        return token
    }

    private fun lookupValue(key: String, doc: DocEntry): FrontMatter.Value? {
        doc.props[key]?.let { return it }
        if (key == "标签") return doc.props["tags"] ?: doc.props["tag"]
        val lower = key.lowercase(Locale.ROOT)
        return doc.props.entries.firstOrNull { it.key.lowercase(Locale.ROOT) == lower }?.value
    }

    private fun hasNonEmptyValue(value: FrontMatter.Value?): Boolean = when (value) {
        null -> false
        is FrontMatter.Value.Items -> value.values.isNotEmpty()
        is FrontMatter.Value.Text -> value.value.isNotEmpty()
        is FrontMatter.Value.Raw -> value.value.isNotEmpty()
        is FrontMatter.Value.Bool, is FrontMatter.Value.Number -> true
    }

    private fun evaluateFilter(filter: Filter, doc: DocEntry): Boolean = when (filter) {
        is Filter.FromFolder -> filter.folder.isEmpty() || doc.path == filter.folder || doc.path.startsWith(filter.folder + "/")
        is Filter.Has -> hasNonEmptyValue(lookupValue(filter.key, doc))
        is Filter.Missing -> !hasNonEmptyValue(lookupValue(filter.key, doc))
        is Filter.Compare -> {
            val value = lookupValue(filter.key, doc)
            when (filter.op) {
                Op.Eq -> value != null && matchesEqual(value, filter.rhs)
                Op.Neq -> value == null || !matchesEqual(value, filter.rhs)
                Op.Contains -> value != null && stringValues(value).any { it.contains(filter.rhs, ignoreCase = true) }
                Op.Gt, Op.Gte, Op.Lt, Op.Lte -> {
                    val cmp = if (value != null) compareScalarToRhs(value, filter.rhs) else null
                    when {
                        cmp == null -> false
                        filter.op == Op.Gt -> cmp > 0
                        filter.op == Op.Gte -> cmp >= 0
                        filter.op == Op.Lt -> cmp < 0
                        else -> cmp <= 0
                    }
                }
            }
        }
    }

    private fun matchesEqual(value: FrontMatter.Value, rhs: String): Boolean = when (value) {
        is FrontMatter.Value.Bool -> parseBool(rhs) == value.value
        is FrontMatter.Value.Number -> {
            val rn = rhs.toDoubleOrNull()
            if (rn != null) abs(value.value - rn) < 1e-9 else formatNumber(value.value) == rhs
        }
        is FrontMatter.Value.Text -> {
            val ln = value.value.toDoubleOrNull()
            val rn = rhs.toDoubleOrNull()
            if (ln != null && rn != null) abs(ln - rn) < 1e-9 else value.value == rhs
        }
        is FrontMatter.Value.Raw -> {
            val ln = value.value.toDoubleOrNull()
            val rn = rhs.toDoubleOrNull()
            if (ln != null && rn != null) abs(ln - rn) < 1e-9 else value.value == rhs
        }
        is FrontMatter.Value.Items -> value.values.any { it == rhs }
    }

    private fun compareScalarToRhs(value: FrontMatter.Value, rhs: String): Int? = when (value) {
        is FrontMatter.Value.Number -> rhs.toDoubleOrNull()?.let { value.value.compareTo(it) }
        is FrontMatter.Value.Text -> compareTextScalar(value.value, rhs)
        is FrontMatter.Value.Raw -> compareTextScalar(value.value, rhs)
        is FrontMatter.Value.Bool, is FrontMatter.Value.Items -> null
    }

    private fun compareTextScalar(s: String, rhs: String): Int {
        val ln = s.toDoubleOrNull()
        val rn = rhs.toDoubleOrNull()
        if (ln != null && rn != null) return ln.compareTo(rn)
        val ld = CalendarDay.parse(s)
        val rd = CalendarDay.parse(rhs)
        if (ld != null && rd != null) return ld.compareTo(rd)
        return s.compareTo(rhs)
    }

    private fun compareValues(a: FrontMatter.Value, b: FrontMatter.Value): Int = when {
        a is FrontMatter.Value.Number && b is FrontMatter.Value.Number -> a.value.compareTo(b.value)
        a is FrontMatter.Value.Bool && b is FrontMatter.Value.Bool -> a.value.compareTo(b.value)
        else -> {
            val sa = stringValues(a).firstOrNull().orEmpty()
            val sb = stringValues(b).firstOrNull().orEmpty()
            val nx = sa.toDoubleOrNull()
            val ny = sb.toDoubleOrNull()
            if (nx != null && ny != null) nx.compareTo(ny)
            else {
                val dx = CalendarDay.parse(sa)
                val dy = CalendarDay.parse(sb)
                if (dx != null && dy != null) dx.compareTo(dy)
                else Natural.compare(sa, sb)
            }
        }
    }

    private fun stringValues(value: FrontMatter.Value?): kotlin.collections.List<String> = when (value) {
        null -> emptyList()
        is FrontMatter.Value.Bool -> listOf(if (value.value) "是" else "否")
        is FrontMatter.Value.Number -> listOf(formatNumber(value.value))
        is FrontMatter.Value.Text -> if (value.value.isEmpty()) emptyList() else listOf(value.value)
        is FrontMatter.Value.Raw -> if (value.value.isEmpty()) emptyList() else listOf(value.value)
        is FrontMatter.Value.Items -> value.values
    }

    private fun formatNumber(n: Double): String {
        val rounded = n.roundToLong()
        return if (abs(n - rounded.toDouble()) < 1e-9) rounded.toString() else n.toString()
    }

    private fun parseBool(s: String): Boolean? = when (s.lowercase(Locale.ROOT)) {
        "是", "true", "真", "yes" -> true
        "否", "false", "假", "no" -> false
        else -> null
    }

    private fun compareDefaultPath(a: String, b: String): Int {
        val byStem = Natural.compare(stemOf(a), stemOf(b))
        if (byStem != 0) return byStem
        return Natural.compare(a, b)
    }

    private fun stemOf(path: String): String {
        val file = path.substringAfterLast('/')
        val dot = file.lastIndexOf('.')
        return if (dot > 0) file.substring(0, dot) else file
    }
}

/** 纯整数日历日期（不依赖系统时区）。 */
data class CalendarDay(val year: Int, val month: Int, val day: Int) : Comparable<CalendarDay> {
    override fun compareTo(other: CalendarDay): Int {
        if (year != other.year) return year.compareTo(other.year)
        if (month != other.month) return month.compareTo(other.month)
        return day.compareTo(other.day)
    }

    val formatted: String
        get() = "%04d-%02d-%02d".format(Locale.US, year, month, day)

    val epochDays: Int
        get() {
            val y = year - if (month <= 2) 1 else 0
            val era = (if (y >= 0) y else y - 399) / 400
            val yoe = y - era * 400
            val doy = (153 * (month + if (month > 2) -3 else 9) + 2) / 5 + day - 1
            val doe = yoe * 365 + yoe / 4 - yoe / 100 + doy
            return era * 146097 + doe - 719468
        }

    fun addingDays(delta: Int): CalendarDay = fromEpochDays(epochDays + delta)

    fun addingMonths(delta: Int): CalendarDay {
        val total = year * 12 + (month - 1) + delta
        var newYear = total / 12
        var newMonth = total % 12
        if (newMonth < 0) {
            newMonth += 12
            newYear -= 1
        }
        newMonth += 1
        return CalendarDay(newYear, newMonth, minOf(day, daysInMonth(newYear, newMonth)))
    }

    /** ISO 星期几：星期一 = 1 … 星期日 = 7。 */
    val isoWeekday: Int
        get() {
            val mod = (epochDays + 3) % 7
            return (if (mod < 0) mod + 7 else mod) + 1
        }

    /** ISO 周所在的年份与第几周（1…53）。 */
    val isoWeek: Pair<Int, Int>
        get() {
            val thursday = addingDays(4 - isoWeekday)
            val weekYear = thursday.year
            val jan1 = CalendarDay(weekYear, 1, 1)
            val ordinal = thursday.epochDays - jan1.epochDays
            return weekYear to (ordinal / 7 + 1)
        }

    companion object {
        fun isValid(year: Int, month: Int, day: Int): Boolean =
            year in 1..9999 && month in 1..12 && day in 1..daysInMonth(year, month)

        fun daysInMonth(year: Int, month: Int): Int = when (month) {
            1, 3, 5, 7, 8, 10, 12 -> 31
            4, 6, 9, 11 -> 30
            2 -> if (isLeapYear(year)) 29 else 28
            else -> 0
        }

        fun isLeapYear(y: Int): Boolean = (y % 4 == 0 && y % 100 != 0) || (y % 400 == 0)

        fun parse(text: String): CalendarDay? {
            val parts = text.trim().split('-')
            if (parts.size != 3 || parts[0].length != 4) return null
            val y = parts[0].toIntOrNull() ?: return null
            val m = parts[1].toIntOrNull() ?: return null
            val d = parts[2].toIntOrNull() ?: return null
            return if (isValid(y, m, d)) CalendarDay(y, m, d) else null
        }

        fun fromEpochDays(z: Int): CalendarDay {
            val shifted = z + 719468
            val era = (if (shifted >= 0) shifted else shifted - 146096) / 146097
            val doe = shifted - era * 146097
            val yoe = (doe - doe / 1460 + doe / 36524 - doe / 146096) / 365
            val y = yoe + era * 400
            val doy = doe - (365 * yoe + yoe / 4 - yoe / 100)
            val mp = (5 * doy + 2) / 153
            val d = doy - (153 * mp + 2) / 5 + 1
            val m = mp + if (mp < 10) 3 else -9
            return CalendarDay(y + if (m <= 2) 1 else 0, m, d)
        }
    }
}
