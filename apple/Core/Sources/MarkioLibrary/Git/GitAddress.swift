import Foundation

/// 粘贴来的一个仓库：网页的地址、`git@` 开头的，都换成走 https 的那一种。
public struct GitAddress: Equatable, Sendable, CustomStringConvertible {
    public var address: String
    /// 地址里写明了的分支和文件夹，没写是空的。
    public var branch = ""
    public var folder = ""
    public var user = ""
    /// 写在地址里的密码。不能留在地址上，单独交给钥匙串。
    public var token = ""

    public var description: String { address }

    /// 看不懂就是空的。
    public init?(_ text: String) {
        var text = text.trimmingCharacters(in: .whitespacesAndNewlines)
        if !text.contains("://") {
            let colon = text.firstIndex(of: ":"), slash = text.firstIndex(of: "/")
            if let colon, colon > text.startIndex, slash.map({ $0 > colon }) ?? true, text[..<colon].contains("@") {
                // 没有协议的 git@主机:路径。
                text = "ssh://\(text[..<colon])/\(text[text.index(after: colon)...].drop { $0 == "/" })"
            } else { text = "https://" + text }
        }
        guard let mark = text.range(of: "://") else { return nil }
        let scheme = text[..<mark.lowerBound].lowercased(), isWeb = scheme == "http" || scheme == "https"
        guard isWeb || scheme == "ssh" || scheme == "git" else { return nil }
        var rest = text[mark.upperBound...]
        if let end = rest.firstIndex(where: { "?#".contains($0) }) { rest = rest[..<end] }
        let front = rest.prefix { $0 != "/" }, path = rest.dropFirst(front.count)
        let at = front.lastIndex(of: "@"), who = at.map { front[..<$0] } ?? "", host = at.map { front[front.index(after: $0)...] } ?? front
        // 随便写的几个字也能当主机名，要像个地址才认。
        guard host.allSatisfy({ $0.isLetter || $0.isNumber || ".-:[]_".contains($0) }), host.contains(".") || host.contains("[") || host == "localhost" || host.hasPrefix("localhost:") else { return nil }

        var parts = path.split(separator: "/").map { Self.plain(String($0)) }
        if isWeb { (branch, folder) = Self.rest(&parts) }
        guard !parts.isEmpty else { return nil }
        var own = parts.map(encoded).joined(separator: "/")
        // Azure 的仓库不带这个尾巴，加上反而找不到。
        if !own.lowercased().hasSuffix(".git"), !parts.contains("_git") { own += ".git" }
        let name = String(host).lowercased()
        address = isWeb ? "\(scheme)://\(Self.usual(name, scheme))/\(own)" : "https://\(name.split(separator: ":").first ?? "")/\(own)"
        if isWeb, !who.isEmpty {
            let own = who.split(separator: ":", maxSplits: 1, omittingEmptySubsequences: false)
            let (name, key) = (Self.plain(String(own[0])), own.count > 1 ? Self.plain(String(own[1])) : "")
            // 有的写法把令牌放在账号那一格，后面空着，或者跟着这几个字。账号要写进名单和提交里，令牌不能当账号。
            let isBare = key.isEmpty || key == "x-oauth-basic"
            if key == "x-oauth-basic" || Self.isToken(name) { token = isBare ? name : key } else { (user, token) = (name, key) }
        }
        guard URL(string: address) != nil else { return nil }
    }

    /// 看着是令牌，不是人的名字：几家的开头是定好的，别的是很长一串字母和数字。
    static func isToken(_ name: String) -> Bool {
        if ["ghp_", "gho_", "ghu_", "ghs_", "ghr_", "github_pat_", "glpat-", "gloas-", "ATATT", "ATCTT", "ATBB"].contains(where: name.hasPrefix) { return true }
        return name.utf8.count >= 32 && name.utf8.contains { 48...57 ~= $0 } && name.utf8.allSatisfy { 48...57 ~= $0 || 65...90 ~= $0 || 97...122 ~= $0 }
    }

    /// 平常的端口不用写。
    private static func usual(_ host: String, _ scheme: String) -> String {
        let tail = scheme == "https" ? ":443" : ":80"
        return host.hasSuffix(tail) ? String(host.dropLast(tail.count)) : host
    }

