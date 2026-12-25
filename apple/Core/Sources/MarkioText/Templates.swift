import Foundation

/// 模板展开：`{{title}}`、`{{date}}`、`{{date:...}}`、`{{time}}`、`{{weekday}}`、`{{yesterday}}`、`{{tomorrow}}`、`{{folder}}`、`{{cursor}}`。
/// 规则和用例在 `dialect/template.json`。
public enum Templates {
    public struct Moment: Equatable, Sendable {
        public var day: CalendarDay
        public var hour: Int
        public var minute: Int
        public var second: Int

        public init(day: CalendarDay, hour: Int = 0, minute: Int = 0, second: Int = 0) {
            (self.day, self.hour, self.minute, self.second) = (day, hour, minute, second)
        }

        public static func parse(_ iso: String) -> Moment? {
            let trimmed = iso.trimmingCharacters(in: .whitespaces)
            let parts = trimmed.split(separator: "T", maxSplits: 1)
            guard let d = CalendarDay.parse(String(parts[0])) else { return nil }
            if parts.count == 1 { return Moment(day: d) }
            let timeCols = parts[1].split(separator: ":")
            guard timeCols.count >= 2,
                  let h = Int(timeCols[0]), (0...23).contains(h),
                  let m = Int(timeCols[1]), (0...59).contains(m)
            else { return nil }
            let s = timeCols.count >= 3 ? (Int(timeCols[2].prefix { $0.isNumber }) ?? 0) : 0
            return Moment(day: d, hour: h, minute: m, second: min(59, max(0, s)))
        }

        public static func from(_ date: Date, calendar: Calendar = .current) -> Moment {
            let c = calendar.dateComponents([.year, .month, .day, .hour, .minute, .second], from: date)
            let day = CalendarDay(year: c.year ?? 2026, month: c.month ?? 1, day: c.day ?? 1)
            return Moment(day: day, hour: c.hour ?? 0, minute: c.minute ?? 0, second: c.second ?? 0)
        }
    }

    public struct Expanded: Equatable, Sendable {
        public var text: String
        /// 第一个 `{{cursor}}` 在展开后文字里的 UTF-16 位置；没有 `{{cursor}}` 时为 `nil`（调用方停在文末）。
        public var cursor: Int?

        public init(text: String, cursor: Int?) {
            (self.text, self.cursor) = (text, cursor)
        }
    }

    public static func expand(_ template: String, title: String, folder: String, now: Moment) -> Expanded {
        let units = Array(template.utf16)
        let mathRanges = findMathAndCodeSpans(units)
        func isProtected(_ pos: Int) -> Range<Int>? {
            mathRanges.first { pos >= $0.lowerBound && pos < $0.upperBound }
        }

        var out: [UInt16] = []
        out.reserveCapacity(units.count + 32)
        var cursorOffset: Int?
        var i = 0

        while i < units.count {
            if let skip = isProtected(i) {
                out += units[i..<skip.upperBound]
                i = skip.upperBound
                continue
            }
            // `\{{...}}` -> 去掉反斜杠，保留字面 `{{...}}`
            if units[i] == 0x5C, i + 2 < units.count, units[i + 1] == 0x7B, units[i + 2] == 0x7B {
                out.append(0x7B)
                out.append(0x7B)
                i += 3
                continue
            }
            if units[i] == 0x7B, i + 1 < units.count, units[i + 1] == 0x7B {
                if let close = findClosingBraces(units, from: i + 2) {
                    let rawExpr = String(decoding: units[(i + 2)..<close], as: UTF16.self)
                    let expr = rawExpr.trimmingCharacters(in: .whitespaces)
                    if expr.lowercased() == "cursor" {
                        if cursorOffset == nil { cursorOffset = out.count }
                        i = close + 2
                        continue
                    }
                    if let evaluated = evaluate(expr, title: title, folder: folder, now: now) {
                        out += evaluated.utf16
                        i = close + 2
                        continue
                    }
                }
            }
            out.append(units[i])
            i += 1
        }

        return Expanded(text: String(decoding: out, as: UTF16.self), cursor: cursorOffset)
    }

    private static func findClosingBraces(_ units: [UInt16], from start: Int) -> Int? {
        var p = start
        while p + 1 < units.count {
            if units[p] == 0x0A || units[p] == 0x0D { return nil }
            if units[p] == 0x7D && units[p + 1] == 0x7D { return p }
            p += 1
        }
        return nil
    }

