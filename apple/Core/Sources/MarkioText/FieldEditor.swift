import Foundation

/// 改一个属性。只动那一个字段，引号、列表的写法和换行符都照原来的样子。
struct FieldEditor {
    private let units: [UInt16]
    private let key: String
    private let front: Front?
    /// 整篇用的换行符，以第一处为准。
    private let newline: String

    init(_ text: String, _ key: String) {
        (units, self.key) = (text.units, key)
        front = Document.read(units) { Front($0) }
        let first = units.firstIndex(of: 10) ?? 0
        newline = first > 0 && units[first - 1] == 13 ? "\r\n" : "\n"
    }

    func set(_ value: FrontMatter.Value) throws(Edits.Failure) -> [TextEdit] {
        let edit: TextEdit
        if let entry = front?.entry(key) {
            if entry.value == value { return [] }
            edit = try change(entry, value)
        } else if let front {
            edit = TextEdit(range: front.close..<front.close, text: try line(value) + newline)
        } else {
            edit = TextEdit(range: start..<start, text: "---\(newline)\(try line(value))\(newline)---\(newline)")
        }
        guard reads(back: value, after: [edit]) else { throw .invalid }
        return [edit]
    }

    func remove() throws(Edits.Failure) -> [TextEdit] {
        let gone = front?.entries.filter { $0.key == key } ?? []
        guard let front, !gone.isEmpty else { return [] }
        if gone.count == front.entries.count, !front.hasOtherLines {
            let whole = [TextEdit(range: front.range.lowerBound..<front.body, text: "")]
            // 正文本身以 `---` 开头时，去掉整块会让正文变成属性，那就留一块空的。
            if reads(back: nil, after: whole) { return whole }
        }
        let edits = gone.reversed().map { TextEdit(range: $0.lines, text: "") }
        guard reads(back: nil, after: edits) else { throw .invalid }
        return edits
    }

    private var start: Int { units.first == 0xFEFF ? 1 : 0 }

    /// 改完再读一遍：这个字段得是要的值，别的字段和正文不能变。
    ///
    /// 写得进去不等于读得回来，例如带换行的 `raw` 可能把后面的字段也吞掉。
    private func reads(back value: FrontMatter.Value?, after edits: [TextEdit]) -> Bool {
        let changed = Edits.put(edits, in: units).units
        let after = Document.read(changed) { Front($0) }
        func others(_ front: Front?) -> [FrontMatter.Field] {
            (front?.entries ?? []).filter { $0.key != key }.map { .init(key: $0.key, value: $0.value, range: 0..<0) }
        }
        return after?.entry(key)?.value == value && others(after) == others(front)
            && changed[(after?.body ?? start)...].elementsEqual(units[(front?.body ?? start)...])
    }

    /// 新加的一行（列表可能是几行），不含最后的换行。
    private func line(_ value: FrontMatter.Value) throws(Edits.Failure) -> String {
        guard !key.trimmed.isEmpty, !key.unicodeScalars.contains(where: YAMLScalar.isControl) else { throw .invalid }
        return YAMLScalar.write(key, key.contains(":") ? .double : .none, inList: false) + ":" + (try afterColon(value, .none))
    }

    /// 冒号后面的内容，含开头的空格或换行。
    private func afterColon(_ value: FrontMatter.Value, _ quote: YAMLScalar.Quote) throws(Edits.Failure) -> String {
        switch value {
        case .text(let text): return text.isEmpty && quote == .none ? "" : " " + YAMLScalar.write(text, quote, inList: false)
        case .bool(let flag): return " \(flag)"
        case .number(let number):
            guard let written = YAMLScalar.write(number) else { throw .invalid }
            return " " + written
        case .list(let items):
            let written = items.map { YAMLScalar.write($0, quote, inList: true) }
            guard let indent = blockIndent, !items.isEmpty else { return " [\(written.joined(separator: ", "))]" }
            return written.map { "\(newline)\(String(repeating: " ", count: indent))- \($0)" }.joined()
        // 嵌套的内容带着自己的缩进，要另起一行。
        case .raw(let raw): return raw.hasPrefix(" ") || raw.hasPrefix("-") ? newline + raw : " " + raw
        }
    }

    /// 这篇里别的列表是不是每项一行，是就照着写。
    private var blockIndent: Int? {
        front?.entries.lazy.compactMap { if case .blockList(let indent) = $0.shape { indent } else { nil } }.first
    }

    private func change(_ entry: Front.Entry, _ value: FrontMatter.Value) throws(Edits.Failure) -> TextEdit {
        if case .list(let new) = value, !entry.items.isEmpty, !new.isEmpty, case .list = entry.value { return changeList(entry, new) }
        var quote = YAMLScalar.Quote.none, isInline = entry.shape == .flowList
        if case .scalar(let old) = entry.shape { (quote, isInline) = (old, true) }
        let written = try afterColon(value, quote)
        // 一行写完的只换值，冒号后面的空格和行尾的注释都留着。
        if isInline, written.hasPrefix(" ") { return TextEdit(range: entry.valueRange, text: String(written.dropFirst())) }
        return TextEdit(range: entry.afterColon..<entry.valueRange.upperBound, text: written)
    }

    /// 列表只动变了的那几项，前后没变的连引号带注释都留着。两边都不是空的。
    private func changeList(_ entry: Front.Entry, _ new: [String]) -> TextEdit {
        let old = entry.items
        let head = zip(old, new).prefix { $0.text == $1 }.count
        let tail = zip(old.reversed(), new.reversed()).prefix(min(old.count, new.count) - head).prefix { $0.text == $1 }.count
        // 原来每一项都用同一种引号时，新加的也用它。
        let quote = old.allSatisfy { $0.quote == old[0].quote } ? old[0].quote : .none
        let added = new[head..<new.count - tail].map { YAMLScalar.write($0, quote, inList: true) }
        var between = ", "
        if case .blockList(let indent) = entry.shape { between = newline + String(repeating: " ", count: indent) + "- " }
        let gone = old[head..<old.count - tail]
        if let first = gone.first, let last = gone.last {
            if !added.isEmpty { return TextEdit(range: first.range.lowerBound..<last.range.upperBound, text: added.joined(separator: between)) }
            // 只删：连同前面的分隔一起；删的是开头几项时，连同后面的分隔。
            let range = head > 0 ? end(of: old[head - 1], entry)..<end(of: last, entry) : first.range.lowerBound..<old[gone.endIndex].range.lowerBound
            return TextEdit(range: range, text: "")
        }
        // 只加：接在前一项后面；加在最前面时，放在第一项前面。
        let at = head > 0 ? end(of: old[head - 1], entry) : old[0].range.lowerBound
        return TextEdit(range: at..<at, text: added.map { head > 0 ? between + $0 : $0 + between }.joined())
    }

    /// 一项到哪里为止。每项一行的算到行尾，后面的注释跟着它走。
    private func end(of item: Front.Item, _ entry: Front.Entry) -> Int {
        guard case .blockList = entry.shape else { return item.range.upperBound }
        return units[item.range.upperBound...].firstIndex(where: isNewline) ?? units.count
    }
}
