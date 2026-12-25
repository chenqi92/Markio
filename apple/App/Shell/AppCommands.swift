import MarkioLibrary
import SwiftUI

/// 菜单栏，也是 iPad 接键盘时的快捷键。
struct AppCommands: Commands {
    let store: Store?
    @FocusedValue(\.window) private var window
    @FocusedValue(\.editor) private var editor
    @Environment(\.openWindow) private var openWindow

    private var hands: Act.Hands { .init(window: window, editor: editor, open: openWindow, store: store) }

    var body: some Commands {
        #if os(macOS)
        // 菜单一启动就有。还没有窗口的时候，双击来的文件也有地方去。
        let _ = Opener.shared?.start(store) { openWindow(id: "main") }
        #endif
        CommandGroup(replacing: .newItem) {
            group(Act.make)
            Divider()
            group(Act.pick)
            recents
        }
        CommandGroup(replacing: .saveItem) {
            group(Act.tabs)
            Divider()
            group(Array(Act.doc.prefix(2)))
        }
        CommandGroup(replacing: .importExport) {
            group(Array(Act.doc[2...3]))
            Divider()
            group(Act.intake)
        }
        CommandGroup(replacing: .printItem) { group(Array(Act.doc[4...])) }
        CommandGroup(after: .pasteboard) { group(Act.copies) }
        CommandGroup(replacing: .textEditing) { Menu("查找") { group(Act.find) } }
        CommandGroup(replacing: .sidebar) {
            group(Act.views)
            Divider()
            group(Act.show)
            Divider()
            group(Act.places)
            Divider()
            group(Act.sizes)
            Divider()
        }
        CommandMenu("格式") {
            group(Act.format(FormatItem.menu))
            Divider()
            Menu("插入") { group(Act.format(FormatItem.inserts)) }
            if store?.mind.isReady == true { Menu("助手") { group(Act.help) } }
        }
        CommandMenu("行") {
            group(Act.moves)
            Divider()
            Menu("排序") { group(Act.sorts) }
            Menu("整理") { group(Act.tidies) }
            Menu("大小写") { group(Act.cases) }
            Divider()
            group(Act.carets)
            Divider()
            Menu("折叠") { group(Act.folds) }
            Menu("书签") { group(Act.flags) }
        }
        CommandMenu("前往") {
            group(Act.go)
            Divider()
            group(Act.steps)
            Divider()
            if let window, window.isDesk {
                ForEach(Array(window.tabs.list.prefix(9).enumerated()), id: \.element.id) { index, tab in
                    Button(tab.name) { window.turn(to: tab.id) }.keyboardShortcut(KeyEquivalent(Character("\(index + 1)")), modifiers: .control)
                }
            }
        }
    }

    private func group(_ acts: [Act]) -> some View { ForEach(acts) { ActButton(act: $0, hands: hands) } }

    @ViewBuilder private var recents: some View {
        let some = Array((store?.recents ?? []).prefix(15))
        if !some.isEmpty {
            // 同名的几个，后面说在哪个文件夹。
            let twice = Set(Dictionary(grouping: some, by: \.name).filter { $1.count > 1 }.keys)
            Menu("最近打开") {
                ForEach(some) { one in
                    let folder = one.path.split(separator: "/").dropLast().last.map(String.init) ?? ""
                    Button(twice.contains(one.name) && !folder.isEmpty ? "\(one.name)（\(folder)）" : one.name) { hands.inMain { $0.show(one.id) } }
                }
                Divider()
                Button("清除") { Task { await store?.forgetRecents() } }
            }
        }
    }
}

/// 字放大多少。
enum Zoom {
    static let steps = [0.8, 0.9, 1, 1.1, 1.2, 1.35, 1.5, 1.75, 2]

    static func next(_ now: Double, _ step: Int) -> Double {
        let at = steps.indices.min { abs(steps[$0] - now) < abs(steps[$1] - now) } ?? 2
        return steps[max(0, min(steps.count - 1, at + step))]
    }

    static func step(_ step: Int) {
        let now = UserDefaults.standard.object(forKey: "zoom") as? Double ?? 1
        UserDefaults.standard.set(next(now, step), forKey: "zoom")
    }
}
