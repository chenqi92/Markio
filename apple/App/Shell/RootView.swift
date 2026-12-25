import MarkioLibrary
import SwiftUI

/// 窄的地方是下面一排标签，宽的地方是侧栏。折叠屏开合只是换个宽窄，正看着的那一篇不变。
struct RootView: View {
    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin
    @State private var seat = Seat()
    #if os(iOS)
    @Environment(\.horizontalSizeClass) private var width
    @Environment(\.scenePhase) private var phase
    private var isFront: Bool { phase == .active }
    #else
    @Environment(\.appearsActive) private var isFront
    #endif

    var body: some View {
        @Bindable var seat = seat
        Group {
            #if os(iOS)
            if width == .compact {
                PhoneTabs().modifier(Over(talk: model.talk)).onAppear { model.isDesk = false }.task(id: model.isLoaded) { if model.isLoaded { await model.restore() } }
            } else { DeskView() }
            #else
            DeskView().frame(minWidth: 720, minHeight: 480)
            #endif
        }
        .modifier(QuickLayer())
        .environment(seat)
        .onChange(of: skin.id, initial: true) { model.join(seat, skin) }
        .onChange(of: isFront, initial: true) { if isFront || model.rank == 0 { model.store.raise(model) } }
        // 读到了才算打开过，这时候“最近打开”里才有它。
        .onChange(of: seat.editor(model.doc)?.doc) { Task { await model.store.loadMarks() } }
        #if os(iOS)
        // 挂在最外面，写到一半开合也还在。
        .fullScreenCover(item: $seat.ink) { InkPad(pad: $0).environment(\.skin, skin) }
        #endif
    }
}

#if os(iOS)
private struct PhoneTabs: View {
    @Environment(AppModel.self) private var model
    @Namespace private var bookZoom

    private enum Page: Hashable { case shelf, all, todos, search }

    var body: some View {
        TabView(selection: .init(get: { page }, set: { model.section = section($0) })) {
            Tab("书架", systemImage: "books.vertical", value: Page.shelf) { stack(.shelf) { ShelfScreen().environment(\.bookZoomNamespace, bookZoom) } }
            Tab("文件", systemImage: "folder", value: Page.all) { stack(.all) { FilesScreen(folder: nil) } }
            Tab("待办", systemImage: "checklist", value: Page.todos) { stack(.todos) { TodoScreen() } }
            Tab(value: Page.search, role: .search) { stack(.search) { SearchScreen() } }
        }
    }

    /// 文集、来源、标签是从哪一页走进去的，就还算在那一页里。
    private var page: Page {
        switch model.root {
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
                case let .folder(own): FilesScreen(folder: own)
                case let .section(.book(bookId)) where own == .shelf && !Motion.isReduced:
                    DocList(section: .book(bookId))
                        .navigationTransition(.zoom(sourceID: bookId, in: bookZoom))
                case let .section(section): DocList(section: section)
                // 写的时候不留底栏，整屏都给字。
                case let .doc(id): DocView(doc: id).toolbarVisibility(.hidden, for: .tabBar)
                }
            }
        }
    }

    private enum Step: Hashable { case section(AppModel.Section), folder(Where), doc(DocID) }

    private var path: [Step] {
        var steps: [Step] = []
        if let section = model.section {
            switch section {
            case .book, .place, .tag, .bin: steps.append(.section(section))
            case .all:
                switch model.inside {
                case .all: steps.append(.section(.all))
                case let .folder(own): steps += layers(own).map(Step.folder)
                case nil: break
                }
            default: break
            }
        }
        if let doc = model.doc { steps.append(.doc(doc)) }
        return steps
    }

    /// 从最外面走到这一层，一路经过的。只有一处来源时，它自己就是最外面。
    private func layers(_ own: Where) -> [Where] {
        var (out, next) = ([Where](), Where?.some(own))
        while let folder = next, !(folder.path.isEmpty && model.places.count == 1) {
            out.insert(folder, at: 0)
            next = folder.above
        }
        return out
    }

    private func go(to path: [Step]) {
        if !path.contains(where: { if case .doc = $0 { true } else { false } }), let doc = model.doc {
            model.stepBack()
            if model.doc != nil {
                // 只收了卡片，还该在这一篇里。可是屏幕上已经退出去了，退完了再把它推回来。
                model.doc = nil
                Task {
                    try? await Task.sleep(for: .milliseconds(400))
                    if model.doc == nil { model.show(doc) }
                }
                return
            }
        }
        if path.isEmpty { return model.section = model.root }
        guard model.section == .all else { return }
        // 退了几层，就停在剩下的最里面那一层。
        let inside = path.compactMap { step -> AppModel.Inside? in
            switch step {
            case let .folder(own): .folder(own)
            case .section(.all): .all
            default: nil
            }
        }.last
        if inside != model.inside { model.inside = inside }
    }
}
#endif
