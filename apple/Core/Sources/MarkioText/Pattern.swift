import Foundation

/// 人写的正则和系统认的正则之间的几处不一样。
enum Pattern {
    static func compile(_ query: Query) throws(Finder.Failure) -> NSRegularExpression {
        var options: NSRegularExpression.Options = .anchorsMatchLines
        if !query.isCaseSensitive { options.insert(.caseInsensitive) }
        // 先照原样试，写错的在这里就报出来，免得和外面加的括号正好凑成一对。
        guard (try? NSRegularExpression(pattern: query.words, options: options)) != nil else { throw Finder.Failure(text: mistake(in: query.words)) }
        let words = widened(query.words)
        guard let pattern = try? NSRegularExpression(pattern: query.isWholeWord ? "\(edge)(?:\(words))\(edge)" : words, options: options) else {
            throw Finder.Failure(text: unknown)
        }
        return pattern
    }

    /// 两边不都是西文的字。
    private static let edge: String = {
        let word = #"[[\p{Alphabetic}\p{M}\p{N}_]--[\p{Han}\p{Hiragana}\p{Katakana}\p{Bopomofo}]]"#
        return "(?:(?<!\(word))|(?!\(word)))"
    }()

    /// 写成 `\n` 的，碰上 `\r\n` 也要认：这一篇用的是哪种换行，写的人看不出来。
    private static func widened(_ words: String) -> String {
        var out = "", scan = Scan(words)
        while let piece = scan.next() {
            if piece.text != "\\n" && piece.text != "\n" {
                out += piece.text
            } else if !piece.isInSet {
                out += "(?:\\r\\n|\\n)"
            } else {
                // `[^\n]` 说的是不要换行，`\r` 也不要。
                out += piece.isUnwanted ? "\\n\\r" : "\\n"
            }
        }
        return out
    }

    // MARK: 找

    static func find(_ pattern: NSRegularExpression, in text: [UInt16], _ range: Range<Int>, _ most: Int, _ hits: inout [Hit]) throws(CancellationError) {
        if try scan(pattern, text, range, most, &hits) { return }
        // 从找到的最后一处往后，一行一行地找，再不行的那一行跳过。
        var at = max(range.lowerBound, hits.last?.range.upperBound ?? 0)
        while at < range.upperBound, hits.count < most {
            let next = Document.read(text) { $0.lineAfter($0.lineEnd(at)) ?? text.count }
            _ = try scan(pattern, text, at..<min(next, range.upperBound), most, &hits)
            at = next
        }
    }

    /// 来回试得太多，把地方用完了的是 `false`。
    private static func scan(_ pattern: NSRegularExpression, _ text: [UInt16], _ range: Range<Int>, _ most: Int, _ hits: inout [Hit]) throws(CancellationError) -> Bool {
        if Task.isCancelled { throw CancellationError() }
        // 只拿这几行，前后各多带一行：看得清两头挨着什么，也不用为了一小段抄整篇。
        let (start, words) = Document.read(text) { text in
            let from = text.lineStart(text.before(text.lineStart(range.lowerBound))), end = text.lineEnd(range.upperBound)
            // 再多几个字，不然下一行是空的，这里就被当成篇末了。
            let to = min(text.count, text.lineEnd(text.lineAfter(end) ?? end) + 3)
            return (from, NSString(characters: text.base + from, length: to - from) as String)
        }
        // 前后看得见 `range` 外面，它的开头也不当行首。
        let options: NSRegularExpression.MatchingOptions = [.reportProgress, .reportCompletion, .withTransparentBounds, .withoutAnchoringBounds]
        func place(_ range: NSRange) -> Range<Int>? { Range(range).map { $0.lowerBound + start..<$0.upperBound + start } }
        var (found, isCancelled, isDone) = (hits, false, true)
        pattern.enumerateMatches(in: words, options: options, range: NSRange(location: range.lowerBound - start, length: range.count)) { match, flags, stop in
            // 试得久的，中间也会来问，这时没有 `match`。
            if Task.isCancelled {
                isCancelled = true
                stop.pointee = true
            } else if let match {
                let hit = Hit(range: place(match.range)!, groups: (1..<max(match.numberOfRanges, 1)).map { place(match.range(at: $0)) })
                // 没有字的一处，前后两段都会找到。
                if hit.range != found.last?.range { found.append(hit) }
                if found.count == most { stop.pointee = true }
            } else if flags.contains(.internalError) { isDone = false }
        }
        if isCancelled { throw CancellationError() }
        hits = found
        return isDone
    }

