import MarkioLibrary
import QuickLook
import SwiftUI
import UniformTypeIdentifiers

/// 整个资料库的窗口。每开一个，看着哪里、开着哪一篇各是各的。
struct MainWindow: View {
    @State private var model: AppModel

    init(store: Store) { self.init(AppModel(store)) }
    init(_ model: AppModel) { _model = State(initialValue: model) }

    var body: some View { RootView().windowed(model) }
}

/// 只有一篇的窗口。
struct DocWindow: View {
    @State private var model: AppModel
    @State private var seat = Seat()
    @Environment(\.skin) private var skin
    @Environment(\.dismiss) private var dismiss
    /// 叫什么。配置、日志这些不在书架里，要去问。
    @State private var name = ""

    #if os(macOS)
    @State private var url: URL?
    #endif

    init(store: Store, doc: DocID) { _model = State(initialValue: AppModel(store, doc: doc)) }

    var body: some View {
        @Bindable var seat = seat
        NavigationStack {
            // 顺着链接走，就在这个窗口里换一篇。
            DocBody(name: name)
        }
        #if os(macOS)
        .frame(minWidth: 420, minHeight: 360)
        .toolbarBackgroundVisibility(.hidden, for: .windowToolbar)
        .modifier(Origin(url: url))
        .task(id: seat.editor(model.doc)?.card.path) { url = if let doc = model.doc { try? await model.library.url(of: doc) } else { nil } }
        #else
        .fullScreenCover(item: $seat.ink) { InkPad(pad: $0).environment(\.skin, skin) }
        #endif
        .modifier(QuickLayer())
        .environment(seat)
        .windowed(model)
        .onChange(of: skin.id, initial: true) { model.join(seat, skin) }
        .task(id: Named(doc: model.doc, path: model.doc.flatMap(model.known)?.path, turn: model.store.turn)) {
            await model.follow()
            seat.follow(model.known)
            guard let doc = model.doc, let card = try? await model.library.card(doc) else { return }
            name = FileNode.Kind.of(card.file) == .doc ? card.stem : card.file
        }
        .onChange(of: model.doc) { if model.doc == nil { dismiss() } }
    }
}

/// 看哪一篇自己去问，和主窗口一样。
private struct DocBody: View {
    let name: String
    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin
    #if os(iOS)
    @Environment(\.horizontalSizeClass) private var width
    #endif

    var body: some View {
        if let doc = model.doc {
            #if os(macOS)
            EditorScreen(doc: doc, name: name).id(doc).modifier(Beside(talk: model.talk))
            #else
            if width == .compact { EditorScreen(doc: doc, name: name).id(doc).modifier(Over(talk: model.talk)) } else { EditorScreen(doc: doc, name: name).id(doc).modifier(Beside(talk: model.talk)) }
            #endif
        } else { skin.color(.page).ignoresSafeArea() }
    }
}

extension DocWindow {
    /// 换了一篇、改了名，都要重新问叫什么。
    private struct Named: Equatable { var doc: DocID?, path: String?, turn: Int }
}

#if os(macOS)
/// 摸得到装着这一层的窗口：双击来的文件交给它时先拿到前面来，关掉的时候知道。
struct WindowGrip: NSViewRepresentable {
    let give: (@escaping () -> Void) -> Void
    let closing: () -> Void

    final class Grip: NSView {
        var closing: () -> Void = {}
        private var ear: (any NSObjectProtocol)?

        override func viewDidMoveToWindow() {
            super.viewDidMoveToWindow()
            if let ear { NotificationCenter.default.removeObserver(ear) }
            ear = window.map { window in
                NotificationCenter.default.addObserver(forName: NSWindow.willCloseNotification, object: window, queue: .main) { [weak self] _ in MainActor.assumeIsolated { self?.closing() } }
            }
        }

        func comeUp() {
            guard let window else { return }
            if window.isMiniaturized { window.deminiaturize(nil) }
            window.makeKeyAndOrderFront(nil)
        }
    }

    func makeNSView(context: Context) -> Grip {
        let grip = Grip()
        give { [weak grip] in grip?.comeUp() }
        return grip
    }

    func updateNSView(_ grip: Grip, context: Context) { grip.closing = closing }
}

/// 标题旁边的小图标，拖得走，按住 command 点它看得到在哪个文件夹。
private struct Origin: ViewModifier {
    let url: URL?
    func body(content: Content) -> some View { if let url { content.navigationDocument(url) } else { content } }
}
#endif

extension FocusedValues {
    @Entry var window: AppModel?
}

extension View {
    /// 每个窗口都要的：说出没做成的事、从系统里打开文件、给新文集起名字。
    fileprivate func windowed(_ model: AppModel) -> some View { modifier(Windowed(model: model)) }
}

private struct Windowed: ViewModifier {
    @Bindable var model: AppModel
    @Environment(\.scenePhase) private var phase
    @Environment(\.openWindow) private var openWindow
    private let errands = Errands.shared

