import Foundation

/// 要取，可是这会儿不取：按流量算钱，或者说好了点开再取。
struct Postponed: Error {}

/// 收单个附件时每来一点说一声。
enum Arriving {
    @TaskLocal static var listener: (@Sendable (_ done: Int, _ all: Int?) -> Void)?

    static func tell(_ done: Int, _ all: Int?) {
        listener?(done, all)
    }
}

/// 几个地方一起要取同一个附件的，合并成同一次，要的人都走开了才停。
actor Bringing {
    private let start: @Sendable (@escaping @Sendable (Int, Int?) -> Void) async throws -> String
    private var listeners: [UUID: @Sendable (Int, Int?) -> Void] = [:]
    private var task: Task<String, any Error>?
    private var finished = false

    var isOver: Bool { finished }

    init(_ start: @escaping @Sendable (@escaping @Sendable (Int, Int?) -> Void) async throws -> String) {
        self.start = start
    }

    private func notify(_ done: Int, _ all: Int?) {
        for tell in listeners.values { tell(done, all) }
    }

    func join(_ progress: (@Sendable (Int, Int?) -> Void)?) async throws -> String {
        let id = UUID()
        if let progress { listeners[id] = progress }
        let running: Task<String, any Error>
        if let existing = task {
            running = existing
        } else {
            let work = start
            let created = Task { [weak self] in
                try await work { [weak self] done, all in
                    Task { await self?.notify(done, all) }
                }
            }
            task = created
            running = created
        }
        return try await withTaskCancellationHandler {
            do {
                let path = try await running.value
                listeners.removeValue(forKey: id)
                finished = true
                return path
            } catch {
                listeners.removeValue(forKey: id)
                finished = true
                throw error
            }
        } onCancel: {
            Task { await self.leave(id) }
        }
    }

    private func leave(_ id: UUID) {
        listeners.removeValue(forKey: id)
        if listeners.isEmpty, !finished {
            finished = true
            task?.cancel()
        }
    }

    func stop() async {
        finished = true
        task?.cancel()
        _ = try? await task?.value
    }
}

/// 先不取的附件。对面有、本地没有，另外记着，不能当成是本地删了。
extension Engine {
    /// 文档总是取。文字文件平常也取，太大的才算附件。
    static func isAttachment(_ path: String, size: Int) -> Bool {
        switch FileNode.Kind(file: Paths.name(path)) {
        case .doc: false
        case .text: size > Habits.big
        case .picture, .other, .folder: true
        }
    }

    /// 这会儿能不能去取它的内容。不知道多大的，按流量算钱时当成大的。
    func mayFetch(_ path: String, size: Int) -> Bool {
        let currentHabits = state.withLock { habits }
        return !Self.isAttachment(path, size: size)
            || currentHabits.attachments == .all
            || (size >= 0 && size <= Habits.big)
            || !isMetered()
    }

    /// 对面新有的一个，先不取。手边就有一样的，不用取也有。
    func isLater(_ item: Item, _ pass: Pass) -> Bool {
        guard item.base == nil, item.local == nil, let file = item.remote else { return false }
        let version = file.version
        guard Self.isAttachment(file.path, size: version.size) else { return false }
        let currentHabits = state.withLock { habits }
        guard currentHabits.attachments == .asked || !mayFetch(file.path, size: version.size) else { return false }
        if let hash = version.hash ?? (batch != nil ? version.tag : nil), pass.twins[hash] != nil { return false }
        return true
    }

    /// 以前说好先不取的，和这一趟看到的对一遍。
    func settleLaters(_ items: [String: Item], _ there: RemoteListing, _ pass: inout Pass, _ report: inout Report) throws {
        let all = try ledger.laters()
        if all.isEmpty { return }
        var files = [String: RemoteVersion]()
        for file in there.files where files[file.path] == nil { files[file.path] = file.version }
        var gone = [String]()
        for one in all {
            let isManaged = pass.holds(one.path) || (one.isMoved && pass.holds(one.there))
            let isGone = !isManaged || items[one.path]?.local != nil || (files[one.there] == nil && there.why(one.there) == nil)
            if isGone {
                gone.append(one.path)
            } else {
                pass.laters.set(one, for: one.there)
                if let version = files[one.there] { pass.laterVersions[one.there] = version }
            }
        }
        if gone.isEmpty { return }
        try ledger.dismiss(gone)
        report.didWork = true
    }

    /// 先不取，记下对面是哪一版。
    func putOff(_ file: RemoteFile, _ pass: Pass) throws -> Outcome {
        var clean = file.version
        clean.hash = nil
        let fresh = Ledger.Later(path: file.path, there: file.path, version: clean)
        let (unchanged, isNew) = pass.laters.put(fresh, for: file.path)
        if unchanged { return Outcome() }
        try mark(isLoose: true) { [ledger] in try ledger.postpone(fresh) }
        if isNew { journal?.add(.later, file.path) }
        return Outcome(didWork: true)
    }

    // MARK: 没取的也会挪地方

