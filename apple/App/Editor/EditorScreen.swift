import MarkioLibrary
import MarkioText
import PhotosUI
import SwiftUI

/// 打开一篇，读到了再显示。
struct EditorScreen: View {
    let doc: DocID
    /// 窗口叫什么。标签上已经写着的就不用再说。
    var name: String?
    @Environment(AppModel.self) private var model
    @Environment(Seat.self) private var seat
    @Environment(\.skin) private var skin
    @State private var editor: Editor?
    /// 正在读的那一篇。
    @State private var coming: [Task<Void, Never>] = []
    /// 正写着换走的，键盘要交给下一篇。
    @State private var carriesKeys = false

    /// 该露出来的是哪一篇，照 `doc` 现算。连着换的时候，底下那几个“变了”的动作有时根本不来，靠它就会一直露着上一篇。
    private var shown: Editor? {
        if let editor, editor.doc == doc { return editor }
        // 正在读的那一会儿，上一篇先留着，省得闪一下。
        return seat.editor(doc) ?? (seat.isComing(doc) ? editor : nil)
    }

    var body: some View {
        ZStack {
            skin.color(.page).ignoresSafeArea()
            if let shown { EditorBody(editor: shown) }
        }
        #if os(macOS)
        .navigationTitle(name ?? "")
        #endif
        .onAppear(perform: turn)
        .onChange(of: doc, turn)
        .onDisappear {
            coming.forEach { $0.cancel() }
            swap(nil)
        }
    }

    /// 换到 `doc`。开着的当场换上，屏幕上那篇和标签不能对不上，不然字会写进别的一篇。
    /// 要去读的，读得慢就先把上一篇收起来。
    private func turn() {
        // 来得晚了，窗口已经不看这一篇：再去读，会把刚关掉、刚删掉的又翻出来。
        guard model.doc == doc else { return }
        coming.forEach { $0.cancel() }
        if let editor, editor.doc == doc {
            // 换走又马上换回来，那一篇还没读到，键盘还给它。
            if carriesKeys { editor.grab() }
            return carriesKeys = false
        }
        // 整层换掉重来的，写着的那一篇在旧的一层里，问座位才知道。
        if seat.all.contains(where: { $0.doc != doc && $0.holdsKeys }) { carriesKeys = true }
        if let ready = seat.ready(doc) { return swap(ready) }
        if let editor, editor.holdsKeys { editor.dropKeys() }
        let late = Task {
            try? await Task.sleep(for: .milliseconds(150))
            if !Task.isCancelled { swap(nil) }
        }
        let reading = Task {
            let taken = await seat.take(doc, model, skin)
            late.cancel()
            // 等的时候这一层已经不在了，或者又换了一篇。
            if Task.isCancelled { taken.map(seat.leave) } else {
                swap(taken)
                // 没打开成，键盘就不惦记了。
                carriesKeys = false
            }
        }
        coming = [late, reading]
    }

