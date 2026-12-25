import MarkioText
import SwiftUI

struct FormatItem: Identifiable {
    let name: String
    let symbol: String
    let key: TextKey
    var shortcut: KeyboardShortcut?
    /// 拼音、英文怎么找得到它。
    var aliases: [String] = []
    var extra: Extra?
    var id: String { name }

    static let heading = [
        FormatItem(name: "正文", symbol: "text.alignleft", key: .body, shortcut: .init("0", modifiers: [.command, .option])),
        FormatItem(name: "大标题", symbol: "textformat.size.larger", key: .heading(level: 1), shortcut: .init("1", modifiers: [.command, .option]), aliases: ["h1", "title"]),
        FormatItem(name: "标题", symbol: "textformat.size", key: .heading(level: 2), shortcut: .init("2", modifiers: [.command, .option]), aliases: ["h2", "heading"]),
        FormatItem(name: "小标题", symbol: "textformat.size.smaller", key: .heading(level: 3), shortcut: .init("3", modifiers: [.command, .option]), aliases: ["h3"]),
        FormatItem(name: "四级标题", symbol: "4.square", key: .heading(level: 4), shortcut: .init("4", modifiers: [.command, .option]), aliases: ["h4"]),
        FormatItem(name: "五级标题", symbol: "5.square", key: .heading(level: 5), shortcut: .init("5", modifiers: [.command, .option]), aliases: ["h5"]),
        FormatItem(name: "六级标题", symbol: "6.square", key: .heading(level: 6), shortcut: .init("6", modifiers: [.command, .option]), aliases: ["h6"]),
    ]
    static let words = [
        FormatItem(name: "加粗", symbol: "bold", key: .strong, shortcut: .init("b")),
        FormatItem(name: "强调", symbol: "italic", key: .emphasis, shortcut: .init("i")),
        FormatItem(name: "划重点", symbol: "highlighter", key: .highlight, shortcut: .init("h", modifiers: [.command, .shift])),
        FormatItem(name: "删除线", symbol: "strikethrough", key: .strike, shortcut: .init("x", modifiers: [.command, .shift])),
        FormatItem(name: "代码", symbol: "chevron.left.forwardslash.chevron.right", key: .code, shortcut: .init("e", modifiers: [.command, .option])),
        FormatItem(name: "链接", symbol: "link", key: .link, shortcut: .init("k", modifiers: [.command, .option])),
        FormatItem(name: "下划线", symbol: "underline", key: .body, shortcut: .init("u"), aliases: ["underline"], extra: .underline),
    ]
    static let blocks = [
        FormatItem(name: "列表", symbol: "list.bullet", key: .dots, shortcut: .init("8", modifiers: [.command, .shift]), aliases: ["list", "ul"]),
        FormatItem(name: "编号", symbol: "list.number", key: .numbers, shortcut: .init("7", modifiers: [.command, .shift]), aliases: ["ol", "number"]),
        FormatItem(name: "待办", symbol: "checklist", key: .tasks, shortcut: .init("9", modifiers: [.command, .shift]), aliases: ["todo", "task"]),
        FormatItem(name: "引用", symbol: "text.quote", key: .quote, shortcut: .init("'", modifiers: [.command, .shift]), aliases: ["quote"]),
    ]
    static let inserts = [
        FormatItem(name: "表格", symbol: "tablecells", key: .open(block: "|  |  |\n| --- | --- |\n|  |  |", caret: 2), shortcut: .init("t", modifiers: [.command, .option]), aliases: ["table"]),
        FormatItem(name: "代码块", symbol: "curlybraces", key: .open(block: "```\n\n```", caret: 3), shortcut: .init("c", modifiers: [.command, .shift]), aliases: ["code"]),
        FormatItem(name: "公式", symbol: "function", key: .open(block: "$$\n\n$$", caret: 3), shortcut: .init("m", modifiers: [.command, .shift]), aliases: ["math", "formula"]),
        FormatItem(name: "图表", symbol: "point.3.connected.trianglepath.dotted", key: .open(block: "```mermaid\nflowchart LR\n  A[开始] --> B[结束]\n```", caret: 28), aliases: ["mermaid", "chart", "diagram"]),
        FormatItem(name: "提示块", symbol: "lightbulb", key: .open(block: "> [!tip] \n> ", caret: 12), aliases: ["callout", "tip", "note"]),
        FormatItem(name: "查询", symbol: "sparkle.magnifyingglass", key: .open(block: "```查询\n表\n```", caret: 6), aliases: ["query", "chaxun"], extra: .queryBuilder),
        FormatItem(name: "分隔线", symbol: "minus", key: .insert(block: "---"), shortcut: .init("-", modifiers: [.command, .shift]), aliases: ["hr", "line", "divider"]),
    ]
    static let menu = heading + words + blocks

    /// 不是一段文字，要另外去挑、去画或弹构造器的。
    enum Extra { case picture, ink, underline, queryBuilder }

    /// 行首打 `/` 时列出来的。
    static let commands: [FormatItem] = {
        var extras = [FormatItem(name: "图片", symbol: "photo", key: .body, aliases: ["image", "picture"], extra: .picture)]
        #if os(iOS)
        extras.append(FormatItem(name: "手写", symbol: "pencil.and.scribble", key: .body, aliases: ["ink", "draw"], extra: .ink))
        #endif
        return Array(heading.dropFirst()) + blocks + extras + inserts
    }()
}

