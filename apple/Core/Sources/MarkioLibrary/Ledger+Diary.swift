import Foundation

/// 对一个文件做了什么。
public enum StepKind: Int, Hashable, Sendable {
    /// 收进来了。
    case taken = 0
    /// 传过去了。
    case sent = 1
    /// 对面删了，这里的进了回收站。
    case trashed = 2
    /// 这里删了，对面跟着删了。
    case removed = 3
    /// 改了名、挪了地方。
    case moved = 4
    /// 合不上，这里的另存了一份。
    case split = 5
    /// 没同步成。
    case failed = 6
    /// 只发的时候，对面多出来、改过的，没有拿也没有盖。
    case left = 7
    /// 附件先没有取。
    case later = 8
    /// 说一声的别的事。
    case said = 9
}

/// 一趟里的一个文件，`why` 是原因，改名的是现在叫什么。
public struct SyncStep: Hashable, Sendable {
    public var kind: StepKind
    public var path: String
    public var why: String?

    public init(kind: StepKind, path: String, why: String? = nil) {
        (self.kind, self.path, self.why) = (kind, path, why)
    }
}

/// 做过事、或者没做成的一趟。
public struct SyncPass: Identifiable, Hashable, Sendable {
    public var id: Int
    public var date: Date
    /// 后来一直到这时候都是同一个原因没成。
    public var until: Date?
    public var taken: Int
    public var sent: Int
    /// 两边删掉的一共几个。
    public var removed: Int
    public var moved: Int
    public var failed: Int
    /// 没成的原因。都成了的是空的。
    public var why: String?

    public init(
        id: Int, date: Date, until: Date? = nil, taken: Int = 0, sent: Int = 0,
        removed: Int = 0, moved: Int = 0, failed: Int = 0, why: String? = nil
    ) {
        (self.id, self.date, self.until, self.taken, self.sent, self.removed, self.moved, self.failed, self.why) =
            (id, date, until, taken, sent, removed, moved, failed, why)
    }

    public var didWork: Bool { taken + sent + removed + moved > 0 }

    /// 一句话：收 3 个，传 1 个，删 1 个。
    public var summary: String {
        let parts: [(String, Int)] = [("收", taken), ("传", sent), ("删", removed), ("改名", moved)]
        let words = parts.filter { $0.1 > 0 }.map { "\($0.0) \($0.1) 个" }.joined(separator: "，")
        guard let why else { return words }
        return words.isEmpty ? why : "\(words)，\(why)"
    }
}

extension Ledger {
    /// 留这么久、这么多趟。
    static let remembered: TimeInterval = 30 * 86_400
    static let mostPasses = 2_000

    /// 另起一行，顺手把太老的清掉。
    func begin(_ at: Date) throws -> Int {
        try db.transaction {
            try db.run("INSERT INTO passes (at, taken, sent, removed, moved, failed) VALUES (?, 0, 0, 0, 0, 0)", at)
            let id = db.lastID
            let cutoff = at.addingTimeInterval(-Self.remembered)
            try db.run("DELETE FROM steps WHERE pass IN (SELECT id FROM passes WHERE at < ? OR id <= ?)", cutoff, id - Self.mostPasses)
            try db.run("DELETE FROM passes WHERE at < ? OR id <= ?", cutoff, id - Self.mostPasses)
            return id
        }
    }

    func note(_ pass: Int, _ steps: [SyncStep]) throws {
        for step in steps {
            try db.run("INSERT INTO steps VALUES (?, ?, ?, ?)", pass, step.kind.rawValue, step.path, step.why)
        }
    }

    func tally(_ pass: SyncPass) throws {
        try db.run(
            "UPDATE passes SET until = ?, taken = ?, sent = ?, removed = ?, moved = ?, failed = ?, why = ? WHERE id = ?",
            pass.until, pass.taken, pass.sent, pass.removed, pass.moved, pass.failed, pass.why, pass.id
        )
    }

    func setUntil(_ pass: Int, _ date: Date) throws {
        try db.run("UPDATE passes SET until = ? WHERE id = ?", date, pass)
    }

