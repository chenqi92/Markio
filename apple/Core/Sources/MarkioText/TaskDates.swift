import Foundation

/// 待办里的日子与提醒时间：解析、打 `@` 自然语言补全、按“过了/今天/以后/没定”分组，以及最小改动写回。
/// 规则和用例在 `dialect/dates.json`。
public enum TaskDates {
    public enum Bucket: String, Equatable, Sendable, CaseIterable {
        case over
        case today
        case later
        case none
    }

    public struct ParsedTask: Equatable, Sendable {
        public var day: CalendarDay?
        /// `"HH:mm"`（24 小时制），没写钟点时为 `nil`。
        public var at: String?
        /// 去掉日子标记后给人看的文字。
        public var show: String
        /// 原文（传入的那一段文字）里日子标记占的 UTF-16 范围。
        public var tokenRange: Range<Int>?

        public init(day: CalendarDay?, at: String?, show: String, tokenRange: Range<Int>?) {
            (self.day, self.at, self.show, self.tokenRange) = (day, at, show, tokenRange)
        }
    }

    // MARK: 1. 从待办行里认出日子和钟点

    public static func parse(_ lineText: String) -> ParsedTask {
        let units = Array(lineText.utf16)
        let bodyStart = findTaskBodyStart(units)
        let bodyUnits = Array(units[bodyStart...])
        // 去掉末尾换行供 show 计算
        var bodyEnd = bodyUnits.count
        while bodyEnd > 0 && (bodyUnits[bodyEnd - 1] == 0x0A || bodyUnits[bodyEnd - 1] == 0x0D) { bodyEnd -= 1 }
        let cleanBodyUnits = Array(bodyUnits[0..<bodyEnd])
        let codeSpans = inlineCodeRanges(cleanBodyUnits)

        func inCode(_ pos: Int) -> Bool {
            codeSpans.contains { pos >= $0.lowerBound && pos < $0.upperBound }
        }

        var i = 0
        while i < cleanBodyUnits.count {
            if inCode(i) { i += 1; continue }

            // 1) `@YYYY-MM-DD`
            if cleanBodyUnits[i] == 0x40 { // '@'
                let validLead = i == 0 || isWhitespaceUnit(cleanBodyUnits[i - 1])
                if validLead, let hit = matchDateAndOptionalTime(cleanBodyUnits, markerStart: i, dateStart: i + 1) {
                    return buildParsed(cleanBodyUnits, bodyOffset: bodyStart, hit: hit)
                }
            }

            // 2) `📅 YYYY-MM-DD`（📅 = U+1F4C5 -> D83D DCC5）
            if i + 1 < cleanBodyUnits.count, cleanBodyUnits[i] == 0xD83D, cleanBodyUnits[i + 1] == 0xDCC5 {
                let validLead = i == 0 || isWhitespaceUnit(cleanBodyUnits[i - 1])
                var p = i + 2
                while p < cleanBodyUnits.count && cleanBodyUnits[p] == 0x20 { p += 1 }
                if validLead, let hit = matchDateAndOptionalTime(cleanBodyUnits, markerStart: i, dateStart: p) {
                    return buildParsed(cleanBodyUnits, bodyOffset: bodyStart, hit: hit)
                }
            }
            i += 1
        }

        let plain = String(decoding: cleanBodyUnits, as: UTF16.self).trimmingCharacters(in: .whitespaces)
        return ParsedTask(day: nil, at: nil, show: plain, tokenRange: nil)
    }

    private struct TokenHit {
        var range: Range<Int>
        var day: CalendarDay
        var at: String?
    }

