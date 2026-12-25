import Foundation
import MarkioAssist
import MarkioLibrary
import Observation

/// 问的时候带着的一样。
enum Carry: Hashable, Codable {
    /// 正开着的这一篇，换了一篇就跟着换。
    case here
    case selection, tabs
    case folder(Where), tag(String), library
    case doc(DocID)

    /// 在一大片里找，不是整篇带着。一次只能有一样。
    var isWide: Bool {
        switch self {
        case .folder, .tag, .library: true
        default: false
        }
    }
}

/// 问的那一刻带着的，一样样落了实。选中的还没洗，洗好了才和对话一起存。
private enum Pack { case load(Load), part(text: String, Range<Int>, label: String) }

/// 刚做过的一样。连点两下只算一下。
enum Deed: Hashable { case placed(UUID, in: DocID), saved(UUID) }

/// 正说着的一轮。应用要走了，手上有多少存多少。
@MainActor
private final class Half {
    var turn: Chat.Turn
    let own: Chat, old: Showing?, before: Chat.Turn?
    init(_ turn: Chat.Turn, _ own: Chat, instead old: Showing?, before: Chat.Turn? = nil) { (self.turn, self.own, self.old, self.before) = (turn, own, old, before) }

    /// 重来的还没说出话、接着说的还没多出来，旧的那一份好好的，不去换它。
    var now: Chat.Turn? {
        if let before, turn.answer == before.answer, turn.steps == before.steps { return nil }
        return old?.turn.hasWords == true && !turn.hasWords ? nil : turn.half
    }
}

/// 一轮问答在屏幕上的样子。字直接添进 `page`，别的变得少，界面照着画。
@MainActor @Observable
final class Showing: Identifiable {
    fileprivate(set) var turn: Chat.Turn
    let page: AnswerPage
    /// 还在说。
    fileprivate(set) var isLive: Bool
    fileprivate(set) var hasWords: Bool
    fileprivate(set) var began = Date.now
    /// 写进去的，一批一批，还能撤销。
    fileprivate var reports: [(ids: Set<UUID>, report: ReplaceReport)] = []
    var canUndo: Bool { !reports.isEmpty }
    var isWriting = false
    /// 正在重来的时候是空字，新的一个字都没有就放回来，说是因为什么。
    fileprivate(set) var redo: String?
    /// 重来的那一回翻了很多、还没说出话来，也留着，能接着说。
    fileprivate(set) var next: Showing?
    nonisolated let id: UUID

    fileprivate init(_ turn: Chat.Turn, isLive: Bool = false, known: Set<Int>) {
        (self.turn, self.isLive, hasWords, id) = (turn, isLive, !turn.answer.isEmpty, turn.id)
        page = AnswerPage(turn.answer, numbers: known)
    }

    /// 正在想，还没开口。
    var isThinking: Bool { isLive && !hasWords && turn.steps.allSatisfy(\.isDone) }

    /// 除了字以外变了什么。
    fileprivate func catchUp(_ now: Chat.Turn) {
        if !hasWords, !now.answer.isEmpty { hasWords = true }
        if now.steps != turn.steps { turn.steps = now.steps }
        if now.proposals != turn.proposals { turn.proposals = now.proposals }
        if now.thinking != turn.thinking { turn.thinking = now.thinking }
        if now.thought != turn.thought { turn.thought = now.thought }
    }

    fileprivate func set(_ state: Proposal.State, for ids: Set<UUID>) { for at in turn.proposals.indices where ids.contains(turn.proposals[at].id) { turn.proposals[at].state = state } }
    fileprivate func set(_ state: Proposal.State, at id: UUID) { set(state, for: [id]) }
    fileprivate func finish(_ now: Chat.Turn) { (turn, isLive, hasWords) = (now, false, !now.answer.isEmpty) }

    /// 别的窗口里已经定了的，这边跟着。
    fileprivate func match(_ now: Chat.Turn) {
        for one in now.proposals { if let at = turn.proposals.firstIndex(where: { $0.id == one.id }), turn.proposals[at].state != one.state { turn.proposals[at].state = one.state } }
    }
}

