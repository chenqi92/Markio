import Foundation
@testable import MarkioLibrary
import Testing

#if os(Linux)
/// 登录换来的令牌：只换一次、换了就存、只给它自己家。
extension RealGit { @Suite struct GitAccountTests {
    private static let hidden = SignInTests.hidden
    /// 假服务上的那个仓库，装成是 GitLab 上的：登录换来的令牌只给它自己家。
    private static let lab = "https://gitlab.com/chen/notes.git"

    /// 仓库在假服务上，换令牌的地方在测试里。别的主机一概不认，只记下有没有人把密码送过去。
    private struct Town: Transport {
        let server: FakeGit
        let renewed = Box(0), strays = Box<[(url: String, hasKey: Bool)]>([])
        var clerk: @Sendable (String) throws -> HTTPReply = { _ in throw Trouble(.other, "没想到会来换令牌") }
        /// 换令牌之前先等这个。
        var before: @Sendable () async throws -> Void = {}

        func send(_ request: HTTPRequest) async throws -> HTTPReply {
            let url = request.url.absoluteString
            if request.url.host() == "127.0.0.1" { return try await server.send(request) }
            if url.hasPrefix(lab) {
                var own = request
                own.url = URL(string: url.replacing(lab, with: server.address))!
                return try await server.send(own)
            }
            guard url == Services.find("gitlab")?.token else {
                strays.change { $0.append((url, request.headers["Authorization"] != nil)) }
                return HTTPReply(status: 401, headers: ["www-authenticate": "Basic realm=\"git\""])
            }
            renewed.change { $0 += 1 }
            try await before()
            return try clerk(String(decoding: request.body ?? Data(), as: UTF8.self))
        }
    }

    private static func grant(_ access: String, left: Int = 7_200) -> String {
        Grant(.init(service: "gitlab", app: "我的", access: access, refresh: hidden, until: Int(Date.now.timeIntervalSince1970) + left)).secret
    }

    private func swap(_ kit: GitKit, _ secret: String) { kit.secrets.set(secret, for: Library.secretName(kit.place)) }
    private func saved(_ kit: GitKit) -> String { kit.secrets.all[Library.secretName(kit.place)] ?? "" }

    /// 令牌被收回了：换一次，先存好再用。
    @Test func 不认了换一次接着做() async throws {
        let server = FakeGit(), isStored = Box([Bool]())
        server.commit(["一.md": "春茶"])
        let town = Town(server: server) { body in
            #expect(body.contains("refresh_token=\(Self.hidden)"))
            return SignInTests.token(FakeGit.token, Self.hidden + "2")
        }
        var kit = try await GitKit(server, over: town, address: Self.lab)
        await kit.library.stop()
        // 钥匙串里换成一份已经作废的。
        swap(kit, Self.grant("作废了的"))
        kit = try await kit.reopened(over: town)
        // 新令牌第一次用出去的时候，钥匙串里已经是它了。
        server.fail { [kit] request in
            let words = Data(base64Encoded: String(request.headers["Authorization"]?.dropFirst(6) ?? "")).map { String(decoding: $0, as: UTF8.self) }
            if words == "oauth2:T1" { isStored.change { $0.append(kit.secrets.all.values.contains { $0.contains(Self.hidden + "2") }) } }
            return nil
        }
        try await kit.create("", "二", "黄酒")
        try await kit.refresh()
        #expect(town.renewed.value == 1 && server.all["二.md"] == "黄酒")
        #expect(!isStored.value.isEmpty && isStored.value.allSatisfy(\.self))
        try await kit.refresh()
        #expect(town.renewed.value == 1)
        await kit.library.stop()
        #expect(kit.isNowhere(Self.hidden))
    }

    /// 续期令牌也不认了：说要重新登录，不再敲门，文件都在；登录好了接着同步。
    @Test func 换不了就要重新登录() async throws {
        let server = FakeGit()
        server.commit(["一.md": "春茶"])
        let town = Town(server: server) { _ in SignInTests.say(["error": "invalid_grant", "error_description": Self.hidden], 400) }
        var kit = try await GitKit(server, over: town, address: Self.lab)
        let refused = await trouble { [kit] in try await kit.library.reconnect(kit.place, origin: .git(.init(Self.lab)), secret: Self.grant("作废了的")) }
        #expect(refused == Trouble(.badCredentials, "要重新登录（invalid_grant）"))
        // 没连成的不改原来的。
        try await kit.refresh()

        await kit.library.stop()
        swap(kit, Self.grant("作废了的"))
        kit = try await kit.reopened(over: town)
        try await kit.create("", "二", "黄酒")
        let told = await trouble { [kit] in try await kit.refresh() }
        #expect(told == Trouble(.badCredentials, "要重新登录（invalid_grant）"))
        let status = await kit.status()
        #expect(status.trouble == told && status.needsYou())
        #expect(try await kit.library.docs().count == 2)
        server.forgetRequests()
        await kit.library.flush(within: .seconds(5))
        #expect(server.requests.isEmpty)
        try await kit.library.reconnect(kit.place, origin: .git(.init(Self.lab)), secret: FakeGit.token)
        try await kit.refresh()
        #expect(server.all["二.md"] == "黄酒")
        #expect(await kit.status().trouble == nil)
    }

