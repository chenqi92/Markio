import Foundation

/// 连上之前能一层一层点着挑文件夹的。
protocol Browsing: Sendable {
    /// 这一层里有哪些文件夹。
    func folders() async throws -> [CloudFolder]
    func makeFolder(_ name: String) async throws -> CloudFolder
}

/// 能挂着等它说变了的。
protocol Listening: Sendable {
    /// 列过一遍，有得等了。
    var isReady: Bool { get }
    /// 等到变了、等久了都会回来。返回变了没有，和下次再问之前要歇多久。
    func listen() async throws -> (hasChanged: Bool, pause: TimeInterval)
}

/// 对面让歇一会儿的时候，整处来源都不再问：接着问的也算次数，只会歇得更久。
final class Breather: @unchecked Sendable {
    private static let first: Double = 5
    private static let longest: Double = 300
    private static let limit: Double = 6 * 3_600

    private static let epoch = ContinuousClock.now

    private let name: String
    private let gate = NSLock()
    private var until: Double = 0
    private var times = 0
    /// 只往前走的钟（秒）：人把设备的时间往回拨，不能跟着多歇。从 1 秒起算，和 `until == 0` 区分开。
    var clock: @Sendable () -> Double

    init(_ name: String, clock: (@Sendable () -> Double)? = nil) {
        self.name = name
        self.clock = clock ?? { 1 + (ContinuousClock.now - Self.epoch).seconds }
    }

    /// 还在歇着的，一个字节都不往外送。
    func check() throws {
        try gate.withLock {
            let left = until - clock()
            if left > 0 { throw busy(left) }
        }
    }

    /// 对面说太快了。`told` 是它说歇几秒。
    func take(_ told: TimeInterval?) -> Trouble {
        gate.withLock {
            let now = clock()
            let isResting = until > now
            if !isResting {
                times = until > 0 && (now - until) <= Self.longest ? times + 1 : 1
            }
            if told != nil || !isResting {
                let raw = told ?? min(Self.first * pow(2, Double(min(times, 10) - 1)), Self.longest)
                let wait = min(max(raw, 1), Self.limit)
                until = max(until, now + wait)
            }
            return busy(max(0, until - now))
        }
    }

    private func busy(_ wait: TimeInterval) -> Trouble {
        Trouble(.busy, "\(name) 让歇一会儿，过 \(Int(ceil(wait))) 秒再试", wait: wait)
    }
}

/// 和一家网盘说话：带上令牌，不认了换一次再问；让歇就歇。
final class Caller: @unchecked Sendable {
    private let name: String
    private let service: String
    private let key: Key
    private let transport: any Transport
    private let hosts: Set<String>
    private let gate = NSLock()
    var breather: Breather
    /// 单位的盘在哪一台 SharePoint 上。问不出来的是空的。只有 OneDrive 有。
    var homeFinder: (@Sendable () async throws -> String?)?
    /// 那一家的 SharePoint 都叫这个结尾。
    var family: String = ""
    /// 刚换来，头一次用就被退回来的那一张。
    private var spurned: String?
    /// 问到过的，不用再问。
    private var cachedHome: String?

    init(_ name: String, service: String, key: Key, transport: any Transport, hosts: [String]) {
        self.name = name
        self.service = service
        self.key = key
        self.transport = transport
        self.hosts = Set(hosts.map { $0.lowercased() })
        self.breather = Breather(name)
    }

    /// 带着令牌问。
    func ask(_ request: HTTPRequest, isFollowing: Bool = true) async throws -> HTTPReply {
        try breather.check()
        guard key.serviceID == service else { throw Tokens.elsewhere }
        guard isOurs(request.url) else {
            throw Trouble(.badServer, "\(name) 给的地址指到别处去了，没有跟过去")
        }
        let secret = try await key.ready()
        var reply = try await go(request, secret: secret, isFollowing: isFollowing)
        if reply.status == 401, let fresh = try await key.again(secret) {
            reply = try await go(request, secret: fresh, isFollowing: isFollowing)
        }
        if reply.status == 401 { throw key.rejected }
        return try heard(reply)
    }

    private func go(_ request: HTTPRequest, secret: String, isFollowing: Bool) async throws -> HTTPReply {
        if !isFollowing { return try await transport.send(Self.signed(request, secret)) }
        guard var components = URLComponents(url: request.url, resolvingAgainstBaseURL: true) else {
            throw CloudJSON.broken
        }
        (components.path, components.query, components.fragment) = ("", nil, nil)
        guard let authority = components.url else { throw CloudJSON.broken }
        let server = Server(home: authority, transport: transport) { req in
            req.headers["Authorization"] = "Bearer \(secret)"
        }
        return try await server.send(request)
    }

    private static func signed(_ request: HTTPRequest, _ secret: String?) -> HTTPRequest {
        guard let secret else { return request }
        var out = request
        for existing in out.headers.keys where existing.lowercased() == "authorization" {
            out.headers.removeValue(forKey: existing)
        }
        out.headers["Authorization"] = "Bearer \(secret)"
        return out
    }

