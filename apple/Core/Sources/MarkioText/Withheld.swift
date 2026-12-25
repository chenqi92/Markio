import Foundation

/// 一篇里不能发出去的几处：账号块，和照 `ai/secrets.json` 认出来的密钥。永远照整篇来认，要发哪一段再从里面取。
public enum Withheld {
    /// 不能发的一处。
    public struct Hole: Hashable, Sendable {
        public var range: Range<Int>
        public var isAccount: Bool
    }

    /// 换成什么字。
    public static func mark(_ isAccount: Bool) -> String { isAccount ? "［这里有一段账号信息，没有发送］" : "［像是密钥，没有发送］" }

    private struct Table: Decodable {
        struct Rule: Decodable {
            var name: String, pattern: String, hide: Int
            var needs: [String: Int]?
            var stop: String?
        }
        var rules: [Rule], columns: [String]
    }

    private struct Rule: @unchecked Sendable {
        let name: String
        let pattern: NSRegularExpression
        let hide: Int
        let digit: Int, upper: Int, lower: Int
        let stop: Set<UInt16>
    }

    // 表打包在代码里，读不懂就是写错了，不能当作没有。
    private static let all = try! JSONDecoder().decode(Table.self, from: Data(table.utf8))
    private static let columns = all.columns.map { $0.lowercased() }
    private static let rules = all.rules.map { one in
        Rule(
            name: one.name,
            pattern: try! NSRegularExpression(pattern: one.pattern), hide: one.hide, digit: one.needs?["digit"] ?? 0, upper: one.needs?["upper"] ?? 0, lower: one.needs?["lower"] ?? 0,
            stop: Set((one.stop ?? "").utf16))
    }

    private static let spokenSecretWords = ["密码", "口令", "密钥", "秘钥", "令牌", "授权码", "助记词", "恢复码"]

    /// 从前往后，互不重叠。
    public static func holes(in text: String) -> [Hole] { holes(in: text, Array(text.utf16), nil, canStop: true) }

    /// `about` 是已经看过的结构，省得再看一遍。`canStop` 是正要发出去：叫停了就当整篇都不能发，不会漏出去。建索引、存对话的要存下来，不能照叫停的算。
    package static func holes(in text: String, _ units: [UInt16], _ about: Analysis?, canStop: Bool) -> [Hole] {
        // 一次线性扫过 UTF-16 缓冲，收集零漏报的前置特征，省去无密钥大文档在调试模式下的正则全篇回溯。
        var hasDigit = false, hasPipe = false, hasEquals = false, hasAssign = false
        var maxAsciiRun = 0
        units.withUnsafeBufferPointer { buf in
            var run = 0
            for i in 0..<buf.count {
                let u = buf[i]
                if u >= 0x21 && u <= 0x7E {
                    run &+= 1
                    if run > maxAsciiRun { maxAsciiRun = run }
                    if u >= 48 && u <= 57 { hasDigit = true }
                    else if u == 124 { hasPipe = true }
                    else if u == 61 { hasEquals = true; hasAssign = true }
                    else if u == 58 { hasAssign = true }
                } else {
                    run = 0
                    if u == 0xFF1A || u == 0xFF1D { hasAssign = true }
                }
            }
        }
        // 从数组造的那一份，数位置不用从头数，长的一篇快得多。
        let own = String(utf16CodeUnits: units, count: units.count)
        let ns = own as NSString
        let fullNSRange = NSRange(location: 0, length: units.count)
        var found = accounts(text, units, about)
        if hasPipe, columns.contains(where: { ns.range(of: $0, options: .caseInsensitive, range: fullNSRange).location != NSNotFound }) {
            found += columned(units)
        }
        for rule in rules where rule.digit == 0 || hasDigit {
            switch rule.name {
            case "私钥":
                if ns.range(of: "PRIVATE KEY", options: [], range: fullNSRange).location == NSNotFound { continue }
            case "看开头就认得":
                if maxAsciiRun < 15 { continue }
            case "网址里的密码":
                if ns.range(of: "://", options: [], range: fullNSRange).location == NSNotFound { continue }
            case "网址里的钥匙":
                if !hasEquals { continue }
            case "写明了是密码", "可能是密码":
                if !hasAssign { continue }
            case "请求头":
                if ns.range(of: "bearer", options: .caseInsensitive, range: fullNSRange).location == NSNotFound,
                   ns.range(of: "basic", options: .caseInsensitive, range: fullNSRange).location == NSNotFound { continue }
            case "说出来的密码":
                if !spokenSecretWords.contains(where: { ns.range(of: $0, options: [], range: fullNSRange).location != NSNotFound }) { continue }
            case "表格里左右挨着的":
                if !hasPipe { continue }
            case "大小写和数字混着的一长串":
                if maxAsciiRun < 32 { continue }
            default:
                break
            }
            let (places, broken) = places(rule.pattern, hide: rule.hide, in: own, units.count, canStop: canStop)
            if canStop, Task.isCancelled { return units.isEmpty ? [] : [Hole(range: 0..<units.count, isAccount: false)] }
            if let broken, broken < units.count { found.append(Hole(range: broken..<units.count, isAccount: false)) }
            for range in places {
                if range.upperBound < units.count, rule.stop.contains(units[range.upperBound]) { continue }
                if rule.digit + rule.upper + rule.lower > 0 {
                    var (digit, upper, lower) = (0, 0, 0)
                    for unit in units[range] {
                        switch unit {
                        case 48...57: digit += 1
                        case 65...90: upper += 1
                        case 97...122: lower += 1
                        default: break
                        }
                    }
                    guard digit >= rule.digit, upper >= rule.upper, lower >= rule.lower else { continue }
                }
                found.append(Hole(range: range, isAccount: false))
            }
        }
        var out: [Hole] = []
        for one in found.sorted(by: { ($0.range.lowerBound, $1.range.upperBound) < ($1.range.lowerBound, $0.range.upperBound) }) {
            if let last = out.last, one.range.lowerBound < last.range.upperBound {
                out[out.count - 1] = Hole(range: last.range.lowerBound..<max(last.range.upperBound, one.range.upperBound), isAccount: last.isAccount || one.isAccount)
            } else { out.append(one) }
        }
        return out
    }

