import MarkioLibrary
import MarkioText
import SwiftUI

/// 能做的一件事。菜单栏、快速打开用的是同一份，名字和快捷键只写这一处。
struct Act: Identifiable {
    /// 要有什么才做得了。用不上的在菜单里是灰的，在快速打开里不出现。
    enum Need {
        case nothing
        /// 一个窗口；不是只有一篇的那种；有侧栏和标签的。
        case window, main, desk
        /// 正看着一个标签；有标签开着；有刚关掉的；后面、前面有看过的。
        case tab, tabs, closed, back, ahead
        /// 开着一篇；能写；是 Markdown，能写；有这种看法。
        case editor, writing, page, mode(ViewMode)
        /// 看得到源码；看得到，还能写。
        case coding, lines
        /// 选好了模型，开着一篇。
        case help
    }

    /// 做的时候手边有什么。
    @MainActor struct Hands {
        var window: AppModel?
        var editor: Editor?
        var open: OpenWindowAction?
        var store: Store?

        func can(_ need: Need) -> Bool {
            switch need {
            case .nothing: true
            case .window: window != nil
            case .main: window?.isAlone == false
            case .desk: window?.isDesk == true
            case .tab: window.map { $0.isDesk && $0.doc != nil } ?? false
            case .tabs: window.map { $0.isDesk && !$0.tabs.list.isEmpty } ?? false
            case .closed: window.map { $0.isDesk && !$0.tabs.closed.isEmpty } ?? false
            case .back: window?.canGoBack == true
            case .ahead: window?.canGoAhead == true
            case .editor: editor != nil
            case .writing: editor?.isLocked == false
            case .page: editor.map { !$0.isLocked && $0.modes.contains(.page) } ?? false
            case let .mode(mode): editor?.modes.contains(mode) == true
            case .coding: editor.map { $0.mode != .page && $0.code != nil } ?? false
            case .lines: can(.coding) && can(.writing)
            case .help: editor != nil && window?.store.mind.isReady == true
            }
        }

        /// 交给主窗口做。只有一篇的窗口不拿自己那一篇去换；一个都没开着，就先开一个。
        func inMain(_ work: @escaping @MainActor (AppModel) async -> Void) {
            #if os(macOS)
            let isHere = window?.isAlone == false
            #else
            // 平板上别的窗口叫不到前面来，就在这里做。
            let isHere = window != nil
            #endif
            if let window, isHere { Task { await work(window) } } else if let store = store ?? window?.store, !store.hand(work) { open?(id: "main") }
        }
    }

    let name: String
    var key: KeyboardShortcut?
    var need = Need.window
    /// 开着没有，只有开关才有。
    var isOn: (@MainActor (Hands) -> Bool)?
    private let work: @MainActor (Hands) -> Void
    var id: String { name }

    /// 屏幕还没换过来的时候，手边拿着的是上一篇，不对着它做。
    @MainActor func run(_ hands: Hands) {
        if let editor = hands.editor, changesWords, !editor.admits() { return }
        work(hands)
    }

    /// 会改正文的那些。
    private var changesWords: Bool {
        switch need {
        case .writing, .page, .lines: true
        default: false
        }
    }

    init(_ name: String, _ key: KeyboardShortcut? = nil, need: Need = .window, isOn: (@MainActor (Hands) -> Bool)? = nil, run: @escaping @MainActor (Hands) -> Void) {
        (self.name, self.key, self.need, self.isOn, work) = (name, key, need, isOn, run)
    }

    @MainActor static let make: [Act] = {
        var list: [Act] = [
            Act("新建文档", .init("n"), need: .nothing) { $0.inMain { await $0.newDoc() } },
            Act("从剪贴板新建", need: .nothing) { $0.inMain { await $0.newDocFromClipboard() } },
            Act("今日笔记", .init("d", modifiers: [.command, .shift]), need: .nothing) { $0.inMain { await $0.today() } },
            Act("随手记…", need: .nothing) { hands in
                #if os(macOS)
                hands.open?(id: "quick-note")
                #else
                hands.inMain { $0.showsQuickNoteSheet = true }
                #endif
            },
        ]
        #if os(macOS)
        list.append(Act("钉住的待办", need: .nothing) { $0.open?(id: "pinned-todos") })
        #endif
        list += [
            Act("新建文件夹…", need: .desk) { $0.window?.startNaming(in: nil, isFolder: true) },
            Act("新建文集…", need: .main) { $0.window?.nameBook() },
            Act("新窗口", .init("n", modifiers: [.command, .shift]), need: .nothing) { $0.open?(id: "main") },
        ]
        return list
    }()

