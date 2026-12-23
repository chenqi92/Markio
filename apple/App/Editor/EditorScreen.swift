import MarkioLibrary
import MarkioText
import PhotosUI
import SwiftUI

/// 打开一篇，读到了再显示。
struct EditorScreen: View {
    let doc: DocID
    /// 没有并排的列表时，要有路可退。
    var back: (() -> Void)?
    @Environment(AppModel.self) private var model
    @Environment(Seat.self) private var seat
    @Environment(\.skin) private var skin
    @State private var editor: Editor?

    private var backPlace: ToolbarItemPlacement {
        #if os(iOS)
        .topBarLeading
        #else
        .navigation
        #endif
    }

    var body: some View {
        ZStack {
            skin.color(.page).ignoresSafeArea()
            if let editor { EditorBody(editor: editor) }
        }
        .toolbar {
            if let back {
                ToolbarItem(placement: backPlace) { Button("返回", systemImage: "chevron.left", action: back) }
            }
        }
        .task(id: doc) {
            guard editor == nil, let taken = await seat.take(doc, model, skin) else { return }
            // 等的时候这一层已经不在了。
            if Task.isCancelled { seat.leave(taken) } else { editor = taken }
        }
        .onDisappear {
            guard let editor else { return }
            seat.leave(editor)
            self.editor = nil
        }
    }
}

private struct EditorBody: View {
    let editor: Editor
    @Environment(AppModel.self) private var model
    @Environment(Seat.self) private var seat
    @Environment(\.skin) private var skin
    @Environment(\.fontsArrived) private var fonts
    @Environment(\.scenePhase) private var phase
    @Environment(\.openURL) private var openURL
    @State private var showsSide = false
    @State private var showsHistory = false
    @State private var renaming: DocCard?
    @State private var picking = false
    @State private var picked: PhotosPickerItem?
    @State private var choices: [DocCard] = []

    var body: some View {
        GeometryReader { room in
            // 铺满整屏，字从顶栏和格式条的玻璃底下滑过去。
            Page(editor: editor, skin: skin, fonts: fonts, covered: room.safeAreaInsets).ignoresSafeArea(.all, edges: .vertical)
        }
            .safeAreaInset(edge: .bottom, spacing: 0) {
                VStack(spacing: 0) {
                    if editor.isWriting, let words = editor.linking { LinkSuggest(editor: editor, words: words) }
                    #if os(iOS)
                    if editor.isWriting { FormatBar(editor: editor, addPicture: { picking = true }, addInk: { seat.ink = InkPadModel(editor) }) }
                    #endif
                }
            }
            .onAppear(perform: connect)
            .onChange(of: phase) { if phase != .active { Task { await editor.save() } } }
            .onChange(of: model.place, initial: true) {
                guard let place = model.place else { return }
                editor.reveal(place)
                model.place = nil
            }
            .inspector(isPresented: $showsSide) {
                EditorSide(editor: editor, isShown: $showsSide).inspectorColumnWidth(min: 240, ideal: 280, max: 360)
            }
            .toolbar { tools }
            .sheet(isPresented: $showsHistory) { HistoryScreen(editor: editor) }
            .photosPicker(isPresented: $picking, selection: $picked, matching: .images)
            .onChange(of: picked) {
                guard let item = picked else { return }
                picked = nil
                Task {
                    if let data = try? await item.loadTransferable(type: Data.self), let image = PlatformImage(data: data) { editor.insert(image: image) }
                }
            }
            #if os(iOS)
            .navigationBarTitleDisplayMode(.inline)
            #endif
            .confirmationDialog("有几篇都叫这个名字", isPresented: .init { !choices.isEmpty } set: { if !$0 { choices = [] } }, titleVisibility: .visible) {
                ForEach(choices) { card in Button(card.path) { model.show(card.id) } }
            }
            .renaming($renaming)
            .focusedSceneValue(\.editor, editor)
    }

    @ToolbarContentBuilder private var tools: some ToolbarContent {
        ToolbarItemGroup(placement: .primaryAction) {
            Button("大纲和链接", systemImage: "sidebar.trailing") { showsSide.toggle() }
            Menu("更多", systemImage: "ellipsis") {
                #if os(iOS)
                Button("手写", systemImage: "pencil.and.scribble") { seat.ink = InkPadModel(editor) }
                #endif
                Button("插入图片", systemImage: "photo") { picking = true }
                Divider()
                ShareLink("分享原文", item: editor.draft.text)
                Button("导出 PDF", systemImage: "arrow.down.doc") { Task { await Exporter.pdf(editor) } }
                Button("以前的版本", systemImage: "clock.arrow.circlepath") { showsHistory = true }
                Button("改名", systemImage: "pencil") { renaming = editor.card }
                Divider()
                Button("删除", systemImage: "trash", role: .destructive) { Task { await model.trash(editor.card) } }
            }
        }
    }