    func body(content: Content) -> some View {
        content
            .tellingTrouble(model, isOn: !model.isSetting && (model.isDesk || !model.talk.isOpen))
            .placing(model, isOn: !model.isSetting)
            .namingBook(model)
            .fileImporter(isPresented: $model.isPicking, allowedContentTypes: Self.types) { picked in
                Task { if let url = await model.attempt({ try picked.get() }) { await take([url]) } }
            }
            .dropDestination(for: URL.self) { urls, _ in
                let files = urls.filter(\.isFileURL)
                Task { await take(files) }
                return !files.isEmpty
            }
            #if os(iOS)
            .onOpenURL { url in if url.isFileURL { Task { await take([url]) } } }
            .sheet(isPresented: $model.isSetting) { NavigationStack { SettingsScreen() }.environment(model) }
            .fileExporter(isPresented: .init { model.copying != nil } set: { if !$0 { model.copying = nil } }, document: model.copying, contentType: .data, defaultFilename: model.copying?.name) { done in
                Task { if let url = await model.attempt({ try done.get() }) { await take([url]) } }
            }
            .quickLookPreview($model.previewing)
            #endif
            .sheet(item: $model.retitling) { RetitleSheet(ask: $0).environment(model) }
            .sheet(item: $model.handing) { HandoffSheet(ask: $0).environment(model) }
            .onAppear { model.store.windows.add(model) }
            .onChange(of: errands.next, initial: true) { Task { await run() } }
            // 别的软件可能刚改过直接打开的那几篇。
            .onChange(of: phase) { if phase == .active { Task { await model.library.lookAgain() } } }
            .environment(model)
            .focusedSceneValue(\.window, model)
    }

    private func run() async {
        guard let errand = errands.take() else { return }
        await model.store.begin()
        Act.Hands(window: model, open: openWindow).inMain { window in
            switch errand {
            case .new: await window.newDoc()
            case .today: await window.today()
            case .search: window.look(.search)
            }
        }
    }

    /// 扩展名系统不认识的文字文件也要点得到。打开看了不是字的，再说打不开。
    static let types: [UTType] = [.data, .folder]

    private func take(_ urls: [URL]) async {
        await model.store.begin()
        for url in urls { if let doc = await model.open(url) { model.show(doc) } }
    }
}

private struct TellingTrouble: ViewModifier {
    @Bindable var model: AppModel
    let isOn: Bool

    private var trouble: String? { model.trouble ?? model.store.trouble }

    func body(content: Content) -> some View {
        content.alert("没做成", isPresented: .init { isOn && trouble != nil } set: { if !$0, isOn { (model.trouble, model.store.trouble) = (nil, nil) } }) {
            Button("好", role: .cancel) {}
        } message: {
            Text(trouble ?? "")
        }
    }
}

extension View {
    /// 说出没做成的事。上面盖着别的一页时，由那一页来说。
    func tellingTrouble(_ model: AppModel, isOn: Bool = true) -> some View { modifier(TellingTrouble(model: model, isOn: isOn)) }
}

extension UTType {
    static let markdown = UTType(importedAs: "net.daringfireball.markdown", conformingTo: .plainText)
}

#if os(macOS)
/// 访达里双击的、拖到程序坞图标上的，从这里来。
@MainActor
final class Opener: NSObject, NSApplicationDelegate {
    /// 系统只造一个，菜单也要用它。
    private(set) static var shared: Opener?

    override init() {
        super.init()
        Self.shared = Self.shared ?? self
    }

    private(set) var store: Store?
    /// 开一个主窗口，由界面给。
    private var open: (() -> Void)?
    private var waiting: [URL] = []

    func start(_ store: Store?, _ open: @escaping () -> Void) {
        (self.store, self.open) = (store, open)
        flush()
    }

    func applicationWillFinishLaunching(_ notification: Notification) {
        // 自己有标签页，不要系统那一套。
        NSWindow.allowsAutomaticWindowTabbing = false
    }

    func application(_ application: NSApplication, open urls: [URL]) {
        waiting += urls.filter(\.isFileURL)
        flush()
    }

    /// 刚写完就按 ⌘Q，最后几个字也要存进去、传出去。
    func applicationShouldTerminate(_ application: NSApplication) -> NSApplication.TerminateReply {
        guard let store else { return .terminateNow }
        Task {
            await store.leave(within: .seconds(5))
            application.reply(toApplicationShouldTerminate: true)
        }
        // 主线程正被别的事占着时，上面那件轮不到。到点照样要退得掉。
        DispatchQueue.global().asyncAfter(deadline: .now() + 7) {
            RunLoop.main.perform(inModes: [.modalPanel, .common]) { MainActor.assumeIsolated { NSApp.reply(toApplicationShouldTerminate: true) } }
            CFRunLoopWakeUp(CFRunLoopGetMain())
        }
        return .terminateLater
    }

    func applicationDidBecomeActive(_ notification: Notification) {
        Task { await store?.library.wake() }
    }

    /// 去用别的软件了，攒着的这时候推。
    func applicationDidResignActive(_ notification: Notification) {
        Task {
            await store?.saveAll()
            await store?.library.stepBack()
        }
    }

    /// 在前面那个窗口里开成标签。
    private func flush() {
        guard let store, let open, !waiting.isEmpty else { return }
        let urls = waiting
        waiting = []
        let isTaken = store.hand { model in
            await store.begin()
            for url in urls { if let doc = await model.open(url) { model.show(doc) } }
        }
        if isTaken { NSApp.activate() } else { open() }
    }
}
#endif
