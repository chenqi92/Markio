import Foundation

/// 登录换来的。当密码交给 `addRemote`、`reconnect` 就行，不要显示、不要记下来。
public struct Grant: Sendable, Equatable, CustomStringConvertible, CustomDebugStringConvertible, CustomReflectable {
    /// 只给那一台 SharePoint 用的令牌。
    struct Site: Codable, Equatable, Sendable {
        var host: String
        var access: String
        var until: Int?
    }

    /// 存进钥匙串的样子。
    struct Shape: Codable, Equatable, Sendable {
        var service: String
        var app: String
        var access: String
        var refresh: String?
        /// 到什么时候，1970 年以来的秒数。没说的是空的。
        var until: Int?
        var account: String?
        var site: Site?
    }

    let inside: Shape

    init(_ inside: Shape) { self.inside = inside }

    /// 不是登录换来的，是人自己填的密码、令牌，就是空的。
    init?(secret: String) {
        guard secret.hasPrefix("{"), let inside = try? JSONDecoder().decode(Shape.self, from: Data(secret.utf8)) else { return nil }
        self.inside = inside
    }

    public var serviceID: String { inside.service }

    /// 交给库的那一份。
    public var secret: String {
        let coder = JSONEncoder()
        coder.outputFormatting = .sortedKeys
        return (try? coder.encode(inside)).map { String(decoding: $0, as: UTF8.self) } ?? ""
    }

    // 打印出来也看不见里面。
    public var description: String { "令牌" }
    public var debugDescription: String { "令牌" }
    public var customMirror: Mirror { Mirror(self, children: [:]) }
}

/// 到网页上去填的几位字。
public struct DeviceCode: Sendable, CustomStringConvertible, CustomDebugStringConvertible, CustomReflectable {
    /// 给人看的那几位，像 `WDJB-MJHT`。
    public let words: String
    /// 去哪里填。
    public let page: URL
    /// 到什么时候作废。
    public let until: Date
    let service: Service
    let app: String
    let code: String
    var interval = 5

    // 换令牌用的那一串不能印出来。
    public var description: String { words }
    public var debugDescription: String { words }
    public var customMirror: Mirror { Mirror(self, children: [:]) }
}

/// 登录时要写的、要看懂的几样。只管文字，不碰网络。
///
/// 报错的话里只有对面给的错误名，绝不带回应的原文：里面可能有令牌。
enum Tokens {
    /// 随机的一串，验证码和记号都用它。
    static func random() -> String {
        var dice = SystemRandomNumberGenerator()
        return plain((0..<32).map { _ in UInt8.random(in: .min ... .max, using: &dice) })
    }

    private static func plain(_ bytes: [UInt8]) -> String {
        Data(bytes).base64EncodedString().replacing("+", with: "-").replacing("/", with: "_").replacing("=", with: "")
    }

    static func challenge(_ verifier: String) -> String { plain(Digest.sha256(Data(verifier.utf8))) }

    static func form(_ fields: [(String, String)]) -> String {
        fields.map { "\(encoded($0).replacing("/", with: "%2F"))=\(encoded($1).replacing("/", with: "%2F"))" }.joined(separator: "&")
    }

    /// 简化模式（如百度网盘公开客户端）直接在回调片段里返回访问令牌，不走 PKCE 授权码交换。
    static func isImplicit(_ service: Service) -> Bool { service.extra?["response_type"] == "token" }

    /// 要在网页里打开的地址。
    static func page(_ service: Service, _ app: String, back: String, verifier: String, state: String) -> URL? {
        let extra = (service.extra ?? [:]).filter { $0.key != "response_type" }.sorted { $0.key < $1.key }.map { ($0.key, $0.value) }
        let fields: [(String, String)] = if isImplicit(service) {
            [("client_id", app), ("response_type", "token"), ("redirect_uri", back), ("state", state), ("scope", service.scope)] + extra
        } else {
            [
                ("client_id", app), ("response_type", "code"), ("redirect_uri", back),
                ("code_challenge", challenge(verifier)), ("code_challenge_method", "S256"),
                ("state", state), ("scope", service.scope),
            ] + extra
        }
        return service.authorize.flatMap { URL(string: "\($0)?\(form(fields))") }
    }

