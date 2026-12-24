import MarkioLibrary
import MarkioText
import Observation
import SwiftUI

/// 在一堆文件里照字面找和换。每个窗口一份，侧栏换去看别的，找到的还在。
@MainActor @Observable
final class Sweep {
    /// 在哪里找。
    enum Reach: Hashable { case all, place(Place.ID), folder(Where), tabs }

    /// 找到的一处。
    struct Line: Identifiable {
        let id: String
        let range: Range<Int>
        let text: String
        let marks: [Range<Int>]
        /// 照字面找到的才能换。
        var hit: FileHits.Hit?
    }

    struct File: Identifiable {
        let id: String
        let own: Where
        var doc: DocID?
        var lines: [Line]
        /// 照字面找到的原样，换的时候交回去。
        var found: FileHits?
    }

    enum Row: Identifiable {
        case file(File, isOpen: Bool), line(Line, of: File), skippedHead(Int, isOpen: Bool), skipped(File)
        var id: String {
            switch self {
            case let .file(file, _): file.id
            case let .line(line, _): line.id
            case .skippedHead: "没能找的"
            case let .skipped(file): "没能找的 " + file.id
            }
        }
    }

    /// 先列这么多处，再多要人点一下才接着找。
    static let step = 5000

    var query = Query("")
    var filler = ""
    var isReplacing = false
    var glob = ""
    var isFiltering = false
    var reach = Reach.all
    /// 点到了哪一处。
    var lead: String?

    private(set) var files: [File] = []
    private(set) var skipped: [File] = []
    private(set) var isRunning = false
    /// 太多了，停在一半。
    private(set) var isPaused = false
    private(set) var failure: String?
    /// 找过一遍了，没有就是真的没有。
    private(set) var isDone = false
    private(set) var report: ReplaceReport?
    private(set) var isWriting = false
    private var folded: Set<String> = []
    private var showsSkipped = false

    @ObservationIgnored private var most = step
    @ObservationIgnored private var flow: AsyncThrowingStream<FileHits, any Error>.Iterator?
    @ObservationIgnored private var asked: Query?
    @ObservationIgnored private var last: Ask?
    @ObservationIgnored private var work: Task<Void, Never>?

    var count: Int { files.reduce(0) { $0 + $1.lines.count } }
    var canReplace: Bool { isReplacing && !isWriting && !isRunning && files.contains { $0.lines.contains { $0.hit != nil } } }

    var rows: [Row] {
        var out: [Row] = []
        for file in files {
            let isOpen = !folded.contains(file.id)
            out.append(.file(file, isOpen: isOpen))
            if isOpen { out += file.lines.map { .line($0, of: file) } }
        }
        if !skipped.isEmpty {
            out.append(.skippedHead(skipped.count, isOpen: showsSkipped))
            if showsSkipped { out += skipped.map(Row.skipped) }
        }
        return out
    }

    // MARK: 找

    /// 问的是什么。变了就重新找。
    struct Ask: Equatable { var query: Query, glob: String, reach: Reach, isLiteral: Bool }
    var ask: Ask { Ask(query: query, glob: isFiltering ? glob : "", reach: reach, isLiteral: isReplacing) }

    /// 停一下再找，上一次的立刻作废。问的没变就不重来，除非 `isAgain`。
    func look(_ model: AppModel, isAgain: Bool = false) {
        guard isAgain || ask != last else { return }
        // 改完名回来重找一遍的，刚才改了多少还留着，还能撤销。
        let isNew = last != nil
        last = ask
        work?.cancel()
        (flow, isPaused, failure, most, asked) = (nil, false, nil, Self.step, nil)
        guard !query.words.isEmpty else {
            (files, skipped, isDone, isRunning, lead) = ([], [], false, false, nil)
            return
        }
        isRunning = true
        work = Task { [query] in
            if !isAgain { try? await Task.sleep(for: .milliseconds(150)) }
            guard !Task.isCancelled else { return }
            // 找的是磁盘上的，正在打的先存好。
            await model.store.saveAll()
            do {
                let stream = try await model.library.grep(query, in: scope(model), only: Glob(isFiltering ? glob : ""))
                guard !Task.isCancelled else { return }
                (files, skipped, lead, asked) = ([], [], nil, query)
                if isNew { report = nil }
                flow = stream.makeAsyncIterator()
                await pull()
                if !Task.isCancelled, files.isEmpty, !isReplacing, failure == nil { await loosely(model) }
            } catch {
                guard !Task.isCancelled else { return }
                (files, skipped, failure) = ([], [], error.localizedDescription)
            }
            if !Task.isCancelled { (isRunning, isDone) = (false, true) }
        }
    }

    /// 接着往下找。
    func more() {
        guard isPaused else { return }
        (isPaused, isRunning) = (false, true)
        most = count + Self.step
        work = Task {
            await pull()
            if !Task.isCancelled { isRunning = false }
        }
    }

    func stop() {
        work?.cancel()
        isRunning = false
    }

