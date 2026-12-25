import Foundation

/// 登录，和看一眼仓库。连接页上要做的都在这里，换来的 `Grant.secret` 当密码交给 `survey`、`addRemote`、`reconnect`。
extension Library {
    private nonisolated var office: SignIn { SignIn(transport: transport) }

    /// 在网页上登录。`app` 是人自己登记的应用编号，名单里有的不用填。
    public nonisolated func signIn(_ service: Service, app: String? = nil, door: any WebDoor) async throws -> Grant { try await office.browser(service, app, door) }

    /// 要几位字来，给人看着到网页上去填。
    public nonisolated func askCode(_ service: Service, app: String? = nil) async throws -> DeviceCode { try await office.code(service, app) }

    /// 等人在网页上填好。取消就不等了。
    public nonisolated func signIn(_ code: DeviceCode) async throws -> Grant { try await office.wait(code) }

    /// 连接之前看一眼：有哪些分支、哪些文件夹。补全了的地址在 `origin` 里，接着拿它去连。
    public func survey(_ repo: Place.Git, secret: String) async throws -> GitRepo {
        do { return try await GitRemote(repo, key(for: secret), transport).survey() } catch let refused as Refused { throw refused.trouble }
    }

    /// 同一次登录只有一个在用：看仓库、连上、两处来源用同一份的，都是它。令牌换一次旧的就作废，各换各的，先换的那一份就丢了。
    func key(for secret: String) -> Key {
        let fresh = Key(secret, office)
        guard fresh.isGrant else { return fresh }
        if let ready = keys[secret] ?? keys.values.first(where: { $0.secret == secret }) { return ready }
        keys[secret] = fresh
        return fresh
    }

    /// 这一处正用着的。没有存着密码就是空的。
    func key(of place: Place.ID) throws -> Key? {
        if let ready = sites[place]?.key { return ready }
        guard let secret = try secrets.secret(for: Self.secretName(place)) else { return nil }
        let key = key(for: secret)
        try key.keep(in: secrets, Self.secretName(place), saved: secret)
        sites[place]?.key = key
        share(key, secret)
        return key
    }

    /// 同一次登录还连着别处的，现在就一起登记。令牌一换，那几处存着的也作废了：等不到轮到它们，应用就可能被收走。
    func share(_ key: Key, _ secret: String) {
        guard key.isGrant else { return }
        for place in places where place.origin.takesGrant && sites[place.id]?.key == nil {
            let name = Self.secretName(place.id)
            guard (try? secrets.secret(for: name)) == secret, (try? key.keep(in: secrets, name, saved: secret)) != nil else { continue }
            sites[place.id]?.key = key
        }
    }
}

extension Duration {
    var seconds: TimeInterval { TimeInterval(components.seconds) + TimeInterval(components.attoseconds) / 1e18 }
}