    private static func matchDateAndOptionalTime(_ units: [UInt16], markerStart: Int, dateStart: Int) -> TokenHit? {
        // YYYY-MM-DD 固定 10 个 ASCII 字符
        guard dateStart + 10 <= units.count else { return nil }
        guard units[dateStart + 4] == 0x2D, units[dateStart + 7] == 0x2D else { return nil }
        for k in [0, 1, 2, 3, 5, 6, 8, 9] {
            guard units[dateStart + k] >= 0x30 && units[dateStart + k] <= 0x39 else { return nil }
        }
        let dateStr = String(decoding: units[dateStart..<(dateStart + 10)], as: UTF16.self)
        guard let day = CalendarDay.parse(dateStr) else { return nil }

        let afterDate = dateStart + 10
        if afterDate < units.count {
            guard isValidBoundaryAfterToken(units, at: afterDate) else { return nil }
        }

        // 可选的 ` HH:mm`
        var end = afterDate
        var parsedTime: String?
        if afterDate < units.count && units[afterDate] == 0x20 {
            var timeStart = afterDate
            while timeStart < units.count && units[timeStart] == 0x20 { timeStart += 1 }
            if timeStart + 5 <= units.count,
               isAsciiDigit(units[timeStart]), isAsciiDigit(units[timeStart + 1]),
               units[timeStart + 2] == 0x3A,
               isAsciiDigit(units[timeStart + 3]), isAsciiDigit(units[timeStart + 4]) {
                let afterTime = timeStart + 5
                if afterTime == units.count || isValidBoundaryAfterToken(units, at: afterTime) {
                    let hh = Int(units[timeStart] - 0x30) * 10 + Int(units[timeStart + 1] - 0x30)
                    let mm = Int(units[timeStart + 3] - 0x30) * 10 + Int(units[timeStart + 4] - 0x30)
                    if (0...23).contains(hh) && (0...59).contains(mm) {
                        parsedTime = String(format: "%02d:%02d", hh, mm)
                        end = afterTime
                    }
                }
            }
        }

        return TokenHit(range: markerStart..<end, day: day, at: parsedTime)
    }

    private static func isValidBoundaryAfterToken(_ units: [UInt16], at index: Int) -> Bool {
        if index >= units.count { return true }
        let u = units[index]
        if isWhitespaceUnit(u) { return true }
        // `.example` 域名后缀或紧挨着汉字/字母/数字都不算
        if u == 0x2E, index + 1 < units.count, isWordOrHan(units, at: index + 1) { return false }
        if isWordOrHan(units, at: index) { return false }
        return true
    }

    private static func buildParsed(_ bodyUnits: [UInt16], bodyOffset: Int, hit: TokenHit) -> ParsedTask {
        var cutStart = hit.range.lowerBound
        var cutEnd = hit.range.upperBound
        let hasSpaceBefore = cutStart > 0 && bodyUnits[cutStart - 1] == 0x20
        let hasSpaceAfter = cutEnd < bodyUnits.count && bodyUnits[cutEnd] == 0x20

        var showUnits: [UInt16] = []
        if hasSpaceBefore && hasSpaceAfter {
            // 两边都有空格：合并成一个空格
            showUnits += bodyUnits[0..<cutStart]
            showUnits += bodyUnits[(cutEnd + 1)...]
        } else if hasSpaceBefore && cutEnd < bodyUnits.count && !isWordOrHan(bodyUnits, at: cutEnd) {
            // 后面紧跟标点（如 `@2026-12-25，别忘了`）：把前面的空格一起吃掉
            cutStart -= 1
            showUnits += bodyUnits[0..<cutStart]
            showUnits += bodyUnits[cutEnd...]
        } else {
            showUnits += bodyUnits[0..<cutStart]
            showUnits += bodyUnits[cutEnd...]
        }
        let show = String(decoding: showUnits, as: UTF16.self).trimmingCharacters(in: .whitespaces)
        let fullRange = (bodyOffset + hit.range.lowerBound)..<(bodyOffset + hit.range.upperBound)
        return ParsedTask(day: hit.day, at: hit.at, show: show, tokenRange: fullRange)
    }

    // MARK: 2. 打 `@` 后面的词换成 `@YYYY-MM-DD[ HH:mm]`

    public static func complete(_ rawWord: String, now: Templates.Moment) -> String? {
        let word = rawWord.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !word.isEmpty else { return nil }

        let (datePart, timeSuffix, hadInvalidTime) = splitTrailingTime(word)
        if hadInvalidTime { return nil }
        guard let resolvedDay = resolveDateWord(datePart, today: now.day) else { return nil }
        if let timeSuffix {
            return "@\(resolvedDay.formatted) \(timeSuffix)"
        }
        return "@\(resolvedDay.formatted)"
    }

