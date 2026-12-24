import Foundation

/// 以前的样子。每次盖掉之前留一份，越久的、越大的留得越稀。
final class History: Sendable {
    private let db: Database

    init(_ url: URL) throws {
        db = try .precious(url, layout: 1, schema: """
        CREATE TABLE versions (id INTEGER PRIMARY KEY, doc TEXT, date REAL, size INTEGER, hash TEXT, text TEXT);
        CREATE INDEX versions_doc ON versions (doc, date);
        """)
    }

    /// 再大的不当文字打开，也就没有以前的版本。
    static let most = 100 << 20
    /// 大的隔这么久才留一份：自动保存一次接一次，每次都留的话几分钟就是几个 GB。
    private static let (heavy, pause) = (2 << 20, 600.0)
    /// 一篇最多占这么多。最新的那份不管多大都留。
    private static let budget = 64 << 20

    /// `always` 是一次改了很多、非留不可的，不管上次是什么时候。
    func keep(_ text: String, of doc: DocID, date: Date = .now, always: Bool = false) throws {
        // 空的没什么可留，太大的留不起。
        guard !text.isEmpty, text.utf8.count <= Self.most else { return }
        if try !always && isTooSoon(text.utf8.count, of: doc, date: date) { return }
        let hash = Digest.hex(Data(text.utf8)), at = date.timeIntervalSinceReferenceDate
        if try last(doc)?.hash == hash { return }
        try db.transaction {
            try db.run("INSERT INTO versions (doc, date, size, hash, text) VALUES (?, ?, ?, ?, ?)", doc, date, text.utf8.count, hash, text)
            let all = try db.rows("SELECT id, date, size FROM versions WHERE doc = ?", doc) { (id: $0.int(0), at: $0.real(1), size: $0.int(2)) }
            let kept = Set(Self.thin(all.map { Kept(at: $0.at, size: $0.size, id: $0.id) }, now: at).map(\.id))
            for one in all where !kept.contains(one.id) { try db.run("DELETE FROM versions WHERE id = ?", one.id) }
        }
    }

    /// 大的刚留过一份，这一份不用留。先问一声，省得白读一遍。
    func isTooSoon(_ size: Int, of doc: DocID, date: Date = .now) throws -> Bool {
        guard size > Self.heavy, let last = try last(doc) else { return false }
        let age = date.timeIntervalSinceReferenceDate - last.at
        return age >= 0 && age < Self.pause
    }

    private func last(_ doc: DocID) throws -> (at: Double, hash: String)? {
        try db.rows("SELECT date, hash FROM versions WHERE doc = ? ORDER BY date DESC, id DESC LIMIT 1", doc) { ($0.real(0), $0.text(1)) }.first
    }

    func versions(of doc: DocID) throws -> [OldVersion] {
        try db.rows("SELECT id, date, text FROM versions WHERE doc = ? ORDER BY date DESC, id DESC", doc) { row in
            OldVersion(id: row.int(0), date: row.date(1) ?? .distantPast, text: row.text(2))
        }
    }

    /// 留着的一份：什么时候的、多大。
    struct Kept: Equatable, Sendable {
        var at: Double
        var size: Int
        var id = 0
    }

    /// 两分钟内的全留，一小时内每分钟、一天内每十分钟、三个月内每天留一份，再早的不留。大的最密也是十分钟一份。
    /// 加起来还是太多，就把每一段放宽几倍再挑。规则和用例在 `dialect/history.json`，几端一样。
    static func thin(_ all: [Kept], now: Double) -> [Kept] {
        for looser in [1.0, 4, 16, 64] {
            let kept = pick(all, now, looser)
            if kept.reduce(0, { $0 + $1.size }) <= budget { return kept }
        }
        // 每一份都很大：从最新的往回，放得下几份是几份。
        var room = budget
        return pick(all, now, 1).sorted { ($0.at, $0.id) > ($1.at, $1.id) }.enumerated().prefix { at, one in
            room -= one.size
            return at == 0 || room >= 0
        }.map(\.element)
    }

    /// 同一段时间里留最长的：自动保存一次接一次，误删之前的那份才是想找回来的。最新的一份总在。
    private static func pick(_ all: [Kept], _ now: Double, _ looser: Double) -> [Kept] {
        let newest = all.max { ($0.at, $0.id) < ($1.at, $1.id) }
        var taken = Set<[Int]>()
        return all.sorted { ($0.size, $0.id) > ($1.size, $1.id) }.filter { one in
            let age = now - one.at
            if one == newest || age < 120 && looser == 1 { return true }
            guard age < 90 * 86_400 else { return false }
            let step = age < 3_600 ? 60 : age < 86_400 ? 600 : 86_400.0, wide = max(step, one.size > heavy ? pause : 0) * looser
            return taken.insert([Int(one.at / wide), Int(wide)]).inserted
        }
    }
}
