import Foundation

/// 按属性查：代码块写 ```` ```查询 ````，排成表、清单或看板。
/// 规则和用例在 `dialect/view.json`。
public enum PropQuery {
    public enum LayoutKind: String, Equatable, Sendable {
        case table = "表"
        case list = "清单"
        case board = "看板"
    }

    public struct DocEntry: Equatable, Sendable {
        public var path: String
        public var props: [String: FrontMatter.Value]

        public init(path: String, props: [String: FrontMatter.Value]) {
            (self.path, self.props) = (path, props)
        }
    }

    public struct BoardGroup: Equatable, Sendable {
        public var key: String
        public var paths: [String]

        public init(key: String, paths: [String]) {
            (self.key, self.paths) = (key, paths)
        }
    }

    public struct Evaluation: Equatable, Sendable {
        public var paths: [String]
        public var layout: LayoutKind
        public var columns: [String]
        public var groupBy: String?
        public var groups: [BoardGroup]
        /// 看不懂的那一行（从 1 数起）；全部看懂时为 `nil`。
        public var errorLine: Int?

        public init(
            paths: [String] = [],
            layout: LayoutKind = .table,
            columns: [String] = [],
            groupBy: String? = nil,
            groups: [BoardGroup] = [],
            errorLine: Int? = nil
        ) {
            self.paths = paths
            self.layout = layout
            self.columns = columns
            self.groupBy = groupBy
            self.groups = groups
            self.errorLine = errorLine
        }
    }

    public static func run(_ queryText: String, docs: [DocEntry], today: String) -> Evaluation {
        let todayYmd = CalendarDay.parse(today) ?? CalendarDay(year: 2026, month: 1, day: 1)
        var layout: LayoutKind = .table
        var columns: [String] = []
        var groupBy: String?
        var sortSpec: (key: String, descending: Bool)?
        var limit: Int?
        var filters: [Filter] = []

        let rawLines = queryText.replacingOccurrences(of: "\r\n", with: "\n").split(separator: "\n", omittingEmptySubsequences: false)
        for (idx, rawSub) in rawLines.enumerated() {
            let lineNo = idx + 1
            let trimmed = rawSub.trimmingCharacters(in: .whitespaces)
            if trimmed.isEmpty { continue }

            let clauses = splitByConjunction(trimmed)
            for clause in clauses {
                switch parseClause(clause, today: todayYmd) {
                case .layout(let k, let by):
                    layout = k
                    if let by { groupBy = by }
                case .columns(let cols):
                    layout = .table
                    columns = cols
                case .sort(let key, let desc):
                    sortSpec = (key, desc)
                case .limit(let n):
                    limit = n
                case .filter(let f):
                    filters.append(f)
                case .invalid:
                    return Evaluation(errorLine: lineNo)
                }
            }
        }

        var matched = docs.filter { doc in
            filters.allSatisfy { evaluateFilter($0, on: doc) }
        }

        if let (sortKey, desc) = sortSpec {
            matched.sort { a, b in
                let va = lookupValue(sortKey, in: a)
                let vb = lookupValue(sortKey, in: b)
                switch (va, vb) {
                case (nil, nil):
                    return compareDefaultPath(a.path, b.path)
                case (nil, _?):
                    return false // 没写的永远在最后
                case (_?, nil):
                    return true
                case (let lhs?, let rhs?):
                    let cmp = compareValues(lhs, rhs)
                    if cmp != 0 { return desc ? cmp > 0 : cmp < 0 }
                    return compareDefaultPath(a.path, b.path)
                }
            }
        } else {
            matched.sort { compareDefaultPath($0.path, $1.path) }
        }

        if let limit {
            matched = Array(matched.prefix(max(0, limit)))
        }

        let outPaths = matched.map(\.path)
        var groups: [BoardGroup] = []
        if layout == .board, let by = groupBy {
            var orderKeys: [String] = []
            var buckets: [String: [String]] = [:]
            var emptyBucket: [String] = []
            for doc in matched {
                let values = stringValues(of: lookupValue(by, in: doc))
                if values.isEmpty {
                    emptyBucket.append(doc.path)
                } else {
                    for v in values {
                        if buckets[v] == nil {
                            orderKeys.append(v)
                            buckets[v] = []
                        }
                        buckets[v]?.append(doc.path)
                    }
                }
            }
            for k in orderKeys {
                groups.append(BoardGroup(key: k, paths: buckets[k] ?? []))
            }
            if !emptyBucket.isEmpty {
                groups.append(BoardGroup(key: "", paths: emptyBucket))
            }
        }

        return Evaluation(paths: outPaths, layout: layout, columns: columns, groupBy: groupBy, groups: groups, errorLine: nil)
    }

