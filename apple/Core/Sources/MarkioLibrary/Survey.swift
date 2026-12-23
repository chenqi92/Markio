import Foundation
import MarkioText

/// 看一遍文件夹，把目录和索引补到和磁盘一样。没变的文件只看时间，不重读。
struct Survey: Sendable {
    let place: Place.ID
    let folder: Folder
    let catalog: Catalog
    let index: Index
    /// 有新的可以看了。第一次文件很多时，边看边出来。
    let changed: @Sendable () -> Void

    private static let batch = 32
    private static let width = max(2, min(ProcessInfo.processInfo.activeProcessorCount - 1, 6))

    /// 返回内容在别处变过的那几篇。
    func run() async throws -> [DocID] {
        // 先记下目录的样子再去看磁盘。这中间应用自己写过的会和它对不上，就不拿看到的去盖。
        let known = catalog.rows(in: place)
        let listing = try await folder.run { try $0.list() }
        // 索引开不了的时候只管目录，不能每一遍都把全部文件重读一次。
        let states = try? index.states(in: place)

        let aside = Skipped.aside(listing.items.map(\.path))
        var (docs, others) = ([String: Folder.Item](), Set<String>())
        for item in listing.items where !aside.contains(item.path) {
            // 两个名字只差重音字母拼法的，只认前一个。
            if Paths.isDoc(item.path) { if docs[item.path] == nil { docs[item.path] = item } } else { others.insert(item.path) }
        }
        catalog.setOthers(others, in: place)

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
        return incoming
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
