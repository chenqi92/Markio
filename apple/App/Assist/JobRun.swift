import MarkioAssist
import MarkioLibrary
import MarkioText
import Observation
import SwiftUI

/// 替人做的一件事：给它看了哪一段，它写了什么，要不要换上。一篇里一次只有一件。
@MainActor @Observable
final class JobRun {
    enum Stage: Equatable {
        /// 等人说要怎么改。
        case asking
        /// 没往这个地址发过，等人点头。
        case allowing(String)
        case running
        case done
        /// 太长断了、停下了，写出来的只有半截，不能拿去换。
        case partial(String)
        case failed(String)
    }

    let job: Job
    private(set) var stage = Stage.running
    /// 要怎么改。
    var words = ""
    let page = AnswerPage()
    /// 旧字新字混在一起，一行一行的。换掉的才有。
    private(set) var lines: [[Compare.Piece]] = []
    /// 一个字都没改。
    private(set) var isSame = false
    private(set) var hasWords = false
    /// 没发出去的几处，没给它看的多少字。
    private(set) var withheld = 0
    private(set) var missing = 0
    /// 原文改过，找不到该换哪里了。
    private(set) var isLost = false
    /// 重来没成，是因为什么。写好的那一份还在。
    private(set) var redo: String?
    /// 给它看的在哪里，前面改了什么跟着挪。
    @ObservationIgnored private(set) var range: Range<Int>
    /// 人选的整段。太长只看了一截的，重来还从这一整段备起，不能把那一截当成全部。
    @ObservationIgnored private var passage: Range<Int>
    /// 重来之前写好的那一份。
    @ObservationIgnored private var old: Written?
    @ObservationIgnored private let editor: Editor
    /// 给它看的时候整篇是什么样，看的是哪一段。放回去之前照着找。
    @ObservationIgnored private var shown: (text: String, range: Range<Int>)?
    @ObservationIgnored private var raw = ""
    @ObservationIgnored private(set) var said = ""
    /// 拿去换掉原文的，和放在后面的。没发出去的那几处对不上，就是空的。
    @ObservationIgnored private var result: String?
    @ObservationIgnored private var addition: String?
    /// 写好的这一份是翻成什么的。
    @ObservationIgnored private var spoken = ""
    /// 这一次说的是要怎么改。
    @ObservationIgnored private var sent: String?
    /// 问的是能不能发到哪一处。
    @ObservationIgnored private var asked: String?
    /// 问的那一刻整篇是什么样。围栏后来没了，账号还是认得出来。
    @ObservationIgnored private var frozen: (text: String, range: Range<Int>)?
    /// 光标在卡片里“怎么改”的那一格。
    @ObservationIgnored var isTyping = false
    /// 收起来了，再按一下什么都不做。
    @ObservationIgnored private var isClosed = false
    @ObservationIgnored private var call: Phone.Call?
    @ObservationIgnored private var work: Task<Void, Never>?
    /// 这段时间里挪了多少次，备料的时候要对得上。
    @ObservationIgnored private var moved: [Moves] = []

    private struct Written {
        var shown: (text: String, range: Range<Int>)?
        var raw: String, said: String, result: String?, addition: String?, lines: [[Compare.Piece]], isSame: Bool, withheld: Int, missing: Int, sent: String?
        var range: Range<Int>, language: String, stage: Stage
    }

    fileprivate init(_ job: Job, _ editor: Editor, _ range: Range<Int>) { (self.job, self.editor, self.range, passage) = (job, editor, range, range) }

    private var mind: Mind { editor.model.store.mind }
    var language: String { mind.saved.language }

    // MARK: 能做什么

