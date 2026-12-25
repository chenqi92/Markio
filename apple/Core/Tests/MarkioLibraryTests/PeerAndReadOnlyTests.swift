import Foundation
@testable import MarkioLibrary
import Testing

/// `sync/cases/pair.json` 与 `sync/cases/readonly.json` 的跨端执行器。
enum PairAndReadOnlyCases {
    static func pair(_ file: Part) throws {
        try file.known("about sas links qr")
        for one in try file.each("sas", "name spkiA spkiB na nb commit code") {
            let name = try one.text("name")
            let spkiA = try #require(PeerSAS.fromHex(one.text("spkiA")))
            let spkiB = try #require(PeerSAS.fromHex(one.text("spkiB")))
            let na = try #require(PeerSAS.fromHex(one.text("na")))
            let nb = try #require(PeerSAS.fromHex(one.text("nb")))
            #expect(try PeerSAS.commit(clientSpki: spkiB, serverSpki: spkiA, clientNonce: nb) == one.text("commit"), "\(name)")
            #expect(try PeerSAS.code(serverSpki: spkiA, clientSpki: spkiB, serverNonce: na, clientNonce: nb) == one.text("code"), "\(name)")
            // 中间人换掉任意一端公钥，六位码就会变。
            var tampered = spkiA
            tampered[tampered.count - 1] ^= 0x01
            #expect(try PeerSAS.code(serverSpki: tampered, clientSpki: spkiB, serverNonce: na, clientNonce: nb) != one.text("code"), "\(name)")
        }

        for one in try file.each("links", "name url kind host spki ticket address user invalid") {
            let name = try one.text("name")
            let url = try one.text("url")
            let parsed = ConnectLink.parse(url)
            if one.has("invalid"), try one.flag("invalid") {
                #expect(parsed == nil, "\(name)")
                continue
            }
            let link = try #require(parsed, "\(name)")
            switch try one.text("kind") {
            case "peer":
                #expect(try link == .peer(host: one.text("host"), spki: one.text("spki"), ticket: one.text("ticket")), "\(name)")
                #expect(ConnectLink.parse(link.urlString) == link, "\(name)")
            case "webdav":
                #expect(try link == .webdav(address: one.text("address"), user: one.text("user")), "\(name)")
                #expect(ConnectLink.parse(link.urlString) == link, "\(name)")
            default:
                Issue.record("未知 kind: \(name)")
            }
        }

        for one in try file.each("qr", "text version size sha256 first last") {
            let text = try one.text("text")
            let qr = try QrCode.encode(text)
            #expect(try qr.version == one.number("version"))
            #expect(try qr.size == one.number("size"))
            let lines = qr.lines
            #expect(try lines.first == one.text("first"))
            #expect(try lines.last == one.text("last"))
            let digest = Digest.hex(Data(lines.joined(separator: "\n").utf8))
            #expect(try digest == one.text("sha256"))
        }
    }

    static func readonly(_ file: Part) throws {
        try file.known("about implicit baidu alipan")
        for one in try file.each("implicit", "name url redirect state at out error") {
            let name = try one.text("name")
            let url = try one.text("url")
            let redirect = try one.text("redirect")
            let state = try one.text("state")
            let at = try one.number("at")
            if let wantErr = one.maybe("error") {
                switch wantErr {
                case "stranger":
                    #expect(try Tokens.implicit(url, back: redirect, state: state, at: at, "baidu", "APP") == nil, "\(name)")
                case "cancelled":
                    do {
                        _ = try Tokens.implicit(url, back: redirect, state: state, at: at, "baidu", "APP")
                        Issue.record("应当报取消：\(name)")
                    } catch {
                        #expect(error.code == .cancelled, "\(name)")
                    }
                default:
                    Issue.record("未知错误类型：\(wantErr)")
                }
            } else {
                let out = try one.part("out")
                try out.known("access until")
                let grant = try #require(try Tokens.implicit(url, back: redirect, state: state, at: at, "baidu", "APP"), "\(name)")
                #expect(try grant.inside.access == out.text("access"), "\(name)")
                #expect(try grant.inside.until == out.number("until"), "\(name)")
                #expect(grant.inside.refresh == nil, "\(name)")
            }
        }

        for one in try file.each("baidu", "name path exchanges files read error") {
            try runBlocking { try await verifyBaidu(one) }
        }
        for one in try file.each("alipan", "name drive folderId exchanges files read error") {
            try runBlocking { try await verifyAlipan(one) }
        }
    }

    private static func runBlocking(_ work: @escaping @Sendable () async throws -> Void) throws {
        let sem = DispatchSemaphore(value: 0)
        nonisolated(unsafe) var caught: (any Error)?
        Task {
            do { try await work() } catch { caught = error }
            sem.signal()
        }
        sem.wait()
        if let caught { throw caught }
    }