    /// 换了地址、密码空着：登录来的令牌只给原来那一家，不送到别人那里去。
    @Test(arguments: ["https://git.example.com/chen/notes.git", "http://git.example.com/chen/notes.git", "https://github.com/chen/notes.git"]) func 换了地方不把令牌带过去(_ elsewhere: String) async throws {
        let server = FakeGit(), town = Town(server: server)
        server.commit(["一.md": "春茶"])
        let kit = try await GitKit(server, over: town, secret: Self.grant(FakeGit.token), address: Self.lab)
        #expect(await trouble { try await kit.library.reconnect(kit.place, origin: .git(.init(elsewhere)), secret: nil) } == Trouble(.badCredentials, "换了地方，要重新登录"))
        // 直接拿着它去连别处也一样。
        #expect(await trouble { _ = try await kit.library.addRemote(name: "别处", origin: .git(.init(elsewhere)), secret: Self.grant(FakeGit.token)) }?.code == .badCredentials)
        #expect(!town.strays.value.contains { $0.hasKey } && town.renewed.value == 0)
        // 原来那一处还好好的。
        try await kit.create("", "二", "黄酒")
        try await kit.refresh()
        #expect(server.all["二.md"] == "黄酒")
    }

    /// 自己家的地址写成不加密的，也只走加密的门。
    @Test func 自己家写成不加密的也走加密的() async throws {
        let server = FakeGit(), town = Town(server: server)
        server.commit(["一.md": "春茶"])
        let kit = try await GitKit(server, over: town, secret: Self.grant(FakeGit.token), address: Self.lab.replacing("https", with: "http"))
        guard case let .git(origin)? = await kit.library.places.first?.origin else { throw Trouble(.other, "不是仓库") }
        #expect(origin.address == Self.lab && town.strays.value.isEmpty)
        #expect(try await kit.library.docs().count == 1)
    }

    /// 先看看仓库、再连上，手里是同一份登录：看的时候就换过令牌的，连的时候要用新的那一份。
    @Test func 看仓库的时候换过的令牌接着用() async throws {
        let server = FakeGit(), used = Box(Set<String>())
        server.commit(["日记/一.md": "春茶"])
        // 一份续期令牌只认一次。
        let town = Town(server: server) { body in
            used.change { $0.insert(SignInTests.table(body)["refresh_token"] ?? "").inserted } ? SignInTests.token(FakeGit.token, Self.hidden + "2") : SignInTests.say(["error": "invalid_grant"], 400)
        }
        let (home, secrets) = (Scratch(), Secrets()), library = try Library(home: home.url, device: "书房", secrets: secrets, transport: town), secret = Self.grant("快到期的", left: 100)
        #expect(try await library.survey(.init(Self.lab), secret: secret).folders == ["日记"])
        _ = try await library.survey(.init(Self.lab, branch: "main"), secret: secret)
        let place = try await library.addRemote(name: "笔记", origin: .git(.init(Self.lab)), secret: secret).id
        try await library.refresh(place)
        #expect(town.renewed.value == 1 && secrets.all.count == 1 && secrets.all.values.first?.contains(Self.hidden + "2") == true)
        // 换一次密码，拿来的还是登录时的那一份。
        try await library.reconnect(place, origin: .git(.init(Self.lab)), secret: secret)
        try await library.refresh(place)
        #expect(town.renewed.value == 1 && secrets.all.values.first?.contains(Self.hidden + "2") == true)
        // 同一次登录再连一处：两处用同一个，换了令牌两处都存。
        let other = try await library.addRemote(name: "日记", origin: .git(.init(Self.lab, folder: "日记")), secret: secret).id
        let (one, two) = await (library.sites[place]?.key, library.sites[other]?.key)
        #expect(one != nil && one === two)
        #expect(secrets.all.count == 2 && secrets.all.values.allSatisfy { $0.contains(Self.hidden + "2") })
        try await library.remove(place: place)
        #expect(secrets.all.count == 1)
    }

    /// 正换着令牌的时候关掉应用：旧的已经作废，新的要等它存好才走。没有回音的不一直等。
    @Test(arguments: [true, false]) func 换令牌的时候关掉应用(_ isAnswered: Bool) async throws {
        let server = FakeGit(), gate = SignInTests.Gate()
        server.commit(["一.md": "春茶"])
        let kit = try await GitKit(server, over: Town(server: server), address: Self.lab)
        await kit.library.stop()
        swap(kit, Self.grant("作废了的"))
        let town = Town(server: server, clerk: { _ in SignInTests.token(FakeGit.token, Self.hidden + "2") }, before: { await gate.wait() })
        let later = try await kit.reopened(over: town), going = Task { try await later.refresh() }
        try await until("来换令牌") { town.renewed.value == 1 }
        let start = ContinuousClock.now, closing = Task { await later.library.stop() }
        if isAnswered {
            try await Task.sleep(for: .milliseconds(200))
            gate.open()
        }
        await closing.value
        _ = await going.result
        guard isAnswered else {
            #expect(ContinuousClock.now - start < .seconds(9))
            return gate.open()
        }
        #expect(saved(kit).contains(Self.hidden + "2"))
        let last = Town(server: server), again = try await later.reopened(over: last)
        try await again.create("", "二", "黄酒")
        try await again.refresh()
        #expect(server.all["二.md"] == "黄酒" && last.renewed.value == 0)
    }

