import Foundation

/// 自己的服务端：一有变化马上知道，只去看变了的那几夹。写法在 `docs/v2/服务端接口.md` 第 7 节。
extension WebDAV: Listening, Browsing {
    private static let door = "dav"
    /// 一次最多挂这么久，短于常见代理的一分钟。
    private static let longestWait = 50
    /// 对面会说哪里变了的，隔这么久还是全看一遍：直接在那台机器上改的它不说。
    static let wholeInterval: Duration = .seconds(300)

    static func postOf(_ home: URL) -> (site: String, below: String)? {
        guard let scheme = home.scheme?.lowercased(), scheme == "http" || scheme == "https",
              let host = home.host, !host.isEmpty
        else { return nil }
        let parts = home.path.split(separator: "/", omittingEmptySubsequences: true).map(String.init)
        guard parts.first == door else { return nil }
        let formattedHost = host.contains(":") && !host.hasPrefix("[") ? "[\(host)]" : host
        let port = home.port.map { ":\($0)" } ?? ""
        let site = "\(scheme)://\(formattedHost)\(port)"
        let below = parts.dropFirst().map { $0.removingPercentEncoding ?? $0 }.joined(separator: "/")
        return (site, below)
    }

    /// 照地址看，会不会是自己的服务端。是不是要问了才知道。
    package static func mayListen(_ address: URL) -> Bool {
        postOf(address) != nil
    }

    package static func mayListen(_ address: String) -> Bool {
        guard let url = URL(string: address.trimmingCharacters(in: .whitespacesAndNewlines)) else { return false }
        return mayListen(url)
    }

    var isDeaf: Bool { post == nil || news.withLock { deaf } }

    var isReady: Bool { !isDeaf }

    func listen() async throws -> (hasChanged: Bool, pause: TimeInterval) {
        guard let (site, below) = post, !isDeaf else { return (false, 0) }
        let since = news.withLock { mark }
        let reply: HTTPReply
        do {
            let encodedSince = encoded(since).replacingOccurrences(of: "/", with: "%2F")
            let wait = since.isEmpty ? 0 : Self.longestWait
            guard let url = URL(string: "\(site)/api/v1/changes?since=\(encodedSince)&wait=\(wait)") else {
                news.withLock { (deaf, hearing) = (true, false) }
                return (false, 0)
            }
            var request = HTTPRequest(method: "GET", url: url, headers: named(["Accept": "application/json"]))
            request.patience = TimeInterval(Self.longestWait + 20)
            let first = try await server.send(request)
            reply = login.learn(first) ? try await server.send(request) : first
        } catch {
            news.withLock { hearing = false }
            throw error
        }
        let said = reply.status == 200 ? News.of(reply.body) : nil
        if reply.status == 404 || reply.status == 405 || reply.status == 501 || (200..<400 ~= reply.status && said == nil) {
            news.withLock { (deaf, hearing) = (true, false) }
            return (false, 0)
        }
        guard let said else {
            news.withLock { hearing = false }
            let err = reply.refusal("等着对面说变了")
            throw (err as? Refused)?.trouble ?? err
        }
        return news.withLock {
            var isOurs = said.all
            if said.all { voidLocked() }
            for path in said.paths {
                if !below.isEmpty, Paths.isInside(below, path) {
                    voidLocked()
                    isOurs = true
                } else if below.isEmpty || Paths.isInside(path, below) || Paths.same(path, below) {
                    let rel = below.isEmpty ? path : (Paths.same(path, below) ? "" : String(path.dropFirst(below.count + 1)))
                    told += 1
                    stale[rel] = told
                    isOurs = true
                }
            }
            mark = said.mark
            hearing = true
            return (isOurs, 0)
        }
    }

    func named(_ headers: [String: String]) -> [String: String] {
        if isDeaf { return headers }
        var all = headers
        all["Markio-Client"] = me
        return all
    }

    /// 下一趟全看一遍：人点了“现在同步”。
    func lookWhole() {
        news.withLock { voidLocked() }
    }

    private func voidLocked() {
        levels = nil
        epoch += 1
    }

    /// 自己写过、碰了壁的那一处，手上的样子不算数了。
    func stir(_ path: String) {
        news.withLock {
            told += 1
            stale[path] = told
        }
    }

    /// 做一件会动对面的事。做成做不成，那一夹下一趟都要重新看。
    func stirring<T>(_ path: String, _ work: () async throws -> T) async throws -> T {
        defer { stir(path) }
        return try await work()
    }

    private struct News {
        var mark: String
        var all: Bool
        var paths: [String]

        static func of(_ body: Data) -> News? {
            guard let raw = try? JSONSerialization.jsonObject(with: body) as? [String: Any],
                  let mark = raw["mark"] as? String
            else { return nil }
            let all = (raw["all"] as? Bool) == true
            let paths = (raw["paths"] as? [Any] ?? [])
                .compactMap { $0 as? String }
                .map { $0.trimmingCharacters(in: CharacterSet(charactersIn: "/")).precomposedStringWithCanonicalMapping }
                .filter { !$0.isEmpty }
            return News(mark: mark, all: all, paths: paths)
        }
    }

    // MARK: 连上之前挑文件夹

    func folders() async throws -> [CloudFolder] {
        let top = try await level("")
        return top.folders.sorted(by: Paths.precedes).map { CloudFolder(name: $0, origin: inside($0)) }
    }

    func makeFolder(_ name: String) async throws -> CloudFolder {
        if name.isEmpty || name.contains("/") || (try? Paths.check(name)) == nil {
            throw Trouble(.invalidName, name.isEmpty ? "要有个名字" : "“\(name)”不能当文件夹的名字")
        }
        let top = try await level("")
        if top.folders.contains(where: { Paths.same($0, name) }) {
            throw Trouble(.exists, "已经有“\(name)”了")
        }
        let reply = try await send("MKCOL", url(name, isFolder: true))
        if reply.status == 405 { throw Trouble(.exists, "已经有“\(name)”了") }
        guard reply.isDone else { throw reply.refusal("新建文件夹“\(name)”") }
        return CloudFolder(name: name, origin: inside(name))
    }

    private func inside(_ name: String) -> Place.Origin {
        let next = URL(string: home.absoluteString + encoded(name) + "/") ?? home.appending(path: name, directoryHint: .isDirectory)
        if let peer = peerTemplate {
            return .peer(Place.Peer(address: next, spki: peer.spki, device: peer.device))
        }
        return .webdav(address: next, user: user)
    }
}
