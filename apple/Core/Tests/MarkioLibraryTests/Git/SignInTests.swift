import Foundation
@testable import MarkioLibrary
import Testing

/// 登录、换令牌。登录的服务器、网页上的那个窗口都是测试里的。
@Suite struct SignInTests {
    /// 哪一个字都不许露出来。
    static let hidden = "bumenggaosubieren"

    /// 换令牌的地方。
    struct Clerk: Transport {
        let asked = Box<[(url: String, form: [String: String])]>([])
        var before: @Sendable () async throws -> Void = {}
        let answer: @Sendable ([String: String]) throws -> HTTPReply

        func send(_ request: HTTPRequest) async throws -> HTTPReply {
            #expect(request.method == "POST" && request.headers["Content-Type"] == "application/x-www-form-urlencoded" && request.headers["Accept"] == "application/json")
            let form = SignInTests.table(String(decoding: request.body ?? Data(), as: UTF8.self))
            asked.change { $0.append((request.url.absoluteString, form)) }
            try await before()
            return try answer(form)
        }
    }

    /// 网页上的那个窗口，人在上面点了什么由测试说。
    struct Door: WebDoor {
        let pages = Box<[(page: URL, scheme: String)]>([])
        let click: @Sendable (_ asked: [String: String]) throws -> String
        func open(_ page: URL, backTo scheme: String) async throws -> URL {
            pages.change { $0.append((page, scheme)) }
            return URL(string: try click(SignInTests.table(page.query(percentEncoded: true) ?? "")))!
        }
    }

    /// 一扇门，没开之前都等着。不等了的照样走得掉。
    final class Gate: Sendable {
        private let isOpen = Box(false)
        func wait() async { while !isOpen.value, !Task.isCancelled { try? await Task.sleep(for: .milliseconds(5)) } }
        func open() { isOpen.change { $0 = true } }
    }

    static func table(_ form: String) -> [String: String] {
        Dictionary(uniqueKeysWithValues: form.split(separator: "&").map { part in
            let pair = part.split(separator: "=", maxSplits: 1, omittingEmptySubsequences: false).map { String($0).removingPercentEncoding ?? "" }
            return (pair[0], pair[1])
        })
    }

    static func say(_ body: [String: Any], _ status: Int = 200) -> HTTPReply { HTTPReply(status: status, headers: ["content-type": "application/json"], body: try! JSONSerialization.data(withJSONObject: body)) }
    static func token(_ access: String, _ refresh: String? = nil, _ left: Int? = 7_200) -> HTTPReply {
        say(["access_token": access, "refresh_token": refresh, "expires_in": left, "token_type": "bearer"].compactMapValues { $0 as Any? })
    }

