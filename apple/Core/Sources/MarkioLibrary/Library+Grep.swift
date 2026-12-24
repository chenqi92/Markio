import Foundation
import MarkioText

/// 改了哪些文件，没改哪些、为什么。
public struct ReplaceReport: Sendable {
    public struct Changed: Hashable, Sendable {
        public var place: Place.ID
        public var path: String
        public var doc: DocID?
        /// 改了几处。
        public var count: Int
    }

    public struct Skipped: Hashable, Sendable {
        public var place: Place.ID
        public var path: String
        public var why: String
    }

    public var changed: [Changed] = []
    public var skipped: [Skipped] = []
    /// 怎么改回去。
    var undo: [Undo] = []
    /// 没改成的是第几件。
    var missed: [Int] = []
    /// 撤销的时候，没撤成的那几步。
    var stuck: [Undo] = []

    public init() {}

    /// 一共改了几处。
    public var count: Int { changed.reduce(0) { $0 + $1.count } }
    public var canUndo: Bool { !undo.isEmpty }

    struct Undo: Sendable {
        var place: Place.ID
        var doc: DocID
        /// 改完是哪一版，现在还是它才改回去。
        var version: String
        var edits: [TextEdit]
        /// 那时新建的，改回去就是收走。
        var isNew = false
    }
}

/// 照字面找，几个文件一起换。
extension Library {
    /// 照字面一个个文件找，照树里从上到下给出来。`glob` 是只看哪些文件。
    ///
    /// 取一个找一点，停下不取就停在那里，接着取就接着找；取的那个任务取消了马上停。正则写错了在这里就报。
    /// 正在打的字先存好再来找，看的是磁盘上的。
    public func grep(_ query: Query, in scope: Scope = .all, only glob: Glob = Glob("")) async throws -> AsyncThrowingStream<FileHits, any Error> {
        let finder: Finder
        do { finder = try Finder(query) } catch { throw Trouble(.other, error.text) }
        let (targets, away) = try await targets(scope, glob), sweep = Sweep(finder, targets), rest = Rest(away)
        return AsyncThrowingStream { [catalog = records.catalog] in
            if let one = await rest.take() { return one }
            guard var one = try await sweep.take() else { return nil }
            one.doc = one.doc ?? catalog.id(at: one.path, in: one.place)
            return one
        }
    }

    /// 够不着的来源，先说出来。
    private actor Rest {
        private var all: [FileHits]
        init(_ all: [FileHits]) { self.all = all }
        func take() -> FileHits? { all.popLast() }
    }

    private func targets(_ scope: Scope, _ glob: Glob) async throws -> (Targets, away: [FileHits]) {
        var (out, away) = (Targets(glob), [FileHits]())
        switch scope {
        case .all:
            for place in places {
                // 有一处够不着，别处的照样找。
                do { out.walks.append(try await walk(place.id)) } catch let trouble as Trouble { away.append(FileHits(place: place.id, path: "", hits: [], skipped: trouble.message)) }
            }
        case let .place(place): out.walks.append(try await walk(place))
        case let .folder(path, place):
            let start = try path.isEmpty ? "" : Paths.check(path), one = try await walk(place, start)
            out.seesAside = one.walk.tree.isAside(start)
            out.walks.append(one)
        case let .docs(ids):
            var seen = Set<DocID>()
            for id in ids where seen.insert(id).inserted {
                if let file = file(id) {
                    out.ready.append(Target(place: id, path: file.url.lastPathComponent, doc: id, loose: file))
                } else if let known = records.catalog.known(id), !known.isGone, let folder = try? folder(known.place) {
                    let node = records.catalog.node(at: known.path, in: known.place)
                    out.ready.append(Target(place: known.place, path: known.path, doc: id, size: node?.size ?? 0, isAway: node?.isAway ?? false, folder: folder))
                }
            }
            out.ready.reverse()
        }
        return (out, away.reversed())
    }

    private func walk(_ place: Place.ID, _ start: String = "") async throws -> (place: Place.ID, folder: Folder, walk: FileTree.Walk) {
        let folder = try folder(place)
        var tree = try await tree(of: place)
        // 刚打开应用时名单不全，自己列一遍，不等每一篇都读完。
        if tree.isPartial { tree = try await folder.run { [catalog = records.catalog] in catalog.tree(try $0.list(), in: place) } }
        return (place, folder, FileTree.Walk(tree, under: start))
    }

    // MARK: 换

    /// 找到的都换掉。去掉了几处、几个文件的，就把剩下的给过来。
    ///
    /// 每个文件重新读、重新找，已经对不上的整个跳过。旧的一版都留着，开着的那几篇会收到 `.incoming`。
    public func replace(_ files: [FileHits], for query: Query, with words: String) async -> ReplaceReport {
        let finder: Finder
        do { finder = try Finder(query) } catch {
            var report = ReplaceReport()
            report.skipped = files.map { .init(place: $0.place, path: $0.path, why: error.text) }
            return report
        }
        return await rewrite(files.filter { !$0.hits.isEmpty }.map { file in
            Rewrite(place: file.place, path: file.path, doc: file.doc) { text in
                let units = Array(text.utf16), wanted = Set(file.hits.map(\.range))
                let found = Target.open(try finder.all(in: units), in: text, units, file.path).filter { wanted.contains($0.range) }
                if found.count < wanted.count { throw Self.changed }
                return finder.change(found, in: units, with: words).edits
            }
        })
    }