    var isRunning: Bool { stage == .running }
    /// 重来的停在半路，原来写好的那一份还能换回来。
    var hasSpare: Bool { if case .partial = stage { old != nil } else { false } }
    /// 有还没放进去的：正写着的、写好了的、打了一半的要求。
    var isPending: Bool { isRunning || hasWords || !words.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty }
    /// 说了“没有”的，没什么好放的。
    private var hasGift: Bool { stage == .done && !editor.isLocked && job.put != .show && !["", "没有"].contains(said.trimmingCharacters(in: .whitespacesAndNewlines.union(.punctuationCharacters))) }
    /// 全给它看过、好好说完了的，才能换掉原文。
    var canSwap: Bool { hasGift && job.on == .selection && result != nil && !isSame && !isLost && missing == 0 }
    var canPlace: Bool { hasGift && addition != nil && !isSame && !(job.on == .selection && isLost) }
    /// 没发出去的那几处，它写丢了、写重了，说不清该放回哪里。
    var isMixed: Bool { stage == .done && job.put != .show && addition == nil }
    var canCopy: Bool { hasWords && !isRunning }
    /// 要紧的那一个按钮。
    var isSwapFirst: Bool { job.put == .replace }
    /// 光标在旁边那一栏的输入框里，⌘ 回车是发那一句。
    var isAside: Bool { editor.model.talk.isTyping }

    // MARK: 做

    /// 到了哪一步。等人点头的、没成的，用读屏的人也要知道。
    private func turn(_ next: Stage) {
        stage = next
        switch next {
        case let .allowing(words): Spoken.say(words)
        case .done, .partial, .failed: Spoken.say(redo ?? outcome)
        case .asking, .running: break
        }
    }

    private var outcome: String {
        switch stage {
        case .done: isSame ? "没有要改的地方" : "\(job.name)写好了"
        case let .partial(why), let .failed(why): why
        default: ""
        }
    }

    /// 摆着一份写好的，或者停在半路、已经有字的。
    var hasDraft: Bool { if case .partial = stage { hasWords } else { stage == .done } }

    /// 说好了要怎么改。正写着的，换了说法才从头来。
    func order() { if !isRunning || words != sent { go() } }

