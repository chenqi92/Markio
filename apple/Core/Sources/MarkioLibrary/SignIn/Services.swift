import Foundation

/// 要登录的一家。
public struct Service: Identifiable, Hashable, Sendable, Decodable {
    public let id: String
    public let name: String
    /// 应用编号，不是秘密。空的由人填自己登记的。
    public let app: String
    let token: String
    let scope: String
    /// 去哪里登记。
    public let register: URL
    /// 在网页上登录的地址。
    let authorize: String?
    /// 显示几位字、到网页上去填的那种登录。
    let device: String?
    /// 要多带的几样。
    let extra: [String: String]?
    let redirects: Redirects?

    struct Redirects: Hashable, Sendable, Decodable { let apple, android, windows: String }

    /// 用几位字登录，不是在网页上直接登。
    public var usesCode: Bool { authorize == nil }

    /// 登录完回到哪里。有一家的要带上应用编号。
    func back(_ app: String) -> String? { redirects?.apple.replacingOccurrences(of: "APP", with: app) }
}

/// 几端共用的那份名单。
public enum Services {
    struct Page: Decodable { let services: [Service] }

    public static let all: [Service] = {
        // 编译的时候就放进来的，读不通是我们自己写坏了。
        try! JSONDecoder().decode(Page.self, from: Data(serviceList.utf8)).services
    }()

    /// 世纪互联的 OneDrive：登录、接口的地址都是另外的，应用也要在那边另外登记，两边的令牌不通用。
    public static let china: Service = {
        let base = all.first { $0.id == "onedrive" }!
        return Service(
            id: "onedrive-cn",
            name: "OneDrive（世纪互联）",
            app: "",
            token: "https://login.chinacloudapi.cn/common/oauth2/v2.0/token",
            scope: "https://microsoftgraph.chinacloudapi.cn/Files.ReadWrite offline_access",
            register: URL(string: "https://portal.azure.cn")!,
            authorize: "https://login.chinacloudapi.cn/common/oauth2/v2.0/authorize",
            device: base.device,
            extra: base.extra,
            redirects: base.redirects
        )
    }()

    public static func find(_ id: String?) -> Service? { id == china.id ? china : all.first { $0.id == id } }

    /// 这个仓库所在的那一家能不能直接登录。不能的让人填令牌。
    public static func of(_ repo: Place.Git) -> Service? {
        guard let host = GitAddress(repo.address)?.host else { return nil }
        return all.first { ($0.id == "github" || $0.id == "gitlab") && URL(string: $0.token)?.host()?.lowercased() == host }
    }
}