    /// 取内容：有的直接给，有的转到接口自己的地址（照带令牌），有的转到自己就是凭据的地址，单位的转到那台 SharePoint。
    func fetch(_ initial: HTTPRequest) async throws -> HTTPReply {
        var ask = initial
        ask.headers["Accept-Encoding"] = "identity"
        for _ in 0..<6 {
            let ours = isOurs(ask.url)
            let reply = ours ? try await self.ask(ask, isFollowing: false) : try await bare(ask)
            if reply.status == 401, !ours {
                throw Refused.no(Trouble(.badServer, "\(ask.url.host(percentEncoded: false) ?? "对面") 不让取，下次再试"))
            }
            guard [301, 302, 303, 307, 308].contains(reply.status), let to = reply.headers["location"] else {
                return reply
            }
            let next: URL? = if to.contains("://") {
                percentExact(to)
            } else {
                (URL(string: to, relativeTo: ask.url)?.absoluteURL).flatMap { percentExact($0.absoluteString) }
            }
            guard let resolved = next else { throw CloudJSON.broken }
            ask.url = resolved
        }
        throw Trouble(.badServer, "服务器让来回转个不停")
    }

    /// 不带令牌的：上传、下载的地址本身就是凭据，带了反而不认。单位的盘以后不给这种地址，要带那台 SharePoint 自己的令牌。
    func bare(_ request: HTTPRequest) async throws -> HTTPReply {
        try breather.check()
        guard request.url.scheme?.lowercased() == "https" else {
            throw Trouble(.badServer, "\(name) 给的地址不加密，没有跟过去")
        }
        let hostLower = request.url.host(percentEncoded: false)?.lowercased() ?? ""
        let query = request.url.query(percentEncoded: true) ?? ""
        let isKnown = isSite(request.url)
            && key.host?.lowercased() == hostLower
            && query.range(of: "tempauth=", options: .caseInsensitive) == nil
        let secret = isKnown ? try await key.forHost(key.host!, refused: nil) : nil
        var reply = try await transport.send(Self.signed(request, secret))
        if reply.status == 401, try await isHome(request.url) {
            if let secret, gate.withLock({ spurned == secret }) { throw Tokens.barred }
            guard let fresh = try await key.forHost(hostLower, refused: secret) else { return try heard(reply) }
            reply = try await transport.send(Self.signed(request, fresh))
            gate.withLock { spurned = reply.status == 401 ? fresh : nil }
        } else if secret != nil, reply.status != 401 {
            gate.withLock { spurned = nil }
        }
        return try heard(reply)
    }

    /// 样子像那一家的 SharePoint。
    private func isSite(_ url: URL) -> Bool {
        guard !family.isEmpty,
              url.scheme?.lowercased() == "https",
              url.port == nil || url.port == 443,
              url.user(percentEncoded: true) == nil,
              url.password(percentEncoded: true) == nil,
              let host = url.host(percentEncoded: false)?.lowercased(),
              host.count > family.count,
              host.hasSuffix(family.lowercased())
        else { return false }
        return true
    }

    /// 就是这个账号的盘在的那一台。光看名字像不行：别的单位的也是这个结尾。
    private func isHome(_ url: URL) async throws -> Bool {
        guard isSite(url), let homeFinder else { return false }
        let known = gate.withLock { cachedHome }
        let target: String?
        if let known {
            target = known
        } else {
            let fetched = try await homeFinder()
            if let fetched { gate.withLock { cachedHome = fetched } }
            target = fetched
        }
        guard let target, let host = url.host(percentEncoded: false) else { return false }
        return host.lowercased() == target.lowercased()
    }

    func isOurs(_ url: URL) -> Bool {
        guard url.scheme?.lowercased() == "https",
              url.port == nil || url.port == 443,
              url.user(percentEncoded: true) == nil,
              url.password(percentEncoded: true) == nil,
              let host = url.host(percentEncoded: false)?.lowercased()
        else { return false }
        return hosts.contains(host)
    }

    private func heard(_ reply: HTTPReply) throws -> HTTPReply {
        if reply.status == 429 || reply.status == 503 {
            throw breather.take(Self.told(reply))
        }
        return reply
    }

    /// 对面换了一种说法让歇一会儿。
    func rest() -> Trouble { breather.take(nil) }

    /// 断了、对面出了岔子，隔一会儿再试同一片，一次比一次久。
    static func pause(_ times: Int) async throws {
        try await Task.sleep(for: .milliseconds(100 << min(times, 6)))
    }

    /// 让歇多久，没说的是空的。有的写秒数，有的写时刻，有的写在正文里。
    private static func told(_ reply: HTTPReply) -> TimeInterval? {
        if let text = reply.headers["retry-after"]?.trimmingCharacters(in: .whitespaces) {
            if let seconds = Double(text), seconds.isFinite, !text.contains("-") || text.hasPrefix("-") {
                // 只认纯数字秒（如 "15" 或 "1.5"），不把日期前缀当成数。
                if text.allSatisfy({ $0.isASCII && ($0.isNumber || $0 == ".") }) {
                    return min(seconds, 1_000_000)
                }
            }
            if let date = HTTPDate.read(text) {
                return date.timeIntervalSince(reply.date)
            }
        }
        if let said = CloudJSON.maybe(reply.body)?.get("error")?.double("retry_after") {
            return min(max(said, 0), 1_000_000)
        }
        return nil
    }
}
