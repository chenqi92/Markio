import Foundation

/// 常见的几种 WebDAV，地址长什么样各有规矩。填个主机名就补全，连上以后再点着挑文件夹。
public struct DavKind: Hashable, Sendable, Identifiable {
    public let id: String
    public let name: String
    /// 地址是固定的，不用填主机名。
    public let fixed: String?
    /// 密码不是登录密码，要到这一页另外建一个。
    public let passwordPage: URL?
    /// 地址里要写账号名。
    public let needsUser: Bool

    private static let dsm = "synology", nut = "jianguoyun", cloud = "nextcloud", mine = "markio"

    public static let all: [DavKind] = [
        DavKind(id: dsm, name: "群晖"),
        DavKind(id: nut, name: "坚果云", fixed: "https://dav.jianguoyun.com/dav/", passwordPage: URL(string: "https://www.jianguoyun.com/#/account/security")),
        DavKind(id: cloud, name: "Nextcloud", needsUser: true),
        DavKind(id: mine, name: "Markio 服务端"),
        DavKind(id: "other", name: "其他"),
    ]

    public init(id: String, name: String, fixed: String? = nil, passwordPage: URL? = nil, needsUser: Bool = false) {
        (self.id, self.name, self.fixed, self.passwordPage, self.needsUser) = (id, name, fixed, passwordPage, needsUser)
    }

    /// 照填的主机名补全。填的已经是写全了的 WebDAV 地址，就照填的来。
    public func address(_ host: String, user: String = "") throws -> String {
        if let fixed { return fixed }
        let text = host.trimmingCharacters(in: .whitespacesAndNewlines)
        if text.isEmpty { throw Trouble(.badServer, "要填服务器的地址") }
        // QuickConnect 只给群晖自己的应用用，填它连不上，先说清楚。
        if id == Self.dsm, (!text.contains(".") && !text.contains(":")) || text.range(of: "quickconnect", options: .caseInsensitive) != nil {
            throw Trouble(.badServer, "QuickConnect 的地址只能给群晖自己的应用用，这里要填 NAS 的 IP 或者域名")
        }
        let raw = text.contains("://") ? text : "https://\(text)"
        guard let parts = URLComponents(string: raw),
              var scheme = parts.scheme?.lowercased(), scheme == "http" || scheme == "https",
              let rawHost = parts.host, !rawHost.isEmpty,
              parts.user == nil, parts.password == nil
        else {
            throw Trouble(.badServer, "服务器的地址不对，像 nas.example.com 这样")
        }
        let name = rawHost.contains(":") && !rawHost.hasPrefix("[") ? "[\(rawHost)]" : rawHost
        let path = parts.percentEncodedPath.trimmingCharacters(in: CharacterSet(charactersIn: "/"))
        let explicitPort = parts.port
        let isDefault = explicitPort == nil || (scheme == "http" && explicitPort == 80) || (scheme == "https" && explicitPort == 443)
        var port = isDefault ? "" : ":\(explicitPort!)"

        switch id {
        case Self.dsm:
            if isDefault || explicitPort == 5000 || explicitPort == 5001 {
                port = (scheme == "http" || explicitPort == 5000) ? ":5005" : ":5006"
            }
            if port == ":5005" { scheme = "http" }
            return "\(scheme)://\(name)\(port)/\(path.isEmpty ? "" : path + "/")"
        case Self.cloud:
            if let range = path.range(of: "remote.php", options: .caseInsensitive),
               path[range.lowerBound...].range(of: "/files/", options: .caseInsensitive) != nil {
                return "\(scheme)://\(name)\(port)/\(path)/"
            }
            let trimmedUser = user.trimmingCharacters(in: .whitespacesAndNewlines)
            if trimmedUser.isEmpty { throw Trouble(.badServer, "地址里要写账号名，先填账号") }
            let prefixPart: String = if let range = path.range(of: "remote.php", options: .caseInsensitive) {
                String(path[..<range.lowerBound])
            } else {
                String(path.components(separatedBy: "index.php")[0].components(separatedBy: "apps/")[0])
            }
            let home = prefixPart.trimmingCharacters(in: CharacterSet(charactersIn: "/"))
            let encodedUser = encoded(trimmedUser).replacingOccurrences(of: "/", with: "%2F")
            return "\(scheme)://\(name)\(port)/\(home.isEmpty ? "" : home + "/")remote.php/dav/files/\(encodedUser)/"
        case Self.mine:
            let tail = (path.isEmpty || path == "desk") ? "dav" : path
            return "\(scheme)://\(name)\(port)/\(tail)/"
        default:
            return "\(scheme)://\(name)\(port)/\(path.isEmpty ? "" : path + "/")"
        }
    }

    /// 照地址认是哪一种，改地址的时候好先摆上。
    public static func of(_ address: String) -> DavKind {
        let id: String = if let url = URL(string: address), let host = url.host?.lowercased() {
            if host.hasSuffix("jianguoyun.com") {
                nut
            } else if url.port == 5005 || url.port == 5006 {
                dsm
            } else if url.path.range(of: "/remote.php/", options: .caseInsensitive) != nil {
                cloud
            } else {
                "other"
            }
        } else {
            "other"
        }
        return all.first { $0.id == id } ?? all.last!
    }
}

/// 粘贴来的仓库地址是哪一家的。
public struct GitHost: Hashable, Sendable, Identifiable {
    public let id: String
    /// 给人看的名字，自己架的就是主机名。
    public let name: String
    /// 在哪里新建令牌。自己架的说不上来，是空的。
    public let tokenPage: URL?
    /// 能直接登录的，照它去 `askCode`、`signIn`。
    public let login: Service?
    /// 光有令牌不够，还要填账号名。
    public let needsUser: Bool

    private static let publicHosts: [(host: String, id: String, name: String)] = [
        ("github.com", "github", "GitHub"),
        ("gitlab.com", "gitlab", "GitLab"),
        ("gitee.com", "gitee", "Gitee"),
        ("bitbucket.org", "bitbucket", "Bitbucket"),
        ("codeberg.org", "codeberg", "Codeberg"),
        ("dev.azure.com", "azure", "Azure DevOps"),
    ]

    /// 几家大的，证书不对就是真的有问题，不让人点过去。
    static func isPublic(_ host: String) -> Bool {
        let lower = host.lowercased()
        return publicHosts.contains { lower == $0.host || lower.hasSuffix(".\($0.host)") }
    }

    /// 认不出是个地址的是空的。
    public static func of(_ address: String) -> GitHost? {
        guard let read = GitAddress(address) else { return nil }
        let host = read.host
        guard !host.isEmpty else { return nil }
        let login = Services.of(Place.Git(read.address))
        guard let known = publicHosts.first(where: { $0.host == host }) else {
            return GitHost(id: "own", name: host, tokenPage: nil, login: login, needsUser: false)
        }
        let page = known.id == "azure" ? URL(string: "https://dev.azure.com/_usersSettings/tokens") : read.tokenPage
        return GitHost(id: known.id, name: known.name, tokenPage: page, login: login, needsUser: known.id == "gitee" || known.id == "codeberg")
    }
}