    private final class ScriptTransport: Transport, @unchecked Sendable {
        private let lock = NSLock()
        private var steps: [Part]
        private(set) var index = 0

        init(_ steps: [Part]) { self.steps = steps }

        var isExhausted: Bool { lock.withLock { index == steps.count } }

        func send(_ request: HTTPRequest) async throws -> HTTPReply {
            let step: Part = try lock.withLock {
                guard index < steps.count else {
                    throw Part.Odd(description: "多发了请求：\(request.method) \(request.url.absoluteString)")
                }
                defer { index += 1 }
                return steps[index]
            }
            #expect(try request.method == step.text("method"))
            #expect(try request.url.absoluteString == step.text("url"))
            if let ua = step.maybe("userAgent") {
                #expect(request.headers["User-Agent"] == ua || request.headers["user-agent"] == ua)
            }
            if let auth = step.maybe("auth") {
                let got = request.headers["Authorization"] ?? request.headers["authorization"]
                #expect(got == auth)
            }
            if step.has("noAuth"), try step.flag("noAuth") {
                let hasHeader = request.headers.keys.contains { $0.lowercased() == "authorization" }
                #expect(!hasHeader)
                #expect(request.url.absoluteString.contains("access_token=") == false)
            }
            var headers = [String: String]()
            if step.has("headers") {
                for (k, v) in try step.part("headers").table() { headers[k.lowercased()] = v }
            }
            let status = try step.number("status")
            let body = try Data(step.text("body").utf8)
            return HTTPReply(status: status, headers: headers, body: body)
        }
    }

    private static func verifyBaidu(_ one: Part) async throws {
        let name = try one.text("name")
        let steps = try one.each("exchanges", "method url status headers body userAgent auth noAuth")
        let script = ScriptTransport(steps)
        let grant = Grant(.init(service: "baidu", app: "APP", access: "T1"))
        let key = Key(grant.secret, SignIn(transport: script))
        let remote = BaiduRemote(Place.Baidu(path: try one.text("path"), account: "1001"), key, script)

        if let wantErr = one.maybe("error") {
            do {
                _ = try await remote.list()
                Issue.record("应当报错：\(name)")
            } catch let trouble as Trouble {
                #expect(trouble.code.rawValue.lowercased() == wantErr.lowercased(), "\(name): got \(trouble.code)")
            }
            #expect(script.isExhausted, "\(name)")
            return
        }

        let listing = try await remote.list()
        #expect(listing.isWhole, "\(name)")
        let expectedFiles = try one.each("files", "path size tag")
        #expect(listing.files.count == expectedFiles.count, "\(name)")
        for (got, want) in zip(listing.files, expectedFiles) {
            #expect(try got.path == want.text("path"), "\(name)")
            #expect(try got.version.size == want.number("size"), "\(name)")
            #expect(try got.version.tag == want.text("tag"), "\(name)")
        }
        #expect(script.isExhausted, "\(name)")

        if one.has("read") {
            let readPart = try one.part("read")
            try readPart.known("path tag exchanges text")
            let readSteps = try readPart.each("exchanges", "method url status headers body userAgent auth noAuth")
            let readScript = ScriptTransport(readSteps)
            let readRemote = BaiduRemote(Place.Baidu(path: try one.text("path"), account: "1001"), Key(grant.secret, SignIn(transport: readScript)), readScript)
            let (data, _) = try await readRemote.read(
                try readPart.text("path"),
                listed: RemoteVersion(tag: try readPart.text("tag"), isSettled: true)
            )
            #expect(try String(decoding: data, as: UTF8.self) == readPart.text("text"), "\(name)")
            #expect(readScript.isExhausted, "\(name)")
        }

        // 写、删、改名一律拒绝，返回 .readOnly。
        do {
            _ = try await remote.write(Data("x".utf8), to: "a.md", over: nil, RemoteTraits())
            Issue.record("百度网盘不应允许写入")
        } catch let Refused.no(trouble) {
            #expect(trouble.code == .readOnly)
        }
    }

