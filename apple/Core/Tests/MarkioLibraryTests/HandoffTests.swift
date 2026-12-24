import Foundation
import MarkioText
import Testing
@testable import MarkioLibrary

/// 带走几篇：抄出去的离开资料库也用得了，原来的一个字节都不动。
struct HandoffTests {
    private static let files: [String: Data] = [
        "项目/周报.md": Data("# 周报\n\n![图](图/1.png) ![[1.png]] [[计划#目标]]\n\n```server\npassword: NOPE7391\n```\n\n完\n".utf8),
        "项目/计划.md": Data("# 计划\r\n\r\n## 目标\r\n\r\n![](/公用/1.png) [[没带的]]\r\n".utf8),
        "项目/图/1.png": Data([1, 2, 3]), "公用/1.png": Data([4, 5, 6]), "没带的.md": Data("无关 NOPE".utf8), "项目/没用到.png": Data([7]),
    ]

    private func start(_ files: [String: Data] = Self.files) async throws -> (Library, Scratch, [String: DocID], Scratch) {
        let folder = Scratch(), library = try Library(home: Scratch().url, device: "书房", secrets: Secrets(), transport: Nowhere())
        for (path, data) in files { try folder.put(data, path) }
        let place = try await library.addFolder(folder.url, name: "资料").id
        try await library.refresh(place)
        return (library, folder, Dictionary(uniqueKeysWithValues: try await library.docs().map { ($0.path, $0.id) }), Scratch())
    }

    private func isUntouched(_ folder: Scratch, _ files: [String: Data] = Self.files) -> Bool {
        folder.all().count == files.count && files.allSatisfy { (try? Data(contentsOf: folder.file($0.key))) == $0.value }
    }

    @Test func 离开原来的文件夹也看得到() async throws {
        let (library, folder, ids, out) = try await start()
        let plan = try await library.outgoing([ids["项目/周报.md"]!, ids["项目/计划.md"]!])
        #expect(plan.files.map(\.goal) == ["周报.md", "计划.md", "图/1.png", "附件/1.png"] && plan.secrets == 1)
        #expect(plan.left.map(\.link) == ["[[没带的]]"] && plan.left.map(\.why) == [.doc])
        #expect(out.all().isEmpty, "只是看，什么都没写")
        let steps = Box([Int]()), made = try await library.handOff(plan, into: out.url, named: "给同事") { done, _ in steps.change { $0.append(done) } }
        #expect(isUntouched(folder) && steps.value == [1, 2, 3, 4] && made.lastPathComponent == "给同事")
        #expect(out.text("给同事/周报.md") == "# 周报\n\n![图](图/1.png) ![](图/1.png) [计划#目标](计划.md#目标)\n\n完\n")
        #expect(out.text("给同事/计划.md") == "# 计划\r\n\r\n## 目标\r\n\r\n![](附件/1.png) [[没带的]]\r\n")
        #expect(try Data(contentsOf: out.file("给同事/图/1.png")) == Data([1, 2, 3]) && Data(contentsOf: out.file("给同事/附件/1.png")) == Data([4, 5, 6]))
        #expect(!out.all().values.contains { $0.contains("NOPE") })
        // 原来的整个搬走，另一台设备当一个新的资料库打开，链接和图都找得到。
        try FileManager.default.moveItem(at: folder.url, to: out.file("搬走了"))
        let other = try Library(home: Scratch().url, device: "别处", secrets: Secrets(), transport: Nowhere()), place = try await other.addFolder(made, name: nil).id
        try await other.refresh(place)
        let report = try #require(try await other.docs().first { $0.path == "周报.md" })
        #expect(try await other.follow("计划.md", from: report.id).map(\.path) == ["计划.md"])
        #expect(try await other.locate("图/1.png", from: report.id) == "图/1.png")
    }

    @Test func 名字有人用了就编号不并进去() async throws {
        let (library, folder, ids, out) = try await start(), plan = try await library.outgoing([ids["项目/周报.md"]!])
        try out.put("别人的", "周报/别人的.txt")
        #expect(try await library.handOff(plan, into: out.url, named: "周报").lastPathComponent == "周报 2")
        #expect(try await library.handOff(plan, leaving: ["项目/图/1.png"], into: out.url, named: "周报").lastPathComponent == "周报 3")
        #expect(out.text("周报/别人的.txt") == "别人的" && out.text("周报/周报.md") == nil)
        #expect(isUntouched(folder))
        #expect(out.text("周报 3/图/1.png") == nil && out.text("周报 3/周报.md")?.contains("![图](图/1.png)") == true)
    }

    @Test func 出了错和停下来都不留半个() async throws {
        let (library, folder, ids, out) = try await start(), plan = try await library.outgoing([ids["项目/周报.md"]!])
        // 看完以后图没了。
        try FileManager.default.removeItem(at: folder.file("项目/图/1.png"))
        await #expect(throws: Trouble.self) { try await library.handOff(plan, into: out.url, named: "周报") }
        #expect(try FileManager.default.contentsOfDirectory(atPath: out.url.path).isEmpty)
        // 抄到一半取消。
        var many = ["目录.md": Data((0..<300).map { "![](图/\($0).png)\n" }.joined().utf8)]
        for at in 0..<300 { many["图/\(at).png"] = Data(count: 2000) }
        let (big, source, all, away) = try await start(many), whole = try await big.outgoing([all["目录.md"]!])
        #expect(whole.files.count == 301)
        let box = Box(Task<URL, any Error>?.none), task = Task { try await big.handOff(whole, into: away.url, named: "一堆") { done, _ in if done == 5 { while box.value == nil {}; box.value?.cancel() } } }
        box.change { $0 = task }
        await #expect(throws: CancellationError.self) { try await task.value }
        #expect(try FileManager.default.contentsOfDirectory(atPath: away.url.path).isEmpty && isUntouched(source, many))
    }

    @Test func 不能放进自己的来源里() async throws {
        let (library, folder, ids, _) = try await start(), plan = try await library.outgoing([ids["项目/周报.md"]!])
        await #expect(throws: Trouble.self) { try await library.handOff(plan, into: folder.file("项目"), named: "周报") }
        await #expect(throws: Trouble.self) { try await library.handOff(plan, into: folder.url, named: "周报") }
        #expect(isUntouched(folder))
    }

    @Test func 编码照旧指到外面去的链接不跟() async throws {
        let secret = Scratch()
        try secret.put("外面的", "a.png")
        var files = ["甲.md": try TextCodec.encode("甲 ![](图/a.png) ![](b.png)\r\n", as: .gb18030)]
        files["b.png"] = Data([9])
        let (library, folder, ids, out) = try await start(files)
        try FileManager.default.createSymbolicLink(at: folder.file("图"), withDestinationURL: secret.url)
        try await library.refresh(library.places[0].id)
        let plan = try await library.outgoing([ids["甲.md"]!])
        #expect(plan.files.map(\.path) == ["甲.md", "b.png"] && plan.left.map(\.link) == ["![](图/a.png)"])
        let made = try await library.handOff(plan, into: out.url, named: "甲")
        #expect(try Data(contentsOf: made.appending(path: "甲.md")) == files["甲.md"])
    }
}
