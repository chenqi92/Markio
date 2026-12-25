import MarkioLibrary
import SwiftUI

/// 平板、展开的折叠屏和电脑的主窗口：侧栏，一排标签，正文，最底下一条。
struct DeskView: View {
    @Environment(AppModel.self) private var model
    @Environment(Seat.self) private var seat
    @Environment(\.skin) private var skin
    @AppStorage("sideWidth") private var sideWidth = 260.0
    /// 一开始多宽。拖的时候只记下来，不跟着变，不然会和手较劲。
    @State private var ideal = UserDefaults.standard.object(forKey: "sideWidth") as? Double ?? 260
    @State private var columns = NavigationSplitViewVisibility.automatic

    var body: some View {
        NavigationSplitView(columnVisibility: $columns) {
            SideBar()
                .onGeometryChange(for: Double.self) { $0.size.width } action: { if $0 >= 200 { sideWidth = $0 } }
                .navigationSplitViewColumnWidth(min: 200, ideal: ideal, max: 420)
        } detail: {
            NavigationStack {
                VStack(spacing: 0) {
                    TabStrip()
                    DeskBody().frame(maxWidth: .infinity, maxHeight: .infinity).modifier(Beside(talk: model.talk, side: model.side))
                    StatusBar()
                }
                .background(skin.color(.bar).ignoresSafeArea())
                .toolbar {
                    // 侧栏开着时，它底下就有。
                    if !model.side.isOut {
                        ToolbarItem(placement: Self.lead) { Button("新建文档", systemImage: "square.and.pencil") { Task { await model.newDoc() } }.help("新建文档") }
                    }
                    ToolbarItem(placement: .primaryAction) { Button("助手", systemImage: Talk.symbol) { model.talk.toggle() }.help("助手 ⌘J") }
                }
                #if os(iOS)
                .navigationBarTitleDisplayMode(.inline)
                #endif
            }
        }
        .navigationSplitViewStyle(.balanced)
        #if os(macOS)
        // 顶栏不另铺底色，接着纸的颜色。
        .toolbarBackgroundVisibility(.hidden, for: .windowToolbar)
        #endif
        .confirmationDialog(asking, isPresented: .init { !model.closing.isEmpty } set: { if !$0 { model.closing = [] } }, titleVisibility: .visible) {
            Button("存") { finish { await $0.saveNow() } }
            Button("不存", role: .destructive) { finish { await $0.discard() } }
        }
        #if os(macOS)
        .onModifierKeysChanged(mask: .control) { if $1.isEmpty { model.tabs.settle(on: model.doc) } }
        #else
        // 平板上听不到松开 control，隔一会儿看一眼。
        .task(id: model.tabs.cycling == nil) {
            while model.tabs.cycling != nil, (try? await Task.sleep(for: .milliseconds(100))) != nil {
                if !Keys.down.contains(.control) { model.tabs.settle(on: model.doc) }
            }
        }
        #endif
        #if os(iOS)
        // 平板横过来放得下侧栏，竖着就收着，点一下才盖上来。
        .onGeometryChange(for: Bool.self) { $0.size.width >= 1000 } action: { (model.side.isNarrow, model.side.isTucked) = (!$0, !$0) }
        #endif
        .onChange(of: model.side.isOut) { columns = model.side.isOut ? .all : .detailOnly }
        // 点了顶上那个按钮、点到侧栏外面。
        .onChange(of: columns) { if model.side.isOut != (columns != .detailOnly) { model.side.put(columns != .detailOnly) } }
        .task(id: model.isLoaded) { if model.isLoaded { await begin() } }
        .onChange(of: model.store.turn) {
            Task {
                await model.follow()
                seat.follow(model.known)
            }
        }
        .onChange(of: Noted(tabs: model.tabs.list, view: model.side.view, isShown: model.side.isShown, open: model.side.tree.open, place: model.side.tree.place)) { model.touched() }
        .onAppear { model.isDesk = true }
    }

    // MARK: 关掉没存的

    private var asking: String {
        let names = model.tabs.list.filter { model.closing.contains($0.id) }.filter { tab in model.store.editors([tab.id]).contains(where: \.isWaiting) }.map(\.name)
        return names.count == 1 ? "“\(names[0])”还没存" : "有 \(names.count) 篇还没存"
    }