    private static func plain(_ text: String) -> String { text.removingPercentEncoding ?? text }

    /// 仓库后面写着哪条分支、哪个文件夹的，拿下来。各家写法不同。
    private static func rest(_ parts: inout [String]) -> (branch: String, folder: String) {
        var (mark, skip) = (-1, 0)
        if let dash = parts.firstIndex(of: "-"), dash > 1 { (mark, skip) = (dash, 2) } else if let word = parts.indices.dropFirst(2).first(where: { ["tree", "blob", "src"].contains(parts[$0]) }) {
            (mark, skip) = (word, parts[word] == "src" && word + 1 < parts.count && parts[word + 1] == "branch" ? 2 : 1)
        }
        guard mark >= 0 else { return ("", "") }
        var rest = Array(parts.dropFirst(mark + skip))
        // 指着一个文件的，要的是它所在的文件夹。
        if parts[mark..<min(parts.count, mark + skip)].contains("blob"), rest.count > 1 { rest.removeLast() }
        parts.removeSubrange(mark...)
        return rest.isEmpty ? ("", "") : (rest[0], rest.dropFirst().joined(separator: "/"))
    }

    var host: String { URL(string: address)?.host()?.lowercased() ?? "" }

    /// 这个仓库在哪里新建令牌。认不出是哪一家就是空的。
    public var tokenPage: URL? {
        let page: String? = switch host {
        case "github.com": "https://github.com/settings/personal-access-tokens/new"
        case "gitlab.com": "https://gitlab.com/-/user_settings/personal_access_tokens"
        case "gitee.com": "https://gitee.com/profile/personal_access_tokens/new"
        case "bitbucket.org": "https://id.atlassian.com/manage-profile/security/api-tokens"
        case "codeberg.org": "https://codeberg.org/user/settings/applications"
        default: nil
        }
        return page.flatMap(URL.init)
    }

    /// 账号名写什么。各家认的不一样，没填的照这个来。`isGrant` 是登录换来的令牌。
    static func user(for host: String, _ user: String, isGrant: Bool) -> String {
        switch host.lowercased() {
        case "github.com" where isGrant || user.isEmpty: "x-access-token"
        case "gitlab.com" where isGrant || user.isEmpty: "oauth2"
        case "bitbucket.org" where user.isEmpty: "x-bitbucket-api-token-auth"
        default: user.isEmpty ? "git" : user
        }
    }

    // MARK: 搬家

    /// 打招呼的地址末尾这一段。
    static let tail = "/info/refs"

    /// 连 `from` 的时候让转到 `to`：跟不跟过去，跟过去以后密码能不能带。
    static func hop(_ from: URL, _ to: URL) -> (follows: Bool, keepsKey: Bool) {
        // 去的不是一个仓库，多半是登录页。从加密的退到不加密的也不去。
        guard let new = to.scheme?.lowercased(), ["http", "https"].contains(new), from.scheme?.lowercased() != "https" || new == "https",
              to.path(percentEncoded: true).hasSuffix(tail)
        else { return (false, false) }
        return (true, isSame(from, to))
    }

    /// 算不算同一处。换了主机、换了端口的都不算，从不加密的升到加密的算。
    static func isSame(_ from: URL, _ to: URL) -> Bool {
        guard let old = from.scheme?.lowercased(), let new = to.scheme?.lowercased(), old != "https" || new == "https", to.host()?.lowercased() == from.host()?.lowercased() else { return false }
        return old == new ? port(from) == port(to) : port(to) == 443
    }

    private static func port(_ url: URL) -> Int { url.port ?? (url.scheme?.lowercased() == "https" ? 443 : 80) }
}

/// 提交时说的那一句。
enum GitMessage {
    static func of(put: [String], new: [String], gone: [String]) -> String {
        let count = put.count + new.count + gone.count
        guard count == 1 else { return "更新 \(count) 个文件" }
        let (what, path) = put.first.map { ("更新", $0) } ?? new.first.map { ("新建", $0) } ?? ("删除", gone[0])
        return "\(what) \(Paths.isDoc(path) ? Paths.stem(path) : Paths.name(path))"
    }
}
