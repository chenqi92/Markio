import Foundation
import MarkioText

/// 有哪些文档，各自叫什么、在哪里。
///
/// 都放在内存里，另存一份在盘上，下次打开不用重读每个文件。存不进去不算错：下次多读几个文件就补回来了。
final class Catalog: @unchecked Sendable {
    struct Row: Equatable, Sendable {
        var id: DocID
        var place: Place.ID
        var path: String
        /// 文件的大小和时间，没变就不用重读。空的是内容还没下载到这台设备上。
        var stamp = ""
        var hash = ""
        var title: String?
        var excerpt = ""
        var words = 0
        var aliases: [String] = []
        var modified = Date.now
        var opened: Date?
        /// 什么时候不见的。留着这一行，回来的时候还认得是同一篇。
        var gone: Date?

        /// 索引里的那一份是不是这个样子。
        var state: String { "\(hash) \(path)" }
    }

    /// 在盘上看到的一篇。没下载的没有内容。
    struct Seen: Sendable {
        var item: Folder.Item
        var reading: Reading?
    }

    private struct Spot: Hashable {
        var place: Place.ID
        var name: String
    }

    /// 不见了这么久就不再等它回来。
    private static let patience: TimeInterval = 90 * 86_400
    private static let columns = "id, place, path, stamp, hash, title, excerpt, words, aliases, modified, opened, gone"

    private let db: Database
    private let lock = NSRecursiveLock()
    private var isLoaded = false
    private var rows: [DocID: Row] = [:]
    private var paths: [Place.ID: [String: DocID]] = [:]
    /// 不见了的，按原来的位置和内容找。
    private var lostPaths: [Spot: DocID] = [:]
    private var lostHashes: [Spot: DocID] = [:]
    /// 冲突副本，和它原来那一篇的位置。
    private var copies: [DocID: String] = [:]
    private var others: [Place.ID: Set<String>] = [:]
    private var names: [Place.ID: Links.Catalog] = [:]
    private var sorted: [DocCard]?

    init(_ url: URL) throws {
        db = try .precious(url, layout: 1, schema: """
        CREATE TABLE docs (id TEXT PRIMARY KEY, place TEXT, path TEXT, stamp TEXT, hash TEXT, title TEXT, excerpt TEXT, words INTEGER,
                           aliases TEXT, modified REAL, opened REAL, gone REAL)
        """)
    }

    /// 第一次用到才读，打开应用时不等它。
    private func use<T>(_ work: () throws -> T) rethrows -> T {
        try lock.withLock {
            if !isLoaded { load() }
            return try work()
        }
    }

    private func load() {
        isLoaded = true
        let all = try? db.rows("SELECT \(Self.columns) FROM docs") { row -> Row? in
            guard let id = UUID(uuidString: row.text(0)), let place = UUID(uuidString: row.text(1)) else { return nil }
            return Row(
                id: id, place: place, path: row.text(2), stamp: row.text(3), hash: row.text(4), title: row.maybe(5), excerpt: row.text(6),
                words: row.int(7), aliases: row.text(8).split(separator: "\n").map(String.init), modified: row.date(9) ?? .distantPast,
                opened: row.date(10), gone: row.date(11))
        }
        for case let row? in all ?? [] {
            if let gone = row.gone, gone.timeIntervalSinceNow < -Self.patience {
                try? db.run("DELETE FROM docs WHERE id = ?", row.id)
            } else {
                insert(row)
            }
        }
    }

    // MARK: 取

    func row(_ id: DocID) -> Row? { use { rows[id].flatMap { $0.gone == nil ? $0 : nil } } }

    /// 不见了的也算，还在等它回来。
    func last(_ id: DocID) -> Row? { use { rows[id] } }

    func row(at path: String, in place: Place.ID) -> Row? { use { paths[place]?[path].flatMap { rows[$0] } } }

    func rows(in place: Place.ID) -> [String: Row] { use { (paths[place] ?? [:]).compactMapValues { rows[$0] } } }

