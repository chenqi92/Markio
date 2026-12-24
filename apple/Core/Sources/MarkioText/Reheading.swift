import Foundation

/// 一篇里有个标题换了说法，指着它的链接怎么跟着写。规则和用例在 `dialect/heading.json`，几端一样。
///
/// 原来写标题原文的还写原文，写锚点的还写锚点。同名的几个标题会重新编号，指着没改的那几个的也跟着对。
/// 原来就断着、有歧义的不动，猜错了比断着更糟。
public struct Reheading: Sendable {
    /// 一篇里改哪几处，从后往前排。`left` 是该改却写不进去的，位置是整个链接。
    public struct Change: Sendable {
        public var edits: [TextEdit]
        public var left: [Range<Int>]
    }

    private let path: String
    private let (before, after): ([Heading], [Heading])
    private let (old, new): (HeadingIndex, HeadingIndex)
    private let files: Links.Catalog

    /// `path` 是标题在哪一篇。前后要一个对一个、只换了一个，多了少了就认不出谁是谁，返回空的。
    public init?(_ path: String, from before: [Heading], to after: [Heading], in files: Links.Catalog) {
        guard before.count == after.count, zip(before, after).filter({ !Links.isSame($0.text, $1.text) }).count == 1 else { return nil }
        (self.path, self.before, self.after, self.files) = (path, before, after, files)
        (old, new) = (HeadingIndex(before), HeadingIndex(after))
    }

    /// `text` 是 `place` 这一篇的全文，标题在这一篇里的话，要是已经改过的样子。
    public func change(_ text: String, at place: String) -> Change {
        let units = text.units, links = analyze(text).links
        var (wanted, holders) = ([Range<Int>: String](), [Range<Int>: Range<Int>]())
        var left: [Range<Int>] = []
        for link in links where !link.isExternal {
            guard let anchor = link.anchor, let at = old.find(anchor), new.find(anchor) != at, points(link, from: place) else { continue }
            guard let range = Self.anchorRange(link, units) else { left.append(link.range); continue }
            // 几个引用式链接共用一处定义，只改一次。
            if wanted[range] != nil { continue }
            guard let fresh = rename(anchor, to: at, link, units, range) else { left.append(link.range); continue }
            (wanted[range], holders[range]) = (fresh, link.range)
        }
        var edits = wanted.map { TextEdit(range: $0, text: $1) }.sorted { $0.range.lowerBound > $1.range.lowerBound }
        if !edits.isEmpty, !readsBack(Edits.put(edits, in: units), links, place) {
            // 有一处写进去就不成链接了，那就一处处来，能改的都改。
            edits = edits.filter { edit in
                if readsBack(Edits.put([edit], in: units), links, place, only: edit.range) { return true }
                left.append(holders[edit.range]!)
                return false
            }
        }
        return Change(edits: edits, left: left.sorted { $0.lowerBound < $1.lowerBound })
    }

    private func points(_ link: Link, from place: String) -> Bool {
        if link.target.isEmpty { return Links.isSame(place, path) }
        return LinkFinder(files: files).find(link.target, from: place)?.only.map { Links.isSame($0, path) } ?? false
    }

    /// 井号后面到哪里为止，两头的空格不算。写成 `&#35;` 这样的不认。
    private static func anchorRange(_ link: Link, _ text: [UInt16]) -> Range<Int>? {
        // 双链里井号前面可以空着。
        guard let hash = text[link.targetRange.upperBound...].firstIndex(where: { !isSpace($0) }), text[hash] == u("#") else { return nil }
        var (from, to) = (hash + 1, LinkPlace(link, in: text).anchorEnd(text, hash))
        while from < to, isSpace(text[from]) { from += 1 }
        while to > from, isSpace(text[to - 1]) { to -= 1 }
        return from < to ? from..<to : nil
    }

    /// 新的锚点怎么写。写不了就是空的。
    private func rename(_ anchor: String, to at: Int, _ link: Link, _ text: [UInt16], _ range: Range<Int>) -> String? {
        let place = LinkPlace(link, in: text), like = String(units: text[range])
        for name in names(anchor, at, isWiki: place == .wiki) where new.find(name) == at {
            if place != .wiki { return place.write(name, like: like, isCareful: false) }
            // 双链里这几个字没法直接写。
            if !name.unicodeScalars.contains(where: { "|[]".unicodeScalars.contains($0) || YAMLScalar.isControl($0) }) { return name }
        }
        return nil
    }