    // MARK: 写错了

    private static let unknown = "这个正则写得不对"

    /// 系统只说不对，不说哪里不对，这里把常见的几种说清楚。
    private static func mistake(in words: String) -> String {
        var scan = Scan(words), opens = 0, canRepeat = false
        func alone(_ sign: String) -> String { "\(sign) 前面没有要重复的字，要找 \(sign) 本身就写成 \\\(sign)" }
        while let piece = scan.next() {
            if piece.text == "\\" { return "末尾的 \\ 后面还少一个字，要找 \\ 本身就写成 \\\\" }
            if piece.isInSet {
                if let turned = piece.turned { return "\(turned) 的前后反了" }
                canRepeat = true
                continue
            }
            switch piece.text {
            case "(", "|":
                opens += piece.text == "(" ? 1 : 0
                canRepeat = false
            case ")":
                opens -= 1
                if opens < 0 { return "有一个 ) 前面没有 (，要找括号本身就写成 \\)" }
                canRepeat = true
            case "*", "+", "?":
                if !canRepeat { return alone(piece.text) }
            case let text where text.hasPrefix("{"):
                let ends = text.dropFirst().dropLast().split(separator: ",").map { Int($0) ?? .max }
                if ends.count == 2, ends[0] > ends[1] { return "\(text) 里最少比最多还大" }
            // `(?:` 这样的是括号的一部分，不算字。
            case let text where text.hasPrefix("(?"):
                opens += 1
                canRepeat = false
            default: canRepeat = true
            }
        }
        if scan.isInSet { return "有一个 [ 没有配上 ]" }
        return opens > 0 ? "有一个 ( 没有配上 )" : unknown
    }

    /// 把正则切成一个个的写法：一个字、一个转义、`(?:` 这样的开头、`{1,3}`。
    private struct Scan {
        struct Piece {
            var text: String
            /// 在 `[…]` 里面，含两头的方括号。
            var isInSet = false
            /// 在 `[^…]` 里面。
            var isUnwanted = false
            /// `z-a` 这样前后反了的。
            var turned: String?
        }

        private let words: [Unicode.Scalar]
        private var at = 0
        /// 套着的每一层 `[` 是不是 `[^`。
        private var sets: [Bool] = []
        /// `\Q` 到 `\E` 之间都照字面。
        private var isQuoted = false

        init(_ words: String) { self.words = Array(words.unicodeScalars) }

        var isInSet: Bool { !sets.isEmpty }

        private func text(_ from: Int, _ to: Int) -> String { String(String.UnicodeScalarView(words[from..<to])) }

