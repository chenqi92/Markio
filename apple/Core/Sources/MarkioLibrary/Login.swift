import Foundation
#if canImport(CryptoKit)
import CryptoKit
#endif

/// WebDAV 的账号密码怎么递过去。
///
/// 走 https 的直接给，少跑一趟。明文的先问对面要哪一种：会摘要认证的就不把密码原样发出去。
final class Login: @unchecked Sendable {
    private let user: String, password: String
    private let lock = NSLock()
    private var digest: [String: String]?
    private var sendsBasic: Bool
    private var count = 0

    init(user: String, password: String, isEncrypted: Bool) {
        (self.user, self.password, sendsBasic) = (user, password, isEncrypted)
    }

    func sign(_ request: inout HTTPRequest) {
        guard !user.isEmpty || !password.isEmpty else { return }
        if let header = lock.withLock({ header(request) }) { request.headers["Authorization"] = header }
    }

    /// 被拦下来以后看看对面要什么。换了一种给法、值得再试一次时是真。
    func learn(_ reply: HTTPReply) -> Bool {
        guard reply.status == 401, let asks = reply.headers["www-authenticate"] else { return false }
        return lock.withLock {
            #if canImport(CryptoKit)
            if let start = asks.range(of: "digest ", options: .caseInsensitive) {
                let fields = Self.fields(asks[start.upperBound...])
                let isNew = digest?["nonce"] != fields["nonce"]
                (digest, count) = (fields, 0)
                return isNew
            }
            #endif
            guard asks.range(of: "basic", options: .caseInsensitive) != nil, !sendsBasic else { return false }
            sendsBasic = true
            return true
        }
    }

    private func header(_ request: HTTPRequest) -> String? {
        #if canImport(CryptoKit)
        if let digest { return answer(digest, request) }
        #endif
        return sendsBasic ? "Basic " + Data("\(user):\(password)".utf8).base64EncodedString() : nil
    }

    #if canImport(CryptoKit)
    private func answer(_ ask: [String: String], _ request: HTTPRequest) -> String {
        let hash = { (text: String) -> String in
            ask["algorithm"]?.uppercased().hasPrefix("SHA-256") == true
                ? Digest.hex(Data(text.utf8)) : Digest.hex(Array(Insecure.MD5.hash(data: Data(text.utf8))))
        }
        count += 1
        let (realm, nonce) = (ask["realm"] ?? "", ask["nonce"] ?? "")
        let parts = URLComponents(url: request.url, resolvingAgainstBaseURL: true)
        let target = (parts?.percentEncodedPath ?? "/") + (parts?.percentEncodedQuery.map { "?" + $0 } ?? "")
        let (turn, own) = (String(format: "%08x", count), UUID().uuidString)
        var secret = hash("\(user):\(realm):\(password)")
        if ask["algorithm"]?.lowercased().hasSuffix("-sess") == true { secret = hash("\(secret):\(nonce):\(own)") }
        let what = hash("\(request.method):\(target)")
        let hasQuality = ask["qop"]?.contains("auth") == true
        let response = hash(hasQuality ? "\(secret):\(nonce):\(turn):\(own):auth:\(what)" : "\(secret):\(nonce):\(what)")
        var out = "Digest username=\"\(user)\", realm=\"\(realm)\", nonce=\"\(nonce)\", uri=\"\(target)\", response=\"\(response)\""
        if hasQuality { out += ", qop=auth, nc=\(turn), cnonce=\"\(own)\"" }
        if let algorithm = ask["algorithm"] { out += ", algorithm=\(algorithm)" }
        if let opaque = ask["opaque"] { out += ", opaque=\"\(opaque)\"" }
        return out
    }

    /// `realm="…", nonce="…", qop="auth,auth-int"`，引号里可以有逗号。
    private static func fields(_ text: Substring) -> [String: String] {
        var out = [String: String]()
        for match in text.matches(of: /([A-Za-z]+)\s*=\s*(?:"([^"]*)"|([^\s,]+))/) {
            out[match.1.lowercased(), default: String(match.2 ?? match.3 ?? "")] += ""
        }
        return out
    }
    #endif
}