/// 一个窗口里的对话。停下来、收起那一栏，说到一半的都还在。
@MainActor @Observable
final class Talk {
    @ObservationIgnored private weak var model: AppModel?
    /// 窗口也许先没了，正说着的还要靠它存好。
    @ObservationIgnored private let store: Store
    /// 露着那一栏。
    var isOpen = false { didSet { touched() } }
    /// 摆在正文旁边，盖在正文上面，还是手机上的一整页。
    enum Cover { case beside, above, page }
    @ObservationIgnored var cover = Cover.beside
    /// 它盖着正文，跳走、放进去以后要让开才看得见。
    private var isCovering: Bool { cover != .beside }
    /// 正一整页盖着，要说的话由它来说。
    var isPage: Bool { isOpen && cover == .page }
    /// 那一整页收完了接着做的。
    @ObservationIgnored private var after: (() -> Void)?
    /// 光标在输入框里，这时候回车是说话，不是点正文里的卡片。
    var isTyping = false
    /// 光标要到输入框里去，叫一次加一。
    private(set) var asks = 0
    var words = "" { didSet { if words != oldValue { touched() } } }
    private(set) var carries: [Carry] = [.here] { didSet { touched() } }
    /// 重开以后，原来选中的那几个字没法照旧带着。
    private(set) var hasLost = false
    private(set) var chat = Chat() { didSet { if chat.id != oldValue.id { touched() } } }
    private(set) var turns: [Showing] = []
    /// 要先点一下头：会发到哪里。
    private(set) var asking: String?
    /// 存着的对话变过几次，列表看着它重取。
    private(set) var filed = 0
    private(set) var isBusy = false
    /// 正说着的时候又叫它做的一件，说完接着问。只记最后一件。
    private(set) var next: (name: String, ask: () -> Void)?
    private(set) var just: Set<Deed> = []
    /// 刚存成的那一篇。它盖着正文的时候不跳过去，说一声存在哪里。
    private(set) var stored: DocCard?
    @ObservationIgnored private var call: Dialogue.Call?
    @ObservationIgnored private var work: Task<Void, Never>?
    /// 问的是哪一处，点了头以后接着做什么。
    @ObservationIgnored private var held: (origin: String?, then: () -> Void)?
    /// 没存进去的几段。
    private var unsaved: Set<UUID> = []
    var isUnsaved: Bool { !unsaved.isEmpty }
    /// 正说着的几轮，翻走了还没收尾的也在。
    @ObservationIgnored private var halves: [UUID: Half] = [:]
    /// 最近叫的那一次存。先叫的先存，半截的不会盖掉说完的。
    @ObservationIgnored private var filing: Task<Bool, Never>?
    /// 正往笔记里写的。
    @ObservationIgnored private var works: [UUID: Task<Void, Never>] = [:]
    /// 照上次的放好了，从这以后才记。
    @ObservationIgnored private var isRestored = false
    /// 上次说到的那一段，正在读。
    @ObservationIgnored private var coming: UUID?
    @ObservationIgnored private var noting: Task<Void, Never>?

    init(_ model: AppModel) {
        (self.model, store) = (model, model.store)
        store.talks.add(self)
    }

    private var mind: Mind { store.mind }

    // MARK: 开和收

    func toggle() { isOpen ? close() : open() }

    static let symbol = "text.bubble"

    func open() {
        // 选着字叫出来的，多半是要问它。
        if let editor, let select = editor.selection, select.length > 0, !carries.contains(.selection), turns.isEmpty { carries.append(.selection) }
        show()
    }

    private func show() {
        isOpen = true
        if model?.isDesk == true { model?.showsOutline = false }
        asks += 1
    }

    func close() { (isOpen, stored) = (false, nil) }

    /// 叫它改正文。它盖着正文的，等它收完再开始，不然系统又把键盘还给正文，卡片就没地方了。
    func begin(_ job: Job, in editor: Editor) {
        guard isCovering, !(job.on == .page && job.put == .show) else { return editor.start(job) }
        uncover {
            #if os(iOS)
            editor.dropKeys()
            #endif
            editor.start(job)
        }
    }

    /// 让开，露出正文再接着做。
    private func uncover(then go: @escaping () -> Void) {
        let isPage = isPage
        if isPage { after = go }
        close()
        if !isPage { go() }
    }

    /// 那一整页收完了。
    func closed() {
        let go = after
        after = nil
        go?()
    }

    /// 这个窗口自己的那一个。同一篇也许在别的窗口里也开着，那边的光标不是这边的。
    var editor: Editor? { model.flatMap { model in model.doc.flatMap(model.editing) } }

    // MARK: 带着什么

    func carry(_ one: Carry) {
        hasLost = false
        guard !carries.contains(one) else { return }
        if one.isWide { carries.removeAll(where: \.isWide) }
        carries.append(one)
    }

    func drop(_ one: Carry) { carries.removeAll { $0 == one } }

    func name(_ one: Carry) -> String? {
        guard let model else { return nil }
        switch one {
        case .here: return model.doc.flatMap(model.known)?.name
        case .selection:
            // 选区自己变了不出声，跟着光标那几个数听。
            _ = editor?.caret
            guard let editor, let select = editor.selection, select.length > 0 else { return nil }
            return "选中的 \(Room.count(editor.words(in: select))) 字"
        case .tabs: return model.tabs.list.isEmpty ? nil : "开着的 \(model.tabs.list.count) 篇"
        case let .folder(own): return own.path.isEmpty ? model.place(own.place)?.name : own.name
        case let .tag(name): return "#" + name
        case .library: return "整个库"
        case let .doc(id): return model.known(id)?.name
        }
    }

    // MARK: 说

    var canSend: Bool { !isBusy && mind.isReady && !words.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty }

    func send() {
        guard canSend else { return }
        permit { [self] in
            // 等着点头的时候也许又改了几个字，照点头那一刻的发。
            let said = words.trimmingCharacters(in: .whitespacesAndNewlines)
            guard !isBusy, !said.isEmpty else { return }
            (words, hasLost, stored) = ("", false, nil)
            start(said, carries.compactMap(name), pack())
        }
    }

    /// 替人做的事里只看不改的那几样，在这里问。只说这一篇，标签上摆着什么都不管，也不动。
    func ask(_ job: Job, about card: DocCard) {
        guard mind.isReady else { return }
        if !isOpen { show() }
        // 上一句还没答完的，答完接着问，不能悄悄没了。
        if isBusy { return next = (job.name, { [weak self] in self?.ask(job, about: card) }) }
        permit { [self] in if !isBusy { start(job.name, [card.name], [.load(.doc(card.id, name: card.name))]) } }
    }

    /// 没往这个地址发过，先问一句。
    private func permit(_ then: @escaping () -> Void) {
        guard mind.isReady, let provider = mind.provider else { return }
        if mind.isAllowed(provider) { return then() }
        (asking, held) = (Mind.warning(provider), (provider.origin, then))
        Spoken.say(Mind.warning(provider))
    }

    func answer(_ isYes: Bool) {
        let own = held
        (asking, held) = (nil, nil)
        guard isYes, let own, let provider = mind.provider else { return }
        // 点头的是写着的那个地址。这中间换了一家，就照新的再问。
        if own.origin == provider.origin { mind.allow(provider) }
        permit(own.then)
    }

    /// `packs` 是要带的几样，空的是说不清当时带着什么。`old` 是重来的那一轮，它有话的先留着，等新的说出字来再换；它的改动已经写进笔记了的，另起一问。
    private func start(_ said: String, _ names: [String], _ packs: [Pack]?, instead old: Showing? = nil) {
        guard let provider = mind.provider, let info = mind.model else { return }
        isBusy = true
        let isNew = old?.turn.proposals.contains { $0.state == .written } ?? false, instead = isNew ? nil : old
        // 当时带着的一个字不少。没真发出去过的，照当时带着的那几样重新备料。
        let same = old.flatMap { chat.again($0.turn, isNew: isNew, usesTools: mind.saved.usesTools, mind.catalogue, library, to: provider, info) }
        // 先把问的话摆上去，备料要一小会儿。
        let known = Set(chat.turns.flatMap(\.cites).map(\.number)), first = Showing(Chat.Turn(question: said, carried: names), isLive: true, known: known)
        first.turn.loads = old?.turn.loads
        let half = Half(first.turn, chat, instead: instead)
        halves[first.id] = half
        if let instead {
            (instead.redo, instead.next) = ("", nil)
            if !instead.turn.hasWords { take(first, instead: instead) }
        } else { turns.append(first) }
        var past = chat
        if let instead { past.turns = Array(chat.turns.prefix { $0.id != instead.id }) }
        work = Task { [chat, past] in
            do {
                var ready = same
                if ready == nil {
                    guard let packs else { throw Trouble(.notFound, "当时带的几样不在了") }
                    let loads = await Self.wash(packs)
                    (first.turn.loads, half.turn.loads) = (loads, loads)
                    keep(half)
                    ready = try await past.ready(try await prompt(said, names, loads), mind.catalogue, library, to: provider, info)
                    // 叫停了的，备好的不作数：停下以后洗的都当成不能发的，重来的时候从头备。
                    try Task.checkCancellation()
                }
                // 备料的时候窗口没了，就不发了。
                guard let ready, model != nil else { throw CancellationError() }
                await run(ready, first, chat, provider, instead: instead)
            } catch {
                var turn = first.turn
                if !(error is CancellationError) { (turn.end, turn.trouble) = (.failed, error.localizedDescription) } else { turn.end = .stopped }
                await finish(turn, first, chat, instead: instead)
            }
        }
    }

    /// 新的有字了，换在原处。
    private func take(_ new: Showing, instead old: Showing) { if let at = turns.firstIndex(where: { $0 === old }) { turns[at] = new } }

    private var library: Library { store.library }

    /// 一边听一边摆。字攒一小会儿再添，不为每一包都排一遍。
    private func run(_ ready: Chat.Ready, _ showing: Showing, _ own: Chat, _ provider: Provider, instead old: Showing? = nil, before: Chat.Turn? = nil) async {
        var live = ready.live
        live.call(it: showing.id)
        let half = Half(live.turn, own, instead: old, before: before)
        halves[showing.id] = half
        keep(half)
        showing.page.numbers = Set((own.turns.flatMap(\.cites) + live.turn.cites).map(\.number))
        (showing.turn.withheld, showing.turn.missing, showing.turn.dropped, showing.turn.bared) = (live.turn.withheld, live.turn.missing, live.turn.dropped, live.turn.bared)
        guard let ask = ready.ask else {
            showing.page.append(live.turn.answer)
            return await finish(live.turn, showing, own, instead: old)
        }
        let key: String?
        do { key = try await mind.key(for: provider) } catch {
            var turn = live.turn
            (turn.end, turn.trouble) = (.failed, error.localizedDescription)
            return await finish(turn, showing, own, instead: old, before: before)
        }
        guard !Task.isCancelled else {
            live.hear(.over(.stopped, nil, said: []))
            return await finish(live.turn, showing, own, instead: old, before: before)
        }
        let call = Dialogue(mind.phone, key: key).run(ask, desk: ready.desk)
        self.call = call
        var fresh = "", kept = ContinuousClock.now
        func pour() {
            showing.page.append(fresh)
            showing.catchUp(live.turn)
            (fresh, half.turn) = ("", live.turn)
            // 隔一会儿存一次，说到一半没了也丢不了几个字。
            if kept.duration(to: .now) > .seconds(2.5) {
                kept = .now
                keep(half)
            }
            if let old, live.turn.hasWords { take(showing, instead: old) }
        }
        for await batch in Batches(call.heard) {
            for heard in batch {
                live.hear(heard)
                fresh += live.fresh
            }
            pour()
        }
        await finish(live.turn, showing, own, instead: old, before: before)
    }