    /// 换成 WebDAV、S3：登录来的令牌不能当它们的密码送出去，自己填的也要重新填。
    @Test(arguments: [Place.Origin.webdav(address: URL(string: "https://dav.example.com/x")!, user: "chen"),
                      .s3(endpoint: URL(string: "https://s3.example.com")!, region: "us-east-1", bucket: "b", prefix: "", keyID: "k")])
    func 换成别的来源不把密码带过去(_ other: Place.Origin) async throws {
        let server = FakeGit(), town = Town(server: server)
        server.commit(["一.md": "春茶"])
        let kit = try await GitKit(server, over: town, secret: Self.grant(FakeGit.token), address: Self.lab)
        #expect(await trouble { try await kit.library.reconnect(kit.place, origin: other, secret: nil) }?.code == .badCredentials)
        #expect(await trouble { _ = try await kit.library.addRemote(name: "别处", origin: other, secret: Self.grant(FakeGit.token)) }?.code == .badCredentials)
        let typed = try await GitKit(server, over: town)
        #expect(await trouble { try await typed.library.reconnect(typed.place, origin: other, secret: nil) } == Trouble(.badCredentials, "要填密码"))
        // 一次都没有去敲过那扇门。
        #expect(town.strays.value.isEmpty)
        try await kit.refresh()
    }

    /// 应用退出、切到后台走的是 `pause` 和 `flush`，不叫 `stop`：没有字要传也得等新的令牌存好。
    @Test(arguments: [true, false]) func 退出时等令牌存好(_ isAnswered: Bool) async throws {
        let server = FakeGit(), gate = SignInTests.Gate()
        server.commit(["一.md": "春茶"])
        let kit = try await GitKit(server, over: Town(server: server), address: Self.lab)
        await kit.library.stop()
        swap(kit, Self.grant("作废了的"))
        let town = Town(server: server, clerk: { _ in SignInTests.token(FakeGit.token, Self.hidden + "2") }, before: { await gate.wait() })
        let later = try await kit.reopened(over: town), going = Task { try await later.refresh() }
        try await until("来换令牌") { town.renewed.value == 1 }
        let start = ContinuousClock.now
        await later.library.pause()
        let leaving = Task { await later.library.flush(within: .seconds(isAnswered ? 5 : 1)) }
        try await Task.sleep(for: .milliseconds(200))
        if isAnswered { gate.open() }
        await leaving.value
        // 没有回音的，到点就走。
        #expect(ContinuousClock.now - start < .seconds(4) && saved(kit).contains(Self.hidden + "2") == isAnswered)
        gate.open()
        _ = await going.result
        await later.library.stop()
    }

    /// 同一次登录连着两处，系统夜里叫醒只来得及看头一处：令牌一换，两处存着的都要换，不然第二处就要重新登录。
    @Test func 换了令牌没轮到的那一处也存() async throws {
        let server = FakeGit(), used = Box(Set<String>()), turn = Box(0)
        server.commit(["日记/一.md": "春茶"])
        // 一份续期令牌只认一次。
        let clerk: @Sendable (String) throws -> HTTPReply = { body in
            used.change { $0.insert(SignInTests.table(body)["refresh_token"] ?? "").inserted } ? SignInTests.token(FakeGit.token, "new\(turn.change { $0 += 1; return $0 })") : SignInTests.say(["error": "invalid_grant"], 400)
        }
        let home = Scratch(), secrets = Secrets(), secret = Self.grant(FakeGit.token)
        func open() throws -> Library { try Library(home: home.url, device: "书房", secrets: secrets, transport: Town(server: server, clerk: clerk), pace: GitKit.still) }
        let first = try open()
        let one = try await first.addRemote(name: "笔记", origin: .git(.init(Self.lab)), secret: secret).id
        let two = try await first.addRemote(name: "日记", origin: .git(.init(Self.lab, folder: "日记")), secret: secret).id
        for place in [one, two] { try await first.refresh(place) }
        await first.stop()
        for place in [one, two] { secrets.set(Self.grant(FakeGit.token, left: -10), for: Library.secretName(place)) }
        try await open().refresh(one, byHand: false)
        #expect([one, two].allSatisfy { secrets.all[Library.secretName($0)]?.contains("new1") == true })
        let morning = try open()
        for place in [one, two] { #expect(await trouble { try await morning.refresh(place) } == nil) }
    }
}}
#endif