    @MainActor static let pick: [Act] = [
        Act("打开文件…", .init("o"), need: .nothing) { pick(isFolder: false, $0) },
        Act("打开文件夹…", .init("o", modifiers: [.command, .shift]), need: .nothing) { pick(isFolder: true, $0) },
    ]

    @MainActor private static func pick(isFolder: Bool, _ hands: Hands) {
        #if os(macOS)
        let panel = NSOpenPanel()
        (panel.canChooseDirectories, panel.canChooseFiles, panel.allowsMultipleSelection) = (isFolder, !isFolder, true)
        guard panel.runModal() == .OK else { return }
        Opener.shared?.application(.shared, open: panel.urls)
        #else
        hands.window?.isPicking = true
        #endif
    }

    @MainActor static let tabs: [Act] = [
        Act("关掉标签", .init("w"), need: .nothing) { hands in
            // 没有标签可关了，才关窗口。
            if let window = hands.window, window.isDesk, let doc = window.doc { Task { await window.closeTabs([doc]) } } else {
                #if os(macOS)
                NSApp.keyWindow?.performClose(nil)
                #endif
            }
        },
        Act("恢复关掉的标签", .init("t", modifiers: [.command, .shift]), need: .closed) { hands in Task { await hands.window?.reopenTab() } },
        Act("关掉别的标签", need: .tab) { hands in
            if let window = hands.window, let doc = window.doc { Task { await window.closeTabs(window.tabs.ids(.rest, of: doc)) } }
        },
        Act("全部关掉", need: .tabs) { hands in
            if let window = hands.window { Task { await window.closeTabs(window.tabs.ids(.all)) } }
        },
    ]

    @MainActor static let go: [Act] = [
        Act("快速打开…", .init("k")) { $0.window?.quick = .init() },
        Act("命令…", .init("p", modifiers: [.command, .shift])) { $0.window?.quick = .init(words: ">") },
        Act("跳到第几行…", .init("g", modifiers: .control), need: .editor) { $0.window?.quick = .init(words: ":") },
        Act("跳到哪一节…", .init("o", modifiers: [.command, .control]), need: .editor) { $0.window?.quick = .init(words: "#") },
    ]

    @MainActor static let steps: [Act] = [
        Act("后退", .init("-", modifiers: .control), need: .back) { $0.window?.travel(back: true) },
        Act("前进", .init("-", modifiers: [.control, .shift]), need: .ahead) { $0.window?.travel(back: false) },
        Act("上一个用过的标签", .init(.tab, modifiers: .control), need: .tabs) { $0.window?.cycle(1) },
        Act("倒着换标签", .init(.tab, modifiers: [.control, .shift]), need: .tabs) { $0.window?.cycle(-1) },
        Act("左边的标签", .init("[", modifiers: [.command, .shift]), need: .tabs) { $0.window?.step(-1) },
        Act("右边的标签", .init("]", modifiers: [.command, .shift]), need: .tabs) { $0.window?.step(1) },
    ]

    @MainActor static let places: [Act] = [
        Act("书架", need: .main) { $0.window?.go(to: .shelf) },
        Act("文件树", .init("e", modifiers: [.command, .shift]), need: .main) { $0.window?.look(.files) },
        Act("在全部文件里查找", .init("f", modifiers: [.command, .shift]), need: .main) { $0.window?.look(.search) },
        Act("全部标签", need: .main) { $0.window?.look(.tags) },
        Act("全部待办", need: .main) { $0.window?.look(.todos) },
        Act("统计…", need: .main) { $0.window?.showsLibraryStats = true },
        Act("关系图…", need: .main) { $0.window?.graphScope = .full },
        Act("订阅…", need: .main) { hands in
            guard let w = hands.window else { return }
            if w.isDesk && w.store.hasFeedSubscriptions {
                w.side.showFeeds()
            } else {
                w.showsFeedsSheet = true
            }
        },
        Act("回收站", need: .main) { $0.window?.go(to: .bin) },
    ]

