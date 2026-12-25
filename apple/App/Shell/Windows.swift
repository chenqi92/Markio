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
        // 只有一篇的不归管着记的那个窗口管，助手停在哪里自己放回来。
        .task(id: model.isLoaded) { if model.isLoaded { await model.talk.restore() } }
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

#if os(iOS)
/// 平板上关掉一个窗口、系统在后台收走一个窗口，都要知道。
struct WindowGrip: UIViewRepresentable {
    let closing: @MainActor () -> Void

    final class Grip: UIView {
        var closing: @MainActor () -> Void = {}
        private weak var scene: UIWindowScene?

        override func didMoveToWindow() {
            super.didMoveToWindow()
            guard let now = window?.windowScene, now !== scene else { return }
            scene = now
            // 窗口没了的时候，这一层界面也许先撤掉了，不靠它自己来听。
            let ear = Ear()
            ear.own = NotificationCenter.default.addObserver(forName: UIScene.didDisconnectNotification, object: now, queue: .main) { [closing] _ in
                MainActor.assumeIsolated {
                    closing()
                    ear.drop()
                }
            }
        }
    }

    /// 听一次就放手。
    @MainActor
    private final class Ear {
        var own: (any NSObjectProtocol)?

        func drop() {
            if let own { NotificationCenter.default.removeObserver(own) }
            own = nil
        }
    }

    func makeUIView(context: Context) -> Grip {
        let grip = Grip()
        grip.closing = closing
        return grip
    }

    func updateUIView(_ grip: Grip, context: Context) { grip.closing = closing }
}
#endif

#if os(macOS)
/// 摸得到装着这一层的窗口：双击来的文件交给它时先拿到前面来，关掉的时候知道。
struct WindowGrip: NSViewRepresentable {
    let give: (Grip) -> Void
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
        give(grip)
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
    /// 系统替每个窗口留着的名字，收走再回来还是它。
    @SceneStorage("window") private var mark = ""
    @Environment(\.scenePhase) private var phase
    @Environment(\.openWindow) private var openWindow
    private let errands = Errands.shared