    /// 简化模式回调地址（`#access_token=…` 或本机回环转成的 `?access_token=…`）里的令牌。地址或 `state` 对不上返回空。
    static func implicit(_ url: String, back: String, state: String, at now: Int, _ service: String, _ app: String) throws(Trouble) -> Grant? {
        let (at, query) = split(url)
        let fragment: [String: String] = if let hash = url.firstIndex(of: "#") {
            parsePairs(url[url.index(after: hash)...])
        } else {
            [:]
        }
        let params = fragment.isEmpty ? query : fragment
        guard at == split(back).at, params["state"] == state else { return nil }
        if let access = params["access_token"], !access.isEmpty {
            return Grant(.init(
                service: service, app: app, access: access, refresh: nil,
                until: number(params["expires_in"]).map { now + $0 },
                account: nil, site: nil
            ))
        }
        throw ["access_denied", "consent_required"].contains(params["error"]) ? cancelled : expired(params["error"])
    }

    /// 登录好以后回来的那个地址里的授权码。地址、记号有一样对不上就是空的：不是我们发起的。
    static func code(_ url: String, back: String, state: String) throws(Trouble) -> String? {
        let (at, query) = split(url)
        guard at == split(back).at, query["state"] == state else { return nil }
        if let code = query["code"], !code.isEmpty { return code }
        throw ["access_denied", "consent_required"].contains(query["error"]) ? cancelled : expired(query["error"])
    }

    /// 不带问号后面那一段的地址，和那一段里写的。
    private static func split(_ url: String) -> (at: String, query: [String: String]) {
        let parts = url.split(separator: "#", maxSplits: 1, omittingEmptySubsequences: false)[0].split(separator: "?", maxSplits: 1, omittingEmptySubsequences: false)
        var at = String(parts[0])
        let query = parts.dropFirst().first.map(parsePairs) ?? [:]
        // 只有主机的，末尾有没有斜杠都一样。
        if at.hasSuffix("/"), at.count(where: { $0 == "/" }) == 3 { at.removeLast() }
        return (at, query)
    }

    private static func parsePairs(_ text: Substring) -> [String: String] {
        var out: [String: String] = [:]
        for part in text.split(separator: "&") {
            let pair = part.split(separator: "=", maxSplits: 1, omittingEmptySubsequences: false).map { $0.replacing("+", with: " ").removingPercentEncoding }
            if pair.count == 2, let name = pair[0], let value = pair[1] { out[name] = value }
        }
        return out
    }

    static func exchange(_ app: String, code: String, back: String, verifier: String) -> String {
        form([("client_id", app), ("grant_type", "authorization_code"), ("code", code), ("redirect_uri", back), ("code_verifier", verifier)])
    }

    /// `scope` 是微软续期时要说清楚续哪些权限，别家的不写。
    static func refresh(_ app: String, _ refresh: String, scope: String? = nil) -> String {
        var fields = [("client_id", app), ("grant_type", "refresh_token"), ("refresh_token", refresh)]
        if let scope { fields.append(("scope", scope)) }
        return form(fields)
    }

    /// 换回来的令牌。`before` 是续之前的，没给新的续期令牌就接着用它的。
    static func read(_ body: Data, at now: Int, _ service: String, _ app: String, before: Grant? = nil) throws(Trouble) -> Grant {
        let answer = try answer(body)
        guard let access = answer["access_token"], !access.isEmpty else { throw expired(answer["error"]) }
        let refresh = answer["refresh_token"].flatMap { $0.isEmpty ? nil : $0 } ?? before?.inside.refresh
        let account = answer["account_id"].flatMap { $0.isEmpty ? nil : $0 } ?? before?.inside.account
        return Grant(.init(
            service: service, app: app, access: access, refresh: refresh,
            until: number(answer["expires_in"]).map { now + $0 },
            account: account, site: before?.inside.site
        ))
    }

    /// 要一台 SharePoint 的令牌时写的权限：登记时勾了哪些就是哪些。一次只能要一台主机的。
    static func site(_ host: String) -> String { "https://\(host)/.default offline_access" }

    /// 换回来的是一台 SharePoint 的：接口用的那一张不动，新的续期令牌接过来。
    static func site(_ body: Data, at now: Int, _ host: String, _ before: Grant) throws(Trouble) -> Grant {
        let answer = try answer(body)
        guard let access = answer["access_token"], !access.isEmpty else {
            throw denied(answer["error"], isConsent: isConsent(body, answer))
        }
        let refresh = answer["refresh_token"].flatMap { $0.isEmpty ? nil : $0 } ?? before.inside.refresh
        var next = before.inside
        next.refresh = refresh
        next.site = Grant.Site(host: host, access: access, until: number(answer["expires_in"]).map { now + $0 })
        return Grant(next)
    }