#if os(macOS)
/// 顶栏里的格式图标，放得下几个放几个，剩下的收进最后的菜单。
struct FormatTools: ToolbarContent {
    let editor: Editor
    let room: CGFloat
    let addPicture: () -> Void

    private static let items = FormatItem.words + FormatItem.blocks + FormatItem.inserts

    var body: some ToolbarContent {
        let fits = max(0, min(Self.items.count, Int((room - 620) / 36.5)))
        ToolbarItemGroup(placement: .automatic) {
            Menu("标题", systemImage: "textformat.size") { ForEach(FormatItem.heading) { button($0) } }.menuIndicator(.hidden).help("标题").disabled(isOff)
            ForEach(Self.items.prefix(fits)) { item in
                if item.name == "表格" {
                    Button(item.name, systemImage: item.symbol) { editor.showsTableGrid = true }
                        .help(item.name).disabled(isOff)
                } else {
                    button(item)
                }
            }
            Menu("更多格式", systemImage: "chevron.right.2") {
                ForEach(Self.items.dropFirst(fits)) { button($0) }
                Button("图片", systemImage: "photo", action: addPicture)
            }
            .menuIndicator(.hidden).help("更多格式").disabled(isOff)
        }
    }

    private var isOff: Bool { editor.isLocked || !editor.isDoc }
    private func button(_ item: FormatItem) -> some View { Button(item.name, systemImage: item.symbol) { editor.tap(item) }.help(item.name).disabled(isOff) }
}
#endif

#if os(iOS)
/// 写字时浮在键盘上面的一条，常用的不用切键盘；光标在表格里时切换成表格操作条。
struct FormatBar: View {
    let editor: Editor
    let addPicture: () -> Void
    let addInk: () -> Void
    @Environment(\.skin) private var skin
    @State private var showsTableGrid = false

    var body: some View {
        let _ = editor.caret
        if !editor.isCoding, editor.currentTableLocation() != nil {
            TableActionStrip(editor: editor)
        } else {
            ScrollView(.horizontal) {
                HStack(spacing: 2) {
                    Menu {
                        ForEach(FormatItem.heading) { item in button(item) }
                    } label: {
                        HStack(spacing: 3) {
                            Image(systemName: "textformat.size").font(.system(size: 15, weight: .semibold))
                            Image(systemName: "chevron.up.chevron.down").font(.system(size: 9, weight: .bold)).foregroundStyle(skin.color(.ink2))
                        }
                        .padding(.horizontal, 11)
                        .frame(height: 34)
                        .background(skin.color(.sunk), in: .capsule)
                        .accessibilityLabel("标题")
                    }
                    .padding(.leading, 2)
                    .padding(.trailing, 4)

                    ForEach(FormatItem.words.prefix(3)) { button($0) }
                    button(FormatItem.words[6])
                    Divider().frame(height: 18).padding(.horizontal, 3)
                    ForEach(FormatItem.blocks) { button($0) }
                    Divider().frame(height: 18).padding(.horizontal, 3)
                    Button(action: addPicture) { icon("photo", "图片") }
                    Button(action: addInk) { icon("pencil.and.scribble", "手写") }
                    button(FormatItem.words[5])
                    button(FormatItem.words[4])
                    button(FormatItem.words[3])
                    ForEach(FormatItem.inserts) { item in
                        if item.name == "表格" {
                            Button { showsTableGrid = true } label: { icon(item.symbol, item.name) }
                                .popover(isPresented: $showsTableGrid) {
                                    TableGridPicker { r, c in
                                        showsTableGrid = false
                                        editor.insertNewTable(rows: r, columns: c)
                                    }
                                }
                        } else {
                            button(item)
                        }
                    }
                    Divider().frame(height: 18).padding(.horizontal, 3)
                    Button { editor.undoManager.undo() } label: { smallIcon("arrow.uturn.backward", "撤销") }.disabled(!editor.canUndo)
                    Button { editor.undoManager.redo() } label: { smallIcon("arrow.uturn.forward", "重做") }.disabled(!editor.canRedo)
                }
                .padding(.horizontal, 6)
            }
            .scrollIndicators(.hidden)
            .foregroundStyle(skin.color(.ink))
            .frame(height: 48)
            .floating(in: .capsule, skin: skin)
            .padding(.horizontal, 12)
            .padding(.bottom, 8)
        }
    }

    private func button(_ item: FormatItem) -> some View {
        Button { editor.tap(item) } label: { icon(item.symbol, item.name) }
    }

    private func icon(_ symbol: String, _ name: String) -> some View {
        Image(systemName: symbol).font(.system(size: 16.5, weight: .medium)).frame(width: 40, height: 44).contentShape(.rect).accessibilityLabel(name)
    }

    private func smallIcon(_ symbol: String, _ name: String) -> some View {
        Image(systemName: symbol).font(.system(size: 14, weight: .regular)).foregroundStyle(skin.color(.ink2)).frame(width: 34, height: 44).contentShape(.rect).accessibilityLabel(name)
    }
}
#endif

extension View {
    /// 浮在纸上的东西：新系统用液态玻璃，旧系统用磨砂。
    @ViewBuilder
    func floating(in shape: some Shape, skin: Skin) -> some View {
        if #available(iOS 26, macOS 26, *) {
            glassEffect(.regular.interactive(), in: shape)
        } else {
            background(.regularMaterial, in: shape).overlay { shape.stroke(skin.color(.line), lineWidth: 0.5) }
        }
    }
}