    /// 找到一批摆一批，不是来一个就重画一次。
    private func pull() async {
        guard var flow else { return }
        var (batch, total, shown) = ([FileHits](), count, ContinuousClock.now)
        do {
            while !Task.isCancelled, total < most, let one = try await flow.next(isolation: MainActor.shared) {
                batch.append(one)
                total += one.hits.count
                if ContinuousClock.now - shown > .milliseconds(80) {
                    put(batch)
                    (batch, shown) = ([], .now)
                }
            }
        } catch { if !Task.isCancelled { failure = error.localizedDescription } }
        guard !Task.isCancelled else { return }
        put(batch)
        (self.flow, isPaused) = (total >= most ? flow : nil, total >= most)
    }

    private func put(_ batch: [FileHits]) {
        for one in batch {
            let own = Where(place: one.place, path: one.path)
            var file = File(id: one.id, own: own, doc: one.doc, lines: [], found: one)
            if one.skipped != nil { skipped.append(file); continue }
            file.lines = one.hits.map { Line(id: "\(one.id):\($0.range.lowerBound)", range: $0.range, text: $0.text, marks: $0.marks, hit: $0) }
            files.append(file)
        }
    }

    /// 照字面一处都没有，就按意思分开写的词再找一回。
    private func loosely(_ model: AppModel) async {
        guard !query.isRegex, !query.isCaseSensitive, !query.isWholeWord, glob.isEmpty || !isFiltering else { return }
        let place: Place.ID? = switch reach {
        case .all: nil
        case let .place(place): place
        case let .folder(own): own.place
        case .tabs: nil
        }
        if reach == .tabs { return }
        let found = (try? await model.library.search(query.words, in: place, limit: 200)) ?? []
        guard !Task.isCancelled else { return }
        var (order, groups) = ([File](), [DocID: Int]())
        for one in found {
            let own = Where(place: one.card.place, path: one.card.path)
            if case let .folder(folder) = reach, !own.isInside(folder) { continue }
            let id = "\(own.place)/\(own.path)"
            if groups[one.card.id] == nil {
                groups[one.card.id] = order.count
                order.append(File(id: id, own: own, doc: one.card.id, lines: []))
            }
            order[groups[one.card.id]!].lines.append(Line(id: "\(id):\(one.id)", range: one.range ?? 0..<0, text: one.snippet, marks: one.marks))
        }
        files = order
    }

    private func scope(_ model: AppModel) -> Scope {
        switch reach {
        case .all: .all
        case let .place(place): .place(place)
        case let .folder(own): .folder(own.path, in: own.place)
        case .tabs: .docs(model.tabs.list.map(\.id))
        }
    }

    // MARK: 摆

    func fold(_ id: String) { if folded.remove(id) == nil { folded.insert(id) } }
    func foldAll(_ isFolded: Bool) { folded = isFolded ? Set(files.map(\.id)) : [] }
    func toggleSkipped() { showsSkipped.toggle() }

    /// 这一处、这个文件不要换。
    func drop(_ line: Line, of file: File) {
        guard let at = files.firstIndex(where: { $0.id == file.id }) else { return }
        files[at].lines.removeAll { $0.id == line.id }
        if files[at].lines.isEmpty { files.remove(at: at) }
    }

    func drop(_ file: File) { files.removeAll { $0.id == file.id } }

    /// 往下、往上一处。
    func walk(_ step: Int) -> (File, Line)? {
        let all = files.filter { !folded.contains($0.id) }.flatMap { file in file.lines.map { (file, $0) } }
        guard !all.isEmpty else { return nil }
        let at = all.firstIndex { $0.1.id == lead }, next = at.map { min(max($0 + step, 0), all.count - 1) } ?? (step > 0 ? 0 : all.count - 1)
        lead = all[next].1.id
        return all[next]
    }

    // MARK: 换

    func replaceAll(_ model: AppModel) {
        guard canReplace, let asked else { return }
        let wanted = files.compactMap { file -> FileHits? in
            guard var one = file.found else { return nil }
            one.hits = file.lines.compactMap(\.hit)
            return one.hits.isEmpty ? nil : one
        }
        write(model) { [filler] in await model.library.replace(wanted, for: asked, with: filler) }
    }

    func undo(_ model: AppModel) {
        guard let report, report.canUndo, !isWriting else { return }
        write(model) { await model.library.undo(report) }
    }

    /// 改名也走这里，做完说改了多少，能撤销。
    func write(_ model: AppModel, _ change: @escaping () async -> ReplaceReport?) {
        isWriting = true
        Task {
            await model.store.saveAll()
            let done = await change()
            isWriting = false
            guard let done else { return }
            report = done
            (files, skipped, isDone, isPaused, flow, lead) = ([], [], false, false, nil, nil)
            try? await model.refresh()
        }
    }

    /// 标签改名，全库一起改。`#项目` 改了，`#项目/甲` 也跟着。
    func rename(tag old: String, to name: String, _ model: AppModel) {
        let name = name.trimmingCharacters(in: CharacterSet(charactersIn: "#").union(.whitespacesAndNewlines))
        guard !name.isEmpty, name != old, !isWriting else { return }
        write(model) {
            let done = await model.attempt { try await model.library.rename(tag: old, to: name) }
            if done != nil { (model.side.tag, self.last) = (name, nil) }
            return done
        }
    }

    func forget() { report = nil }
}
