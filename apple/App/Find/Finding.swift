import MarkioText
import Observation
import SwiftUI

/// 在这一篇里找和换。三种看法共用这一条，找到的地方两面都标出来。
@MainActor @Observable
final class Finding {
    /// 一篇里最多标这么多处，再多数得清也看不过来。
    private nonisolated static let most = 100_000

    @ObservationIgnored private unowned let editor: Editor
    private(set) var isShown = false
    var isReplacing = false
    var query = Query("") { didSet { if query != oldValue { look(moving: true) } } }
    var filler = ""
    /// 只在这几段里面找。
    private(set) var scope: [Range<Int>]?
    private(set) var hits: [Hit] = []
    /// 停在第几处。
    private(set) var at: Int?
    /// 正则写错了，错在哪里。
    private(set) var failure: String?
    /// 每加一，输入框就把键盘要过来。
    private(set) var calls = 0

    /// 从哪里开始找：打开这一条的时候光标在的地方。
    @ObservationIgnored private var start = 0
    @ObservationIgnored private var work: Task<Void, Never>?

    init(_ editor: Editor) { self.editor = editor }

    /// 一句话说清找到了多少。
    var summary: String {
        if let failure { return failure }
        if query.words.isEmpty { return "" }
        if hits.isEmpty { return "没有" }
        let count = hits.count >= Self.most ? "\(Self.most)+" : String(hits.count)
        return at.map { "\($0 + 1) / \(count)" } ?? count
    }

    // MARK: 开关

    func take(_ step: FindStep) {
        switch step {
        case .find, .replace: open(step == .replace)
        case .next: isShown ? go(back: false) : open(false)
        case .previous: isShown ? go(back: true) : open(false)
        }
    }

    private func open(_ isReplacing: Bool) {
        let select = editor.selection ?? NSRange(location: 0, length: 0)
        start = select.location
        if isReplacing, !editor.isLocked { self.isReplacing = true }
        isShown = true
        calls += 1
        // 选中了一行以内的字，多半就是要找它。
        let picked = select.length > 0 && select.length <= 200 ? editor.words(in: select) : ""
        if !picked.isEmpty, !picked.contains(where: \.isNewline), !query.isRegex { query.words = picked }
        look(moving: true)
    }

    func close() {
        isShown = false
        work?.cancel()
        (hits, at, scope, failure) = ([], nil, nil, nil)
        editor.mark([], now: nil)
        editor.job?.mark()
        editor.grab()
    }

    /// 这一篇要收掉了，还没找完的不要了。
    func stop() { work?.cancel() }

    func toggleScope() {
        if scope != nil { scope = nil } else if let select = editor.selection, select.length > 0 { scope = [Range(select)!] } else { return }
        look(moving: false)
    }

    // MARK: 找

    /// 停一下再找，长文在后台找。`moving` 是找到了就翻过去。
    private func look(moving: Bool, after wait: Duration = .milliseconds(40)) {
        guard isShown else { return }
        work?.cancel()
        let finder: Finder
        do { finder = try Finder(query) } catch {
            (failure, hits, at) = (error.text, [], nil)
            return editor.mark([], now: nil)
        }
        failure = nil
        work = Task { [query, scope] in
            try? await Task.sleep(for: wait)
            guard !Task.isCancelled else { return }
            let units = editor.draft.units
            let search = Task.detached(priority: .userInitiated) { try finder.all(in: units, within: scope, most: Self.most) }
            guard let found = try? await withTaskCancellationHandler(operation: { try await search.value }, onCancel: { search.cancel() }), !Task.isCancelled, query == self.query else { return }
            hits = found
            if moving {
                at = found.isEmpty ? nil : found.firstIndex { $0.range.lowerBound >= start } ?? 0
                bring()
            } else {
                // 改过字，停在的那一处可能没了，也可能挪了。
                let select = editor.selection.flatMap { Range($0) }
                at = select.flatMap { select in found.firstIndex { $0.range == select } }
                editor.mark(found.map(\.range), now: at)
            }
        }
    }

    func go(back: Bool) {
        let select = at.map { hits[$0].range } ?? editor.selection.flatMap { Range($0) } ?? 0..<0
        guard let next = Finder.next(select, in: hits, isBackward: back) else { return }
        at = next
        start = hits[next].range.lowerBound
        bring()
    }

    private func bring() {
        editor.mark(hits.map(\.range), now: at)
        if let at { editor.reveal(hits[at].range) }
    }

    /// 文字改了。没找完之前，标着的先跟着字挪。
    func edited(_ moves: Moves) {
        guard isShown else { return }
        scope = scope?.map(moves.range)
        hits = hits.compactMap { hit in moves.kept(hit.range).map { Hit(range: $0, groups: []) } }
        at = nil
        editor.mark(hits.map(\.range), now: nil)
        look(moving: false, after: .milliseconds(120))
    }

    // MARK: 换

    /// 换掉停着的这一处，去下一处。
    func replace() {
        guard let at, let finder = try? Finder(query) else { return go(back: false) }
        guard editor.admits() else { return }
        // 存着的分组可能是改之前的，照现在的字再认一遍。
        let units = editor.draft.units, range = hits[at].range
        let lines = editor.draft.lines, from = lines.start(of: lines.line(at: range.lowerBound)), to = lines.range(of: lines.line(at: max(range.lowerBound, range.upperBound - 1))).upperBound
        guard let hit = try? finder.all(in: units, within: [from..<to]).first(where: { $0.range == range }) else { return look(moving: true) }
        let text = finder.replacement(of: hit, in: units, with: filler)
        editor.change(TextChange(edits: [TextEdit(range: range, text: text)]))
        start = range.lowerBound + text.utf16.count
        look(moving: true, after: .zero)
    }

    /// 找到的都选上，变成几个光标。
    func pickAll() {
        guard let code = editor.code, !hits.isEmpty else { return }
        let ranges = hits.map(\.range)
        close()
        editor.lead(.code)
        code.hold(Carets(ranges))
        code.grab()
    }

    func replaceAll() {
        guard let finder = try? Finder(query) else { return }
        editor.compute { [self] in
            let (scope, filler) = (scope, filler)
            return { units in
                let all = try finder.all(in: units, within: scope)
                return all.isEmpty ? nil : finder.change(all, in: units, with: filler)
            }
        } then: { [self] in look(moving: false, after: .zero) }
    }
}
