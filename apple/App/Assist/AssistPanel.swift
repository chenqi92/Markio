import MarkioAssist
import MarkioLibrary
import MarkioText
import SwiftUI

/// 和它说话的那一栏。电脑和平板上在正文旁边，手机上是一整页。
struct AssistPanel: View {
    let talk: Talk
    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin
    @Environment(\.openURL) private var openURL
    #if os(macOS)
    @Environment(\.openSettings) private var openSettings
    #else
    @State private var isSetting = false
    #endif
    @State private var isListing = false
    @State private var isPicking = false

    private var mind: Mind { model.store.mind }

    var body: some View {
        VStack(spacing: 0) {
            top
            Hairline()
            if isListing {
                ChatList(talk: talk) { isListing = false }
            } else {
                turns
                if talk.isUnsaved { unsaved }
                if let card = talk.stored { stored(card) }
                if mind.isReady { Composer(talk: talk) }
            }
        }
        .background(skin.color(.page).ignoresSafeArea())
        .accessibilityElement(children: .contain).accessibilityIdentifier("panel")
        .sheet(isPresented: $isPicking) { if let provider = mind.provider { ModelPicker(provider: provider, mind: mind) } }
        #if os(iOS)
        .sheet(isPresented: $isSetting) { NavigationStack { SettingsScreen() }.environment(model) }
        #endif
    }

    /// 存不进去的说出来，退出之前还能再试。
    private var unsaved: some View {
        HStack(spacing: 10) {
            Text("这段对话没存进去").themed(.ui, Assist.size - 1, .bad)
            Button("再试") { Task { await talk.saveAgain() } }.buttonStyle(.bordered).controlSize(.small)
            Spacer(minLength: 0)
        }
        .padding(.horizontal, 16).padding(.vertical, 6).accessibilityElement(children: .contain).accessibilityIdentifier("unsaved")
    }

    /// 存成的那一篇叫什么、在哪里。
    private func stored(_ card: DocCard) -> some View {
        HStack(spacing: 10) {
            Text("“\(card.name)”存在“\(card.folder.isEmpty ? model.place(card.place)?.name ?? "" : card.folder)”里").themed(.ui, Assist.size - 1, .ink2).lineLimit(2)
            Button("去看") { talk.visit(card) }.buttonStyle(.bordered).controlSize(.small)
            Spacer(minLength: 0)
        }
        .padding(.horizontal, 16).padding(.vertical, 6).accessibilityElement(children: .contain).accessibilityIdentifier("stored")
    }

    // MARK: 上面一排

    private var top: some View {
        HStack(spacing: 2) {
            if model.isDesk, model.doc != nil {
                Button {
                    model.showsOutline = true
                } label: {
                    Image(systemName: "list.bullet.indent")
                        .font(.system(size: 12.5, weight: .medium))
                        .foregroundStyle(skin.color(.ink2))
                        .frame(width: Assist.tap - 2, height: Assist.tap - 2)
                        .contentShape(.rect)
                }
                .buttonStyle(.plain)
                .help("切到大纲和链接 ⇧⌘R")
            }
            Button { isListing.toggle() } label: {
                HStack(spacing: 5) {
                    Text(isListing ? "以前的对话" : talk.chat.title).themed(.ui, Assist.size, weight: 600).lineLimit(1)
                    Image(systemName: isListing ? "chevron.up" : "chevron.down").font(.system(size: 10, weight: .semibold)).foregroundStyle(skin.color(.ink2)).accessibilityHidden(true)
                }
                .frame(minHeight: Assist.tap).contentShape(.rect)
            }
            .buttonStyle(.plain).accessibilityIdentifier("chat-title")
            Spacer(minLength: 6)
            if mind.isReady { models }
            icon("新的对话", "square.and.pencil") {
                isListing = false
                talk.fresh()
            }
            .disabled(talk.turns.isEmpty && !isListing)
            icon("收起", "xmark", action: talk.close)
        }
        .padding(.leading, model.isDesk && model.doc != nil ? 8 : 14).padding(.trailing, 6).padding(.vertical, 3)
    }

    private var models: some View {
        Menu {
            ForEach(mind.ready) { provider in
                Section(provider.name) {
                    if let own = mind.saved.models[provider.id] {
                        Toggle(own.name, isOn: .init { mind.saved.provider == provider.id } set: { _ in mind.choose(provider: provider.id) })
                    }
                }
            }
            Button("换一个模型…") { isPicking = true }
        } label: {
            HStack(spacing: 4) {
                Text(mind.model?.name ?? "").lineLimit(1).truncationMode(.middle)
                Image(systemName: "chevron.down").font(.system(size: 9, weight: .semibold)).accessibilityHidden(true)
            }
            .themed(.ui, Assist.size - 1, .ink2).frame(minHeight: Assist.tap).contentShape(.rect)
        }
        .menuStyle(.button).buttonStyle(.plain).menuIndicator(.hidden).frame(maxWidth: 150, alignment: .trailing).fixedSize(horizontal: false, vertical: true)
        .accessibilityLabel("模型 \(mind.model?.name ?? "")").accessibilityIdentifier("model")
    }