    /// 可以写成什么，最像原来的在前面。
    private func names(_ anchor: String, _ at: Int, isWiki: Bool) -> [String] {
        let (was, now) = (before[at], after[at]), wanted = anchor.trimmed
        let chain = old.chain(wanted)
        // `二章#小结` 这样一层层写的，只换变了的那一层。
        let nested = chain.count > 1 ? chain.map { before[$0.at].text == after[$0.at].text ? $0.part : after[$0.at].text.trimmed }.joined(separator: "#") : nil
        let isText = Links.key(wanted) == Links.key(was.text.trimmed), isAnchor = Links.isSame(wanted, was.anchor)
        let both = isText && isAnchor ? isWiki : isText
        return [nested].compactMap(\.self) + (both ? [now.text.trimmed, now.anchor] : [now.anchor, now.text.trimmed])
    }

    /// 改完重新解析一遍：链接一个不多一个不少，该指哪个标题的指到了，别的没变。
    private func readsBack(_ text: String, _ links: [Link], _ place: String, only: Range<Int>? = nil) -> Bool {
        let now = analyze(text).links
        return now.count == links.count && zip(links, now).allSatisfy { was, now in
            guard now.kind == was.kind, now.target == was.target, now.label == was.label || was.label == nil else { return false }
            if now.anchor == was.anchor { return true }
            guard let (a, b) = was.anchor.flatMap({ a in now.anchor.map { (a, $0) } }), let at = old.find(a) else { return false }
            return new.find(b) == at
        }
    }
}

extension Edits {
    /// 第几个标题改叫什么。井号、收尾的井号、下面画的线都留着。
    public static func setHeading(_ at: Int, to name: String, in text: String) throws(Failure) -> [TextEdit] {
        let units = text.units, headings = analyze(text).headings, name = name.trimmed
        guard headings.indices.contains(at) else { throw .stale }
        guard !name.isEmpty, !name.unicodeScalars.contains(where: YAMLScalar.isControl) else { throw .invalid }
        guard let range = words(of: headings[at], units) else { throw .unsupported }
        let edit = TextEdit(range: range, text: name)
        if units[range].elementsEqual(name.utf16) { return [] }
        // 写进去还得是同一级的标题，别的标题一个不动。
        let after = analyze(put([edit], in: units)).headings
        guard after.count == headings.count, after[at].level == headings[at].level, !after[at].text.trimmed.isEmpty,
              zip(headings, after).enumerated().allSatisfy({ $0.offset == at || $0.element.0.text == $0.element.1.text }) else { throw .invalid }
        return [edit]
    }

    /// 标题的字在哪里，不算记号。写了好几行的不认。
    private static func words(of heading: Heading, _ text: [UInt16]) -> Range<Int>? {
        var (from, to) = (heading.range.lowerBound, heading.range.upperBound)
        func isBlank(_ at: Int) -> Bool { isSpace(text[at]) }
        while from < to, isBlank(from) { from += 1 }
        while to > from, isBlank(to - 1) { to -= 1 }
        let marks = text[from..<to].prefix { $0 == u("#") }.count
        if (1...6).contains(marks), marks == heading.level, from + marks == to || isBlank(from + marks) {
            from += marks
            while from < to, isBlank(from) { from += 1 }
            let tail = text[from..<to].reversed().prefix { $0 == u("#") }.count
            if tail > 0, tail == to - from || isBlank(to - tail - 1) { to -= tail }
            while to > from, isBlank(to - 1) { to -= 1 }
            return from..<to
        }
        // 下面画线的：字在头一行，线在第二行。
        let lines = text[from..<to].split(omittingEmptySubsequences: false) { $0 == 10 || $0 == 13 }.filter { !$0.isEmpty }
        guard lines.count == 2, let first = lines.first else { return nil }
        to = first.endIndex
        while to > from, isBlank(to - 1) { to -= 1 }
        return from..<to
    }
}