    /// 认出来的几处。`broken` 是认到这里地方用完了，后面有没有说不准：从这里往后都不发，宁可多藏，也不漏。
    static func places(_ pattern: NSRegularExpression, hide: Int, in text: String, _ count: Int, canStop: Bool = false) -> (places: [Range<Int>], broken: Int?) {
        var (out, last, broken) = ([Range<Int>](), 0, Int?.none)
        let opts: NSRegularExpression.MatchingOptions = canStop ? [.reportProgress, .reportCompletion] : [.reportCompletion]
        pattern.enumerateMatches(in: text, options: opts, range: NSRange(location: 0, length: count)) { match, flags, stop in
            if canStop, Task.isCancelled { stop.pointee = true } else if let match {
                last = NSMaxRange(match.range)
                let at = match.range(at: hide)
                if at.location != NSNotFound, at.length > 0 { out.append(at.location..<NSMaxRange(at)) }
            } else if flags.contains(.internalError) { broken = last }
        }
        return (out, broken)
    }

    // MARK: 账号块

    private static func accounts(_ text: String, _ units: [UInt16], _ about: Analysis?) -> [Hole] {
        guard text.contains("```") || text.contains("~~~") else { return [] }
        return (about ?? analyze(text)).blocks.filter { $0.kind == .credential }.map { block in
            // 块后面的换行留着。没写结尾的一直藏到文末。
            var end = min(block.range.upperBound, units.count)
            let whole = end
            while end > block.range.lowerBound, isBreak(units[end - 1]) { end -= 1 }
            if !isClosed(units[block.range.lowerBound..<end]) { end = units[whole...].allSatisfy(isBreak) ? units.count : whole }
            return Hole(range: block.range.lowerBound..<end, isAccount: true)
        }
    }

    private static func isBreak(_ unit: UInt16) -> Bool { unit == 10 || unit == 13 }
    private static func isSpace(_ unit: UInt16) -> Bool { unit == 32 || unit == 9 }

    /// 收尾的一行只有围栏，前面顶多还有引用的记号。
    private static func isClosed(_ block: ArraySlice<UInt16>) -> Bool {
        guard let last = block.lastIndex(of: 10) else { return false }
        let line = block[(last + 1)...].filter { !isSpace($0) && $0 != 13 && $0 != 62 }
        return line.count >= 3 && (line.allSatisfy { $0 == 96 } || line.allSatisfy { $0 == 126 })
    }

    // MARK: 表格里“密码”那一列

    private static func columned(_ units: [UInt16]) -> [Hole] {
        guard units.contains(124) else { return [] }
        var (out, head, secret, isInside, at) = ([Hole](), [Range<Int>](), [Int](), false, 0)
        while at < units.count {
            let end = units[at...].firstIndex(of: 10) ?? units.count, row = cells(units, at..<(end > at && units[end - 1] == 13 ? end - 1 : end))
            defer { at = end + 1 }
            if row.isEmpty { (head, isInside) = ([], false) } else if !isInside, !head.isEmpty, row.allSatisfy({ isRule(units[$0]) }) {
                isInside = true
                secret = head.indices.filter { at in
                    let name = String(decoding: units[head[at]], as: UTF16.self).lowercased()
                    return columns.contains { name.contains($0) }
                }
            } else if !isInside { head = row } else {
                for at in secret where at < row.count && units[row[at]].count(where: { 33...126 ~= $0 }) >= 4 { out.append(Hole(range: row[at], isAccount: false)) }
            }
        }
        return out
    }

    /// 标题下面那一行里的一格：几个减号，两头也许有冒号。
    private static func isRule(_ cell: ArraySlice<UInt16>) -> Bool {
        // 引用里的，头一格前面还有引用的记号。
        var cell = cell.drop { isSpace($0) || $0 == 62 }
        if cell.first == 58 { cell = cell.dropFirst() }
        if cell.last == 58 { cell = cell.dropLast() }
        return !cell.isEmpty && cell.allSatisfy { $0 == 45 }
    }

    /// 一行照竖线切开，两头的空白不算。没有竖线的不是表格。
    private static func cells(_ units: [UInt16], _ line: Range<Int>) -> [Range<Int>] {
        guard units[line].contains(124) else { return [] }
        var (out, from) = ([Range<Int>](), line.lowerBound)
        func add(_ end: Int) {
            var (left, right) = (from, end)
            while left < right, isSpace(units[left]) { left += 1 }
            while right > left, isSpace(units[right - 1]) { right -= 1 }
            out.append(left..<right)
            from = end + 1
        }
        for at in line where units[at] == 124 && (at == line.lowerBound || units[at - 1] != 92) { add(at) }
        // 最后一根竖线后面空着的不算一格，不然下面那一行认不出来。
        if units[from..<line.upperBound].contains(where: { !isSpace($0) }) { add(line.upperBound) }
        // 最前面那根竖线左边只有空白和引用的记号，也不算。
        if let first = out.first, units[first].allSatisfy({ isSpace($0) || $0 == 62 }) { out.removeFirst() }
        return out
    }
}