    private func icon(_ name: String, _ symbol: String, action: @escaping () -> Void) -> some View { AssistIcon(name: name, symbol: symbol, action: action) }

    // MARK: 说过的

    @ViewBuilder private var turns: some View {
        if !mind.isReady {
            VStack(spacing: 16) {
                Text("先选一个模型").themed(.ui, Assist.size + 1, .ink2)
                StrongButton("去选", symbol: "sparkles", scale: .hero) {
                    model.preferredSettingsTab = .ai
                    #if os(macOS)
                    openSettings()
                    #else
                    isSetting = true
                    #endif
                }
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity)
        } else if talk.turns.isEmpty {
            Starters(talk: talk)
        } else {
            Follower {
                LazyVStack(alignment: .leading, spacing: 26) {
                    ForEach(talk.turns) { showing in
                        TurnView(showing: showing, talk: talk, isLast: showing.id == talk.turns.last?.id) { goal in talk.follow(goal) { openURL($0) } }
                    }
                    if let next = talk.next { Text("说完接着：\(next.name)").themed(.ui, Assist.size - 1, .ink2).accessibilityIdentifier("next") }
                    if talk.turns.count > 1, !talk.isBusy { Text("一共 \(talk.chat.usage.words)").themed(.ui, Assist.size - 2, .ink3).monospacedDigit() }
                }
                .padding(.horizontal, 16).padding(.vertical, 18)
            }
            .id(talk.chat.id)
            #if os(iOS)
            .scrollDismissesKeyboard(.interactively)
            #endif
        }
    }
}

/// 这一栏里字多大、按的地方多大。
enum Assist {
    #if os(macOS)
    static let size: CGFloat = 13.5, tap: CGFloat = 28
    #else
    static let size: CGFloat = 15.5, tap: CGFloat = 44
    #endif
}

struct AssistIcon: View {
    let name: String
    let symbol: String
    var size: CGFloat = Assist.size
    let action: () -> Void
    @Environment(\.skin) private var skin
    @Environment(\.isEnabled) private var isEnabled

    var body: some View {
        Button(name, systemImage: symbol, action: action).labelStyle(.iconOnly).font(.system(size: size, weight: .regular)).frame(width: Assist.tap, height: Assist.tap)
            .contentShape(.rect).buttonStyle(.plain).foregroundStyle(skin.color(isEnabled ? .ink2 : .ink3)).help(name)
    }
}

extension Usage {
    var words: String { "读 \(read.formatted()) · 写 \(wrote.formatted())" }
}

/// 还没说话的时候：能替人做的几件事。
private struct Starters: View {
    let talk: Talk
    @Environment(\.skin) private var skin

    var body: some View {
        ScrollView {
            if let editor = talk.editor {
                LazyVStack(alignment: .leading, spacing: 1) {
                    ForEach(editor.jobs) { job in
                        Button { talk.begin(job, in: editor) } label: {
                            HStack(spacing: 11) {
                                Image(systemName: job.symbol).font(.system(size: Assist.size)).foregroundStyle(skin.color(.ink2)).frame(width: 22)
                                Text(job.name).themed(.ui, Assist.size)
                                Spacer(minLength: 0)
                            }
                            .padding(.horizontal, 10).frame(minHeight: Assist.tap + 2).contentShape(.rect)
                        }
                        .buttonStyle(.plain)
                    }
                }
                .padding(.horizontal, 8).padding(.vertical, 10)
            }
        }
        .frame(maxHeight: .infinity)
    }
}

/// 一问一答。
private struct TurnView: View {
    let showing: Showing
    let talk: Talk
    let isLast: Bool
    let follow: (Goal) -> Void
    @Environment(\.skin) private var skin
    @State private var showsThought = false

