import Foundation
import MarkioLibrary

/// 能接的一家。数据来自 `ai/providers.json`，几端读同一份。
public struct Provider: Identifiable, Hashable, Sendable, Decodable {
    /// 说话的方式，一共就两种。
    public enum Wire: String, Hashable, Sendable, Codable { case anthropic, openai }

    public let id: String
    public let name: String
    public let wire: Wire
    public var base: String
    /// 去哪里拿密钥。
    public let keys: URL?
    /// 大陆能直接用。
    public let isCN: Bool
    /// 可以不填密钥。
    public let isKeyless: Bool
    /// 本机或家里的，地址能自己改。
    public let isLocal: Bool
    let limitKey: String
    let givesUsage: Bool

    private enum CodingKeys: String, CodingKey { case id, name, wire, base, keys, cn, limitKey, usage, keyless, local }

    public init(from decoder: any Decoder) throws {
        let box = try decoder.container(keyedBy: CodingKeys.self)
        id = try box.decode(String.self, forKey: .id)
        name = try box.decode(String.self, forKey: .name)
        wire = try box.decode(Wire.self, forKey: .wire)
        base = try box.decode(String.self, forKey: .base)
        keys = try box.decodeIfPresent(String.self, forKey: .keys).flatMap(URL.init(string:))
        isCN = try box.decodeIfPresent(Bool.self, forKey: .cn) ?? false
        isKeyless = try box.decodeIfPresent(Bool.self, forKey: .keyless) ?? false
        isLocal = try box.decodeIfPresent(Bool.self, forKey: .local) ?? false
        limitKey = try box.decodeIfPresent(String.self, forKey: .limitKey) ?? "max_tokens"
        givesUsage = try box.decodeIfPresent(Bool.self, forKey: .usage) ?? true
    }

    /// 换一个地址。
    public func at(_ base: String) -> Provider {
        var own = self
        own.base = base
        return own
    }

    /// 密钥在钥匙串里叫什么。地址能自己改的跟着地址走：换了一处要重新填，换回来还认得，不会带到别处去。
    public var secretName: String { isLocal ? "ai:\(id)@\(origin ?? "")" : "ai:" + id }

    /// 地址后面接上一段。末尾多写的斜杠不算。
    func url(_ tail: String) -> URL? {
        var base = base.trimmingCharacters(in: .whitespacesAndNewlines)
        while base.hasSuffix("/") { base.removeLast() }
        guard !base.isEmpty, let url = URL(string: base + tail), url.host()?.isEmpty == false else { return nil }
        return url
    }

    /// 往外发的都从这里拿地址。最后看一眼能不能用：明文的公网地址到不了线上。
    func open(_ tail: String) throws -> URL {
        if let complaint { throw Trouble(.badServer, complaint) }
        guard let url = url(tail) else { throw Trouble(.badServer, "地址写得不对") }
        return url
    }

    /// 是哪一处：协议、主机、端口，差一样就算另一处。密钥和答应过的话都跟着它。
    public var origin: String? {
        guard let url = url(""), let scheme = url.scheme?.lowercased(), let host = url.host()?.lowercased() else { return nil }
        return "\(scheme)://\(host):\(url.port ?? (scheme == "https" ? 443 : 80))"
    }

    /// 发到哪一台，给人看的。
    public var host: String? { url("").flatMap { url in url.host().map { host in url.port.map { "\(host):\($0)" } ?? host } } }

    /// 地址能不能用，不能就说为什么。明文的只许发给本机和家里的。
    public var complaint: String? {
        guard let url = url("") else { return base.isEmpty ? "要填地址" : "地址写得不对" }
        switch url.scheme?.lowercased() {
        case "https": return nil
        case "http": return url.host().map(Self.isNear) == true ? nil : "这个地址要用 https"
        default: return "地址要以 https:// 开头"
        }
    }

