import MarkioLibrary
import MarkioText
import PhotosUI
import SwiftUI

/// 打开一篇，读到了再显示。
struct EditorScreen: View {
    let doc: DocID
    /// 没有并排的列表时，要有路可退。
    var back: (() -> Void)?
    /// 窗口叫什么。和列表并排时，叫列表的名字。
    var name: String?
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
        #if os(macOS)
        .navigationTitle(name ?? "")
        #endif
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
    @AppStorage("zoom") private var zoom = 1.0
    @AppStorage("isFocusing") private var isFocusing = false
    #if os(iOS)
    @Environment(\.horizontalSizeClass) private var width
    #endif
    @State private var renaming: DocCard?
    @State private var picking = false
    @State private var picked: PhotosPickerItem?
    /// 同名的几篇，要去的是哪一节。
    @State private var choices: (cards: [DocCard], anchor: String?) = ([], nil)

    private var isNarrow: Bool {
        #if os(iOS)
        width == .compact
        #else
        false
        #endif
    }

    var body: some View {
        @Bindable var editor = editor
        GeometryReader { room in
            // 铺满整屏，字从顶栏和格式条的玻璃底下滑过去。
            Page(editor: editor, skin: skin, fonts: fonts, covered: room.safeAreaInsets, zoom: zoom, isFocusing: isFocusing, isLocked: editor.isLocked)
                .overlay(alignment: .topLeading) {
                    if !isNarrow, editor.isWriting { GeometryReader { ChoiceList(editor: editor, room: $0.size) } }
                }
                .ignoresSafeArea(.all, edges: .vertical)
        }
            .safeAreaInset(edge: .bottom, spacing: 0) {
                VStack(spacing: 0) {
                    #if os(iOS)
                    if isNarrow, editor.isWriting { ChoiceStrip(editor: editor) }
                    if editor.isWriting { FormatBar(editor: editor, addPicture: { picking = true }, addInk: { seat.ink = InkPadModel(editor) }) }
                    #endif
                }
            }
            .onAppear(perform: connect)
            .onChange(of: phase) { if phase != .active { Task { await editor.save() } } }
            .onChange(of: model.spot, initial: true) {
                guard let spot = model.spot else { return }
                editor.reveal(spot)
                model.spot = nil
            }
            .inspector(isPresented: $editor.showsSide) {
                EditorSide(editor: editor, isShown: $editor.showsSide).inspectorColumnWidth(min: 240, ideal: 280, max: 360)
            }
            .toolbar { tools }
            .sheet(isPresented: $editor.showsHistory) { HistoryScreen(editor: editor) }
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
            .confirmationDialog("有几篇都叫这个名字", isPresented: .init { !choices.cards.isEmpty } set: { if !$0 { choices.cards = [] } }, titleVisibility: .visible) {
                ForEach(choices.cards) { card in Button(card.path) { model.show(card.id, at: choices.anchor.map(AppModel.Spot.heading)) } }
            }
            .renaming($renaming)
            .focusedSceneValue(\.editor, editor)
    }

    @ToolbarContentBuilder private var tools: some ToolbarContent {
        if editor.trouble != nil || editor.isLocked { ToolbarItem(placement: .primaryAction) { StateMark(editor: editor) } }
        ToolbarItemGroup(placement: .primaryAction) {
            Button("大纲和链接", systemImage: "sidebar.trailing") { editor.showsSide.toggle() }
            Menu("更多", systemImage: "ellipsis") {
                if !editor.isLocked {
                    #if os(iOS)
                    Button("手写", systemImage: "pencil.and.scribble") { seat.ink = InkPadModel(editor) }
                    #endif
                    Button("插入图片", systemImage: "photo") { picking = true }
                    Divider()
                }
                Toggle("专注", systemImage: "scope", isOn: $isFocusing)
                Toggle("源码", systemImage: "chevron.left.forwardslash.chevron.right", isOn: .init { editor.isSource } set: { editor.isSource = $0 })
                Button("查找", systemImage: "magnifyingglass") { editor.surface?.find(.find) }
                Divider()
                Menu("导出", systemImage: "square.and.arrow.up") {
                    ShareLink("分享原文", item: editor.draft.text)
                    ForEach(Export.allCases) { kind in Button(kind.name, systemImage: kind.symbol) { Task { await Exporter.export(editor, as: kind) } } }
                    Button("拷贝带格式的文字", systemImage: "doc.on.clipboard") { Task { await Exporter.copy(editor, asCode: false) } }
                    Button("打印…", systemImage: "printer") { Task { await Exporter.print(editor) } }
                }
                Button("以前的版本", systemImage: "clock.arrow.circlepath") { editor.showsHistory = true }
                // 别处的一个文件，只管写，不管它叫什么、放在哪里。
                if editor.card.isLoose {
                    Divider()
                    Button("把所在的文件夹放进书架", systemImage: "books.vertical") { Task { await model.adopt(editor.card) } }
                } else if !editor.isLocked {
                    Button("改名", systemImage: "pencil") { renaming = editor.card }
                    Divider()
                    Button("删除", systemImage: "trash", role: .destructive) { Task { await model.trash(editor.card) } }
                }
            }
        }
    }

    private func connect() {
        editor.add = { extra in
            switch extra {
            case .picture: picking = true
            case .ink:
                #if os(iOS)
                seat.ink = InkPadModel(editor)
                #endif
            }
        }
        editor.follow = { goal in
            if goal.isExternal { if let url = URL(string: goal.target) { openURL(url) } } else { Task { await go(goal) } }
        }
        #if os(iOS)
        editor.write = { target in
            if editor.isLocked { return }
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
        case 1: model.show(cards[0].id, at: goal.anchor.map(AppModel.Spot.heading))
        default: choices = (cards, goal.anchor)
        }
    }
}

extension FocusedValues {
    @Entry var editor: Editor?
}

/// 没存进去，或者锁着。平常什么都没有。
private struct StateMark: View {
    let editor: Editor
    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin

    var body: some View {
        if let trouble = editor.trouble {
            Menu("没存进去", systemImage: "exclamationmark.circle.fill") {
                Section(trouble.message) {
                    if editor.isLocked { unlock } else { Button("再试一次", systemImage: "arrow.clockwise") { Task { await editor.save() } } }
                    copy
                }
            }
            .tint(skin.color(.bad))
        } else if editor.isLocked {
            Menu("只看不改", systemImage: "lock") {
                unlock
                copy
            }
        }
    }

    private var unlock: some View {
        Button("改成可以写", systemImage: "lock.open") { Task { await model.setReadOnly(false, editor.card.place) } }
    }

    @ViewBuilder private var copy: some View {
        if !model.writable.isEmpty {
            Menu("另存一份", systemImage: "square.and.arrow.down") {
                ForEach(model.writable) { place in Button(place.name, systemImage: place.symbol) { Task { await save(in: place.id) } } }
            }
        }
    }

    /// 没存进去的字搬到了那一份里，这一篇就不用再惦记。
    private func save(in place: Place.ID) async {
        let last = model.doc
        await model.create(in: place, folder: "", name: editor.card.stem, text: editor.draft.text)
        if model.doc != last { await editor.letGo() }
    }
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
                            if !editor.isLocked {
                                ToolbarItem(placement: .confirmationAction) {
                                    Button("放回这一版") {
                                        editor.replace(with: version.text)
                                        dismiss()
                                    }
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
