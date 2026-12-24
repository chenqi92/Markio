import Foundation
import MarkioText

/// 把一个标签改成另一个名字。规则和用例在 `dialect/retag.json`，几端一样。
struct Retag: Sendable {
    private let (old, new): ([String], String)

    init(_ old: String, to new: String) throws(Trouble) {
        let clean = { (name: String) in name.trimmingCharacters(in: CharacterSet(charactersIn: "#/ \n\t")) }
        (self.old, self.new) = (Self.parts(clean(old)), clean(new))
        if self.new.isEmpty { throw Trouble(.invalidName, "要有个名字") }
        // 写在正文里还得认得出是这一个标签。
        guard !self.old.isEmpty, analyze("#\(self.new)").tags.map(\.name) == [self.new] else { throw Trouble(.invalidName, "“\(self.new)”不能当标签：空格、标点和全是数字的都不行") }
    }

    /// 一篇里要改的几处。位置由分析器给。
    func edits(in text: String) throws -> [TextEdit] {
        let units = Array(text.utf16), tags = analyze(text).tags, hits = tags.map { hit($0, units) }
        let edits = zip(tags, hits).compactMap { tag, range in range.map { TextEdit(range: $0, text: new) } }.filter { String(decoding: units[$0.range], as: UTF16.self) != new }
        if edits.isEmpty { return [] }
        let want = zip(tags, hits).map { tag, range in range == nil ? tag.name : ([new] + Self.parts(tag.name).dropFirst(old.count)).joined(separator: "/") }
        guard let after = try? Edits.apply(edits, to: text), analyze(after).tags.map({ Self.parts($0.name) }) == want.map(Self.parts) else {
            throw Trouble(.other, "改了以后认不出来，没有动")
        }
        return edits
    }

    /// 前几层是不是它。是的话，这几层在原文的哪里，井号不算。
    private func hit(_ tag: Tag, _ text: [UInt16]) -> Range<Int>? {
        let parts = Self.parts(tag.name)
        guard parts.count >= old.count, zip(parts, old).allSatisfy({ Index.tagKey($0) == Index.tagKey($1) }) else { return nil }
        let (hash, slash) = (UInt16(UInt8(ascii: "#")), UInt16(UInt8(ascii: "/")))
        guard let from = tag.range.first(where: { ![hash, slash, 32, 9].contains(text[$0]) }) else { return nil }
        var (at, left) = (from, old.count)
        while at < tag.range.upperBound {
            if text[at] == slash, at > from, text[at - 1] != slash { left -= 1 }
            if left == 0 { break }
            at += 1
        }
        while at > from, [slash, 32, 9].contains(text[at - 1]) { at -= 1 }
        return from..<at
    }

    private static func parts(_ name: String) -> [String] { name.split(separator: "/").map(String.init) }
}
