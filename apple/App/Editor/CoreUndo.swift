import Foundation

/// 撤销由核心记账：并入别处的修改以后，只撤自己写的，不把别人写的也撤掉。
///
/// 系统的摇一摇、三指手势、编辑菜单都来问 `UndoManager`，这里把它们接过去。
final class CoreUndo: UndoManager {
    var isAble: (_ redo: Bool) -> Bool = { _ in false }
    var go: (_ redo: Bool) -> Void = { _ in }

    override init() {
        super.init()
        // 文本视图自己也会往里登记，不收。
        disableUndoRegistration()
    }

    override var canUndo: Bool { isAble(false) }
    override var canRedo: Bool { isAble(true) }
    override func undo() { go(false) }
    override func redo() { go(true) }
    override func undoNestedGroup() { go(false) }
}