    /// `own` 是问的时候那一段对话。人也许已经翻到别的一段去了，话还记在原来那里。
    /// `before` 是接着说之前的样子。
    private func finish(_ turn: Chat.Turn, _ showing: Showing, _ own: Chat, instead old: Showing? = nil, before: Chat.Turn? = nil) async {
        showing.finish(turn)
        halves[showing.id] = nil
        let isHere = turns.contains { $0 === showing || $0 === old }
        if isHere {
            (isBusy, call, work) = (false, nil, nil)
            // 翻到别的一段去了的，那边停下来不用念。
            Spoken.say(turn.end == .done ? "答完了" : turn.trouble ?? turn.end.words)
        }
        defer { goNext() }
        let why = turn.end == .stopped ? nil : turn.trouble ?? (turn.end == .done ? "它什么也没说" : turn.end.words)
        if let before, turn.end != .done, turn.answer == before.answer, turn.steps == before.steps {
            // 接着说没说出来，还回到能接着说的样子。
            showing.finish(before)
            if let old { (old.redo, old.next) = (why ?? before.trouble ?? before.end.words, showing) } else { showing.redo = why }
            return
        }
        if let old, old.turn.hasWords {
            // 新的一个字都没有，旧的留着。翻到过东西的还能接着说。
            if !turn.hasWords {
                old.next = turn.canGoOn ? showing : nil
                return old.redo = old.next == nil ? why : why ?? turn.end.words
            }
            take(showing, instead: old)
        }
        if isHere {
            // 后面接着问的马上要带着它，不等存好。
            if let at = chat.turns.firstIndex(where: { $0.id == turn.id || $0.id == old?.id }) { chat.turns[at] = turn.kept } else { chat.turns.append(turn.kept) }
        }
        _ = await file(turn, in: own, instead: old?.id).value
    }

    /// 说着的时候又叫它做的那一件。
    private func goNext() {
        guard !isBusy, let one = next else { return }
        next = nil
        one.ask()
    }

    /// 只存这一轮。同一段对话也许开在两个窗口里，那边添的合到一起。存进去了是真。
    private func file(_ turn: Chat.Turn, in own: Chat, instead old: UUID? = nil, isHalf: Bool = false) -> Task<Bool, Never> {
        let last = filing, chats = mind.chats
        let one = Task { () -> Bool in
            _ = await last?.value
            var own = own
            do {
                var now = try await chats.put(turn, in: own, instead: old, isHalf: isHalf)
                if now == nil, !isHalf, own.id == chat.id {
                    // 说着的时候，这一段在别的窗口里删了。从这一句起另算一段，不然后面说的都存不进去。
                    own = Chat()
                    (chat, turns) = (own, turns.filter { $0.id == turn.id })
                    now = try await chats.put(turn, in: own)
                }
                guard let now else { return true }
                unsaved.remove(own.id)
                if isHalf { return true }
                align(now)
            } catch {
                unsaved.insert(own.id)
                if isHalf { return false }
                if let now = await chats.open(own.id) { align(now) }
                filed += 1
                return false
            }
            filed += 1
            return true
        }
        filing = one
        return one
    }

    /// 说到一半的先存下。
    private func keep(_ half: Half) { if let now = half.now { _ = file(now, in: half.own, instead: half.old?.id, isHalf: true) } }

    /// 还有正往外说的，翻走了还没收尾的也算。
    var isSpeaking: Bool { !halves.isEmpty }

    /// 应用要走了、窗口要关了：说到一半的、没存进去的、停在哪里，都存好。
    func save() async {
        halves.values.forEach(keep)
        _ = await filing?.value
        if isUnsaved { await saveAgain() }
        await note()
    }

    /// 正往笔记里写的，等它写完、记好。
    func settled() async { for one in works.values { await one.value } }

    /// 窗口关了：正说着的停在这里，它自己会存好。
    func shut() {
        next = nil
        stop()
        (asking, held) = (nil, nil)
    }

