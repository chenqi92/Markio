import Foundation
@testable import MarkioLibrary
import Testing

@Suite struct LessonTests {
    private static let six = Dictionary(uniqueKeysWithValues: (0..<6).map { ("\($0).md", "第 \($0) 篇") })

    // MARK: 看不清楚的，不能当成没有了

    @Test(arguments: [Fault.login, .halfList, .emptyList, .status(500), .status(200), .status(204), .replyLost, .lost], [0, 1])
    func 列表不完整时谁也不删(_ fault: Fault, _ kind: Int) async throws {
        let rig = Rig(kind == 0 ? FakeDAV() : FakeS3() as any FakeServer)
        try rig.put(Self.six)
        try await rig.sync()
        #expect(rig.server.all == Self.six)
        try rig.put(["新的.md": "刚写的"])
        rig.server.fail { type(of: rig.server).isList($0) ? fault : nil }
        let report = try? await rig.sync(approving: false)
        // 说是空的，也只能停下来问人。
        if case .emptyList = fault { #expect(report?.held.count == 6) } else { #expect(report == nil) }
        #expect(rig.disk.all().count == 7)
        #expect(rig.server.all.count >= 6)
        rig.server.fail(nil)
        try await rig.sync()
        #expect(rig.disk.all().count == 7 && rig.server.all == rig.disk.all())
    }

    @Test func 列表断在哪里都看得出来() async throws {
        let server = FakeDAV()
        for (path, text) in Self.six { server.put(text, path) }
        let ask = HTTPRequest(method: "PROPFIND", url: FakeDAV.address, headers: ["Depth": "1", "Authorization": "Basic " + Data("小陈:密码".utf8).base64EncodedString()])
        let whole = try await server.send(ask).body
        #expect(DavXML.read(whole)?.count == 7)
        for cut in 0..<whole.count { #expect(DavXML.read(whole.prefix(cut)) == nil, "断在 \(cut)") }
    }

    @Test func S3的列表断在哪里都看得出来() async throws {
        /// 有的服务器不说一共几个，那样只能靠看有没有收尾。
        struct Cut: Transport {
            let server: FakeS3, size: Int
            func send(_ request: HTTPRequest) async throws -> HTTPReply {
                var reply = try await server.send(request)
                reply.body = Data(String(decoding: reply.body, as: UTF8.self).replacing(/<KeyCount>\d+<\/KeyCount>/, with: "").utf8.prefix(size))
                return reply
            }
        }
        let server = FakeS3()
        for (path, text) in Self.six { server.put(text, path) }
        #expect(try await server.remote(Cut(server: server, size: .max)).list().files.count == 6)
        var size = 0
        while true {
            guard let seen = try? await server.remote(Cut(server: server, size: size)).list() else {
                size += 1
                continue
            }
            #expect(seen.files.count == 6, "断在 \(size)")
            break
        }
    }

    @Test func 有一个文件夹列不出来不当成里面没了() async throws {
        let rig = Rig.dav()
        try rig.put(["甲/一.md": "1", "乙/二.md": "2", "丙.md": "3"])
        try await rig.sync()
        rig.server.fail { FakeDAV.isList($0) && $0.url.path(percentEncoded: false).contains("甲") ? .status(500) : nil }
        try rig.put(["乙/二.md": "2 改"])
        let report = try await rig.sync()
        #expect(report.held.isEmpty)
        #expect(rig.disk.all().count == 3)
        #expect(rig.server.all["乙/二.md"] == "2 改", "别的文件夹照常同步")
    }

    @Test func 换了服务器或桶就从头认识() async throws {
        let rig = Rig(FakeS3())
        try rig.put(Self.six)
        try await rig.sync()
        // 同样的地址，换一个空的桶名字下面。
        let other = FakeS3(prefix: "另一处")
        other.put("对面原有的", "6.md")
        other.put("第 0 篇", "0.md")
        try await rig.sync(other.remote())
        #expect(rig.disk.all().count == 7)
        #expect(other.all == rig.disk.all())
        #expect(rig.server.all == Self.six, "原来那边一个字没动")
    }

    @Test func 少一两个照删少一大批先问() async throws {
        let rig = Rig.dav()
        let server = rig.server as! FakeDAV
        let files = Dictionary(uniqueKeysWithValues: (0..<40).map { ("\($0).md", "第 \($0) 篇") })
        try rig.put(files)
        try await rig.sync()
        for at in 0..<4 { server.delete("\(at).md") }
        var report = try await rig.sync()
        #expect(report.held.isEmpty && rig.disk.all().count == 36)
        for at in 4..<9 { server.delete("\(at).md") }
        report = try await rig.sync(approving: true)
        #expect(report.held.count == 5 && rig.disk.all().count == 36)
        report = try await rig.sync()
        #expect(report.held.isEmpty && rig.disk.all().count == 31)
        // 反过来，本地少了一大批，对面也先不删。
        for at in 9..<15 { try FileManager.default.removeItem(at: rig.disk.file("\(at).md")) }
        report = try await rig.sync()
        #expect(report.held.count == 6 && server.all.count == 31)
        #expect(!server.requests.suffix(8).contains { $0.method == "DELETE" })
    }

    @Test func 总共就一篇没了也要问() async throws {
        let rig = Rig.dav()
        try rig.put(["一.md": "1"])
        try await rig.sync()
        (rig.server as! FakeDAV).delete("一.md")
        #expect(try await rig.sync().held == ["一.md"])
        #expect(rig.disk.all().count == 1)
    }

    // MARK: 哪一版

    @Test func 没有标记时十秒内的改动也看得出来() async throws {
        let clock = Box(Date(timeIntervalSince1970: 1_800_000_000))
        let server = FakeDAV(.init(tag: nil, guardsPut: false, guardsDelete: false, guardsMove: false, tellsTag: false)) { clock.value }
        let rig = Rig(server)
        server.put("买 2 盒", "一.md")
        try await rig.sync()
        // 大小一样，时间只记到秒，看上去和刚才那一版一模一样。
        server.put("买 3 盒", "一.md")
        try await rig.sync()
        #expect(rig.disk.text("一.md") == "买 3 盒")
    }

    @Test func 写的时候都带着条件() async throws {
        for server in [FakeDAV(.init(canMove: false)), FakeS3()] as [any FakeServer] {
            let rig = Rig(server)
            try rig.put(["一.md": "1"])
            try await rig.sync()
            try rig.put(["一.md": "2"])
            try await rig.sync()
            let puts = (server as? FakeDAV)?.requests ?? (server as! FakeS3).requests
            let last = puts.filter { $0.method == "PUT" && !$0.url.path(percentEncoded: false).contains(".markio") }
            #expect(last.count == 2)
            #expect(last.first?.header("If-None-Match") == "*" && last.last?.header("If-Match") != nil)
        }
    }

    @Test func 列完以后被别人抢先改了不盖掉() async throws {
        for server in [FakeDAV(), FakeDAV(.init(guardsPut: false, guardsDelete: false, guardsMove: false)), FakeDAV(.init(canMove: false))] {
            let rig = Rig(server)
            try rig.put(["一.md": "甲\n\n乙\n\n丙\n"])
            try await rig.sync()
            rig.clock.change { $0 += Engine.crossing }
            try await rig.sync()
            try rig.put(["一.md": "甲\n\n乙\n\n丙，我写的\n"])
            // 我这边要写了，别人刚好写完。
            let isDone = Box(false)
            server.fail { request in
                if request.method == "PUT", !isDone.change({ let old = $0; $0 = true; return old }) { server.put("甲，别人写的\n\n乙\n\n丙\n", "一.md") }
                return nil
            }
            try await rig.sync()
            #expect(server.all["一.md"] == "甲，别人写的\n\n乙\n\n丙，我写的\n")
            #expect(rig.disk.text("一.md") == server.all["一.md"])
        }
    }

    @Test func 见了条件就拒绝的不当成会() async throws {
        let traits = try await FakeDAV(.init(hatesConditions: true)).remote().probe(writing: true)
        #expect(!traits.guardsWrites && !traits.guardsRemoval && !traits.guardsMove)
        let rig = Rig.dav(.init(hatesConditions: true))
        try rig.put(["一.md": "1"])
        try await rig.sync()
        try rig.put(["一.md": "2"])
        try await rig.sync()
        #expect(rig.server.all == ["一.md": "2"])
    }

    /// 试的时候偶尔回一个 500 或者一张登录页，不能就此认定它不会，更不能认定它会。
    @Test(arguments: [0, 1, 2, 3], [Fault.status(500), .status(503), .login, .lost, .replyLost, .cut])
    func 试本领时碰上临时的毛病不会记错(_ kind: Int, _ fault: Fault) async throws {
        let poor = FakeDAV(.init(guardsPut: false, guardsDelete: false, guardsMove: false))
        let server: any FakeServer = [FakeDAV(), poor, FakeS3(), FakeS3(.init(guardsPut: false, guardsDelete: false))][kind]
        let truth = try await server.remote(over: server).probe(writing: true), whole = server.requests.count
        for at in 0..<whole {
            let count = Box(0)
            server.fail { _ in count.change { $0 += 1; return $0 - 1 } == at ? fault : nil }
            guard var traits = try? await server.remote(over: server).probe(writing: true) else { continue }
            // 桶名放在哪里两种都行得通，不算错。
            traits.isHostStyle = truth.isHostStyle
            #expect(traits == truth, "第 \(at) 个请求")
        }
    }

    @Test(arguments: [0, 1]) func 取文件时来了登录页不当成正文(_ kind: Int) async throws {
        let rig = Rig(kind == 0 ? FakeDAV() : FakeS3() as any FakeServer)
        try rig.put(["一.md": "原来的\n"])
        try await rig.sync()
        (rig.server as? FakeDAV)?.put("别处写的\n", "一.md")
        (rig.server as? FakeS3)?.put("别处写的\n", "一.md")
        rig.server.fail { $0.method == "GET" && !type(of: rig.server).isList($0) ? .login : nil }
        #expect(try await rig.sync().troubles["一.md"] != nil)
        #expect(rig.disk.text("一.md") == "原来的\n")
        rig.server.fail(nil)
        try await rig.sync()
        #expect(rig.disk.text("一.md") == "别处写的\n" && rig.server.all == rig.disk.all())
    }

    // MARK: 一个坏的不耽误别的

    @Test func 一个传不上去别的照传() async throws {
        let server = FakeDAV(), rig = Rig(server)
        server.fail { request in ["PUT", "MOVE"].contains(request.method) && "\(request.header("Destination") ?? "")\(request.url)".contains(encoded("3.md")) ? .status(413) : nil }
        try rig.put(Self.six)
        let report = try await rig.sync()
        #expect(Set(report.troubles.keys) == ["3.md"] && report.stopped == nil)
        #expect(server.all.count == 5)
    }

    @Test func 断在半路下次接着来() async throws {
        let server = FakeDAV(), rig = Rig(server)
        try rig.put(Dictionary(uniqueKeysWithValues: (0..<20).map { ("\($0).md", "第 \($0) 篇") }))
        let left = Box(60)
        struct Kill: Transport {
            let server: FakeDAV, left: Box<Int>
            func send(_ request: HTTPRequest) async throws -> HTTPReply {
                if left.change({ $0 -= 1; return $0 < 0 }) { throw CancellationError() }
                return try await server.send(request)
            }
        }
        _ = try? await rig.sync(over: Kill(server: server, left: left))
        let half = server.all.count
        #expect(half > 0 && half < 20)
        let before = server.requests.count
        try await rig.sync()
        #expect(server.all.count == 20)
        // 已经传好的不再传。
        #expect(server.requests.dropFirst(before).count { $0.method == "PUT" } == 20 - half)
    }

    @Test func 两边本来就一样的直接登记() async throws {
        let server = FakeDAV(), rig = Rig(server)
        for (path, text) in Self.six { server.put(text, path) }
        try rig.put(Self.six)
        let report = try await rig.sync()
        #expect(report.pulled.isEmpty && report.clashes.isEmpty && report.troubles.isEmpty)
        #expect(!server.requests.contains { $0.method == "PUT" && !$0.url.path(percentEncoded: false).contains(".markio-tmp") })
        #expect(server.all == Self.six && rig.disk.all() == Self.six)
    }

    // MARK: 名字

    @Test(arguments: [0, 1]) func 各种名字和空文件都来回得了(_ kind: Int) async throws {
        let names = ["a & b.md", "c#d.md", "100%.md", "100%25.md", "空 格/中 文.md", "e+f?.md", "Caf\u{e9}.md", "ｱ;=@:,'()[]~.md", "空的.md"]
        let files = Dictionary(uniqueKeysWithValues: names.map { ($0, $0 == "空的.md" ? "" : "这是\($0)") })
        let server: any FakeServer = kind == 0 ? FakeDAV() : FakeS3()
        let (first, second) = (Rig(server), Rig(server))
        try first.put(files)
        try await first.sync()
        #expect(server.all == files)
        let report = try await second.sync()
        #expect(report.troubles.isEmpty)
        #expect(second.disk.all() == files)
        // 改和删也认得同一个名字。
        for name in names { try second.put([name: "改过"]) }
        try await second.sync()
        try await first.sync()
        #expect(first.disk.all().values.allSatisfy { $0 == "改过" } && first.disk.all().count == names.count)
    }

    @Test func 拆开写的重音字母和合着写的是同一篇() async throws {
        let server = FakeDAV(), rig = Rig(server)
        server.put("对面的\n", "Cafe\u{301}.md")
        try rig.put(["Caf\u{e9}.md": "对面的\n"])
        try await rig.sync()
        #expect(rig.disk.all().count == 1 && server.all.count == 1)
        try rig.put(["Caf\u{e9}.md": "对面的\n\n改过\n"])
        try await rig.sync()
        #expect(server.all.count == 1 && server.all.values.first == "对面的\n\n改过\n")
    }

    // MARK: 合不上

    @Test func 合不上两份都留而且原来位置放对面的() async throws {
        let server = FakeDAV(), (first, second) = (Rig(server), Rig(server))
        try first.put(["图.bin": "一\0"])
        try await first.sync()
        try await second.sync()
        try first.put(["图.bin": "二\0"])
        try second.put(["图.bin": "三\0"])
        try await first.sync()
        let report = try await second.sync()
        #expect(report.clashes.count == 1)
        #expect(Library.clashOriginal(of: report.clashes[0]) == "图.bin")
        #expect(second.disk.text("图.bin") == "二\0" && second.disk.text(report.clashes[0]) == "三\0")
        try await first.sync()
        #expect(first.disk.all() == second.disk.all() && first.disk.all().count == 2)
        #expect(second.kept.value.contains("三\0"), "换下来之前留过底")
    }
}
