import Foundation

/// 按下回车、退格、Tab，点了加粗、标题这些按钮，文字该怎么改。
///
/// 没有特别的就返回空的，照系统平常的来。回车是另起一段，不是换行：Markdown 里只换一行，前后还是同一段。
struct Page {
    let text: Units
    private let screen: Screen
    /// 每一块的第一行是全篇第几行，最后多一个总数。
    private let firsts: [Int]

    /// 一次按键要改的地方。
    struct Typed {
        /// 从前往后，互不重叠，位置都按改之前的算。
        var edits: [TextEdit]
        var select: Range<Int>
    }

    /// 一行的样子，位置按整篇算。
    struct Line {
        var look: PaintLine
        /// 引用、列表的记号过去以后，内容从哪里开始。
        var inner: Int
        /// 不含换行符。
        var tail: Int

        var start: Int { look.range.lowerBound }
        var kind: PaintKind { look.kind }
        var quote: Int { look.quote }
        var level: Int { look.level }
        var bullet: PaintBullet? { look.bullet }

        /// 正文是原样照抄的，里面的记号不当记号。
        var isVerbatim: Bool {
            switch kind {
            case .code, .credential, .fence, .front, .html, .math, .drawing: true
            default: false
            }
        }

        var isTable: Bool { kind == .tableHead || kind == .tableRule || kind == .table }
        var isBlank: Bool { kind == .gap || kind == .blank }
    }

    init(_ document: Document, _ text: Units) {
        self.text = text
        screen = Screen(document, ticket: 0, select: nil)
        var count = 0
        firsts = document.chunks.indices.map { chunk in
            defer { count += document.chunks[chunk].look(in: document.local(chunk, text)).rows.count }
            return count
        } + [count]
    }

    var count: Int { firsts[firsts.count - 1] }

    subscript(at: Int) -> Line {
        let chunk = min(firsts.last(at: at), firsts.count - 2)
        return screen.line(chunk, at - firsts[chunk], in: text)
    }

    func line(at place: Int) -> Int {
        let chunk = screen.chunk(at: place)
        return firsts[chunk] + screen.row(at: place, in: chunk, text)
    }

    /// 选区要在文字里面，不能切开一个字。
    func holds(_ select: Range<Int>) -> Bool {
        func isWhole(_ at: Int) -> Bool { at == text.count || at < text.count && text.base[at] & 0xFC00 != 0xDC00 }
        return select.lowerBound >= 0 && isWhole(select.lowerBound) && isWhole(select.upperBound)
    }

    func string(_ from: Int, _ to: Int) -> String { text.string(from, to) }

    /// 引用、列表记号和缩进过去以后，什么都没写。
    func isEmpty(_ line: Line) -> Bool { text.trim(line.inner, line.tail).0 >= line.tail }

    /// 换行符照这一篇原来的写法。
    var newline: String {
        guard let first = text.first(10, from: 0, to: text.count), first > 0, text.base[first - 1] == 13 else { return "\n" }
        return "\r\n"
    }

    /// 从行首到 `to`，引用的记号照抄，别的都换成空格：下一行用它开头，还在同一层里。
    func margin(_ line: Line, to: Int) -> String {
        String(string(line.start, to).map { $0 == ">" || $0 == "\t" ? $0 : " " })
    }

    // MARK: 列表

    /// 列表里的一项，连同它下面的，到哪一行为止（不含）。
    func itemEnd(_ at: Int) -> Int {
        let line = self[at]
        var end = at + 1
        while end < count {
            let next = self[end]
            guard next.quote >= line.quote, next.level > line.level || next.level == line.level && next.bullet == nil else { break }
            end += 1
        }
        return end
    }

    /// 同一个列表里的上一项。
    func item(before at: Int) -> Int? {
        let line = self[at]
        for before in (0..<at).reversed() {
            let other = self[before]
            if other.level < line.level || other.quote < line.quote { return nil }
            if other.level == line.level, other.bullet != nil { return before }
        }
        return nil
    }

    /// 这一行所在的那一项，从哪一行开始。
    func item(of at: Int) -> Int? {
        let level = self[at].level
        return level == 0 ? nil : (0...at).reversed().first { self[$0].level == level && self[$0].bullet != nil }
    }

    // MARK: 按键

    func press(_ key: TextKey, _ select: Range<Int>) -> Typed? {
        guard holds(select) else { return nil }
        switch key {
        case .enter: return enter(select)
        case .backspace: return backspace(select)
        case .tab: return tab(select, isDeeper: true)
        case .backTab: return tab(select, isDeeper: false)
        case .strong: return toggle(.strong, select)
        case .emphasis: return toggle(.emphasis, select)
        case .strike: return toggle(.strike, select)
        case .highlight: return toggle(.highlight, select)
        case .code: return toggle(.code, select)
        case .link: return link(select)
        case .body, .heading, .dots, .numbers, .tasks, .quote: return setBlock(key, select)
        case .check: return check(select.lowerBound)
        case .insert(let block): return insert(block, select)
        case .open(let block, let caret): return insert(block, select, caret: caret)
        }
    }
}

extension Page.Typed {
    /// 光标跟着文字走。
    static func keeping(_ edits: [TextEdit], _ select: Range<Int>) -> Self {
        let sorted = edits.sorted { ($0.range.lowerBound, $0.range.upperBound) < ($1.range.lowerBound, $1.range.upperBound) }
        let start = follow(sorted, select.lowerBound)
        return Self(edits: sorted, select: start..<max(start, follow(sorted, select.upperBound)))
    }

    /// 只挪光标。
    static func go(_ select: Range<Int>) -> Self { Self(edits: [], select: select) }

    /// 换掉一处，光标停在新字后面。
    static func put(_ text: String, _ range: Range<Int>) -> Self {
        let caret = range.lowerBound + text.utf16.count
        return Self(edits: [TextEdit(range: range, text: text)], select: caret..<caret)
    }

    /// 改完以后，原来在 `at` 的光标到了哪里。正好插在光标上的，光标在新字后面。
    private static func follow(_ edits: [TextEdit], _ at: Int) -> Int {
        var shift = 0
        for edit in edits {
            if edit.range.upperBound <= at {
                shift += edit.text.utf16.count - edit.range.count
            } else if edit.range.lowerBound < at {
                return edit.range.lowerBound + shift + edit.text.utf16.count
            }
        }
        return at + shift
    }
}