    /// 没存进去的再存一次。
    func saveAgain() async {
        for id in unsaved { if (try? await mind.chats.save(id)) != nil { unsaved.remove(id) } }
        filed += 1
    }

    /// 别的窗口里添的几轮也摆上，这边还在说的不动。
    private func align(_ now: Chat) {
        // 晚回来的旧一份不算。
        guard now.id == chat.id, now.turns.count >= chat.turns.count else { return }
        chat = now
        let old = Dictionary(turns.map { ($0.id, $0) }) { $1 }
        var known = Set<Int>(), next: [Showing] = now.turns.map { turn in
            known.formUnion(turn.cites.map(\.number))
            guard let one = old[turn.id] else { return Showing(turn, known: known) }
            if !one.isLive, !one.isWriting { one.match(turn) }
            return one
        }
        next += turns.filter { one in one.isLive && !now.turns.contains { $0.id == one.id } }
        if !next.elementsEqual(turns, by: ===) { turns = next }
    }

    /// 翻到别的一段去。正说着的停下，它自己会记好。
    private func leave() {
        stop()
        (isBusy, call, work, asking, held, next, stored) = (false, nil, nil, nil, nil, nil, nil)
    }

    /// 停在这里，已经出来的字留着。还在备料的，备到一半也停。
    func stop() {
        call?.stop()
        if call == nil { work?.cancel() }
    }

    /// 洗很长的一篇要一会儿，不在主线程上。停下了就不洗了。
    @concurrent private nonisolated static func wash(_ text: String) async throws -> Cleaned {
        let clean = Cleaned(cleaning: text)
        try Task.checkCancellation()
        return clean
    }

    /// 选中的洗好才存得。停下了也洗完，重来的时候还要它。
    @concurrent private nonisolated static func wash(_ packs: [Pack]) async -> [Load] {
        packs.map { pack in
            switch pack {
            case let .load(load): load
            case let .part(text, range, label): .part(Cleaned(keeping: text, range), label: label)
            }
        }
    }

    /// 标签上摆着的几样现在是什么。没摆出来的不算。
    private func pack() -> [Pack] {
        guard let model else { return [] }
        func doc(_ id: DocID) -> [Pack] { model.known(id).map { [.load(.doc(id, name: $0.name))] } ?? [] }
        return carries.flatMap { one -> [Pack] in
            switch one {
            case .here: return model.doc.map(doc) ?? []
            case .selection:
                editor?.settle()
                guard let editor, let select = editor.selection.flatMap({ Range($0) }), !select.isEmpty else { return [] }
                return [.part(text: editor.draft.text, select, label: label(editor.card) + "（选中的一段）")]
            case .tabs: return model.tabs.list.map { .load(.doc($0.id, name: $0.name)) }
            case let .doc(id): return doc(id)
            case let .folder(own): return [.load(.wide(.folder(own.path, in: own.place), tag: nil))]
            case let .tag(name): return [.load(.wide(.all, tag: name))]
            case .library: return [.load(.wide(.all, tag: nil))]
            }
        }
    }

    /// 对它叫什么：几处来源时前面写上是哪一处。
    private func label(_ card: DocCard) -> String {
        card.isLoose ? card.file : store.places.count > 1 ? "\(store.places.first { $0.id == card.place }?.name ?? "")/\(card.path)" : card.path
    }

    /// 把带着的东西取齐。大的在后台洗。
    private func prompt(_ said: String, _ names: [String], _ loads: [Load]) async throws -> Prompt {
        guard let model else { throw CancellationError() }
        var (materials, scope, tag, seen) = ([Material](), Scope?.none, String?.none, Set<DocID>())
        for one in loads {
            switch one {
            case let .doc(id, name):
                guard seen.insert(id).inserted else { continue }
                // 不在了就说一声，不能悄悄少带一样。
                guard let card = await (try? model.find(id)) ?? model.editing(id)?.card else {
                    try Task.checkCancellation()
                    throw Trouble(.notFound, "当时带的“\(name)”不在了")
                }
                // 图片这些没有字。
                guard [.doc, .text].contains(FileNode.Kind.of(card.file)) else { continue }
                let open = model.editing(id) ?? store.editors([id]).first
                open?.settle()
                let text = if let open { open.draft.text } else { try await library.open(id, quietly: true).text }
                materials.append(Material(label: label(card), text: try await Self.wash(text)))
            case let .part(clean, label): materials.append(Material(label: label, text: clean))
            case let .wide(own, name): (scope, tag) = (own, name)
            }
        }
        // 刚写的字也要找得到。
        if scope != nil { await store.saveAll() }
        // 说的正好是那几样的名字，就照那几样的说法问。要去一大片里找的不换，那句吩咐不是要找的东西。
        let job = scope == nil ? mind.catalogue.jobs.first { $0.put == .show && $0.name == said } : nil
        var out = Prompt(job?.order() ?? said, name: said, carried: names, materials: materials, scope: scope, tag: tag, usesTools: mind.saved.usesTools && scope != nil)
        (out.loads, out.finds) = (loads, store.near.finder)
        return out
    }