    func card(_ id: DocID) -> DocCard? { row(id).map(card) }

    /// 最近改的在前。
    func cards(in place: Place.ID?) -> [DocCard] {
        use {
            let all = sorted ?? paths.values.flatMap(\.values).compactMap { rows[$0].map(card) }.sorted { a, b in
                let (old, new) = (b.modified.timeIntervalSinceReferenceDate, a.modified.timeIntervalSinceReferenceDate)
                return new == old ? a.path < b.path : new > old
            }
            sorted = all
            return place.map { place in all.filter { $0.place == place } } ?? all
        }
    }

    private func card(_ row: Row) -> DocCard {
        DocCard(
            id: row.id, place: row.place, path: row.path, name: row.title ?? Paths.stem(row.path), excerpt: row.excerpt, modified: row.modified,
            opened: row.opened, words: row.words, original: copies[row.id].flatMap { paths[row.place]?[$0] })
    }

    /// 找链接用的名单：文档、附件和别名都在里面。
    func links(in place: Place.ID) -> Links.Catalog {
        use {
            if let ready = names[place] { return ready }
            let docs = (paths[place] ?? [:]).values.compactMap { rows[$0] }
            var out = Links.Catalog(docs.map(\.path) + (others[place] ?? []))
            for doc in docs { for alias in doc.aliases { out.add(alias: alias, for: doc.path) } }
            names[place] = out
            return out
        }
    }

    // MARK: 记

    /// 看过一遍磁盘以后记下来。`known` 是看之前的样子：这期间又变过的不动，那是更新的。
    ///
    /// `missing` 是没看到的那些，内容一样的就是它改了名。返回真的记下的，和内容变过的。
    func record(_ seen: [Seen], in place: Place.ID, known: [String: Row], missing: inout [String: [Row]]) -> [(row: Row, reading: Reading?, isIncoming: Bool)] {
        use {
            var out = [(row: Row, reading: Reading?, isIncoming: Bool)]()
            for one in seen {
                let (path, hash) = (one.item.path, one.reading?.hash ?? "")
                let now = paths[place]?[path].flatMap { rows[$0] }
                guard now?.stamp == known[path]?.stamp, now?.id == known[path]?.id else { continue }
                var old = now
                if old == nil, one.item.size > 0, let match = missing[hash]?.popLast() {
                    // 这期间在应用里动过的，已经不是没看到的那一篇了。
                    if let row = rows[match.id], row.gone == nil, row.path == match.path, row.stamp == match.stamp { old = row }
                }
                let row = put(one, in: place, over: old)
                out.append((row, one.reading, now.map { !$0.hash.isEmpty && !hash.isEmpty && $0.hash != hash } ?? false))
            }
            store(out.map(\.row))
            return out
        }
    }

    /// 应用自己刚写好的一篇。
    @discardableResult
    func note(_ item: Folder.Item, _ reading: Reading, in place: Place.ID, id: DocID? = nil) -> Row {
        use {
            let row = put(Seen(item: item, reading: reading), in: place, over: id.flatMap { rows[$0] } ?? paths[place]?[item.path].flatMap { rows[$0] })
            store([row])
            return row
        }
    }

    func rename(_ id: DocID, to item: Folder.Item) {
        use {
            guard var row = rows[id] else { return }
            (row.path, row.stamp, row.gone) = (item.path, item.stamp, nil)
            insert(row)
            store([row])
        }
    }

    /// 不在了。`known` 给了的，这期间又变过的不算。
    func lose(_ ids: [DocID], known: [DocID: Row]? = nil) {
        use {
            let lost = ids.compactMap { id -> Row? in
                guard var row = rows[id], row.gone == nil else { return nil }
                if let known = known?[id], known.path != row.path || known.stamp != row.stamp { return nil }
                row.gone = .now
                return row
            }
            lost.forEach(insert)
            store(lost)
        }
    }

    func open(_ id: DocID, at date: Date = .now) {
        use {
            guard rows[id]?.gone == nil, rows[id] != nil else { return }
            rows[id]?.opened = date
            sorted = nil
            store([rows[id]!])
        }
    }

