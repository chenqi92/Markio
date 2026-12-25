package com.welape.markio.text

import java.util.Locale

/**
 * 待办里的日子与提醒时间：解析、打 `@` 自然语言补全、按“过了/今天/以后/没定”分组，以及最小改动写回。
 * 规则和用例在 `dialect/dates.json`。
 */
object TaskDates {
    enum class Bucket(val code: String) {
        Over("over"), Today("today"), Later("later"), None("none")
    }

    data class ParsedTask(
        val day: CalendarDay?,
        val at: String?,
        val show: String,
        val tokenRange: Span?,
    )

    private val chineseTimeRegex = Regex("^(.*?)(凌晨|早上|上午|中午|下午|傍晚|晚上)?(\\d{1,2})点(?:(半)|(\\d{1,2})分?)?$")

    fun parse(lineText: String): ParsedTask {
        val bodyStart = findTaskBodyStart(lineText)
        var bodyEnd = lineText.length
        while (bodyEnd > bodyStart && (lineText[bodyEnd - 1] == '\n' || lineText[bodyEnd - 1] == '\r')) bodyEnd--
        val body = lineText.substring(bodyStart, bodyEnd)
        val codeSpans = inlineCodeRanges(body)
        fun inCode(pos: Int): Boolean = codeSpans.any { pos >= it.start && pos < it.end }

        var i = 0
        while (i < body.length) {
            if (inCode(i)) {
                i++
                continue
            }
            if (body[i] == '@') {
                val validLead = i == 0 || isWhitespaceChar(body[i - 1])
                if (validLead) {
                    val hit = matchDateAndOptionalTime(body, markerStart = i, dateStart = i + 1)
                    if (hit != null) return buildParsed(body, bodyStart, hit)
                }
            }
            if (i + 1 < body.length && body[i] == '\uD83D' && body[i + 1] == '\uDCC5') {
                val validLead = i == 0 || isWhitespaceChar(body[i - 1])
                var p = i + 2
                while (p < body.length && body[p] == ' ') p++
                if (validLead) {
                    val hit = matchDateAndOptionalTime(body, markerStart = i, dateStart = p)
                    if (hit != null) return buildParsed(body, bodyStart, hit)
                }
            }
            i++
        }

        return ParsedTask(null, null, body.trim(), null)
    }

    private class TokenHit(val range: Span, val day: CalendarDay, val at: String?)

    private fun matchDateAndOptionalTime(body: String, markerStart: Int, dateStart: Int): TokenHit? {
        if (dateStart + 10 > body.length) return null
        if (body[dateStart + 4] != '-' || body[dateStart + 7] != '-') return null
        for (k in intArrayOf(0, 1, 2, 3, 5, 6, 8, 9)) {
            if (body[dateStart + k] !in '0'..'9') return null
        }
        val day = CalendarDay.parse(body.substring(dateStart, dateStart + 10)) ?: return null

        val afterDate = dateStart + 10
        if (afterDate < body.length && !isValidBoundaryAfterToken(body, afterDate)) return null

        var end = afterDate
        var parsedTime: String? = null
        if (afterDate < body.length && body[afterDate] == ' ') {
            var timeStart = afterDate
            while (timeStart < body.length && body[timeStart] == ' ') timeStart++
            if (timeStart + 5 <= body.length &&
                body[timeStart] in '0'..'9' && body[timeStart + 1] in '0'..'9' &&
                body[timeStart + 2] == ':' &&
                body[timeStart + 3] in '0'..'9' && body[timeStart + 4] in '0'..'9'
            ) {
                val afterTime = timeStart + 5
                if (afterTime == body.length || isValidBoundaryAfterToken(body, afterTime)) {
                    val hh = (body[timeStart] - '0') * 10 + (body[timeStart + 1] - '0')
                    val mm = (body[timeStart + 3] - '0') * 10 + (body[timeStart + 4] - '0')
                    if (hh in 0..23 && mm in 0..59) {
                        parsedTime = "%02d:%02d".format(Locale.US, hh, mm)
                        end = afterTime
                    }
                }
            }
        }
        return TokenHit(Span(markerStart, end), day, parsedTime)
    }