    private static func verifyAlipan(_ one: Part) async throws {
        let name = try one.text("name")
        let steps = try one.each("exchanges", "method url status headers body userAgent auth noAuth")
        let script = ScriptTransport(steps)
        let grant = Grant(.init(service: "alipan", app: "APP", access: "T1"))
        let key = Key(grant.secret, SignIn(transport: script))
        let origin = Place.Alipan(id: try one.text("folderId"), path: "/读书", drive: try one.text("drive"))
        let remote = AlipanRemote(origin, key, script)

        if let wantErr = one.maybe("error") {
            do {
                _ = try await remote.list()
                Issue.record("应当报错：\(name)")
            } catch let trouble as Trouble {
                #expect(trouble.code.rawValue.lowercased() == wantErr.lowercased(), "\(name): got \(trouble.code)")
            }
            #expect(script.isExhausted, "\(name)")
            return
        }

        let listing = try await remote.list()
        #expect(listing.isWhole, "\(name)")
        let expectedFiles = try one.each("files", "path size tag")
        #expect(listing.files.count == expectedFiles.count, "\(name)")
        for (got, want) in zip(listing.files, expectedFiles) {
            #expect(try got.path == want.text("path"), "\(name)")
            #expect(try got.version.size == want.number("size"), "\(name)")
            #expect(try got.version.tag == want.text("tag"), "\(name)")
        }
        #expect(script.isExhausted, "\(name)")

        if one.has("read") {
            let readPart = try one.part("read")
            try readPart.known("path tag exchanges text")
            let readSteps = try readPart.each("exchanges", "method url status headers body userAgent auth noAuth")
            let readScript = ScriptTransport(readSteps)
            let readRemote = AlipanRemote(origin, Key(grant.secret, SignIn(transport: readScript)), readScript)
            let (data, _) = try await readRemote.read(
                try readPart.text("path"),
                listed: RemoteVersion(tag: try readPart.text("tag"), isSettled: true)
            )
            #expect(try String(decoding: data, as: UTF8.self) == readPart.text("text"), "\(name)")
            #expect(readScript.isExhausted, "\(name)")
        }

        do {
            _ = try await remote.write(Data("x".utf8), to: "a.md", over: nil, RemoteTraits())
            Issue.record("阿里云盘不应允许写入")
        } catch let Refused.no(trouble) {
            #expect(trouble.code == .readOnly)
        }
    }
}

#if canImport(Network) && canImport(Security)
@Suite struct PeerAndReadOnlyTests {
    private final class MemorySecrets: SecretStore, @unchecked Sendable {
        private let lock = NSLock()
        private var store = [String: String]()
        func secret(for name: String) throws -> String? { lock.withLock { store[name] } }
        func set(_ secret: String?, for name: String) throws { lock.withLock { store[name] = secret } }
    }

    private func makeTempDir(_ prefix: String) throws -> URL {
        let dir = FileManager.default.temporaryDirectory.appending(path: "\(prefix)-\(UUID().uuidString)")
        try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        return dir
    }

    @Test func 两台设备双向TLS六位码配对后双向同步并支持移除授权() async throws {
        let homeA = try makeTempDir("peer-host-a")
        let homeB = try makeTempDir("peer-client-b")
        defer {
            try? FileManager.default.removeItem(at: homeA)
            try? FileManager.default.removeItem(at: homeB)
        }

        let libA = try Library(home: homeA, device: "陈的Mac", secrets: MemorySecrets())
        let libB = try Library(home: homeB, device: "陈的iPhone", secrets: MemorySecrets())

        let placeA = try await libA.addOwn(name: "工作笔记")
        _ = try await libA.create(in: placeA.id, folder: "", name: "提纲", text: "# 提纲\n\n第一版\n")

        let hostSnap0 = try await libA.openPeerPairing(for: placeA.id, advertiseBonjour: false)
        #expect(hostSnap0.isRunning && hostSnap0.port > 0 && hostSnap0.isAcceptingPairing)
        let hostAddr = "127.0.0.1:\(hostSnap0.port)"

        var ticket = ""
        if let qr = hostSnap0.qrLink, case let .peer(_, spki, qrTicket) = ConnectLink.parse(qr) {
            #expect(spki == hostSnap0.spki)
            ticket = qrTicket
        }

        let pairing = try await libB.beginPeerPairing(host: hostAddr, expectedSpki: hostSnap0.spki, ticket: ticket)
        let hostSnap1 = await libA.peerHostStatus(for: placeA.id)
        #expect(pairing.code.count == 6)
        #expect(hostSnap1.pendingCode == pairing.code)
        #expect(hostSnap1.pendingPeerName == "陈的iPhone")

        // 正本端与手机端都点“两边数字一样”
        let sessID = try #require(hostSnap1.pendingSession)
        _ = try await libA.approvePeerPairing(for: placeA.id, session: sessID, matched: true)
        let peerOrigin = try #require(try await libB.confirmPeerPairing(pairing, matched: true))

        let placeB = try await libB.addRemote(name: "Mac工作笔记", origin: .peer(peerOrigin), secret: "")
        try await libB.refresh(placeB.id)

        let docsOnB = try await libB.docs().filter { $0.place == placeB.id }
        #expect(docsOnB.count == 1)
        let docOnB = try #require(docsOnB.first)
        let openedB = try await libB.open(docOnB.id)
        #expect(openedB.text.contains("第一版"))

        // 手机端改写并新增一篇，同步回正本端
        _ = try await libB.save(docOnB.id, text: "# 提纲\n\n第一版\n手机补充\n", from: openedB.version)
        _ = try await libB.create(in: placeB.id, folder: "子目录", name: "灵感", text: "# 灵感\n\n随时记\n")
        try await libB.refresh(placeB.id)
        try await libA.refresh(placeA.id)

        let docsOnA = try await libA.docs().filter { $0.place == placeA.id }
        #expect(docsOnA.count == 2)
        let outlineA = try #require(docsOnA.first { $0.path == "提纲.md" })
        #expect(try await libA.open(outlineA.id).text.contains("手机补充"))
        #expect(docsOnA.contains { $0.path == "子目录/灵感.md" })

        // 移除手机配对后，手机立即无权访问正本 WebDAV
        let hostSnap2 = await libA.peerHostStatus(for: placeA.id)
        let pairedSpki = try #require(hostSnap2.peers.first?.spki)
        _ = await libA.removePairedPeer(pairedSpki, for: placeA.id)
        do {
            try await libB.refresh(placeB.id)
            Issue.record("移除配对后不应继续允许同步")
        } catch let trouble as Trouble {
            #expect(trouble.code == .noPermission, "got \(trouble.code): \(trouble.message)")
        }

        await libB.stop()
        await libA.stop()
    }

