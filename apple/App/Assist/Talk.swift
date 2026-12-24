import Foundation
import MarkioAssist
import MarkioLibrary
import Observation

/// 问的时候带着的一样。
enum Carry: Hashable {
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

/// 问的那一刻带着的，一样样落了实。后来换了一篇、选了别处，没备好就停下的重来也还是它们。
private enum Load { case doc(DocID), part(DocID, text: String, Range<Int>), wide(Scope, tag: String?) }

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
    @ObservationIgnored fileprivate var loads: [Load]?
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
    /// 露着那一栏。
    var isOpen = false
    /// 光标要到输入框里去，叫一次加一。
    private(set) var asks = 0
    var words = ""
    private(set) var carries: [Carry] = [.here]
    private(set) var chat = Chat()
    private(set) var turns: [Showing] = []
    /// 要先点一下头：会发到哪里。
    private(set) var asking: String?
    /// 存着的对话变过几次，列表看着它重取。
    private(set) var filed = 0
    private(set) var isBusy = false
    @ObservationIgnored private var call: Dialogue.Call?
    @ObservationIgnored private var work: Task<Void, Never>?
    /// 问的是哪一处，点了头以后接着做什么。
    @ObservationIgnored private var held: (origin: String?, then: () -> Void)?
    /// 没存进去的几段。
    private var unsaved: Set<UUID> = []
    var isUnsaved: Bool { !unsaved.isEmpty }

    init(_ model: AppModel) { self.model = model }

    private var mind: Mind? { model?.store.mind }

    // MARK: 开和收

    func toggle() { isOpen ? close() : open() }

    static let symbol = "text.bubble"

    func open() {
        isOpen = true
        if model?.isDesk == true { editor?.showsSide = false }
        // 选着字叫出来的，多半是要问它。
        if let editor, let select = editor.selection, select.length > 0, !carries.contains(.selection), turns.isEmpty { carries.append(.selection) }
        asks += 1
    }

    func close() { isOpen = false }

    var editor: Editor? { model?.doc.flatMap { model?.store.editors([$0]).first } }

    // MARK: 带着什么

