import AppIntents
import Observation

/// 从快捷指令、聚焦搜索、Siri 里来的事，等窗口开好了再做。
@MainActor @Observable
final class Errands {
    enum Errand: Equatable { case new, today, search, quickNote }

    static let shared = Errands()
    private(set) var next: Errand?

    func ask(_ errand: Errand) { next = errand }

    /// 开着几个窗口时，只由一个窗口去做。
    func take() -> Errand? {
        defer { next = nil }
        return next
    }
}

struct NewDocIntent: AppIntent {
    static let title: LocalizedStringResource = "新建一篇"
    static let openAppWhenRun = true

    @MainActor func perform() async throws -> some IntentResult {
        Errands.shared.ask(.new)
        return .result()
    }
}

struct TodayIntent: AppIntent {
    static let title: LocalizedStringResource = "打开今日笔记"
    static let openAppWhenRun = true

    @MainActor func perform() async throws -> some IntentResult {
        Errands.shared.ask(.today)
        return .result()
    }
}

struct SearchIntent: AppIntent {
    static let title: LocalizedStringResource = "搜索文档"
    static let openAppWhenRun = true

    @MainActor func perform() async throws -> some IntentResult {
        Errands.shared.ask(.search)
        return .result()
    }
}

struct QuickNoteIntent: AppIntent {
    static let title: LocalizedStringResource = "随手记"
    static let openAppWhenRun = true

    @MainActor func perform() async throws -> some IntentResult {
        Errands.shared.ask(.quickNote)
        return .result()
    }
}

struct Shortcuts: AppShortcutsProvider {
    static var appShortcuts: [AppShortcut] {
        AppShortcut(intent: NewDocIntent(), phrases: ["用\(.applicationName)新建一篇"], shortTitle: "新建", systemImageName: "square.and.pencil")
        AppShortcut(intent: QuickNoteIntent(), phrases: ["用\(.applicationName)随手记"], shortTitle: "随手记", systemImageName: "note.text.badge.plus")
        AppShortcut(intent: TodayIntent(), phrases: ["打开\(.applicationName)今日笔记"], shortTitle: "今日笔记", systemImageName: "calendar")
        AppShortcut(intent: SearchIntent(), phrases: ["在\(.applicationName)里搜索"], shortTitle: "搜索", systemImageName: "magnifyingglass")
    }
}
