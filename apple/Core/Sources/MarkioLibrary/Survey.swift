import Foundation
import MarkioText

/// 看一遍文件夹，把目录和索引补到和磁盘一样。没变的文件只看时间，不重读。
struct Survey: Sendable {
    let place: Place.ID
    let folder: Folder
    let catalog: Catalog
    let index: Index
    var ledger: Ledger? = nil
    /// 有新的可以看了。第一次文件很多时，边看边出来。
    let changed: @Sendable () -> Void

    private static let batch = 32
    private static let width = max(2, min(ProcessInfo.processInfo.activeProcessorCount - 1, 6))

    /// 返回内容在别处变过的那几篇。
    func run() async throws -> [DocID] {
        // 先记下目录的样子再去看磁盘。这中间应用自己写过的会和它对不上，就不拿看到的去盖。
        let known = catalog.rows(in: place)
        catalog.look(at: place)
        var listing = try await folder.run { try $0.list() }
        if let laters = try? ledger?.laters(), !laters.isEmpty {
            Self.addLaters(laters, to: &listing)
        }
        // 索引开不了的时候只管目录，不能每一遍都把全部文件重读一次。
        let states = try? index.states(in: place)

        // 一看完名字就说一声，树先出来，内容慢慢读。
        let (aside, isNew) = catalog.settle(listing, in: place)
        if isNew { changed() }
        var docs = [String: Folder.Item]()
        for item in listing.items where Paths.isDoc(item.path) && !aside.contains(item.path) {
            // 两个名字只差重音字母拼法的，只认前一个。
            if docs[item.path] == nil { docs[item.path] = item }
        }

        let lost = known.values.filter { docs[$0.path] == nil && !listing.hides($0.path) }
        // 文件还在、只是不归我们管了的，也从目录里拿掉。
        let gone = lost.isEmpty ? [] : try await folder.run { folder in
            lost.filter { aside.contains($0.path) || Skipped.hides(path: $0.path) || !folder.has($0.path) }
        }
        var missing = Dictionary(grouping: gone) { $0.hash }
        let work = docs.values.filter { item in
            guard let row = known[item.path] else { return true }
            return !item.isAway && (row.stamp != item.stamp || states.map { $0[row.id] != row.state } == true)
        }.sorted { $0.modified.timeIntervalSinceReferenceDate > $1.modified.timeIntervalSinceReferenceDate }

        var incoming = [DocID]()
        try await withThrowingTaskGroup(of: [Catalog.Seen].self) { group in
            var (rest, running) = (work[...], 0)
            while true {
                while running < Self.width, !rest.isEmpty, !Task.isCancelled {
                    let batch = Array(rest.prefix(Self.batch))
                    rest = rest.dropFirst(Self.batch)
                    running += 1
                    group.addTask { try await folder.run { read(batch, $0) } }
                }
                guard running > 0, let seen = try await group.next() else { break }
                running -= 1
                incoming += take(seen, known, &missing)
            }
        }
        try Task.checkCancellation()

        catalog.lose(gone.map(\.id), known: Dictionary(uniqueKeysWithValues: gone.map { ($0.id, $0) }))
        let live = Set(catalog.rows(in: place).values.map(\.id))
        let stale = states?.keys.filter { !live.contains($0) } ?? []
        try? index.remove(stale)
        if !gone.isEmpty || !stale.isEmpty { changed() }
        return try await incoming + papers(listing)
    }

    /// 没取的附件也摆进名单：树上看得见，正文里的链接也认得出指的是它。
    private static func addLaters(_ laters: [Ledger.Later], to listing: inout Folder.Listing) {
        var here = Set(listing.items.map { $0.path.precomposedStringWithCanonicalMapping })
        var folders = Set(listing.folders.map { $0.precomposedStringWithCanonicalMapping })
        for one in laters {
            let norm = one.path.precomposedStringWithCanonicalMapping
            guard here.insert(norm).inserted else { continue }
            listing.items.append(Folder.Item(
                path: one.path, size: one.version.size, stamp: "",
                modified: one.version.modified ?? .distantPast, isAway: true, isLater: true
            ))
            var above = Paths.folder(norm)
            while !above.isEmpty, folders.insert(above).inserted {
                listing.folders.append(above)
                above = Paths.folder(above)
            }
        }
    }

    /// 打开过的文字文件里，内容在别处变过的。
    private func papers(_ listing: Folder.Listing) async throws -> [DocID] {
        let known = Dictionary(catalog.papers(in: place).filter { !$0.hash.isEmpty }.map { ($0.path, $0) }) { a, _ in a }
        if known.isEmpty { return [] }
        let work = listing.items.filter { item in known[item.path].map { !item.isAway && $0.stamp != item.stamp } ?? false }
        if work.isEmpty { return [] }
        return try await folder.run { folder in
            work.compactMap { item in
                guard let paper = known[item.path], let data = try? folder.read(item.path) else { return nil }
                let hash = Folder.version(data)
                // 看的这会儿应用自己又存过，那不算别处改的。
                guard catalog.paper(paper.id) == paper else { return nil }
                catalog.note(item, hash: hash, of: paper.id)
                return hash == paper.hash ? nil : paper.id
            }
        }
    }

    private func read(_ items: [Folder.Item], _ folder: Folder) -> [Catalog.Seen] {
        items.compactMap { item in
            if item.isAway { return Catalog.Seen(item: item) }
            // 刚被拿走的，下一遍再说。
            return (try? folder.read(item.path)).map { Catalog.Seen(item: item, reading: Reading($0)) }
        }
    }

    private func take(_ seen: [Catalog.Seen], _ known: [String: Catalog.Row], _ missing: inout [String: [Catalog.Row]]) -> [DocID] {
        let taken = catalog.record(seen, in: place, known: known, missing: &missing)
        // 索引坏了不耽误目录，下一遍会发现对不上，再补。
        try? index.put(taken.compactMap { one in one.reading.map { Index.Entry(row: one.row, reading: $0) } })
        if !taken.isEmpty { changed() }
        return taken.filter(\.isIncoming).map(\.row.id)
    }
}