    // MARK: 语法解析

    private enum Clause {
        case layout(LayoutKind, String?)
        case columns([String])
        case sort(String, Bool)
        case limit(Int)
        case filter(Filter)
        case invalid
    }

    private enum Op {
        case eq, neq, gt, gte, lt, lte, contains
    }

    private enum Filter {
        case fromFolder(String)
        case has(String)
        case missing(String)
        case compare(String, Op, String)
    }

    private static func splitByConjunction(_ line: String) -> [String] {
        // 按引号外的 ` 且 ` 切开同一行的多个条件
        var parts: [String] = []
        let chars = Array(line)
        var inQuote = false
        var start = 0
        var i = 0
        while i < chars.count {
            if chars[i] == "\"" {
                inQuote.toggle()
                i += 1
                continue
            }
            if !inQuote, chars[i] == "且" {
                let leftSpace = i > start && chars[i - 1].isWhitespace
                let rightSpace = i + 1 < chars.count && chars[i + 1].isWhitespace
                if leftSpace && rightSpace {
                    let piece = String(chars[start..<i]).trimmingCharacters(in: .whitespaces)
                    if !piece.isEmpty { parts.append(piece) }
                    start = i + 1
                }
            }
            i += 1
        }
        let tail = String(chars[start...]).trimmingCharacters(in: .whitespaces)
        if !tail.isEmpty { parts.append(tail) }
        return parts.isEmpty ? [line] : parts
    }

    private static func normalizeOperatorsOutsideQuotes(_ s: String) -> String {
        var out = ""
        var inQuote = false
        for ch in s {
            if ch == "\"" {
                inQuote.toggle()
                out.append(ch)
                continue
            }
            if inQuote {
                out.append(ch)
                continue
            }
            switch ch {
            case "＞": out.append(">")
            case "＜": out.append("<")
            case "＝": out.append("=")
            case "！": out.append("!")
            default: out.append(ch)
            }
        }
        return out
    }

    private static func tokenize(_ s: String) -> [String]? {
        var tokens: [String] = []
        let chars = Array(s)
        var i = 0
        while i < chars.count {
            while i < chars.count && chars[i].isWhitespace { i += 1 }
            if i >= chars.count { break }
            if chars[i] == "\"" {
                i += 1
                let start = i
                while i < chars.count && chars[i] != "\"" { i += 1 }
                guard i < chars.count else { return nil } // 未闭合引号
                tokens.append(String(chars[start..<i]))
                i += 1
            } else if isOpStart(chars, at: i) != nil {
                let op = isOpStart(chars, at: i)!
                tokens.append(op)
                i += op.count
            } else {
                let start = i
                while i < chars.count && !chars[i].isWhitespace && chars[i] != "\"" && isOpStart(chars, at: i) == nil {
                    i += 1
                }
                tokens.append(String(chars[start..<i]))
            }
        }
        return tokens
    }

    private static func isOpStart(_ chars: [Character], at i: Int) -> String? {
        if i + 1 < chars.count {
            let two = String([chars[i], chars[i + 1]])
            if two == ">=" || two == "<=" || two == "!=" { return two }
        }
        let one = chars[i]
        if one == "=" || one == ">" || one == "<" { return String(one) }
        return nil
    }

