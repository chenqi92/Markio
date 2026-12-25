import Foundation
@testable import MarkioLibrary
import Testing

/// 单位的盘：上传、下载要另外带那台 SharePoint 的令牌。
@Suite struct OfficeKeyTests {
    static let at = 1_800_000_000
    static let host = "chen-my.sharepoint.com"
    static let other = "zhou-my.sharepoint.com"

    /// 换令牌的地方：每次都给新的，用过的续期令牌当场作废。
    final class Clerk: Transport, @unchecked Sendable {
        private let gate = NSLock()
        private var good = "R1"
        private(set) var asked: [String] = []
        var before: (@Sendable (Int) async -> Void)?
        var refuse: @Sendable (String) -> HTTPReply? = { _ in nil }

        init(before: (@Sendable (Int) async -> Void)? = nil) { self.before = before }

        func send(_ request: HTTPRequest) async throws -> HTTPReply {
            let text = String(decoding: request.body ?? Data(), as: UTF8.self)
            let form = SignInTests.table(text)
            var refusedReply: HTTPReply?
            let turn = gate.withLock { () -> Int in
                #expect(form["refresh_token"] == good)
                let scope = form["scope"] ?? ""
                asked.append(scope)
                let count = asked.count
                if let no = refuse(scope) {
                    refusedReply = no
                    return count
                }
                good = "R\(count + 1)"
                return count
            }
            if let refusedReply { return refusedReply }
            if let before { await before(turn) }
            let prefix = (form["scope"]?.contains("sharepoint") == true) ? "S" : "T"
            let body = "{\"access_token\":\"\(prefix)\(turn + 1)\",\"refresh_token\":\"R\(turn + 1)\",\"expires_in\":3600}"
            return HTTPReply(status: 200, headers: ["content-type": "application/json"], body: Data(body.utf8))
        }
    }

    final class SlowStore: SecretStore, @unchecked Sendable {
        let saved = Box<[String]>([])
        func secret(for _: String) throws -> String? { saved.value.last }
        func set(_ secret: String?, for _: String) throws {
            Thread.sleep(forTimeInterval: 0.015)
            if let secret { saved.change { $0.append(secret) } }
        }
    }

    private static func make(_ clerk: Clerk, left: Int = 3_600, store: SlowStore? = nil) throws -> Key {
        let secret = Grant(.init(service: "onedrive", app: "APP", access: "T1", refresh: "R1", until: at + left)).secret
        let key = Key(secret, SignIn(transport: clerk, now: { Date(timeIntervalSince1970: Double(at)) }))
        if let store {
            try key.keep(in: store, "place", saved: secret)
        }
        return key
    }

    @Test func 几个一起要只换一次先存好() async throws {
        let gate = SignInTests.Gate(), store = SlowStore()
        let clerk = Clerk { _ in await gate.wait() }
        let key = try Self.make(clerk, store: store)
        let tasks = (0..<12).map { _ in
            Task { (try await key.forHost(Self.host, refused: nil), store.saved.value.count) }
        }
        try await Task.sleep(for: .milliseconds(30))
        gate.open()
        for task in tasks {
            let (token, count) = try await task.value
            #expect(token == "S2" && count == 1)
        }
        #expect(clerk.asked == ["https://\(Self.host)/.default offline_access"])
        let kept = try #require(Grant(secret: store.saved.value.first ?? "")).inside
        #expect(kept.access == "T1" && kept.refresh == "R2" && kept.site == Grant.Site(host: Self.host, access: "S2", until: Self.at + 3_600))
        #expect(try await key.forHost(Self.host, refused: "S1") == "S2")
        #expect(key.host == Self.host && clerk.asked.count == 1)
        #expect(try await key.ready() == "T1")
    }

    @Test(arguments: [1, 2, 3, 4]) func 两张一起换一个接一个(_ seed: UInt64) async throws {
        let dice = Box(Dice(seed))
        let clerk = Clerk { _ in
            let ms = dice.change { $0.roll(1..<10) }
            try? await Task.sleep(for: .milliseconds(ms))
        }
        let key = try Self.make(clerk, left: 100, store: SlowStore())
        let tasks = (0..<16).map { idx in
            Task { () -> String in
                try? await Task.sleep(for: .milliseconds(idx % 5))
                if idx % 2 == 0 { return try await key.ready() }
                return try await key.forHost(Self.host, refused: nil) ?? ""
            }
        }
        for (idx, task) in tasks.enumerated() {
            let got = try await task.value
            #expect(got.hasPrefix(idx % 2 == 0 ? "T" : "S"))
        }
        #expect(clerk.asked.count == 2)
        let inside = try #require(Grant(secret: key.secret)).inside
        #expect(inside.refresh == "R3" && inside.site?.host == Self.host)
    }

