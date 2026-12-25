import Foundation
@testable import MarkioLibrary
import Testing

#if os(Linux)
/// 一台、两台设备对着真的 git（`FakeGit`）：推上去、取下来、对面有我们不碰的东西。
extension RealGit { @Suite struct GitTests {
    @Test(arguments: ["sha1", "sha256"]) func 推上去是一个提交再取下来一个字不差(_ format: String) async throws {
        let server = FakeGit(format), one = Rig(server), two = Rig(server, name: "手机")
        let files = ["首页.md": "# 首页\n", "日记/12-24.md": words(1..<200), "图/草图.bin": "\0\u{1}\u{2}", "空.md": "", "读书/a & b # 100% c.md": "茶", "读书/深/更深/一.md": "一"]
        try one.put(files)
        try await one.fine()
        #expect(server.all == files && server.count() == 1)
        #expect(try server.git("log", "-1", "--format=%s%n%an <%ae>") == "更新 6 个文件\nchen <chen@127.0.0.1>")
        server.check()
        try await two.fine()
        #expect(two.disk.all() == files)
        // 没有变化的一趟，只问一句分支在哪里。
        for device in [one, two] {
            server.forgetRequests()
            #expect(try await !device.fine().didWork)
            #expect(server.requests.count == 1)
        }
        try two.put(["日记/12-24.md": words(1..<200) + "\n晚上喝了一壶。\n"])
        try await two.fine()
        #expect(try server.git("log", "-1", "--format=%s") == "更新 12-24")
        try await one.fine()
        same(server, one, two)
    }