    private func the(_ id: String) throws -> Service { try #require(Services.find(id)) }

    private func trouble(_ work: () async throws -> Void) async -> Trouble {
        do {
            try await work()
            return Trouble(.other, "没有报错")
        } catch { return error as? Trouble ?? Trouble(.other, "\(error)") }
    }

    // MARK: 网页

    @Test(arguments: ["onedrive", "dropbox", "gitlab"]) func 在网页上登录(_ id: String) async throws {
        let service = try the(id), page = Box([String: String]())
        let clerk = Clerk { form in
            #expect(form["grant_type"] == "authorization_code" && form["code"] == "授权码" && form["client_id"] == "my-app" && form["redirect_uri"] == page.value["redirect_uri"])
            #expect(form["code_verifier"].map(Tokens.challenge) == page.value["code_challenge"] && 43...128 ~= form["code_verifier"]?.count ?? 0)
            return Self.token("新的", "续的")
        }
        let door = Door { asked in
            page.change { $0 = asked }
            #expect(asked["response_type"] == "code" && asked["code_challenge_method"] == "S256" && asked["client_id"] == "my-app" && asked["scope"] == service.scope)
            return "\(encodedBack(asked))?code=%E6%8E%88%E6%9D%83%E7%A0%81&state=\(asked["state"] ?? "")"
        }
        let grant = try await SignIn(transport: clerk).browser(service, " my-app ", door)
        #expect(grant.serviceID == id && grant.inside.access == "新的" && grant.inside.refresh == "续的")
        #expect(clerk.asked.value.map(\.url) == [service.token])
        let asked = try #require(door.pages.value.first)
        #expect(asked.page.absoluteString.hasPrefix((service.authorize ?? "？") + "?") && page.value["redirect_uri"]?.hasPrefix(asked.scheme + "://") == true)
    }

    @Test func 每次的记号和验证码都不一样() async throws {
        let seen = Box(Set<String>()), service = try the("gitlab")
        for _ in 0..<3 {
            let door = Door { asked in
                seen.change { $0.formUnion([asked["state"] ?? "", asked["code_challenge"] ?? ""]) }
                return "\(encodedBack(asked))?error=access_denied&state=\(asked["state"] ?? "")"
            }
            #expect(await trouble { _ = try await SignIn(transport: Nowhere()).browser(service, "a", door) } == Trouble(.cancelled, "没有同意登录"))
        }
        #expect(seen.value.count == 6)
    }

    /// 记号对不上、回到别的地方的都不认，更不会拿去换令牌。
    @Test(arguments: ["?code=evil&state=guess", "?code=evil", "/别处?code=evil&state=S"]) func 不是这一次发起的不认(_ tail: String) async throws {
        let service = try the("gitlab")
        let door = Door { asked in "\(encodedBack(asked))\(encoded(tail.replacing("=S", with: "=\(asked["state"] ?? "")")).replacing("%3F", with: "?").replacing("%3D", with: "=").replacing("%26", with: "&"))" }
        #expect(await trouble { _ = try await SignIn(transport: Nowhere()).browser(service, "a", door) }.message.contains("不是这一次登录"))
    }

    @Test(arguments: [("invalid_scope", Trouble.Code.badCredentials, "要重新登录（invalid_scope）"), ("%3Cscript%3E", .badCredentials, "要重新登录"), ("server_error", .badServer, "登录的服务器出错了（server_error）")])
    func 网页上没登成说得清楚(_ error: String, _ code: Trouble.Code, _ say: String) async throws {
        let service = try the("onedrive")
        let door = Door { "\(encodedBack($0))?error=\(error)&error_description=\(Self.hidden)&state=\($0["state"] ?? "")" }
        #expect(await trouble { _ = try await SignIn(transport: Nowhere()).browser(service, "a", door) } == Trouble(code, say))
    }

    @Test(arguments: [nil, "  "]) func 没有应用编号的不去打扰(_ app: String?) async throws {
        let (one, github) = (try the("onedrive"), try the("github")), door = Door { _ in fatalError("不该打开") }
        #expect(await trouble { _ = try await SignIn(transport: Nowhere()).browser(one, app, door) }.message == "还没有填 OneDrive 的应用编号")
        #expect(await trouble { _ = try await SignIn(transport: Nowhere()).code(github, app) }.message.contains("GitHub"))
    }

    // MARK: 设备码

    @Test func 填几位字登录() async throws {
        let now = Box(Date(timeIntervalSince1970: 0)), pauses = Box([Int]()), turns = Box(0), github = try the("github")
        let clerk = Clerk { form in
            guard form["device_code"] != nil else {
                return Self.say(["device_code": Self.hidden, "user_code": "WDJB-MJHT", "verification_uri": "https://github.com/login/device", "expires_in": 900, "interval": 5])
            }
            switch turns.change({ $0 += 1; return $0 }) {
            case 1: return Self.say(["error": "authorization_pending"])
            case 2: return Self.say(["error": "slow_down", "interval": 10])
            case 3: throw Trouble(.offline, "断网")
            case 4: return HTTPReply(status: 502, headers: [:])
            case 5: return Self.say(["error": "authorization_pending"], 400)
            default: return Self.token("新的", nil, nil)
            }
        }
        let sign = SignIn(transport: clerk, now: { now.value }, rest: { time in
            pauses.change { $0.append(time) }
            now.change { $0 += Double(time) }
        })
        let code = try await sign.code(github, "我的")
        #expect(code.words == "WDJB-MJHT" && code.page.absoluteString == "https://github.com/login/device" && "\(code)\(String(reflecting: code))" == "WDJB-MJHTWDJB-MJHT")
        let grant = try await sign.wait(code)
        #expect(grant.inside == Grant.Shape(service: "github", app: "我的", access: "新的"))
        #expect(pauses.value == [5, 5, 10, 10, 10, 10])
        #expect(clerk.asked.value.map(\.url) == [github.device ?? ""] + Array(repeating: github.token, count: 6))
    }

    @Test(arguments: [("access_denied", Trouble.Code.cancelled), ("expired_token", .slow), ("pending_forever", .badCredentials), ("authorization_pending", .slow)])
    func 填几位字没登成(_ error: String, _ code: Trouble.Code) async throws {
        let now = Box(Date(timeIntervalSince1970: 0)), github = try the("github")
        let sign = SignIn(transport: Clerk { _ in Self.say(["error": error, "error_description": Self.hidden]) }, now: { now.value }, rest: { time in now.change { $0 += Double(time) } })
        let asked = DeviceCode(words: "A-B", page: URL(string: "https://github.com/login/device")!, until: now.value + 900, service: github, app: "a", code: Self.hidden)
        let trouble = await trouble { _ = try await sign.wait(asked) }
        #expect(trouble.code == code && !"\(trouble)".contains(Self.hidden))
    }

    // MARK: 换令牌

    private static let at = 1_800_000_000

    private static func grant(_ access: String, _ refresh: String?, _ left: Int?) -> String {
        Grant(.init(service: "gitlab", app: "我的", access: access, refresh: refresh, until: left.map { at + $0 })).secret
    }

    private func office(_ clerk: Clerk) -> SignIn { SignIn(transport: clerk, now: { Date(timeIntervalSince1970: Double(Self.at)) }) }

    /// 存的时候慢一点、也许存不进去的钥匙串。
    private final class Slow: SecretStore {
        let saved = Box([String]()), isFull = Box(false)
        func secret(for _: String) -> String? { saved.value.last }
        func set(_ secret: String?, for _: String) throws {
            Thread.sleep(forTimeInterval: 0.02)
            if isFull.value { throw Trouble(.other, "存不进去") }
            saved.change { $0.append(secret ?? "") }
        }
    }

    /// 几处一起来要，只换一次；换到的先存好，谁都拿不到还没存的。
    @Test func 快到期的先换只有一个在换() async throws {
        let gate = Gate(), store = Slow()
        let clerk = Clerk(before: { await gate.wait() }) { form in
            #expect(form["grant_type"] == "refresh_token" && form["refresh_token"] == "续一" && form["client_id"] == "我的")
            return Self.token("二", "续二")
        }
        let key = Key(Self.grant("一", "续一", 200), office(clerk))
        try key.keep(in: store, "一处")
        let all = (0..<20).map { _ in Task { (try await key.ready(), store.saved.value.count) } }
        try await Task.sleep(for: .milliseconds(30))
        gate.open()
        for one in all {
            let (access, saved) = try await one.value
            #expect(access == "二" && saved == 2)
        }
        #expect(clerk.asked.value.count == 1)
        #expect(Grant(secret: store.saved.value.last ?? "")?.inside == .init(service: "gitlab", app: "我的", access: "二", refresh: "续二", until: Self.at + 7_200))
        // 被退回来的是换之前的那一个，不用再换。
        #expect(try await key.again("一") == "二" && clerk.asked.value.count == 1)
    }

    /// 几个请求一起被退回来：只换一次，都拿到新的，也只存一次。
    @Test func 几个一起被退回来只换一次() async throws {
        let gate = Gate(), store = Slow(), clerk = Clerk(before: { await gate.wait() }) { _ in Self.token("二", "续二") }
        let key = Key(Self.grant("一", "续一", 5_000), office(clerk))
        try key.keep(in: store, "一处")
        let all = (0..<20).map { _ in Task { try await key.again("一") } }
        try await Task.sleep(for: .milliseconds(50))
        gate.open()
        for one in all { #expect(try await one.value == "二") }
        #expect(clerk.asked.value.count == 1 && store.saved.value.count == 2)
        // 晚到的一个，拿的还是换之前的。
        #expect(try await key.again("一") == "二" && clerk.asked.value.count == 1)
    }

    /// 几个请求一起等着换，没换成：旧的还能用几分钟，谁都先用着，不是只有头一个。
    @Test(arguments: [Trouble.Code.offline, .badServer, .slow], [200, -1]) func 换不成的时候一起等的都先用旧的(_ code: Trouble.Code, _ left: Int) async throws {
        let gate = Gate(), key = Key(Self.grant("一", "续一", left), office(Clerk(before: { await gate.wait() }) { _ in throw Trouble(code, "没换成") }))
        let all = (0..<4).map { _ in Task { try await key.ready() } }
        try await Task.sleep(for: .milliseconds(20))
        gate.open()
        for one in all {
            switch await one.result {
            case let .success(access): #expect(left > 0 && access == "一")
            case let .failure(error): #expect(left < 0 && (error as? Trouble)?.code == code)
            }
        }
    }

    @Test func 对面不认了换一次没给新的续期令牌接着用原来的() async throws {
        let key = Key(Self.grant("一", "续一", 5_000), office(Clerk { _ in Self.token("二") }))
        #expect(try await key.ready() == "一")
        #expect(try await key.again("一") == "二")
        #expect(Grant(secret: key.secret)?.inside.refresh == "续一")
    }

    /// 等的人不等了，换的那一趟也要做完：旧的已经作废，新的丢了就登不上了。
    @Test func 等的人走了新的也存得下() async throws {
        let gate = Gate(), store = Slow(), key = Key(Self.grant("一", "续一", 0), office(Clerk(before: { await gate.wait() }) { _ in Self.token("二", "续二") }))
        try key.keep(in: store, "一处")
        let waiting = Task { try await key.ready() }
        try await Task.sleep(for: .milliseconds(20))
        waiting.cancel()
        await #expect(throws: CancellationError.self) { try await waiting.value }
        gate.open()
        await key.settled(within: .seconds(5))
        #expect(store.saved.value.last?.contains("续二") == true)
        #expect(try await key.ready() == "二")
    }

    /// 钥匙串这会儿写不进去：新的不拿去用，也不丢，下一次先存好再给。
    @Test func 存不进去的先不用也不丢() async throws {
        let store = Slow(), clerk = Clerk { _ in Self.token("二", "续二") }, key = Key(Self.grant("一", "续一", 0), office(clerk))
        try key.keep(in: store, "一处")
        store.isFull.change { $0 = true }
        await #expect(throws: Trouble(.other, "存不进去")) { try await key.ready() }
        store.isFull.change { $0 = false }
        #expect(try await key.ready() == "二")
        #expect(store.saved.value.last?.contains("续二") == true && clerk.asked.value.count == 1)
    }

    /// 断开了的、换过密码的，晚到的回音不能把新的盖掉。
    @Test func 不归它管了的不再存() async throws {
        let gate = Gate(), store = Slow(), key = Key(Self.grant("一", "续一", 0), office(Clerk(before: { await gate.wait() }) { _ in Self.token("二", "续二") }))
        try key.keep(in: store, "一处")
        let waiting = Task { try await key.ready() }
        try await Task.sleep(for: .milliseconds(20))
        key.leave("一处")
        try store.set("人后来填的", for: "一处")
        gate.open()
        #expect(try await waiting.value == "二")
        #expect(store.saved.value.last == "人后来填的")
    }

    @Test func 换不成的时候() async throws {
        let away = Clerk { _ in throw Trouble(.offline, "断网") }
        // 断网，旧的还有几分钟：先用着。已经过了期：如实说断网，不说要重新登录。
        #expect(try await Key(Self.grant("一", "续一", 100), office(away)).ready() == "一")
        await #expect(throws: Trouble(.offline, "断网")) { try await Key(Self.grant("一", "续一", -1), office(away)).ready() }
        // 续期令牌不认了。
        let gone = Clerk { _ in Self.say(["error": "invalid_grant", "error_description": Self.hidden], 400) }
        await #expect(throws: Trouble(.badCredentials, "要重新登录（invalid_grant）")) { try await Key(Self.grant("一", "续一", 100), office(gone)).ready() }
        // 没有续期令牌的、人自己填的，没得换。
        for secret in [Self.grant("一", nil, nil), "ghp_自己填的"] {
            let key = Key(secret, office(gone)), now = try await key.ready()
            #expect(try await key.again(now) == nil)
        }
        #expect(Key(Self.grant("一", nil, nil), office(gone)).rejected.message == "要重新登录" && Key("ghp_1", office(gone)).rejected.message == "账号或令牌不对")
    }

    /// 不管服务器怎么回，报的错里都没有令牌、验证码、授权码。
    @Test func 报的错里没有秘密() async throws {
        let hidden = Self.hidden
        let replies = [
            HTTPReply(status: 200, headers: [:], body: Data("{\"access_token\":\"\(hidden)".utf8)), HTTPReply(status: 200, headers: [:], body: Data(hidden.utf8)), HTTPReply(status: 200, headers: [:]),
            Self.say(["error": hidden + " " + hidden, "refresh_token": hidden], 400), Self.say(["error_description": hidden], 401), HTTPReply(status: 500, headers: [:], body: Data(hidden.utf8)),
            HTTPReply(status: 302, headers: ["location": "https://evil.example/?code=\(hidden)"]), HTTPReply(status: 429, headers: [:], body: Data(hidden.utf8)), Self.say(["refresh_token": ["a": hidden]], 403),
        ]
        for reply in replies {
            let clerk = Clerk { _ in reply }, key = Key(Self.grant(hidden, hidden, -1), office(clerk))
            do {
                _ = try await key.ready()
                Issue.record("居然换成了")
            } catch {
                #expect(error is Trouble && !"\(error)\(String(reflecting: error))\(error.localizedDescription)".contains(hidden))
                // 只问一次，不跟着跳去别处。
                #expect(clerk.asked.value.map(\.url) == [Services.find("gitlab")?.token ?? ""])
            }
            #expect(!"\(key)\(String(reflecting: key))".contains(hidden))
        }
        let grant = try #require(Grant(secret: Self.grant(hidden, hidden, 0)))
        var said = ""
        dump(grant, to: &said)
        dump(Key(hidden, office(Clerk { _ in Self.token("一") })), to: &said)
        #expect(!"\(said)\(grant)\(String(reflecting: grant))".contains(hidden))
    }
}

/// 要回到的那个地址，照原样。
private func encodedBack(_ asked: [String: String]) -> String { asked["redirect_uri"] ?? "" }
