import SwiftUI

/// 菜单和快捷键里的几步。
enum FindStep: CaseIterable, Identifiable {
    case find, replace, next, previous
    var id: Self { self }

    var name: String {
        switch self {
        case .find: "查找…"
        case .replace: "查找和替换…"
        case .next: "下一处"
        case .previous: "上一处"
        }
    }

    var shortcut: KeyboardShortcut {
        switch self {
        case .find: .init("f")
        case .replace: .init("f", modifiers: [.command, .option])
        case .next: .init("g")
        case .previous: .init("g", modifiers: [.command, .shift])
        }
    }
}
