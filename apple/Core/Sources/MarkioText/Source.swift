/// 源码视图里打字的规矩：括号引号成对、回车接缩进、一格有多宽。
struct Source {
    /// 文件的扩展名或者语言的名字，小写。
    let language: String?

    init(_ language: String?) { self.language = language?.lowercased() }

    var isMarkdown: Bool { language == "markdown" || language == "md" }

    /// 加注释前后写什么。没有单行写法的包起来，`close` 不是空的；不认识的语言没有。
    var comment: (open: String, close: String)? {
        if isMarkdown { return ("<!--", "-->") }
        guard let language, let rules = CodeLanguage.named(language) else { return nil }
        // 和 scss 是同一套颜色，可是只认包起来的写法。
        if language != "css", let sign = rules.line.first { return (sign, "") }
        return rules.block
    }

    // MARK: 成对

    private static let brackets: [UInt16: UInt16] = Dictionary(uniqueKeysWithValues: ["()", "[]", "{}", "（）", "「」", "『』", "【】", "《》", "〈〉", "“”", "‘’"].map {
        ($0.utf16.first!, $0.utf16.last!)
    })
    private static let closers = Set(brackets.values)
    private static let quotes = Set("\"'`".utf16)
    /// Markdown 里选中后也能包起来的记号。
    private static let marks = Set("*_~=$".utf16)
    /// 后面是这些的，照样补上另一半。
    private static let stops = closers.union(quotes).union(",;.:!?，。；：！？、".utf16)

    /// 打了几个字。只有单个的括号和引号特别，别的照原样。
    func type(_ words: String, over caret: Carets.Caret, in text: Units) -> Carets.Swap {
        let range = caret.range, at = range.lowerBound
        let plain = Carets.Swap(range, words)
        guard words.utf16.count == 1, let sign = words.utf16.first else { return plain }
        let isQuote = Self.quotes.contains(sign)
        if !range.isEmpty {
            guard let close = Self.brackets[sign] ?? (isQuote || isMarkdown && Self.marks.contains(sign) ? sign : nil) else { return plain }
            // 包起来以后还选着，光标在原来那一头。
            return Carets.Swap(range, words + text.string(at, range.upperBound) + String(units: [close]), anchor: caret.anchor - at + 1, head: caret.head - at + 1)
        }
        let next = text[at], isOver = Carets.Swap(at..<at, "", anchor: 1, head: 1)
        let near = Self.near(at, in: text)
        if isQuote {
            // 正在引号里面，再打一个就是出去。
            if next == sign, near.lazy.filter({ text.base[$0] == sign && $0 < at }).count % 2 == 1 { return isOver }
            let isAlone = at > near.lowerBound && (text.base[at - 1] == sign || text.base[at - 1] == u("\\") || text.scalar(before: at).0.isWordy)
            return isAlone || !Self.hasRoom(at, in: text) ? plain : Carets.Swap(at..<at, words + words, anchor: 1, head: 1)
        }
        if let close = Self.brackets[sign] {
            let (opens, closes) = Self.loose(sign, close, around: at, near, text)
            return closes > opens || !Self.hasRoom(at, in: text) ? plain : Carets.Swap(at..<at, String(units: [sign, close]), anchor: 1, head: 1)
        }
        if next == sign, let open = Self.brackets.first(where: { $0.value == sign })?.key {
            let (opens, closes) = Self.loose(open, sign, around: at, near, text)
            return closes >= opens ? isOver : plain
        }
        return plain
    }

    /// 光标正在空的一对中间。
    static func isPair(around at: Int, in text: Units) -> Bool {
        guard at > 0, at < text.count else { return false }
        let (open, close) = (text.base[at - 1], text.base[at])
        if quotes.contains(open) { return open == close && near(at, in: text).lazy.filter { $0 < at && text.base[$0] == open }.count % 2 == 1 }
        return brackets[open] == close
    }

    /// 配不配得上只看这一行，再长也只看前后这么多字。
    private static func near(_ at: Int, in text: Units) -> Range<Int> {
        let most = 2000
        var (from, to) = (at, at)
        while from > 0, at - from < most, !isNewline(text.base[from - 1]) { from -= 1 }
        while to < text.count, to - at < most, !isNewline(text.base[to]) { to += 1 }
        return from..<to
    }

    /// 光标前面有几个没收尾的，后面有几个多出来的收尾。
    private static func loose(_ open: UInt16, _ close: UInt16, around at: Int, _ near: Range<Int>, _ text: Units) -> (opens: Int, closes: Int) {
        var (opens, depth, closes) = (0, 0, 0)
        for place in near.lowerBound..<at {
            if text.base[place] == open { opens += 1 } else if text.base[place] == close, opens > 0 { opens -= 1 }
        }
        for place in at..<near.upperBound {
            if text.base[place] == open { depth += 1 } else if text.base[place] == close { if depth > 0 { depth -= 1 } else { closes += 1 } }
        }
        return (opens, closes)
    }

    /// 后面紧跟着字的，多半是想从这里括起来，不补。
    private static func hasRoom(_ at: Int, in text: Units) -> Bool { at == text.count || isSpace(text.base[at]) || stops.contains(text.base[at]) }

    // MARK: 回车

    func enter(_ range: Range<Int>, in text: Units, _ newline: String) -> Carets.Swap {
        let at = range.lowerBound, start = text.lineStart(at)
        let indent = text.string(start, text.skipBlanks(start, to: at)), plain = Carets.Swap(range, newline + indent)
        // Markdown 里多缩进几格就成了代码。
        guard !isMarkdown else { return plain }
        var last = at
        while last > start, isBlank(text.base[last - 1]) { last -= 1 }
        guard last > start, let close = [u("("): u(")"), u("["): u("]"), u("{"): u("}")][text.base[last - 1]] else { return plain }
        let deeper = newline + indent + unit(near: at, in: text)
        guard text[range.upperBound] == close else { return Carets.Swap(range, deeper) }
        return Carets.Swap(range, deeper + newline + indent, anchor: deeper.utf16.count, head: deeper.utf16.count)
    }

    /// 一格缩进怎么写：看附近的行，用制表符的就是制表符，不然看上下两行最少差几格。
    func unit(near at: Int, in text: Units) -> String {
        let most = 50
        var line = text.lineStart(at)
        for _ in 0..<most where line > 0 { line = text.lineStart(text.before(line)) }
        // 一篇的第一行和顶着头写的比，从中间看起的没有上一行。
        var next: Int? = line, last = line == 0 ? 0 : nil as Int?
        var (least, seen) = (Int.max, 0)
        while let start = next, seen < most * 2 {
            let end = text.lineEnd(start), inner = text.skipBlanks(start, to: end)
            if text.first(9, from: start, to: inner) != nil { return "\t" }
            if inner < end {
                // 差一格的多半是为了对齐。
                if let last, abs(inner - start - last) > 1 { least = min(least, abs(inner - start - last)) }
                last = inner - start
            }
            next = text.lineAfter(end)
            seen += 1
        }
        return String(repeating: " ", count: least <= 8 ? least : Units.tab)
    }
}
