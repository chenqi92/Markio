import Foundation
import MarkioText

/// 一个标题要换说法，动到哪些地方。先给人看，去掉不要的再换。
public struct Retitling: Sendable {
    /// 要改的一处。
    public struct Line: Identifiable, Hashable, Sendable {
        public var id: String
        /// 在哪一行，这一行现在什么样，要换掉的是哪几个字。
        public var hit: FileHits.Hit
        /// 换成什么。
        public var new: String
        /// 标题自己。去掉它就什么都不改。
        public var isHeading = false
    }

    public struct File: Identifiable, Sendable {
        public var place: Place.ID
        public var path: String
        public var doc: DocID
        public var lines: [Line]
        /// 看的时候是哪一版，改的时候得还是它。
        var version: String

        public var id: DocID { doc }
    }

    /// 该跟着改、却改不了的一篇，说为什么。
    public struct Left: Hashable, Sendable {
        public var path: String
        public var doc: DocID
        public var why: String
    }

    /// 标题在的那一篇排最前面。
    public var files: [File] = []
    public var left: [Left] = []

    /// 要跟着改的链接有几处，标题自己不算。
    public var links: Int { files.reduce(0) { $0 + $1.lines.count { !$0.isHeading } } }
}

/// 标题换了说法，指着它的链接一起换。
extension Library {
    /// 第几个标题改叫 `name`，要动哪里。什么都不写。
    public func retitling(_ id: DocID, heading at: Int, to name: String) async throws -> Retitling {
        try await retitling(id) { text throws(Trouble) in
            do throws(Edits.Failure) {
                let edits = try Edits.setHeading(at, to: name, in: text), after = try Edits.apply(edits, to: text)
                return (analyze(text).headings, after, edits.first)
            } catch {
                switch error {
                case .stale: throw Trouble(.other, "这个标题已经不在了")
                case .unsupported: throw Trouble(.other, "写了好几行的标题，请在正文里改")
                case .invalid: throw Trouble(.invalidName, "标题不能这样写")
                }
            }
        }
    }

    /// 标题已经在文件里改好了，`was` 是改之前的那些标题。认不出改的是哪一个，或者没有要跟着改的，就是空的。
    public func retitling(_ id: DocID, was: [Heading]) async throws -> Retitling {
        try await retitling(id) { text throws(Trouble) in (was, text, nil) }
    }

    private typealias Plan = @Sendable (String) throws(Trouble) -> (before: [Heading], after: String, own: TextEdit?)

    private func retitling(_ id: DocID, _ plan: @escaping Plan) async throws -> Retitling {
        guard let place = records.catalog.known(id)?.place else { throw Self.gone }
        let folder = try writable(place)
        // 名单不全，会把有歧义的链接当成没有歧义。
        try await surveyed(place)
        guard let known = records.catalog.known(id), !known.isGone else { throw Self.gone }
        let names = records.catalog.links(in: place), tails = Set(([known.path] + (records.catalog.row(id)?.aliases ?? [])).map(Index.tail))
        let others = Set(try await ask(waiting: true) { try $0.mentions(of: tails, in: place) }.map(\.doc)).subtracting([id])
            .compactMap { records.catalog.row($0) }.sorted { Natural.compare($0.path, $1.path) == .orderedAscending }
        let busy = Set(rescued.keys), codings = codings
        return try await folder.run { folder in
            var out = Retitling()
            let data = try folder.read(known.path), text = try Coding.read(data, hint: codings[id], known.path).text
            let (before, after, own) = try plan(text)
            guard let job = Reheading(known.path, from: before, to: analyze(after).headings, in: names) else { return out }
            var edits = job.change(after, at: known.path).edits
            if let own {
                // 按改完的样子算的，挪回现在的位置。写在标题自己里面的不动。
                let end = own.range.lowerBound + own.text.utf16.count, shift = own.text.utf16.count - own.range.count
                edits = edits.filter { $0.range.upperBound <= own.range.lowerBound || $0.range.lowerBound >= end }.map {
                    $0.range.lowerBound >= end ? TextEdit(range: $0.range.lowerBound - shift..<$0.range.upperBound - shift, text: $0.text) : $0
                } + [own]
            }
            if let one = Self.file(known.path, id, place, edits, text, Folder.version(data), heading: own?.range) { out.files.append(one) }
            for row in others {
                try Task.checkCancellation()
                func leave(_ why: String) { out.left.append(.init(path: row.path, doc: row.id, why: why)) }
                do {
                    guard let item = folder.item(row.path) else { continue }
                    if item.isAway { leave("还没下载到这台设备上"); continue }
                    let data = try folder.read(row.path), text = try Coding.read(data, hint: codings[row.id], row.path).text, change = job.change(text, at: row.path)
                    if change.edits.isEmpty, change.left.isEmpty { continue }
                    if busy.contains(row.id) { leave("还有没存进去的字"); continue }
                    if !change.left.isEmpty { leave("有 \(change.left.count) 处写不进去") }
                    if let one = Self.file(row.path, row.id, place, change.edits, text, Folder.version(data)) { out.files.append(one) }
                } catch let trouble as Trouble { leave(trouble.message) }
            }
            return out
        }
    }

    private static func file(_ path: String, _ id: DocID, _ place: Place.ID, _ edits: [TextEdit], _ text: String, _ version: String, heading: Range<Int>? = nil) -> Retitling.File? {
        if edits.isEmpty { return nil }
        let sorted = edits.sorted { $0.range.lowerBound < $1.range.lowerBound }
        let hits = Lines.show(sorted.map { Hit(range: $0.range, groups: []) }, in: Array(text.utf16))
        let lines = zip(sorted, hits).map { edit, hit in Retitling.Line(id: "\(id):\(edit.range.lowerBound)", hit: hit, new: edit.text, isHeading: edit.range == heading) }
        return .init(place: place, path: path, doc: id, lines: lines, version: version)
    }

    /// 照看过的改，`leaving` 是去掉的几处。看过以后又变了的跳过，说出来。
    ///
    /// 先改标题在的那一篇，它没改成就一处都不动。能用 `undo` 一次改回去。
    public func retitle(_ plan: Retitling, leaving: Set<Retitling.Line.ID> = []) async -> ReplaceReport {
        let jobs = plan.files.compactMap { file -> Rewrite? in
            let edits = file.lines.filter { !leaving.contains($0.id) }.map { TextEdit(range: $0.hit.range, text: $0.new) }
            return edits.isEmpty ? nil : Rewrite(place: file.place, path: file.path, doc: file.doc, version: file.version) { _ in edits }
        }
        guard let first = plan.files.first, let heading = first.lines.first(where: \.isHeading) else { return await rewrite(jobs) }
        if leaving.contains(heading.id) { return ReplaceReport() }
        var report = await rewrite([jobs[0]])
        guard report.skipped.isEmpty else { return report }
        let rest = await rewrite(Array(jobs.dropFirst()))
        report.changed += rest.changed
        report.skipped += rest.skipped
        report.undo += rest.undo
        return report
    }
}
