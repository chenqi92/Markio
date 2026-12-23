import Foundation
import Testing
@testable import MarkioLibrary

@Suite struct SkippedTests {
    private struct Cases: Decodable {
        struct Case: Decodable { var name: String, paths, hidden, aside: [String] }
        var cases: [Case]
    }

    @Test func 几端一样的用例() throws {
        let url = URL(filePath: #filePath).appending(path: "../../../../../dialect/skipped.json").standardizedFileURL
        for one in try JSONDecoder().decode(Cases.self, from: Data(contentsOf: url)).cases {
            let seen = one.paths.filter { !Skipped.hides(path: $0) }
            #expect(one.paths.filter(Skipped.hides(path:)) == one.hidden, "\(one.name)")
            #expect(Skipped.aside(seen) == Set(one.aside), "\(one.name)")
        }
    }

    @Test func 依赖包不进书架也搜不到() async throws {
        let desk = try await Desk(["站点/README.md": "站点说明 #站点", "站点/build/a.md": "产物 #产物\n- [ ] 别管我", "站点/node_modules/b/README.md": "依赖"])
        #expect(try await desk.paths() == ["站点/README.md", "站点/build/a.md"])
        // 有了工程文件，才看得出 build 是产物。已经进了书架的也要拿掉，文件还在。
        try desk.folder.put("{}", "站点/package.json")
        try await desk.library.refresh(desk.place)
        #expect(try await desk.paths() == ["站点/README.md"])
        #expect(try await desk.library.search("产物").isEmpty)
        #expect(try await desk.library.todos().isEmpty)
        #expect(try await desk.library.tags().map(\.name) == ["站点"])
        #expect(desk.folder.text("站点/build/a.md") != nil)
    }

    /// 以前同步过、现在不管了的，两边都不能动。
    @Test(arguments: ["#recycle", "@eaDir"]) func 不管了的不当成删掉(_ name: String) async throws {
        let rig = Rig.dav()
        let server = try #require(rig.server as? FakeDAV)
        try rig.put(["茶.md": "春茶"])
        try await rig.sync()
        for (hash, version) in [(Folder.version(Data("旧的".utf8)), RemoteVersion(tag: "\"v9\"", size: 6, isSettled: true))] {
            let ledger = try Ledger(rig.books.file("同步.sqlite"))
            try ledger.agree(.init(path: "\(name)/旧.md", there: "\(name)/旧.md", hash: hash, version: version), text: nil)
            ledger.close()
        }
        server.put("旧的", "\(name)/旧.md")
        try rig.disk.put("旧的", "\(name)/旧.md")
        let report = try await rig.sync()
        #expect(report.held.isEmpty && report.troubles.isEmpty)
        #expect(server.all["\(name)/旧.md"] == "旧的" && rig.disk.text("\(name)/旧.md") == "旧的")
        #expect(!server.requests.contains { $0.method == "DELETE" && $0.url.lastPathComponent.hasSuffix("旧.md") })
    }
}