    func go() {
        guard !isClosed else { return }
        if job.needsWords, words.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
            // 写好的一份还摆着。
            if stage != .done { stage = .asking }
            return
        }
        // 写好的，和停在半路、已经有字的，这次没成都要放回来。手上还留着更早写好的，就还留那一份。
        if hasDraft, !hasSpare {
            old = Written(shown: shown, raw: raw, said: said, result: result, addition: addition, lines: lines, isSame: isSame, withheld: withheld, missing: missing, sent: sent, range: range, language: spoken, stage: stage)
        }
        // 地址、密钥也许在设置里改过了。
        guard mind.isReady, let provider = mind.provider, let info = mind.model else {
            halt()
            return fail(mind.complaint ?? "")
        }
        if !mind.isAllowed(provider) {
            if frozen == nil {
                editor.settle()
                (frozen, moved) = ((editor.draft.text, whole), [])
            }
            asked = provider.origin
            return turn(.allowing(Mind.warning(provider)))
        }
        halt()
        editor.settle()
        // 等过人点头的，照问的那一刻的整篇洗。
        let (text, range) = frozen ?? (editor.draft.text, whole)
        if frozen == nil { moved = [] }
        (stage, raw, said, shown, result, addition, lines, isSame, hasWords, isLost, frozen, sent) = (.running, "", "", nil, nil, nil, [], false, false, false, nil, words)
        (withheld, missing, redo, spoken) = (0, 0, nil, language)
        page.replace(with: "")
        let (job, words, language) = (job, words, language), catalogue = mind.catalogue
        guard job.on == .page || !range.isEmpty else { return fail("原来那一段没有了") }
        work = Task {
            let errand = await Self.prepare(job, catalogue, text, range, words, language, provider, info)
            guard !Task.isCancelled else { return }
            // 备料的时候前面打了字，看的那一段跟着挪。
            self.range = moved.reduce(errand.held.range) { $1.range($0) }
            shown = (text, errand.held.range)
            mark()
            (withheld, missing) = (errand.withheld, errand.missing)
            do { await listen(to: mind.phone.ask(errand.ask, key: try await mind.key(for: provider)), errand) } catch { fail(error.localizedDescription) }
        }
    }

    /// 人选的那一段现在是哪里。整篇的，后来添的也算。
    private var whole: Range<Int> { job.on == .page ? 0..<editor.draft.units.count : passage }

    /// 新的一个字都没写出来。手上有写好的就放回来，说一声是因为什么。
    private func fail(_ why: String) {
        if let old { putBack(old, why) } else { turn(.failed(why)) }
    }

    /// 半句不要了，换回原来写好的那一份。
    func takeBack() { if hasSpare, let old { putBack(old, nil) } }

    private func putBack(_ old: Written, _ why: String?) {
        (shown, raw, said, result, addition, lines, isSame, withheld, missing, sent, range) = (old.shown, old.raw, old.said, old.result, old.addition, old.lines, old.isSame, old.withheld, old.missing, old.sent, old.range)
        if old.language != language { mind.change { $0.language = old.language } }
        page.replace(with: old.said)
        (self.old, frozen, isLost, hasWords, spoken, redo) = (nil, nil, false, !old.said.isEmpty, old.language, why)
        mark()
        turn(old.stage)
    }

    /// 洗很长的一篇要一会儿，不在主线程上。停下了就不洗了。
    @concurrent private nonisolated static func prepare(_ job: Job, _ catalogue: Catalogue, _ text: String, _ range: Range<Int>, _ words: String, _ language: String, _ provider: Provider, _ info: ModelInfo) async -> Errand {
        Errand(job, catalogue, text: text, range: range, words: words, language: language, to: provider, info)
    }

    /// 不往那里发。写好的说法还留着。
    func decline() {
        frozen = nil
        if old != nil { fail("没有发") } else if job.needsWords { stage = .asking } else { dismiss() }
    }

    func allow() {
        // 点头的是写着的那个地址，中间换了一家就再问一遍。
        if case .allowing = stage, mind.isReady, let provider = mind.provider, asked == provider.origin { mind.allow(provider) }
        go()
    }

    func speak(_ language: String) {
        mind.change { $0.language = language }
        go()
    }

    private func listen(to call: Phone.Call, _ errand: Errand) async {
        guard !Task.isCancelled else { return call.stop() }
        self.call = call
        for await batch in Batches(call.heard) {
            var over: (End, Fault?)?
            for heard in batch {
                switch heard {
                case let .event(.text(more)): raw += more
                case let .over(end, fault, _, _): over = (end, fault)
                default: break
                }
            }
            guard !Task.isCancelled else { return }
            show(errand.partial(raw))
            if let over { await finish(over.0, over.1, errand) }
        }
    }

    private func show(_ text: String) {
        // 多半只是后面多了几个字，前面排好的不动。
        let old = page.text.utf8
        if text.utf8.starts(with: old) { page.append(String(text[text.utf8.index(text.startIndex, offsetBy: old.count)...])) } else { page.replace(with: text) }
        if !hasWords, !text.isEmpty { hasWords = true }
    }

    private func finish(_ end: End, _ fault: Fault?, _ errand: Errand) async {
        call = nil
        said = errand.tidied(raw, isAfter: job.put != .replace)
        if end == .done { (result, addition) = (errand.result(raw, isAfter: false), errand.result(raw, isAfter: true)) }
        if raw.isEmpty { hasWords = false } else { show(said) }
        switch end {
        case .done where !hasWords: fail("它什么也没写")
        case .done:
            if job.put == .replace, let result, let shown {
                let was = (shown.text as NSString).substring(with: NSRange(shown.range)), pieces = await Task.detached { Compare.mixed(from: was, to: result).lines }.value
                guard !Task.isCancelled else { return }
                (lines, isSame) = (pieces, was == result)
            }
            turn(.done)
        case .stopped where !hasWords: fail("停下了")
        case .stopped: turn(.partial("停下了"))
        case .long: turn(.partial(End.long.words))
        default: if hasWords { turn(.partial(fault?.errorDescription ?? end.words)) } else { fail(fault?.errorDescription ?? end.words) }
        }
        if !hasSpare { old = nil }
    }

    func stop() {
        if let call { call.stop() } else {
            halt()
            fail("停下了")
        }
    }

    /// 不等了，听到什么都不要。
    private func halt() {
        work?.cancel()
        call?.stop()
        (work, call) = (nil, nil)
    }

    func close() {
        isClosed = true
        halt()
        if editor.job === self { editor.job = nil }
        if !editor.finding.isShown { editor.mark([], now: nil) }
    }

    /// 人点了收起来、用掉了。光标原来在卡片里的还给正文，接着打字、撤销都有人接。
    func dismiss() {
        let hadCaret = isTyping
        close()
        #if os(iOS)
        // 手机上不还，省得键盘又冒出来。
        guard editor.model.isDesk else { return }
        #endif
        // 从按键里来的，等这一下按键走完。
        if hadCaret { Task { editor.grab() } }
    }

    /// 没选中的，垫着灰底看得出说的是哪一段。字挪了、查找收起来了，照现在的位置再标。
    func mark() { if !isClosed, job.on == .selection, !editor.finding.isShown { editor.mark([range], now: nil) } }

    // MARK: 放进去

    func follow(_ moves: Moves) {
        (range, passage) = (moves.range(range), moves.range(passage))
        if let last = old { old?.range = moves.range(last.range) }
        if frozen != nil || isRunning && shown == nil { moved.append(moves) }
        mark()
    }

    /// 原来那一段现在在哪里。改过了、有几处一样的说不清，就是空的。
    private var place: Range<Int>? { shown.flatMap { Edits.place(of: $0.range, in: $0.text, now: editor.draft.text) } }

    func swap() {
        guard !isClosed, canSwap, let result, editor.admits() else { return }
        editor.finish()
        guard let at = place else { return isLost = true }
        let text = editor.even(result)
        editor.change(TextChange(edits: [TextEdit(range: at, text: text)], select: at.lowerBound..<at.lowerBound + text.utf16.count))
        dismiss()
    }

    func put() {
        guard !isClosed, canPlace, let addition, editor.admits() else { return }
        editor.finish()
        let gift = editor.even(addition.trimmingCharacters(in: .whitespacesAndNewlines)), text = editor.draft.text as NSString, caret = min(range.upperBound, text.length)
        if job.on == .before, let next = editor.draft.continued(at: caret, with: addition, isBroken: Tidy.isBroken(raw)) {
            // 接着光标往下写。
            let at = caret + next.words.lowerBound..<caret + next.words.upperBound
            editor.change(TextChange(edits: [TextEdit(range: caret..<caret, text: next.text)], select: at.upperBound..<at.upperBound))
            dismiss()
            return editor.reveal(.words(at))
        }
        // 光标在表格、文件头这些里面的续写，也放到那一整块后面。
        var end = job.on == .before ? caret : text.length
        if job.on == .selection {
            guard let at = place else { return isLost = true }
            end = at.upperBound
            // 选到了行末的换行，算这一段的，不算下一段的。
            while end > at.lowerBound, text.substring(with: NSRange(location: end - 1, length: 1)).allSatisfy(\.isNewline) { end -= 1 }
        }
        guard editor.press(.place(block: gift), at: NSRange(location: end, length: 0)) else { return }
        dismiss()
        let now = editor.draft.text as NSString, at = now.range(of: gift, options: .literal, range: NSRange(location: end, length: now.length - end))
        if at.location != NSNotFound { editor.reveal(.words(at.location..<NSMaxRange(at))) }
    }

    func copy() { Clipboard.put((job.put == .replace ? result : addition) ?? said) }
}

