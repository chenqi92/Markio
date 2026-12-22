import SwiftUI

@main
struct MarkioApp: App {
    @State private var opened = Result { try AppModel.open() }
    @AppStorage("skin") private var skin = Skin.first
    @AppStorage("shade") private var shade = Shade.auto

    var body: some Scene {
        WindowGroup {
            switch opened {
            case let .success(model):
                RootView()
                    .environment(model)
                    .themed(with: Skin.named(skin), shade: shade)
                    .task { await model.begin() }
            case let .failure(error):
                ContentUnavailableView("资料库打不开", systemImage: "exclamationmark.triangle", description: Text(error.localizedDescription))
            }
        }
        .commands { AppCommands(model: try? opened.get()) }
        #if os(macOS)
        .windowToolbarStyle(.unified)
        .defaultSize(width: 1240, height: 820)
        #endif

        #if os(macOS)
        Settings {
            if case let .success(model) = opened {
                SettingsScreen().environment(model).themed(with: Skin.named(skin), shade: shade).frame(width: 640, height: 620)
            }
        }
        #endif
    }
}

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

    func body(content: Content) -> some View {
        content
            .environment(\.skin, skin)
            .environment(\.fontsArrived, fetched)
            .tint(skin.color(.accent))
            .preferredColorScheme(shade.scheme)
            .task(id: skin.id) { if await Typeface.fetch(for: skin) { fetched += 1 } }
    }
}

extension EnvironmentValues {
    /// 新下载到的字体来过几次。变了就要重新排。
    @Entry var fontsArrived = 0
}

struct AppCommands: Commands {
    let model: AppModel?
    @FocusedValue(\.editor) private var editor

    var body: some Commands {
        CommandGroup(replacing: .newItem) {
            Button("新建") { Task { await model?.newDoc() } }.keyboardShortcut("n")
            Button("今日笔记") { Task { await model?.today() } }.keyboardShortcut("t", modifiers: [.command, .shift])
        }
        CommandGroup(after: .toolbar) {
            Button("书架") { model?.goHome() }.keyboardShortcut("1")
            Button("全部文档") { model?.section = .all }.keyboardShortcut("2")
            Button("搜索") { model?.section = .search }.keyboardShortcut("k")
        }
        CommandMenu("格式") {
            ForEach(FormatItem.menu) { item in
                Button(item.name) { editor?.press(item.key) }
                    .keyboardShortcut(item.shortcut)
                    .disabled(editor == nil)
            }
        }
    }
}
