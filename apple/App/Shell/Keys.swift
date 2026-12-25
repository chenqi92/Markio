import SwiftUI
#if os(iOS)
import GameController
#endif

/// 现在按着哪几个修饰键。点一下的时候、从菜单里来的时候，只有问键盘才知道。
@MainActor
enum Keys {
    static var down: EventModifiers {
        var now: EventModifiers = []
        #if os(macOS)
        for (flag, key) in [
            (NSEvent.ModifierFlags.command, EventModifiers.command),
            (.shift, .shift),
            (.control, .control),
            (.option, .option),
        ] where NSEvent.modifierFlags.contains(flag) { now.insert(key) }
        #else
        let keys = GCKeyboard.coalesced?.keyboardInput
        let pairs: [([GCKeyCode], EventModifiers)] = [
            ([.leftGUI, .rightGUI], .command),
            ([.leftShift, .rightShift], .shift),
            ([.leftControl, .rightControl], .control),
            ([.leftAlt, .rightAlt], .option),
        ]
        for (codes, key) in pairs where codes.contains(where: { keys?.button(forKeyCode: $0)?.isPressed == true }) { now.insert(key) }
        #endif
        return now
    }
}