    /// 真的一起写、一起推，谁先谁后由机器定。
    @Test(arguments: ["sha1", "sha256"]) func 两台同时写同一篇十二轮一个字不丢(_ format: String) async throws {
        let server = FakeGit(format), one = Rig(server), two = Rig(server, name: "手机")
        try one.put(["茶.md": words(1..<7)])
        try await one.fine()
        try await two.fine()
        var marks = [String]()
        for round in 1...12 {
            for (device, who, at) in [(one, "甲", 0), (two, "乙", round % 3 == 0 ? 0 : 3)] {
                // 三轮里有一轮，两个人挤在同一段里写。
                var parts = (device.disk.text("茶.md") ?? "").components(separatedBy: "\n\n")
                parts[at] += "，\(who)〔\(round)〕"
                parts.insert("\(who)又写了一段〔\(round)〕", at: at + 1)
                marks += ["\(who)〔\(round)〕", "\(who)又写了一段〔\(round)〕"]
                try device.put(["茶.md": parts.joined(separator: "\n\n")])
            }
            async let a = one.sync(), b = two.sync()
            _ = try await (a, b)
        }
        for _ in 0..<6 { for device in [one, two] { try await device.fine() } }
        same(server, one, two)
        let all = server.all.values.joined()
        for mark in marks { #expect(all.contains(mark), "丢了 \(mark)") }
        // 一条直线，没有合并的提交，也没有谁把谁的历史盖掉。
        #expect(try server.git("rev-list", "--count", "--min-parents=2", "main") == "0")
        let history = try server.git("log", "-p", "main")
        for mark in marks { #expect(history.contains(mark)) }
    }

    @Test func 几台一起推只有一个写得进去别的重看一趟() async throws {
        let server = FakeGit(), all = (0..<4).map { Rig(server, name: "第 \($0) 台") }
        for (at, device) in all.enumerated() { try device.put(Dictionary(uniqueKeysWithValues: (0..<5).map { ("\(at)/\($0).md", "第 \(at) 台写的 \($0)") })) }
        try await withThrowingTaskGroup(of: Void.self) { group in
            for device in all { group.addTask { _ = try await device.sync() } }
            try await group.waitForAll()
        }
        for _ in 0..<2 { for device in all { try await device.fine() } }
        #expect(server.all.count == 20 && server.count() == 4)
        for device in all { same(server, device) }
    }

    @Test func 两边本来就一样的一个文件都不用取() async throws {
        let server = FakeGit(), one = Rig(server), two = Rig(server, name: "手机")
        for device in [one, two] { try device.put(Dictionary(uniqueKeysWithValues: (0..<30).map { ("\($0).md", "第 \($0) 篇") })) }
        try await one.fine()
        server.forgetRequests()
        try await two.fine()
        #expect(server.blobs == 0 && server.pushes == 0 && server.count() == 1)
    }

    @Test func 改名认得出来不用再传一遍也不用再取一遍() async throws {
        let server = FakeGit(), one = Rig(server), two = Rig(server, name: "手机")
        try one.put(["茶.md": words(1..<10), "酒.md": "黄酒"])
        try await one.fine()
        try await two.fine()
        try one.folder.move("茶.md", to: "读书/岩茶.md")
        // 另一台同时在旧名字上接着写。
        try two.put(["茶.md": words(1..<10) + "手机上加的\n"])
        try await one.fine()
        #expect(server.count() == 2)
        #expect(try server.git("show", "--format=", "--name-status", "-M", "main") == "R100\t茶.md\t读书/岩茶.md")
        server.forgetRequests()
        try await two.fine()
        #expect(server.blobs == 0)
        #expect(two.disk.text("读书/岩茶.md") == words(1..<10) + "手机上加的\n")
        try await one.fine()
        #expect(server.all == ["读书/岩茶.md": words(1..<10) + "手机上加的\n", "酒.md": "黄酒"])
        same(server, one, two)
    }

    @Test func 删了进回收站空了的文件夹也不留() async throws {
        let server = FakeGit(), one = Rig(server), two = Rig(server, name: "手机")
        for name in ["一.md", "二.md", "三.md", "旧的/四.md"] { try one.put([name: name]) }
        try await one.fine()
        try await two.fine()
        try FileManager.default.removeItem(at: one.disk.file("旧的/四.md"))
        try await one.fine()
        #expect(!server.names.contains("旧的/四.md"))
        #expect(try server.git("log", "-1", "--format=%s") == "删除 四")
        try await two.fine()
        #expect(!two.folder.isFolder("旧的"))
        #expect(try two.folder.trashed().map(\.path) == ["旧的/四.md"])
    }

    // MARK: 不碰的

    /// 子模块、链接、大文件的条子、看不懂的名字、点开头的：我们不碰，提交的时候原样带回去。
    @Test(arguments: ["sha1", "sha256"]) func 不碰的东西原样带回去(_ format: String) async throws {
        let pointer = "version https://git-lfs.github.com/spec/v1\noid sha256:4d7a214614ab2935c943f9e0ff69d22eadbb8f32b1258daaa5e2ca24d17e2393\nsize 12345\n"
        let server = FakeGit(format)
        server.commit([
            .init(path: "首页.md", data: Data("# 首页\n".utf8)), .init(path: "别名.md", data: Data("首页.md".utf8), mode: GitEntry.link),
            .init(path: "子仓库", data: Data(String(repeating: "1", count: format == "sha1" ? 40 : 64).utf8), mode: GitEntry.module), .init(path: "图/大.psd", data: Data(pointer.utf8)),
            .init(path: "脚本/跑.sh", data: Data("#!/bin/sh\necho 好\n".utf8), mode: "100755"), .init(path: "脚本/搬.sh", data: Data("搬".utf8), mode: "100755"),
            .init(path: ".github/workflows/a.yml", data: Data("on: push\n".utf8)),
        ])
        // 名字不是 UTF-8 的，用真的 git 放进去一个。
        let strange = String(decoding: try server.raw(["hash-object", "-w", "--stdin"], input: Data("怪".utf8)), as: UTF8.self).trimmingCharacters(in: .newlines)
        let listed = try server.raw(["ls-tree", "-z", "main"]) + Data("100644 blob \(strange)\t".utf8) + [0xff, 0xfe, 97, 0]
        let top = String(decoding: try server.raw(["mktree", "-z"], input: listed), as: UTF8.self).trimmingCharacters(in: .newlines)
        try server.git("update-ref", "refs/heads/main", server.git("commit-tree", top, "-p", "main", "-m", "怪名字"))

        let device = Rig(server)
        let report = try await device.fine()
        // 说不清的不落地，也不当成出了错，但是说得出有哪几个。
        #expect(Set(report.untouched.map(\.path)) == ["\u{fffd}\u{fffd}a", "别名.md", "图/大.psd", "子仓库"])
        #expect(report.untouched.first { $0.path.hasSuffix("a") }?.why == "名字不是 UTF-8，没有动它")
        #expect(device.disk.all() == ["首页.md": "# 首页\n", "脚本/跑.sh": "#!/bin/sh\necho 好\n", "脚本/搬.sh": "搬"])
        func lines() throws -> [Data: Data] {
            Dictionary(uniqueKeysWithValues: try server.raw(["ls-tree", "-r", "-z", "main"]).split(separator: 0).map { line in
                let end = line.firstIndex(of: 9)!
                return (Data(line[line.index(after: end)...]), Data(line[..<end]))
            })
        }
        var before = try lines()
        try device.put(["首页.md": "# 首页\n\n改过了\n", "脚本/跑.sh": "#!/bin/sh\necho 改过了\n", "新.md": "新的"])
        try device.folder.move("脚本/搬.sh", to: "脚本/搬过.sh")
        try await device.fine()
        let after = try lines()
        for name in ["首页.md", "脚本/跑.sh", "脚本/搬.sh"] { before[Data(name.utf8)] = nil }
        for (name, was) in before { #expect(after[name] == was) }
        #expect(after.count == before.count + 4)
        // 可执行的还是可执行的，改名也跟着走。
        #expect(server.tree()[Exact("脚本/跑.sh")]?.mode == "100755" && server.tree()[Exact("脚本/搬过.sh")]?.mode == "100755")
        server.check()
        // 条子只取过一次，认得以后不再取。
        server.forgetRequests()
        try await device.fine()
        #expect(server.requests.count == 1)
    }

    /// 整个文件夹的名字都不是 UTF-8 的（从老 Windows 上来的）：里面的说不出，旁边的照常，也不会挡着本地同名的。
    @Test func 名字是旧编码的文件夹说得出来() async throws {
        let server = FakeGit()
        func said(_ words: [String], _ input: Data) throws -> String { String(decoding: try server.raw(words, input: input), as: UTF8.self).trimmingCharacters(in: .newlines) }
        let blob = try said(["hash-object", "-w", "--stdin"], Data("旧".utf8)), inside = try said(["mktree"], Data("100644 blob \(blob)\ta.md\n".utf8))
        // “笔记”和“日记”写成 GBK。
        let about = Data("040000 tree \(inside)\t".utf8)
        let top = try said(["mktree", "-z"], about + [0xb1, 0xca, 0xbc, 0xc7, 0] + about + [0xc8, 0xd5, 0xbc, 0xc7, 0])
        try server.git("update-ref", "refs/heads/main", server.git("commit-tree", top, "-m", "旧编码"))
        let device = Rig(server), report = try await device.fine()
        #expect(Set(report.untouched.map(\.path)).count == 2 && report.untouched.allSatisfy { $0.why.contains("UTF-8") })
        #expect(device.disk.all().isEmpty)
        try device.put(["笔记/新的.md": "新的"])
        try await device.fine()
        #expect(server.all["笔记/新的.md"] == "新的")
        #expect(try server.git("ls-tree", "main").split(separator: "\n").count { $0.contains(inside) } == 2)
        server.check()
    }

    @Test func 本地正好有个同名的不能把对面的链接和子模块盖掉() async throws {
        let server = FakeGit()
        server.commit([.init(path: "首页.md", data: Data("首页".utf8)), .init(path: "别名.md", data: Data("首页.md".utf8), mode: GitEntry.link), .init(path: "子仓库", data: Data(String(repeating: "1", count: 40).utf8), mode: GitEntry.module)])
        let device = Rig(server)
        try device.put(["别名.md": "我自己写的", "子仓库/一.md": "也是我写的", "二.md": "这一篇没事"])
        let before = server.tree(), report = try await device.sync()
        #expect(report.troubles.keys.sorted() == ["别名.md", "子仓库/一.md"] && report.troubles["别名.md"]?.contains("链接") == true)
        let after = server.tree()
        for name in ["别名.md", "子仓库"] { #expect(before[Exact(name)]?.id == after[Exact(name)]?.id && before[Exact(name)]?.mode == after[Exact(name)]?.mode) }
        #expect(server.all["二.md"] == "这一篇没事")
        #expect(device.disk.text("别名.md") == "我自己写的" && device.disk.text("子仓库/一.md") == "也是我写的")
    }

    @Test func 仓库里写明不要的新文件不推早就在里面的照常() async throws {
        let server = FakeGit(), device = Rig(server)
        server.commit([".gitignore": "草稿/\n*.tmp\n", "草稿/早就在的.md": "旧", "首页.md": "首页"])
        try await device.fine()
        try device.put(["草稿/新的.md": "不推", "a.tmp": "不推", "草稿/早就在的.md": "改过了", "茶.md": "推"])
        try await device.fine()
        #expect(server.names == [".gitignore", "茶.md", "草稿/早就在的.md", "首页.md"].sorted())
        #expect(server.all["草稿/早就在的.md"] == "改过了" && device.disk.text("草稿/新的.md") == "不推")
        // 不要的也不算“还没传的”。
        #expect(try Engine.unsent(device.folder, device.ledger()) == 0)
        // 规矩改了，下一趟就照新的来。
        server.commit([".gitignore": "*.tmp\n"])
        try await device.fine()
        #expect(server.all["草稿/新的.md"] == "不推" && !server.names.contains("a.tmp"))
    }

    @Test func 只同步仓库里的一个文件夹() async throws {
        let server = FakeGit(as: { var own = $0; own.folder = "笔记/我的"; return own }), device = Rig(server)
        server.commit([".gitignore": "笔记/我的/草稿/\n", "README.md": "别的", "笔记/我的/一.md": "一", "笔记/别人的.md": "别人"])
        try await device.fine()
        #expect(device.disk.all() == ["一.md": "一"])
        try device.put(["二.md": "二", "草稿/三.md": "不推"])
        try FileManager.default.removeItem(at: device.disk.file("一.md"))
        try await device.sync(approving: true)
        try await device.fine()
        #expect(server.names == [".gitignore", "README.md", "笔记/别人的.md", "笔记/我的/二.md"].sorted())
        #expect(try Engine.unsent(device.folder, device.ledger()) == 0)
    }

    @Test func 要放进大文件的和太大的不推别的照推() async throws {
        let server = FakeGit(), device = Rig(server)
        server.commit([".gitattributes": "*.psd filter=lfs diff=lfs merge=lfs -text\n"])
        try device.put(["图/大.psd": "原图", "一.md": "照推", "录像.mp4": ""])
        try device.disk.put(Data(count: 1 << 20 + 1), "录像.mp4")
        #expect(GitRemote.largest == 50 << 20)
        let report = try await device.sync(server.link(largest: 1 << 20))
        #expect(Set(report.troubles.keys) == ["图/大.psd", "录像.mp4"])
        #expect(report.troubles["图/大.psd"]?.contains("LFS") == true && report.troubles["录像.mp4"]?.contains("超过 1 MB") == true)
        #expect(server.all == ["一.md": "照推"] && device.folder.item("录像.mp4") != nil)
    }

    // MARK: 名字

    @Test func 只差大小写的放不下的那个说出来也不反复取() async throws {
        let server = FakeGit(), device = Rig(server, isBlind: true)
        server.commit(["Tea.md": "大写", "tea.md": "小写", "好的.md": "好的", "Notes/一.md": "一", "notes/二.md": "二"])
        var report = try await device.sync()
        #expect(report.troubles.count == 1 && report.troubles.first?.key.lowercased() == "tea.md" && report.troubles.first?.value.contains("只差大小写") == true)
        #expect(device.disk.all().count == 4 && device.disk.text("好的.md") == "好的")
        server.forgetRequests()
        report = try await device.sync()
        #expect(report.troubles.count == 1 && server.requests.count == 1)
        // 别的照样推，放不下的还在对面，两个只差大小写的文件夹也不会互相改名。
        try device.folder.overwrite(Data("改过了".utf8), at: "好的.md")
        try device.folder.overwrite(Data("二，改过".utf8), at: "Notes/二.md")
        try await device.sync()
        #expect(server.all == ["Tea.md": "大写", "tea.md": "小写", "好的.md": "改过了", "Notes/一.md": "一", "notes/二.md": "二，改过"])
    }

    /// 只改了大小写的名字，对面跟着改，别的设备也跟着改。
    @Test func 只改大小写也认得出是改名() async throws {
        let server = FakeGit(), one = Rig(server, isBlind: true), two = Rig(server, name: "手机", isBlind: true)
        try one.put(["tea.md": "春茶", "酒.md": "黄酒"])
        try await one.fine()
        try await two.fine()
        try one.folder.move("tea.md", to: "Tea.md")
        try await one.fine()
        #expect(server.names == ["Tea.md", "酒.md"])
        try await two.fine()
        same(server, one, two)
    }

    /// 名字看起来一样、编码不同的两篇，仓库里放得下。只落一篇，说出来，另一篇原样在对面。
    @Test func 两个名字看起来一样的都不丢() async throws {
        let (composed, apart) = ("R\u{e9}sum\u{e9}.md", "Re\u{301}sume\u{301}.md")
        let server = FakeGit(), device = Rig(server)
        server.commit([.init(path: composed, data: Data("甲写的".utf8)), .init(path: apart, data: Data("乙写的".utf8))])
        let report = try await device.sync()
        #expect(report.troubles.count == 1 && report.troubles.first?.value.contains("看起来一样") == true)
        let mine = try #require(device.disk.all().first)
        let before = server.tree()
        try device.folder.overwrite(Data((mine.value + "，又改了").utf8), at: mine.key)
        try await device.sync()
        // 这两个名字用 == 比是一样的，只能照内容认。
        let after = server.tree(), (own, other) = mine.value == "甲写的" ? (composed, apart) : (apart, composed)
        #expect(after.count == 2 && before[Exact(other)]?.id == after[Exact(other)]?.id)
        #expect(try server.git("show", "main:\(own)") == mine.value + "，又改了")
        // 本地删掉的只是自己的那一篇。
        try FileManager.default.removeItem(at: device.disk.file(mine.key))
        try await device.sync(approving: true)
        #expect(server.tree()[Exact(other)] != nil)
    }

    /// 重音字母拆开写的（Mac 上常有）：新的合起来写，对面原来拆着的照它的来，不会多出一篇。
    @Test func 重音字母的两种拼法算同一篇() async throws {
        let server = FakeGit(), device = Rig(server)
        server.commit([.init(path: "Cafe\u{301}.md", data: Data("旧的".utf8))])
        try await device.fine()
        try device.folder.overwrite(Data("改过".utf8), at: "Cafe\u{301}.md")
        try device.put(["新 Cafe\u{301}.md": "新的"])
        try await device.fine()
        #expect(Set(server.tree().keys) == [Exact("Cafe\u{301}.md"), Exact("新 Caf\u{e9}.md")])
        #expect(try await !device.fine().didWork)
    }

    // MARK: 别的

    /// 同一秒里改的、大小也一样，看编号就知道变了。
    @Test func 大小一样的改动也看得到() async throws {
        let server = FakeGit(), one = Rig(server), two = Rig(server, name: "手机")
        try one.put(["清单.md": "买 1 斤苹果\n\n买 1 斤梨\n"])
        try await one.fine()
        try await two.fine()
        try two.put(["清单.md": "买 9 斤苹果\n\n买 1 斤梨\n"])
        try await two.fine()
        try one.put(["清单.md": "买 1 斤苹果\n\n买 5 斤梨\n"])
        try await one.fine()
        try await two.fine()
        #expect(server.all["清单.md"] == "买 9 斤苹果\n\n买 5 斤梨\n")
        same(server, one, two)
    }

    @Test func 对面不会只给目录也同步得了() async throws {
        let server = FakeGit(), one = Rig(server), two = Rig(server, name: "手机")
        try server.git("config", "uploadpack.allowFilter", "false")
        try one.put(Dictionary(uniqueKeysWithValues: (0..<12).map { ("\($0).md", "第 \($0) 篇") }))
        try await one.fine()
        server.forgetRequests()
        try await two.fine()
        // 文件跟着目录一起来了，不用再要一遍。
        #expect(server.blobs == 0)
        try two.put(["3.md": "手机改的"])
        try await two.fine()
        try await one.fine()
        #expect(one.disk.text("3.md") == "手机改的")
        same(server, one, two)
    }

    @Test func 还没到推的时候只取不传本地的一样不动() async throws {
        let server = FakeGit(), one = Rig(server), two = Rig(server, name: "手机")
        for name in ["一.md", "二.md", "三.md", "四.md", "五.md"] { try one.put([name: words(1..<6) + name]) }
        try await one.fine()
        try await two.fine()
        try two.put(["一.md": "手机写在前面\n\n" + (two.disk.text("一.md") ?? ""), "六.md": "手机的新的一篇"])
        try await two.fine()
        let before = server.head()

        try one.put(["一.md": (one.disk.text("一.md") ?? "") + "\n\n书房写在后面", "七.md": "书房的新的一篇"])
        try FileManager.default.removeItem(at: one.disk.file("二.md"))
        try one.folder.move("三.md", to: "新三.md")
        server.forgetRequests()
        let report = try await one.sync(isHolding: true)
        fine(report)
        #expect(report.isWaiting && server.head() == before && server.pushes == 0)
        // 对面的进来了，本地删的、改名的没有被补回来。
        #expect(one.disk.all() == [
            "一.md": "手机写在前面\n\n" + words(1..<6) + "一.md\n\n书房写在后面", "四.md": words(1..<6) + "四.md", "五.md": words(1..<6) + "五.md", "六.md": "手机的新的一篇", "七.md": "书房的新的一篇",
            "新三.md": words(1..<6) + "三.md",
        ])
        try await one.fine()
        #expect(one.disk.all() == server.all)
        // 攒着的一次推完。
        #expect(server.pushes == 1)
        #expect(try await !one.sync(isHolding: true).isWaiting)
    }

    /// 两千篇，四十个文件夹。次数是死的，时间印出来看，要 `C=release` 才作数；没优化的时候只放四百篇。
    @Test(arguments: ["sha1", "sha256"]) func 两千篇问几次(_ format: String) async throws {
        #if DEBUG
        let many = 400
        #else
        let many = 2_000
        #endif
        let server = FakeGit(format), one = Rig(server, width: 4), two = Rig(server, name: "手机", width: 4)
        try one.put(Dictionary(uniqueKeysWithValues: (0..<many).map { ("第 \($0 % 40) 夹/\($0).md", "# 第 \($0) 篇\n\n\(words($0..<$0 + 20))") }))
        func turn(_ what: String, _ device: Rig, most: Int) async throws {
            server.forgetRequests()
            let clock = ContinuousClock.now
            try await device.fine()
            let time = ContinuousClock.now - clock, asked = server.requests, sent = asked.reduce(0) { $0 + ($1.body?.count ?? 0) }
            print("\(format) \(what)：\(Int(time.seconds * 1_000)) 毫秒，\(asked.count) 次请求，发出 \(sent / 1_024) KB")
            #expect(asked.count <= most, "\(what)：\(asked.count) 次")
        }
        // 碰一次壁、打两次招呼、看三次分支、推一次。
        try await turn("第一次推", one, most: 8)
        #expect(server.tree().count == many && server.count() == 1)
        // 前面那几次以外，目录一次，内容每次两百篇。
        try await turn("第一次取", two, most: 16)
        #expect(one.disk.all() == two.disk.all())
        try await turn("没有变化", one, most: 1)
        try await turn("没有变化", two, most: 1)
        try one.put(["第 7 夹/7.md": "改了一篇"])
        try await turn("推一篇", one, most: 4)
        try await turn("取一篇", two, most: 3)
        #expect(two.disk.text("第 7 夹/7.md") == "改了一篇")
        server.check()
        print("放在 \(one.disk.url.path)")
    }
}}
#endif
