import Foundation

/// 正在看的一行，和看到了哪里。制表符按 4 列一格算。
struct LineCursor {
    let text: Units

    private(set) var start = 0
    /// 不含换行符。
    private(set) var end = 0
    /// 下一行的开头。
    var next = 0

    private(set) var offset = 0
    private(set) var column = 0
    /// 从 `offset` 起第一个不是空白的字，和它在第几列。
    private(set) var head = 0
    private var headColumn = 0
    private(set) var isBlank = false
    /// 一个制表符只用掉了一半，剩下的列数要补成空格。
    private(set) var pad = 0

    init(_ text: Units) { self.text = text }

    var indent: Int { headColumn - column }
    var headUnit: UInt16 { head < end ? text.base[head] : 0 }

    mutating func read() {
        start = next
        var at = next
        while at < text.count, !isNewline(text.base[at]) { at += 1 }
        end = at
        if at < text.count { at += text.base[at] == 13 && text[at + 1] == 10 ? 2 : 1 }
        next = at
        // 文件开头的 BOM 不算内容。
        offset = start == 0 && text[0] == 0xFEFF ? 1 : start
        (column, head, headColumn, pad) = (0, start, 0, 0)
        findHead()
    }

    private mutating func findHead() {
        if head <= offset {
            (head, headColumn) = (offset, column)
            while head < end {
                let unit = text.base[head]
                if unit == 32 { headColumn += 1 } else if unit == 9 { headColumn += 4 - headColumn % 4 } else { break }
                head += 1
            }
        }
        isBlank = head >= end
    }

    /// 过去几个字。
    mutating func skip(to place: Int) {
        while offset < place, offset < end {
            column += text.base[offset] == 9 ? 4 - column % 4 : 1
            offset += 1
        }
        pad = 0
        findHead()
    }

    /// 过去几列。
    mutating func skip(columns: Int) {
        var left = columns
        while left > 0, offset < end {
            let width = text.base[offset] == 9 ? 4 - column % 4 : 1
            let used = min(left, width)
            (column, left, pad) = (column + used, left - used, width - used)
            if pad == 0 { offset += 1 }
        }
        findHead()
    }

    /// 紧挨着的一个空格，或者制表符的一列。
    mutating func skipBlank() {
        if offset < end, MarkioText.isBlank(text.base[offset]) { skip(columns: 1) }
    }

    mutating func skipQuoteMark() -> Bool {
        guard indent < 4, headUnit == u(">") else { return false }
        skip(to: head + 1)
        skipBlank()
        return true
    }

    /// 从 `from` 起到行尾都是空白。
    func isBlank(from: Int) -> Bool { text.skipBlanks(from, to: end) == end }

    var isMathFence: Bool { indent < 4 && headUnit == u("$") && text.run(of: u("$"), at: head) == 2 && isBlank(from: head + 2) }
}