    /// 新的在前。`before` 只要比这一趟早的。
    func passes(most: Int, before: Int? = nil) throws -> [SyncPass] {
        try db.rows(
            "SELECT id, at, until, taken, sent, removed, moved, failed, why FROM passes WHERE id < ? ORDER BY id DESC LIMIT ?",
            before ?? Int.max, most
        ) { row in
            SyncPass(
                id: row.int(0), date: row.date(1) ?? .distantPast, until: row.date(2),
                taken: row.int(3), sent: row.int(4), removed: row.int(5),
                moved: row.int(6), failed: row.int(7), why: row.maybe(8)
            )
        }
    }

    func steps(in pass: Int) throws -> [SyncStep] {
        try db.rows("SELECT kind, path, why FROM steps WHERE pass = ? ORDER BY rowid", pass) { row in
            SyncStep(kind: StepKind(rawValue: row.int(0)) ?? .said, path: row.text(1), why: row.maybe(2))
        }
    }
}

/// 一趟里做了什么，边做边记。攒一批才落一次盘，别的什么都没做、原因也和上次一样的，一个字都不写。
final class Journal: @unchecked Sendable {
    private static let lastFact = "complaint"
    private static let batch = 200

    private let ledger: Ledger
    private let now: @Sendable () -> Date
    private let hidden: @Sendable () -> [String]
    private let lock = NSLock()
    private var waiting: [SyncStep] = []
    private var since: ContinuousClock.Instant = .now
    private var current: SyncPass?

    init(_ ledger: Ledger, now: @escaping @Sendable () -> Date = { .now }, hidden: @escaping @Sendable () -> [String] = { [] }) {
        (self.ledger, self.now, self.hidden) = (ledger, now, hidden)
    }

    func add(_ kind: StepKind, _ path: String, _ why: String? = nil) {
        let cleaned = why.map(clean)
        let isDue = lock.withLock { () -> Bool in
            if waiting.isEmpty { since = .now }
            waiting.append(SyncStep(kind: kind, path: path, why: cleaned))
            return waiting.count >= Self.batch || ContinuousClock.now - since > .seconds(1)
        }
        if isDue { flush() }
    }

    /// 攒着的落盘。记不上不能连累同步。
    func flush() {
        let hasWaiting = lock.withLock { !waiting.isEmpty }
        guard hasWaiting else { return }
        try? ledger.together { try write() }
    }

    /// 单独取了一个，不在哪一趟里。
    func close() {
        flush()
        try? ledger.together { current = nil }
    }

    private func write() throws {
        let all = lock.withLock { () -> [SyncStep] in
            let copy = waiting
            waiting.removeAll()
            return copy
        }
        if all.isEmpty { return }
        try open()
        let updated = Self.counted(current!, all)
        current = updated
        try ledger.note(updated.id, all)
        try ledger.tally(updated)
    }

    private func open() throws {
        if current != nil { return }
        let date = now()
        current = SyncPass(id: try ledger.begin(date), date: date)
    }

    private static func counted(_ pass: SyncPass, _ all: [SyncStep]) -> SyncPass {
        var next = pass
        next.taken += all.count { $0.kind == .taken }
        next.sent += all.count { $0.kind == .sent }
        next.removed += all.count { $0.kind == .trashed || $0.kind == .removed }
        next.moved += all.count { $0.kind == .moved }
        next.failed += all.count { $0.kind == .failed }
        return next
    }

    /// 这一趟完了。`why` 是整处没成的原因，`troubles` 是一个个没成的。
    func end(why: String?, troubles: [String: String]? = nil) {
        try? endImpl(why: why, troubles: troubles)
    }

