import Foundation

/// 递给对面的凭据：人填的密码，或者会过期的令牌。同一次登录只有这一个，所以同时只有一个人在换。
final class Key: @unchecked Sendable, CustomStringConvertible, CustomReflectable {
    private let lock = NSLock()
    private let typed: String
    private let signIn: SignIn
    private var grant: Grant?
    private var renewing: Task<String, any Error>?
    /// 换到了新的，还没存进钥匙串。旧的已经作废，丢了就要重新登录，所以先留着，存好才用。
    private var isUnsaved = false
    /// 换到了新的，存到哪几处去。还没定下是哪一处来源的时候没有。
    private var homes: [String: any SecretStore] = [:]

    init(_ secret: String, _ signIn: SignIn) { (typed, grant, self.signIn) = (secret, Grant(secret: secret), signIn) }

    var description: String { "凭据" }
    var customMirror: Mirror { Mirror(self, children: [:]) }

    /// 登录的是哪一家。人自己填的是空的。
    var serviceID: String? { lock.withLock { grant?.serviceID } }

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
    func ready() async throws -> String {
        let (now, spare, turn) = lock.withLock { () -> (String?, String?, Task<String, any Error>?) in
            guard let inside = grant?.inside else { return (typed, nil, nil) }
            let time = Int(signIn.now().timeIntervalSince1970)
            if renewing == nil, !isUnsaved, !Tokens.isDue(inside.until, at: time) || inside.refresh == nil { return (inside.access, nil, nil) }
            return (nil, !isUnsaved && inside.until.map { $0 > time } == true ? inside.access : nil, join())
        }
        guard let turn else { return now ?? "" }
        do { return try await Self.wait(turn) } catch let trouble as Trouble where trouble.isAway || trouble.code == .badServer {
            // 没换成，旧的还有几分钟，先用着。
            guard let spare else { throw trouble }
            return spare
        }
    }

    /// 对面不认 `refused`：换一次，或者用别人刚换好的。没得换就是空的。
    func again(_ refused: String) async throws -> String? {
        let (now, turn) = lock.withLock { () -> (String?, Task<String, any Error>?) in
            guard let inside = grant?.inside else { return (nil, nil) }
            if renewing == nil, !isUnsaved {
                if inside.access != refused { return (inside.access, nil) }
                if inside.refresh == nil { return (nil, nil) }
            }
            return (nil, join())
        }
        guard let turn else { return now }
        return try await Self.wait(turn)
    }

    /// 正在换的那一次有了结果、新的存好了，最多等 `limit`。没有在换的马上就好。
    func settled(within limit: Duration) async {
        guard let turn = lock.withLock({ renewing }) else { return }
        await withTaskGroup(of: Void.self) { group in
            group.addTask { _ = try? await Self.wait(turn) }
            group.addTask { try? await Task.sleep(for: limit) }
            await group.next()
            group.cancelAll()
        }
    }

    /// 等着的人可以不等了，换的那一趟不停。
    private static func wait(_ turn: Task<String, any Error>) async throws -> String {
        let (answers, tell) = AsyncThrowingStream.makeStream(of: String.self)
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
    private func join() -> Task<String, any Error> {
        if let renewing { return renewing }
        // 开始换了就换到底，等的人走了也不停：对面一换，旧的两个都作废，回音不能丢。
        let turn = Task { try await renew() }
        renewing = turn
        return turn
    }

    private func renew() async throws -> String {
        do {
            if let old = lock.withLock({ isUnsaved ? nil : grant }) {
                let fresh = try await signIn.renew(old)
                lock.withLock { (grant, isUnsaved) = (fresh, true) }
            }
            return try lock.withLock {
                // 先存好再用。
                let secret = grant?.secret ?? typed
                for (name, store) in homes { try store.set(secret, for: name) }
                (isUnsaved, renewing) = (false, nil)
                return grant?.inside.access ?? typed
            }
        } catch {
            lock.withLock { renewing = nil }
            throw error
        }
    }
}