extension [Compare.Piece] {
    /// 一行一行拆开。只看得见的才摆，整篇的也不慢。
    var lines: [[Compare.Piece]] {
        var out: [[Compare.Piece]] = [[]]
        for piece in self {
            for (at, text) in piece.text.split(separator: "\n", omittingEmptySubsequences: false).enumerated() {
                if at > 0 { out.append([]) }
                if !text.isEmpty { out[out.count - 1].append(.init(String(text), piece.sort)) }
            }
        }
        return out
    }
}

extension End {
    /// 没好好说完的，对人怎么说。
    var words: String {
        switch self {
        case .done: ""
        case .long: "太长，到这里断了"
        case .refused: "这一段它不肯答"
        case .stopped: "停下了"
        case .cut: "连接断了"
        case .failed, .pause, .tool: "没有答完"
        }
    }
}

extension Editor {
    /// 对选中的、整篇的做一件事。没选就是光标在的那一段。
    func start(_ job: Job) {
        guard model.store.mind.isReady else { return }
        finish()
        guard !isComposing else { return }
        guard let range = range(for: job) else {
            model.trouble = "这里没有字，先选中一段"
            return
        }
        // 只看不改的整篇那几样，在旁边那一栏里说。
        if job.on == .page, job.put == .show { return model.talk.ask(job, about: card) }
        self.job?.close()
        let run = JobRun(job, self, range)
        self.job = run
        // 叫它做事了，就不再是只看一眼，不会让别的一篇顶掉。
        model.tabs.keep(doc)
        run.mark()
        #if os(iOS)
        if !model.isDesk { dropKeys() }
        #endif
        run.go()
    }

