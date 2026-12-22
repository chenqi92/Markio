import Foundation
@testable import MarkioLibrary

/// 一台设备对着一个假服务器。
struct Rig {
    let disk = Scratch(), books = Scratch()
    let server: any FakeServer
    let clock = Box(Date(timeIntervalSince1970: (Date.now.timeIntervalSince1970 + 100).rounded()))
    let kept = Box<[String]>([])

    init(_ server: any FakeServer) { self.server = server }

    static func dav(_ manner: FakeDAV.Manner = .init()) -> Rig { Rig(FakeDAV(manner)) }

    var folder: Folder { Folder(disk.url) }

    @discardableResult
    func sync(_ remote: (any Remote)? = nil, over transport: (any Transport)? = nil, approving: Bool = false) async throws -> Engine.Report {
        let engine = try engine(remote, over: transport)
        defer { engine.ledger.close() }
        let report = try await engine.run()
        if approving { try engine.approve(report.held) }
        return report
    }

    func engine(_ remote: (any Remote)? = nil, over transport: (any Transport)? = nil, width: Int = 1) throws -> Engine {
        Engine(
            folder: folder, remote: remote ?? server.remote(over: transport ?? server), ledger: try Ledger(books.file("同步.sqlite")), device: "书房", width: width,
            now: { [clock] in clock.value }, keep: { [kept] _, old in kept.change { $0.append(String(decoding: old, as: UTF8.self)) } })
    }

    func put(_ files: [String: String]) throws { for (path, text) in files { try disk.put(text, path) } }
}

/// 几句话，每句都不一样。
func words(_ range: Range<Int>) -> String { range.map { "第〔\($0)〕段\n" }.joined(separator: "\n") }
