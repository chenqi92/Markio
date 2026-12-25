import Foundation

/// 递给对面的凭据：人填的密码，或者会过期的令牌。同一次登录只有这一个，所以同时只有一个人在换。
final class Key: @unchecked Sendable, CustomStringConvertible, CustomReflectable {
    private let lock = NSLock()
    private let typed: String
    private let signIn: SignIn
    private var grant: Grant?
    private var renewing: (host: String?, task: Task<Bool, any Error>)?
    /// 换到了新的，还没存进钥匙串。旧的已经作废，丢了就要重新登录，所以先留着，存好才用。
    private var isUnsaved = false
    private var unsavedHost: String?
    /// 换到了新的，存到哪几处去。还没定下是哪一处来源的时候没有。
    private var homes: [String: any SecretStore] = [:]

    init(_ secret: String, _ signIn: SignIn) { (typed, grant, self.signIn) = (secret, Grant(secret: secret), signIn) }

    var description: String { "凭据" }
    var customMirror: Mirror { Mirror(self, children: [:]) }

    /// 登录的是哪一家。人自己填的是空的。
    var serviceID: String? { lock.withLock { grant?.serviceID } }

    /// 登录的是谁，对面给的编号。人自己填的、对面没说的是空的。
    var account: String? { lock.withLock { grant?.inside.account } }

    /// 说过不带令牌不行的那台 SharePoint。没有就是空的。
    var host: String? { lock.withLock { grant?.inside.site?.host } }

    var isGrant: Bool { serviceID != nil }

    /// 要存进钥匙串的那一份。
    var secret: String { lock.withLock { grant?.secret ?? typed } }

    /// 不认了以后说什么。
    var rejected: Trouble { isGrant ? Tokens.expired() : Trouble(.badCredentials, "账号或令牌不对") }

    // MARK: 存在哪里

    /// 从现在起，换到了新的就存到这里，现在这一份也存好。`saved` 是那里已经存着的。
    func keep(in store: any SecretStore, _ name: String, saved: String? = nil) throws {
        try lock.withLock {
            let now = grant?.secret ?? typed
            if now != saved { try store.set(now, for: name) }
            homes[name] = store
        }
    }

    /// 断开了、换过密码了。从这以后晚到的回音不会再把新的盖掉。
    func leave(_ name: String) { lock.withLock { _ = homes.removeValue(forKey: name) } }

    // MARK: 用

    /// 这会儿能用的。快到期的先换好。
    func ready() async throws -> String { try await take(host: nil, refused: nil) ?? typed }

    /// 对面不认 `refused`：换一次，或者用别人刚换好的。没得换就是空的。
    func again(_ refused: String) async throws -> String? { try await take(host: nil, refused: refused) }

    /// 只给那一台 SharePoint 用的。没得换就是空的。`host` 要先查过就是这个账号的盘在的那一台。
    func forHost(_ host: String, refused: String?) async throws -> String? { try await take(host: host, refused: refused) }

    private func take(host: String?, refused: String?) async throws -> String? {
        var isDone = false
        while true {
            let (now, spare, turn) = lock.withLock { () -> (String??, String?, (host: String?, task: Task<Bool, any Error>)?) in
                guard let inside = grant?.inside else { return (.some(nil), nil, nil) }
                let time = Int(signIn.now().timeIntervalSince1970)
                let (access, until): (String?, Int?) = if let host {
                    if let site = inside.site, site.host == host { (site.access, site.until) } else { (nil, nil) }
                } else {
                    (inside.access, inside.until)
                }
                if renewing == nil, !isUnsaved {
                    if let access, isDone || (access != refused && !Tokens.isDue(until, at: time)) {
                        return (.some(access), nil, nil)
                    }
                    if inside.refresh == nil {
                        return (.some(refused == nil ? access : nil), nil, nil)
                    }
                }
                let spare = (refused == nil && !isUnsaved && until.map { $0 > time } == true) ? access : nil
                return (nil, spare, join(host))
            }
            if let now { return now }
            guard let turn else { return nil }
            do {
                isDone = try await Self.wait(turn.task) && turn.host == host
            } catch let trouble as Trouble where spare != nil && (trouble.isAway || trouble.code == .badServer) {
                // 没换成，旧的还有几分钟，先用着。
                return spare
            } catch where turn.host != host && !Task.isCancelled {
                // 没换成的是另外那一张，和这里要的没有关系。
                isDone = false
            }
        }
    }

    /// 正在换的那一次有了结果、新的存好了，最多等 `limit`。没有在换的马上就好。
    func settled(within limit: Duration) async {
        guard let turn = lock.withLock({ renewing?.task }) else { return }
        await withTaskGroup(of: Void.self) { group in
            group.addTask { _ = try? await Self.wait(turn) }
            group.addTask { try? await Task.sleep(for: limit) }
            await group.next()
            group.cancelAll()
        }
    }

    /// 等着的人可以不等了，换的那一趟不停。
    private static func wait(_ turn: Task<Bool, any Error>) async throws -> Bool {
        let (answers, tell) = AsyncThrowingStream.makeStream(of: Bool.self)
        let bridge = Task {
            do {
                tell.yield(try await turn.value)
                tell.finish()
            } catch { tell.finish(throwing: error) }
        }
        defer { bridge.cancel() }
        for try await answer in answers { return answer }
        throw CancellationError()
    }

    /// 锁着的时候叫。
    private func join(_ host: String?) -> (host: String?, task: Task<Bool, any Error>) {
        if let renewing { return renewing }
        // 开始换了就换到底，等的人走了也不停：对面一换，旧的两个都作废，回音不能丢。
        let target = isUnsaved ? unsavedHost : host
        let turn = (host: target, task: Task { try await renew(target) })
        renewing = turn
        return turn
    }

    private func renew(_ host: String?) async throws -> Bool {
        do {
            var isFresh = false
            if let old = lock.withLock({ isUnsaved ? nil : grant }) {
                isFresh = true
                let fresh = try await signIn.renew(old, host: host)
                lock.withLock { (grant, isUnsaved, unsavedHost) = (fresh, true, host) }
            }
            return try lock.withLock {
                // 先存好再用。
                let secret = grant?.secret ?? typed
                let flushed = unsavedHost
                for (name, store) in homes { try store.set(secret, for: name) }
                (isUnsaved, unsavedHost, renewing) = (false, nil, nil)
                return isFresh || flushed == host
            }
        } catch {
            lock.withLock { renewing = nil }
            throw error
        }
    }
}
