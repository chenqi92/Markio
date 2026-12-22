import Foundation

/// 以前的样子。每次盖掉之前留一份，越久的留得越稀。
final class History: Sendable {
    private let db: Database

    init(_ url: URL) throws {
        db = try .precious(url, layout: 1, schema: """
        CREATE TABLE versions (id INTEGER PRIMARY KEY, doc TEXT, date REAL, size INTEGER, hash TEXT, text TEXT);
        CREATE INDEX versions_doc ON versions (doc, date);
        """)
    }

    func keep(_ text: String, of doc: DocID, date: Date = .now) throws {
        // 空的没什么可留，太大的留不起。
        guard !text.isEmpty, text.utf8.count <= Ledger.mostText else { return }
        let hash = Digest.hex(Data(text.utf8))
        try db.transaction {
            let last = try db.rows("SELECT hash FROM versions WHERE doc = ? ORDER BY date DESC, id DESC LIMIT 1", doc) { $0.text(0) }.first
            if last == hash { return }
            try db.run("INSERT INTO versions (doc, date, size, hash, text) VALUES (?, ?, ?, ?, ?)", doc, date, text.utf8.count, hash, text)
            try thin(doc, date)
        }
    }

    func versions(of doc: DocID) throws -> [OldVersion] {
        try db.rows("SELECT id, date, text FROM versions WHERE doc = ? ORDER BY date DESC, id DESC", doc) { row in
            OldVersion(id: row.int(0), date: row.date(1) ?? .distantPast, text: row.text(2))
        }
    }

    /// 两分钟内的全留，一小时内每分钟、一天内每十分钟、三个月内每天留一份，再早的不留。
    ///
    /// 同一段时间里留最长的：自动保存一次接一次，误删之前的那份才是想找回来的。
    private func thin(_ doc: DocID, _ now: Date) throws {
        let all = try db.rows("SELECT id, date, size FROM versions WHERE doc = ? ORDER BY size DESC, id DESC", doc) { ($0.int(0), $0.real(1), $0.int(2)) }
        var taken = Set<Int>()
        for (id, date, _) in all {
            let age = now.timeIntervalSinceReferenceDate - date
            let step: Double
            switch age {
            case ..<120: continue
            case ..<3_600: step = 60
            case ..<86_400: step = 600
            case ..<(90 * 86_400): step = 86_400
            default:
                try db.run("DELETE FROM versions WHERE id = ?", id)
                continue
            }
            let slot = Int(date / step) &* 100_000 &+ Int(step)
            if !taken.insert(slot).inserted { try db.run("DELETE FROM versions WHERE id = ?", id) }
        }
    }
}