    private static func splitTrailingTime(_ input: String) -> (dateWord: String, time: String?, invalidTime: Bool) {
        let trimmed = input.trimmingCharacters(in: .whitespaces)

        // 1) 末尾带空格 + `HH:mm`（如 `明天 21:05`）
        if let spaceIdx = trimmed.lastIndex(of: " ") {
            let tail = String(trimmed[trimmed.index(after: spaceIdx)...])
            let cols = tail.split(separator: ":")
            if cols.count == 2, let h = Int(cols[0]), let m = Int(cols[1]) {
                guard (0...23).contains(h), (0...59).contains(m) else { return (trimmed, nil, true) }
                let head = String(trimmed[..<spaceIdx]).trimmingCharacters(in: .whitespaces)
                if !head.isEmpty {
                    return (head, String(format: "%02d:%02d", h, m), false)
                }
            }
        }

        // 2) 中文钟点后缀：`[凌晨|早上|上午|中午|下午|傍晚|晚上]?\d+点(半|\d+分?)?`
        let pattern = #"^(.*?)(凌晨|早上|上午|中午|下午|傍晚|晚上)?(\d{1,2})点(?:(半)|(\d{1,2})分?)?$"#
        if let regex = try? NSRegularExpression(pattern: pattern),
           let match = regex.firstMatch(in: trimmed, range: NSRange(trimmed.startIndex..., in: trimmed)),
           let headRange = Range(match.range(at: 1), in: trimmed),
           let hourRange = Range(match.range(at: 3), in: trimmed),
           let rawHour = Int(trimmed[hourRange]) {
            let head = String(trimmed[headRange]).trimmingCharacters(in: .whitespaces)
            if !head.isEmpty {
                let period = Range(match.range(at: 2), in: trimmed).map { String(trimmed[$0]) }
                let isHalf = match.range(at: 4).location != NSNotFound
                let explicitMin = Range(match.range(at: 5), in: trimmed).flatMap { Int(trimmed[$0]) }
                let minute = isHalf ? 30 : (explicitMin ?? 0)
                guard (0...59).contains(minute) else { return (trimmed, nil, true) }

                var hour = rawHour
                switch period {
                case "下午", "傍晚":
                    if rawHour >= 1 && rawHour <= 11 { hour = rawHour + 12 }
                    else if rawHour == 12 { hour = 12 }
                    else { return (trimmed, nil, true) }
                case "晚上":
                    // `晚上12点` 有歧义，按用例拒绝
                    if rawHour >= 1 && rawHour <= 11 { hour = rawHour + 12 }
                    else { return (trimmed, nil, true) }
                case "中午":
                    if rawHour == 12 { hour = 12 }
                    else if rawHour >= 1 && rawHour <= 2 { hour = rawHour + 12 }
                    else if rawHour == 11 { hour = 11 }
                    else { return (trimmed, nil, true) }
                case "凌晨", "早上", "上午":
                    if rawHour < 0 || rawHour > 12 || (period == "凌晨" && rawHour == 12) { return (trimmed, nil, true) }
                case nil:
                    if !(0...23).contains(rawHour) { return (trimmed, nil, true) }
                default:
                    break
                }
                guard (0...23).contains(hour) else { return (trimmed, nil, true) }
                return (head, String(format: "%02d:%02d", hour, minute), false)
            }
        }

        return (trimmed, nil, false)
    }

