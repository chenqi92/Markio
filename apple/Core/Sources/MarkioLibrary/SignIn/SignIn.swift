import Foundation

/// 在网页上登录的那个窗口。测试时换成一个假的。
public protocol WebDoor: Sendable {
    /// 打开 `page`，等它回到 `scheme` 开头的地址，返回那个地址。人关掉了的报 `cancelled`。
    func open(_ page: URL, backTo scheme: String) async throws -> URL
}

/// 登录：打开网页、等人点同意、换回令牌。
struct SignIn: Sendable {
    let transport: any Transport
    var now: @Sendable () -> Date = { .now }
    var rest: @Sendable (_ seconds: Int) async throws -> Void = { try await Task.sleep(for: .seconds($0)) }

    private var time: Int { Int(now().timeIntervalSince1970) }

    /// 名单里的编号空着的，要人填自己的。
    private static func app(_ service: Service, _ app: String?) throws -> String {
        let id = service.app.isEmpty ? app?.trimmingCharacters(in: .whitespacesAndNewlines) ?? "" : service.app
        guard !id.isEmpty else { throw Trouble(.badCredentials, "还没有填 \(service.name) 的应用编号") }
        return id
    }

    func browser(_ service: Service, _ app: String?, _ door: any WebDoor) async throws -> Grant {
        let id = try Self.app(service, app), verifier = Tokens.random(), state = Tokens.random()
        guard let back = service.back(id), let scheme = back.split(separator: ":").first,
              let page = Tokens.page(service, id, back: back, verifier: verifier, state: state)
        else { throw Trouble(.other, "\(service.name) 不能在网页上登录") }
        let url = try await door.open(page, backTo: String(scheme))
        if Tokens.isImplicit(service) {
            guard let grant = try Tokens.implicit(url.absoluteString, back: back, state: state, at: time, service.id, id) else {
                throw Trouble(.other, "网页带回来的不是这一次登录，重新来一次")
            }
            return grant
        }
        guard let code = try Tokens.code(url.absoluteString, back: back, state: state) else { throw Trouble(.other, "网页带回来的不是这一次登录，重新来一次") }
        // 授权码只认一次。人这时候走开了，换令牌也要换完。
        let body = try await ask(service.token, Tokens.exchange(id, code: code, back: back, verifier: verifier))
        return try Tokens.read(body, at: time, service.id, id)
    }

    /// 要几位字来。
    func code(_ service: Service, _ app: String?) async throws -> DeviceCode {
        let id = try Self.app(service, app)
        guard let address = service.device else { throw Trouble(.other, "\(service.name) 不能这样登录") }
        let body = try await ask(address, Tokens.form([("client_id", id)] + (service.scope.isEmpty ? [] : [("scope", service.scope)])))
        return try Tokens.device(body, service, id, now())
    }

    /// 等人在网页上填好。
    func wait(_ code: DeviceCode) async throws -> Grant {
        let form = Tokens.form([("client_id", code.app), ("device_code", code.code), ("grant_type", "urn:ietf:params:oauth:grant-type:device_code")])
        var pause = code.interval
        while true {
            try await rest(pause)
            if now().timeIntervalSince(code.until) >= 0 { throw Tokens.late }
            let body: Data
            do { body = try await ask(code.service.token, form) } catch let trouble as Trouble where trouble.isAway || trouble.code == .badServer {
                // 断一下网不要紧，这几位字还没过期。
                continue
            }
            guard let next = try Tokens.pause(body, pause) else { return try Tokens.read(body, at: time, code.service.id, code.app) }
            pause = next
        }
    }

    /// 拿续期令牌换一套新的。`host` 是只要这一台 SharePoint 的，空的是换接口用的。
    func renew(_ old: Grant, host: String? = nil) async throws -> Grant {
        guard let service = Services.find(old.serviceID), let refresh = old.inside.refresh else { throw Tokens.expired() }
        let scope: String? = if let host {
            Tokens.site(host)
        } else if service.id == "onedrive" || service.id == Services.china.id {
            service.scope
        } else {
            nil
        }
        let body = try await ask(service.token, Tokens.refresh(old.inside.app, refresh, scope: scope))
        let at = time
        if let host { return try Tokens.site(body, at: at, host, old) }
        return try Tokens.read(body, at: at, service.id, old.inside.app, before: old)
    }

    private func ask(_ address: String, _ form: String) async throws -> Data {
        guard let url = URL(string: address) else { throw Trouble(.badServer, "登录的地址写得不对") }
        let headers = ["Accept": "application/json", "Content-Type": "application/x-www-form-urlencoded", "Accept-Encoding": "identity"]
        // 不跟着跳转：表单里有续期令牌，只能给说好的那一家。
        var request = HTTPRequest(method: "POST", url: url, headers: headers, body: Data(form.utf8))
        request.most = 1 << 20
        let reply = try await transport.send(request)
        switch reply.status {
        case 429: throw Trouble(.offline, "问得太勤，登录的服务器让歇一会儿")
        case 500..., 300..<400, 404: throw Trouble(.badServer, "登录的服务器出错了（\(reply.status)）")
        default: return reply.body
        }
    }
}