    /// 文档以外的文件。只在内存里，看一遍磁盘就有了。
    func setOthers(_ paths: Set<String>, in place: Place.ID) {
        use {
            guard others[place] != paths else { return }
            (others[place], names[place]) = (paths, nil)
        }
    }

    func others(in place: Place.ID) -> Set<String> { use { others[place] ?? [] } }

    func addOther(_ path: String, in place: Place.ID) {
        use { if others[place, default: []].insert(path).inserted { names[place]?.add(path) } }
    }

    /// 断开了一处。行还留着，再连上时认得。
    func close(_ place: Place.ID) {
        use {
            lose(Array((paths[place] ?? [:]).values))
            (paths[place], others[place], names[place]) = (nil, nil, nil)
        }
    }

    // MARK: 里面

    private func put(_ seen: Seen, in place: Place.ID, over old: Row?) -> Row {
        let (item, reading) = (seen.item, seen.reading)
        var row = old ?? found(item, reading?.hash ?? "", in: place) ?? Row(id: fresh(item.path, in: place), place: place, path: item.path)
        (row.path, row.gone, row.modified) = (item.path, nil, item.isAway && old != nil ? row.modified : item.modified)
        if let reading {
            (row.stamp, row.hash, row.title, row.excerpt) = (item.stamp, reading.hash, reading.title, reading.excerpt)
            (row.words, row.aliases) = (reading.words, reading.aliases)
        }
        insert(row)
        return row
    }

    /// 以前在这里待过的。先看位置，再看内容。
    private func found(_ item: Folder.Item, _ hash: String, in place: Place.ID) -> Row? {
        let id = lostPaths[Spot(place: place, name: item.path)] ?? (item.size > 0 ? lostHashes[Spot(place: place, name: hash)] : nil)
        return id.flatMap { rows[$0] }
    }

    /// 从位置算出来：目录万一没了，重新建的还是同一个，历史也还对得上。
    private func fresh(_ path: String, in place: Place.ID) -> DocID {
        let bytes = Digest.sha256(Data("\(place) \(path.precomposedStringWithCanonicalMapping)".utf8))
        let id = bytes.withUnsafeBytes { UUID(uuid: $0.loadUnaligned(as: uuid_t.self)) }
        return rows[id] == nil ? id : UUID()
    }

    /// 放进内存里的几份名单。
    private func insert(_ row: Row) {
        let old = rows[row.id]
        if let old {
            if paths[old.place]?[old.path] == old.id { paths[old.place]?[old.path] = nil }
            let (spot, content) = (Spot(place: old.place, name: old.path), Spot(place: old.place, name: old.hash))
            if lostPaths[spot] == old.id { lostPaths[spot] = nil }
            if lostHashes[content] == old.id { lostHashes[content] = nil }
        }
        rows[row.id] = row
        sorted = nil
        if row.gone != nil {
            lostPaths[Spot(place: row.place, name: row.path)] = row.id
            if !row.hash.isEmpty { lostHashes[Spot(place: row.place, name: row.hash)] = row.id }
        } else {
            // 这个位置上原来记着别的一篇，它已经被盖掉了。
            if let other = paths[row.place]?[row.path], other != row.id { lose([other]) }
            paths[row.place, default: [:]][row.path] = row.id
        }
        copies[row.id] = Library.clashOriginal(of: row.path)
        if old?.path != row.path || old?.aliases != row.aliases || old?.gone != row.gone { names[row.place] = nil }
    }

    private func store(_ changed: [Row]) {
        if changed.isEmpty { return }
        try? db.transaction {
            for row in changed {
                try db.run(
                    "INSERT OR REPLACE INTO docs (\(Self.columns)) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)", row.id, row.place, row.path, row.stamp,
                    row.hash, row.title, row.excerpt, row.words, row.aliases.joined(separator: "\n"), row.modified, row.opened, row.gone)
            }
        }
    }
}