    private func finish(_ work: @escaping (Editor) async -> Void) {
        let ids = model.closing
        Task {
            for editor in model.store.editors(ids) where editor.isWaiting { await work(editor) }
            // 没存进去的不能关，字还在这里。
            guard model.store.editors(ids).allSatisfy({ $0.trouble == nil }) else { return }
            await model.closeTabs(ids, isSure: true)
        }
    }

    private static var lead: ToolbarItemPlacement {
        #if os(macOS)
        .navigation
        #else
        .topBarLeading
        #endif
    }

    /// 重开时要照原样的那几样，变了就记下来。
    private struct Noted: Equatable { var tabs: [Tabs.Tab], view: Session.Side.View, isShown: Bool, open: Set<Where>, place: Place.ID? }

    private func begin() async {
        // 折叠屏展开之前正看着的那一篇，也要有个标签。
        if let doc = model.doc, model.tabs[doc] == nil { model.show(doc) }
        await model.restore()
        await model.store.takeWaiting(model)
    }
}

/// 标签底下的那一块。看哪一篇由它自己去问，换标签的时候外面那一整层不用跟着重算。
private struct DeskBody: View {
    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin

    var body: some View {
        ZStack {
            skin.color(.page)
            if let doc = model.doc { DocView(doc: doc) } else { home }
        }
    }

    /// 没在看哪一篇的时候：书架（含最近几篇），和从书架走进去的那几页。桌面和平板上书架淡出、文集列表从左 12 点处移入（0.28 秒）。
    @ViewBuilder private var home: some View {
        ZStack {
            switch model.section ?? .shelf {
            case .shelf, .all, .todos, .search:
                ShelfScreen()
                    .transition(.opacity)
            case .bin:
                BinScreen()
                    .transition(.opacity)
            case let section:
                DocList(section: section)
                    .id(section)
                    .transition(Motion.bookListTransition)
            }
        }
        .motion(Motion.open, value: model.section)
    }
}

/// 一个标签里是什么：能写的文字，或者一张图。
struct DocView: View {
    let doc: DocID
    @Environment(AppModel.self) private var model

    /// 标签上的位置跟得最紧，手机上没有标签。
    private var own: Where? { model.tabs[doc].map { Where(place: $0.place, path: $0.path) } ?? model.known(doc).map { Where(place: $0.place, path: $0.path) } }

    var body: some View {
        if let own, FileNode.Kind.of(own.name) == .picture {
            PictureView(own: own).id(doc)
        } else {
            #if os(macOS)
            EditorScreen(doc: doc)
            #else
            EditorScreen(doc: doc).id(doc)
            #endif
        }
    }
}

/// 在标签里看一张图，放得下就照原样，放不下就缩到放得下。
private struct PictureView: View {
    let own: Where
    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin
    @State private var image: PlatformImage?
    @State private var isMissing = false
    @State private var isWhole = true

    var body: some View {
        GeometryReader { room in
            if let image {
                ScrollView(isWhole ? [] : [.horizontal, .vertical]) {
                    let share = isWhole ? min(1, (room.size.width - 48) / image.size.width, (room.size.height - 48) / image.size.height) : 1
                    Picture(image: image).frame(width: image.size.width * share, height: image.size.height * share)
                        .frame(minWidth: room.size.width, minHeight: room.size.height)
                }
                .onTapGesture(count: 2) { Motion.run(Motion.quick) { isWhole.toggle() } }
                .accessibilityLabel(own.name)
            } else if isMissing { ContentUnavailableView("这张图打不开", systemImage: "photo") }
        }
        .task(id: own) {
            image = nil
            let data = await model.attempt {
                try await model.library.fetch(own.path, in: own.place)
                return try await model.library.read(own.path, in: own.place)
            }
            image = data.flatMap(PlatformImage.init(data:))
            isMissing = image == nil
        }
        #if os(macOS)
        .navigationTitle(own.name)
        #endif
    }

    private struct Picture: View {
        let image: PlatformImage
        var body: some View {
            #if os(macOS)
            Image(nsImage: image).resizable().interpolation(.high)
            #else
            Image(uiImage: image).resizable().interpolation(.high)
            #endif
        }
    }
}
