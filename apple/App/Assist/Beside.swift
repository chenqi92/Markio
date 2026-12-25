import SwiftUI

/// 摆在正文右边，宽窄拖得动。地方不够就先收侧栏，再不够就盖在正文上面，不去挤它。
struct Beside: ViewModifier {
    let talk: Talk
    /// 有侧栏的窗口才有。
    var side: SideState?
    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin
    @AppStorage("talkWidth") private var wide = 360.0
    @AppStorage("sideWidth") private var sideWidth = 260.0
    @State private var start: Double?
    @State private var room: CGFloat = 0
    /// 侧栏是替它让的地方，收起它的时候放回来。
    @State private var hasTucked = false

    /// 正文至少留这么宽，这一栏至少这么宽。
    private static let least: CGFloat = 380, narrow: CGFloat = 300

    private func fits(_ room: CGFloat) -> Bool { room - Self.narrow - 1 >= Self.least }
    private var isOver: Bool { room > 0 && !fits(room) }
    private var width: CGFloat { min(max(wide, Self.narrow), max(Self.narrow, room - (isOver ? 48 : Self.least + 1)), 620) }

    func body(content: Content) -> some View {
        content
            .padding(.trailing, talk.isOpen && !isOver ? width + 1 : 0)
            .overlay(alignment: .trailing) {
                if talk.isOpen {
                    HStack(spacing: 0) {
                        skin.color(.line).frame(width: 1)
                        AssistPanel(talk: talk).frame(width: width).overlay(alignment: .leading) { grip }
                    }
                    .shadow(color: .black.opacity(isOver ? 0.14 : 0), radius: 14)
                }
            }
            .onGeometryChange(for: CGFloat.self) { $0.size.width } action: { now in
                let isFirst = room == 0
                room = now
                if isFirst { makeRoom() }
            }
            .onChange(of: talk.isOpen, makeRoom)
            .onChange(of: isOver, initial: true) { talk.cover = isOver ? .above : .beside }
            // 人自己又打开了侧栏，就不归这里管了。
            .onChange(of: side?.isOut) { if side?.isOut == true { hasTucked = false } }
    }

    private func makeRoom() {
        guard let side, room > 0 else { return }
        if talk.isOpen {
            // 收了侧栏还是不够的，就不去动它。
            if isOver, side.isOut, fits(room + sideWidth) { (side.isTucked, hasTucked) = (true, true) }
        } else if hasTucked {
            #if os(macOS)
            holdWindow()
            #endif
            (side.isTucked, hasTucked) = (side.isNarrow, false)
        }
    }

    #if os(macOS)
    /// 侧栏露出来的时候，系统爱把窄的窗口撑宽。这回不是人叫它出来的，窗口原来多宽还是多宽。
    private func holdWindow() {
        guard let window = model.grip?.window, !window.styleMask.contains(.fullScreen) else { return }
        let old = window.frame
        Task {
            for _ in 0..<40 {
                try? await Task.sleep(for: .milliseconds(16))
                if window.inLiveResize || talk.isOpen { return }
                if window.frame.width > old.width + 1 { window.setFrame(old, display: true) }
            }
        }
    }
    #endif

    private var grip: some View {
        Color.clear.frame(width: 9).contentShape(.rect)
            #if os(macOS)
            .pointerStyle(.columnResize)
            #endif
            .gesture(DragGesture(minimumDistance: 1, coordinateSpace: .global).onChanged {
                let from = start ?? width
                start = from
                wide = min(max(from - $0.translation.width, Self.narrow), 620)
            }.onEnded { _ in start = nil })
            .offset(x: -5).accessibilityHidden(true)
    }
}

#if os(iOS)
/// 手机上是一整页，从底下升起来。
struct Over: ViewModifier {
    @Bindable var talk: Talk
    @Environment(AppModel.self) private var model

    func body(content: Content) -> some View {
        content.onAppear { talk.cover = .page }
            .sheet(isPresented: $talk.isOpen, onDismiss: talk.closed) { AssistPanel(talk: talk).tellingTrouble(model).presentationDragIndicator(.visible) }
    }
}
#endif
