package com.welape.markio.text

import java.util.Locale
import kotlin.math.abs

/**
 * 模板展开：`{{title}}`、`{{date}}`、`{{date:...}}`、`{{time}}`、`{{weekday}}`、`{{yesterday}}`、`{{tomorrow}}`、`{{folder}}`、`{{cursor}}`。
 * 规则和用例在 `dialect/template.json`。
 */
object Templates {
    data class Moment(
        val day: CalendarDay,
        val hour: Int = 0,
        val minute: Int = 0,
        val second: Int = 0,
    ) {
        companion object {
            fun parse(iso: String): Moment? {
                val trimmed = iso.trim()
                val parts = trimmed.split('T', limit = 2)
                val day = CalendarDay.parse(parts[0]) ?: return null
                if (parts.size == 1) return Moment(day)
                val cols = parts[1].split(':')
                if (cols.size < 2) return null
                val h = cols[0].toIntOrNull()?.takeIf { it in 0..23 } ?: return null
                val m = cols[1].toIntOrNull()?.takeIf { it in 0..59 } ?: return null
                val s = if (cols.size >= 3) cols[2].takeWhile { it.isDigit() }.toIntOrNull() ?: 0 else 0
                return Moment(day, h, m, s.coerceIn(0, 59))
            }
        }
    }

    data class Expanded(val text: String, val cursor: Int?)

    fun expand(template: String, title: String, folder: String, now: Moment): Expanded {
        val mathRanges = findMathSpans(template)
        fun protectedSpan(pos: Int): Span? = mathRanges.firstOrNull { pos >= it.start && pos < it.end }

        val sb = StringBuilder(template.length + 32)
        var cursorOffset: Int? = null
        var i = 0

        while (i < template.length) {
            val skip = protectedSpan(i)
            if (skip != null) {
                sb.append(template, i, skip.end)
                i = skip.end
                continue
            }
            if (template[i] == '\\' && i + 2 < template.length && template[i + 1] == '{' && template[i + 2] == '{') {
                sb.append("{{")
                i += 3
                continue
            }
            if (template[i] == '{' && i + 1 < template.length && template[i + 1] == '{') {
                val close = findClosingBraces(template, i + 2)
                if (close != null) {
                    val expr = template.substring(i + 2, close).trim()
                    if (expr.lowercase(Locale.ROOT) == "cursor") {
                        if (cursorOffset == null) cursorOffset = sb.length
                        i = close + 2
                        continue
                    }
                    val evaluated = evaluate(expr, title, folder, now)
                    if (evaluated != null) {
                        sb.append(evaluated)
                        i = close + 2
                        continue
                    }
                }
            }
            sb.append(template[i])
            i++
        }

        return Expanded(sb.toString(), cursorOffset)
    }

    private fun findClosingBraces(text: String, start: Int): Int? {
        var p = start
        while (p + 1 < text.length) {
            if (text[p] == '\n' || text[p] == '\r') return null
            if (text[p] == '}' && text[p + 1] == '}') return p
            p++
        }
        return null
    }

    private fun evaluate(expr: String, title: String, folder: String, now: Moment): String? {
        if (expr.isEmpty()) return null
        when (expr.lowercase(Locale.ROOT)) {
            "title" -> return title
            "folder" -> return folder
            "date" -> return now.day.formatted
            "time" -> return "%02d:%02d".format(Locale.US, now.hour, now.minute)
            "weekday" -> return fullWeekday(now.day.isoWeekday)
            "yesterday" -> return now.day.addingDays(-1).formatted
            "tomorrow" -> return now.day.addingDays(1).formatted
        }
        val colon = expr.indexOf(':')
        if (colon >= 0) {
            val head = expr.substring(0, colon).trim().lowercase(Locale.ROOT)
            if (head == "date") {
                return formatMoment(now, expr.substring(colon + 1).trim())
            }
        }
        return null
    }