    private static func parseClause(_ raw: String, today: CalendarDay) -> Clause {
        let normalized = normalizeOperatorsOutsideQuotes(raw)
        guard let tokens = tokenize(normalized), !tokens.isEmpty else { return .invalid }

        switch tokens[0] {
        case "清单":
            return tokens.count == 1 ? .layout(.list, nil) : .invalid
        case "表":
            return tokens.count == 1 ? .layout(.table, nil) : .invalid
        case "看板":
            return tokens.count == 2 ? .layout(.board, tokens[1]) : .invalid
        case "列":
            let cols = Array(tokens.dropFirst())
            return !cols.isEmpty ? .columns(cols) : .invalid
        case "来自":
            guard tokens.count == 2 else { return .invalid }
            return .filter(.fromFolder(tokens[1].trimmingCharacters(in: CharacterSet(charactersIn: "/"))))
        case "没有":
            guard tokens.count == 2 else { return .invalid }
            return .filter(.missing(tokens[1]))
        case "排序":
            if tokens.count == 2 { return .sort(tokens[1], false) }
            if tokens.count == 3 && (tokens[2] == "倒" || tokens[2] == "降" || tokens[2].lowercased() == "desc") {
                return .sort(tokens[1], true)
            }
            return .invalid
        case "最多":
            guard tokens.count == 2, let n = Int(tokens[1]), n >= 0 else { return .invalid }
            return .limit(n)
        default:
            break
        }

        if tokens.count == 1 {
            let key = tokens[0]
            if ["=", "!=", ">", ">=", "<", "<=", "包含"].contains(key) { return .invalid }
            return .filter(.has(key))
        }

        guard tokens.count == 3 else { return .invalid }
        let (lhs, opToken, rhsRaw) = (tokens[0], tokens[1], tokens[2])
        if ["=", "!=", ">", ">=", "<", "<="].contains(rhsRaw) { return .invalid }
        let op: Op
        switch opToken {
        case "=": op = .eq
        case "!=": op = .neq
        case ">": op = .gt
        case ">=": op = .gte
        case "<": op = .lt
        case "<=": op = .lte
        case "包含": op = .contains
        default: return .invalid
        }
        let rhs = resolveRelativeDate(rhsRaw, today: today)
        return .filter(.compare(lhs, op, rhs))
    }

    private static func resolveRelativeDate(_ token: String, today: CalendarDay) -> String {
        if token == "今天" { return today.formatted }
        if token == "昨天" { return today.addingDays(-1).formatted }
        if token == "明天" { return today.addingDays(1).formatted }
        if token.hasPrefix("今天+") || token.hasPrefix("今天-") {
            let sign = token.dropFirst(2).first == "-" ? -1 : 1
            if let days = Int(token.dropFirst(3)) {
                return today.addingDays(sign * days).formatted
            }
        }
        return token
    }

    // MARK: 求值与排序

    private static func lookupValue(_ key: String, in doc: DocEntry) -> FrontMatter.Value? {
        if let direct = doc.props[key] { return direct }
        if key == "标签" {
            return doc.props["tags"] ?? doc.props["tag"]
        }
        let lower = key.lowercased()
        return doc.props.first { $0.key.lowercased() == lower }?.value
    }

    private static func hasNonEmptyValue(_ value: FrontMatter.Value?) -> Bool {
        guard let value else { return false }
        switch value {
        case .list(let items): return !items.isEmpty
        case .text(let s): return !s.isEmpty
        case .raw(let s): return !s.isEmpty
        case .bool, .number: return true
        }
    }

    private static func evaluateFilter(_ filter: Filter, on doc: DocEntry) -> Bool {
        switch filter {
        case .fromFolder(let folder):
            if folder.isEmpty { return true }
            return doc.path == folder || doc.path.hasPrefix(folder + "/")
        case .has(let key):
            return hasNonEmptyValue(lookupValue(key, in: doc))
        case .missing(let key):
            return !hasNonEmptyValue(lookupValue(key, in: doc))
        case .compare(let key, let op, let rhs):
            let val = lookupValue(key, in: doc)
            switch op {
            case .eq:
                guard let val else { return false }
                return matchesEqual(val, rhs: rhs)
            case .neq:
                guard let val else { return true }
                return !matchesEqual(val, rhs: rhs)
            case .contains:
                guard let val else { return false }
                return stringValues(of: val).contains { $0.localizedCaseInsensitiveContains(rhs) }
            case .gt, .gte, .lt, .lte:
                guard let val else { return false }
                guard let cmp = compareScalarToRhs(val, rhs: rhs) else { return false }
                return switch op {
                case .gt: cmp > 0
                case .gte: cmp >= 0
                case .lt: cmp < 0
                case .lte: cmp <= 0
                default: false
                }
            }
        }
    }