    /// 刚才那一次全部改回去。后来又改过的跳过，说出来。给出来的也能再撤销，就是重做。
    public func undo(_ report: ReplaceReport) async -> ReplaceReport {
        let steps = report.undo.filter { !$0.isNew }
        var done = await rewrite(steps.map { step in
            let path = records.catalog.known(step.doc)?.path ?? report.changed.first { $0.doc == step.doc }?.path ?? ""
            return Rewrite(place: step.place, path: path, doc: step.doc, version: step.version) { _ in step.edits }
        })
        done.stuck = done.missed.map { steps[$0] }
        done.add(await unmake(report.undo.filter(\.isNew)))
        return done
    }

    private static let changed = Trouble(.other, "后来又改过")

    /// 要改的一个文件。`edit` 说改哪几处，不能改就说为什么。
    struct Rewrite: Sendable {
        var place: Place.ID
        var path: String
        var doc: DocID?
        /// 必须还是这一版。
        var version: String?
        var edit: @Sendable (String) throws -> [TextEdit]
    }

    /// 一个个改。停下来了，没改到的也说出来。
    func rewrite(_ jobs: [Rewrite]) async -> ReplaceReport {
        var report = ReplaceReport()
        for (at, job) in jobs.enumerated() {
            do {
                if Task.isCancelled { throw Trouble(.other, "停下了，还没改到") }
                guard let (changed, undo) = try await rewrite(job) else { continue }
                report.changed.append(changed)
                report.undo.append(undo)
            } catch {
                report.missed.append(at)
                report.skipped.append(.init(place: job.place, path: job.path, why: Trouble.of(error, "“\(Paths.name(job.path))”").message))
            }
        }
        for place in Set(report.changed.map(\.place)) where sites[place] != nil { wrote(in: place) }
        return report
    }

    private func rewrite(_ job: Rewrite) async throws -> (ReplaceReport.Changed, ReplaceReport.Undo)? {
        if let doc = job.doc, let file = file(doc) { return try rewrite(job, file) }
        let folder = try writable(job.place)
        var id = job.doc
        if id == nil { id = try await self.id(of: job.path, in: job.place) }
        guard let id, let known = records.catalog.known(id), !known.isGone else { throw Trouble(.notFound, "不在了") }
        if rescued[id] != nil { throw Trouble(.other, "还有没存进去的字") }
        let done = try await folder.run { [records, reading = codings[id]] folder -> (count: Int, version: String, back: [TextEdit])? in
            for _ in 0..<4 {
                guard let item = folder.item(known.path) else { throw Trouble(.notFound, "不在了") }
                if item.isAway { throw Trouble(.other, "还没下载到这台设备上") }
                try Self.checkSize(item.size)
                let old = try folder.read(known.path)
                guard let (new, back) = try Self.apply(job, old, reading, known.path) else { return nil }
                records.keep(old, of: id, always: true)
                do { try folder.write(new, to: known.path, expect: .same(old)) } catch is Folder.Changed { continue }
                return (back.count, try records.note(known.path, new, in: known.place, id: id, folder).version, back)
            }
            throw Trouble(.other, "一直有人在改")
        }
        guard let done else { return nil }
        // 也许正在哪个窗口里开着。
        hub.tell(.incoming(doc: id))
        return (.init(place: known.place, path: known.path, doc: id, count: done.count), .init(place: known.place, doc: id, version: done.version, edits: done.back))
    }

    private func rewrite(_ job: Rewrite, _ file: Loose) throws -> (ReplaceReport.Changed, ReplaceReport.Undo)? {
        let id = file.entry.id, name = file.url.lastPathComponent, old = try file.read()
        if rescued[id] != nil { throw Trouble(.other, "还有没存进去的字") }
        guard let (new, back) = try Self.apply(job, old, codings[id], name) else { return nil }
        records.keep(old, of: id, always: true)
        try file.write(new)
        let version = Folder.version(new)
        loose[id]?.version = version
        hub.tell(.incoming(doc: id))
        return (.init(place: id, path: name, doc: id, count: back.count), .init(place: id, doc: id, version: version, edits: back))
    }

    /// 改完的样子，和怎么改回去。原来是什么编码还是什么编码，存不下的不硬来。
    private static func apply(_ job: Rewrite, _ old: Data, _ reading: TextCodec.Encoding?, _ path: String) throws -> (Data, [TextEdit])? {
        if let version = job.version, Folder.version(old) != version { throw changed }
        let (text, coding) = try Coding.read(old, hint: reading, path), edits = try job.edit(text).sorted { $0.range.lowerBound < $1.range.lowerBound }
        guard !edits.isEmpty else { return nil }
        guard let new = try? Edits.apply(edits, to: text) else { throw changed }
        if new == text { return nil }
        let units = Array(text.utf16)
        var (back, shift) = ([TextEdit](), 0)
        for edit in edits {
            let from = edit.range.lowerBound + shift, count = edit.text.utf16.count
            back.append(TextEdit(range: from..<from + count, text: String(decoding: units[edit.range], as: UTF16.self)))
            shift += count - edit.range.count
        }
        return (try Coding(coding.encoding, .mixed).data(new), back)
    }

    // MARK: 标签改名

    /// 全库改一个标签，`#项目` 改了，`#项目/甲` 跟着改。代码、公式、网址里的不是标签，不动。
    public func rename(tag old: String, to new: String) async throws -> ReplaceReport {
        let retag = try Retag(old, to: new)
        for place in places { try? await surveyed(place.id) }
        let ids = Set(try await ask(waiting: true) { try $0.docs(tagged: old) })
        return await rewrite(records.catalog.cards(in: nil).filter { ids.contains($0.id) }.map { card in
            Rewrite(place: card.place, path: card.path, doc: card.id) { try retag.edits(in: $0) }
        })
    }
}
