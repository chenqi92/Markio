import Foundation
@testable import MarkioLibrary
import Testing

enum SceneTests {
    static let kinds: Set<String> = ["onedrive", "onedrive-work", "dropbox"]

    /// 没有假的对面时也要看得懂：不认识的字段、没有的动作都算错。
    static func check(_ file: Part) throws {
        try file.known("about scenes")
        for one in try file.each("scenes", "name on steps out") {
            let targets = try one.texts("on")
            #expect(!targets.isEmpty && targets.allSatisfy(kinds.contains))
            for step in try one.each("steps", "write remove move there lag bump sync stuck reads here") {
                #expect(step.all.count == 1)
                if step.has("there") {
                    let there = try step.part("there")
                    try there.known("write remove move folder package here")
                    #expect(there.all.count == 1)
                    if there.has("folder") {
                        let folder = try there.part("folder")
                        try folder.known("remove move")
                        #expect(folder.all.count == 1)
                    }
                }
            }
        }
    }
}

#if os(macOS) || os(Linux)
extension RealCloud {
    @Suite struct CloudSceneTests {
        private static let pairs: [(name: String, kind: String)] = {
            let file = try! Part.read("cases/scenes.json")
            let scenes = try! file.each("scenes", "name on steps out")
            return scenes.flatMap { scene in
                let name = try! scene.text("name")
                return (try! scene.texts("on")).map { (name, $0) }
            }
        }()

        @Test(arguments: pairs) func 一步一步走(_ pair: (name: String, kind: String)) async throws {
            let file = try Part.read("cases/scenes.json")
            let scene = try #require(try file.each("scenes", "name on steps out").first { (try? $0.text("name")) == pair.name })
            let server = FakeCloud(
                isOne: pair.kind != "dropbox",
                isWork: pair.kind == "onedrive-work",
                isMute: pair.kind == "onedrive-work",
                isBusy: pair.kind == "dropbox",
                more: "page=2"
            )
            let device = Rig(server, width: 4)
            let engine = try device.engine()
            defer { engine.ledger.close() }

            for step in try scene.each("steps", "write remove move there lag bump sync stuck reads here") {
                guard let key = step.all.keys.first else { continue }
                switch key {
                case "write":
                    try device.put(try step.part("write").table())
                case "remove":
                    for path in try step.texts("remove") {
                        try FileManager.default.removeItem(at: device.disk.file(path))
                    }
                case "move":
                    let names = try step.texts("move")
                    try device.move(names[0], names[1])
                case "there":
                    let there = try step.part("there")
                    let action = there.all.keys.first!
                    switch action {
                    case "write":
                        for (path, text) in try there.part("write").table() { server.put(text, path) }
                    case "remove":
                        for path in try there.texts("remove") { server.delete(path) }
                    case "move":
                        let names = try there.texts("move")
                        server.move(names[0], names[1])
                    case "package":
                        _ = server.makeBook(try there.text("package"))
                    case "here":
                        let want = Dictionary(uniqueKeysWithValues: try there.part("here").table().map { ($0.key.precomposedStringWithCanonicalMapping, $0.value) })
                        #expect(server.all == want, "\(pair.name) [\(pair.kind)] there.here")
                    case "folder":
                        let folder = try there.part("folder")
                        if let gone = folder.maybe("remove") {
                            server.delete(gone)
                        } else {
                            let names = try folder.texts("move")
                            server.move(names[0], names[1])
                        }
                    default: break
                    }
                case "lag":
                    server.lag(try step.number("lag"))
                case "bump":
                    server.bump()
                case "sync":
                    server.forgetRequests()
                    let report = try await engine.run()
                    MarkioLibraryTests.fine(report)
                case "stuck":
                    let report = try await engine.run()
                    #expect(report.stopped == nil)
                    let want = try step.texts("stuck").map(\.precomposedStringWithCanonicalMapping).sorted()
                    let got = report.troubles.keys.map(\.precomposedStringWithCanonicalMapping).sorted()
                    #expect(got == want, "\(pair.name) [\(pair.kind)] stuck: \(report.troubles)")
                case "reads":
                    let count = server.requests.count(where: FakeCloud.isRead)
                    #expect(count == (try step.number("reads")), "\(pair.name) [\(pair.kind)] reads")
                case "here":
                    let want = Dictionary(uniqueKeysWithValues: try step.part("here").table().map { ($0.key.precomposedStringWithCanonicalMapping, $0.value) })
                    let got = Dictionary(uniqueKeysWithValues: device.disk.all().map { ($0.key.precomposedStringWithCanonicalMapping, $0.value) })
                    #expect(got == want, "\(pair.name) [\(pair.kind)] here")
                default: break
                }
            }
            let wantOut = Dictionary(uniqueKeysWithValues: try scene.part("out").table().map { ($0.key.precomposedStringWithCanonicalMapping, $0.value) })
            let gotDisk = Dictionary(uniqueKeysWithValues: device.disk.all().map { ($0.key.precomposedStringWithCanonicalMapping, $0.value) })
            #expect(gotDisk == wantOut)
            sameCloud(server, device)
        }
    }
}
#endif