        mutating func next() -> Piece? {
            guard at < words.count else { return nil }
            let start = at, sign = words[at]
            at += 1
            if isQuoted {
                isQuoted = !(sign == "\\" && at < words.count && words[at] == "E")
                if !isQuoted { at += 1 }
                return Piece(text: isQuoted && sign == "\n" ? "\\E\n\\Q" : text(start, at), isInSet: isInSet)
            }
            if sign == "\\" {
                if at < words.count { at += 1 }
                isQuoted = text(start, at) == "\\Q"
            } else if isInSet {
                if sign == "[" { openSet() } else if sign == "]" { return close(start) }
            } else if sign == "[" {
                openSet()
            } else if sign == "(", at < words.count, words[at] == "?" {
                at += 1
                // `(?<名字>`、`(?<=`、`(?i)` 都到第一个收尾的记号为止。
                while at < words.count, !":=!>)".unicodeScalars.contains(words[at]) { at += 1 }
                if at < words.count, words[at] != ")" { at += 1 }
            } else if sign == "{", let end = words[at...].firstIndex(of: "}"), words[at..<end].allSatisfy({ $0 == "," || isDigit(UInt16(truncatingIfNeeded: $0.value)) }) {
                at = end + 1
            }
            var piece = Piece(text: text(start, at), isInSet: isInSet, isUnwanted: sets.last ?? false)
            if isInSet, sign != "[", at + 1 < words.count, words[at] == "-", words[at + 1] != "]", words[at + 1] != "\\", sign != "\\", words[at + 1] < sign {
                piece.turned = text(start, at + 2)
            }
            return piece
        }

        private mutating func openSet() {
            let isUnwanted = at < words.count && words[at] == "^"
            if isUnwanted { at += 1 }
            sets.append(isUnwanted)
            // 紧跟着的 `]` 是一个字。
            if at < words.count, words[at] == "]" { at += 1 }
        }

        private mutating func close(_ start: Int) -> Piece {
            defer { sets.removeLast() }
            return Piece(text: text(start, at), isInSet: true)
        }
    }
}

/// 替换成什么，先拆好，一处一处地填。
struct Filler {
    private enum Part { case words([UInt16]), group(Int) }

    private var parts: [Part] = []

    /// 新写的换行照这一篇原来的来。
    init(_ words: String, isRegex: Bool, newline: String) {
        let units = words.evenLines.units, newline = newline.units
        guard isRegex else {
            parts = [.words(units.flatMap { $0 == 10 ? newline : [$0] })]
            return
        }
        var plain: [UInt16] = [], at = 0
        func unit(_ at: Int) -> UInt16 { at < units.count ? units[at] : 0 }
        while at < units.count {
            let next = unit(at + 1)
            at += 1
            switch (units[at - 1], next) {
            case (10, _):
                plain += newline
                continue
            case (u("\\"), u("n")): plain += newline
            case (u("\\"), u("r")):
                plain.append(13)
                // 写明了 `\r\n` 的就是这两个。
                if unit(at + 1) == u("\\"), unit(at + 2) == u("n") {
                    plain.append(10)
                    at += 2
                }
            case (u("\\"), u("t")): plain.append(9)
            case (u("\\"), u("\\")), (u("\\"), u("$")), (u("$"), u("$")): plain.append(next)
            case (u("$"), _) where isDigit(next):
                parts += [.words(plain), .group(Int(next - 48))]
                plain = []
            default:
                plain.append(units[at - 1])
                continue
            }
            at += 1
        }
        parts.append(.words(plain))
    }

    func fill(_ hit: Hit, _ text: [UInt16]) -> String {
        var out: [UInt16] = []
        var at = 0
        while at < parts.count {
            defer { at += 1 }
            switch parts[at] {
            case .words(let units): out += units
            case .group(var number):
                // 两位的组号真有那么多组才算两位，不然后一个是普通的数字。
                var rest: [UInt16] = []
                if at + 1 < parts.count, case .words(let after) = parts[at + 1], let digit = after.first, isDigit(digit) {
                    let long = number * 10 + Int(digit - 48)
                    if long > 0, long <= hit.groups.count {
                        number = long
                        rest = Array(after.dropFirst())
                    } else {
                        rest = after
                    }
                    at += 1
                }
                if number == 0 { out += text[hit.range] } else if number <= hit.groups.count { out += hit.groups[number - 1].map { Array(text[$0]) } ?? [] } else { out += "$\(number)".units }
                out += rest
            }
        }
        return String(units: out)
    }
}
