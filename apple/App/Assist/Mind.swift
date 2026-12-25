import Foundation
import MarkioAssist
import MarkioLibrary
import Observation

/// 接的是哪一家、用哪个模型。几个窗口共用一份，存在本机；密钥只在钥匙串里。
@MainActor @Observable
final class Mind {
    /// 存下来的几样。认不得的、缺的都照没选过算。
    struct Saved: Codable, Equatable {
        var provider: String?
        /// 每一家上次用的是哪个。
        var models: [String: ModelInfo] = [:]
        /// 自己填的地址。
        var bases: [String: String] = [:]
        /// 说过可以往那里发的：协议、主机、端口。
        var allowed: Set<String> = []
        var language = "英文"
        /// 让它自己翻笔记。
        var usesTools = false
        /// 意思相近也找得到，用的是哪个模型。
        var nearness: String?
        /// 整个库的字当初是答应发到哪里的。和聊天的那一次分开算。空的是换过一家，要重新问。
        var nearAt: String?
        /// 是哪一家换算的，换走了也说得出来。
        var nearBy: String?
        /// 人按了停，重开以后也不自己接着算。
        var isNearHeld = false
        /// 给别的软件查笔记的那个口子，和它在哪个端口。
        var isGateOpen = false
        var port: Int?

        init() {}

        /// 以前存的少了几样、哪一样坏了，别的照旧。
        init(from decoder: any Decoder) throws {
            let box = try decoder.container(keyedBy: CodingKeys.self)
            func take<T: Decodable>(_ key: CodingKeys, _ usual: T) -> T { (try? box.decodeIfPresent(T.self, forKey: key)) ?? usual }
            (provider, models, bases, allowed) = (take(.provider, nil), take(.models, [:]), take(.bases, [:]), take(.allowed, []))
            (language, usesTools, isGateOpen, port) = (take(.language, "英文"), take(.usesTools, false), take(.isGateOpen, false), take(.port, nil))
            (nearness, nearAt, nearBy, isNearHeld) = (take(.nearness, nil), take(.nearAt, nil), take(.nearBy, nil), take(.isNearHeld, false))
        }
    }

    static let catalogue: Catalogue = {
        func data(_ name: String) -> Data { Bundle.main.url(forResource: name, withExtension: "json").flatMap { try? Data(contentsOf: $0) } ?? Data() }
        #if CN_ONLY
        let onlyCN = true
        #else
        let onlyCN = false
        #endif
        // 三份数据是打包进来的，读不出来就是包坏了。
        return try! Catalogue(providers: data("providers"), tasks: data("tasks"), tools: data("tools"), onlyCN: onlyCN)
    }()

    private(set) var saved: Saved
    /// 存着哪几把密钥，记的是 `secretName`。
    private var keyed: Set<String> = []
    /// 拉来的名单，这次打开期间记着。换了地址就是另一份。
    private(set) var rolls: [String: [ModelInfo]] = [:]
    @ObservationIgnored let chats: Chats
    @ObservationIgnored let stands: Stands
    @ObservationIgnored let phone: Phone
    @ObservationIgnored let secrets: any SecretStore
    @ObservationIgnored private let file: URL
    @ObservationIgnored private var writing: Task<Void, Never>?
    @ObservationIgnored private var looking: Task<Void, Never>?
    /// 换了一家、换了地址、没了密钥，后台正发着的要知道。
    @ObservationIgnored var moved: () -> Void = {}
    /// 正在往笔记里写的提议。同一段对话开在两个窗口里，也只有一边写。
    @ObservationIgnored private var claimed: Set<UUID> = []

    init(home: URL, secrets: any SecretStore, phone: Phone = Phone()) {
        let den = Den.open(home)
        file = den.appending(path: "assist.json")
        (self.secrets, self.phone, chats, stands) = (secrets, phone, Chats(home: den), Stands(den: den))
        saved = (try? JSONDecoder().decode(Saved.self, from: Data(contentsOf: file))) ?? Saved()
        lookForKeys(catalogue.providers.compactMap { provider($0.id) })
    }

    var catalogue: Catalogue { Self.catalogue }

    // MARK: 选了什么

    /// 照人填的地址，算好的那一家。
    func provider(_ id: String?) -> Provider? {
        guard let own = catalogue.provider(id) else { return nil }
        guard own.isLocal, let base = saved.bases[own.id], !base.isEmpty else { return own }
        return own.at(base)
    }

    var provider: Provider? { provider(saved.provider) }
    var model: ModelInfo? { saved.provider.flatMap { saved.models[$0] } }

    /// 还差什么才能问。空的就是填好了。
    var complaint: String? {
        guard let provider, model != nil else { return "先选一个模型" }
        return provider.complaint ?? (provider.isKeyless || hasKey(provider) ? nil : "没有密钥")
    }

    /// 填好了，能问了。
    var isReady: Bool { complaint == nil }

    func hasKey(_ provider: Provider) -> Bool { keyed.contains(provider.secretName) }