    private static func matchesEqual(_ val: FrontMatter.Value, rhs: String) -> Bool {
        switch val {
        case .bool(let b):
            if let rb = parseBool(rhs) { return b == rb }
            return false
        case .number(let n):
            if let rn = Double(rhs) { return abs(n - rn) < 1e-9 }
            return formatNumber(n) == rhs
        case .text(let s), .raw(let s):
            if let ln = Double(s), let rn = Double(rhs) { return abs(ln - rn) < 1e-9 }
            return s == rhs
        case .list(let items):
            return items.contains { $0 == rhs }
        }
    }

    private static func compareScalarToRhs(_ val: FrontMatter.Value, rhs: String) -> Int? {
        switch val {
        case .number(let n):
            guard let rn = Double(rhs) else { return nil }
            return n == rn ? 0 : (n < rn ? -1 : 1)
        case .text(let s), .raw(let s):
            if let ln = Double(s), let rn = Double(rhs) {
                return ln == rn ? 0 : (ln < rn ? -1 : 1)
            }
            if let ld = CalendarDay.parse(s), let rd = CalendarDay.parse(rhs) {
                return ld == rd ? 0 : (ld < rd ? -1 : 1)
            }
            return s == rhs ? 0 : (s < rhs ? -1 : 1)
        case .bool, .list:
            return nil
        }
    }

    private static func compareValues(_ a: FrontMatter.Value, _ b: FrontMatter.Value) -> Int {
        switch (a, b) {
        case (.number(let x), .number(let y)):
            return x == y ? 0 : (x < y ? -1 : 1)
        case (.bool(let x), .bool(let y)):
            return x == y ? 0 : (!x ? -1 : 1)
        default:
            let sa = stringValues(of: a).first ?? ""
            let sb = stringValues(of: b).first ?? ""
            if let nx = Double(sa), let ny = Double(sb) {
                return nx == ny ? 0 : (nx < ny ? -1 : 1)
            }
            if let dx = CalendarDay.parse(sa), let dy = CalendarDay.parse(sb) {
                return dx == dy ? 0 : (dx < dy ? -1 : 1)
            }
            return switch Natural.compare(sa, sb) {
            case .orderedAscending: -1
            case .orderedDescending: 1
            case .orderedSame: 0
            }
        }
    }

    private static func stringValues(of value: FrontMatter.Value?) -> [String] {
        guard let value else { return [] }
        return switch value {
        case .bool(let b): [b ? "是" : "否"]
        case .number(let n): [formatNumber(n)]
        case .text(let s), .raw(let s): s.isEmpty ? [] : [s]
        case .list(let items): items
        }
    }

    private static func formatNumber(_ n: Double) -> String {
        let rounded = n.rounded()
        if abs(n - rounded) < 1e-9, abs(rounded) < Double(Int64.max) {
            return String(Int64(rounded))
        }
        return String(n)
    }

    private static func parseBool(_ s: String) -> Bool? {
        switch s.lowercased() {
        case "是", "true", "真", "yes": true
        case "否", "false", "假", "no": false
        default: nil
        }
    }

    /// 默认按文档名自然排序，同名再按完整路径自然排序。
    private static func compareDefaultPath(_ a: String, _ b: String) -> Bool {
        let stemA = stemOf(a)
        let stemB = stemOf(b)
        let byStem = Natural.compare(stemA, stemB)
        if byStem != .orderedSame { return byStem == .orderedAscending }
        let byPath = Natural.compare(a, b)
        return byPath == .orderedSame ? a < b : byPath == .orderedAscending
    }

    private static func stemOf(_ path: String) -> String {
        let file = path.split(separator: "/").last.map(String.init) ?? path
        if let dot = file.lastIndex(of: "."), dot > file.startIndex {
            return String(file[..<dot])
        }
        return file
    }
}

/// 纯整数日历日期（不依赖系统时区与 `Foundation.Date` 运算符）。
public struct CalendarDay: Equatable, Comparable, Hashable, Sendable {
    public var year: Int
    public var month: Int
    public var day: Int