    private fun isValidBoundaryAfterToken(body: String, index: Int): Boolean {
        if (index >= body.length) return true
        val ch = body[index]
        if (isWhitespaceChar(ch)) return true
        if (ch == '.' && index + 1 < body.length && isWordOrHan(body[index + 1])) return false
        if (isWordOrHan(ch)) return false
        return true
    }

    private fun buildParsed(body: String, bodyOffset: Int, hit: TokenHit): ParsedTask {
        var cutStart = hit.range.start
        val cutEnd = hit.range.end
        val hasSpaceBefore = cutStart > 0 && body[cutStart - 1] == ' '
        val hasSpaceAfter = cutEnd < body.length && body[cutEnd] == ' '

        val showRaw = when {
            hasSpaceBefore && hasSpaceAfter -> body.substring(0, cutStart) + body.substring(cutEnd + 1)
            hasSpaceBefore && cutEnd < body.length && !isWordOrHan(body[cutEnd]) -> {
                cutStart--
                body.substring(0, cutStart) + body.substring(cutEnd)
            }
            else -> body.substring(0, cutStart) + body.substring(cutEnd)
        }
        return ParsedTask(
            day = hit.day,
            at = hit.at,
            show = showRaw.trim(),
            tokenRange = Span(bodyOffset + hit.range.start, bodyOffset + hit.range.end),
        )
    }

    fun complete(rawWord: String, now: Templates.Moment): String? {
        val word = rawWord.trim()
        if (word.isEmpty()) return null
        val (datePart, timeSuffix, invalidTime) = splitTrailingTime(word)
        if (invalidTime) return null
        val resolvedDay = resolveDateWord(datePart, now.day) ?: return null
        return if (timeSuffix != null) "@${resolvedDay.formatted} $timeSuffix" else "@${resolvedDay.formatted}"
    }

    private fun splitTrailingTime(input: String): Triple<String, String?, Boolean> {
        val trimmed = input.trim()
        val spaceIdx = trimmed.lastIndexOf(' ')
        if (spaceIdx > 0) {
            val tail = trimmed.substring(spaceIdx + 1)
            val cols = tail.split(':')
            if (cols.size == 2) {
                val h = cols[0].toIntOrNull()
                val m = cols[1].toIntOrNull()
                if (h != null && m != null) {
                    if (h !in 0..23 || m !in 0..59) return Triple(trimmed, null, true)
                    val head = trimmed.substring(0, spaceIdx).trim()
                    if (head.isNotEmpty()) {
                        return Triple(head, "%02d:%02d".format(Locale.US, h, m), false)
                    }
                }
            }
        }

        val match = chineseTimeRegex.matchEntire(trimmed)
        if (match != null) {
            val head = match.groupValues[1].trim()
            val rawHour = match.groupValues[3].toIntOrNull()
            if (head.isNotEmpty() && rawHour != null) {
                val period = match.groupValues[2].takeIf { it.isNotEmpty() }
                val isHalf = match.groupValues[4].isNotEmpty()
                val explicitMin = match.groupValues[5].takeIf { it.isNotEmpty() }?.toIntOrNull()
                val minute = if (isHalf) 30 else (explicitMin ?: 0)
                if (minute !in 0..59) return Triple(trimmed, null, true)

                val hour = when (period) {
                    "下午", "傍晚" -> when (rawHour) {
                        in 1..11 -> rawHour + 12
                        12 -> 12
                        else -> return Triple(trimmed, null, true)
                    }
                    "晚上" -> if (rawHour in 1..11) rawHour + 12 else return Triple(trimmed, null, true)
                    "中午" -> when (rawHour) {
                        12 -> 12
                        1, 2 -> rawHour + 12
                        11 -> 11
                        else -> return Triple(trimmed, null, true)
                    }
                    "凌晨", "早上", "上午" -> {
                        if (rawHour !in 0..12 || (period == "凌晨" && rawHour == 12)) return Triple(trimmed, null, true)
                        rawHour
                    }
                    null -> if (rawHour in 0..23) rawHour else return Triple(trimmed, null, true)
                    else -> rawHour
                }
                if (hour !in 0..23) return Triple(trimmed, null, true)
                return Triple(head, "%02d:%02d".format(Locale.US, hour, minute), false)
            }
        }
        return Triple(trimmed, null, false)
    }