    /// 本机的，或者家里、公司内网的。
    static func isNear(_ host: String) -> Bool {
        let host = host.lowercased().trimmingCharacters(in: CharacterSet(charactersIn: "[]"))
        if host == "localhost" || host == "::1" || host.hasSuffix(".local") || host.hasSuffix(".lan") || host.hasSuffix(".home.arpa") { return true }
        if host.contains(":") { return host.hasPrefix("fd") || host.hasPrefix("fc") || host.hasPrefix("fe80:") }
        let parts = host.split(separator: ".", omittingEmptySubsequences: false).map { Int($0) }
        guard parts.count == 4, let a = parts[0], let b = parts[1], parts.allSatisfy({ $0.map { 0...255 ~= $0 } ?? false }) else { return !host.contains(".") }
        return a == 127 || a == 10 || a == 192 && b == 168 || a == 172 && 16...31 ~= b || a == 169 && b == 254 || a == 100 && 64...127 ~= b
    }
}

/// 能替人做的一件事。
public struct Job: Identifiable, Hashable, Sendable, Decodable {
    /// 给它看什么。
    public enum Look: String, Hashable, Sendable, Decodable {
        /// 选中的，没选就是光标在的那一段。
        case selection
        case page
        /// 光标前面的。
        case before
    }

    /// 结果怎么放。
    public enum Put: String, Hashable, Sendable, Decodable { case replace, after, show }

    public let id: String
    public let name: String
    /// 用拼音、英文也找得到。
    public let keys: String
    public let on: Look
    public let put: Put
    let say: String

    /// 要人再说一句才做得了。
    public var needsWords: Bool { say.contains("{ask}") }
    public var needsLanguage: Bool { say.contains("{language}") }

    /// 对模型说的话。
    public func order(_ words: String = "", language: String = "") -> String {
        say.replacingOccurrences(of: "{language}", with: language).replacingOccurrences(of: "{ask}", with: words)
    }
}

/// 给模型用的一样工具。
public struct Tool: Hashable, Sendable, Decodable {
    public let name: String
    public let description: String
    public let input: JSON
    /// 只是提议，要人点了才写。
    public let writes: Bool

    private enum CodingKeys: String, CodingKey { case name, description, input, writes }

    public init(from decoder: any Decoder) throws {
        let box = try decoder.container(keyedBy: CodingKeys.self)
        name = try box.decode(String.self, forKey: .name)
        description = try box.decode(String.self, forKey: .description)
        input = try box.decode(JSON.self, forKey: .input)
        writes = try box.decodeIfPresent(Bool.self, forKey: .writes) ?? false
    }
}

/// `ai/` 里的三份数据：接得上哪几家，能做哪几件事，有哪几样工具。
public struct Catalogue: Sendable {
    public private(set) var providers: [Provider]
    let hides: [String]
    let system: String
    public let languages: [String]
    public let jobs: [Job]
    let toolSystem: String
    public let tools: [Tool]

    private struct Providers: Decodable { var providers: [Provider], hides: [String] }
    private struct Jobs: Decodable { var system: String, languages: [String], tasks: [Job] }
    private struct Tools: Decodable { var system: String, tools: [Tool] }

    /// `onlyCN` 是只留大陆能用的。
    public init(providers: Data, tasks: Data, tools: Data, onlyCN: Bool = false) throws {
        let decoder = JSONDecoder()
        let (own, jobs, kit) = (try decoder.decode(Providers.self, from: providers), try decoder.decode(Jobs.self, from: tasks), try decoder.decode(Tools.self, from: tools))
        self.providers = onlyCN ? own.providers.filter(\.isCN) : own.providers
        (hides, system, languages, self.jobs, toolSystem, self.tools) = (own.hides, jobs.system, jobs.languages, jobs.tasks, kit.system, kit.tools)
    }

    public func provider(_ id: String?) -> Provider? { providers.first { $0.id == id } }
    public func job(_ id: String) -> Job? { jobs.first { $0.id == id } }
}