    /// 没换来那台 SharePoint 的令牌。写明了没人同意的、登记时没勾的，重新登录也没用；续期令牌不认了（改过密码、到了头）、要人再验一次的，重新登录就好。
    private static func denied(_ error: String?, isConsent: Bool) -> Trouble {
        switch error {
        case nil: Trouble(.badServer, "登录的服务器回的看不懂")
        case "server_error"?, "temporarily_unavailable"?: expired(error)
        case "invalid_grant"? where !isConsent, "interaction_required"? where !isConsent: expired(error)
        default: barred
        }
    }

    /// 不许写那台 SharePoint：登记时没勾、管理员没同意。
    static let barred = Trouble(.badCredentials, "这个单位账号要先允许 Markio 写 SharePoint")

    /// 令牌、密码只给原来那一家，换了地方不跟过去。
    static let elsewhere = Trouble(.badCredentials, "换了地方，要重新登录")

    /// 说的是没有人同意过。细的那个原因不一定给，编号、说明里也写着。
    private static func isConsent(_ body: Data, _ answer: [String: String]) -> Bool {
        if answer["suberror"] == "consent_required" || answer["error_description"]?.hasPrefix("AADSTS65001") == true {
            return true
        }
        guard let codes = try? CloudJSON.maybe(body)?.array("error_codes") else { return false }
        return codes.contains { item in
            guard !CloudJSON.isBool(item), let num = item as? NSNumber else { return false }
            return num.intValue == 65001
        }
    }

    private static func number(_ text: String?) -> Int? {
        guard let value = text.flatMap(Double.init), value > 0, value < 1e12 else { return nil }
        return Int(value)
    }

    /// 回应里第一层的几样。原文、出错的位置都不往外带。
    private static func answer(_ body: Data) throws(Trouble) -> [String: String] {
        guard let page = try? JSONSerialization.jsonObject(with: body) as? [String: Any] else { throw Trouble(.badServer, "登录的服务器回的看不懂") }
        return page.compactMapValues { item in
            if let str = item as? String { return str }
            if !CloudJSON.isBool(item), let num = item as? NSNumber { return num.stringValue }
            return nil
        }
    }

    /// 不到五分钟就到期，该先换了。不知道什么时候到期的，等它说不行再换。
    static func isDue(_ until: Int?, at now: Int) -> Bool { until.map { $0 - now <= 300 } ?? false }

    /// 设备码那种登录问了一次以后，还要等多久再问。空的是成了，`body` 里就是令牌。
    static func pause(_ body: Data, _ interval: Int) throws(Trouble) -> Int? {
        let answer = try answer(body)
        switch answer["error"] {
        case nil: return nil
        case "authorization_pending": return interval
        case "slow_down": return number(answer["interval"]).map { max($0, interval) } ?? interval + 5
        case "expired_token": throw late
        case "access_denied", "authorization_declined": throw cancelled
        case let error: throw expired(error)
        }
    }

    /// 对面给的几位字。
    static func device(_ body: Data, _ service: Service, _ app: String, _ now: Date) throws(Trouble) -> DeviceCode {
        let answer = try answer(body)
        guard let code = answer["device_code"], let words = answer["user_code"], !code.isEmpty, !words.isEmpty else { throw expired(answer["error"]) }
        // 要在浏览器里打开的，只认网页。
        guard let page = answer["verification_uri"].flatMap(URL.init), page.scheme == "https" else { throw Trouble(.badServer, "登录的服务器回的看不懂") }
        return DeviceCode(words: words, page: page, until: now + Double(number(answer["expires_in"]) ?? 900), service: service, app: app, code: code, interval: number(answer["interval"]) ?? 5)
    }

    static let cancelled = Trouble(.cancelled, "没有同意登录")
    static let late = Trouble(.slow, "等太久，这几位字已经过期了，重新来一次")

    /// 要重新登录。服务器自己出了错的不算。
    static func expired(_ error: String? = nil) -> Trouble {
        switch error {
        case "server_error"?, "temporarily_unavailable"?: Trouble(.badServer, "登录的服务器出错了（\(error!)）")
        // 编号填错了，重新登录多少次都没用。
        case "invalid_client"?, "unauthorized_client"?, "incorrect_client_credentials"?: Trouble(.badCredentials, "应用编号不对（\(error!)）")
        case "device_flow_disabled"?: Trouble(.badCredentials, "这个应用编号没有打开设备码登录")
        case let error? where 1..<60 ~= error.utf8.count && error.utf8.allSatisfy({ 97...122 ~= $0 || $0 == 95 }): Trouble(.badCredentials, "要重新登录（\(error)）")
        default: Trouble(.badCredentials, "要重新登录")
        }
    }
}