    @MainActor static let show: [Act] = [
        Act("助手", .init("j"), isOn: { $0.window?.talk.isOpen == true }) { $0.window?.talk.toggle() },
        Act("侧栏", .init("l", modifiers: [.command, .shift]), need: .desk, isOn: { $0.window?.side.isOut == true }) { $0.window?.side.toggle() },
        Act("大纲和链接", .init("r", modifiers: [.command, .shift]), need: .editor, isOn: {
            guard let w = $0.window else { return false }
            return w.isDesk ? w.showsOutline : w.showsPhoneOutline
        }) {
            guard let w = $0.window else { return }
            w.toggleOutline(isNarrow: !w.isDesk)
        },
        Act("专注", .init("."), need: .editor, isOn: { _ in UserDefaults.standard.bool(forKey: "isFocusing") }) { _ in
            UserDefaults.standard.set(!UserDefaults.standard.bool(forKey: "isFocusing"), forKey: "isFocusing")
        },
        Act("自动换行", .init("z", modifiers: .option), need: .editor, isOn: { _ in UserDefaults.standard.object(forKey: "isWrapped") as? Bool ?? true }) { _ in
            UserDefaults.standard.set(!(UserDefaults.standard.object(forKey: "isWrapped") as? Bool ?? true), forKey: "isWrapped")
        },
        Act("空格和制表符", need: .editor, isOn: { _ in UserDefaults.standard.bool(forKey: "showsBlanks") }) { _ in
            UserDefaults.standard.set(!UserDefaults.standard.bool(forKey: "showsBlanks"), forKey: "showsBlanks")
        },
    ]

    /// 源码那一面的一个动作。键盘停在搜索框里的时候，这几个键不归它管。
    @MainActor private static func code(_ name: String, _ key: KeyboardShortcut? = nil, need: Need = .coding, _ run: @escaping @MainActor (CodeView, Editor) -> Void) -> Act {
        Act(name, key, need: need) { hands in
            guard let editor = hands.editor, let view = editor.code as? CodeView, view.isFirst else { return }
            run(view, editor)
        }
    }

    private static let up = KeyEquivalent.upArrow, down = KeyEquivalent.downArrow, f2 = KeyEquivalent("\u{F705}")

    #if os(macOS)
    @MainActor static let carets: [Act] = [
        code("下一处一样的也选上", .init("d")) { view, _ in view.act(.next) },
        code("一样的全选上", .init("g", modifiers: [.command, .control])) { view, _ in view.act(.all) },
        code("上一行也加一个光标", .init(up, modifiers: [.option, .shift])) { view, _ in view.act(.addAbove) },
        code("下一行也加一个光标", .init(down, modifiers: [.option, .shift])) { view, _ in view.act(.addBelow) },
        code("选中的每行一个光标", .init("l", modifiers: [.command, .option])) { view, _ in view.act(.split) },
    ]
    #else
    @MainActor static let carets: [Act] = []
    #endif

    @MainActor static let moves: [Act] = [
        tool("上移", .moveUp, .init(up, modifiers: .option)), tool("下移", .moveDown, .init(down, modifiers: .option)),
        tool("再来一行", .duplicate, .init("d", modifiers: [.control, .shift])), tool("删掉这一行", .delete, .init("k", modifiers: [.command, .shift])),
        tool("接成一行", .join, .init("j", modifiers: .control)), tool("加上或去掉注释", .comment, .init("/")),
    ]

    @MainActor static let sorts: [Act] = [
        tool("从小到大排", .sort), tool("从大到小排", .sortDown), tool("按数字从小到大排", .sortNumber), tool("按数字从大到小排", .sortNumberDown),
        tool("短的在前", .sortLength), tool("长的在前", .sortLengthDown), tool("倒过来", .reverse),
    ]

