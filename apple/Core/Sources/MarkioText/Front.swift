import Foundation

/// 文档开头的 YAML 属性。
///
/// 只解释常用的写法：文字、数字、布尔、列表、多行文字。嵌套的、带锚点的一律原样留成 `raw`，
/// 不丢也不改。每个值都记着自己在原文里的位置，编辑时只换那一段。
struct Front: Equatable {
    /// 含上下两条 `---`，不含最后的换行。
    var range: Range<Int>
    /// 结束那条 `---` 的行首，新字段加在这里。
    var close: Int
    /// 正文从哪里开始。
    var body: Int
    var entries: [Entry] = []
    /// 字段以外还有注释或看不懂的行。
    var hasOtherLines = false

    struct Entry: Equatable {
        var key: String
        var value: FrontMatter.Value
        var shape: Shape
        /// 从键名到值的末尾。
        var range: Range<Int>
        /// 冒号后面那个位置。
        var afterColon: Int
        /// 只有值。空着的时候是冒号后面那个位置。
        var valueRange: Range<Int>
        /// 列表的每一项。
        var items: [Item]
        /// 占的整行，含最后的换行。
        var lines: Range<Int>
    }

    /// 值是怎么写的，改的时候照着写。
    enum Shape: Equatable {
        case empty, scalar(YAMLScalar.Quote)
        /// `[a, b]`
        case flowList
        /// 每项一行，`- ` 前面空几格。
        case blockList(indent: Int)
        /// 跨行的文字、嵌套和其他写法。
        case other
    }

    struct Item: Equatable {
        var text: String
        /// 含引号。
        var range: Range<Int>
        /// 不含引号。
        var inner: Range<Int>

        var quote: YAMLScalar.Quote = .none
    }

    var matter: FrontMatter {
        FrontMatter(range: range, fields: entries.map { .init(key: $0.key, value: $0.value, range: $0.range) })
    }

    /// 重复的键以第一个为准。
    func entry(_ key: String) -> Entry? { entries.first { $0.key == key } }

    /// 没有属性、没写完、或者两条 `---` 之间不像属性时是空的，整篇都是正文。
    init?(_ text: Units) {
        let start = text[0] == 0xFEFF ? 1 : 0
        guard text[start] == u("-") else { return nil }
        var line = LineCursor(text)
        line.next = start
        line.read()
        guard Self.isFence(line, in: text) else { return nil }
        let open = line.start
        var inner: [(start: Int, end: Int)] = []
        repeat {
            guard line.next < text.count else { return nil }
            line.read()
            inner.append((line.start, line.end))
        } while !Self.isFence(line, in: text)
        inner.removeLast()
        // 开头是分隔线的正文里，两条线之间是普通文字。
        if let first = inner.first(where: { !text.isWhite($0.start, $0.end) && text.base[$0.start] != u("#") }) {
            guard FrontReader.key(text, first.start, first.end) != nil else { return nil }
        }
        // 混着账号块的也是正文，当属性读会把密码带进搜索。
        if inner.contains(where: { Credential.opener(text, $0.start, $0.end) != nil }) { return nil }
        (range, close, body) = (open..<line.end, line.start, line.next)
        (entries, hasOtherLines) = FrontReader.entries(text, inner, end: close)
    }

    private static func isFence(_ line: LineCursor, in text: Units) -> Bool {
        text.run(of: u("-"), at: line.start) == 3 && line.isBlank(from: line.start + 3)
    }

    /// 标签写在 `tags` 或 `tag` 里，可以是列表，也可以是逗号、空格隔开的一行。
    func tags(in text: Units) -> [Item] {
        entries.filter { ["tags", "tag"].contains($0.key.lowercased()) }.flatMap { entry -> [Item] in
            if case .list = entry.value { return entry.items }
            guard case .scalar(let quote) = entry.shape else { return [] }
            let side = quote == .none ? 0 : 1
            var words: [Item] = [], start = entry.valueRange.lowerBound + side
            let end = entry.valueRange.upperBound - side
            for at in start...max(start, end) {
                let scalar = at < end ? text.scalar(at: at).0 : ","
                guard scalar.isWhite || scalar == "," || scalar == "，" || scalar == "、" else { continue }
                if start < at { words.append(Item(text: text.string(start, at), range: start..<at, inner: start..<at)) }
                start = at + 1
            }
            return words
        }
    }
}