    private static func evaluate(_ expr: String, title: String, folder: String, now: Moment) -> String? {
        if expr.isEmpty { return nil }
        let lower = expr.lowercased()
        switch lower {
        case "title": return title
        case "folder": return folder
        case "date": return now.day.formatted
        case "time": return String(format: "%02d:%02d", now.hour, now.minute)
        case "weekday": return fullWeekday(now.day.isoWeekday)
        case "yesterday": return now.day.addingDays(-1).formatted
        case "tomorrow": return now.day.addingDays(1).formatted
        default: break
        }
        if let colon = expr.firstIndex(of: ":") {
            let head = expr[..<colon].trimmingCharacters(in: .whitespaces).lowercased()
            if head == "date" {
                let pattern = String(expr[expr.index(after: colon)...]).trimmingCharacters(in: .whitespaces)
                return formatMoment(now, pattern: pattern)
            }
        }
        return nil
    }

    public static func formatMoment(_ now: Moment, pattern: String) -> String {
        let chars = Array(pattern)
        var out = ""
        var i = 0
        let (isoYear, isoWeek) = now.day.isoWeek

        while i < chars.count {
            if chars[i] == "[" {
                if let close = chars[(i + 1)...].firstIndex(of: "]") {
                    out += String(chars[(i + 1)..<close])
                    i = close + 1
                    continue
                }
            }
            if matchToken(chars, at: i, "YYYY") {
                out += String(format: "%04d", now.day.year); i += 4
            } else if matchToken(chars, at: i, "GGGG") {
                out += String(format: "%04d", isoYear); i += 4
            } else if matchToken(chars, at: i, "dddd") {
                out += fullWeekday(now.day.isoWeekday); i += 4
            } else if matchToken(chars, at: i, "ddd") {
                out += shortWeekday(now.day.isoWeekday); i += 3
            } else if matchToken(chars, at: i, "YY") {
                out += String(format: "%02d", abs(now.day.year) % 100); i += 2
            } else if matchToken(chars, at: i, "MM") {
                out += String(format: "%02d", now.day.month); i += 2
            } else if matchToken(chars, at: i, "DD") {
                out += String(format: "%02d", now.day.day); i += 2
            } else if matchToken(chars, at: i, "WW") {
                out += String(format: "%02d", isoWeek); i += 2
            } else if matchToken(chars, at: i, "HH") {
                out += String(format: "%02d", now.hour); i += 2
            } else if matchToken(chars, at: i, "mm") {
                out += String(format: "%02d", now.minute); i += 2
            } else if matchToken(chars, at: i, "ss") {
                out += String(format: "%02d", now.second); i += 2
            } else if chars[i] == "M" {
                out += String(now.day.month); i += 1
            } else if chars[i] == "D" {
                out += String(now.day.day); i += 1
            } else if chars[i] == "W" {
                out += String(isoWeek); i += 1
            } else if chars[i] == "Q" {
                out += String((now.day.month - 1) / 3 + 1); i += 1
            } else if chars[i] == "H" {
                out += String(now.hour); i += 1
            } else if chars[i] == "m" {
                out += String(now.minute); i += 1
            } else if chars[i] == "s" {
                out += String(now.second); i += 1
            } else {
                out.append(chars[i])
                i += 1
            }
        }
        return out
    }

    private static func matchToken(_ chars: [Character], at index: Int, _ token: String) -> Bool {
        let t = Array(token)
        guard index + t.count <= chars.count else { return false }
        for k in 0..<t.count where chars[index + k] != t[k] { return false }
        return true
    }

    private static func fullWeekday(_ iso: Int) -> String {
        switch iso {
        case 1: "星期一"
        case 2: "星期二"
        case 3: "星期三"
        case 4: "星期四"
        case 5: "星期五"
        case 6: "星期六"
        default: "星期日"
        }
    }

    private static func shortWeekday(_ iso: Int) -> String {
        switch iso {
        case 1: "周一"
        case 2: "周二"
        case 3: "周三"
        case 4: "周四"
        case 5: "周五"
        case 6: "周六"
        default: "周日"
        }
    }

    /// 公式（`$x^{{2}}$`）里的双花括号不作模板展开。
    private static func findMathAndCodeSpans(_ units: [UInt16]) -> [Range<Int>] {
        var ranges: [Range<Int>] = []
        var i = 0
        while i < units.count {
            let u = units[i]
            if u == 0x5C { i += 2; continue }
            if u == 0x24 { // '$'
                let double = (i + 1 < units.count && units[i + 1] == 0x24)
                let step = double ? 2 : 1
                var close = i + step
                var found: Int?
                while close < units.count && (double || (units[close] != 0x0A && units[close] != 0x0D)) {
                    if units[close] == 0x5C { close += 2; continue }
                    if units[close] == 0x24 {
                        if double {
                            if close + 1 < units.count && units[close + 1] == 0x24 { found = close + 2; break }
                        } else {
                            found = close + 1; break
                        }
                    }
                    close += 1
                }
                if let end = found {
                    ranges.append(i..<end)
                    i = end
                    continue
                }
            }
            i += 1
        }
        return ranges
    }
}
