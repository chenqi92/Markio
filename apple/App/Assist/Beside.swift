import SwiftUI

/// 摆在正文右边，宽窄拖得动。
struct Beside: ViewModifier {
    let talk: Talk
    @Environment(\.skin) private var skin
    @AppStorage("talkWidth") private var wide = 360.0
    @State private var start: Double?
    @State private var room: CGFloat = 0

    /// 正文至少留这么宽。
    private static let least: CGFloat = 380

    private var width: CGFloat { min(max(wide, 300), max(300, room - Self.least), 620) }

    func body(content: Content) -> some View {
        HStack(spacing: 0) {
            content
            if talk.isOpen {
                skin.color(.line).frame(width: 1)
                AssistPanel(talk: talk).frame(width: width)
                    .overlay(alignment: .leading) {
                        Color.clear.frame(width: 9).contentShape(.rect)
                            #if os(macOS)
                            .pointerStyle(.columnResize)
                            #endif
                            .gesture(DragGesture(minimumDistance: 1, coordinateSpace: .global).onChanged {
                                let from = start ?? width
                                start = from
                                wide = min(max(from - $0.translation.width, 300), 620)
                            }.onEnded { _ in start = nil })
                            .offset(x: -5).accessibilityHidden(true)
                    }
            }
        }
        .onGeometryChange(for: CGFloat.self) { $0.size.width } action: { room = $0 }
    }
}

#if os(iOS)
/// 手机上是一整页，从底下升起来。
struct Over: ViewModifier {
    @Bindable var talk: Talk
    @Environment(AppModel.self) private var model

    func body(content: Content) -> some View { content.sheet(isPresented: $talk.isOpen) { AssistPanel(talk: talk).tellingTrouble(model).presentationDragIndicator(.visible) } }
}
#endif