    private fun resolveDateWord(word: String, today: CalendarDay): CalendarDay? {
        when (word.lowercase(Locale.ROOT)) {
            "今天", "today" -> return today
            "明天", "tomorrow" -> return today.addingDays(1)
            "后天" -> return today.addingDays(2)
            "大后天" -> return today.addingDays(3)
            "昨天", "yesterday" -> return today.addingDays(-1)
            "月底" -> return CalendarDay(today.year, today.month, CalendarDay.daysInMonth(today.year, today.month))
            "mon", "monday" -> return nextWeekday(1, 0, today)
            "tue", "tues", "tuesday" -> return nextWeekday(2, 0, today)
            "wed", "wednesday" -> return nextWeekday(3, 0, today)
            "thu", "thur", "thurs", "thursday" -> return nextWeekday(4, 0, today)
            "fri", "friday" -> return nextWeekday(5, 0, today)
            "sat", "saturday" -> return nextWeekday(6, 0, today)
            "sun", "sunday" -> return nextWeekday(7, 0, today)
        }

        var rest = word
        var nextCount = 0
        while (rest.startsWith("下")) {
            nextCount++
            rest = rest.drop(1)
        }
        if (rest.startsWith("周") || rest.startsWith("星期")) {
            val tail = if (rest.startsWith("星期")) rest.drop(2) else rest.drop(1)
            val wd = parseChineseWeekday(tail)
            if (wd != null) return nextWeekday(wd, nextCount, today)
        }

        if (word.endsWith("后")) {
            val core = word.dropLast(1)
            for ((unit, kind) in listOf("个月" to "m", "星期" to "w", "天" to "d", "日" to "d", "周" to "w", "月" to "m")) {
                if (core.endsWith(unit)) {
                    val numStr = core.dropLast(unit.length).trim()
                    val n = parseSmallNumber(numStr)
                    if (n != null && n >= 0) {
                        return when (kind) {
                            "d" -> today.addingDays(n)
                            "w" -> today.addingDays(n * 7)
                            "m" -> today.addingMonths(n)
                            else -> null
                        }
                    }
                }
            }
        }

        val dashParts = word.split('-')
        if (dashParts.size == 3 && dashParts[0].length == 4) {
            val y = dashParts[0].toIntOrNull()
            val m = dashParts[1].toIntOrNull()
            val d = dashParts[2].toIntOrNull()
            if (y != null && m != null && d != null && CalendarDay.isValid(y, m, d)) {
                return CalendarDay(y, m, d)
            }
        }
        if (dashParts.size == 2) {
            val m = dashParts[0].toIntOrNull()
            val d = dashParts[1].toIntOrNull()
            if (m != null && d != null) return resolveMonthDay(m, d, today)
        }

        val monthIdx = word.indexOf('月')
        if (monthIdx > 0) {
            val mStr = word.substring(0, monthIdx)
            var dStr = word.substring(monthIdx + 1)
            if (dStr.endsWith("日") || dStr.endsWith("号")) dStr = dStr.dropLast(1)
            val m = mStr.toIntOrNull()
            val d = dStr.toIntOrNull()
            if (m != null && d != null) return resolveMonthDay(m, d, today)
        }

        return null
    }

    private fun nextWeekday(target: Int, weeksAhead: Int, today: CalendarDay): CalendarDay {
        val current = today.isoWeekday
        val diff = if (weeksAhead == 0) (target - current + 7) % 7 else (target - current) + 7 * weeksAhead
        return today.addingDays(diff)
    }

    private fun resolveMonthDay(month: Int, day: Int, today: CalendarDay): CalendarDay? {
        if (CalendarDay.isValid(today.year, month, day)) {
            val thisYear = CalendarDay(today.year, month, day)
            if (thisYear >= today) return thisYear
        }
        if (CalendarDay.isValid(today.year + 1, month, day)) {
            return CalendarDay(today.year + 1, month, day)
        }
        return null
    }

    private fun parseChineseWeekday(s: String): Int? = when (s) {
        "一" -> 1
        "二" -> 2
        "三" -> 3
        "四" -> 4
        "五" -> 5
        "六" -> 6
        "日", "天" -> 7
        else -> null
    }

    private fun parseSmallNumber(s: String): Int? {
        s.toIntOrNull()?.let { return it }
        return when (s) {
            "一" -> 1
            "二", "两" -> 2
            "三" -> 3
            "四" -> 4
            "五" -> 5
            "六" -> 6
            "七" -> 7
            "八" -> 8
            "九" -> 9
            "十" -> 10
            "半" -> null
            else -> if (s.startsWith("十") && s.length == 2) parseSmallNumber(s.drop(1))?.let { 10 + it } else null
        }
    }

