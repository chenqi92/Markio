import Foundation

/// 最小改动的编辑：只给出“把哪一段换成什么”，没提到的字一个不动。
///
/// 返回的几处从后往前、互不重叠，和 `TextChange.edits` 一样。已经是那个样子就是空的。
public enum Edits {
    public enum Failure: Error, Equatable, Sendable {
        /// 文字已经变了，手里的结果是旧的，要重新解析。
        case stale
        /// 要写的内容不合规矩，例如空的属性名、写进去就读不回来的值。
        case invalid
        /// 这种地方不能这么改，例如把裸网址换成站内链接。
        case unsupported
    }

    /// 改一个属性，没有就加上；整篇没有属性时在最前面加一块。
    public static func setField(_ key: String, to value: FrontMatter.Value, in text: String) throws(Failure) -> [TextEdit] {
        try FieldEditor(text, key).set(value)
    }

    /// 删一个属性，连同那几行。删完什么都不剩时，把整块属性也去掉。
    public static func removeField(_ key: String, in text: String) throws(Failure) -> [TextEdit] { try FieldEditor(text, key).remove() }

    public static func setTask(_ task: TaskItem, done: Bool, in text: String) throws(Failure) -> [TextEdit] {
        let units = text.units, mark = task.mark
        guard mark.count == 1, mark.lowerBound > 0, mark.upperBound < units.count,
            units[mark.lowerBound - 1] == u("["), units[mark.upperBound] == u("]")
        else { throw .stale }
        let isDone: Bool
        switch units[mark.lowerBound] {
        case u(" "): isDone = false
        case u("x"), u("X"): isDone = true
        default: throw .stale
        }
        return isDone == done ? [] : [TextEdit(range: mark, text: done ? "x" : " ")]
    }

    /// 改一个链接的目标，`#标题`、显示文字和其余写法都留着。`target` 是没有编码的路径或完整网址。
    ///
    /// 换成网址时原来的 `#标题` 不留。引用式链接改的是定义，用同一个定义的会一起变。
    public static func setTarget(of link: Link, to target: String, in text: String) throws(Failure) -> [TextEdit] {
        let links = analyze(text).links
        guard links.contains(link) else { throw .stale }
        guard !target.trimmed.isEmpty, !target.unicodeScalars.contains(where: YAMLScalar.isControl) else { throw .invalid }
        if link.kind == .auto, !Target.hasScheme(target) { throw .unsupported }
        // 目标藏在引用的写法里，没找到该改哪几个字。
        if link.targetRange.isEmpty, !link.target.isEmpty { throw .unsupported }
        return try LinkWriter.edits(text.units, links, [link.targetRange: target])
    }

    /// 原来那一段现在在哪里。先比前后没动过的，都不是的，两份里都正好只有一处一样的才算。说不清就是空的。
    public static func place(of range: Range<Int>, in was: String, now: String) -> Range<Int>? {
        let (old, new) = (was.units, now.units)
        guard range.lowerBound >= 0, range.upperBound <= old.count, !range.isEmpty else { return nil }
        var (head, tail) = (0, 0)
        while head < min(old.count, new.count), old[head] == new[head] { head += 1 }
        if range.upperBound <= head { return range }
        while tail < min(old.count, new.count) - head, old[old.count - 1 - tail] == new[new.count - 1 - tail] { tail += 1 }
        if range.lowerBound >= old.count - tail { return range.lowerBound + new.count - old.count..<range.upperBound + new.count - old.count }
        let own = Array(old[range])
        func only(_ all: [UInt16]) -> Range<Int>? {
            var (found, at) = (Range<Int>?.none, 0)
            while at + own.count <= all.count {
                if all[at] == own[0], all[at..<at + own.count].elementsEqual(own) {
                    if found != nil { return nil }
                    found = at..<at + own.count
                }
                at += 1
            }
            return found
        }
        return only(old) == nil ? nil : only(new)
    }

    /// 几处一起改完。顺序不限，位置都按改之前的算；出界、切在字中间、互相重叠的一处也不改，报 `invalid`。
    /// 同一处的几个插入按给出的顺序排。
    public static func apply(_ edits: [TextEdit], to text: String) throws(Failure) -> String {
        let units = text.units
        func isEdge(_ at: Int) -> Bool { at == units.count || at >= 0 && at < units.count && units[at] & 0xFC00 != 0xDC00 }
        let sorted = edits.enumerated().sorted { one, other in
            let (a, b) = (one.element.range, other.element.range)
            return (a.lowerBound, a.upperBound, one.offset) < (b.lowerBound, b.upperBound, other.offset)
        }
        var out: [UInt16] = [], from = 0
        for (_, edit) in sorted {
            guard edit.range.lowerBound >= from, isEdge(edit.range.lowerBound), isEdge(edit.range.upperBound) else { throw .invalid }
            out += units[from..<edit.range.lowerBound]
            out += edit.text.utf16
            from = edit.range.upperBound
        }
        return String(units: out + units[from...])
    }

    /// 已经知道没有错的几处，从后往前排好了。
    static func put(_ edits: [TextEdit], in units: [UInt16]) -> String {
        var out = units
        for edit in edits { out.replaceSubrange(edit.range, with: edit.text.utf16) }
        return String(units: out)
    }
}
