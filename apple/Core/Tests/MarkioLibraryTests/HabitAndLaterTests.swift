import Foundation
import Testing
@testable import MarkioLibrary

private let step3Notes: [String: String] = [
    "清单.md": words(0..<5),
    "茶/一.md": words(10..<15),
    "茶/二.md": words(20..<25),
    "茶/图/壶.png": "一把壶",
    "工作/会议.md": words(30..<35),
    "工作/旧/存.md": words(40..<45),
    "工作/旧/档.md": words(50..<55),
    "草稿/想法.md": words(60..<65),
]

private func without(_ folders: String...) -> Habits {
    var ticks = FolderTicks.all
    for f in folders { ticks = ticks.with(f, isOn: false) }
    return Habits(folders: ticks)
}

private func only(_ folders: String...) -> Habits {
    var ticks = FolderTicks.all.with("", isOn: false)
    for f in folders { ticks = ticks.with(f, isOn: true) }
    return Habits(folders: ticks)
}

private func makeFakeServer(_ kind: Int) -> (any FakeServer)? {
    switch kind {
    case 0: return FakeDAV()
    case 1: return FakeS3()
    default: return FakeHost.isHere ? FakeGit() : nil
    }
}

@discardableResult
private func settle(_ rig: Rig, fine: Bool = true) async throws -> Engine.Report {
    var last = try await rig.sync()
    for _ in 0..<3 {
        let next = try await rig.sync()
        if !next.didWork, next.pulled.isEmpty, next.clashes.isEmpty { break }
        last = next
    }
    if fine {
        #expect(last.stopped == nil)
        #expect(last.troubles.isEmpty)
        #expect(last.held.isEmpty)
    }
    return last
}

@Suite("每处来源各自的同步设置与按需附件")
struct HabitAndLaterTests {
    @Test(arguments: [0, 1, 2])
    func 改了设置两边的文件都不动(_ kind: Int) async throws {
        let changes: [Habits] = [
            without("茶", "工作/旧"),
            only("工作"),
            Habits(ignored: "茶/\n/工作/旧/\n"),
            Habits(direction: .receive),
            Habits(direction: .send),
            Habits(attachments: .asked),
            Habits(direction: .send, folders: only("工作").folders, ignored: "旧/\n", attachments: .asked),
        ]
        for change in changes {
            guard let server = makeFakeServer(kind) else { return }
            let one = Rig(server), two = Rig(server, name: "手机")
            try two.put(step3Notes)
            try await settle(two)
            try await settle(one)

            one.habits.change { $0 = change }
            for _ in 0..<3 { try await settle(one) }
            #expect(server.all == step3Notes)
            #expect(one.disk.all() == step3Notes)

            one.habits.change { $0 = Habits() }
            for _ in 0..<3 { try await settle(one) }
            try await settle(two)
            #expect(server.all == step3Notes)
            #expect(one.disk.all() == step3Notes)
            #expect(two.disk.all() == step3Notes)
            #expect(try one.folder.trashed().isEmpty)
            #expect(try two.folder.trashed().isEmpty)
        }
    }

    @Test(arguments: [0, 1, 2])
    func 本地挪到不管的地方对面也跟着过去(_ kind: Int) async throws {
        guard let server = makeFakeServer(kind) else { return }
        let one = Rig(server), two = Rig(server, name: "手机")
        try two.put(step3Notes)
        try await settle(two)
        one.habits.change { $0 = without("草稿") }
        try await settle(one)
        try one.put(step3Notes)
        try await settle(one)

        try one.move("茶/一.md", "草稿/一.md")
        try await settle(one)
        #expect(server.all["草稿/一.md"] == step3Notes["茶/一.md"])
        #expect(server.all["茶/一.md"] == nil)

        try await settle(two)
        #expect(two.disk.all() == server.all)
        try two.put(["草稿/一.md": "手机后来改的\n"])
        try one.put(["草稿/一.md": "书房后来改的\n"])
        try await settle(two)
        try await settle(one)
        #expect(server.all["草稿/一.md"] == "手机后来改的\n")
        #expect(one.disk.text("草稿/一.md") == "书房后来改的\n")
        #expect(try one.folder.trashed().isEmpty)
    }