    public init(year: Int, month: Int, day: Int) {
        (self.year, self.month, self.day) = (year, month, day)
    }

    public static func < (lhs: CalendarDay, rhs: CalendarDay) -> Bool {
        if lhs.year != rhs.year { return lhs.year < rhs.year }
        if lhs.month != rhs.month { return lhs.month < rhs.month }
        return lhs.day < rhs.day
    }

    public var formatted: String {
        String(format: "%04d-%02d-%02d", year, month, day)
    }

    public static func isValid(year: Int, month: Int, day: Int) -> Bool {
        guard year >= 1 && year <= 9999 && month >= 1 && month <= 12 else { return false }
        return day >= 1 && day <= daysInMonth(year: year, month: month)
    }

    public static func daysInMonth(year: Int, month: Int) -> Int {
        switch month {
        case 1, 3, 5, 7, 8, 10, 12: 31
        case 4, 6, 9, 11: 30
        case 2: isLeapYear(year) ? 29 : 28
        default: 0
        }
    }

    public static func isLeapYear(_ y: Int) -> Bool {
        (y % 4 == 0 && y % 100 != 0) || (y % 400 == 0)
    }

    public static func parse(_ text: String) -> CalendarDay? {
        let parts = text.trimmingCharacters(in: .whitespaces).split(separator: "-", omittingEmptySubsequences: false)
        guard parts.count == 3, parts[0].count == 4,
              let y = Int(parts[0]), let m = Int(parts[1]), let d = Int(parts[2]),
              isValid(year: y, month: m, day: d)
        else { return nil }
        return CalendarDay(year: y, month: m, day: d)
    }

    /// 距公历原点的天数（Howard Hinnant civil-from-days / days-from-civil）。
    public var epochDays: Int {
        let y = year - (month <= 2 ? 1 : 0)
        let era = (y >= 0 ? y : y - 399) / 400
        let yoe = y - era * 400
        let doy = (153 * (month + (month > 2 ? -3 : 9)) + 2) / 5 + day - 1
        let doe = yoe * 365 + yoe / 4 - yoe / 100 + doy
        return era * 146097 + doe - 719468
    }

    public static func fromEpochDays(_ z: Int) -> CalendarDay {
        let shifted = z + 719468
        let era = (shifted >= 0 ? shifted : shifted - 146096) / 146097
        let doe = shifted - era * 146097
        let yoe = (doe - doe / 1460 + doe / 36524 - doe / 146096) / 365
        let y = yoe + era * 400
        let doy = doe - (365 * yoe + yoe / 4 - yoe / 100)
        let mp = (5 * doy + 2) / 153
        let d = doy - (153 * mp + 2) / 5 + 1
        let m = mp + (mp < 10 ? 3 : -9)
        return CalendarDay(year: y + (m <= 2 ? 1 : 0), month: m, day: d)
    }

    public func addingDays(_ delta: Int) -> CalendarDay {
        Self.fromEpochDays(epochDays + delta)
    }

    public func addingMonths(_ delta: Int) -> CalendarDay {
        let total = (year * 12 + (month - 1)) + delta
        var newYear = total / 12
        var newMonth = total % 12
        if newMonth < 0 {
            newMonth += 12
            newYear -= 1
        }
        newMonth += 1
        let clampedDay = min(day, Self.daysInMonth(year: newYear, month: newMonth))
        return CalendarDay(year: newYear, month: newMonth, day: clampedDay)
    }

    /// ISO 星期几：星期一 = 1 … 星期日 = 7。
    public var isoWeekday: Int {
        // 1970-01-01 (epochDays == 0) 是星期四 (4)
        let mod = (epochDays + 3) % 7
        return (mod < 0 ? mod + 7 : mod) + 1
    }

    /// ISO 周所在的年份与第几周（1…53）。
    public var isoWeek: (weekYear: Int, week: Int) {
        let thursday = addingDays(4 - isoWeekday)
        let weekYear = thursday.year
        let jan1 = CalendarDay(year: weekYear, month: 1, day: 1)
        let ordinal = thursday.epochDays - jan1.epochDays
        return (weekYear, ordinal / 7 + 1)
    }
}