    /// 给它看哪一段。没有字的就没有。
    func range(for job: Job) -> Range<Int>? {
        guard let select = selection.flatMap({ Range($0) }) else { return nil }
        let text = draft.text as NSString, range: Range<Int> = switch job.on {
        case .page: 0..<text.length
        case .before: 0..<min(select.upperBound, text.length)
        case .selection where !select.isEmpty: select.clamped(to: 0..<text.length)
        case .selection: passage(at: select.lowerBound)
        }
        // 找到头一个字就够了，整篇的也不用抄一份。
        return text.rangeOfCharacter(from: .whitespacesAndNewlines.inverted, range: NSRange(range)).location == NSNotFound ? nil : range
    }

    /// 光标在的那一段，末尾的换行不算。
    private func passage(at place: Int) -> Range<Int> {
        let own = Range(paragraph(at: place))!, text = draft.text as NSString
        let tail = text.substring(with: NSRange(own)).reversed().prefix(while: \.isNewline).reduce(0) { $0 + String($1).utf16.count }
        return own.lowerBound..<own.upperBound - tail
    }

    /// 选好了模型才有。
    var jobs: [Job] { model.store.mind.isReady ? model.store.mind.catalogue.jobs : [] }

    /// 右键菜单里摆的几组：说选中的，接着写的和说整篇的。没有字好说的不列。
    private var groups: [[Job]] {
        let able = jobs.filter { range(for: $0) != nil }
        return [able.filter { $0.on == .selection }, able.filter { $0.on != .selection }].filter { !$0.isEmpty }
    }

    #if os(macOS)
    var helpMenu: NSMenuItem? {
        let groups = groups
        guard !groups.isEmpty else { return nil }
        let menu = NSMenu()
        for (at, group) in groups.enumerated() {
            if at > 0 { menu.addItem(.separator()) }
            for job in group { menu.addItem(JobItem(job, self)) }
        }
        let item = NSMenuItem(title: "助手", action: nil, keyEquivalent: "")
        item.submenu = menu
        return item
    }

    private final class JobItem: NSMenuItem {
        private let job: Job
        private weak var editor: Editor?

        init(_ job: Job, _ editor: Editor) {
            (self.job, self.editor) = (job, editor)
            super.init(title: job.name, action: #selector(run), keyEquivalent: "")
            target = self
            image = NSImage(systemSymbolName: job.symbol, accessibilityDescription: nil)
        }

        @available(*, unavailable) required init(coder: NSCoder) { fatalError() }

        @objc private func run() {
            let (editor, job) = (editor, job)
            MainActor.assumeIsolated { editor?.start(job) }
        }
    }
    #else
    var helpMenu: UIMenu? {
        let groups = groups
        guard !groups.isEmpty else { return nil }
        return UIMenu(title: "助手", image: UIImage(systemName: Talk.symbol), children: groups.map { group in
            UIMenu(options: .displayInline, children: group.map { job in UIAction(title: job.name, image: UIImage(systemName: job.symbol)) { [weak self] _ in self?.start(job) } })
        })
    }
    #endif
}