    private static func resolveDateWord(_ word: String, today: CalendarDay) -> CalendarDay? {
        let lower = word.lowercased()
        switch lower {
        case "今天", "today": return today
        case "明天", "tomorrow": return today.addingDays(1)
        case "后天": return today.addingDays(2)
        case "大后天": return today.addingDays(3)
        case "昨天", "yesterday": return today.addingDays(-1)
        case "月底":
            return CalendarDay(year: today.year, month: today.month, day: CalendarDay.daysInMonth(year: today.year, month: today.month))
        case "mon", "monday": return nextWeekday(target: 1, weeksAhead: 0, today: today)
        case "tue", "tues", "tuesday": return nextWeekday(target: 2, weeksAhead: 0, today: today)
        case "wed", "wednesday": return nextWeekday(target: 3, weeksAhead: 0, today: today)
        case "thu", "thur", "thurs", "thursday": return nextWeekday(target: 4, weeksAhead: 0, today: today)
        case "fri", "friday": return nextWeekday(target: 5, weeksAhead: 0, today: today)
        case "sat", "saturday": return nextWeekday(target: 6, weeksAhead: 0, today: today)
        case "sun", "sunday": return nextWeekday(target: 7, weeksAhead: 0, today: today)
        default: break
        }

        // `[下]*(周|星期)[一二三四五六日天]`
        var rest = word[...]
        var nextCount = 0
        while rest.hasPrefix("下") {
            nextCount += 1
            rest = rest.dropFirst()
        }
        if rest.hasPrefix("周") || rest.hasPrefix("星期") {
            let tail = rest.hasPrefix("星期") ? String(rest.dropFirst(2)) : String(rest.dropFirst(1))
            if let wd = parseChineseWeekday(tail) {
                return nextWeekday(target: wd, weeksAhead: nextCount, today: today)
            }
        }

        // `<N>(天|日|周|星期|个月|月)后`
        if word.hasSuffix("后") {
            let core = String(word.dropLast())
            for (unit, kind) in [("个月", "m"), ("星期", "w"), ("天", "d"), ("日", "d"), ("周", "w"), ("月", "m")] {
                if core.hasSuffix(unit) {
                    let numStr = String(core.dropLast(unit.count)).trimmingCharacters(in: .whitespaces)
                    if let n = parseSmallNumber(numStr), n >= 0 {
                        switch kind {
                        case "d": return today.addingDays(n)
                        case "w": return today.addingDays(n * 7)
                        case "m": return today.addingMonths(n)
                        default: break
                        }
                    }
                }
            }
        }

        // `YYYY-M-D` / `YYYY-MM-DD`
        let dashParts = word.split(separator: "-", omittingEmptySubsequences: false)
        if dashParts.count == 3, let y = Int(dashParts[0]), dashParts[0].count == 4,
           let m = Int(dashParts[1]), let d = Int(dashParts[2]),
           CalendarDay.isValid(year: y, month: m, day: d) {
            return CalendarDay(year: y, month: m, day: d)
        }

        // `M-D`
        if dashParts.count == 2, let m = Int(dashParts[0]), let d = Int(dashParts[1]) {
            return resolveMonthDay(month: m, day: d, today: today)
        }

        // `M月D(日|号)?`
        if let monthIdx = word.firstIndex(of: "月") {
            let mStr = String(word[..<monthIdx])
            var dStr = String(word[word.index(after: monthIdx)...])
            if dStr.hasSuffix("日") || dStr.hasSuffix("号") { dStr.removeLast() }
            if let m = Int(mStr), let d = Int(dStr) {
                return resolveMonthDay(month: m, day: d, today: today)
            }
        }

        return nil
    }

    private static func nextWeekday(target: Int, weeksAhead: Int, today: CalendarDay) -> CalendarDay {
        let current = today.isoWeekday
        if weeksAhead == 0 {
            let diff = (target - current + 7) % 7
            return today.addingDays(diff)
        }
        let diff = (target - current) + 7 * weeksAhead
        return today.addingDays(diff)
    }

    private static func resolveMonthDay(month: Int, day: Int, today: CalendarDay) -> CalendarDay? {
        if CalendarDay.isValid(year: today.year, month: month, day: day) {
            let thisYear = CalendarDay(year: today.year, month: month, day: day)
            if thisYear >= today { return thisYear }
        }
        if CalendarDay.isValid(year: today.year + 1, month: month, day: day) {
            return CalendarDay(year: today.year + 1, month: month, day: day)
        }
        return nil
    }

    private static func parseChineseWeekday(_ s: String) -> Int? {
        switch s {
        case "一": 1
        case "二": 2
        case "三": 3
        case "四": 4
        case "五": 5
        case "六": 6
        case "日", "天": 7
        default: nil
        }
    }

    private static func parseSmallNumber(_ s: String) -> Int? {
        if let n = Int(s) { return n }
        switch s {
        case "一": return 1
        case "二", "两": return 2
        case "三": return 3
        case "四": return 4
        case "五": return 5
        case "六": return 6
        case "七": return 7
        case "八": return 8
        case "九": return 9
        case "十": return 10
        case "半": return nil
        default:
            if s.hasPrefix("十"), s.count == 2, let tail = parseSmallNumber(String(s.dropFirst())) {
                return 10 + tail
            }
            return nil
        }
    }

    // MARK: 3. 分组（过了 / 今天 / 以后 / 没定）

    public static func group(day: CalendarDay?, at: String? = nil, now: Templates.Moment) -> Bucket {
        guard let day else { return .none }
        if day < now.day { return .over }
        if day > now.day { return .later }
        if let at {
            let nowTime = String(format: "%02d:%02d", now.hour, now.minute)
            if at < nowTime { return .over }
        }
        return .today
    }

