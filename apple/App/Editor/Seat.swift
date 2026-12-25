import Foundation
import MarkioLibrary
import Observation

/// 一个窗口里正开着的几篇，和盖在上面的手写。
///
/// 换标签、折叠屏开合、分屏拖宽窄时，整层界面会换掉重来。这里的不跟着换：光标、撤销、没存完的字、没画完的手写都接得上。
@MainActor @Observable
final class Seat {
    #if os(iOS)
    var ink: InkPadModel?
    #endif

    /// 还开着标签的，不看的时候也留着。
    @ObservationIgnored var isKept: (DocID) -> Bool = { _ in false }
    /// 还有人要看。读的时候已经关掉、删掉了的，不用再读，也不用说打不开。
    @ObservationIgnored private var isWanted: (DocID) -> Bool = { _ in true }
    private var editors: [DocID: Editor] = [:]
    /// 在书架里见过的。后来不见了，就是在别处删掉了；一直没见过的是单独打开的，不算。
    @ObservationIgnored private var listed: Set<DocID> = []
    /// 几层界面正拿着它。换的那一下，新的来了旧的还没走，或者反过来。
    @ObservationIgnored private var users: [DocID: Int] = [:]
    @ObservationIgnored private var closing: [DocID: Task<Void, Never>] = [:]
    /// 正在读的。几处一起要的只读一遍。
    @ObservationIgnored private var reading: [DocID: Task<Bool, Never>] = [:]
    /// 刚开始读的，头一会儿上一篇还留在屏幕上。
    private var coming: Set<DocID> = []
    /// 键盘要交给哪一篇，它还没读到。
    @ObservationIgnored private var heir: DocID?

    /// 开着的话就给，不去读。
    func editor(_ doc: DocID?) -> Editor? { doc.flatMap { editors[$0] } }
    var all: [Editor] { Array(editors.values) }

    /// 开着的话当场拿走，用完也要还。
    func ready(_ doc: DocID) -> Editor? { reuse(doc) }

    /// 要一篇。拿到的用完要还。
    func take(_ doc: DocID, _ model: AppModel, _ skin: Skin) async -> Editor? {
        if let ready = reuse(doc) { return ready }
        let work = reading[doc] ?? Task { await read(doc, model, skin) }
        reading[doc] = work
        return await work.value ? reuse(doc) : nil
    }

    func isComing(_ doc: DocID) -> Bool { coming.contains(doc) }

    /// 窗口换了一篇：上一篇正写着的，键盘跟过去；没读到的马上去读，不等界面来要。
    func turn(from old: DocID?, to doc: DocID?, _ model: AppModel, _ skin: Skin) {
        let last = editor(old), hasKeys = last?.holdsKeys == true || last?.wantsKeys == true || old != nil && heir == old
        last?.wantsKeys = false
        heir = nil
        if let old { release(old) }
        sweep()
        guard let doc else { return }
        if let ready = editors[doc] {
            if hasKeys { ready.wantsKeys = true }
            return
        }
        if hasKeys { heir = doc }
        coming.insert(doc)
        let late = Task {
            try? await Task.sleep(for: .milliseconds(150))
            coming.remove(doc)
        }
        Task {
            let taken = await take(doc, model, skin)
            late.cancel()
            coming.remove(doc)
            taken.map(leave)
        }
    }

    private func read(_ doc: DocID, _ model: AppModel, _ skin: Skin) async -> Bool {
        defer { reading[doc] = nil }
        // 刚关掉的那一篇存好了再打开，不然看到的是少几个字的旧样子。
        await closing[doc]?.value
        guard isWanted(doc) else { return false }
        let opened: OpenedDoc
        do { opened = try await model.library.open(doc) } catch {
            if isWanted(doc) { await model.attempt { throw error } }
            return false
        }
        guard isWanted(doc) else { return false }
        if editors[doc] != nil { return true }
        let fresh = Editor(model: model, opened: opened, page: PageStyle(skin: skin, room: 400, isCompact: true))
        if let last = model.tabs.views[doc] {
            fresh.restore(ViewMode(last.view), Perch(place: last.top), last.select.first.map { NSRange($0) } ?? NSRange(location: 0, length: 0))
            fresh.folding = last.folded
        } else if model.isDesk || !fresh.modes.contains(.page) {
            fresh.restore(UserDefaults.standard.string(forKey: "opensIn").flatMap(ViewMode.init) ?? .page, Perch(), NSRange(location: 0, length: 0))
        }
        if heir == doc { (fresh.wantsKeys, heir) = (true, nil) }
        (editors[doc], users[doc]) = (fresh, 0)
        return true
    }

    /// 和窗口接上：留着哪几篇，标签关了收哪一篇。
    func join(_ model: AppModel) {
        // 正看着的那一篇总留着。没有标签的窗口里，界面还没来得及说“拿着了”，也不能把它收走。
        isWanted = { [weak model] in model?.tabs[$0] != nil || model?.doc == $0 }
        // 替人写着的、写好还没放进去的也留着，去看别的一篇再回来还在。
        isKept = { [weak self, isWanted] in isWanted($0) || self?.editors[$0]?.job?.isPending == true }
        model.tabs.onClose = { [weak self] in self?.drop($0) }
        model.editing = { [weak self] in self?.editor($0) }
        model.stance = { [weak self] in self?.editors[$0]?.stance }
        model.here = { [weak self, weak model] in self?.editor(model?.doc)?.selection?.location ?? 0 }
    }

    /// 改了名、挪了位置的，正开着的也要知道。那一篇没了的，替它写着的一起收掉。
    func follow(_ card: (DocID) -> DocCard?) {
        for editor in editors.values {
            if let card = card(editor.doc) {
                editor.follow(card)
                listed.insert(editor.doc)
            } else if listed.remove(editor.doc) != nil { editor.job?.close() }
        }
        sweep()
    }

    /// 为了没放进去的那几个字留着的，用掉了、不要了，就收走。
    private func sweep() { for doc in editors.keys where users[doc] ?? 0 == 0 && !isKept(doc) { release(doc) } }

    private func reuse(_ doc: DocID) -> Editor? {
        guard let editor = editors[doc] else { return nil }
        users[doc, default: 0] += 1
        return editor
    }

    /// 不看了，又没有哪一层拿着它的，过一会儿收走。
    private func release(_ doc: DocID) {
        guard editors[doc] != nil, users[doc] ?? 0 == 0 else { return }
        Task {
            try? await Task.sleep(for: .seconds(1))
            drop(doc)
        }
    }

    func leave(_ last: Editor) {
        let doc = last.doc
        guard last === editors[doc] else { return }
        users[doc, default: 1] -= 1
        guard users[doc] == 0 else { return }
        Task {
            await last.save()
            await last.model.library.depart(doc)
            if isKept(doc) { return }
            // 只是换一层界面的话，这会儿已经有人来接着用了。
            try? await Task.sleep(for: .seconds(1))
            drop(doc)
        }
    }

    /// 标签关了。还有人拿着的，等他还了再收。
    func drop(_ doc: DocID) {
        guard let last = editors[doc], users[doc] ?? 0 == 0, !isKept(doc) else { return }
        (editors[doc], users[doc]) = (nil, nil)
        closing[doc] = Task {
            await last.close()
            await last.model.library.depart(doc)
            closing[doc] = nil
        }
    }
}