    fun group(day: CalendarDay?, at: String? = null, now: Templates.Moment): Bucket {
        if (day == null) return Bucket.None
        if (day < now.day) return Bucket.Over
        if (day > now.day) return Bucket.Later
        if (at != null) {
            val nowTime = "%02d:%02d".format(Locale.US, now.hour, now.minute)
            if (at < nowTime) return Bucket.Over
        }
        return Bucket.Today
    }

    fun setDate(taskText: String, day: CalendarDay?, at: String? = null): String? {
        val breakIdx = taskText.indexOfFirst { it == '\n' || it == '\r' }.let { if (it < 0) taskText.length else it }
        val firstLine = taskText.substring(0, breakIdx)
        val rest = taskText.substring(breakIdx)
        val parsed = parse(firstLine)

        if (day == null) {
            val range = parsed.tokenRange ?: return null
            var start = range.start
            val end = range.end
            val spaceBefore = start > 0 && firstLine[start - 1] == ' '
            val spaceAfter = end < firstLine.length && firstLine[end] == ' '
            val updatedFirst = when {
                spaceBefore && spaceAfter -> firstLine.substring(0, start) + firstLine.substring(end + 1)
                spaceBefore -> {
                    start--
                    firstLine.substring(0, start) + firstLine.substring(end)
                }
                else -> firstLine.substring(0, start) + firstLine.substring(end)
            }
            return updatedFirst + rest
        }

        val newToken = if (at != null) "@${day.formatted} $at" else "@${day.formatted}"
        val range = parsed.tokenRange
        if (range != null) {
            val updated = firstLine.substring(0, range.start) + newToken + firstLine.substring(range.end) + rest
            return updated.takeIf { it != taskText }
        }

        var insertAt = firstLine.length
        while (insertAt > 0 && firstLine[insertAt - 1] == ' ') insertAt--
        val needsLeadSpace = insertAt > 0 && firstLine[insertAt - 1] != ' '
        val sb = StringBuilder(firstLine.length + newToken.length + rest.length + 1)
        sb.append(firstLine, 0, insertAt)
        if (needsLeadSpace) sb.append(' ')
        sb.append(newToken)
        sb.append(firstLine, insertAt, firstLine.length)
        sb.append(rest)
        return sb.toString()
    }

    private fun findTaskBodyStart(line: String): Int {
        var i = 0
        while (i < line.length && (line[i] == ' ' || line[i] == '\t' || line[i] == '>')) i++
        if (i < line.length && (line[i] == '-' || line[i] == '*' || line[i] == '+')) {
            var p = i + 1
            while (p < line.length && line[p] == ' ') p++
            if (p + 2 < line.length && line[p] == '[' && line[p + 2] == ']') {
                var after = p + 3
                while (after < line.length && line[after] == ' ') after++
                return after
            }
        }
        return 0
    }

    private fun inlineCodeRanges(line: String): List<Span> {
        val ranges = ArrayList<Span>()
        var i = 0
        while (i < line.length) {
            if (line[i] == '\\') {
                i += 2
                continue
            }
            if (line[i] == '`') {
                var ticks = 1
                while (i + ticks < line.length && line[i + ticks] == '`') ticks++
                var close = i + ticks
                var found = -1
                while (close < line.length) {
                    if (line[close] == '`') {
                        var run = 1
                        while (close + run < line.length && line[close + run] == '`') run++
                        if (run == ticks) {
                            found = close + run
                            break
                        }
                        close += run
                    } else {
                        close++
                    }
                }
                if (found >= 0) {
                    ranges.add(Span(i, found))
                    i = found
                    continue
                }
                i += ticks
                continue
            }
            i++
        }
        return ranges
    }

    private fun isWhitespaceChar(ch: Char): Boolean = ch == ' ' || ch == '\t'

    private fun isWordOrHan(ch: Char): Boolean {
        val u = ch.code
        if (u in 0x30..0x39 || u in 0x41..0x5A || u in 0x61..0x7A || u == 0x5F) return true
        return u in 0x3400..0x4DBF || u in 0x4E00..0x9FFF || u in 0xF900..0xFAFF
    }
}
