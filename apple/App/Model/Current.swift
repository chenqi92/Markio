import MarkioLibrary
#if os(macOS)
import AppKit
#endif

/// 换一篇的时候，屏幕要晚一点点才跟上。这中间打的字、贴的东西，不能写进还露着的上一篇里。
///
/// 不靠界面自己换得快：字进来的每一处都先问一声。
extension Editor {
    /// 窗口正看着的就是这一篇。手机上退出去的那一下没有下一篇，最后几个字还是它的。
    var isCurrent: Bool { model.doc.map { $0 == doc } ?? !model.isDesk }

    /// 人打的、贴的、拖的收不收。`isComposing` 是换之前就拼到一半的，让它落进原来那一篇。
    func admits(isComposing: Bool = false) -> Bool {
        if isCurrent || isComposing { return true }
        model.hurry()
        return false
    }

    /// 窗口要看别的了，输入法里没定下来的，照现在的样子算在这一篇里。
    func handOver() {
        guard isComposing else { return }
        finish()
    }
}

extension AppModel {
    /// 和拿着编辑器的那一层接上：不看的收好输入法，正写着的把键盘交给下一篇，要看的马上去读。
    func join(_ seat: Seat, _ skin: Skin) {
        seat.join(self)
        turned = { [weak self, weak seat] old, new in
            guard let self, let seat else { return }
            seat.editor(old)?.handOver()
            // 图片不是读成字看的。
            let isWords = new.flatMap(known).map { FileNode.Kind.of($0.file) } != .picture
            seat.turn(from: old, to: isWords ? new : nil, self, skin)
        }
    }

    /// 给界面一个动静。没有键盘鼠标的时候连着换，系统有时会漏掉最后那一声“变了”，键盘就交不到新的那一篇手里。
    func hurry() {
        #if os(macOS)
        guard let event = NSEvent.otherEvent(with: .applicationDefined, location: .zero, modifierFlags: [], timestamp: 0, windowNumber: 0, context: nil, subtype: 0, data1: 0, data2: 0) else { return }
        NSApp.postEvent(event, atStart: false)
        #endif
    }
}
