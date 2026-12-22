import Foundation
@testable import MarkioLibrary
import MarkioText
import Testing

/// 传到一半、没有回音、两台同时写：怎么断都不丢字。
@Suite struct LostWordsTests {
    // MARK: 传到一半

    @Test func 先传到旁边再换上去() async throws {
        let server = FakeDAV(), rig = Rig(server)
        try rig.put(["一.md": words(0..<9)])
        try await rig.sync()
        try rig.put(["一.md": words(0..<10)])
        server.fail { $0.method == "PUT" ? .cut : nil }
        _ = try? await rig.sync()
        #expect(server.all["一.md"] == words(0..<9), "断了也看不见半截的")
        server.fail(nil)
        try await rig.sync()
        #expect(server.all["一.md"] == words(0..<10))
        #expect(rig.disk.text("一.md") == words(0..<10))
    }

    @Test func 没收全的不写进本地() async throws {
        struct Short: Transport {
            let server: FakeDAV
            let isShort: Box<Bool>
            func send(_ request: HTTPRequest) async throws -> HTTPReply {
                var reply = try await server.send(request)
                if isShort.value, request.method == "GET" { reply.body = reply.body.prefix(reply.body.count / 2) }
                return reply
            }
        }
        let server = FakeDAV(), rig = Rig(server), isShort = Box(false)
        server.put(words(0..<9), "一.md")
        try await rig.sync(over: Short(server: server, isShort: isShort))
        server.put(words(0..<12), "一.md")
        server.put(words(20..<30), "二.md")
        isShort.change { $0 = true }
        let report = try await rig.sync(over: Short(server: server, isShort: isShort))
        #expect(Set(report.troubles.keys) == ["一.md", "二.md"])
        #expect(rig.disk.all() == ["一.md": words(0..<9)])
        isShort.change { $0 = false }
        try await rig.sync(over: Short(server: server, isShort: isShort))
        #expect(rig.disk.all() == server.all)
    }

    @Test func 下载的时候本地又写了字() async throws {
        let server = FakeDAV(), rig = Rig(server)
        try rig.put(["一.md": "甲\n\n乙\n\n丙\n"])
        try await rig.sync()
        server.put("甲，对面写的\n\n乙\n\n丙\n", "一.md")
        let isDone = Box(false)
        server.fail { [disk = rig.disk] request in
            if request.method == "GET", !isDone.change({ let old = $0; $0 = true; return old }) { try? disk.put("甲\n\n乙\n\n丙，刚写的\n", "一.md") }
            return nil
        }
        try await rig.sync()
        #expect(rig.disk.text("一.md") == "甲，对面写的\n\n乙\n\n丙，刚写的\n")
        #expect(server.all == rig.disk.all())
    }

    @Test func 别人留下的半截不当成后半篇被删了() async throws {
        let server = FakeDAV(.init(guardsPut: false, guardsDelete: false, guardsMove: false, canMove: false, tears: true)), rig = Rig(server)
        let whole = words(0..<9), half = String(whole.prefix(whole.count / 2))
        server.put(whole, "一.md")
        try await rig.sync()
        // 有没有记录，都看得出来是半截。
        for losesBooks in [false, true] {
            if losesBooks { Database.delete(rig.books.file("同步.sqlite")) }
            server.put(half, "一.md")
            #expect(try await rig.sync().troubles["一.md"] != nil)
            #expect(rig.disk.text("一.md") == whole)
            server.put(whole + "\n后来传完的\n", "一.md")
            try await rig.sync()
            #expect(rig.disk.text("一.md") == whole + "\n后来传完的\n")
            server.put(whole, "一.md")
            rig.clock.change { $0 += Engine.crossing }
            try await rig.sync()
            try rig.put(["一.md": whole])
        }
    }

