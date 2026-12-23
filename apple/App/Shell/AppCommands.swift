import MarkioLibrary
import SwiftUI

/// 菜单栏，也是 iPad 接键盘时的快捷键。
struct AppCommands: Commands {
    let store: Store?
    @FocusedValue(\.window) private var window
    @FocusedValue(\.editor) private var editor
    @Environment(\.openWindow) private var openWindow
    @AppStorage("isFocusing") private var isFocusing = false
    @AppStorage("zoom") private var zoom = 1.0

    var body: some Commands {
        #if os(macOS)
        // 菜单一启动就有。还没有窗口的时候，双击来的文件也有地方去。
        let _ = Opener.shared?.start(store) { openWindow(id: "doc", value: $0) }
        #endif
        CommandGroup(replacing: .newItem) {
            Button("新建") { inWindow { await $0.newDoc() } }.keyboardShortcut("n")
            Button("今日笔记") { inWindow { await $0.today() } }.keyboardShortcut("t", modifiers: [.command, .shift])
            Button("新建文集…") { window?.nameBook() }.disabled(window == nil)
            Button("新窗口") { openWindow(id: "main") }.keyboardShortcut("n", modifiers: [.command, .option])
            Divider()
            Button("打开…", action: pick).keyboardShortcut("o")
            if let files = store?.recentFiles, !files.isEmpty {
                Menu("最近打开") {
                    ForEach(files) { file in Button(file.name) { openWindow(id: "doc", value: file.id) } }
                    Divider()
                    Button("清除") { Task { await store?.forgetRecent() } }
                }
            }
        }
        CommandGroup(replacing: .importExport) {
            Menu("导出") {
                ForEach(Export.allCases) { kind in Button(kind.name) { run { await Exporter.export($0, as: kind) } } }
            }
            .disabled(editor == nil)
            Button("以前的版本") { editor?.showsHistory = true }.keyboardShortcut("y").disabled(editor == nil)
        }
        CommandGroup(replacing: .printItem) {
            Button("打印…") { run { await Exporter.print($0) } }.keyboardShortcut("p").disabled(editor == nil)
        }
        CommandGroup(after: .pasteboard) {
            Menu("拷贝成") {
                Button("带格式的文字") { run { await Exporter.copy($0, asCode: false) } }.keyboardShortcut("c", modifiers: [.command, .option])
                Button("HTML") { run { await Exporter.copy($0, asCode: true) } }
            }
            .disabled(editor == nil)
        }
        CommandGroup(replacing: .textEditing) {
            Menu("查找") {
                ForEach(FindStep.allCases) { step in
                    Button(step.name) { editor?.surface?.find(step) }.keyboardShortcut(step.shortcut)
                }
            }
            .disabled(editor == nil)
        }
        CommandGroup(after: .toolbar) {
            Button("书架") { window?.go(to: .shelf) }.keyboardShortcut("1").disabled(window == nil)
            Button("文档") { window?.go(to: .all) }.keyboardShortcut("2").disabled(window == nil)
            Button("待办") { window?.go(to: .todos) }.keyboardShortcut("3").disabled(window == nil)
            Button("搜索") { window?.go(to: .search) }.keyboardShortcut("k").disabled(window == nil)
            Divider()
            Button("大纲和链接") { editor?.showsSide.toggle() }.keyboardShortcut("0").disabled(editor == nil)
            Toggle("源码", isOn: .init { editor?.isSource ?? false } set: { editor?.isSource = $0 }).keyboardShortcut("/").disabled(editor == nil)
            Toggle("专注", isOn: $isFocusing).keyboardShortcut("f", modifiers: [.command, .shift])
            Divider()
            Button("放大") { zoom = Zoom.next(zoom, 1) }.keyboardShortcut("+")
            Button("缩小") { zoom = Zoom.next(zoom, -1) }.keyboardShortcut("-")
            Button("实际大小") { zoom = 1 }.keyboardShortcut("0", modifiers: [.command, .control])
            Divider()
        }
        CommandMenu("格式") {
            ForEach(FormatItem.menu) { item in
                Button(item.name) { editor?.press(item.key) }.keyboardShortcut(item.shortcut).disabled(editor?.isLocked != false)
            }
            Divider()
            Menu("插入") {
                ForEach(FormatItem.inserts) { item in Button(item.name) { editor?.press(item.key) }.keyboardShortcut(item.shortcut) }
            }
            .disabled(editor?.isLocked != false)
        }
    }

    private func run(_ work: @escaping (Editor) async -> Void) {
        if let editor { Task { await work(editor) } }
    }

    /// 一个窗口都没开着的时候，先开一个。
    private func inWindow(_ work: @escaping (AppModel) async -> Void) {
        if let window { Task { await work(window) } } else if let store {
            let model = AppModel(store)
            Task {
                await work(model)
                if let doc = model.doc { openWindow(id: "doc", value: doc) }
            }
        }
    }

    private func pick() {
        #if os(macOS)
        let panel = NSOpenPanel()
        (panel.canChooseDirectories, panel.allowsMultipleSelection, panel.allowedContentTypes) = (true, true, [.markdown, .plainText])
        guard panel.runModal() == .OK else { return }
        Opener.shared?.application(.shared, open: panel.urls)
        #else
        window?.isPicking = true
        #endif
    }
}

/// 字放大多少。
enum Zoom {
    static let steps = [0.8, 0.9, 1, 1.1, 1.2, 1.35, 1.5, 1.75, 2]

    static func next(_ now: Double, _ step: Int) -> Double {
        let at = steps.indices.min { abs(steps[$0] - now) < abs(steps[$1] - now) } ?? 2
        return steps[max(0, min(steps.count - 1, at + step))]
    }
}
