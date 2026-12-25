import MarkioAssist
import MarkioLibrary
import SwiftUI

/// 带着什么，和要说的话。
struct Composer: View {
    let talk: Talk
    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin
    @FocusState private var isTyping: Bool
    @State private var isAdding = false

    var body: some View {
        @Bindable var talk = talk
        VStack(alignment: .leading, spacing: 8) {
            if let asking = talk.asking { consent(asking) }
            if talk.hasLost { Text("选中的那几个字没有带上").themed(.ui, Assist.size - 1.5, .ink2).accessibilityIdentifier("lost") }
            Wrapped(spacing: 6) {
                ForEach(talk.carries.filter { talk.name($0) != nil }, id: \.self) { one in chip(one, talk.name(one) ?? "") }
                CarryMenu(talk: talk, isAdding: $isAdding)
            }
            HStack(alignment: .bottom, spacing: 4) {
                TextField("说点什么", text: $talk.words, axis: .vertical).textFieldStyle(.plain).lineLimit(1...8).themed(.ui, Assist.size).focused($isTyping)
                    .padding(.vertical, (Assist.tap - Assist.size * 1.3) / 2)
                    .accessibilityIdentifier("say")
                    #if os(macOS)
                    .onSubmit { Press.once(talk.send) }
                    .onExitCommand { talk.close(); talk.editor?.grab() }
                    #endif
                if talk.isBusy {
                    button("停", "stop.fill", action: talk.stop)
                } else {
                    button("发", "arrow.up") { Press.once(send) }.disabled(!talk.canSend).keyboardShortcut(isTyping ? KeyboardShortcut(.return, modifiers: .command) : nil)
                }
            }
            .padding(.leading, 12).padding(.trailing, 5).padding(.vertical, 3)
            .background(skin.color(.raised), in: shape)
            .overlay { shape.strokeBorder(skin.color(isTyping ? .accent : .line), lineWidth: isTyping ? 1.5 : 1) }
        }
        .padding(12)
        // 照上次的样子开着的，没人叫它，光标还留在正文里。
        .onChange(of: talk.asks, initial: true) { if talk.asks > 0 { focus() } }
        // 正文里的卡片也挂着 ⌘ 回车，光标在这里的时候归这里。
        .onChange(of: isTyping, initial: true) { talk.isTyping = isTyping }
        .onDisappear { talk.isTyping = false }
        .sheet(isPresented: $isAdding) { DocPicker { talk.carry(.doc($0)) } }
    }

    private func send() {
        talk.send()
        #if os(iOS)
        // 手机上键盘占了一半，发出去就收起来，好看回答。
        if !model.isDesk { isTyping = false }
        #endif
    }

    /// 手机上一打开就冒键盘，会把刚说过的话盖掉一半。
    private func focus() {
        #if os(iOS)
        guard model.isDesk else { return }
        #endif
        isTyping = true
    }

    private var shape: RoundedRectangle { RoundedRectangle(cornerRadius: min(14, skin.shape.radius + 2)) }

    private func button(_ name: String, _ symbol: String, action: @escaping () -> Void) -> some View {
        Button(action: action) { SendMark(symbol: symbol) }.buttonStyle(.plain).help(name).accessibilityLabel(name).frame(height: Assist.tap)
    }

    private func consent(_ words: String) -> some View {
        VStack(alignment: .leading, spacing: 10) {
            Text(words).themed(.ui, Assist.size).fixedSize(horizontal: false, vertical: true)
            HStack(spacing: 10) {
                StrongButton("发", symbol: "paperplane.fill") { talk.answer(true) }
                QuietButton("不发") { talk.answer(false) }
            }
        }
        .padding(12).frame(maxWidth: .infinity, alignment: .leading)
        .background(skin.color(.needWash), in: shape)
        .accessibilityElement(children: .contain).accessibilityIdentifier("consent")
    }

    // MARK: 带着什么

    private func chip(_ one: Carry, _ name: String) -> some View {
        Button { talk.drop(one) } label: {
            HStack(spacing: 5) {
                Text(name).lineLimit(1).truncationMode(.middle)
                Image(systemName: "xmark").font(.system(size: 8.5, weight: .bold)).foregroundStyle(skin.color(.ink2)).accessibilityHidden(true)
            }
            .themed(.ui, Assist.size - 1.5).padding(.horizontal, 9).frame(height: Assist.tap - 4).frame(maxWidth: 220)
            .background(skin.color(.sunk), in: .capsule).contentShape(.capsule)
        }
        .buttonStyle(.plain).accessibilityLabel("不带 \(name)").accessibilityIdentifier("chip").fixedSize()
    }
}

/// 还能带上什么。单独一层，打字的时候不跟着重算。
private struct CarryMenu: View {
    let talk: Talk
    @Binding var isAdding: Bool
    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin
    /// 每一处来源，和它头一层的文件夹。
    @State private var folders: [Where] = []

    private var mind: Mind { model.store.mind }

