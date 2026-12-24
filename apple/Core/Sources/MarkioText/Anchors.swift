import Foundation

/// 给同一篇文档的标题依次发锚点，重复的加 `-1`、`-2`。
///
/// 规则和 GitHub 一致：转小写，只留字母（含汉字）、附标、数字、连接符、连字符，空格变成连字符。
/// 旧文档里写好的 `#锚点` 因此都还能跳。
struct Anchors {
    private var used: Set<String> = []
    /// 同一个锚点下次从几开始试，免得一千个同名标题每次都从头数。
    private var next: [String: Int] = [:]

    mutating func assign(_ heading: String) -> String {
        let base = Self.slug(heading)
        // 只有表情或标点的标题算出来是空的，空锚点跳不过去，也从 -1 开始编。
        var serial = next[base] ?? (base.isEmpty ? 1 : 0)
        while true {
            let anchor = serial == 0 ? base : "\(base)-\(serial)"
            serial += 1
            if used.insert(anchor).inserted {
                next[base] = serial
                return anchor
            }
        }
    }

    static func slug(_ text: String) -> String {
        var out = String.UnicodeScalarView()
        for scalar in text.lowercased().unicodeScalars {
            if scalar == " " || scalar == "-" { out.append("-"); continue }
            let category = scalar.properties.generalCategory
            if scalar.isAlphabet || scalar.isMark || category == .decimalNumber || category == .connectorPunctuation { out.append(scalar) }
        }
        return String(out)
    }
}

/// 一篇文档的标题表。写锚点和写标题的原文都认。
struct HeadingIndex {
    private var anchors: [String: Int] = [:]
    /// 同名的标题按出现顺序排。
    private var texts: [String: [Int]] = [:]

    init(_ headings: [Heading]) {
        for (at, heading) in headings.enumerated() {
            if anchors[heading.anchor] == nil { anchors[heading.anchor] = at }
            texts[Links.key(heading.text.trimmed), default: []].append(at)
        }
    }

    /// `第二章#小结` 先找到“第二章”，再从那里往后找“小结”。
    func find(_ wanted: String) -> Int? {
        // 标题里可能本来就有井号，例如“C# 入门”，所以先当一整个找。
        if let whole = after(0, wanted) { return whole }
        var at: Int?
        for part in wanted.split(separator: "#") where !part.allSatisfy(\.isWhitespace) {
            guard let next = after(at.map { $0 + 1 } ?? 0, String(part)) else { return nil }
            at = next
        }
        return at
    }

    /// 一层层写的，每一层写的什么、是哪个标题。本来就是一整个的只有一层，找不到就是空的。
    func chain(_ wanted: String) -> [(part: String, at: Int)] {
        if let whole = after(0, wanted) { return [(wanted, whole)] }
        var out: [(part: String, at: Int)] = []
        for part in wanted.split(separator: "#") where !part.allSatisfy(\.isWhitespace) {
            guard let next = after(out.last.map { $0.at + 1 } ?? 0, String(part)) else { return [] }
            out.append((String(part), next))
        }
        return out
    }

    /// 从第 `from` 个标题往后找。
    private func after(_ from: Int, _ wanted: String) -> Int? {
        let wanted = wanted.trimmed
        guard !wanted.isEmpty else { return nil }
        func anchor(_ name: String) -> Int? { anchors[name].flatMap { $0 >= from ? $0 : nil } }
        return anchor(wanted) ?? texts[Links.key(wanted)]?.first { $0 >= from } ?? anchor(Anchors.slug(wanted))
    }
}