    @MainActor static let tidies: [Act] = [
        tool("去掉重复的行", .unique), tool("去掉空行", .dropBlank), tool("去掉行尾的空格", .trim),
        tool("制表符换成空格", .tabsToSpaces), tool("空格换成制表符", .spacesToTabs),
    ]

    @MainActor static let cases: [Act] = [tool("改成大写", .upper), tool("改成小写", .lower), tool("每个词头大写", .title)]

    @MainActor static let folds: [Act] = [
        code("折起或打开这一节", .init("[", modifiers: [.command, .option])) { view, _ in view.toggleFold() },
        code("全部折起") { view, _ in view.foldAll(true) },
        code("全部打开") { view, _ in view.foldAll(false) },
    ]

    @MainActor static let flags: [Act] = [
        code("加上或去掉书签", .init(f2, modifiers: .command)) { view, _ in view.toggleFlag() },
        Act("下一个书签", .init(f2, modifiers: []), need: .coding) { hands in
            // 菜单先收到 F2。键盘停在文件树里的时候，它是改名。
            if let window = hands.window, window.side.isInTree { return window.renamePicked() }
            if let view = hands.editor?.code as? CodeView, view.isFirst { view.goFlag(back: false) }
        },
        code("上一个书签", .init(f2, modifiers: .shift)) { view, _ in view.goFlag(back: true) },
        code("删掉带书签的行", need: .lines) { view, _ in view.dropFlagged(keeping: false) },
        code("只留带书签的行", need: .lines) { view, _ in view.dropFlagged(keeping: true) },
    ]

    /// 带快捷键的只管光标在的行，键盘得在正文里；别的在哪种看法里都能用。
    @MainActor private static func tool(_ name: String, _ tool: LineTool, _ key: KeyboardShortcut? = nil) -> Act {
        key == nil ? Act(name, need: .writing) { $0.editor?.run(tool) } : code(name, key, need: .lines) { $1.run(tool) }
    }

    @MainActor static let views: [Act] = ViewMode.allCases.map { mode in
        Act(mode.name, .init(mode.shortcut), need: .mode(mode), isOn: { $0.editor?.mode == mode }) { $0.editor?.turn(to: mode) }
    }

    @MainActor static let sizes: [Act] = [
        Act("放大", .init("+"), need: .nothing) { _ in Zoom.step(1) },
        Act("缩小", .init("-"), need: .nothing) { _ in Zoom.step(-1) },
        Act("实际大小", .init("0"), need: .nothing) { _ in UserDefaults.standard.set(1.0, forKey: "zoom") },
    ]

    @MainActor static let doc: [Act] = [
        Act("存", .init("s"), need: .editor) { hands in Task { await hands.editor?.saveNow() } },
        Act("另存为…", .init("s", modifiers: [.command, .shift]), need: .editor) { hands in if let editor = hands.editor { editor.model.saveAs(editor) } },
        Act("导出…", .init("e"), need: .editor) { $0.editor?.isExporting = true },
        Act("改标题，链接跟着改…", .init("r", modifiers: [.command, .control]), need: .page) { hands in
            if let editor = hands.editor, !editor.card.isLoose, let at = editor.section { hands.window?.retitle(editor, at: at) }
        },
        Act("带走一份…", need: .editor) { hands in
            if let card = hands.editor?.card, card.isDoc, !card.isLoose { Task { await hands.window?.handOff([Where(place: card.place, path: card.path)]) } }
        },
        Act("以前的版本", .init("y"), need: .editor) { $0.editor?.showsHistory = true },
        Act("加进提醒事项", need: .editor) { hands in if let editor = hands.editor { Task { await ShareAndSystemExport.addToSystemReminders(editor: editor) } } },
        Act("打印…", .init("p", modifiers: [.command, .option]), need: .editor) { hands in if let editor = hands.editor { Task { await Exporter.print(editor) } } },
    ]

