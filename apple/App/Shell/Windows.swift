import MarkioLibrary
import SwiftUI
import UniformTypeIdentifiers

/// 整个资料库的窗口。每开一个，看着哪里、开着哪一篇各是各的。
struct MainWindow: View {
    @State private var model: AppModel

    init(store: Store) { _model = State(initialValue: AppModel(store)) }

    var body: some View { RootView().windowed(model) }
}

/// 只有一篇的窗口。
struct DocWindow: View {
    @State private var model: AppModel
    @State private var seat = Seat()
    @Environment(\.skin) private var skin
    @Environment(\.dismiss) private var dismiss

    #if os(macOS)
    @State private var url: URL?
    #endif

    private var name: String {
        guard let doc = model.doc else { return "" }
        return model.card(doc)?.stem ?? model.store.recentFiles.first { $0.id == doc }?.name ?? ""
    }

    init(store: Store, doc: DocID) { _model = State(initialValue: AppModel(store, doc: doc)) }

    var body: some View {
        @Bindable var seat = seat
        NavigationStack {
            // 顺着链接走，就在这个窗口里换一篇。
            if let doc = model.doc { EditorScreen(doc: doc, name: name).id(doc) } else { skin.color(.page).ignoresSafeArea() }
        }
        .environment(seat)
        #if os(macOS)
        .frame(minWidth: 420, minHeight: 360)
        .toolbarBackgroundVisibility(.hidden, for: .windowToolbar)
        .modifier(Origin(url: url))
        .task(id: model.doc.flatMap(model.card)?.path ?? model.doc?.uuidString) { url = if let doc = model.doc { try? await model.library.url(of: doc) } else { nil } }
        #else
        .fullScreenCover(item: $seat.ink) { InkPad(pad: $0).environment(\.skin, skin) }
        #endif
        .windowed(model)
        .onChange(of: model.doc) { if model.doc == nil { dismiss() } }
    }
}

#if os(macOS)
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
    private let errands = Errands.shared

    func body(content: Content) -> some View {
        content
            .tellingTrouble(model, isOn: !model.isSetting)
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
            #endif
            .onChange(of: errands.next, initial: true) { Task { await run() } }
            // 别的软件可能刚改过直接打开的那几篇。
            .onChange(of: phase) { if phase == .active { Task { await model.library.lookAgain() } } }
            .environment(model)
            .focusedSceneValue(\.window, model)
    }

    private func run() async {
        guard let errand = errands.take() else { return }
        await model.store.begin()
        switch errand {
        case .new: await model.newDoc()
        case .today: await model.today()
        case .search: (model.doc, model.section) = (nil, .search)
        }
    }

    static let types: [UTType] = [.markdown, .plainText, .folder]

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
        Self.shared = self
    }

    private var store: Store?
    /// 开一个只有这一篇的窗口，由界面给。
    private var show: ((DocID) -> Void)?
    private var waiting: [URL] = []

    func start(_ store: Store?, _ show: @escaping (DocID) -> Void) {
        (self.store, self.show) = (store, show)
        flush()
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

    private func flush() {
        guard let store, let show, !waiting.isEmpty else { return }
        let urls = waiting
        waiting = []
        Task {
            await store.begin()
            let model = AppModel(store)
            for url in urls {
                if let doc = await model.open(url) { show(doc) }
            }
            store.trouble = model.trouble ?? store.trouble
        }
    }
}
#endif