    fun formatMoment(now: Moment, pattern: String): String {
        val sb = StringBuilder(pattern.length + 16)
        val (isoYear, isoWeek) = now.day.isoWeek
        var i = 0
        while (i < pattern.length) {
            if (pattern[i] == '[') {
                val close = pattern.indexOf(']', i + 1)
                if (close >= 0) {
                    sb.append(pattern, i + 1, close)
                    i = close + 1
                    continue
                }
            }
            when {
                pattern.startsWith("YYYY", i) -> { sb.append("%04d".format(Locale.US, now.day.year)); i += 4 }
                pattern.startsWith("GGGG", i) -> { sb.append("%04d".format(Locale.US, isoYear)); i += 4 }
                pattern.startsWith("dddd", i) -> { sb.append(fullWeekday(now.day.isoWeekday)); i += 4 }
                pattern.startsWith("ddd", i) -> { sb.append(shortWeekday(now.day.isoWeekday)); i += 3 }
                pattern.startsWith("YY", i) -> { sb.append("%02d".format(Locale.US, abs(now.day.year) % 100)); i += 2 }
                pattern.startsWith("MM", i) -> { sb.append("%02d".format(Locale.US, now.day.month)); i += 2 }
                pattern.startsWith("DD", i) -> { sb.append("%02d".format(Locale.US, now.day.day)); i += 2 }
                pattern.startsWith("WW", i) -> { sb.append("%02d".format(Locale.US, isoWeek)); i += 2 }
                pattern.startsWith("HH", i) -> { sb.append("%02d".format(Locale.US, now.hour)); i += 2 }
                pattern.startsWith("mm", i) -> { sb.append("%02d".format(Locale.US, now.minute)); i += 2 }
                pattern.startsWith("ss", i) -> { sb.append("%02d".format(Locale.US, now.second)); i += 2 }
                pattern[i] == 'M' -> { sb.append(now.day.month); i++ }
                pattern[i] == 'D' -> { sb.append(now.day.day); i++ }
                pattern[i] == 'W' -> { sb.append(isoWeek); i++ }
                pattern[i] == 'Q' -> { sb.append((now.day.month - 1) / 3 + 1); i++ }
                pattern[i] == 'H' -> { sb.append(now.hour); i++ }
                pattern[i] == 'm' -> { sb.append(now.minute); i++ }
                pattern[i] == 's' -> { sb.append(now.second); i++ }
                else -> { sb.append(pattern[i]); i++ }
            }
        }
        return sb.toString()
    }

    private fun fullWeekday(iso: Int): String = when (iso) {
        1 -> "星期一"
        2 -> "星期二"
        3 -> "星期三"
        4 -> "星期四"
        5 -> "星期五"
        6 -> "星期六"
        else -> "星期日"
    }

    private fun shortWeekday(iso: Int): String = when (iso) {
        1 -> "周一"
        2 -> "周二"
        3 -> "周三"
        4 -> "周四"
        5 -> "周五"
        6 -> "周六"
        else -> "周日"
    }

    private fun findMathSpans(text: String): List<Span> {
        val ranges = ArrayList<Span>()
        var i = 0
        while (i < text.length) {
            if (text[i] == '\\') {
                i += 2
                continue
            }
            if (text[i] == '$') {
                val double = i + 1 < text.length && text[i + 1] == '$'
                val step = if (double) 2 else 1
                var close = i + step
                var found = -1
                while (close < text.length && (double || (text[close] != '\n' && text[close] != '\r'))) {
                    if (text[close] == '\\') {
                        close += 2
                        continue
                    }
                    if (text[close] == '$') {
                        if (double) {
                            if (close + 1 < text.length && text[close + 1] == '$') {
                                found = close + 2
                                break
                            }
                        } else {
                            found = close + 1
                            break
                        }
                    }
                    close++
                }
                if (found >= 0) {
                    ranges.add(Span(i, found))
                    i = found
                    continue
                }
            }
            i++
        }
        return ranges
    }
}
