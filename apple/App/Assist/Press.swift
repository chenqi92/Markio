import SwiftUI

/// 按键的事。
@MainActor enum Press {
    /// 按住不放，系统会一下一下接着给。做一件事只认头一下，不然刚点了头又替人换上了。
    static var isHeld: Bool {
        #if os(macOS)
        NSApp.currentEvent.map { $0.type == .keyDown && $0.isARepeat } ?? false
        #else
        false
        #endif
    }

    static func once(_ work: () -> Void) { if !isHeld { work() } }
}

/// 说给用读屏的人听。写了好一会儿的，写完了要说一声。
@MainActor enum Spoken {
    /// 念出去的那一下。测试里换成自己的，听听说了什么。
    static var out: (String) -> Void = { AccessibilityNotification.Announcement($0).post() }

    static func say(_ words: String) { if !words.isEmpty { out(words) } }
}

/// 最要紧的那个按钮。上面的字跟着主题，浅的底上不会还是白字。
struct StrongButton: View {
    let name: String
    let action: () -> Void
    @Environment(\.skin) private var skin
    #if os(macOS)
    /// 窗口退到后面，底会变成灰的，字也跟着系统。
    @Environment(\.controlActiveState) private var active
    private var ink: AnyShapeStyle { active == .inactive ? AnyShapeStyle(.primary) : AnyShapeStyle(skin.color(.onAccent)) }
    #else
    private var ink: AnyShapeStyle { AnyShapeStyle(skin.color(.onAccent)) }
    #endif

    init(_ name: String, action: @escaping () -> Void) { (self.name, self.action) = (name, action) }

    var body: some View { Button(action: action) { Text(name).foregroundStyle(ink) }.buttonStyle(.borderedProminent).tint(skin.color(.accent)) }
}
