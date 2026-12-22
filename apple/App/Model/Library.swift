import Foundation
import MarkioCore
import Observation

/// 界面看到的全部数据。动静从核心来，这里只负责重新取一遍，不自己记账。
@MainActor @Observable
final class Library {
    let core: Markio
    private(set) var places: [PlaceInfo] = []
    /// 所有来源的文档，最近改的在前。
    private(set) var docs: [DocCard] = []
    /// 合不上、等人来选的。
    private(set) var clashes: [ClashPair] = []
    /// 刚才没做成的事，说一句就好。
    var trouble: String?

    /// 正开着的编辑器各自关心自己那一篇。
    @ObservationIgnored private var listeners: [String: [UUID: () -> Void]] = [:]
    @ObservationIgnored private var following: Task<Void, Never>?

    init(folder: URL, device: String) throws {
        core = try Markio.open(folder: folder.path(percentEncoded: false), device: device, vault: Keychain())
        places = core.places()
        let feed = core.feed()
        following = Task { [weak self] in
            while let event = await feed.next() { await self?.hear(event) }
        }
    }

    static func open() throws -> Library { try Library(folder: home, device: DeviceName.current) }

    private static var home: URL {
        #if DEBUG
        // 界面测试带着准备好的资料来。
        if let home = ProcessInfo.processInfo.environment["MARKIO_HOME"] { return URL(filePath: home, directoryHint: .isDirectory) }
        #endif
        return .applicationSupportDirectory.appending(path: "Markio", directoryHint: .isDirectory)
    }

    /// 第一次打开也有地方可写，不用先连什么。
    func begin() async {
        await attempt {
            if core.places().isEmpty { _ = try await core.addOwn(name: "这台设备上") }
            try await refresh()
        }
        core.start()
    }

    func refresh() async throws {
        places = core.places()
        docs = try await core.docs(place: nil)
        clashes = try await core.clashes()
    }

    private func hear(_ event: AppEvent) async {
        switch event {
        case .status: places = core.places()
        case let .incoming(doc): listeners[doc]?.values.forEach { $0() }
        case let .inkIncoming(place, path): listeners[place + "/" + path]?.values.forEach { $0() }
        case .docs, .synced: await attempt { try await refresh() }
        case .everything:
            await attempt { try await refresh() }
            listeners.values.forEach { $0.values.forEach { $0() } }
        }
    }

    /// 这一篇、这一张纸在别处被改过时叫一声。
    func listen(_ name: String, _ hear: @escaping () -> Void) -> UUID {
        let id = UUID()
        listeners[name, default: [:]][id] = hear
        return id
    }

    func unlisten(_ name: String, _ id: UUID) {
        listeners[name]?[id] = nil
        if listeners[name]?.isEmpty == true { listeners[name] = nil }
    }

    /// 做一件事，没做成就告诉用户，不吞掉。
    @discardableResult
    func attempt<T>(_ work: () async throws -> T) async -> T? {
        do {
            return try await work()
        } catch let Trouble.Failed(_, message) {
            trouble = message
        } catch is CancellationError {
        } catch {
            trouble = error.localizedDescription
        }
        return nil
    }

    func place(_ id: String) -> PlaceInfo? { places.first { $0.id == id } }

    func newDoc(in place: String? = nil, folder: String? = nil, name: String = "", text: String = "") async -> String? {
        guard let place = place ?? places.first?.id else { return nil }
        let id = await attempt { try await core.create(place: place, folder: folder, name: name, text: text) }
        await attempt { try await refresh() }
        return id
    }
}
