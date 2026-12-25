import Foundation

/// 登录，和看一眼仓库。连接页上要做的都在这里，换来的 `Grant.secret` 当密码交给 `survey`、`addRemote`、`reconnect`。
extension Library {
    private nonisolated var office: SignIn { SignIn(transport: wires.plain) }

    /// 在网页上登录。`app` 是人自己登记的应用编号，名单里有的不用填。
    public nonisolated func signIn(_ service: Service, app: String? = nil, door: any WebDoor) async throws -> Grant { try await office.browser(service, app, door) }

    /// 要几位字来，给人看着到网页上去填。
    public nonisolated func askCode(_ service: Service, app: String? = nil) async throws -> DeviceCode { try await office.code(service, app) }

    /// 等人在网页上填好。取消就不等了。
    public nonisolated func signIn(_ code: DeviceCode) async throws -> Grant { try await office.wait(code) }

    /// 连接之前看一眼：有哪些分支、哪些文件夹。补全了的地址在 `origin` 里，接着拿它去连。
    public func survey(_ repo: Place.Git, secret: String) async throws -> GitRepo {
        try await briefly(.git(repo), key(for: secret)) { remote in
            guard let git = remote as? GitRemote else { throw Trouble(.badServer, "不是 Git 仓库") }
            return try await git.survey()
        }
    }

    /// 连上之前一层一层点着挑文件夹。挑进下一层时把那一层的 `CloudFolder.origin` 再给过来；挑好了拿它去 `addRemote`。
    public func folders(in origin: Place.Origin, secret: String) async throws -> [CloudFolder] {
        try await browse(origin, key(for: secret)) { try await $0.folders() }
    }

    public func makeFolder(_ name: String, in origin: Place.Origin, secret: String) async throws -> CloudFolder {
        let trimmed = name.trimmingCharacters(in: .whitespacesAndNewlines)
        return try await browse(origin, key(for: secret)) { try await $0.makeFolder(trimmed) }
    }

    /// 已经连着的来源，拿存着的凭据去挑文件夹。
    public func folders(in origin: Place.Origin, place: Place.ID) async throws -> [CloudFolder] {
        try await browse(origin, try keyFor(place)) { try await $0.folders() }
    }

    public func makeFolder(_ name: String, in origin: Place.Origin, place: Place.ID) async throws -> CloudFolder {
        let trimmed = name.trimmingCharacters(in: .whitespacesAndNewlines)
        return try await browse(origin, try keyFor(place)) { try await $0.makeFolder(trimmed) }
    }

    private func keyFor(_ place: Place.ID) throws -> Key {
        guard let about = places.first(where: { $0.id == place }) else { throw Self.unknown }
        if case .peer = about.origin {
            return (try? key(of: place)) ?? key(for: "")
        }
        guard let ready = try key(of: place) else { throw Trouble(.badCredentials, "这台设备上没有“\(about.name)”的密码") }
        return ready
    }

    func briefly<T: Sendable>(_ origin: Place.Origin, _ key: Key, _ work: (any Remote) async throws -> T) async throws -> T {
        let wire = wires.make(origin)
        defer { wires.close(wire) }
        do {
            return try await work(try remote(origin, key, over: wire))
        } catch let refused as Refused {
            throw refused.trouble
        }
    }

    private func browse<T: Sendable>(_ origin: Place.Origin, _ key: Key, _ work: (any Browsing) async throws -> T) async throws -> T {
        try await briefly(origin, key) { remote in
            guard let browser = remote as? any Browsing else {
                throw Trouble(.other, "这种来源不能点着挑文件夹")
            }
            return try await work(browser)
        }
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