    private var turn: Chat.Turn { showing.turn }

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            question
            if showing.isThinking { HStack(spacing: 8) { ProgressView().controlSize(.small); small("在想") } } else if turn.thought != nil || !turn.thinking.isEmpty { thought }
            ForEach(turn.steps) { step in
                HStack(spacing: 7) {
                    if step.isDone { Image(systemName: step.isError ? "exclamationmark.circle" : "checkmark").font(.system(size: Assist.size - 3)).accessibilityHidden(true) } else { ProgressView().controlSize(.mini) }
                    Text(step.say).lineLimit(2)
                }
                .themed(.ui, Assist.size - 1, .ink2)
            }
            if showing.hasWords { AnswerView(page: showing.page).onAppear { (showing.page.follow, showing.page.source) = (follow, talk.source) } }
            if !turn.proposals.isEmpty { Proposals(showing: showing, talk: talk) }
            if !showing.isLive { ending }
        }
        .accessibilityElement(children: .contain).accessibilityIdentifier("turn")
    }

    private func small(_ text: String, _ use: Skin.Use = .ink2) -> some View { Text(text).themed(.ui, Assist.size - 1.5, use).monospacedDigit() }

    // MARK: 问的

    @ViewBuilder private var question: some View {
        VStack(alignment: skin.slots.msg == "fill" ? .trailing : .leading, spacing: 6) {
            Bubble { Text(turn.question).themed(.ui, Assist.size, skin.slots.msg == "fill" ? .washInk : .ink).lineSpacing(3).textSelection(.enabled) }
            let about = (turn.carried + [turn.withheld > 0 ? "没发 \(turn.withheld) 处" : "", turn.missing > 0 ? "后面 \(turn.missing) 字没给它看" : ""]).filter { !$0.isEmpty }
            if !about.isEmpty { small(about.joined(separator: " · ")).multilineTextAlignment(skin.slots.msg == "fill" ? .trailing : .leading).accessibilityIdentifier("about") }
        }
        .frame(maxWidth: .infinity, alignment: skin.slots.msg == "fill" ? .trailing : .leading)
    }

    private var thought: some View {
        VStack(alignment: .leading, spacing: 6) {
            Button { showsThought.toggle() } label: {
                HStack(spacing: 5) {
                    small(turn.thought.map { "想了 \(max(1, Int($0.rounded()))) 秒" } ?? "想过了")
                    if !turn.thinking.isEmpty { Image(systemName: showsThought ? "chevron.up" : "chevron.down").font(.system(size: 9, weight: .semibold)).foregroundStyle(skin.color(.ink2)).accessibilityHidden(true) }
                }
                .frame(minHeight: Assist.tap - 8).contentShape(.rect)
            }
            .buttonStyle(.plain).disabled(turn.thinking.isEmpty).accessibilityIdentifier("thought")
            if showsThought {
                Text(turn.thinking).themed(.ui, Assist.size - 1, .ink2).lineSpacing(4).textSelection(.enabled)
                    .padding(.leading, 12).overlay(alignment: .leading) { skin.color(.line).frame(width: 2) }
            }
        }
    }

    // MARK: 说完以后

    @ViewBuilder private var ending: some View {
        if let redo = showing.redo {
            HStack(spacing: 8) {
                if redo.isEmpty { ProgressView().controlSize(.small) }
                small(redo.isEmpty ? "重来" : (turn.canGoOn ? "没成：" : "没重来成：") + redo, redo.isEmpty ? .ink2 : .bad).fixedSize(horizontal: false, vertical: true)
                if showing.next != nil, isLast, !talk.isBusy { Button("接着说") { talk.goOn(showing) }.buttonStyle(.bordered).controlSize(.small) }
            }
            .accessibilityElement(children: .contain).accessibilityIdentifier("redo")
        }
        if turn.bared > 0 { small("太长，前面 \(turn.bared) 次附着的正文没带上").accessibilityIdentifier("bared") }
        if turn.dropped > 0 { small("太长，前面 \(turn.dropped) 次问答没带上").accessibilityIdentifier("dropped") }
        if turn.end != .done {
            HStack(spacing: 10) {
                Text(turn.trouble ?? turn.end.words).themed(.ui, Assist.size - 1, turn.end == .failed || turn.end == .cut ? .bad : .ink2).fixedSize(horizontal: false, vertical: true).accessibilityIdentifier("ending")
                if isLast, !talk.isBusy {
                    if turn.canGoOn { Button("接着说") { talk.goOn(showing) } } else { Button(showing.turn.hasWords ? "重来" : "再试") { talk.again(showing) } }
                }
            }
            .buttonStyle(.bordered).controlSize(.small)
        }
        HStack(spacing: 0) {
            if showing.hasWords {
                Group {
                    AssistIcon(name: "拷贝", symbol: "doc.on.doc", size: Assist.size - 1) { talk.copy(showing) }
                    if talk.editor?.isLocked == false { AssistIcon(name: "放到光标处", symbol: talk.hasPlaced(showing) ? "checkmark" : "text.insert", size: Assist.size - 1) { talk.insert(showing) } }
                    AssistIcon(name: "存成新的一篇", symbol: talk.just.contains(.saved(showing.id)) ? "checkmark" : "square.and.arrow.down", size: Assist.size - 1) { Task { await talk.keep(showing) } }
                    if isLast, !talk.isBusy, turn.end == .done { AssistIcon(name: "重来", symbol: "arrow.clockwise", size: Assist.size - 1) { talk.again(showing) } }
                }
                .padding(.leading, -((Assist.tap - Assist.size) / 2 - 1)).padding(.trailing, (Assist.tap - Assist.size) / 2 - 1)
            }
            Spacer(minLength: 0)
            if turn.usage != Usage() { small(turn.usage.words, .ink3).accessibilityIdentifier("usage") }
        }
    }
}