    // MARK: 说完以后

    /// 这一句再问一遍。前面的不动。
    func again(_ showing: Showing) {
        guard !isBusy, !showing.isWriting, turns.last === showing else { return }
        permit { [self] in if !isBusy, !showing.isWriting, turns.last === showing { start(showing.turn.question, showing.turn.carried, showing.turn.packed?.map(Pack.load), instead: showing) } }
    }

    /// 太长断了，接着说。
    func goOn(_ showing: Showing) {
        let own = showing.next ?? showing
        guard !isBusy, !showing.isWriting, own.turn.canGoOn else { return }
        permit { [self] in
            guard !isBusy, !showing.isWriting, let provider = mind.provider, let info = mind.model, turns.last === showing else { return }
            isBusy = true
            let old = own === showing ? nil : showing
            var past = chat
            if let old {
                (old.redo, old.next) = ("", nil)
                // 旧的那一句还摆着，不算前面说过的。
                past.turns = Array(chat.turns.prefix { $0.id != old.id })
            }
            (own.isLive, own.redo) = (true, nil)
            let ready = past.more(own.turn, usesTools: mind.saved.usesTools, mind.catalogue, library, to: provider, info)
            work = Task { [chat, before = own.turn] in await run(ready, own, chat, provider, instead: old, before: before) }
        }
    }

    /// 从这里起新的一段。
    func fresh() {
        leave()
        (chat, turns, carries, hasLost, coming) = (Chat(), [], [.here], false, nil)
        asks += 1
    }

    func load(_ id: UUID) async {
        for talk in store.talks.allObjects where talk !== self {
            _ = await talk.filing?.value
        }
        guard id != chat.id, let old = await mind.chats.open(id) else { return }
        leave()
        coming = nil
        show(old)
    }

    private func show(_ old: Chat) {
        chat = old
        var known = Set<Int>()
        turns = old.turns.map { turn in
            known.formUnion(turn.cites.map(\.number))
            return Showing(turn, known: known)
        }
    }

    func rename(_ id: UUID, to name: String) async {
        await model?.attempt { try await mind.chats.rename(id, to: name) }
        if id == chat.id, let now = await mind.chats.open(id) { chat.name = now.name }
        filed += 1
    }

    func delete(_ id: UUID) async {
        if id == chat.id { fresh() }
        unsaved.remove(id)
        await model?.attempt { try await mind.chats.delete(id) }
        filed += 1
        for talk in store.talks.allObjects where talk !== self { talk.lost(id) }
    }

    /// 别的窗口里删掉了一段。这边正开着它，就换成新的；还在说的等说完再换，见 `file`。
    private func lost(_ id: UUID) {
        unsaved.remove(id)
        if coming == id { coming = nil }
        if id == chat.id, !isBusy { (chat, turns, asking, held, stored) = (Chat(), [], nil, nil, nil) }
        filed += 1
    }

    /// 整段对话存成一篇笔记。
    func keep(_ id: UUID) async {
        await once(.saved(id)) { [self] in
            guard let model, let one = id == chat.id ? chat : await mind.chats.open(id) else { return false }
            return await save(one.note, as: one.title, model)
        }
    }

    /// 只存这一条回答。
    func keep(_ showing: Showing) async {
        await once(.saved(showing.id)) { [self] in
            guard let model else { return false }
            let title = showing.turn.kept.question.split(whereSeparator: \.isNewline).first.map(String.init) ?? "回答"
            return await save("# \(title)\n\n" + Chat.linked(showing.turn.answer, cites).trimmingCharacters(in: .newlines) + "\n", as: String(title.prefix(40)), model)
        }
    }

    private func save(_ text: String, as name: String, _ model: AppModel) async -> Bool {
        guard let room = model.room else {
            model.trouble = "没有能写的来源，先添加一个文件夹"
            return false
        }
        let last = model.doc
        // 它盖着正文的、一次只看一篇的，不跳过去：底下正看着的那一篇和它的卡片都留着。
        guard isCovering || !model.isDesk else {
            await model.create(in: room.place, folder: room.path, name: name, text: text)
            return model.doc != last
        }
        stored = await model.add(in: room.place, folder: room.path, name: name, text: text)
        if let stored { Spoken.say("存成了“\(stored.name)”") }
        return stored != nil
    }

    /// 去看刚存成的那一篇。
    func visit(_ card: DocCard) {
        if isCovering { close() }
        model?.show(card.id)
    }

    /// 连点两下只做一遍。做成了，过一会儿才能再来；没做成，马上能再点。
    private func once(_ deed: Deed, _ work: () async -> Bool) async {
        guard just.insert(deed).inserted else { return }
        if await work() { rest(deed) } else { just.remove(deed) }
    }

    private func rest(_ deed: Deed) {
        Task {
            try? await Task.sleep(for: .seconds(1.5))
            just.remove(deed)
        }
    }

    private var cites: [Cite] { chat.turns.flatMap(\.cites) }