    @Test func 那一台的换不来不连累接口的() async throws {
        let clerk = Clerk()
        clerk.refuse = { scope in
            scope.contains("sharepoint")
                ? HTTPReply(status: 400, headers: [:], body: Data("{\"error\":\"invalid_grant\",\"suberror\":\"consent_required\"}".utf8))
                : nil
        }
        let key = try Self.make(clerk, left: 100)
        let bad = await trouble { _ = try await key.forHost(Self.host, refused: nil) }
        #expect(try await key.ready() == "T3")
        #expect(bad == Trouble(.badCredentials, "这个单位账号要先允许 Markio 写 SharePoint"))
        #expect(key.host == nil)
        clerk.refuse = { _ in nil }
        #expect(try await key.forHost(Self.host, refused: nil) == "S4")
        #expect(try await key.forHost(Self.other, refused: nil) == "S5")
        #expect(key.host == Self.other)
    }

    @Test func 印出来看不见且状态倒计时准确() {
        let shape = Grant.Shape(service: "onedrive", app: "APP", access: "T1", refresh: "R1", site: .init(host: Self.host, access: "S1"))
        let grant = Grant(shape)
        let key = Key(grant.secret, SignIn(transport: Clerk()))
        let printed = "\(grant) \(String(reflecting: grant)) \(key) \(String(reflecting: key))"
        #expect(!DriveCases.containsSecretToken(printed))
        #expect(Grant(secret: "{\"service\":\"onedrive\",\"app\":\"APP\",\"access\":\"T1\"}")?.inside.site == nil)
        #expect(Grant(secret: grant.secret)?.inside == shape)
        #expect(Services.find("onedrive-cn") == Services.china && Services.china.scope.contains("chinacloudapi.cn"))

        let base = Date(timeIntervalSince1970: 1_800_000_000)
        var status = PlaceStatus()
        status.trouble = Trouble(.busy, "OneDrive 让歇一会儿，过 7 秒再试", wait: 7)
        status.until = base.addingTimeInterval(6.2)
        #expect(status.seconds(base) == 7 && status.why(base) == "过 7 秒再试")
        #expect(status.seconds(base.addingTimeInterval(7)) == 0 && status.why(base.addingTimeInterval(7)) == "正要再试")
        #expect(!status.needsYou(base))
        status.lastSynced = base.addingTimeInterval(-90_000)
        #expect(status.needsYou(base))
    }
}

#if os(macOS) || os(Linux)
extension RealCloud {
    @Suite struct OfficeCloudTests {
        private func office(_ more: String = "&content=host") -> FakeCloud {
            FakeCloud(isOne: true, isWork: true, more: "host=\(FakeCloud.host)\(more)")
        }

        @Test(arguments: ["&content=host", "&content=graph", "&content=direct", ""])
        func 上传下载都要令牌照样同步(_ more: String) async throws {
            let server = office(more)
            let one = Rig(server), two = Rig(server, name: "手机")
            try one.put(Dictionary(uniqueKeysWithValues: (0..<5).map { ("\($0).md", words($0 * 10..<$0 * 10 + 6)) }))
            let slice = 320 * 1024
            let sound = noise(2 * slice + 1_000)
            try one.disk.put(sound, "录音.m4a")
            let r1 = server.remote(over: server) as! OneDrive
            r1.piece = slice
            try await one.fine(r1)
            try await two.fine()
            sameCloud(server, one, two)
            #expect(server.files["录音.m4a"] == sound)
            #expect(try Data(contentsOf: two.disk.file("录音.m4a")) == sound)
            try two.put(["0.md": "改过了\n"])
            try await two.fine()
            try await one.fine()
            sameCloud(server, one, two)
            #expect(one.disk.text("0.md") == "改过了\n" && server.all.count == 6)
        }

