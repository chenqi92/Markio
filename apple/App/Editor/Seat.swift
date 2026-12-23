import MarkioLibrary
import Observation

/// 一个窗口里正开着的那一篇，和盖在上面的手写。
///
/// 折叠屏开合、分屏拖宽窄时，整层界面会换掉重来。这里的不跟着换：光标、撤销、没存完的字、没画完的手写都接得上。
@MainActor @Observable
final class Seat {
    #if os(iOS)
    var ink: InkPadModel?
    #endif

    @ObservationIgnored private var editor: Editor?
    /// 几层界面正拿着它。换的那一下，新的来了旧的还没走，或者反过来。
    @ObservationIgnored private var users = 0
    @ObservationIgnored private var closing: [DocID: Task<Void, Never>] = [:]

    /// 要一篇。拿到的用完要还。
    func take(_ doc: DocID, _ model: AppModel, _ skin: Skin) async -> Editor? {
        if let ready = reuse(doc) { return ready }
        // 刚关掉的那一篇存好了再打开，不然看到的是少几个字的旧样子。
        await closing[doc]?.value
        guard let opened = await model.attempt({ try await model.library.open(doc) }) else { return nil }
        if let ready = reuse(doc) { return ready }
        if let last = editor { close(last) }
        let fresh = Editor(model: model, opened: opened, page: PageStyle(skin: skin, room: 400, isCompact: true))
        (editor, users) = (fresh, 1)
        return fresh
    }

    private func reuse(_ doc: DocID) -> Editor? {
        guard let editor, editor.doc == doc else { return nil }
        users += 1
        return editor
    }

    func leave(_ last: Editor) {
        guard last === editor else { return }
        users -= 1
        guard users == 0 else { return }
        Task {
            await last.save()
            // 只是换一层界面的话，这会儿已经有人来接着用了。
            try? await Task.sleep(for: .seconds(1))
            if users == 0, last === editor { close(last) }
        }
    }

    private func close(_ last: Editor) {
        if last === editor { (editor, users) = (nil, 0) }
        closing[last.doc] = Task {
            await last.close()
            closing[last.doc] = nil
        }
    }
}