    func carry(_ one: Carry) {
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

    var canSend: Bool { !isBusy && mind?.isReady == true && !words.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty }

    func send() {
        guard canSend else { return }
        permit { [self] in
            // 等着点头的时候也许又改了几个字，照点头那一刻的发。
            let said = words.trimmingCharacters(in: .whitespacesAndNewlines)
            guard !isBusy, !said.isEmpty else { return }
            words = ""
            start(said)
        }
    }

    /// 替人做的事里只看不改的那几样，在这里问。说的就是正开着的这一篇。
    func ask(_ job: Job) {
        guard let mind, mind.isReady, !isBusy else { return }
        if !isOpen { open() }
        carry(.here)
        permit { [self] in if !isBusy { start(job.name) } }
    }

    /// 没往这个地址发过，先问一句。
    private func permit(_ then: @escaping () -> Void) {
        guard let mind, let provider = mind.provider else { return }
        if mind.isAllowed(provider) { return then() }
        (asking, held) = (Mind.warning(provider), (provider.origin, then))
    }

    func answer(_ isYes: Bool) {
        let own = held
        (asking, held) = (nil, nil)
        guard isYes, let own, let mind, let provider = mind.provider else { return }
        // 点头的是写着的那个地址。这中间换了一家，就照新的再问。
        if own.origin == provider.origin { mind.allow(provider) }
        permit(own.then)
    }

    /// `old` 是重来的那一轮。它有话的先留着，等新的说出字来再换；它的改动已经写进笔记了的，另起一问。
    private func start(_ said: String, instead old: Showing? = nil) {
        guard let mind, let provider = mind.provider, let info = mind.model else { return }
        isBusy = true
        let isNew = old?.turn.proposals.contains { $0.state == .written } ?? false, instead = isNew ? nil : old
        // 当时带着的一个字不少。没真发出去过的，照当时带着的那几样重新备料。
        let same = old.flatMap { chat.again($0.turn, isNew: isNew, usesTools: mind.saved.usesTools, mind.catalogue, library, to: provider, info) }, loads = old?.loads ?? pack()
        let names = old.flatMap { same != nil || $0.loads != nil ? $0.turn.carried : nil } ?? carries.compactMap(name)
        // 先把问的话摆上去，备料要一小会儿。
        let known = Set(chat.turns.flatMap(\.cites).map(\.number)), first = Showing(Chat.Turn(question: said, carried: names), isLive: true, known: known)
        first.loads = same == nil ? loads : old?.loads
        if let instead {
            (instead.redo, instead.next) = ("", nil)
            if !instead.turn.hasWords { take(first, instead: instead) }
        } else { turns.append(first) }
        var past = chat
        if let instead { past.turns = Array(chat.turns.prefix { $0.id != instead.id }) }
        work = Task { [chat, past] in
            do {
                let ready: Chat.Ready
                if let same { ready = same } else { ready = try await past.ready(try await prompt(said, names, loads, mind), mind.catalogue, library, to: provider, info) }
                await run(ready, first, chat, provider, mind, instead: instead)
            } catch {
                var turn = first.turn
                if !(error is CancellationError) { (turn.end, turn.trouble) = (.failed, error.localizedDescription) } else { turn.end = .stopped }
                await finish(turn, first, chat, instead: instead)
            }
        }
    }

    /// 新的有字了，换在原处。
    private func take(_ new: Showing, instead old: Showing) { if let at = turns.firstIndex(where: { $0 === old }) { turns[at] = new } }

    private var library: Library { model!.library }

    /// 一边听一边摆。字攒一小会儿再添，不为每一包都排一遍。
    private func run(_ ready: Chat.Ready, _ showing: Showing, _ own: Chat, _ provider: Provider, _ mind: Mind, instead old: Showing? = nil, before: Chat.Turn? = nil) async {
        var live = ready.live
        live.call(it: showing.id)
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
        var fresh = ""
        func pour() {
            showing.page.append(fresh)
            showing.catchUp(live.turn)
            fresh = ""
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
        let isHere = turns.contains { $0 === showing || $0 === old }
        if isHere { (isBusy, call, work) = (false, nil, nil) }
        Spoken.say(turn.end == .done ? "答完了" : turn.trouble ?? turn.end.words)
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
            if let at = chat.turns.firstIndex(where: { $0.id == turn.id || $0.id == old?.id }) { chat.turns[at] = turn } else { chat.turns.append(turn) }
        }
        await file(turn, in: own, instead: old?.id)
    }

    /// 只存这一轮。同一段对话也许开在两个窗口里，那边添的合到一起。
    private func file(_ turn: Chat.Turn, in own: Chat, instead old: UUID? = nil) async {
        guard let mind else { return }
        do {
            guard let now = try await mind.chats.put(turn, in: own, instead: old) else { return }
            unsaved.remove(own.id)
            align(now)
        } catch {
            unsaved.insert(own.id)
            if let now = await mind.chats.open(own.id) { align(now) }
        }
        filed += 1
    }

    /// 没存进去的再存一次。
    func saveAgain() async {
        guard let mind else { return }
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
        (isBusy, call, work, asking, held) = (false, nil, nil, nil, nil)
    }

    /// 停在这里，已经出来的字留着。还在备料的，备到一半也停。
    func stop() {
        call?.stop()
        if call == nil { work?.cancel() }
    }

    /// 洗很长的一篇要一会儿，不在主线程上。停下了就不洗了。
    @concurrent private nonisolated static func wash(_ text: String, _ range: Range<Int>?) async throws -> Cleaned {
        let clean = range.map { Cleaned(cleaning: text, $0) } ?? Cleaned(cleaning: text)
        try Task.checkCancellation()
        return clean
    }

    /// 带着的几样现在是什么。
    private func pack() -> [Load] {
        guard let model else { return [] }
        return carries.flatMap { one -> [Load] in
            switch one {
            case .here: return model.doc.map { [.doc($0)] } ?? []
            case .selection:
                editor?.settle()
                guard let editor, let select = editor.selection.flatMap({ Range($0) }), !select.isEmpty else { return [] }
                return [.part(editor.doc, text: editor.draft.text, select)]
            case .tabs: return model.tabs.list.map { .doc($0.id) }
            case let .doc(id): return [.doc(id)]
            case let .folder(own): return [.wide(.folder(own.path, in: own.place), tag: nil)]
            case let .tag(name): return [.wide(.all, tag: name)]
            case .library: return [.wide(.all, tag: nil)]
            }
        }
    }

    /// 把带着的东西取齐。大的在后台洗。
    private func prompt(_ said: String, _ names: [String], _ loads: [Load], _ mind: Mind) async throws -> Prompt {
        guard let model else { throw CancellationError() }
        var (materials, scope, tag, seen) = ([Material](), Scope?.none, String?.none, Set<DocID>())
        let isMany = model.places.count > 1
        func label(_ card: DocCard) -> String { card.isLoose ? card.file : isMany ? "\(model.place(card.place)?.name ?? "")/\(card.path)" : card.path }
        for one in loads {
            switch one {
            case let .doc(id):
                // 图片这些没有字。
                guard seen.insert(id).inserted, let card = model.known(id), [.doc, .text].contains(FileNode.Kind.of(card.file)) else { continue }
                let open = model.store.editors([id]).first
                open?.settle()
                let text = if let open { open.draft.text } else { try await library.open(id, quietly: true).text }
                materials.append(Material(label: label(card), text: try await Self.wash(text, nil)))
            case let .part(id, text, range):
                guard let card = model.known(id) else { continue }
                materials.append(Material(label: label(card) + "（选中的一段）", text: try await Self.wash(text, range)))
            case let .wide(own, name): (scope, tag) = (own, name)
            }
        }
        // 刚写的字也要找得到。
        if scope != nil { await model.store.saveAll() }
        // 说的正好是那几样的名字，就照那几样的说法问。
        let job = mind.catalogue.jobs.first { $0.put == .show && $0.name == said }
        var out = Prompt(job?.order() ?? said, name: said, carried: names, materials: materials, scope: scope, tag: tag, usesTools: mind.saved.usesTools && scope != nil)
        out.finds = model.store.near.finder
        return out
    }

    // MARK: 说完以后

    /// 这一句再问一遍。前面的不动。
    func again(_ showing: Showing) {
        guard !isBusy, !showing.isWriting, turns.last === showing else { return }
        permit { [self] in if !isBusy, !showing.isWriting, turns.last === showing { start(showing.turn.question, instead: showing) } }
    }

    /// 太长断了，接着说。
    func goOn(_ showing: Showing) {
        let own = showing.next ?? showing
        guard !isBusy, !showing.isWriting, own.turn.canGoOn else { return }
        permit { [self] in
            guard !isBusy, !showing.isWriting, let mind, let provider = mind.provider, let info = mind.model, turns.last === showing else { return }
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
            work = Task { [chat, before = own.turn] in await run(ready, own, chat, provider, mind, instead: old, before: before) }
        }
    }

    /// 从这里起新的一段。
    func fresh() {
        leave()
        (chat, turns, carries) = (Chat(), [], [.here])
        asks += 1
    }

    func load(_ id: UUID) async {
        guard let mind, id != chat.id, let old = await mind.chats.open(id) else { return }
        leave()
        chat = old
        var known = Set<Int>()
        turns = old.turns.map { turn in
            known.formUnion(turn.cites.map(\.number))
            return Showing(turn, known: known)
        }
    }

    func rename(_ id: UUID, to name: String) async {
        guard let mind else { return }
        await model?.attempt { try await mind.chats.rename(id, to: name) }
        if id == chat.id, let now = await mind.chats.open(id) { chat.name = now.name }
        filed += 1
    }

    func delete(_ id: UUID) async {
        guard let mind else { return }
        if id == chat.id { fresh() }
        unsaved.remove(id)
        await model?.attempt { try await mind.chats.delete(id) }
        filed += 1
    }

    /// 整段对话存成一篇笔记。
    func keep(_ id: UUID) async {
        guard let model, let mind, let one = id == chat.id ? chat : await mind.chats.open(id) else { return }
        await save(one.note, as: one.title, model)
    }

    /// 只存这一条回答。
    func keep(_ showing: Showing) async {
        guard let model else { return }
        let title = showing.turn.question.split(whereSeparator: \.isNewline).first.map(String.init) ?? "回答"
        await save("# \(title)\n\n" + Chat.linked(showing.turn.answer, cites).trimmingCharacters(in: .newlines) + "\n", as: String(title.prefix(40)), model)
    }

    private func save(_ text: String, as name: String, _ model: AppModel) async {
        guard let room = model.room else { return model.trouble = "没有能写的来源，先添加一个文件夹" }
        await model.create(in: room.place, folder: room.path, name: name, text: text)
    }

    private var cites: [Cite] { chat.turns.flatMap(\.cites) }

    /// 放到正开着的那一篇的光标处。
    func insert(_ showing: Showing) {
        guard let editor, !editor.isLocked else { return }
        editor.press(.place(block: editor.even(Chat.linked(showing.turn.answer, cites).trimmingCharacters(in: .whitespacesAndNewlines))))
    }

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
            #if os(iOS)
            if !model.isDesk { close() }
            #endif
            Task { await jump(to: cite, model) }
            return
        }
        Task {
            guard let id = await find(goal.target) else { return model.trouble = "找不到“\(goal.target)”" }
            if !model.isDesk { close() }
            model.show(id, at: goal.anchor.map(AppModel.Spot.heading))
        }
    }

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
        await settle(showing) { [self] mind, model, own in
            let mine = mind.claim(ids)
            defer { mind.release(mine) }
            // 别的窗口里刚写过的，这边不再写一遍。
            if let now = await mind.chats.open(own.id)?.turns.first(where: { $0.id == showing.id }) { showing.match(now) }
            let some = showing.turn.proposals.filter { mine.contains($0.id) && $0.state == .waiting }
            guard !some.isEmpty else { return }
            // 开着的几篇先存好，不然写进去的和手上的对不上。
            await model.store.saveAll()
            let report = await library.apply(some.map(\.change))
            for one in some {
                let why = report.skipped.first { $0.place == one.change.place && $0.path == one.change.path }?.why
                showing.set(why.map(Proposal.State.failed) ?? .written, at: one.id)
            }
            if report.canUndo { showing.reports.append((Set(some.map(\.id)), report)) }
            await file(showing.turn, in: own)
        }
    }

    func drop(_ id: UUID, in showing: Showing) async {
        await settle(showing) { [self] _, _, own in
            showing.set(.dropped, at: id)
            await file(showing.turn, in: own)
        }
    }

    /// 从后往前一批一批退。没退成的还算写进去了，后面还能再退。
    func undo(_ showing: Showing) async {
        guard showing.canUndo else { return }
        await settle(showing) { [self] mind, model, own in
            let mine = mind.claim(Set(showing.turn.proposals.map(\.id)))
            defer { mind.release(mine) }
            await model.store.saveAll()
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
            await file(showing.turn, in: own)
        }
    }

    /// 一点就锁上，做完再放开。
    private func settle(_ showing: Showing, _ work: (Mind, AppModel, Chat) async -> Void) async {
        guard let model, let mind, !showing.isWriting, !showing.isLive else { return }
        showing.isWriting = true
        await work(mind, model, chat)
        showing.isWriting = false
        await model.attempt { try await model.refresh() }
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
