import MarkioLibrary
import SwiftUI

@main
struct MarkioApp: App {
    @State private var opened: Result<Store, any Error>
    @AppStorage("skin") private var skin = Skin.first
    @AppStorage("shade") private var shade = Shade.auto
    @AppStorage("showsMenuBarExtra") private var showsMenuBarExtra = false
    #if os(macOS)
    @NSApplicationDelegateAdaptor private var opener: Opener
    #else
    @Environment(\.scenePhase) private var phase
    #endif

    init() {
        #if os(macOS)
        // 已经有一份开着，资料库归它管，这一份马上就退。
        _opened = State(initialValue: Twin.elder == nil ? Result { try Store.open() } : .failure(CancellationError()))
        #else
        _opened = State(initialValue: Result { try Store.open() })
        #endif
    }

    var body: some Scene {
        WindowGroup(id: "main") {
            root { MainWindow(store: $0) }
        }
        .commands { AppCommands(store: try? opened.get()) }
        #if os(macOS)
        .windowToolbarStyle(.unified)
        .defaultSize(width: 1240, height: 820)
        .handlesExternalEvents(matching: ["main"])
        #else
        // 几个窗口都不在前面了，才算切走。
        .onChange(of: phase) {
            guard let store = try? opened.get() else { return }
            switch phase {
            case .background: store.goAway()
            case .active: store.comeBack()
            default: break
            }
        }
        .backgroundTask(.appRefresh(Refresher.name)) { if let store = try? await opened.get() { await Refresher.run(store) } }
        #endif

        // 只有一篇的窗口：双击打开的文件，或者另开一个窗口看的。
        WindowGroup(id: "doc", for: DocID.self) { $doc in
            root { store in if let doc { DocWindow(store: store, doc: doc) } }
        }
        #if os(macOS)
        .windowToolbarStyle(.unified)
        .defaultSize(width: 860, height: 820)
        .handlesExternalEvents(matching: ["doc"])
        #endif

        #if os(macOS)
        Window("随手记", id: "quick-note") {
            root { QuickNotePanel(store: $0) }
        }
        .defaultSize(width: 380, height: 260)

        Window("待办", id: "pinned-todos") {
            root { PinnedTodosWindowView(store: $0) }
        }
        .defaultSize(width: 320, height: 420)

        MenuBarExtra("Markio", systemImage: "doc.text", isInserted: $showsMenuBarExtra) {
            root { MarkioMenuBarMenu(store: $0) }
        }

        Settings {
            root { SettingsWindow(store: $0) }.frame(width: 640, height: 620)
        }
        #endif
    }

    @ViewBuilder private func root(@ViewBuilder _ content: (Store) -> some View) -> some View {
        switch opened {
        case let .success(store):
            StoreHost(store: store) { content(store) }
                .themed(with: Skin.named(skin), shade: shade)
        case .failure(is CancellationError): Color.clear
        case let .failure(error):
            ContentUnavailableView("资料库打不开", systemImage: "exclamationmark.triangle", description: Text(error.localizedDescription))
        }
    }
}

private struct StoreHost<Content: View>: View {
    let store: Store
    @ViewBuilder let content: Content
    @Environment(\.openWindow) private var openWindow

    var body: some View {
        content.task {
            TodoReminderCenter.shared.configure(store: store)
            #if os(macOS)
            MacSystemCaptureBridge.shared.install(store: store) {
                openWindow(id: "quick-note")
            }
            #endif
            await store.begin()
        }
    }
}

#if os(macOS)
private struct SettingsWindow: View {
    @State private var model: AppModel

    init(store: Store) { _model = State(initialValue: AppModel(store)) }

    var body: some View { SettingsScreen().environment(model) }
}
#endif

/// 白天、夜里，还是跟着系统。
enum Shade: String, CaseIterable, Identifiable {
    case auto, light, dark
    var id: Self { self }

    var name: String {
        switch self {
        case .auto: "跟随系统"
        case .light: "白天"
        case .dark: "夜里"
        }
    }

    var scheme: ColorScheme? {
        switch self {
        case .auto: nil
        case .light: .light
        case .dark: .dark
        }
    }
}

extension View {
    /// 字体可能要现下载，到了再换上去。
    func themed(with skin: Skin, shade: Shade) -> some View { modifier(ThemeRoot(skin: skin, shade: shade)) }
}

private struct ThemeRoot: ViewModifier {
    let skin: Skin
    let shade: Shade
    @State private var fetched = 0
    @State private var transitioner = ThemeTransitioner()

    func body(content: Content) -> some View {
        content
            .environment(\.skin, skin)
            .environment(\.fontsArrived, fetched)
            .environment(\.themeTransitioner, transitioner)
            .tint(skin.color(.accent))
            .preferredColorScheme(shade.scheme)
            #if os(macOS)
            .background { WindowScrollerTamer(ink: skin.platformColor(.ink3)).frame(width: 0, height: 0) }
            #endif
            .overlay { ThemeRevealOverlay(transitioner: transitioner) }
            .task(id: skin.id) { if await Typeface.fetch(for: skin) { fetched += 1 } }
    }
}

extension EnvironmentValues {
    /// 新下载到的字体来过几次。变了就要重新排。
    @Entry var fontsArrived = 0
}
