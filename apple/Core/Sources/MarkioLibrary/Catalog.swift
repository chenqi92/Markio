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
        var order: Int?
        var isPinned = false
        var color: DocColor?
        var props: [String: FrontMatter.Value] = [:]

        /// 索引里的那一份是不是这个样子。
        var state: String { "\(hash) \(path)" }
    }

    /// 有编号的一个：文档，或者打开过的文字文件。
    struct Known: Sendable {
        var id: DocID
        var place: Place.ID
        var path: String
        var hash: String
        /// 不见了，还在等它回来。
        var isGone: Bool
    }

    /// 打开过的、不是文档的文字文件。编号由位置算出来，记下来是为了改名以后还是它。
    struct Paper: Equatable, Sendable {
        var id: DocID
        var place: Place.ID
        var path: String
        var stamp = ""
        /// 上次看的时候是哪一版。只在内存里，重新打开应用以后要再读一次才知道。
        var hash = ""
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

    private enum Step { case put(FileNode), drop(String) }

    /// 不见了这么久就不再等它回来。
    private static let patience: TimeInterval = 90 * 86_400
    static let currentLayout = 2
    private static let columns = "id, place, path, stamp, hash, title, excerpt, words, aliases, modified, opened, gone, sort_order, pinned, color, props"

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
    private var papers: [DocID: Paper] = [:]
    private var paperSpots: [Spot: DocID] = [:]
    private var files: [Place.ID: Files] = [:]
    /// 上次看磁盘是什么样，和里面的依赖和产物。没变就不用再算一遍。
    private var listings: [Place.ID: (listing: Folder.Listing, aside: Set<String>)] = [:]
    /// 正看着磁盘的这会儿，应用自己动过什么。
    private var steps: [Place.ID: [Step]] = [:]
    private var names: [Place.ID: Links.Catalog] = [:]
    private var sorted: [DocCard]?

    init(_ url: URL) throws {
        db = try .precious(
            url,
            layout: Self.currentLayout,
            schema: """
            CREATE TABLE docs (id TEXT PRIMARY KEY, place TEXT, path TEXT, stamp TEXT, hash TEXT, title TEXT, excerpt TEXT, words INTEGER,
                               aliases TEXT, modified REAL, opened REAL, gone REAL,
                               sort_order INTEGER, pinned INTEGER NOT NULL DEFAULT 0, color TEXT, props TEXT NOT NULL DEFAULT '{}')
            """,
            migrate: Self.migrate
        )
        try db.run("CREATE TABLE IF NOT EXISTS papers (id TEXT PRIMARY KEY, place TEXT, path TEXT, stamp TEXT)")
    }

    /// 目录库结构升级（可重入：断在升级中间、部分列已加上时也不会报重复列错误）。
    static func migrate(_ db: Database, to step: Int) throws {
        if step == 2 {
            let existing = try db.tableColumns("docs")
            let additions: [(name: String, ddl: String)] = [
                ("sort_order", "ALTER TABLE docs ADD COLUMN sort_order INTEGER"),
                ("pinned", "ALTER TABLE docs ADD COLUMN pinned INTEGER NOT NULL DEFAULT 0"),
                ("color", "ALTER TABLE docs ADD COLUMN color TEXT"),
                ("props", "ALTER TABLE docs ADD COLUMN props TEXT NOT NULL DEFAULT '{}'"),
            ]
            for col in additions where !existing.contains(col.name) {
                try db.run(col.ddl)
            }
        }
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
        let known = try? db.rows("SELECT id, place, path, stamp FROM papers") { row -> Paper? in
            guard let id = UUID(uuidString: row.text(0)), let place = UUID(uuidString: row.text(1)) else { return nil }
            return Paper(id: id, place: place, path: row.text(2), stamp: row.text(3))
        }
        for case let paper? in known ?? [] { insert(paper) }
        var places: [String: Place.ID] = [:]
        let all = try? db.rows("SELECT \(Self.columns) FROM docs") { row -> Row? in
            let name = row.text(1)
            if places[name] == nil { places[name] = UUID(uuidString: name) }
            guard let id = UUID(uuidString: row.text(0)), let place = places[name] else { return nil }
            return Row(
                id: id, place: place, path: row.text(2), stamp: row.text(3), hash: row.text(4), title: row.maybe(5), excerpt: row.text(6),
                words: row.int(7), aliases: row.text(8).split(separator: "\n").map(String.init), modified: row.date(9) ?? .distantPast,
                opened: row.date(10), gone: row.date(11),
                order: row.isNull(12) ? nil : row.int(12),
                isPinned: row.int(13) != 0,
                color: DocColor(tag: row.maybe(14)),
                props: PropsCodec.decode(row.text(15)))
        }
        rows.reserveCapacity(all?.count ?? 0)
        // 几万篇一篇篇放进几份名单要好一会儿，还在的先一下子放好。
        for (place, live) in Dictionary(grouping: (all ?? []).compactMap { $0?.gone == nil ? $0 : nil }, by: \.place) {
            paths[place] = Dictionary(live.map { ($0.path, $0.id) }) { a, _ in a }
            for row in live where paths[place]?[row.path] == row.id {
                rows[row.id] = row
                copies[row.id] = Library.clashOriginal(of: row.path)
            }
        }
        for case let row? in all ?? [] where rows[row.id] == nil {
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

    func known(_ id: DocID) -> Known? {
        use {
            if let paper = papers[id] { return Known(id: id, place: paper.place, path: paper.path, hash: paper.hash, isGone: false) }
            return rows[id].map { Known(id: id, place: $0.place, path: $0.path, hash: $0.hash, isGone: $0.gone != nil) }
        }
    }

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
            opened: row.opened, words: row.words, original: copies[row.id].flatMap { paths[row.place]?[$0] },
            order: row.order, isPinned: row.isPinned, color: row.color, props: row.props)
    }

    /// 找链接用的名单：文档、附件和别名都在里面。
    func links(in place: Place.ID) -> Links.Catalog {
        use {
            if let ready = names[place] { return ready }
            let docs = (paths[place] ?? [:]).values.compactMap { rows[$0] }
            let others = files[place]?.all().filter { $0.kind != .folder && $0.kind != .doc && !$0.isAside }.map(\.path) ?? []
            var out = Links.Catalog(docs.map(\.path) + others)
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
            let known = id.flatMap { rows[$0] } ?? paths[place]?[item.path].flatMap { rows[$0] }
            if let id, papers[id] != nil { forget(paper: id) }
            let row = put(Seen(item: item, reading: reading), in: place, over: known ?? id.map { Row(id: $0, place: place, path: item.path) })
            store([row])
            return row
        }
    }

    func rename(_ id: DocID, to item: Folder.Item) {
        use {
            if var paper = papers[id] {
                drop(paper.path, in: paper.place)
                put(item, in: paper.place)
                (paper.path, paper.stamp) = (item.path, item.stamp)
                return keep(paper)
            }
            guard var row = rows[id] else { return }
            (row.path, row.stamp, row.gone) = (item.path, item.stamp, nil)
            insert(row)
            store([row])
        }
    }

    /// 一个文件挪过去了，有没有编号都行。
    func rename(_ old: String, to item: Folder.Item, in place: Place.ID) {
        use {
            if let id = id(at: old, in: place) { return rename(id, to: item) }
            drop(old, in: place)
            put(item, in: place)
        }
    }

    /// 本地没有文件的那几个（附件还没取），只在树上挪。
    func shift(_ old: String, to now: String, isFolder: Bool, in place: Place.ID) {
        use {
            let all = isFolder ? shelf(place).all(under: old) : (shelf(place).node(at: old).map { [$0] } ?? [])
            if isFolder { put(FileNode(now, .folder), in: place) }
            for var node in all {
                node.path = Links.moved(node.path, moving: old, to: now)
                put(node, in: place)
            }
            for var paper in Array(papers.values) where paper.place == place {
                let goal = Links.moved(paper.path, moving: old, to: now)
                if goal != paper.path {
                    paper.path = goal
                    keep(paper)
                }
            }
            drop(old, in: place)
            names[place] = nil
        }
    }

    /// 整个文件夹挪过去了。`there` 是挪完以后里面有什么。
    func rename(folder old: String, to new: String, _ there: Folder.Listing, in place: Place.ID) {
        use {
            let (items, all) = (Dictionary(there.items.map { ($0.path, $0) }) { a, _ in a }, shelf(place).all(under: old))
            put(FileNode(new, .folder), in: place)
            for node in all where node.kind == .folder { put(FileNode(Links.moved(node.path, moving: old, to: new), .folder), in: place) }
            for node in all where node.kind != .folder {
                var node = node
                node.path = Links.moved(node.path, moving: old, to: new)
                put(node, in: place)
            }
            for row in rows(in: place).values {
                let path = Links.moved(row.path, moving: old, to: new)
                if path != row.path, let item = items[path] { rename(row.id, to: item) }
            }
            for paper in papers.values where paper.place == place {
                let path = Links.moved(paper.path, moving: old, to: new)
                if path != paper.path, let item = items[path] { rename(paper.id, to: item) }
            }
            drop(old, in: place)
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

    /// 断开了一处。行还留着，再连上时认得。
    func close(_ place: Place.ID) {
        use {
            lose(Array((paths[place] ?? [:]).values))
            (paths[place], files[place], names[place], listings[place], steps[place]) = (nil, nil, nil, nil, nil)
        }
    }

    // MARK: 文件树

    func tree(in place: Place.ID) -> FileTree {
        use {
            _ = shelf(place)
            return files[place]!.tree(place)
        }
    }

    /// 要去看磁盘了。从这时起应用自己动过的，都以应用的为准：看到的可能是动之前的样子。
    func look(at place: Place.ID) { use { steps[place] = [] } }

    /// 看过一遍磁盘。返回里面的依赖和产物，和有没有哪里和上次不一样。
    func settle(_ listing: Folder.Listing, in place: Place.ID) -> (aside: Set<String>, isNew: Bool) {
        if let last = use({ listings[place] }), last.listing == listing, use({ steps[place]?.isEmpty == true && files[place]?.isWhole == true }) {
            use { steps[place] = nil }
            return (last.aside, false)
        }
        let aside = Skipped.aside(listing.items.map(\.path))
        return use {
            var new = lay(listing, aside, in: place)
            for step in steps.removeValue(forKey: place) ?? [] {
                switch step {
                case let .put(node): new.put(node)
                case let .drop(path): new.drop(path)
                }
            }
            (names[place], listings[place]) = (nil, (listing, aside))
            let isNew = files[place, default: Files()].replace(with: new)
            follow(listing, in: place)
            return (aside, isNew)
        }
    }

    /// 刚打开应用、还没看完磁盘时，拿刚列出来的摆一份，不记下来。
    func tree(_ listing: Folder.Listing, in place: Place.ID) -> FileTree {
        let aside = Skipped.aside(listing.items.map(\.path))
        return use {
            var all = lay(listing, aside, in: place)
            return all.tree(place)
        }
    }

    private func lay(_ listing: Folder.Listing, _ aside: Set<String>, in place: Place.ID) -> Files {
        var new = Files()
        new.isWhole = true
        for path in listing.folders { new.put(FileNode(path, .folder)) }
        if !listing.unseen.isEmpty {
            let old = shelf(place)
            for path in listing.unseen { for node in old.all(under: path) { new.put(node) } }
        }
        let known = paths[place] ?? [:]
        // 两个名字只差重音字母拼法的，只认前一个。
        new.fill(listing.items.lazy.map { item in
            var node = FileNode(item)
            node.isAside = !aside.isEmpty && aside.contains(item.path)
            if node.kind == .doc, !node.isAside { node.doc = known[item.path] }
            return node
        })
        return new
    }

    /// 一个文件夹下面的全部文件，依赖和产物也算。
    func files(under folder: String, in place: Place.ID) -> [String] { use { shelf(place).all(under: folder).filter { $0.kind != .folder }.map(\.path) } }

    /// 看过磁盘，确实没有。
    func isMissing(_ path: String, in place: Place.ID) -> Bool { use { files[place].map { $0.isWhole && $0.node(at: path) == nil } ?? false } }

    func node(at path: String, in place: Place.ID) -> FileNode? { use { shelf(place).node(at: path) } }

    /// 刚放进来、刚改过的一个，文档以外的。
    func put(_ item: Folder.Item, in place: Place.ID) {
        use {
            var node = FileNode(item)
            node.isAside = shelf(place).node(at: item.path)?.isAside ?? false
            put(node, in: place)
        }
    }

    func put(folder path: String, in place: Place.ID) { use { put(FileNode(path, .folder), in: place) } }

    /// 拿走一个文件，或者整个文件夹。文档另外用 `lose`。
    func drop(_ path: String, in place: Place.ID) {
        use {
            guard shelf(place).node(at: path) != nil else { return }
            files[place]?.drop(path)
            steps[place]?.append(.drop(path))
            names[place] = nil
        }
    }

    private func put(_ node: FileNode, in place: Place.ID) {
        let old = shelf(place).node(at: node.path)
        files[place]?.put(node)
        steps[place]?.append(.put(node))
        if old == nil, node.kind != .folder, node.kind != .doc { names[place]?.add(node.path) }
    }

    /// 还没看过磁盘的，先照记得的文档摆一份。
    private func shelf(_ place: Place.ID) -> Files {
        if let ready = files[place] { return ready }
        var new = Files()
        let nodes = (paths[place] ?? [:]).values.compactMap { rows[$0].map(Self.node) }
        for one in Dictionary(grouping: nodes, by: { Paths.folder($0.path) }).values { new.fill(one) }
        files[place] = new
        return new
    }

    private static func node(_ row: Row) -> FileNode {
        FileNode(row.path, .doc, size: Int(row.stamp.prefix { $0 != "-" }) ?? 0, modified: row.modified, doc: row.id, isAway: row.stamp.isEmpty)
    }

    // MARK: 文档以外的文字文件

    func paper(_ id: DocID) -> Paper? { use { papers[id] } }

    func papers(in place: Place.ID) -> [Paper] { use { papers.values.filter { $0.place == place } } }

    /// 这个位置上的有没有编号。
    func id(at path: String, in place: Place.ID) -> DocID? { use { paths[place]?[path] ?? paperSpots[Spot(place: place, name: path)] } }

    /// 第一次打开的给它一个编号，以后一直是它。
    func paper(at path: String, in place: Place.ID) -> Paper {
        use {
            if let known = paperSpots[Spot(place: place, name: path)].flatMap({ papers[$0] }) { return known }
            let new = Paper(id: fresh(path, in: place), place: place, path: path)
            keep(new)
            return new
        }
    }

    /// 读过、写过一次。`hash` 是那时的内容。
    func note(_ item: Folder.Item, hash: String, of id: DocID) {
        use {
            guard var paper = papers[id] else { return }
            (paper.path, paper.stamp, paper.hash) = (item.path, item.stamp, hash)
            keep(paper)
            put(item, in: paper.place)
        }
    }

    private func keep(_ paper: Paper) {
        insert(paper)
        try? db.run("INSERT OR REPLACE INTO papers VALUES (?, ?, ?, ?)", paper.id, paper.place, paper.path, paper.stamp)
    }

    private func insert(_ paper: Paper) {
        if let old = papers[paper.id], old.path != paper.path { paperSpots[Spot(place: old.place, name: old.path)] = nil }
        papers[paper.id] = paper
        paperSpots[Spot(place: paper.place, name: paper.path)] = paper.id
    }

    private func forget(paper id: DocID) {
        guard let paper = papers.removeValue(forKey: id) else { return }
        paperSpots[Spot(place: paper.place, name: paper.path)] = nil
        try? db.run("DELETE FROM papers WHERE id = ?", id)
    }

    /// 在别处改了名的：大小、时间和文件编号都没变，那就还是它。
    private func follow(_ listing: Folder.Listing, in place: Place.ID) {
        let lost = papers.values.filter { $0.place == place && !$0.stamp.isEmpty && files[place]?.node(at: $0.path) == nil }
        if lost.isEmpty { return }
        let items = Dictionary(grouping: listing.items) { Folder.lasting($0.stamp) }
        for paper in lost {
            guard let found = items[Folder.lasting(paper.stamp)], found.count == 1, paperSpots[Spot(place: place, name: found[0].path)] == nil else { continue }
            rename(paper.id, to: found[0])
        }
    }

    // MARK: 里面

    private func put(_ seen: Seen, in place: Place.ID, over old: Row?) -> Row {
        let (item, reading) = (seen.item, seen.reading)
        var row = old ?? found(item, reading?.hash ?? "", in: place) ?? adopted(item.path, in: place) ?? Row(id: fresh(item.path, in: place), place: place, path: item.path)
        (row.path, row.gone, row.modified) = (item.path, nil, item.isAway && old != nil ? row.modified : item.modified)
        if let reading {
            (row.stamp, row.hash, row.title, row.excerpt) = (item.stamp, reading.hash, reading.title, reading.excerpt)
            (row.words, row.aliases) = (reading.words, reading.aliases)
            (row.order, row.isPinned, row.color, row.props) = (reading.order, reading.isPinned, reading.color, reading.props)
        }
        insert(row)
        return row
    }

    /// 以前在这里待过的。先看位置，再看内容。
    private func found(_ item: Folder.Item, _ hash: String, in place: Place.ID) -> Row? {
        let id = lostPaths[Spot(place: place, name: item.path)] ?? (item.size > 0 ? lostHashes[Spot(place: place, name: hash)] : nil)
        return id.flatMap { rows[$0] }
    }

    /// 原来是文字文件，改名成了文档：编号跟着过来，以前的版本才接得上。
    private func adopted(_ path: String, in place: Place.ID) -> Row? {
        guard let id = paperSpots[Spot(place: place, name: path)] else { return nil }
        forget(paper: id)
        return Row(id: id, place: place, path: path)
    }

    /// 从位置算出来：目录万一没了，重新建的还是同一个，历史也还对得上。
    private func fresh(_ path: String, in place: Place.ID) -> DocID {
        let bytes = Digest.sha256(Data("\(place) \(path.precomposedStringWithCanonicalMapping)".utf8))
        let id = bytes.withUnsafeBytes { UUID(uuid: $0.loadUnaligned(as: uuid_t.self)) }
        return rows[id] == nil && papers[id] == nil ? id : UUID()
    }

    /// 放进内存里的几份名单。
    private func insert(_ row: Row) {
        let old = rows[row.id]
        if let old {
            if paths[old.place]?[old.path] == old.id {
                paths[old.place]?[old.path] = nil
                if files[old.place] != nil, row.gone != nil || row.path != old.path { drop(old.path, in: old.place) }
            }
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
            if let seen = files[row.place]?.node(at: row.path), row.stamp.isEmpty {
                // 没下载的，大小只有看磁盘时才知道。
                var seen = seen
                seen.doc = row.id
                put(seen, in: row.place)
            } else if files[row.place] != nil {
                put(Self.node(row), in: row.place)
            }
        }
        copies[row.id] = Library.clashOriginal(of: row.path)
        if old?.path != row.path || old?.aliases != row.aliases || old?.gone != row.gone { names[row.place] = nil }
    }

    private func store(_ changed: [Row]) {
        if changed.isEmpty { return }
        try? db.transaction {
            for row in changed {
                let orderVal: (any Storable)? = row.order
                let colorVal: (any Storable)? = row.color?.rawValue
                try db.run(
                    "INSERT OR REPLACE INTO docs (\(Self.columns)) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)", row.id, row.place, row.path, row.stamp,
                    row.hash, row.title, row.excerpt, row.words, row.aliases.joined(separator: "\n"), row.modified, row.opened, row.gone,
                    orderVal, row.isPinned, colorVal, PropsCodec.encode(row.props))
            }
        }
    }
}
