import MarkioLibrary
import SwiftUI

/// 窄的地方是下面一排标签，宽的地方是侧栏。折叠屏开合只是换个宽窄，正看着的那一篇不变。
struct RootView: View {
    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin
    @State private var seat = Seat()
    #if os(iOS)
    @Environment(\.horizontalSizeClass) private var width
    #endif

    var body: some View {
        @Bindable var model = model
        @Bindable var seat = seat
        Group {
            #if os(iOS)
            if width == .compact { PhoneTabs() } else { Desk() }
            #else
            Desk().frame(minWidth: 720, minHeight: 480)
            #endif
        }
        .environment(seat)
        #if os(iOS)
        // 挂在最外面，写到一半开合也还在。
        .fullScreenCover(item: $seat.ink) { InkPad(pad: $0).environment(\.skin, skin) }
        #endif
        .alert("没做成", isPresented: .init { model.trouble != nil } set: { if !$0 { model.trouble = nil } }) {
            Button("好", role: .cancel) {}
        } message: {
            Text(model.trouble ?? "")
        }
    }
}

#if os(iOS)
private struct PhoneTabs: View {
    @Environment(AppModel.self) private var model

    private enum Page: Hashable { case shelf, all, todos, search }

    var body: some View {
        TabView(selection: .init(get: { page }, set: { model.section = section($0) })) {
            Tab("书架", systemImage: "books.vertical", value: Page.shelf) { stack(.shelf) { ShelfScreen() } }
            Tab("文档", systemImage: "doc.text", value: Page.all) { stack(.all) { DocList(section: .all) } }
            Tab("待办", systemImage: "checklist", value: Page.todos) { stack(.todos) { TodoScreen() } }
            Tab(value: Page.search, role: .search) { stack(.search) { SearchScreen() } }
        }
    }

    /// 文集、来源、标签都是从书架走进去的。
    private var page: Page {
        switch model.section {
        case .all: .all
        case .todos: .todos
        case .search: .search
        default: .shelf
        }
    }

    private func section(_ page: Page) -> AppModel.Section {
        switch page {
        case .shelf: .shelf
        case .all: .all
        case .todos: .todos
        case .search: .search
        }
    }

    private func stack(_ own: Page, @ViewBuilder _ root: () -> some View) -> some View {
        NavigationStack(path: .init(get: { own == page ? path : [] }, set: { if own == page { go(to: $0) } })) {
            root().navigationDestination(for: Step.self) { step in
                switch step {
                case .section(.bin): BinScreen()
                case let .section(section): DocList(section: section)
                // 写的时候不留底栏，整屏都给字。
                case let .doc(id): EditorScreen(doc: id).toolbarVisibility(.hidden, for: .tabBar)
                }
            }
        }
    }

    private enum Step: Hashable { case section(AppModel.Section), doc(DocID) }

    private var path: [Step] {
        var steps: [Step] = []
        if let section = model.section {
            switch section {
            case .book, .place, .tag, .bin: steps.append(.section(section))
            default: break
            }
        }
        if let doc = model.doc { steps.append(.doc(doc)) }
        return steps
    }

    private func go(to path: [Step]) {
        if !path.contains(where: { if case .doc = $0 { true } else { false } }) { model.doc = nil }
        if path.isEmpty, page == .shelf { model.section = .shelf }
    }
}
#endif

/// 平板、展开的折叠屏和电脑。
private struct Desk: View {
    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin
    @State private var columns = NavigationSplitViewVisibility.automatic

    var body: some View {
        NavigationSplitView(columnVisibility: $columns) {
            Sidebar().navigationSplitViewColumnWidth(min: 210, ideal: 232, max: 300)
        } detail: {
            NavigationStack {
                GeometryReader { room in
                    // 放得下就列表和正文并排，放不下一次看一样。
                    let isWide = room.size.width >= 860 && model.section != .shelf
                    HStack(spacing: 0) {
                        if isWide || model.doc == nil {
                            middle.frame(width: isWide ? 300 : nil)
                        }
                        if isWide { skin.color(.line).frame(width: skin.lineWidth).ignoresSafeArea() }
                        if let doc = model.doc {
                            EditorScreen(doc: doc, back: isWide ? nil : { model.doc = nil }).id(doc)
                        } else if isWide {
                            skin.color(.page).ignoresSafeArea().task(id: model.section) { model.showFirst() }
                        }
                    }
                }
            }
        }
        .navigationSplitViewStyle(.balanced)
        #if os(macOS)
        // 顶栏不另铺底色，接着纸的颜色。
        .toolbarBackgroundVisibility(.hidden, for: .windowToolbar)
        #endif
    }

    @ViewBuilder private var middle: some View {
        switch model.section ?? .shelf {
        case .shelf: ShelfScreen()
        case .todos: TodoScreen()
        case .search: SearchScreen()
        case .bin: BinScreen()
        case let section: DocList(section: section).id(section)
        }
    }
}