    /// 能换过去的几家：用过、密钥还在的。
    var ready: [Provider] { catalogue.providers.compactMap { provider($0.id) }.filter { saved.models[$0.id] != nil && $0.complaint == nil && ($0.isKeyless || hasKey($0)) } }

    func choose(provider id: String?) {
        change { $0.provider = id }
        moved()
    }

    func choose(_ model: ModelInfo) {
        guard let id = saved.provider else { return }
        change { $0.models[id] = model }
    }

    func setBase(_ base: String, for id: String) {
        let base = base.trimmingCharacters(in: .whitespacesAndNewlines)
        guard base != saved.bases[id] ?? "" else { return }
        change { $0.bases[id] = base.isEmpty ? nil : base }
        // 密钥跟着地址走：给原来那台的不会送过去，换回来还认得。
        if let own = provider(id) {
            rolls[own.secretName] = nil
            lookForKeys([own])
        }
        moved()
    }

    /// 提议要写之前先占住，占不到的是别的窗口正在写。
    func claim(_ ids: Set<UUID>) -> Set<UUID> {
        let mine = ids.subtracting(claimed)
        claimed.formUnion(mine)
        return mine
    }

    func release(_ ids: Set<UUID>) { claimed.subtract(ids) }

    func change(_ work: (inout Saved) -> Void) {
        var next = saved
        work(&next)
        guard next != saved else { return }
        saved = next
        let last = writing, file = file
        writing = Task.detached {
            await last?.value
            try? FileManager.default.createDirectory(at: file.deletingLastPathComponent(), withIntermediateDirectories: true)
            try? JSONEncoder().encode(next).write(to: file, options: .atomic)
        }
    }

    // MARK: 密钥

    /// 问钥匙串要一小会儿，不在主线程上等。
    private func lookForKeys(_ all: [Provider]) {
        let (secrets, names, last) = (secrets, all.map(\.secretName), looking)
        looking = Task {
            await last?.value
            let found = await Task.detached { Set(names.filter { ((try? secrets.secret(for: $0)) ?? nil)?.isEmpty == false }) }.value
            keyed.formUnion(found)
        }
    }

    func key(for provider: Provider) async throws -> String? {
        // 不要密钥、也没存过的，不去问钥匙串。它打不开的时候，本机的模型照样能用。
        if provider.isKeyless {
            await looking?.value
            guard hasKey(provider) else { return nil }
        }
        let secrets = secrets
        return try await Task.detached { try secrets.secret(for: provider.secretName) }.value
    }

    /// 不一定要密钥，但自己填地址的那一家也许要。
    func takesKey(_ provider: Provider) -> Bool { !provider.isKeyless || catalogue.provider(provider.id)?.base.isEmpty == true }

    /// 空的就是去掉。
    func setKey(_ key: String?, for provider: Provider) async throws {
        let key = key?.trimmingCharacters(in: .whitespacesAndNewlines), secrets = secrets, isGone = key?.isEmpty ?? true
        try await Task.detached { try secrets.set(isGone ? nil : key, for: provider.secretName) }.value
        rolls[provider.secretName] = nil
        if isGone { keyed.remove(provider.secretName) } else { keyed.insert(provider.secretName) }
        moved()
    }

    // MARK: 往外发

    /// 第一次往某个地址发之前要问一句。问过一次就不再问。
    func isAllowed(_ provider: Provider) -> Bool { provider.origin.map(saved.allowed.contains) ?? false }
    func allow(_ provider: Provider) { if let origin = provider.origin { change { $0.allowed.insert(origin) } } }

    static func warning(_ provider: Provider) -> String { "选中的字和你问到的笔记会发到 \(provider.host ?? provider.name)" }

    /// 拉一遍名单。
    func roll(_ provider: Provider, isAgain: Bool = false) async throws -> [ModelInfo] {
        if !isAgain, let known = rolls[provider.secretName] { return known }
        let models = try await phone.models(provider, key: key(for: provider), hides: catalogue)
        rolls[provider.secretName] = models
        // 名单里说了装得下多少的，手上那个跟着补上。
        if let own = saved.models[provider.id], let fresh = models.first(where: { $0.id == own.id }), fresh != own { change { $0.models[provider.id] = fresh } }
        return models
    }

    /// 能把字换算成数的那几个。
    func rulers(_ provider: Provider) async throws -> [ModelInfo] { try await phone.rulers(provider, key: key(for: provider)) }

    /// 说一句最短的话试试通不通，不带任何笔记。通了是用了几秒。
    func test(_ provider: Provider, _ model: ModelInfo) async throws -> Double {
        let start = ContinuousClock.now
        let ask = Ask(provider, model: model.id, messages: [.user(Cleaned(cleaning: "你好"))]), call = phone.ask(ask, key: try await key(for: provider))
        for await heard in call.heard {
            switch heard {
            case .event(.text), .event(.thinking):
                call.stop()
                return (ContinuousClock.now - start) / .seconds(1)
            case let .over(end, fault, _, _):
                if let fault { throw fault }
                if end == .cut { throw Trouble(.offline, "连接断了") }
                return (ContinuousClock.now - start) / .seconds(1)
            default: break
            }
        }
        throw CancellationError()
    }
}
