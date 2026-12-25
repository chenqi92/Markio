import MarkioLibrary
import MarkioText
import SwiftUI

/// 最底下一条：同步得怎么样，光标在哪里，多少字，什么编码。
struct StatusBar: View {
    @Environment(AppModel.self) private var model
    @Environment(Seat.self) private var seat
    @Environment(\.skin) private var skin
    @AppStorage("zoom") private var zoom = 1.0
    @State private var showsDocStats = false

    #if os(macOS)
    static let height: CGFloat = 24, size: CGFloat = 11.5
    #else
    static let height: CGFloat = 30, size: CGFloat = 13
    #endif

    private var editor: Editor? { seat.editor(model.doc) }

    var body: some View {
        HStack(spacing: 0) {
            sync
            Spacer(minLength: 12)
            if let editor, editor.isBusy { Busy { editor.working?.cancel() } }
            if let editor { facts(editor) }
            Menu {
                ForEach(Zoom.steps, id: \.self) { step in Toggle(percent(step), isOn: .init { zoom == step } set: { _ in zoom = step }) }
            } label: { word(percent(zoom), interactive: true) }
            .accessibilityLabel("字的大小 \(percent(zoom))")
        }
        .menuStyle(.button).buttonStyle(.plain).menuIndicator(.hidden)
        .padding(.horizontal, 6)
        .frame(height: Self.height)
        .background(alignment: .top) { skin.color(.line).frame(height: 1) }
        .background(skin.color(.bar).ignoresSafeArea())
    }

    // MARK: 同步

    /// 正看着的这一篇在哪个来源里，就说哪个的；停在书架上就说全部的。
    private var places: [Place] {
        if let tab = model.doc.flatMap({ model.tabs[$0] }), let place = model.place(tab.place) { return [place] }
        return model.places
    }

    @ViewBuilder private var sync: some View {
        let status = places.compactMap { model.status[$0.id] }
        if let editor, let trouble = editor.trouble {
            word("没存进去：\(trouble.message)", .bad)
        } else if let work = status.compactMap(\.work).first {
            word("正在同步 \(work.done) / \(work.total)")
        } else if status.contains(where: \.isSyncing) {
            word("正在同步")
        } else if let broken = places.first(where: { model.status[$0.id]?.trouble != nil }) {
            Button { model.placing = .mend(broken) } label: { word(model.complaint(of: broken), .need, interactive: true) }
        } else if let unsent = Optional(status.reduce(0) { $0 + $1.unsent }), unsent > 0 {
            word("还有 \(unsent) 个没传")
        } else if places.contains(where: { $0.origin != .folder }), status.contains(where: { $0.lastSynced != nil }) {
            word("已同步")
        } else if editor?.isWaiting == true {
            word("还没存")
        } else if editor != nil {
            word("已存好")
        }
    }

    // MARK: 这一篇

    @ViewBuilder private func facts(_ editor: Editor) -> some View {
        Button { model.quick = .init(words: ":") } label: { word("\(editor.caret.line):\(editor.caret.column)", interactive: true) }
            .help("跳到第几行").accessibilityLabel("第 \(editor.caret.line) 行，第 \(editor.caret.column) 个字")
        if editor.caret.count > 1 { word("\(editor.caret.count) 个光标") }
        if editor.caret.picked > 0 { word("选中 \(editor.caret.picked.formatted()) 字") }
        Button { showsDocStats.toggle() } label: { word("\(editor.count.formatted()) 字", interactive: true) }
            .popover(isPresented: $showsDocStats) { DocStatsPopover(editor: editor) }
            .help("字数与阅读时间")
        Menu {
            Section("改存成") {
                ForEach(TextCodec.Encoding.allCases, id: \.self) { own in
                    Toggle(own.name, isOn: .init { editor.coding.encoding == own } set: { _ in Task { await editor.recode(Coding(own, editor.coding.newline)) } })
                }
            }
            .disabled(editor.isLocked)
            Section { Menu("照别的编码重新读") { ForEach(TextCodec.Encoding.allCases, id: \.self) { own in Button(own.name) { Task { await editor.reread(as: own) } } } } }
        } label: { word(editor.coding.encoding.name, interactive: true) }
        .accessibilityLabel("编码 \(editor.coding.encoding.name)")
        Menu {
            ForEach([TextCodec.Newline.lf, .crlf], id: \.self) { own in
                Toggle(own.name, isOn: .init { editor.coding.newline == own } set: { _ in Task { await editor.recode(Coding(editor.coding.encoding, own)) } })
            }
        } label: { word(editor.coding.newline.name, interactive: !editor.isLocked) }
        .disabled(editor.isLocked)
        .accessibilityLabel("换行 \(editor.coding.newline.name)")
    }

    private func percent(_ step: Double) -> String { step.formatted(.percent.precision(.fractionLength(0))) }

    @ViewBuilder
    private func word(_ text: String, _ use: Skin.Use = .barInk2, interactive: Bool = false) -> some View {
        let base = Text(text).themed(.ui, Self.size, use).monospacedDigit().lineLimit(1).padding(.horizontal, 8).frame(maxHeight: .infinity).contentShape(.rect)
        if interactive {
            base.pointerHover(cornerRadius: 4, wash: skin.color(.barInk2).opacity(0.12))
        } else {
            base
        }
    }
}

/// 后台正算着一件大事。一眨眼就算完的不用说。
private struct Busy: View {
    let stop: () -> Void
    @Environment(\.skin) private var skin
    @State private var isLong = false

    var body: some View {
        HStack(spacing: 6) {
            if isLong {
                ProgressView().controlSize(.mini)
                Button("停", action: stop).themed(.ui, StatusBar.size, .barInk2)
            }
        }
        .padding(.horizontal, 8)
        .task {
            try? await Task.sleep(for: .milliseconds(300))
            isLong = !Task.isCancelled
        }
    }
}

extension TextCodec.Newline {
    var name: String {
        switch self {
        case .lf: "LF"
        case .crlf: "CRLF"
        case .mixed: "混着"
        }
    }
}