    var body: some View {
        Menu {
            if model.doc != nil { toggle(.here, "这一篇", "doc.text") }
            if talk.name(.selection) != nil { toggle(.selection, "选中的", "text.cursor") }
            if model.isDesk, !model.tabs.list.isEmpty { toggle(.tabs, "开着的几篇", "rectangle.on.rectangle") }
            Button("加几个文件…", systemImage: "doc.badge.plus") { isAdding = true }
            Divider()
            toggle(.library, "整个库", "books.vertical")
            if !folders.isEmpty { Menu("文件夹", systemImage: "folder") { ForEach(folders, id: \.self) { toggle(.folder($0), talk.name(.folder($0)) ?? $0.name, "folder") } } }
            if !model.tags.isEmpty { Menu("标签", systemImage: "number") { ForEach(model.tags.prefix(60)) { toggle(.tag($0.name), $0.name, "number") } } }
            if talk.carries.contains(where: \.isWide) {
                Divider()
                Toggle("让它自己翻笔记", isOn: .init { mind.saved.usesTools } set: { isOn in mind.change { $0.usesTools = isOn } })
            }
        } label: {
            Image(systemName: "plus").font(.system(size: Assist.size - 2, weight: .semibold)).foregroundStyle(skin.color(.ink2))
                .frame(width: Assist.tap - 4, height: Assist.tap - 4).background(skin.color(.sunk), in: .circle).contentShape(.circle)
        }
        .menuStyle(.button).buttonStyle(.plain).menuIndicator(.hidden).fixedSize().accessibilityLabel("带上").accessibilityIdentifier("carry")
        .task(id: model.store.turn) {
            let (docs, places) = (model.docs, model.places.map(\.id))
            folders = await Task.detached {
                let tops = Set(docs.compactMap { card in card.isLoose ? nil : card.path.split(separator: "/").dropLast().first.map { Where(place: card.place, path: String($0)) } })
                return (places.count > 1 ? places.map { Where(place: $0, path: "") } : []) + tops.sorted { $0.path.localizedStandardCompare($1.path) == .orderedAscending }.prefix(80)
            }.value
        }
    }

    private func toggle(_ one: Carry, _ name: String, _ symbol: String) -> some View {
        Toggle(isOn: .init { talk.carries.contains(one) } set: { $0 ? talk.carry(one) : talk.drop(one) }) { Label(name, systemImage: symbol) }
    }
}

private struct SendMark: View {
    let symbol: String
    @Environment(\.skin) private var skin
    @Environment(\.isEnabled) private var isEnabled

    var body: some View {
        Image(systemName: symbol).font(.system(size: Assist.size - 2, weight: .bold)).foregroundStyle(skin.color(isEnabled ? .onAccent : .ink3))
            .frame(width: Assist.size * 1.8, height: Assist.size * 1.8).background(skin.color(isEnabled ? .accent : .sunk), in: .circle)
            .frame(width: Assist.tap).contentShape(.rect)
    }
}

/// 一个挨一个摆，放不下就换一行。
struct Wrapped: Layout {
    var spacing: CGFloat = 6

    func sizeThatFits(proposal: ProposedViewSize, subviews: Subviews, cache: inout ()) -> CGSize {
        let rows = rows(proposal.width ?? .infinity, subviews)
        return CGSize(width: proposal.width ?? rows.map(\.width).max() ?? 0, height: rows.reduce(0) { $0 + $1.height } + spacing * CGFloat(max(0, rows.count - 1)))
    }

    func placeSubviews(in bounds: CGRect, proposal: ProposedViewSize, subviews: Subviews, cache: inout ()) {
        var top = bounds.minY
        for row in rows(bounds.width, subviews) {
            var left = bounds.minX
            for (at, size) in row.items {
                subviews[at].place(at: CGPoint(x: left, y: top + (row.height - size.height) / 2), proposal: ProposedViewSize(size))
                left += size.width + spacing
            }
            top += row.height + spacing
        }
    }

    private struct Row { var items: [(Int, CGSize)] = [], width: CGFloat = 0, height: CGFloat = 0 }

    private func rows(_ room: CGFloat, _ subviews: Subviews) -> [Row] {
        var out = [Row()]
        for at in subviews.indices {
            var size = subviews[at].sizeThatFits(.unspecified)
            size.width = min(size.width, room)
            let step = out[out.count - 1].items.isEmpty ? 0 : spacing
            if out[out.count - 1].width + step + size.width > room, !out[out.count - 1].items.isEmpty { out.append(Row()) }
            let gap = out[out.count - 1].items.isEmpty ? 0 : spacing
            out[out.count - 1].items.append((at, size))
            out[out.count - 1].width += gap + size.width
            out[out.count - 1].height = max(out[out.count - 1].height, size.height)
        }
        return out
    }
}

/// 挑几篇带上。
private struct DocPicker: View {
    let pick: (DocID) -> Void
    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin
    @Environment(\.dismiss) private var dismiss
    @State private var words = ""
    @State private var found: [DocCard] = []

    var body: some View {
        NavigationStack {
            List(found) { card in
                Button {
                    pick(card.id)
                    dismiss()
                } label: {
                    HStack {
                        Text(card.name).lineLimit(1)
                        Spacer(minLength: 8)
                        Text(card.folder).foregroundStyle(skin.color(.ink2)).lineLimit(1).truncationMode(.head)
                    }
                    .themed(.ui, Assist.size).contentShape(.rect)
                }
                .buttonStyle(.plain).listRowBackground(skin.color(.page))
            }
            .listPaper(skin)
            .searchable(text: $words, prompt: "名字")
            .navigationTitle("带上哪一篇")
            #if os(iOS)
            .navigationBarTitleDisplayMode(.inline)
            #endif
            .toolbar { ToolbarItem(placement: .cancellationAction) { Button("取消") { dismiss() } } }
        }
        .task(id: words) {
            let (docs, words) = (model.docs, words)
            let some = await Task.detached { Array(docs.lazy.filter { $0.original == nil && (words.isEmpty || $0.path.localizedStandardContains(words) || $0.name.localizedStandardContains(words)) }.prefix(80)) }.value
            if !Task.isCancelled { found = some }
        }
        #if os(macOS)
        .frame(width: 460, height: 480)
        #endif
    }
}
