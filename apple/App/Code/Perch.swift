import SwiftUI

/// 停在哪里：最上面露着的是哪一段，这一段有几成已经翻过去了。两面高矮不一样，按段落才对得齐。
struct Perch: Equatable {
    /// 这一段从哪个字开始。
    var place = 0
    var part: CGFloat = 0
    /// 翻到底了，另一面也到底。
    var isEnd = false
}

enum Side { case code, page }

extension ViewMode {
    var name: String {
        switch self {
        case .code: "源码"
        case .both: "对照"
        case .page: "排版"
        }
    }

    var shortcut: KeyEquivalent {
        switch self {
        case .code: "1"
        case .both: "2"
        case .page: "3"
        }
    }

    var symbol: String {
        switch self {
        case .code: "chevron.left.forwardslash.chevron.right"
        case .both: "rectangle.split.2x1"
        case .page: "text.justify.left"
        }
    }
}

/// 左边源码，右边排好的，中间那条线能拖。
struct SideBySide<Code: View, Page: View>: View {
    let mode: ViewMode
    @ViewBuilder let code: Code
    @ViewBuilder let page: Page
    @AppStorage("split") private var share = 0.5
    @State private var start: Double?
    @Environment(\.skin) private var skin

    /// 每一面最少留多宽，再窄就不好看了。
    static var least: CGFloat { 300 }
    /// 不到这么宽就只给源码。
    static var enough: CGFloat { 760 }

    static func fits(_ mode: ViewMode, in width: CGFloat) -> ViewMode { mode == .both && width < enough ? .code : mode }

    var body: some View {
        GeometryReader { room in
            let mode = Self.fits(mode, in: room.size.width), width = room.size.width
            let left = switch mode {
            case .code: width
            case .page: 0.0
            case .both: min(max(width * share, Self.least), width - Self.least).rounded()
            }
            HStack(spacing: 0) {
                if mode != .page { code.frame(width: left) }
                if mode != .code { page.frame(width: width - left) }
            }
            .overlay(alignment: .topLeading) {
                if mode == .both {
                    skin.color(.line).frame(width: 1)
                        .frame(width: 11).contentShape(.rect)
                        .pointer()
                        .gesture(DragGesture(minimumDistance: 1, coordinateSpace: .global).onChanged {
                            let from = start ?? left
                            start = from
                            share = min(max(from + $0.translation.width, Self.least), width - Self.least) / width
                        }.onEnded { _ in start = nil })
                        .onTapGesture(count: 2) { share = 0.5 }
                        .accessibilityHidden(true)
                        .offset(x: left - 5.5)
                }
            }
        }
    }
}

private extension View {
    func pointer() -> some View {
        #if os(macOS)
        pointerStyle(.columnResize)
        #else
        hoverEffect(.lift)
        #endif
    }
}