    @Test func 未打开配对页拒绝配对且连续三次不一致停一分钟() async throws {
        let homeA = try makeTempDir("peer-lock-a")
        let homeB = try makeTempDir("peer-lock-b")
        defer {
            try? FileManager.default.removeItem(at: homeA)
            try? FileManager.default.removeItem(at: homeB)
        }

        let libA = try Library(home: homeA, device: "MacA", secrets: MemorySecrets())
        let libB = try Library(home: homeB, device: "PhoneB", secrets: MemorySecrets())
        let placeA = try await libA.addOwn(name: "笔记")

        // 只启动服务但没打开配对页时，拒绝配对
        let running = try await libA.startPeerHost(for: placeA.id, advertiseBonjour: false)
        let hostAddr = "127.0.0.1:\(running.port)"
        do {
            _ = try await libB.beginPeerPairing(host: hostAddr)
            Issue.record("未开配对页不应允许发起配对")
        } catch let trouble as Trouble {
            #expect(trouble.code == .noPermission, "got \(trouble.code): \(trouble.message)")
        }

        // 打开配对页，连续三次点“不一样”，第 4 次触发 1 分钟冷却
        _ = try await libA.openPeerPairing(for: placeA.id, advertiseBonjour: false)
        for _ in 0..<3 {
            let p = try await libB.beginPeerPairing(host: hostAddr)
            _ = try await libB.confirmPeerPairing(p, matched: false)
        }
        do {
            _ = try await libB.beginPeerPairing(host: hostAddr)
            Issue.record("连续三次失败后应进入冷却")
        } catch let trouble as Trouble {
            #expect(trouble.code == .busy)
        }

        await libB.stop()
        await libA.stop()
    }

    @Test func 百度与阿里云盘加入后强制只读且不可改成双向() async throws {
        let homeDir = try makeTempDir("ro-drives")
        defer { try? FileManager.default.removeItem(at: homeDir) }

        final class MockBaiduTransport: Transport, @unchecked Sendable {
            func send(_ req: HTTPRequest) async throws -> HTTPReply {
                let url = req.url.absoluteString
                if url.contains("method=uinfo") {
                    return HTTPReply(status: 200, headers: [:], body: Data("{\"errno\":0,\"uk\":8899}".utf8))
                }
                if url.contains("method=listall") {
                    return HTTPReply(status: 200, headers: [:], body: Data("{\"errno\":0,\"has_more\":0,\"list\":[]}".utf8))
                }
                return HTTPReply(status: 404, headers: [:])
            }
        }

        let lib = try Library(home: homeDir, device: "Mac", secrets: MemorySecrets(), transport: MockBaiduTransport())
        let grant = Grant(.init(service: "baidu", app: "APP", access: "TOK"))
        let place = try await lib.addRemote(name: "百度资料", origin: .baidu(.init()), secret: grant.secret)
        #expect(place.isReadOnly)
        #expect(place.habits.direction == .receive)

        do {
            try await lib.setReadOnly(false, place: place.id)
            Issue.record("百度网盘不应允许解除只读")
        } catch let trouble as Trouble {
            #expect(trouble.code == .readOnly)
        }

        do {
            try await lib.setHabits(Habits(direction: .both), for: place.id)
            Issue.record("百度网盘不应允许改成双向同步")
        } catch let trouble as Trouble {
            #expect(trouble.code == .readOnly)
        }
        await lib.stop()
    }
}
#endif