    /// 应用里挪过、还没告诉对面的；在别处整夹改了名，里面没取的那几个也该跟着走。
    func moveLaters(_ items: inout [Item], _ pass: inout Pass, _ report: inout Report, _ again: inout Set<String>) async throws {
        let laters = pass.laters.values
        if laters.isEmpty { return }
        var moved = [(later: Ledger.Later, goal: String)]()
        for one in laters where pass.laterVersions[one.there] != nil {
            if let goal = one.isMoved ? one.path : carried(one.path, pass) {
                moved.append((one, goal))
            }
        }
        if moved.isEmpty { return }
        let settled = Set(moved.map { $0.later.there })
        items.removeAll { $0.base == nil && $0.local == nil && settled.contains($0.path) }
        guard isWriting else { return }
        if pass.isHolding {
            report.isWaiting = true
            return
        }
        for (one, goal) in moved.sorted(by: { Paths.precedes($0.goal, $1.goal) }) {
            if !one.isMoved { try ledger.moveLaters([(one.path, goal)]) }
            var now = one
            now.path = goal
            do {
                if try await shift(now, pass) { again.insert(goal) }
            } catch let refused as Refused {
                if case .changed = refused, try await remote.look(goal) == nil {
                    again.insert(goal)
                } else {
                    try ledger.moveLaters([(goal, one.there)])
                    report.troubles[goal] = "那里已经有一个了，没有挪过去"
                    report.didWork = true
                }
            } catch let trouble as Trouble where trouble.code != .badCredentials && trouble.code != .untrusted {
                report.troubles[goal] = trouble.message
                if trouble.code == .busy { report.stopped = trouble }
            }
        }
    }

    /// 对面跟着挪。不会换名字的，只好先取下来，再照平常挪过地方的那样传过去。
    private func shift(_ one: Ledger.Later, _ pass: Pass) async throws -> Bool {
        let pending = pass.laterVersions[one.there] ?? one.version
        if pass.traits.canMove {
            let version = try await remote.move(one.there, to: one.path, pending, pass.traits)
            let holdsGoal = pass.holds(one.path)
            let settle = { @Sendable [ledger] in
                try ledger.dismiss([one.path])
                if holdsGoal {
                    var clean = version
                    clean.hash = nil
                    try ledger.postpone(Ledger.Later(path: one.path, there: one.path, version: clean))
                }
            }
            journal?.add(.moved, one.there, one.path)
            if batch == nil {
                try ledger.together(settle)
                return true
            }
            pass.tray.add(Staged(what: .init(path: one.path, there: one.path), intend: {}, agree: settle, undo: {}))
            return false
        }
        guard mayFetch(one.there, size: pending.size) else { return false }
        if try await remote.look(one.path) != nil { throw Refused.changed }
        var withPending = one
        withPending.version = pending
        try await bring(withPending)
        return true
    }

    /// 所在的那一夹在别处整个改了名：里面取过的都到了哪里，它也该在哪里。说不准的是空的。
    private func carried(_ path: String, _ pass: Pass) -> String? {
        if pass.shifts.isEmpty { return nil }
        var folder = Paths.folder(path)
        while !folder.isEmpty {
            if pass.isHere(folder) { return nil }
            var goals = Set<String>()
            for (old, now) in pass.shifts where Paths.isInside(old, folder) {
                let rest = String(old.dropFirst(folder.count))
                goals.insert(now.hasSuffix(rest) ? String(now.dropLast(rest.count)) : "")
            }
            if !goals.isEmpty {
                if goals.count == 1, let goal = goals.first, !goal.isEmpty {
                    return goal + String(path.dropFirst(folder.count))
                }
                return nil
            }
            folder = Paths.folder(folder)
        }
        return nil
    }

    // MARK: 点开了才取

    /// 现在就取这一个，不等哪一趟，也不管是不是按流量算钱。
    func bring(_ path: String) async throws -> String {
        try meet()
        if let traits = try ledger.traits() { remote.recall(traits) }
        for _ in 0..<3 {
            guard let one = try ledger.later(at: path) else {
                if try await folder.run({ $0.has(path) || $0.item(path) != nil }) { return path }
                throw Trouble(.notFound, "“\(Paths.name(path))”在对面已经没有了")
            }
            do {
                try await bring(one)
                if !state.withLock({ isBusy }) { journal?.close() }
                return path
            } catch let refused as Refused {
                guard let now = try await remote.look(one.there) else {
                    try ledger.dismiss([path])
                    continue
                }
                if case .changed = refused {
                    var next = one
                    next.version = now
                    next.version.hash = nil
                    try ledger.postpone(next)
                } else {
                    throw refused
                }
            }
        }
        throw Trouble(.other, "“\(Paths.name(path))”一直有人在改，过一会儿再取")
    }

    /// 只发的时候，人说这几个不是真删的：专门去取回来这一次。对面也没有了的不算。
    func reclaim(_ paths: [String]) async throws {
        for path in paths {
            if try await folder.run({ $0.item(path) != nil }) { continue }
            guard var now = try await remote.look(path) else { continue }
            now.hash = nil
            try ledger.postpone(Ledger.Later(path: path, there: path, version: now))
            _ = try await bring(path)
        }
    }

    private func bring(_ one: Ledger.Later) async throws {
        let listed = (one.version.tag == nil && one.version.size < 0) ? nil : one.version
        let (data, version) = try await remote.read(one.there, listed: listed)
        Arriving.tell(data.count, version.size >= 0 ? version.size : data.count)
        let hash = Folder.version(data)
        do {
            try await folder.run { _ = try $0.write(data, to: one.path, expect: .absent, allowReserved: true) }
        } catch let changed as Folder.Changed {
            if let now = changed.now, Folder.version(now) == hash {
                // 同步的那一趟正好也取来了。
            } else {
                throw Trouble(.exists, "那里已经有一个叫“\(Paths.name(one.path))”的了")
            }
        }
        let keepText = text(data, of: one.there)
        try ledger.together {
            try ledger.dismiss([one.path])
            try ledger.agree(Ledger.Base(path: one.there, there: one.there, hash: hash, version: version), text: keepText)
            if one.isMoved { try ledger.move([(one.there, one.path)]) }
        }
        journal?.add(.taken, one.path)
    }
}