    /// 换一篇。窗口的骨架和顶栏留着，只换里面的，顶栏重摆一次要小半秒。
    private func swap(_ next: Editor?) {
        // 正写着换过去的，接着就能写。
        if let editor, editor.holdsKeys { carriesKeys = true }
        if let next, carriesKeys { (next.wantsKeys, carriesKeys) = (true, false) }
        if let editor { seat.leave(editor) }
        editor = next
        // 已经先露出来了的，上屏那一下早过了，键盘直接给它。
        if let next, next.wantsKeys {
            next.grab()
            if next.holdsKeys { next.wantsKeys = false }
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
    @AppStorage("isWrapped") private var isWrapped = true
    @AppStorage("showsBlanks") private var showsBlanks = false
    @AppStorage("showsTopFormatBar") private var showsTopFormatBar = false
    #if os(iOS)
    @Environment(\.horizontalSizeClass) private var width
    #endif
    @State private var renaming: DocCard?
    @State private var picking = false
    @State private var picked: PhotosPickerItem?
    /// 正文区有多宽，顶上放得下几个格式图标就放几个。
    @State private var room: CGFloat = 0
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
        HStack(spacing: 0) {
            words
            if !isNarrow, model.showsOutline {
                skin.color(.line).frame(width: 1)
                Outline(editor: editor).frame(width: 250)
            }
        }
        .overlay {
            if let viewing = editor.viewingPicture {
                LightboxView(editor: editor, initialTarget: viewing) {
                    editor.viewingPicture = nil
                }
                .transition(.opacity)
            }
        }
        .onGeometryChange(for: CGFloat.self) { $0.size.width } action: { room = $0 }
        // 手机上从底下升起来，换篇时自动收起。
        .sheet(isPresented: .init { isNarrow && model.showsPhoneOutline } set: { model.showsPhoneOutline = $0 }) { EditorSide(editor: editor, isShown: Bindable(model).showsPhoneOutline) }
        .onChange(of: ObjectIdentifier(editor), initial: true) { connect() }
        .onChange(of: phase) { if phase != .active { Task { await editor.save() } } }
        .onChange(of: Errand(doc: editor.doc, goal: model.goal), initial: true) {
            guard let goal = model.goal, goal.doc == editor.doc else { return }
            editor.reveal(goal.spot)
            model.goal = nil
        }
        .onChange(of: Errand(doc: editor.doc, history: model.historyOf), initial: true) {
            guard model.historyOf == editor.doc else { return }
            (model.historyOf, editor.showsHistory) = (nil, true)
        }
        .toolbar { tools }
        #if os(iOS)
        // 卡片开着的时候，从边上一划就退出去会丢掉它。换成自己的钮，头一下只收卡片。
        .navigationBarBackButtonHidden(holdsBack)
        .toolbar { if holdsBack { ToolbarItem(placement: .topBarLeading) { Button("返回", systemImage: "chevron.backward", action: model.stepBack).tint(skin.color(.ink)) } } }
        #endif
        .sheet(isPresented: $editor.showsHistory) { HistoryScreen(editor: editor) }
        .sheet(isPresented: .init { editor.editingLink != nil } set: { if !$0 { editor.editingLink = nil } }) {
            if let link = editor.editingLink { LinkEditSheet(editor: editor, link: link) }
        }
        .sheet(isPresented: $editor.showsTableGrid) {
            TableGridPicker { r, c in
                editor.showsTableGrid = false
                editor.insertNewTable(rows: r, columns: c)
            }
        }
        .sheet(isPresented: $editor.showsQueryBuilder) {
            QueryBuilderSheet { block in
                editor.press(.insert(block: block))
            }
        }
        .confirmationDialog("导出", isPresented: $editor.isExporting, titleVisibility: .visible) {
            ForEach(Export.allCases) { kind in Button(kind.name) { Task { await Exporter.export(editor, as: kind) } } }
        }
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

    #if os(iOS)
    private var holdsBack: Bool { isNarrow && !model.isAlone && editor.job != nil }
    #endif

    /// 翻到哪里、看不看以前的版本。换了一篇也要再看一眼。
    private struct Errand: Equatable {
        var doc: DocID
        var goal: AppModel.Goal?
        var history: DocID?
    }

    private var canPickAll: Bool {
        #if os(macOS)
        editor.mode != .page
        #else
        false
        #endif
    }

    private var words: some View {
        GeometryReader { room in
            // 铺满整屏，字从顶栏和格式条的玻璃底下滑过去。
            SideBySide(mode: editor.mode) {
                Code(editor: editor, skin: skin, fonts: fonts, covered: room.safeAreaInsets, zoom: zoom, isWrapped: isWrapped, showsBlanks: showsBlanks, isLocked: editor.isLocked)
            } page: {
                Page(editor: editor, skin: skin, fonts: fonts, covered: room.safeAreaInsets, zoom: zoom, isFocusing: isFocusing, isLocked: editor.isLocked)
            }
                .overlay(alignment: .topLeading) {
                    if !isNarrow { PageBlockChromeOverlay(editor: editor, room: room.size) }
                }
                #if os(macOS)
                .overlay(alignment: .topLeading) {
                    SelectionBubbleOverlay(editor: editor, room: room.size)
                }
                .overlay(alignment: .topLeading) {
                    if let preview = editor.hoveredWikiPreview {
                        WikiPreviewCard(title: preview.title, content: preview.body) {
                            let goal = preview.goal
                            editor.hoveredWikiPreview = nil
                            editor.follow(goal)
                        }
                        .offset(
                            x: min(max(12, preview.spot.x), max(12, room.size.width - 296)),
                            y: min(max(12, preview.spot.y + 18), max(12, room.size.height - 210))
                        )
                    }
                }
                #endif
                .overlay(alignment: .topLeading) {
                    if !isNarrow { GeometryReader { JobLayer(editor: editor, covered: room.safeAreaInsets, room: $0.size).id(editor.doc) } }
                }
                .overlay(alignment: .topLeading) {
                    if !isNarrow, editor.isWriting { GeometryReader { ChoiceList(editor: editor, room: $0.size).id(editor.doc) } }
                }
                .ignoresSafeArea(.all, edges: .vertical)
        }
            .safeAreaInset(edge: .top, spacing: 0) {
                VStack(spacing: 0) {
                    if editor.finding.isShown { FindBar(finding: editor.finding, isLocked: editor.isLocked, canPickAll: canPickAll).id(editor.doc).transition(Motion.edgeTransition(.top)) }
                    if !isFocusing, !editor.isScrolledDown, editor.isDoc, !editor.card.isLoose {
                        NoteContextBar(editor: editor, showsInsertMenu: !isNarrow && !showsTopFormatBar) { picking = true }
                    }
                    if !isFocusing, editor.isDoc, editor.mode != .code { FrontMatterPropsBar(editor: editor) }
                }
            }
            .safeAreaInset(edge: .bottom, spacing: 0) {
                VStack(spacing: 0) {
                    if editor.isDoc, editor.mode != .code { DocRichBlocksDeck(editor: editor) }
                    if isNarrow, let run = editor.job { JobCard(run: run, most: 240).id(ObjectIdentifier(run)).padding(.horizontal, 10).padding(.vertical, 8).transition(Motion.edgeTransition(.bottom)) }
                    if let offer = editor.offer { TitleOffer(editor: editor, offer: offer).transition(Motion.edgeTransition(.bottom)) }
                    #if os(iOS)
                    if isNarrow, editor.isWriting { ChoiceStrip(editor: editor) }
                    if editor.isWriting || editor.isTyping { FormatBar(editor: editor, addPicture: { picking = true }, addInk: { seat.ink = InkPadModel(editor) }) }
                    #endif
                }
            }
    }

    /// 只有源码的文件，三种看法也摆着，只是点不了。
    private var keepsModes: Bool {
        #if os(macOS)
        true
        #else
        false
        #endif
    }

    @ToolbarContentBuilder private var tools: some ToolbarContent {
        #if os(macOS)
        // 默认收起 19 图标顶部格式栏，让位给选区悬浮气泡、右键菜单、悬停块把手与 / 命令；习惯传统工具栏的用户可在设置里开启。
        if showsTopFormatBar {
            FormatTools(editor: editor, room: room) { picking = true }
        }
        #endif
        if editor.trouble != nil || editor.isLocked { ToolbarItem(placement: .primaryAction) { StateMark(editor: editor) } }
        if !isNarrow, keepsModes || editor.modes.count > 1 {
            ToolbarItem(placement: .primaryAction) {
                Picker("看法", selection: .init { editor.mode } set: { editor.turn(to: $0) }) {
                    ForEach(keepsModes ? ViewMode.allCases : editor.modes, id: \.self) { Label($0.name, systemImage: $0.symbol).labelStyle(.iconOnly).help($0.name).tag($0) }
                }
                .pickerStyle(.segmented)
                .disabled(editor.modes.count < 2)
                #if os(iOS)
                .frame(width: 156)
                #endif
            }
        }
        ToolbarItemGroup(placement: .primaryAction) {
            if !model.isDesk { Button("助手", systemImage: Talk.symbol) { model.talk.toggle() } }
            Button("大纲和链接", systemImage: "sidebar.trailing") { model.toggleOutline(isNarrow: isNarrow) }
            Menu("更多", systemImage: "ellipsis") {
                if isNarrow {
                    Picker("看法", selection: .init { editor.mode } set: { editor.turn(to: $0) }) {
                        ForEach(editor.modes.filter { $0 != .both }, id: \.self) { Label($0.name, systemImage: $0.symbol).tag($0) }
                    }.pickerStyle(.inline).labelsHidden()
                    Divider()
                }
                Button("查找", systemImage: "magnifyingglass") { editor.finding.take(.find) }
                Menu("视图与排版", systemImage: "slider.horizontal.3") {
                    Toggle("专注", systemImage: "scope", isOn: $isFocusing)
                    Toggle("源码自动换行", systemImage: "text.append", isOn: $isWrapped)
                    #if os(macOS)
                    Toggle("顶部格式工具栏", systemImage: "menubar.rectangle", isOn: $showsTopFormatBar)
                    #endif
                    if !editor.isLocked {
                        Divider()
                        #if os(iOS)
                        Button("手写", systemImage: "pencil.and.scribble") { seat.ink = InkPadModel(editor) }
                        #endif
                        Button("插入图片…", systemImage: "photo") { picking = true }
                        if editor.isDoc {
                            Button("插入查询…", systemImage: "sparkle.magnifyingglass") { editor.showsQueryBuilder = true }
                            Button("添加文档属性…", systemImage: "list.bullet.rectangle") { editor.wantsAddProperty = true }
                            Button("中英文之间加空格", systemImage: "textformat.abc.dottedunderline") { editor.applyCjkSpacing() }
                        }
                    }
                }
                if editor.card.isDoc {
                    Button("这一篇附近的关系图…", systemImage: "point.3.connected.trianglepath.dotted") {
                        model.graphScope = .neighborhood(editor.doc)
                    }
                }
                Divider()
                Menu("拷成", systemImage: "doc.on.doc") {
                    ForEach(CopyFormat.allCases, id: \.self) { fmt in
                        Button(fmt.menuTitle) { Task { await ShareAndSystemExport.copy(editor, as: fmt) } }
                    }
                }
                if editor.card.isDoc {
                    if !editor.card.isLoose, model.serverSite(for: editor.card.place) != nil {
                        Button("公开到网站…", systemImage: "globe") { model.serverNotePublishDoc = editor.doc }
                    }
                    Button("发布预览…", systemImage: "paperplane") { model.publishingDoc = editor.doc }
                }
                Menu("导出", systemImage: "square.and.arrow.up") {
                    ShareLink("分享原文", item: Handed(editor: editor), preview: SharePreview(editor.card.name))
                    ForEach(Export.allCases) { kind in Button(kind.name, systemImage: kind.symbol) { Task { await Exporter.export(editor, as: kind) } } }
                    if editor.card.isDoc, !editor.card.isLoose {
                        Button("带走一份…", systemImage: "shippingbox") { Task { await model.handOff([Where(place: editor.card.place, path: editor.card.path)]) } }
                    }
                    Divider()
                    Button("发邮件", systemImage: "envelope") { ShareAndSystemExport.sendMail(editor: editor, openURL: openURL) }
                    Button("加进提醒事项", systemImage: "checklist") { Task { await ShareAndSystemExport.addToSystemReminders(editor: editor) } }
                    Button("打印…", systemImage: "printer") { Task { await Exporter.print(editor) } }
                }
                #if os(iOS)
                Button("另存为…", systemImage: "square.and.arrow.down") { model.saveAs(editor) }
                #endif
                Divider()
                Button("以前的版本", systemImage: "clock.arrow.circlepath") { editor.showsHistory = true }
                if editor.card.isLoose {
                    Button("把所在的文件夹放进书架", systemImage: "books.vertical") { Task { await model.adopt(editor.card) } }
                } else if !editor.isLocked {
                    if let at = editor.section { Button("改标题，链接跟着改…", systemImage: "textformat") { model.retitle(editor, at: at) } }
                    Button("改名", systemImage: "pencil") { renaming = editor.card }
                    Divider()
                    Button("删除", systemImage: "trash", role: .destructive) { Task { await model.trash(editor.card) } }
                }
            }
        }
    }

    private func connect() {
        editor.add = { [weak editor] extra in
            switch extra {
            case .picture: picking = true
            case .ink:
                #if os(iOS)
                if let editor { seat.ink = InkPadModel(editor) }
                #endif
            case .underline:
                editor?.toggleUnderlineTag()
            case .queryBuilder:
                editor?.showsQueryBuilder = true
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
        if goal.target.isEmpty {
            model.leaving()
            return editor.reveal(heading: goal.anchor)
        }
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

/// 正文首部的单篇轻量页眉（Obsidian 式面包屑路径 + 本篇专属轻操作，向下滚动正文或开启专注模式时自动退让）。
private struct NoteContextBar: View {
    let editor: Editor
    let showsInsertMenu: Bool
    let addPicture: () -> Void
    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin

    private var hasFrontMatter: Bool {
        let raw = editor.draft.text
        return raw.hasPrefix("---\n") || raw.hasPrefix("---\r\n")
    }

    var body: some View {
        let card = editor.card
        let bookId = Book.id(of: card)
        let book = model.book(bookId)
        let folderText = card.folder.isEmpty ? (model.place(card.place)?.name ?? "") : card.folder.replacingOccurrences(of: "/", with: " / ")
        let hasServer = model.serverSite(for: card.place) != nil

        HStack(spacing: 8) {
            if !folderText.isEmpty {
                Button {
                    if let book {
                        model.go(to: .book(book.id))
                    } else {
                        model.showInTree(Where(place: card.place, path: card.path))
                    }
                } label: {
                    HStack(spacing: 4) {
                        Image(systemName: book != nil ? "books.vertical" : "folder")
                            .font(.system(size: 10.5))
                        Text(folderText)
                            .themed(.ui, 12, weight: 500, .ink2)
                            .lineLimit(1)
                    }
                    .padding(.horizontal, 7)
                    .padding(.vertical, 3)
                    .pointerHover(cornerRadius: 5, wash: skin.color(.wash).opacity(0.6))
                    .contentShape(.rect)
                }
                .buttonStyle(.plain)
                .help("回到所在文集")
            }

            if card.isPinned {
                Image(systemName: "pin.fill")
                    .font(.system(size: 9.5))
                    .foregroundStyle(skin.color(.accent))
            }
            DocColorDot(color: card.color)

            Spacer(minLength: 8)

            if !editor.isLocked, editor.mode != .code, !hasFrontMatter {
                Button {
                    editor.wantsAddProperty = true
                } label: {
                    HStack(spacing: 3) {
                        Image(systemName: "plus").font(.system(size: 9.5, weight: .semibold))
                        Text("属性").themed(.ui, 11.5, .ink3)
                    }
                    .padding(.horizontal, 7)
                    .frame(height: 22)
                    .pointerHover(cornerRadius: 999, wash: skin.color(.wash))
                    .contentShape(.capsule)
                }
                .buttonStyle(.plain)
                .help("添加 YAML 属性")
            }

            if showsInsertMenu, !editor.isLocked, editor.mode != .code {
                Menu {
                    Section("块与媒体") {
                        Button("表格…", systemImage: "tablecells") { editor.showsTableGrid = true }
                        Button("图片…", systemImage: "photo", action: addPicture)
                        ForEach(FormatItem.inserts.filter { $0.name != "表格" }) { item in
                            Button(item.name, systemImage: item.symbol) { editor.tap(item) }
                        }
                    }
                    Section("段落与列表") {
                        ForEach(FormatItem.heading.dropFirst().prefix(3)) { item in
                            Button(item.name, systemImage: item.symbol) { editor.tap(item) }
                        }
                        ForEach(FormatItem.blocks) { item in
                            Button(item.name, systemImage: item.symbol) { editor.tap(item) }
                        }
                    }
                } label: {
                    HStack(spacing: 3) {
                        Image(systemName: "plus").font(.system(size: 10, weight: .semibold))
                        Text("插入").themed(.ui, 11.5, weight: 520, .ink2)
                    }
                    .padding(.horizontal, 8)
                    .frame(height: 22)
                    .background(skin.color(.sunk), in: .capsule)
                    .contentShape(.capsule)
                }
                .menuStyle(.borderlessButton)
                .menuIndicator(.hidden)
                .fixedSize()
                .help("在光标处插入块（也可输入 / 或点右键）")
            }

            Button {
                if hasServer {
                    model.serverNotePublishDoc = editor.doc
                } else {
                    model.publishingDoc = editor.doc
                }
            } label: {
                HStack(spacing: 3.5) {
                    Image(systemName: hasServer ? "globe" : "paperplane")
                        .font(.system(size: 10, weight: .semibold))
                    Text(hasServer ? "公开" : "发布")
                        .themed(.ui, 11.5, weight: 540, .ink2)
                }
                .padding(.horizontal, 8)
                .frame(height: 22)
                .background(skin.color(.sunk), in: .capsule)
                .contentShape(.capsule)
            }
            .buttonStyle(.plain)
            .help(hasServer ? "公开这一篇到网站" : "公众号 / 知乎 / 小红书发布预览")
        }
        .padding(.horizontal, 16)
        .frame(height: 30)
        .background(skin.color(.page).opacity(0.94))
        .accessibilityElement(children: .contain)
    }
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
                    if editor.isLocked { unlock } else if trouble.code == .unencodable {
                        Button("改存成 UTF-8", systemImage: "textformat") { Task { await editor.recode(Coding(.utf8, editor.coding.newline)) } }
                    } else { Button("再试一次", systemImage: "arrow.clockwise") { Task { await editor.saveNow() } } }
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
                    ForEach(Array(editor.headings.enumerated()), id: \.offset) { at, heading in
                        Button { leave { model.leaving(); editor.reveal(heading) } } label: {
                            Text(heading.text).themed(.ui, 14.5, weight: heading.level == 1 ? 600 : 400).lineLimit(2)
                                .padding(.leading, CGFloat(max(0, heading.level - 1)) * 14)
                                .frame(maxWidth: .infinity, alignment: .leading).contentShape(.rect)
                        }
                        .contextMenu { if !editor.isLocked, !editor.card.isLoose { Button("改标题，链接跟着改…", systemImage: "textformat") { leave { model.retitle(editor, at: at) } } } }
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
            Section {
                UnlinkedMentionsSection(editor: editor)
            }
            .listRowBackground(skin.color(.page))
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
