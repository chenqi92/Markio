import Foundation
import Testing
@testable import MarkioLibrary

/// 真的经过系统的网络那一层，走本机端口。
@Suite(.serialized, .timeLimit(.minutes(1))) struct NetworkTests {
    private let web = Web(timeout: 1)

    private func home(_ door: Doorway) -> URL { URL(string: "http://127.0.0.1:\(door.port)/dav/笔记".addingPercentEncoding(withAllowedCharacters: .urlFragmentAllowed)!)! }

    static let files = ["a & b.md": "1", "c#d.md": "2", "100%25.md": "3", "空 格/中 文.md": "4", "e+f?.md": "5", "Caf\u{e9};=@,'()[]~.md": "6", "空的.md": "", "长的.md": String(repeating: "长长的一段。\n", count: 20_000)]

    @Test(arguments: ["webdav", "s3"]) func 从头到尾走一遍(_ kind: String) async throws {
        let (dav, s3) = (FakeDAV(), FakeS3(.init(page: 3), prefix: "笔记/甲+乙 &"))
        let door = try Doorway(kind == "s3" ? s3 : dav)
        defer { door.stop() }
        let origin: Place.Origin = kind == "s3"
            ? .s3(endpoint: URL(string: "http://127.0.0.1:\(door.port)")!, region: "cn-north-1", bucket: FakeS3.bucket, prefix: s3.prefix, keyID: "AKIDEXAMPLE")
            : .webdav(address: home(door), user: "小陈")
        func there() -> [String: String] { kind == "s3" ? s3.all : dav.all }

        let bases = (Scratch(), Scratch())
        let first = try Library(home: bases.0.url, device: "书房", secrets: Secrets())
        let second = try Library(home: bases.1.url, device: "手机", secrets: Secrets())
        let one = try await first.addRemote(name: "家里", origin: origin, secret: kind == "s3" ? "钥匙" : "密码").id
        for (path, text) in Self.files { try await first.write(Data(text.utf8), to: path, in: one) }
        try await first.refresh(one)
        #expect(await first.status(of: one).trouble == nil)
        #expect(there() == Self.files)

        let two = try await second.addRemote(name: "家里", origin: origin, secret: kind == "s3" ? "钥匙" : "密码").id
        try await second.refresh(two)
        #expect(try await second.docs().count == Self.files.count)
        for (path, text) in Self.files { #expect(try await second.read(path, in: two) == Data(text.utf8), "\(path)") }

        // 改一篇、改一个名、删一篇，另一台都跟上。
        let cards = try await second.docs()
        let edited = try #require(cards.first { $0.path == "a & b.md" }), moved = try #require(cards.first { $0.path == "c#d.md" }), gone = try #require(cards.first { $0.path == "空 格/中 文.md" })
        _ = try await second.save(edited.id, text: "改过", from: second.open(edited.id).version)
        _ = try await second.move(moved.id, to: "空 格/换了 名#字.md")
        try await second.trash(gone.id)
        try await second.refresh(two)
        try await first.refresh(one)
        #expect(there().count == Self.files.count - 1 && there()["a & b.md"] == "改过" && there()["空 格/换了 名#字.md"] == "2")
        #expect(Set(try await first.docs().map(\.path)) == Set(there().keys))
    }

    @Test func 说好的长度没收全就是没收到() async throws {
        let dav = FakeDAV()
        dav.put(String(repeating: "一句话。\n", count: 9_000), "一.md")
        let door = try Doorway(dav)
        defer { door.stop() }
        let remote = WebDAV(address: home(door), user: "小陈", password: "密码", transport: web)
        #expect(try await remote.read("一.md", listed: nil).0.count == 117_000)
        door.trick.change { $0 = { $0.method == "GET" ? .hangUp : .none } }
        await #expect(throws: (any Error).self) { try await remote.read("一.md", listed: nil) }
        web.close()
    }

    /// 以前这样会被当成取消，整趟同步悄悄停下，谁也不说。
    @Test func 太大的只放弃那一个还要说一声() async throws {
        let dav = FakeDAV()
        dav.put(String(repeating: "长", count: 40_000), "大.md")
        dav.put("小", "小.md")
        let door = try Doorway(dav)
        defer { door.stop() }
        let base = Scratch(), web = Web(timeout: 5, most: 50_000)
        let library = try Library(home: base.url, device: "书房", secrets: Secrets(), transport: web)
        let place = try await library.addRemote(name: "家里", origin: .webdav(address: home(door), user: "小陈"), secret: "密码").id
        try? await library.refresh(place)
        #expect(try await library.read("小.md", in: place) == Data("小".utf8))
        #expect(await library.status(of: place).trouble?.message.contains("太大") == true)
        #expect(dav.all["大.md"]?.count == 40_000)
    }

    @Test func 密码不许写在地址里() async throws {
        let base = Scratch()
        let library = try Library(home: base.url, device: "书房", secrets: Secrets())
        let address = URL(string: "http://me:secret@127.0.0.1:9/dav")!
        await #expect(throws: Trouble.self) { try await library.addRemote(name: "家里", origin: .webdav(address: address, user: "me"), secret: "x") }
        let kept = FileManager.default.enumerator(at: base.url, includingPropertiesForKeys: nil)!.compactMap { try? Data(contentsOf: $0 as! URL) }
        #expect(kept.allSatisfy { $0.range(of: Data("secret".utf8)) == nil })
    }

    @Test func 跳到别处不带账号写的不跟过去() async throws {
        let (dav, elsewhere) = (FakeDAV(), FakeDAV())
        dav.put("原来的", "一.md")
        let (door, other) = (try Doorway(dav), try Doorway(elsewhere))
        defer {
            door.stop()
            other.stop()
        }
        let goal = "http://127.0.0.1:\(other.port)/dav/%E7%AC%94%E8%AE%B0/%E4%B8%80.md"
        door.trick.change { $0 = { ["GET", "PUT"].contains($0.method) ? .redirect(goal) : .none } }
        let remote = WebDAV(address: home(door), user: "小陈", password: "密码", transport: web)
        // 端口不同就是别的服务器。取可以跟过去，但是不带账号，那边当然不给。
        await #expect(throws: (any Error).self) { try await remote.read("一.md", listed: nil) }
        #expect(!other.seen.value.isEmpty && other.seen.value.allSatisfy { $0.header("Authorization") == nil })
        await #expect(throws: (any Error).self) { try await remote.write(Data("新的".utf8), to: "二.md", over: nil, RemoteTraits()) }
        #expect(!other.seen.value.contains { $0.method == "PUT" }, "写的内容没有送到别处")
        web.close()
    }

    @Test func 连不上和不回话都说得清楚() async throws {
        let door = try Doorway(FakeDAV())
        let remote = WebDAV(address: home(door), user: "小陈", password: "密码", transport: web)
        door.trick.change { $0 = { _ in .silent } }
        await #expect(throws: Trouble(.slow, "等了很久，服务器没有回应")) { try await remote.list() }
        door.trick.change { $0 = { _ in .none } }
        #expect(try await remote.list().files.isEmpty)
        // 正等着的时候取消，马上就停。
        door.trick.change { $0 = { _ in .silent } }
        let waiting = Task { try await remote.list() }
        try await Task.sleep(for: .milliseconds(100))
        waiting.cancel()
        await #expect(throws: CancellationError.self) { try await waiting.value }
        door.stop()
        await #expect(throws: Trouble.self) { try await remote.list() }
        web.close()
    }

    @Test func 什么时候取消都不会一直等() async throws {
        let door = try Doorway(FakeDAV())
        let remote = WebDAV(address: home(door), user: "小陈", password: "密码", transport: web)
        await withTaskGroup(of: Void.self) { group in
            for at in 0..<200 {
                group.addTask {
                    let asking = Task { try await remote.look("一.md") }
                    if at % 2 == 0 { await Task.yield() }
                    asking.cancel()
                    _ = await asking.result
                }
            }
        }
        #expect(try await remote.look("一.md") == nil)
        door.stop()
        web.close()
    }

    @Test func 签名和官方的例子一样() throws {
        // 官方文档里的三个例子。
        let s3 = S3(
            endpoint: URL(string: "https://s3.amazonaws.com")!, region: "us-east-1", bucket: "examplebucket", prefix: "", keyID: "AKIAIOSFODNN7EXAMPLE",
            secret: "wJalrXUtnFEMI/K7MDENG/bPxRfiCYEXAMPLEKEY", transport: Nowhere())
        let date = Date(timeIntervalSince1970: 1_369_353_600)
        func signature(_ method: String, _ key: String, _ query: [(String, String)], _ headers: [String: String], _ body: Data?) throws -> String {
            let request = try s3.signed(method, key, query, headers, body, true, date)
            #expect(request.url.host() == "examplebucket.s3.amazonaws.com")
            return String(request.header("Authorization")?.split(separator: "=").last ?? "")
        }
        #expect(try signature("GET", "test.txt", [], ["Range": "bytes=0-9"], nil) == "f0e8bdb87c964420e857bd35b5d6ed310bd44f0170aba48dd91039c6036bdb41")
        #expect(try signature("PUT", "test$file.text", [], ["date": "Fri, 24 May 2013 00:00:00 GMT", "x-amz-storage-class": "REDUCED_REDUNDANCY"], Data("Welcome to Amazon S3.".utf8))
            == "98ad721746da40c64f1a55b78f14c238d841ea1380cd77a1b5971af0ece108bd")
        #expect(try signature("GET", "", [("max-keys", "2"), ("prefix", "J")], [:], nil) == "34b48302e7b5fa45bde8084f4b7868a86f0a534bc59db6670ed5711ef69dc6f7")
    }

    @Test func 只认主机名写法的S3重开以后还记得() async throws {
        let (home, server, secrets) = (Scratch(), FakeS3(.init(isHostOnly: true)), Secrets())
        let origin = Place.Origin.s3(endpoint: FakeS3.endpoint, region: "cn-north-1", bucket: FakeS3.bucket, prefix: server.prefix, keyID: "AKIDEXAMPLE")
        let first = try Library(home: home.url, device: "书房", secrets: secrets, transport: server)
        let place = try await first.addRemote(name: "桶", origin: origin, secret: "钥匙").id
        _ = try await first.create(in: place, folder: "", name: "一", text: "1")
        try await first.refresh(place)
        #expect(server.all == ["一.md": "1"])
        let second = try Library(home: home.url, device: "书房", secrets: secrets, transport: server)
        _ = try await second.create(in: place, folder: "", name: "二", text: "2")
        try await second.refresh(place)
        #expect(server.all == ["一.md": "1", "二.md": "2"])
        await #expect(throws: Trouble(.badCredentials, "访问密钥不对")) { try await second.addRemote(name: "又一个", origin: .s3(endpoint: FakeS3.endpoint, region: "cn-north-1", bucket: FakeS3.bucket, prefix: "别处", keyID: "AKIDEXAMPLE"), secret: "错的") }
    }

    @Test func 桶不对说得清楚() async throws {
        await #expect(throws: Trouble(.notFound, "没有叫“别的桶”的桶")) { try await FakeS3().remote(bucket: "别的桶").list() }
    }

    /// 打招呼、看分支、报错的网页，都只该有几句话：一直给个没完的，不能攒上几百兆才说不对。
    @Test(arguments: [200, 500], [true, false]) func 几句话的回应不收几十兆(_ status: Int, _ isSized: Bool) async throws {
        let door = try Doorway(GitDoorTests.Plain { _ in HTTPReply(status: status, headers: [:], body: Data(count: 40 << 20)) })
        defer { door.stop() }
        if !isSized { door.trick.change { $0 = { _ in .unsized } } }
        let web = Web(timeout: 20), key = Key("x", SignIn(transport: web)), remote = GitRemote(.init("http://127.0.0.1:\(door.port)/a"), key, web)
        let why = await trouble { _ = try await remote.probe(writing: false) }
        #expect(why?.code == .tooLarge, "\(String(describing: why))")
        // 登录的服务器也一样。
        let sign = await trouble { _ = try await SignIn(transport: Elsewhere(web: web, port: door.port)).code(try #require(Services.find("github")), "编号") }
        #expect(sign?.code == .tooLarge, "\(String(describing: sign))")
        web.close()
    }

    /// 不管要去哪里，都送到这扇门。
    private struct Elsewhere: Transport {
        let web: Web, port: Int
        func send(_ request: HTTPRequest) async throws -> HTTPReply {
            var own = request
            own.url = URL(string: "http://127.0.0.1:\(port)/")!
            return try await web.send(own)
        }
    }
}
