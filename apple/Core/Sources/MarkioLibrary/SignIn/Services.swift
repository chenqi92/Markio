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

    public static func find(_ id: String?) -> Service? { all.first { $0.id == id } }

    /// 这个仓库所在的那一家能不能直接登录。不能的让人填令牌。
    public static func of(_ repo: Place.Git) -> Service? {
        guard let host = GitAddress(repo.address)?.host else { return nil }
        return all.first { ($0.id == "github" || $0.id == "gitlab") && URL(string: $0.token)?.host()?.lowercased() == host }
    }
}