        @Test func 换一次以后直接带() async throws {
            let server = office("&content=host&rotate=1")
            let one = Rig(server)
            for at in 0..<4 { server.put("第 \(at) 篇\n", "\(at).md") }
            let ledger = try one.ledger()
            defer { ledger.close() }
            let store = Secrets()
            store.set(server.secret, for: "place")
            let key = Key(server.secret, SignIn(transport: server))
            try key.keep(in: store, "place", saved: server.secret)
            let remote = try server.origin.remote(secret: server.secret, transport: server, key: key)!
            let engine = Engine(folder: one.folder, remote: remote, ledger: ledger, device: "书房", now: { one.clock.value })
            MarkioLibraryTests.fine(try await engine.run())
            func swaps() -> Int { server.requests.count { $0.url.path(percentEncoded: false).hasSuffix("/token") } }
            func homes() -> Int { server.requests.count { $0.url.query() == "$select=webUrl" } }
            #expect(swaps() == 1 && homes() == 1)

            server.forgetRequests()
            for at in 0..<4 { try one.disk.put("改过 \(at)\n", "\(at).md") }
            MarkioLibraryTests.fine(try await engine.run())
            #expect(swaps() == 0 && homes() == 0)
            for req in server.requests where req.url.host() == FakeCloud.host {
                let auth = req.headers.first { $0.key.lowercased() == "authorization" }?.value ?? ""
                #expect(auth.hasPrefix("Bearer S"))
            }

            server.forgetRequests()
            try one.disk.put("又改了\n", "0.md")
            let saved = try #require(store.secret(for: "place"))
            let again = Engine(folder: one.folder, remote: try server.origin.remote(secret: saved, transport: server)!, ledger: ledger, device: "书房", now: { one.clock.value })
            MarkioLibraryTests.fine(try await again.run())
            #expect(swaps() == 0)
            sameCloud(server, one)
        }

        @Test func 没同意的说清楚两边都不动() async throws {
            let server = office("")
            let one = Rig(server)
            server.put(words(0..<6), "0.md")
            try await one.fine()
            try one.put(["0.md": "改过了\n"])
            let barred = Meddler(server: server, change: { ask, reply in
                guard ask.url.path(percentEncoded: false).hasSuffix("/token") else { return reply }
                return HTTPReply(status: 400, headers: [:], body: Data("{\"error\":\"invalid_grant\",\"suberror\":\"consent_required\",\"error_description\":\"AADSTS65001 R1\"}".utf8))
            })
            for _ in 0..<2 {
                server.forgetRequests()
                let report = try await one.sync(over: barred)
                #expect(report.stopped == Trouble(.badCredentials, "这个单位账号要先允许 Markio 写 SharePoint"))
                for why in report.troubles.values { #expect(!DriveCases.containsSecretToken(why)) }
                #expect(one.disk.text("0.md") == "改过了\n" && server.all["0.md"] == words(0..<6))
                #expect(server.requests.count { $0.url.path(percentEncoded: false).hasSuffix("/token") } == 1)
            }
            try await one.fine()
            sameCloud(server, one)
            #expect(server.all["0.md"] == "改过了\n")
        }

        @Test func 换来的也不认只换一次() async throws {
            let server = office("")
            let one = Rig(server)
            for at in 0..<5 { server.put("第 \(at) 篇\n", "\(at).md") }
            try await one.fine()
            for at in 0..<5 { try one.disk.put("改过 \(at)\n", "\(at).md") }
            server.forgetRequests()
            server.fail { ask in
                let auth = ask.headers.first { $0.key.lowercased() == "authorization" }?.value ?? ""
                return auth.hasPrefix("Bearer S") ? .status(401) : nil
            }
            let report = try await one.sync()
            #expect(report.stopped == Trouble(.badCredentials, "这个单位账号要先允许 Markio 写 SharePoint"))
            #expect(server.requests.count { $0.url.path(percentEncoded: false).hasSuffix("/token") } == 1)
            server.fail(nil)
            try await one.fine()
            sameCloud(server, one)
            #expect(server.all["4.md"] == "改过 4\n")
        }

        @Test func 没同意的连的时候就说与续期作废叫重登() async throws {
            let refusedServer = office("&refuse=1")
            let t1 = await trouble { _ = try await refusedServer.remote(over: refusedServer).probe(writing: true) }
            #expect(t1 == Trouble(.badCredentials, "这个单位账号要先允许 Markio 写 SharePoint"))
            #expect(refusedServer.leftovers.isEmpty && refusedServer.wrong.isEmpty)

            let rotated = office("&rotate=1")
            let badKey = Key(Grant(.init(service: "onedrive", app: "APP", access: "T1", refresh: "R9")).secret, SignIn(transport: rotated))
            let t2 = await trouble { _ = try await rotated.origin.remote(secret: badKey.secret, transport: rotated, key: badKey)!.probe(writing: true) }
            #expect(t2 == Trouble(.badCredentials, "要重新登录（invalid_grant）"))
        }
    }
}
#endif
