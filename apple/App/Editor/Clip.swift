#if os(macOS)
import AppKit

/// 剪贴板。测试里换成自己的一块，不碰人正用着的。
@MainActor
enum Clip { static var board = NSPasteboard.general }
#endif
