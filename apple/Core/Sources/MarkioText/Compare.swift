/// 两份放在一起给人看，哪里不一样。
public enum Compare {
    /// `new` 里要标出来的几段。改动小的只标改过的词，改掉一大半的整行标，只差空白和换行的不标。
    public static func marks(from old: String, to new: String) -> [Range<Int>] {
        let (was, now) = (Merge.lines(old), Merge.lines(new))
        var starts = [0]
        for line in now { starts.append(starts[starts.count - 1] + line.utf16.count + 1) }
        var out = [Range<Int>]()
        for change in Merge.changes(was, now) where !change.new.isEmpty {
            let (before, after) = (was[change.old].joined(separator: "\n"), now[change.new].joined(separator: "\n"))
            out += parts(before, after).flatMap { solid(after, $0) }.map { shifted($0, by: starts[change.new.lowerBound]) }
        }
        return out
    }

    /// 旧字新字混在一起的一段。
    public struct Piece: Hashable, Sendable {
        public enum Sort: Sendable { case kept, gone, new }

        public var text: String
        public var sort: Sort

        public init(_ text: String, _ sort: Sort) { (self.text, self.sort) = (text, sort) }
    }

    /// 旧的和新的放在一篇里看：删掉的在前，添上的跟在后面。改动小的只拆到词，改掉一大半的整段换。
    public static func mixed(from old: String, to new: String) -> [Piece] {
        let (was, now) = (old.isEmpty ? [] : Merge.lines(old), new.isEmpty ? [] : Merge.lines(new))
        var (out, at) = ([Piece](), 0)
        func add(_ text: some StringProtocol, _ sort: Piece.Sort) {
            guard !text.isEmpty else { return }
            if out.last?.sort == sort { out[out.count - 1].text += text } else { out.append(Piece(String(text), sort)) }
        }
        // 每行都带着换行比，末行多出来的那个最后再去掉。
        func block(_ lines: ArraySlice<Substring>) -> String { lines.map { $0 + "\n" }.joined() }
        for change in Merge.changes(was, now) {
            add(block(was[at..<change.old.lowerBound]), .kept)
            at = change.old.upperBound
            let (before, after) = (block(was[change.old]), block(now[change.new]))
            let (olds, news) = (Merge.words(before), Merge.words(after)), changes = Merge.changes(olds, news)
            let same = news.count - changes.reduce(0) { $0 + $1.new.count }
            guard same * 2 >= max(olds.count, news.count) else {
                add(before, .gone)
                add(after, .new)
                continue
            }
            var word = 0
            for change in changes {
                add(olds[word..<change.old.lowerBound].joined(), .kept)
                add(olds[change.old].joined(), .gone)
                add(news[change.new].joined(), .new)
                word = change.old.upperBound
            }
            add(olds[word...].joined(), .kept)
        }
        add(block(was[at...]), .kept)
        if let last = out.indices.last, out[last].text.hasSuffix("\n") { out[last].text.removeLast() }
        return out.filter { !$0.text.isEmpty }
    }

    /// 这几行里改过的，位置从这几行开头算起。
    private static func parts(_ old: String, _ new: String) -> [Range<Int>] {
        let (was, now) = (Merge.words(old), Merge.words(new))
        let changes = Merge.changes(was, now)
        let kept = now.count - changes.reduce(0) { $0 + $1.new.count }
        guard kept * 2 >= max(was.count, now.count) else { return [0..<new.utf16.count] }
        var starts = [0]
        for word in now { starts.append(starts[starts.count - 1] + word.utf16.count) }
        return changes.map { starts[$0.new.lowerBound]..<starts[$0.new.upperBound] }
    }

    /// 一行一段，两头的空白去掉，剩不下字的不要。
    private static func solid(_ text: String, _ range: Range<Int>) -> [Range<Int>] {
        let units = Array(text.utf16)
        return range.split { units[$0] == 10 }.compactMap { line in
            func isBlank(_ at: Int) -> Bool { [9, 13, 32, 0x3000].contains(units[at]) }
            guard let first = line.first(where: { !isBlank($0) }), let last = line.last(where: { !isBlank($0) }) else { return nil }
            return first..<last + 1
        }
    }

    private static func shifted(_ range: Range<Int>, by step: Int) -> Range<Int> { range.lowerBound + step..<range.upperBound + step }
}
