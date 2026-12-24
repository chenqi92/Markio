import Foundation
import MarkioText

/// 要带走的几篇和它们用到的文件。先给人看，再抄出去。
public struct Outgoing: Sendable {
    public struct File: Identifiable, Hashable, Sendable {
        /// 在来源里的位置。
        public var path: String
        /// 抄出去放在哪里。
        public var goal: String
        public var isDoc: Bool
        public var size: Int
        public var id: String { path }
    }

    public var place: Place.ID
    public var files: [File] = []
    /// 没带上的，写在哪一篇里、原文、为什么。
    public var left: [Handoff.Left] = []
    /// 还没下载到这台设备上的附件，带不了。
    public var away: [String] = []
    /// 去掉了几块账号。
    public var secrets = 0

    let job: Handoff
    let codings: [String: TextCodec.Encoding]
}

/// 带走几篇：抄成一个普通的文件夹，离开这个资料库也看得到图、点得开链接。原来的一个字节都不动。
extension Library {
    /// 都有哪些要抄，什么都不写。`withLinked` 是它们链接到的文档也带一层。
    public func outgoing(_ docs: [DocID], withLinked: Bool = false) async throws -> Outgoing {
        let known = docs.compactMap { records.catalog.known($0) }.filter { !$0.isGone }
        guard let place = known.first?.place else { throw Self.gone }
        guard known.allSatisfy({ $0.place == place }) else { throw Trouble(.other, "一次只能带同一个来源里的") }
        try await surveyed(place)
        let catalog = records.catalog, names = catalog.links(in: place), hints = codings
        return try await folder(place).run { folder in
            var codings: [String: TextCodec.Encoding] = [:]
            let job = try Handoff(known.map(\.path), withLinked: withLinked, in: names) { path in
                try Task.checkCancellation()
                let isChosen = known.contains { $0.path == path }
                // 选中的读不出来要说，顺带的读不出来就当没带上。
                guard isChosen || folder.item(path)?.isAway == false else { return nil }
                do {
                    try Self.checkSize(folder.item(path)?.size ?? 0)
                    let (text, coding) = try Coding.read(folder.read(path), hint: catalog.id(at: path, in: place).flatMap { hints[$0] }, path)
                    codings[path] = coding.encoding
                    return text
                } catch { if isChosen { throw error } else { return nil } }
            }
            var out = Outgoing(place: place, left: job.left, secrets: job.secrets, job: job, codings: codings)
            for copy in job.copies {
                let item = folder.item(copy.from)
                if !copy.isDoc, item?.isAway != false { out.away.append(copy.from); continue }
                out.files.append(.init(path: copy.from, goal: copy.to, isDoc: copy.isDoc, size: item?.size ?? 0))
            }
            return out
        }
    }

    /// 抄到 `folder` 里面一个新的文件夹，返回它在哪里。`leaving` 是去掉不带的附件。
    ///
    /// 名字有人用了就往后编号，绝不并进别人的文件夹。先抄在旁边，全抄好了才换成正式的名字；
    /// 停下来或者出了错，只收掉自己刚建的那一个。
    public func handOff(
        _ plan: Outgoing, leaving: Set<String> = [], into folder: URL, named name: String, progress: (@Sendable (_ done: Int, _ all: Int) -> Void)? = nil
    ) async throws -> URL {
        let name = Paths.clean(name).isEmpty ? "文档" : Paths.clean(name), goal = folder.resolvingSymlinksInPath().path(percentEncoded: false)
        for place in places {
            guard let root = (try? self.folder(place.id))?.root.resolvingSymlinksInPath().path(percentEncoded: false) else { continue }
            let (inside, outside) = (goal.hasSuffix("/") ? goal : goal + "/", root.hasSuffix("/") ? root : root + "/")
            if inside.hasPrefix(outside) { throw Trouble(.other, "放到“\(place.name)”外面去，不然会当成新的文档") }
        }
        let files = plan.files.filter { !leaving.contains($0.path) }, without = leaving.union(plan.away), isCancelled = Flag()
        return try await withTaskCancellationHandler {
            try await self.folder(plan.place).run { source in
                let manager = FileManager.default, draft = folder.appending(path: ".\(name)-\(UUID().uuidString.prefix(8))", directoryHint: .isDirectory)
                do { try manager.createDirectory(at: draft, withIntermediateDirectories: false) } catch { throw Trouble.of(error, "“\(folder.lastPathComponent)”") }
                do {
                    for (at, file) in files.enumerated() {
                        if isCancelled.isOn { throw CancellationError() }
                        let to = draft.appending(path: file.goal, directoryHint: .notDirectory)
                        try manager.createDirectory(at: to.deletingLastPathComponent(), withIntermediateDirectories: true)
                        if file.isDoc {
                            let text = plan.job.text(of: file.path, without: without)
                            do { try TextCodec.encode(text, as: plan.codings[file.path] ?? .utf8).write(to: to, options: .withoutOverwriting) } catch { throw Trouble.of(error, "“\(Paths.name(file.path))”") }
                        } else { try source.copy(file.path, to: to) }
                        progress?(at + 1, files.count)
                    }
                    if isCancelled.isOn { throw CancellationError() }
                    var serial = 1
                    while true {
                        let last = folder.appending(path: serial == 1 ? name : "\(name) \(serial)", directoryHint: .isDirectory)
                        // 换名字的这一步不盖别人的，已经有了就试下一个。
                        if !manager.fileExists(atPath: last.path(percentEncoded: false)) {
                            do {
                                try manager.moveItem(at: draft, to: last)
                                return last
                            } catch { if !manager.fileExists(atPath: last.path(percentEncoded: false)) { throw Trouble.of(error, "“\(name)”") } }
                        }
                        serial += 1
                    }
                } catch {
                    try? manager.removeItem(at: draft)
                    throw error
                }
            }
        } onCancel: { isCancelled.turnOn() }
    }

    private final class Flag: @unchecked Sendable {
        private let lock = NSLock()
        private var value = false
        var isOn: Bool { lock.withLock { value } }
        func turnOn() { lock.withLock { value = true } }
    }
}