    /// 放到正开着的那一篇的光标处。
    func insert(_ showing: Showing) {
        guard let editor, !editor.isLocked, !hasPlaced(showing) else { return }
        // 拼到一半的字先定下来，不然放不进去。
        editor.finish()
        let gift = editor.even(Chat.linked(showing.turn.answer, cites).trimmingCharacters(in: .whitespacesAndNewlines))
        guard editor.press(.place(block: gift)) else {
            model?.trouble = "没有放进去，再点一下试试"
            return
        }
        just.insert(.placed(showing.id, in: editor.doc))
        rest(.placed(showing.id, in: editor.doc))
        guard isCovering else { return }
        // 让开，看得见放在哪里。
        uncover { if let end = editor.selection.map(NSMaxRange) { editor.glance(at: max(0, end - gift.utf16.count)..<end) } }
    }

    /// 刚往正开着的这一篇里放过。
    func hasPlaced(_ showing: Showing) -> Bool { editor.map { just.contains(.placed(showing.id, in: $0.doc)) } ?? false }

    func copy(_ showing: Showing) { Clipboard.put(Chat.linked(showing.turn.answer, cites)) }

    /// 点了回答里的链接、编号。
    func follow(_ goal: Goal, _ openURL: (URL) -> Void) {
        guard let model else { return }
        if goal.isExternal {
            // 别人写的地址，只认网页和邮箱。
            if let url = URL(string: goal.target), ["http", "https", "mailto"].contains(url.scheme?.lowercased()) { openURL(url) }
            return
        }
        if goal.target.hasPrefix("["), let number = Int(goal.target.dropFirst().dropLast()), let cite = cites.first(where: { $0.number == number }) ?? turns.last?.turn.cites.first(where: { $0.number == number }) {
            if isCovering { close() }
            Task { await jump(to: cite, model) }
            return
        }
        Task {
            guard let id = await find(goal.target) else { return model.trouble = "找不到“\(goal.target)”" }
            if isCovering { close() }
            model.show(id, at: goal.anchor.map(AppModel.Spot.heading))
        }
    }

    /// 编号指着哪一篇，念给用读屏的人听。
    func source(_ number: Int) -> String? { (cites.first { $0.number == number } ?? turns.last?.turn.cites.first { $0.number == number })?.name }

    /// 引过的那一段。后来挪了地方的跟过去，改掉了的说一声。
    private func jump(to cite: Cite, _ model: AppModel) async {
        guard let words = cite.words, !words.isEmpty else { return model.show(cite.doc, at: cite.range) }
        // 刚写的字也算。
        await model.store.saveAll()
        guard let place = try? await library.place(of: words, was: cite.range, in: cite.doc) else {
            model.show(cite.doc)
            return model.trouble = "这一段后来改过了"
        }
        model.show(cite.doc, at: place)
    }

    /// 它写的路径，几处来源时前面带着来源的名字。
    private func find(_ target: String) async -> DocID? {
        guard let model else { return nil }
        let path = target.hasSuffix(".md") ? String(target.dropLast(3)) : target, cards = model.docs.filter { $0.original == nil }
        func plain(_ card: DocCard) -> String { card.folder.isEmpty ? card.stem : card.folder + "/" + card.stem }
        return cards.first { plain($0) == path }?.id ?? cards.first { "\(model.place($0.place)?.name ?? "")/\(plain($0))" == path }?.id ?? cards.first { $0.stem == path || $0.name == path }?.id
    }

    // MARK: 提议的改动

    /// 点了才写。走全库替换那条路，写之前核对过，几处能一起撤销。
    func write(_ ids: Set<UUID>, in showing: Showing) async {
        await settle(showing) { [self] model, own in
            let mine = mind.claim(ids)
            defer { mind.release(mine) }
            // 别的窗口里刚写过的，这边不再写一遍。
            if let now = await mind.chats.open(own.id)?.turns.first(where: { $0.id == showing.id }) { showing.match(now) }
            let some = showing.turn.proposals.filter { mine.contains($0.id) && $0.state == .waiting }
            guard !some.isEmpty else { return }
            // 先记下正在写。写到一半应用没了，重开以后也不会再写一遍。
            let spots = Set(some.map(\.id))
            showing.set(.writing, for: spots)
            guard await file(showing.turn, in: own).value else {
                showing.set(.waiting, for: spots)
                _ = await file(showing.turn, in: own).value
                return model.trouble = "这段对话存不进去，先没有写"
            }
            // 开着的几篇先存好，不然写进去的和手上的对不上。
            await store.saveAll()
            let report = await library.apply(some.map(\.change))
            for one in some {
                let why = report.skipped.first { $0.place == one.change.place && $0.path == one.change.path }?.why
                showing.set(why.map(Proposal.State.failed) ?? .written, at: one.id)
            }
            if report.canUndo { showing.reports.append((spots, report)) }
            _ = await file(showing.turn, in: own).value
        }
    }

    func drop(_ id: UUID, in showing: Showing) async {
        await settle(showing) { [self] _, own in
            showing.set(.dropped, at: id)
            _ = await file(showing.turn, in: own).value
        }
    }