    @Test(arguments: [0, 1, 2])
    func 勾上与去掉的文件夹改名自动跟着走(_ kind: Int) async throws {
        guard let server = makeFakeServer(kind) else { return }
        let one = Rig(server), two = Rig(server, name: "手机")
        try two.put(step3Notes)
        try await settle(two)
        one.habits.change { $0 = only("茶") }
        try await settle(one)

        // 对面把“茶”整夹改名为“喝的”，勾跟着走
        try two.move("茶", "喝的")
        try await settle(two)
        try await settle(one)
        #expect(one.habits.value.folders.holds("喝的"))
        #expect(!one.habits.value.folders.holds("工作"))
        #expect(one.disk.text("喝的/一.md") == step3Notes["茶/一.md"])
        #expect(one.disk.text("茶/一.md") == nil)

        // 本地把去掉的文件夹改名，也继续不同步，不会误传
        guard let s2 = makeFakeServer(kind) else { return }
        let a = Rig(s2), b = Rig(s2, name: "手机")
        try a.put(step3Notes)
        a.habits.change { $0 = without("草稿") }
        try await settle(a)
        #expect(s2.all["草稿/想法.md"] == nil)
        try a.move("草稿", "杂记")
        try await settle(a)
        #expect(!a.habits.value.holds("杂记/想法.md"))
        #expect(s2.all["杂记/想法.md"] == nil)
        _ = b
    }

    @Test(arguments: [0, 1, 2])
    func 只发模式不拿不盖且可专门取回(_ kind: Int) async throws {
        guard let server = makeFakeServer(kind) else { return }
        let one = Rig(server), two = Rig(server, name: "手机")
        try two.put(["一.md": "初版\n", "二.md": "二版\n"])
        try await settle(two)
        try await settle(one)

        one.habits.change { $0 = Habits(direction: .send) }
        try two.put(["一.md": "手机改的一\n", "三.md": "手机新建\n"])
        try FileManager.default.removeItem(at: two.disk.file("二.md"))
        try await settle(two)
        try one.put(["本地新.md": "书房新写\n"])

        let report = try await settle(one)
        #expect(server.all["本地新.md"] == "书房新写\n")
        #expect(server.all["一.md"] == "手机改的一\n")
        #expect(one.disk.text("一.md") == "初版\n")
        #expect(one.disk.text("二.md") == "二版\n")
        #expect(one.disk.text("三.md") == nil)
        #expect(report.left.count == 3)
    }

    @Test(arguments: [0, 1, 2])
    func 附件按流量与点开再取绝不当成删除(_ kind: Int) async throws {
        let bigPath = "图/大.mp4", smallPath = "图/小.png"
        let film = String(repeating: "影", count: (Habits.big / 3) + 4)

        guard let server = makeFakeServer(kind) else { return }
        let one = Rig(server), two = Rig(server, name: "手机")
        try two.put(["茶.md": "![](图/大.mp4)\n![](图/小.png)\n", bigPath: film, smallPath: "小"])
        try await settle(two)

        // 省流量且计费网络：大附件不取，Git 因目录不含大小两个附件都先不取
        one.isMetered.change { $0 = true }
        try await settle(one)
        #expect(try one.laters() == (kind == 2 ? [bigPath, smallPath] : [bigPath]))
        #expect(one.disk.text(bigPath) == nil)
        #expect(one.disk.text("茶.md") != nil)
        for _ in 0..<3 {
            let r = try await settle(one)
            #expect(!r.didWork)
        }
        #expect(server.all[bigPath] == film)

        // 换到不计费网络：自动补取
        one.isMetered.change { $0 = false }
        try await settle(one)
        #expect(try one.laters().isEmpty)
        #expect(one.disk.all() == server.all)

        // 点开再取模式 + 应用内挪动与按需拉取
        let home = Scratch(), files = Scratch()
        let dav = FakeDAV()
        dav.put("![](图/小.png)\n", "茶.md")
        dav.put("小图内容", smallPath)
        let lib = try Library(home: home.url, files: files.url, device: "书房", secrets: Secrets(), transport: dav)
        let place = try await lib.addRemote(
            name: "云端", origin: .webdav(address: FakeDAV.address, user: "小陈"), secret: "密码",
            habits: Habits(attachments: .asked)
        )
        try await lib.refresh(place.id)
        #expect(await lib.status(of: place.id).later == 1)
        let tree1 = try await lib.tree(of: place.id)
        #expect(tree1.node(at: smallPath)?.isLater == true)
        let awayErr = await trouble { _ = try await lib.read(smallPath, in: place.id) }
        #expect(awayErr?.code == .away)

        // 未下载时直接在资料库里改名，再按需取回
        _ = try await lib.move(path: smallPath, to: "图/改名.png", in: place.id)
        let got = Box<[Fetched]>([])
        try await lib.fetch("图/改名.png", in: place.id) { item in got.change { $0.append(item) } }
        #expect(!got.value.isEmpty)
        let data = try await lib.read("图/改名.png", in: place.id)
        #expect(String(decoding: data, as: UTF8.self) == "小图内容")
        #expect(await lib.status(of: place.id).later == 0)
        try await lib.refresh(place.id)
        #expect(dav.all["图/改名.png"] == "小图内容")
        #expect(dav.all[smallPath] == nil)
    }
}
