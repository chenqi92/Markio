import Foundation
@testable import MarkioLibrary

/// 一台设备对着一个假服务器。
struct Rig {
    let disk = Scratch(), books = Scratch()
    let server: any FakeServer
    let clock = Box(Date(timeIntervalSince1970: (Date.now.timeIntervalSince1970 + 100).rounded()))
    let kept = Box<[String]>([])
    /// 歇过几次、各歇多久，不真的等。
    let rests = Box<[TimeInterval]>([])
    let habits = Box(Habits())
    let isMetered = Box(false)
    let name: String, gap: TimeInterval, isBlind: Bool, width: Int, most: Int

    init(_ server: any FakeServer, name: String = "书房", gap: TimeInterval = 0, isBlind: Bool = false, width: Int = 1, most: Int = 32 << 20) {
        (self.server, self.name, self.gap, self.isBlind, self.width, self.most) = (server, name, gap, isBlind, width, most)
    }

    static func dav(_ manner: FakeDAV.Manner = .init()) -> Rig { Rig(FakeDAV(manner)) }

    var folder: Folder { Folder(disk.url, actsBlind: isBlind) }

    @discardableResult
    func sync(
        _ remote: (any Remote)? = nil, over transport: (any Transport)? = nil, approving: Bool = false, isHolding: Bool = false, pause: TimeInterval = 0
    ) async throws -> Engine.Report {
        let engine = try engine(remote, over: transport)
        defer { engine.ledger.close() }
        let report = try await engine.run(isHolding: isHolding, pause: pause)
        if approving { try engine.approve(report.held) }
        return report
    }

    func laters() throws -> [String] {
        let l = try ledger()
        defer { l.close() }
        return try l.laters().map(\.path)
    }

    func bring(_ path: String, over transport: (any Transport)? = nil) async throws {
        let engine = try engine(nil, over: transport)
        defer { engine.ledger.close() }
        _ = try await engine.bring(path)
    }

    func engine(_ remote: (any Remote)? = nil, over transport: (any Transport)? = nil, width: Int? = nil) throws -> Engine {
        let l = try ledger()
        let journal = Journal(l, now: { [clock] in clock.value })
        return Engine(
            folder: folder, remote: remote ?? server.remote(over: transport ?? server), ledger: l, device: name,
            width: width ?? self.width, gap: gap, most: most,
            habits: habits.value,
            rechoose: { [habits] next in habits.change { $0 = next } },
            isMetered: { [isMetered] in isMetered.value },
            journal: journal,
            now: { [clock] in clock.value }, rest: { [clock, rests] time in
                rests.change { $0.append(time) }
                clock.change { $0 += time }
            }, keep: { [kept] _, old in kept.change { $0.append(String(decoding: old, as: UTF8.self)) } })
    }

    func put(_ files: [String: String]) throws { for (path, text) in files { try disk.put(text, path) } }
}

/// 应用真的被杀掉的时候，账本就停在那一刻：收尾要记的、后来的都没记上，磁盘上的文件却已经换了。
final class Frozen: Sendable {
    private let aside = Scratch(), books: URL

    init(_ books: URL) {
        self.books = books
        Self.copy(books, to: aside.file("账本"))
    }

    /// 关了账本以后叫：退回那一刻。
    func thaw() {
        try? FileManager.default.removeItem(atPath: books.path(percentEncoded: false) + "-shm")
        Self.copy(aside.file("账本"), to: books)
    }

    private static func copy(_ from: URL, to: URL) {
        for suffix in ["", "-wal"] {
            let (from, to) = (from.path(percentEncoded: false) + suffix, to.path(percentEncoded: false) + suffix)
            try? FileManager.default.removeItem(atPath: to)
            try? FileManager.default.copyItem(atPath: from, toPath: to)
        }
    }
}

/// 放过前面几个请求，到点整个应用就没了。`fall` 只叫一次，这以后什么都送不出去。
struct Doomed: Transport {
    let server: any Transport
    /// 还放过几个。
    let left: Box<Int>
    /// 那一个对面收到了，只是这边再也听不到。
    var isAfter = false
    var fall: @Sendable () -> Void = {}

    func send(_ request: HTTPRequest) async throws -> HTTPReply {
        let left = left.change { $0 -= 1; return $0 }
        if left >= 0 { return try await server.send(request) }
        if left == -1 {
            if isAfter { _ = try? await server.send(request) }
            fall()
        }
        throw CancellationError()
    }
}

extension Rig {
    /// 走到第几个请求时被杀掉：账本停在那一刻。返回有没有走到。
    @discardableResult
    func killed(after left: Int, isAfter: Bool = false, isHolding: Bool = false, over transport: (any Transport)? = nil) async throws -> Bool {
        let file = books.file("同步.sqlite"), frozen = Box<Frozen?>(nil)
        do { try await sync(over: Doomed(server: transport ?? server, left: Box(left), isAfter: isAfter) { frozen.change { $0 = Frozen(file) } }, isHolding: isHolding) } catch is CancellationError {}
        frozen.value?.thaw()
        return frozen.value != nil
    }

    /// 在应用外面挪。
    func move(_ from: String, _ to: String) throws {
        try FileManager.default.createDirectory(at: disk.file(to).deletingLastPathComponent(), withIntermediateDirectories: true)
        try FileManager.default.moveItem(at: disk.file(from), to: disk.file(to))
    }
}

/// 几句话，每句都不一样。
func words(_ range: Range<Int>) -> String { range.map { "第〔\($0)〕段\n" }.joined(separator: "\n") }
