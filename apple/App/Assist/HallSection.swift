#if os(macOS)
import MarkioAssist
import SwiftUI

/// 设置里的开关：让本机别的 AI 软件来查笔记。
struct HallSection: View {
    let hall: Hall
    @Environment(\.skin) private var skin
    @State private var isRenewing = false
    @State private var isCopied = false

    private var isOn: Bool { hall.state != .closed }
    private func turn(_ isOn: Bool) { if isOn { Task { await hall.open() } } else { hall.close() } }

    var body: some View {
        Section {
            Toggle("让这台电脑上别的 AI 软件查笔记", isOn: .init { isOn } set: { turn($0) }).accessibilityIdentifier("hall")
            switch hall.state {
            case let .failed(why): Text(why).foregroundStyle(skin.color(.bad)).fixedSize(horizontal: false, vertical: true)
            case let .open(port):
                VStack(alignment: .leading, spacing: 10) {
                    // 令牌不摆在屏幕上，拷出去的那一份里有。
                    Text(Gate.setup(port: port, token: "••••••••")).font(.system(size: 12, design: .monospaced)).foregroundStyle(skin.color(.ink)).textSelection(.enabled)
                        .frame(maxWidth: .infinity, alignment: .leading).padding(12).background(skin.color(.sunk), in: .rect(cornerRadius: min(skin.shape.radius, 8)))
                        .accessibilityIdentifier("hall-setup")
                    HStack(spacing: 12) {
                        Button(isCopied ? "拷好了" : "拷贝") {
                            if let setup = hall.setup { Clipboard.put(setup) }
                            isCopied = true
                        }
                        .accessibilityIdentifier("hall-copy")
                        Button("换一个令牌") { isRenewing = true }
                    }
                }
                .task(id: isCopied) {
                    try? await Task.sleep(for: .seconds(2))
                    if !Task.isCancelled { isCopied = false }
                }
                .confirmationDialog("填过旧令牌的软件就进不来了", isPresented: $isRenewing, titleVisibility: .visible) { Button("换一个", role: .destructive) { Task { await hall.renew() } } }
            default: EmptyView()
            }
        }
        .listRowBackground(skin.color(.page))
    }
}
#endif