    @Test func 我传到一半被别人接着改过也不丢后半篇() async throws {
        let server = FakeDAV(.init(guardsPut: false, guardsDelete: false, guardsMove: false, canMove: false, tears: true)), rig = Rig(server)
        try rig.put(["一.md": words(0..<9)])
        try await rig.sync()
        rig.clock.change { $0 += Engine.crossing }
        try await rig.sync()
        try rig.put(["一.md": "新的开头\n" + words(0..<9)])
        server.fail { $0.method == "PUT" ? .cut : nil }
        _ = try? await rig.sync()
        server.fail(nil)
        let half = try #require(server.all["一.md"])
        #expect(half.hasPrefix("新的开头") && !half.contains("〔8〕"))
        server.put(half + "\n别人加的\n", "一.md")
        rig.clock.change { $0 += 3_600 }
        try await rig.sync()
        for at in 0..<9 { #expect(server.all["一.md"]?.contains("第〔\(at)〕段") == true) }
        #expect(server.all["一.md"]?.contains("别人加的") == true && server.all == rig.disk.all())
    }

    // MARK: 没有回音

    @Test(arguments: [Fault.replyLost, .lost], [0, 1, 2])
    func 传了没回音不丢也不重(_ fault: Fault, _ kind: Int) async throws {
        let server: any FakeServer = [FakeDAV(), FakeDAV(.init(guardsPut: false, guardsDelete: false, guardsMove: false, canMove: false)), FakeS3()][kind]
        let rig = Rig(server)
        try rig.put(["一.md": words(0..<3)])
        try await rig.sync()
        try rig.put(["一.md": words(0..<4)])
        let isDone = Box(false)
        server.fail { request in
            guard ["PUT", "MOVE"].contains(request.method), !isDone.change({ let old = $0; $0 = true; return old }) else { return nil }
            return fault
        }
        _ = try? await rig.sync()
        server.fail(nil)
        try rig.put(["一.md": words(0..<5)])
        try await rig.sync()
        #expect(server.all == ["一.md": words(0..<5)])
        #expect(rig.disk.all() == server.all)
    }

    @Test func 差一个字的两段是两件事() {
        #expect(!Traces.isThere(before: "", mine: "第〔1〕段", theirs: "第〔9〕段"))
        #expect(!Traces.isThere(before: "买 2 盒", mine: "买 3 盒", theirs: "买 2 盒"))
        #expect(!Traces.isThere(before: "", mine: "好\n好", theirs: "好"))
        #expect(Traces.isThere(before: "", mine: "第〔1〕段", theirs: "别的\n第〔1〕段"))
        #expect(!Traces.landed(before: "甲\n乙", mine: "甲\n乙\n第〔1〕段", theirs: "甲\n乙\n第〔9〕段"))
    }

    @Test func 没回音以后对面有一段很像的不当成是我写的() async throws {
        let server = FakeDAV(.init(guardsPut: false, guardsDelete: false, guardsMove: false, canMove: false)), rig = Rig(server)
        try rig.put(["一.md": "标题\n"])
        try await rig.sync()
        try rig.put(["一.md": "标题\n\n第〔1〕段\n"])
        server.fail { $0.method == "PUT" ? .lost : nil }
        _ = try? await rig.sync()
        server.fail(nil)
        server.put("标题\n\n第〔9〕段\n", "一.md")
        rig.clock.change { $0 += 100 }
        for _ in 0..<3 { try await rig.sync() }
        let whole = rig.disk.all().values.joined()
        #expect(whole.contains("第〔1〕段") && whole.contains("第〔9〕段"))
        #expect(server.all == rig.disk.all())
    }

    @Test func 删了没回音那个名字又被别人用了() async throws {
        let server = FakeDAV(), rig = Rig(server)
        try rig.put(["旧名.md": words(0..<4), "别的.md": "2"])
        try await rig.sync()
        // 改了名又改了字，对面只能一删一增；删的那一下没有回音。
        try rig.folder.trash("旧名.md")
        server.fail { $0.method == "DELETE" ? .replyLost : nil }
        _ = try? await rig.sync()
        server.fail(nil)
        #expect(server.all == ["别的.md": "2"])
        server.put("后来的人写的", "旧名.md")
        try rig.put(["新名.md": words(0..<4)])
        try await rig.sync()
        #expect(rig.disk.all() == ["别的.md": "2", "旧名.md": "后来的人写的", "新名.md": words(0..<4)])
        #expect(server.all == rig.disk.all())
    }

    @Test func 删了没回音又还原回来的不再删一遍() async throws {
        let server = FakeDAV(), rig = Rig(server)
        try rig.put(["一.md": "1", "二.md": "2"])
        try await rig.sync()
        try rig.folder.trash("一.md")
        server.fail { $0.method == "DELETE" ? .replyLost : nil }
        _ = try? await rig.sync()
        server.fail(nil)
        _ = try rig.folder.restore("一.md")
        try await rig.sync()
        #expect(rig.disk.all() == ["一.md": "1", "二.md": "2"])
        #expect(server.all == rig.disk.all())
    }

    @Test func 挡不住同时写的服务器上两台设备不会来回改个没完() async throws {
        // 名字、标记、时间各有各的缺法。
        for server in [FakeS3(.init(guardsPut: false, guardsDelete: false)), FakeS3(.init(guardsPut: false, guardsDelete: false, tellsTag: false)),
                       FakeDAV(.init(guardsPut: false, guardsDelete: false, guardsMove: false))] as [any FakeServer] {
            let (first, second) = (Rig(server), Rig(server))
            try first.put(["一.md": "头\n\n尾\n"])
            try await first.sync()
            try await second.sync()
            try first.put(["一.md": "头\n\n第〔1〕段\n\n尾\n"])
            try second.put(["一.md": "头\n\n第〔2〕段\n\n尾\n"])
            // 两台几乎同时写，读回来核对的那一下又断了。
            server.fail { ["GET", "HEAD"].contains($0.method) && !type(of: server).isList($0) ? .lost : nil }
            for rig in [first, second] { _ = try? await rig.sync() }
            server.fail(nil)
            var rounds = 0
            repeat {
                rounds += 1
                var didWork = false
                for rig in [first, second] {
                    for other in [first, second] { other.clock.change { $0 += 61 } }
                    if try await rig.sync().didWork { didWork = true }
                }
                if !didWork { break }
            } while rounds < 12
            #expect(rounds < 12)
            #expect(first.disk.all() == server.all && second.disk.all() == server.all)
            #expect(server.all["一.md"]?.contains("第〔1〕段") == true && server.all["一.md"]?.contains("第〔2〕段") == true)
        }
    }

    @Test(arguments: [true, false]) func 被盖掉以后别人又接着写也补得回来(_ canMove: Bool) async throws {
        let server = FakeDAV(.init(guardsPut: false, guardsDelete: false, guardsMove: false, canMove: canMove)), rig = Rig(server)
        try rig.put(["一.md": "标题\n"])
        try await rig.sync()
        try rig.put(["一.md": "标题\n\n第〔1〕段\n"])
        try await rig.sync()
        // 同时写的人没看见我这一段。隔了很久又添了一段，我才再看。
        rig.clock.change { $0 += 3_600 }
        server.put("标题\n\n第〔9〕段\n\n后来的\n", "一.md")
        try await rig.sync()
        #expect(rig.disk.text("一.md")?.contains("第〔1〕段\n") == true && rig.disk.text("一.md")?.contains("第〔9〕段\n\n后来的") == true)
        #expect(server.all == rig.disk.all())
    }

    @Test func 刚写好就被没看见的人删了要传回去() async throws {
        for manner in [FakeDAV.Manner(guardsDelete: false), .init(guardsPut: false, guardsDelete: false, guardsMove: false)] {
            let server = FakeDAV(manner), rig = Rig(server)
            try rig.put(["一.md": "标题\n", "二.md": "2", "三.md": "3"])
            try await rig.sync()
            rig.clock.change { $0 += Engine.crossing }
            try await rig.sync()
            try rig.put(["一.md": "标题\n\n刚写的\n"])
            try await rig.sync()
            server.delete("一.md")
            try await rig.sync()
            #expect(server.all["一.md"] == "标题\n\n刚写的\n" && server.all == rig.disk.all())
            // 过一会儿看过了还在，再删就是真的删了。
            rig.clock.change { $0 += Engine.crossing }
            try await rig.sync()
            server.delete("一.md")
            try await rig.sync()
            #expect(rig.disk.all().count == 2)
        }
    }

    @Test func 看得太早不算核实过() async throws {
        let server = FakeDAV(.init(guardsPut: false, guardsDelete: false, guardsMove: false)), rig = Rig(server)
        try rig.put(["一.md": "标题\n"])
        try await rig.sync()
        rig.clock.change { $0 += Engine.crossing }
        try await rig.sync()
        try rig.put(["一.md": "标题\n\n第〔1〕段\n"])
        // 刚写完就看，还在；可是同时写的那个人慢，这时候才盖上来。
        for _ in 0..<2 { try await rig.sync() }
        server.put("标题\n\n第〔9〕段\n", "一.md")
        try await rig.sync()
        #expect(server.all["一.md"]?.contains("第〔1〕段") == true && server.all["一.md"]?.contains("第〔9〕段") == true)
        #expect(server.all == rig.disk.all())
    }

    @Test func 核实过的别处删了就是删了() async throws {
        let server = FakeDAV(.init(guardsPut: false, guardsDelete: false, guardsMove: false)), rig = Rig(server)
        try rig.put(["一.md": "标题\n"])
        try await rig.sync()
        try rig.put(["一.md": "标题\n\n第〔1〕段\n"])
        try await rig.sync()
        rig.clock.change { $0 += Engine.crossing }
        try await rig.sync()
        server.put("标题\n\n改成别的\n", "一.md")
        try await rig.sync()
        #expect(rig.disk.text("一.md") == "标题\n\n改成别的\n" && server.all == rig.disk.all())
    }

    @Test func 没核实就被接着往下写的不会多出一行() async throws {
        let server = FakeDAV(.init(guardsPut: false, guardsDelete: false, guardsMove: false)), rig = Rig(server)
        try rig.put(["一.md": "我今天去了\n"])
        try await rig.sync()
        server.put("我今天去了公园\n", "一.md")
        try await rig.sync()
        #expect(rig.disk.text("一.md") == "我今天去了公园\n" && server.all == rig.disk.all())
        #expect(Traces.missing(before: "", mine: "第〔1〕段", theirs: "第〔9〕段") == ["第〔1〕段": 1])
        #expect(!Traces.missing(before: "我今天去了公园", mine: "我今天去了公园\n我今天去了", theirs: "我今天去了公园").isEmpty, "原来就有的不算")
    }

    @Test(.timeLimit(.minutes(1))) func 几千行都不一样也算得动() {
        let (mine, theirs) = ((0..<3_000).map { "我写的第 \($0) 行" }.joined(separator: "\n"), (0..<3_000).map { "对面的第 \($0) 行" }.joined(separator: "\n"))
        #expect(Traces.missing(before: "", mine: mine, theirs: theirs).count == 3_000)
        guard case let .merged(both) = Traces.merge(.overrun(nil), before: nil, mine: mine, theirs: theirs) else {
            Issue.record("合不起来")
            return
        }
        #expect(both.split(separator: "\n").count == 6_000)
    }

    @Test func 补回去的时候只添不减() {
        func fill(_ before: String, _ mine: String, _ theirs: String) -> Merge.Result { Traces.merge(.overrun("旧"), before: before, mine: mine, theirs: theirs) }
        // 我把甲改成了乙，对面还是甲：说不准是没看见还是又改了回去，两个都留。
        #expect(fill("头\n第〔1〕段\n尾", "头\n第〔2〕段\n尾", "头\n第〔1〕段\n尾") == .merged("头\n第〔1〕段\n第〔2〕段\n尾"))
        // 接着写的，原来那半句不用再留一遍。
        #expect(fill("头\n今天\n尾", "头\n今天下雨\n尾", "头\n今天\n尾\n又") == .merged("头\n今天下雨\n尾\n又"))
        // 对面已经有的不再添一遍，我删掉的也不再删。
        #expect(fill("头\n删掉的\n尾", "头\n尾\n我的一\n我的二", "头\n删掉的\n尾\n别的\n我的一") == .merged("头\n删掉的\n尾\n别的\n我的一\n我的二"))
    }
}
