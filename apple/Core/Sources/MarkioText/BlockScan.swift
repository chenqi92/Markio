import Foundation

enum Table {
    /// 一行分成几格，两头的竖线不算。`\|` 不隔开。
    static func cells(_ text: Units, _ from: Int, to end: Int) -> [(from: Int, to: Int)] {
        let end = text.trim(from, end).1
        var cells: [(Int, Int)] = []
        var at = from < end && text.base[from] == u("|") ? from + 1 : from
        while at < end {
            let start = at
            while at < end, text.base[at] != u("|") { at += text.base[at] == u("\\") ? 2 : 1 }
            at = min(at, end)
            cells.append((start, at))
            at += 1
        }
        return cells
    }

    /// `| :-- | --: |` 这一行说明各列怎么对齐。不是这样的行返回空的。
    static func aligns(_ text: Units, _ from: Int, to end: Int) -> [PaintCell.Align]? {
        var aligns: [PaintCell.Align] = []
        for at in from..<end {
            let unit = text.base[at]
            guard unit == u("-") || unit == u("|") || unit == u(":") || isBlank(unit) else { return nil }
        }
        for cell in cells(text, from, to: end) {
            let (from, to) = text.trim(cell.from, cell.to)
            guard from < to else { return nil }
            let (left, right) = (text.base[from] == u(":"), text.base[to - 1] == u(":"))
            let dashes = to - from - (left ? 1 : 0) - (right ? 1 : 0)
            guard dashes > 0, text.run(of: u("-"), at: from + (left ? 1 : 0)) == dashes else { return nil }
            aligns.append(left && right ? .center : right ? .end : .start)
        }
        return aligns.isEmpty ? nil : aligns
    }
}

enum Callout {
    /// `> [!tip]- 标题`：类型，和标题从哪里开始。
    static func header(_ text: Units, _ quote: Int, to end: Int) -> (kind: String, title: Int)? {
        let open = text[quote + 1] == 32 ? quote + 2 : quote + 1
        guard open + 2 < end, text.base[open] == u("["), text.base[open + 1] == u("!") else { return nil }
        guard let close = text.first(u("]"), from: open + 2, to: end), close > open + 2 else { return nil }
        var title = close + 1
        if title < end, text.base[title] == u("+") || text.base[title] == u("-") { title += 1 }
        guard title >= end || text.scalar(at: title).0.isWhite else { return nil }
        let name = text.string(open + 2, close).prefix { $0 != "|" }
        return (kind(String(name)), min(title + 1, end))
    }

    /// GitHub 和 Obsidian 的写法合成同一套名字。认不出的原样留着，界面按普通提示画。
    static func kind(_ name: String) -> String {
        let name = name.lowercased().split(whereSeparator: \.isWhitespace).joined(separator: "-")
        return switch name {
        case "hint": "tip"
        case "check", "done": "success"
        case "help", "faq": "question"
        case "attention": "warning"
        case "fail", "missing": "failure"
        case "error": "danger"
        case "cite": "quote"
        case "summary", "tldr": "abstract"
        default: name
        }
    }
}

/// 放服务器地址、账号、密码的代码块。
enum Credential {
    private static let names: Set<String> = ["server", "conn", "connection", "credential", "credentials", "cred", "secret"]

    /// 开头的字母数字是不是账号块的名字。`server{1}`、`server:prod` 也算，宁可多藏。
    static func isNamed(_ text: Units, _ from: Int, to end: Int) -> Bool {
        let from = text.skipBlanks(from, to: end)
        var at = from
        while at < end, isAlphanumeric(text.base[at]) || text.base[at] == u("-") || text.base[at] == u("_") { at += 1 }
        return (4...11).contains(at - from) && names.contains(text.string(from, at).lowercased())
    }

    static func isNamed(_ info: String) -> Bool {
        info.units.withUnsafeBufferPointer { units in
            units.baseAddress.map { isNamed(Units($0, count: units.count), 0, to: units.count) } ?? false
        }
    }

    /// 一行是不是账号块的开头。前面的缩进、引用和列表符号都不看，怎么嵌套都认得出。
    static func opener(_ text: Units, _ from: Int, _ end: Int) -> Stray? {
        guard let fence = fence(text, from, end) else { return nil }
        let info = fence.at + fence.length
        // 反引号后面还有反引号的是一行之内的代码，不是围栏。
        if fence.mark == u("`"), text.first(u("`"), from: info, to: end) != nil { return nil }
        return isNamed(text, info, to: end) ? fence : nil
    }

    /// 一行里打头的围栏。
    private static func fence(_ text: Units, _ from: Int, _ end: Int) -> Stray? {
        var at = from
        while at < end {
            switch text.base[at] {
            case 32, 9, u(">"), u("-"), u("*"), u("+"), u("."), u(")"), u("0")...u("9"): at += 1; continue
            case u("`"), u("~"):
                let length = text.run(of: text.base[at], at: at)
                return length >= 3 ? Stray(at: at, mark: text.base[at], length: length) : nil
            default: return nil
            }
        }
        return nil
    }

    /// 没写对的账号块：上一个代码块忘了结尾，包在 HTML 里，缩进多了，开头那一行被别的写法吞掉。
    /// 照普通内容处理会把密码带进搜索和发布页，所以从它的开头藏到结尾。
    static func strays(_ openers: [Stray], in sketch: Sketch) -> [Stray] {
        var rest = openers[...], found: [Stray] = []
        for (index, node) in sketch.nodes.enumerated() where node.kind.isLeaf {
            while let opener = rest.first, opener.at < node.end {
                rest.removeFirst()
                if let fence = sketch.fences.first(where: { $0.node == index }), opener.at >= node.start {
                    // 用更长的、或者另一种围栏包起来，而且写完整的，是在演示写法。
                    let isQuoted = fence.isClosed && (fence.mark != opener.mark || fence.length > opener.length)
                    if opener.at == node.start || isQuoted { continue }
                }
                found.append(opener)
            }
        }
        return (found + rest).map { Stray(at: $0.at - sketch.start, mark: $0.mark, length: $0.length) }
    }

    /// 从 `opener` 藏到哪里：结尾那一行的行尾，没有结尾就到文末。
    static func end(of opener: Stray, in text: Units) -> Int {
        var line = LineCursor(text)
        line.next = opener.at
        line.read()
        while line.next < text.count {
            line.read()
            if let fence = fence(text, line.start, line.end), fence.mark == opener.mark, fence.length >= opener.length,
                line.isBlank(from: fence.at + fence.length) { return line.end }
        }
        return .max
    }
}