    @MainActor static let copies: [Act] = [
        Act("粘贴纯文字", need: .writing) { _ = $0.editor?.performSmartPaste(plainOnly: true) },
        Act("中英文之间加空格", need: .page) { $0.editor?.applyCjkSpacing() },
        Act("拷贝 Markdown", need: .editor) { hands in if let editor = hands.editor { Task { await ShareAndSystemExport.copy(editor, as: .markdown) } } },
        Act("拷贝带格式的文字", .init("c", modifiers: [.command, .option]), need: .editor) { hands in if let editor = hands.editor { Task { await Exporter.copy(editor, asCode: false) } } },
        Act("拷贝成 HTML", need: .editor) { hands in if let editor = hands.editor { Task { await Exporter.copy(editor, asCode: true) } } },
        Act("拷贝纯文字", need: .editor) { hands in if let editor = hands.editor { Task { await ShareAndSystemExport.copy(editor, as: .plainText) } } },
        Act("拷贝成微信公众号格式", need: .editor) { hands in if let editor = hands.editor { Task { await ShareAndSystemExport.copy(editor, as: .wechat) } } },
    ]

    @MainActor static let find: [Act] = FindStep.allCases.map { step in Act(step.name, step.shortcut, need: .editor) { $0.editor?.finding.take(step) } }

    /// 替人做的几件事。选中的、整篇的，做完了问要不要换上。
    @MainActor static let help: [Act] = Mind.catalogue.jobs.map { job in Act(job.name, need: .help) { $0.editor?.start(job) } }

    @MainActor static func format(_ items: [FormatItem]) -> [Act] {
        items.map { item in Act(item.name, item.shortcut, need: .page) { $0.editor?.use(item) } }
    }

    @MainActor static let intake: [Act] = [
        Act("导入笔记…", need: .main) { $0.window?.showsImportSheet = true },
        Act("剪藏网页…", need: .main) { $0.window?.webClipInitialUrl = "" },
        Act("发布预览…", need: .editor) { hands in
            if let doc = hands.editor?.doc { hands.window?.publishingDoc = doc }
        },
        Act("这一篇附近的关系图…", need: .editor) { hands in
            if let doc = hands.editor?.doc { hands.window?.graphScope = .neighborhood(doc) }
        },
        Act("导出成网站…", need: .main) { hands in
            guard let w = hands.window else { return }
            if case let .book(bid) = w.section, let b = w.book(bid) {
                w.siteExportScope = .book(b)
            } else if let pid = w.side.tree.place ?? w.places.first?.id {
                w.siteExportScope = .place(pid)
            }
        },
    ]

    /// 快速打开里打 `>` 列的全部。
    @MainActor static let all: [Act] = {
        // 一长串加号编译器要猜很久，一组一组放进来。
        let groups: [[Act]] = [
            make, pick, doc, intake, find, Array(go.dropFirst(2)), views, show, places, tabs, steps, carets, moves, sorts, tidies, cases, folds, flags, sizes, copies,
            format(FormatItem.menu), format(FormatItem.inserts), help,
        ]
        return groups.flatMap { $0 }
    }()
}

/// 菜单里的一项。
struct ActButton: View {
    let act: Act
    let hands: Act.Hands

    var body: some View {
        Group {
            if let isOn = act.isOn { Toggle(act.name, isOn: .init { isOn(hands) } set: { _ in act.run(hands) }) } else { Button(act.name) { act.run(hands) } }
        }
        .keyboardShortcut(act.key)
        .disabled(!hands.can(act.need))
    }
}

extension KeyboardShortcut {
    private static let names: [Character: String] = [KeyEquivalent.tab.character: "⇥", KeyEquivalent.upArrow.character: "↑", KeyEquivalent.downArrow.character: "↓", "\u{F705}": "F2"]

    /// 给人看的写法。
    var label: String {
        var out = ""
        if modifiers.contains(.control) { out += "⌃" }
        if modifiers.contains(.option) { out += "⌥" }
        if modifiers.contains(.shift) { out += "⇧" }
        if modifiers.contains(.command) { out += "⌘" }
        return out + (Self.names[key.character] ?? String(key.character).uppercased())
    }
}