    private func endImpl(why rawWhy: String?, troubles: [String: String]?) throws {
        let why = rawWhy.map(clean)
        let failed = (troubles ?? [:]).sorted { Paths.precedes($0.key, $1.key) }.map {
            SyncStep(kind: .failed, path: $0.key, why: clean($0.value))
        }
        let complaint: String? = if why == nil && failed.isEmpty {
            nil
        } else {
            Digest.hex(Data(([why ?? ""] + failed.map { "\($0.path)\t\($0.why ?? "")" }).joined(separator: "\n").utf8))
        }
        let lastParts = try ledger.fact(Self.lastFact)?.split(separator: " ").map(String.init)
        let isIdle = current == nil && lock.withLock { waiting.isEmpty }
        let isSame = if let known = lastParts?.first { known == complaint } else { complaint == nil }
        if isIdle && isSame { return }
        try ledger.together {
            if !isSame { lock.withLock { waiting.append(contentsOf: failed) } }
            try write()
            if complaint != nil {
                try open()
                let head = failed.isEmpty ? "" : (failed.count > 1 ? "\(failed.count) 个" : "“\(Paths.name(failed[0].path))”")
                let fallbackWhy = failed.isEmpty ? nil : "\(head)没同步成：\(failed[0].why ?? "")"
                current?.why = why ?? fallbackWhy
                if let current { try ledger.tally(current) }
            }
            if !isSame {
                if let lastParts, lastParts.count >= 2, let oldID = Int(lastParts[1]) {
                    try ledger.setUntil(oldID, now())
                }
                try ledger.setFact(Self.lastFact, complaint.map { "\($0) \(current!.id)" })
            }
        }
        current = nil
    }

    /// 服务器的原话、网址里也许带着账号，不能进记录。
    private func clean(_ text: String) -> String {
        var out = text
        for secret in hidden() where !secret.isEmpty {
            let minCount = secret.allSatisfy(\.isASCII) ? 3 : 2
            if secret.count >= minCount {
                out = out.replacingOccurrences(of: secret, with: "…")
            }
        }
        return Scrubbing.clean(out)
    }
}

/// 去掉一句话里像账号、令牌的。
enum Scrubbing {
    private static let rules: [(regex: NSRegularExpression, template: String)] = [
        (try! NSRegularExpression(pattern: "(://)[^/@\\s]+@", options: [.caseInsensitive]), "$1…"),
        (try! NSRegularExpression(pattern: "(\\b(?:bearer|basic|token)\\s+)[A-Za-z0-9._~+/=-]{8,}", options: [.caseInsensitive]), "$1…"),
        (try! NSRegularExpression(pattern: "([?&](?:access_token|token|sig|signature|key|x-amz-[a-z-]+)=)[^&\\s]+", options: [.caseInsensitive]), "$1…"),
        (try! NSRegularExpression(pattern: "\\b(?:gh[pousr]_|github_pat_|glpat-|sl\\.)[A-Za-z0-9_.-]+", options: [.caseInsensitive]), "…"),
    ]

    static func clean(_ text: String) -> String {
        var out = text
        for (regex, template) in rules {
            let range = NSRange(out.startIndex..<out.endIndex, in: out)
            out = regex.stringByReplacingMatches(in: out, options: [], range: range, withTemplate: template)
        }
        return out
    }
}

/// 整份记录写成文字。
enum SyncText {
    static func of(name: String, ledger: Ledger) throws -> String {
        var out = "\(name) 的同步记录\n"
        for pass in try ledger.passes(most: Ledger.mostPasses) {
            out += "\n\(at(pass.date))"
            if let until = pass.until { out += " 到 \(at(until))" }
            out += "  \(pass.summary)\n"
            for step in try ledger.steps(in: pass.id) {
                out += "    \(of(step))\n"
            }
        }
        return out
    }

    private static func at(_ date: Date) -> String {
        let cal = Calendar(identifier: .gregorian)
        let c = cal.dateComponents([.year, .month, .day, .hour, .minute], from: date)
        return String(format: "%04d-%02d-%02d %02d:%02d", c.year ?? 0, c.month ?? 0, c.day ?? 0, c.hour ?? 0, c.minute ?? 0)
    }

    static func of(_ step: SyncStep) -> String {
        switch step.kind {
        case .taken: "收  \(step.path)"
        case .sent: "传  \(step.path)"
        case .trashed: "进回收站  \(step.path)"
        case .removed: "对面也删了  \(step.path)"
        case .moved: "改名  \(step.path) → \(step.why ?? "")"
        case .split: "合不上，另存成  \(step.path)"
        case .failed: "没成  \(step.path)：\(step.why ?? "")"
        case .left: "没动  \(step.path)：\(step.why ?? "")"
        case .later: "先没取  \(step.path)"
        case .said: step.why.map { "\(step.path)：\($0)" } ?? step.path
        }
    }
}