    /// 从后往前一批一批退。没退成的还算写进去了，后面还能再退。
    func undo(_ showing: Showing) async {
        guard showing.canUndo else { return }
        await settle(showing) { [self] model, own in
            let mine = mind.claim(Set(showing.turn.proposals.map(\.id)))
            defer { mind.release(mine) }
            await store.saveAll()
            var (kept, why) = ([(ids: Set<UUID>, report: ReplaceReport)](), [String]())
            for (ids, report) in showing.reports.reversed() {
                let back = await library.undo(report), left = report.left(after: back)
                let gone = showing.turn.proposals.filter { ids.contains($0.id) && $0.state == .written && left?.holds($0.change) != true }
                showing.set(.waiting, for: Set(gone.map(\.id)))
                if let left { kept.insert((ids, left), at: 0) }
                why += back.skipped.map { "\(Where(place: $0.place, path: $0.path).name)：\($0.why)" }
            }
            showing.reports = kept
            if !why.isEmpty { model.trouble = why.joined(separator: "\n") }
            _ = await file(showing.turn, in: own).value
        }
    }

    /// 一点就锁上，做完再放开。
    private func settle(_ showing: Showing, _ work: @escaping @MainActor (AppModel, Chat) async -> Void) async {
        guard let model, !showing.isWriting, !showing.isLive else { return }
        showing.isWriting = true
        let id = UUID(), one = Task { [chat] in await work(model, chat) }
        works[id] = one
        await one.value
        (works[id], showing.isWriting) = (nil, false)
        await model.attempt { try await model.refresh() }
    }

    // MARK: 收走再回来

    private var stand: Stand { Stand(isOpen: isOpen, chat: turns.isEmpty ? coming : chat.id, words: words, carries: carries) }

    /// 变了，停一下就记下来。
    private func touched() {
        guard isRestored, noting == nil else { return }
        noting = Task {
            try? await Task.sleep(for: .milliseconds(500))
            noting = nil
            await note()
        }
    }

    /// 记着哪个窗口的。由它来记开着什么的那个窗口，另外记一份，窗口的名字没留下来时照它。
    func note() async {
        guard isRestored, let model else { return }
        await mind.stands.keep(stand, for: [model.mark] + (store.keeper === model ? [Stands.last] : []))
    }

    /// 上次停在哪里，照着放回来。`isKeeper` 是由它来记开着什么的那个窗口。
    func restore(isKeeper: Bool = false) async {
        guard !isRestored, let model else { return }
        defer { isRestored = true }
        guard let last = await mind.stands.stand(of: [model.mark] + (isKeeper ? [Stands.last] : [])) else { return }
        // 选中的是哪几个字没有存，不能换成整篇，说一声。
        (carries, hasLost) = (last.carries.filter { $0 != .selection }, last.carries.contains(.selection))
        if words.isEmpty { words = last.words }
        if let id = last.chat, turns.isEmpty {
            coming = id
            // 说得很长的一段要读一会儿，不让上次那一篇等它。
            Task {
                let old = await mind.chats.peek(id)
                // 等的时候已经问了别的、翻到了别的一段，就不换了。
                if let old, coming == id, turns.isEmpty { show(old) }
                if coming == id { coming = nil }
            }
        }
        #if os(macOS)
        isOpen = isOpen || last.isOpen
        #else
        // 手机上它盖住一整页，一打开应用不该先看见它。
        if model.isDesk, last.isOpen { isOpen = true }
        #endif
    }
}

/// 几件一起给：来得比屏幕刷新还快的，攒一小会儿。
struct Batches<One: Sendable>: AsyncSequence {
    typealias Element = [One]
    private let source: AsyncStream<One>
    init(_ source: AsyncStream<One>) { self.source = source }

    func makeAsyncIterator() -> AsyncStream<[One]>.Iterator {
        let source = source
        return AsyncStream<[One]> { tell in
            let pool = Pool()
            let reading = Task.detached {
                for await heard in source { if pool.add(heard) { Self.flush(pool, tell) } }
                pool.finish(tell)
            }
            tell.onTermination = { _ in reading.cancel() }
        }.makeAsyncIterator()
    }

    /// 头一件来了，等三十毫秒，把这段时间里来的一起给。
    private static func flush(_ pool: Pool, _ tell: AsyncStream<[One]>.Continuation) {
        Task.detached {
            try? await Task.sleep(for: .milliseconds(30))
            pool.give(tell)
        }
    }

    private final class Pool: @unchecked Sendable {
        private let lock = NSLock()
        private var all: [One] = []

        /// 返回真的是这一批的头一件。
        func add(_ one: One) -> Bool {
            lock.withLock {
                all.append(one)
                return all.count == 1
            }
        }

        func give(_ tell: AsyncStream<[One]>.Continuation) {
            lock.withLock {
                if !all.isEmpty { tell.yield(all) }
                all = []
            }
        }

        func finish(_ tell: AsyncStream<[One]>.Continuation) {
            give(tell)
            tell.finish()
        }
    }
}