    func body(content: Content) -> some View {
        content
            .tellingTrouble(model, isOn: !model.isSetting && !model.talk.isPage)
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
            .onOpenURL { url in
                let scheme = url.scheme?.lowercased()
                if let link = ConnectLink.parse(url.absoluteString) {
                    model.placing = .connectLink(link)
                } else if scheme == "com.welape.markio" || scheme == "markio" {
                    Task {
                        await model.store.begin()
                        _ = await model.handleAppActionURL(url)
                    }
                } else if url.isFileURL {
                    Task { await take([url]) }
                }
            }
            .sheet(isPresented: $model.isSetting) { NavigationStack { SettingsScreen() }.environment(model) }
            .fileExporter(isPresented: .init { model.copying != nil } set: { if !$0 { model.copying = nil } }, document: model.copying, contentType: .data, defaultFilename: model.copying?.name) { done in
                Task { if let url = await model.attempt({ try done.get() }) { await take([url]) } }
            }
            .quickLookPreview($model.previewing)
            #endif
            .sheet(item: $model.retitling) { RetitleSheet(ask: $0).environment(model) }
            .sheet(item: $model.handing) { HandoffSheet(ask: $0).environment(model) }
            .sheet(item: $model.attachmentsPlace) { AttachmentsSheet(place: $0).environment(model) }
            .sheet(isPresented: $model.showsLibraryStats) { LibraryStatsSheet().environment(model) }
            .sheet(isPresented: $model.showsImportSheet) { ImportWizardSheet().environment(model) }
            .sheet(isPresented: .init { model.webClipInitialUrl != nil } set: { if !$0 { model.webClipInitialUrl = nil } }) {
                WebClipSheet(initialUrl: model.webClipInitialUrl ?? "").environment(model)
            }
            .sheet(isPresented: $model.showsFeedsSheet) { FeedsSheet().environment(model) }
            .sheet(isPresented: .init { model.publishingDoc != nil } set: { if !$0 { model.publishingDoc = nil } }) {
                if let docId = model.publishingDoc { PublishSheet(docId: docId).environment(model) }
            }
            .sheet(item: $model.siteExportScope) { scope in StaticSiteExportSheet(scope: scope).environment(model) }
            .sheet(item: $model.graphScope) { scope in NoteGraphSheet(initialScope: scope).environment(model) }
            .sheet(isPresented: .init { model.serverNotePublishDoc != nil } set: { if !$0 { model.serverNotePublishDoc = nil } }) {
                if let docId = model.serverNotePublishDoc { ServerNotePublishSheet(docId: docId).environment(model) }
            }
            .sheet(item: $model.serverBookPublishTarget) { target in ServerBookPublishSheet(target: target).environment(model) }
            .sheet(isPresented: .init { model.serverQuestionsPlace != nil } set: { if !$0 { model.serverQuestionsPlace = nil } }) {
                if let pid = model.serverQuestionsPlace { ServerQuestionsSheet(initialPlace: pid).environment(model) }
            }
            .overlay(alignment: .bottom) {
                if let ticket = model.lastImportUndo {
                    ImportUndoBanner(ticket: ticket)
                        .environment(model)
                        .transition(Motion.edgeTransition(.bottom))
                }
            }
            .sheet(isPresented: $model.showsQuickNoteSheet) {
                NavigationStack {
                    QuickNotePanel(store: model.store)
                        .navigationTitle("随手记")
                        #if os(iOS)
                        .navigationBarTitleDisplayMode(.inline)
                        #endif
                }
                .environment(model)
            }
            .onAppear {
                // 没有名字的、和别的窗口撞了名字的，用新的。
                if mark.isEmpty || model.store.windows.allObjects.contains(where: { $0 !== model && $0.mark == mark }) { mark = model.mark } else { model.mark = mark }
                model.store.windows.add(model)
            }
            #if os(macOS)
            .background {
                WindowGrip { grip in
                    (model.grip, model.comeUp) = (grip, { [weak grip] in grip?.comeUp() })
                } closing: { model.store.lower(model) }.accessibilityHidden(true)
            }
            #else
            .background { WindowGrip { model.store.lower(model) }.accessibilityHidden(true) }
            #endif
            .onChange(of: errands.next, initial: true) { Task { await run() } }
            // 别的软件可能刚改过直接打开的那几篇。
            .onChange(of: phase) {
                if phase == .active {
                    Task {
                        await model.library.lookAgain()
                        await model.syncWidgetSnapshotAndDrainShareInbox()
                    }
                }
            }
            .onChange(of: model.store.turn) {
                Task { await model.syncWidgetSnapshotAndDrainShareInbox() }
            }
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
            case .quickNote:
                #if os(macOS)
                openWindow(id: "quick-note")
                #else
                window.showsQuickNoteSheet = true
                #endif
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
/// 先开着的另一份应用。两份写同一个文件夹会互相盖掉，在一份里关了的口子，另一份还开着。
@MainActor
enum Twin {
    static let elder: NSRunningApplication? = {
        #if DEBUG
        // 测试各用各的资料。
        if ProcessInfo.processInfo.environment["MARKIO_HOME"] != nil { return nil }
        #endif
        guard let id = Bundle.main.bundleIdentifier else { return nil }
        let all = NSRunningApplication.runningApplications(withBundleIdentifier: id).filter { !$0.isTerminated }
        let own = getpid(), eldest = Twin.first(of: all.map { (id: $0.processIdentifier, began: $0.launchDate) }, and: own)
        return eldest == own ? nil : all.first { $0.processIdentifier == eldest }
    }()

    /// 最先开的是哪一个。说不清什么时候开的，编号小的算先。
    static func first(of all: [(id: pid_t, began: Date?)], and own: pid_t) -> pid_t {
        let others = all.filter { $0.id != own }, mine = all.first { $0.id == own }?.began
        func isBefore(_ one: (id: pid_t, began: Date?), _ other: (id: pid_t, began: Date?)) -> Bool {
            guard let a = one.began?.timeIntervalSinceReferenceDate, let b = other.began?.timeIntervalSinceReferenceDate, a != b else { return one.id < other.id }
            return a < b
        }
        return (others + [(own, mine)]).min(by: isBefore)?.id ?? own
    }
}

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
        waiting += urls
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
        store?.near.wake()
    }

    /// 已经有一份开着：把它拿到前面来，要打开的交给它，自己不留。
    func applicationDidFinishLaunching(_ notification: Notification) {
        guard let elder = Twin.elder else { return }
        elder.activate()
        guard !waiting.isEmpty, let place = elder.bundleURL else { exit(0) }
        NSWorkspace.shared.open(waiting, withApplicationAt: place, configuration: .init()) { _, _ in exit(0) }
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
            for url in urls {
                if let link = ConnectLink.parse(url.absoluteString) {
                    model.placing = .connectLink(link)
                } else if url.scheme?.lowercased() == "com.welape.markio" || url.scheme?.lowercased() == "markio" {
                    _ = await model.handleAppActionURL(url)
                } else if url.isFileURL, let doc = await model.open(url) {
                    model.show(doc)
                }
            }
        }
        if isTaken { NSApp.activate() } else { open() }
    }
}
#endif