    // MARK: 4. 给一条待办换日子或去掉日子（最小改动）

    public static func setDate(in taskText: String, day: CalendarDay?, at: String? = nil) -> String? {
        let firstLineBreak = taskText.firstIndex(where: { $0 == "\n" || $0 == "\r" }) ?? taskText.endIndex
        let firstLine = String(taskText[..<firstLineBreak])
        let rest = String(taskText[firstLineBreak...])

        let parsed = parse(firstLine)
        let units = Array(firstLine.utf16)

        guard let day else {
            // 去掉日子
            guard let range = parsed.tokenRange else { return nil }
            var start = range.lowerBound
            let end = range.upperBound
            let spaceBefore = start > 0 && units[start - 1] == 0x20
            let spaceAfter = end < units.count && units[end] == 0x20
            var out: [UInt16] = []
            if spaceBefore && spaceAfter {
                out += units[0..<start]
                out += units[(end + 1)...]
            } else if spaceBefore {
                start -= 1
                out += units[0..<start]
                out += units[end...]
            } else {
                out += units[0..<start]
                out += units[end...]
            }
            return String(decoding: out, as: UTF16.self) + rest
        }

        let newToken = at.map { "@\(day.formatted) \($0)" } ?? "@\(day.formatted)"
        if let range = parsed.tokenRange {
            var out: [UInt16] = []
            out += units[0..<range.lowerBound]
            out += newToken.utf16
            out += units[range.upperBound...]
            let updated = String(decoding: out, as: UTF16.self) + rest
            return updated == taskText ? nil : updated
        }

        // 原来没有日子：插在第一行末尾硬换行（两个及以上空格）之前
        var insertAt = units.count
        while insertAt > 0 && units[insertAt - 1] == 0x20 { insertAt -= 1 }
        let needsLeadSpace = insertAt > 0 && units[insertAt - 1] != 0x20
        var out: [UInt16] = []
        out += units[0..<insertAt]
        if needsLeadSpace { out.append(0x20) }
        out += newToken.utf16
        out += units[insertAt...]
        return String(decoding: out, as: UTF16.self) + rest
    }

    // MARK: 辅助

    private static func findTaskBodyStart(_ units: [UInt16]) -> Int {
        var i = 0
        while i < units.count && (units[i] == 0x20 || units[i] == 0x09 || units[i] == 0x3E) { i += 1 }
        if i < units.count && (units[i] == 0x2D || units[i] == 0x2A || units[i] == 0x2B) {
            var p = i + 1
            while p < units.count && units[p] == 0x20 { p += 1 }
            if p + 2 < units.count, units[p] == 0x5B, units[p + 2] == 0x5D {
                var after = p + 3
                while after < units.count && units[after] == 0x20 { after += 1 }
                return after
            }
        }
        return 0
    }

    private static func inlineCodeRanges(_ units: [UInt16]) -> [Range<Int>] {
        var ranges: [Range<Int>] = []
        var i = 0
        while i < units.count {
            if units[i] == 0x5C { i += 2; continue }
            if units[i] == 0x60 {
                var ticks = 1
                while i + ticks < units.count && units[i + ticks] == 0x60 { ticks += 1 }
                var close = i + ticks
                var found: Int?
                while close < units.count {
                    if units[close] == 0x60 {
                        var run = 1
                        while close + run < units.count && units[close + run] == 0x60 { run += 1 }
                        if run == ticks { found = close + run; break }
                        close += run
                    } else {
                        close += 1
                    }
                }
                if let end = found { ranges.append(i..<end); i = end; continue }
                i += ticks
                continue
            }
            i += 1
        }
        return ranges
    }

    private static func isAsciiDigit(_ u: UInt16) -> Bool { u >= 0x30 && u <= 0x39 }

    private static func isWhitespaceUnit(_ u: UInt16) -> Bool { u == 0x20 || u == 0x09 }

    private static func isWordOrHan(_ units: [UInt16], at index: Int) -> Bool {
        guard index < units.count else { return false }
        let u = units[index]
        if (0x30...0x39).contains(u) || (0x41...0x5A).contains(u) || (0x61...0x7A).contains(u) || u == 0x5F {
            return true
        }
        if (0x3400...0x4DBF).contains(u) || (0x4E00...0x9FFF).contains(u) || (0xF900...0xFAFF).contains(u) {
            return true
        }
        return false
    }
}