/// 问的那一句垫着什么，跟着主题。
private struct Bubble<Content: View>: View {
    @ViewBuilder let content: Content
    @Environment(\.skin) private var skin

    var body: some View {
        switch skin.slots.msg {
        case "line":
            content.padding(.leading, 12).frame(maxWidth: .infinity, alignment: .leading).overlay(alignment: .leading) { skin.color(.rule).frame(width: 2) }
        case "outline":
            content.padding(.horizontal, 12).padding(.vertical, 9).frame(maxWidth: .infinity, alignment: .leading)
                .background(skin.color(.sunk), in: shape).overlay { shape.strokeBorder(skin.color(.edge), lineWidth: max(1, skin.lineWidth)) }
        default:
            content.padding(.horizontal, 13).padding(.vertical, 9).background(skin.color(.wash), in: shape).padding(.leading, 30)
        }
    }

    private var shape: RoundedRectangle { RoundedRectangle(cornerRadius: min(14, skin.shape.radius + 2)) }
}

/// 它提议的改动，一处一处看，点了才写。
private struct Proposals: View {
    let showing: Showing
    let talk: Talk
    @Environment(\.skin) private var skin

    private var waiting: [Proposal] { showing.turn.proposals.filter { $0.state == .waiting } }

    var body: some View {
        VStack(alignment: .leading, spacing: 10) {
            ForEach(showing.turn.proposals) { ProposalCard(one: $0, showing: showing, talk: talk, isBusy: showing.isLive || showing.isWriting) }
            if !showing.isLive, waiting.count > 1 || showing.canUndo {
                Wrapped(spacing: 8) {
                    if waiting.count > 1 { Button("全部写进去") { Task { await talk.write(Set(waiting.map(\.id)), in: showing) } } }
                    if showing.canUndo { Button("撤销") { Task { await talk.undo(showing) } } }
                }
                .buttonStyle(.bordered).disabled(showing.isWriting)
            }
        }
        .accessibilityElement(children: .contain).accessibilityIdentifier("proposals")
    }
}

private struct ProposalCard: View {
    let one: Proposal
    let showing: Showing
    let talk: Talk
    let isBusy: Bool
    @Environment(\.skin) private var skin

    /// 在后台比一次就够，下面接着说话的时候不重比。
    @State private var lines: [[Compare.Piece]] = []

    private nonisolated static func lines(_ kind: Suggestion.Kind) -> [[Compare.Piece]] {
        switch kind {
        case let .swap(old, new): Compare.mixed(from: old, to: new).lines
        case let .append(text), let .create(text): [Compare.Piece(text.trimmingCharacters(in: .newlines), .new)].lines
        }
    }

    private var sort: String {
        switch one.change.kind {
        case .swap: "改"
        case .append: "末尾加上"
        case .create: "新建"
        }
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack(spacing: 6) {
                Text(sort).foregroundStyle(skin.color(.ink2))
                Text(one.label).fontWeight(.semibold).lineLimit(1).truncationMode(.head)
                Spacer(minLength: 0)
            }
            .themed(.ui, Assist.size - 0.5)
            if one.state != .dropped {
                ScrollView {
                    LazyVStack(alignment: .leading, spacing: 4) { ForEach(Array(lines.enumerated()), id: \.offset) { MixedLine(pieces: $1) } }
                }
                .frame(maxHeight: 220).fixedSize(horizontal: false, vertical: true)
            }
            HStack(spacing: 8) {
                switch one.state {
                case .waiting:
                    StrongButton("写进去", symbol: "checkmark") { Task { await talk.write([one.id], in: showing) } }
                    QuietButton("不要") { Task { await talk.drop(one.id, in: showing) } }
                case .writing: Text("正在写").themed(.ui, Assist.size - 1, .ink2)
                case .written: Label("写进去了", systemImage: "checkmark").themed(.ui, Assist.size - 1, .ok)
                case .dropped: Text("没要").themed(.ui, Assist.size - 1, .ink2)
                case let .failed(why): Text(why).themed(.ui, Assist.size - 1, .bad)
                }
            }
            .disabled(isBusy)
        }
        .padding(12).frame(maxWidth: .infinity, alignment: .leading)
        .background(skin.color(.raised), in: .rect(cornerRadius: min(12, skin.shape.radius)))
        .overlay { RoundedRectangle(cornerRadius: min(12, skin.shape.radius)).strokeBorder(skin.color(.line), lineWidth: max(0.5, skin.lineWidth)) }
        .accessibilityElement(children: .contain).accessibilityIdentifier("proposal")
        .task(id: one.id) {
            let kind = one.change.kind
            lines = await Task.detached { Self.lines(kind) }.value
        }
    }
}