    private func connect() {
        editor.follow = { goal in
            if goal.isExternal { if let url = URL(string: goal.target) { openURL(url) } } else { Task { await go(goal) } }
        }
        #if os(iOS)
        editor.write = { target in
            Task {
                let path = await model.attempt { try await model.library.locate(target, from: editor.doc) }
                if let path = path ?? nil { seat.ink = InkPadModel(editor, path: path) }
            }
        }
        #endif
    }

    private func go(_ goal: Goal) async {
        if goal.target.isEmpty { return editor.reveal(heading: goal.anchor) }
        guard let cards = await model.attempt({ try await model.library.follow(goal.target, from: editor.doc) }) else { return }
        switch cards.count {
        case 0: model.trouble = "找不到“\(goal.target)”"
        case 1: model.show(cards[0].id)
        default: choices = cards
        }
    }
}

extension FocusedValues {
    @Entry var editor: Editor?
}

/// 旁边那一栏：这一篇有哪些小节，谁提到了它。
private struct EditorSide: View {
    let editor: Editor
    @Binding var isShown: Bool
    #if os(iOS)
    @Environment(\.horizontalSizeClass) private var width
    #endif
    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin
    @State private var links: [Found] = []

    var body: some View {
        List {
            if !editor.headings.isEmpty {
                Section("大纲") {
                    ForEach(Array(editor.headings.enumerated()), id: \.offset) { _, heading in
                        Button { leave { editor.reveal(heading) } } label: {
                            Text(heading.text).themed(.ui, 14.5, weight: heading.level == 1 ? 600 : 400).lineLimit(2)
                                .padding(.leading, CGFloat(max(0, heading.level - 1)) * 14)
                                .frame(maxWidth: .infinity, alignment: .leading).contentShape(.rect)
                        }
                    }
                }
                .listRowBackground(skin.color(.page))
            }
            if !links.isEmpty {
                Section("谁链接到这里") {
                    ForEach(links) { link in Button { leave { model.show(link.card.id, at: link.range) } } label: { FoundRow(found: link) } }
                }
                .listRowBackground(skin.color(.page))
            }
            Section { LabeledContent("字数") { Text(editor.count, format: .number).monospacedDigit() } }.listRowBackground(skin.color(.page))
        }
        .buttonStyle(.plain)
        .listPaper(skin)
        #if os(iOS)
        // 手机上从底下升起来，半屏，还看得见正文。
        .contentMargins(.top, width == .compact ? 22 : nil, for: .scrollContent)
        .presentationDetents([.medium, .large])
        .presentationDragIndicator(.visible)
        #endif
        .task(id: editor.doc) { links = await model.attempt { try await model.library.backlinks(to: editor.doc) } ?? [] }
    }
}

private extension EditorSide {
    /// 手机上它盖着正文，点了就让开。
    func leave(_ then: () -> Void) {
        #if os(iOS)
        if width == .compact { isShown = false }
        #endif
        then()
    }
}

/// 以前存过的样子，挑一个放回来。
private struct HistoryScreen: View {
    let editor: Editor
    @Environment(\.skin) private var skin
    @Environment(\.dismiss) private var dismiss
    @State private var versions: [OldVersion]?

    var body: some View {
        NavigationStack {
            List(versions ?? []) { version in
                NavigationLink {
                    ScrollView { Compared(text: version.text, other: editor.draft.text).padding(22) }
                        .background(skin.color(.page))
                        .navigationTitle(version.date.short)
                        .toolbar {
                            ToolbarItem(placement: .confirmationAction) {
                                Button("放回这一版") {
                                    editor.replace(with: version.text)
                                    dismiss()
                                }
                            }
                        }
                } label: {
                    VStack(alignment: .leading, spacing: 3) {
                        Text(version.date.formatted(date: .abbreviated, time: .shortened)).monospacedDigit()
                        Text("\(version.text.count { !$0.isWhitespace }) 字").font(.footnote.monospacedDigit()).foregroundStyle(skin.color(.ink2))
                    }
                }
                .listRowBackground(skin.color(.page))
            }
            .listPaper(skin)
            .overlay { if versions?.isEmpty == true { ContentUnavailableView("还没有以前的版本", systemImage: "clock") } }
            .navigationTitle("以前的版本")
            #if os(iOS)
            .navigationBarTitleDisplayMode(.inline)
            #endif
            .toolbar { ToolbarItem(placement: .cancellationAction) { Button("关闭") { dismiss() } } }
        }
        .task { versions = await editor.model.attempt { try await editor.model.library.history(of: editor.doc) } ?? [] }
        #if os(macOS)
        .frame(width: 560, height: 520)
        #endif
    }
}