/// 以前的对话。
private struct ChatList: View {
    let talk: Talk
    let done: () -> Void
    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin
    @State private var words = ""
    @State private var cards: [ChatCard]?
    @State private var renaming: ChatCard?
    @State private var name = ""
    @State private var dropping: ChatCard?

    private struct Ask: Equatable { var words: String, turn: Int }

    var body: some View {
        VStack(spacing: 0) {
            TextField("搜", text: $words).textFieldStyle(.plain).themed(.ui, Assist.size).padding(.horizontal, 10).frame(minHeight: Assist.tap + 2)
                .background(skin.color(.sunk), in: .rect(cornerRadius: min(skin.shape.radius, 8))).padding(.horizontal, 12).padding(.vertical, 10)
                #if os(iOS)
                .autocorrectionDisabled().textInputAutocapitalization(.never)
                #endif
                .accessibilityIdentifier("chat-search")
            ScrollView {
                LazyVStack(spacing: 1) {
                    ForEach(cards ?? []) { card in
                        Button {
                            Task {
                                await talk.load(card.id)
                                done()
                            }
                        } label: { row(card) }
                            .buttonStyle(.plain)
                            .contextMenu { menu(card) }
                    }
                }
                .padding(.horizontal, 8)
            }
            .overlay { if cards?.isEmpty == true { Text(words.isEmpty ? "还没有说过话" : "没有找到").themed(.ui, Assist.size, .ink3) } }
        }
        .task(id: Ask(words: words, turn: talk.filed)) { cards = await model.store.mind.chats.list(words) }
        .alert("改名", isPresented: .init { renaming != nil } set: { if !$0 { renaming = nil } }, presenting: renaming) { one in
            TextField("名字", text: $name)
            Button("好") { Task { await talk.rename(one.id, to: name) } }
            Button("取消", role: .cancel) {}
        }
        .confirmationDialog("删掉“\(dropping?.title ?? "")”", isPresented: .init { dropping != nil } set: { if !$0 { dropping = nil } }, titleVisibility: .visible, presenting: dropping) { one in
            Button("删掉", role: .destructive) { Task { await talk.delete(one.id) } }
        } message: { _ in Text("删了找不回来") }
    }

    private func row(_ card: ChatCard) -> some View {
        let isOn = card.id == talk.chat.id
        return HStack(spacing: 8) {
            Text(card.title).themed(.ui, Assist.size, isOn ? .washInk : .ink).lineLimit(1)
            Spacer(minLength: 0)
            Text(card.modified.short).themed(.ui, Assist.size - 2, isOn ? .washInk : .ink3).monospacedDigit()
            Menu { menu(card) } label: { Image(systemName: "ellipsis").font(.system(size: Assist.size - 1)).foregroundStyle(skin.color(.ink2)).frame(width: Assist.tap - 4, height: Assist.tap - 4).contentShape(.rect) }
                .menuStyle(.button).buttonStyle(.plain).menuIndicator(.hidden).fixedSize().accessibilityLabel("更多")
        }
        .padding(.leading, 10).padding(.trailing, 4).frame(minHeight: Assist.tap + 4)
        .background(isOn ? skin.color(.wash) : .clear, in: .rect(cornerRadius: min(skin.shape.radius, 7))).contentShape(.rect)
    }

    @ViewBuilder private func menu(_ card: ChatCard) -> some View {
        Button("改名…", systemImage: "pencil") { (name, renaming) = (card.title, card) }
        Button("存成一篇笔记", systemImage: "square.and.arrow.down") { Task { await talk.keep(card.id) } }
        Divider()
        Button("删掉", systemImage: "trash", role: .destructive) { dropping = card }
    }
}
