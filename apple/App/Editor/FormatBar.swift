import MarkioText
import SwiftUI

struct FormatItem: Identifiable {
    let name: String
    let symbol: String
    let key: TextKey
    var shortcut: KeyboardShortcut?
    var id: String { name }

    static let heading = [
        FormatItem(name: "正文", symbol: "text.alignleft", key: .body, shortcut: .init("0", modifiers: [.command, .option])),
        FormatItem(name: "大标题", symbol: "textformat.size.larger", key: .heading(level: 1), shortcut: .init("1", modifiers: [.command, .option])),
        FormatItem(name: "标题", symbol: "textformat.size", key: .heading(level: 2), shortcut: .init("2", modifiers: [.command, .option])),
        FormatItem(name: "小标题", symbol: "textformat.size.smaller", key: .heading(level: 3), shortcut: .init("3", modifiers: [.command, .option])),
    ]
    static let words = [
        FormatItem(name: "加粗", symbol: "bold", key: .strong, shortcut: .init("b")),
        FormatItem(name: "强调", symbol: "italic", key: .emphasis, shortcut: .init("i")),
        FormatItem(name: "划重点", symbol: "highlighter", key: .highlight, shortcut: .init("h", modifiers: [.command, .shift])),
        FormatItem(name: "删除线", symbol: "strikethrough", key: .strike, shortcut: .init("x", modifiers: [.command, .shift])),
        FormatItem(name: "代码", symbol: "chevron.left.forwardslash.chevron.right", key: .code, shortcut: .init("e")),
        FormatItem(name: "链接", symbol: "link", key: .link, shortcut: .init("l", modifiers: [.command, .shift])),
    ]
    static let blocks = [
        FormatItem(name: "列表", symbol: "list.bullet", key: .dots, shortcut: .init("8", modifiers: [.command, .shift])),
        FormatItem(name: "编号", symbol: "list.number", key: .numbers, shortcut: .init("7", modifiers: [.command, .shift])),
        FormatItem(name: "待办", symbol: "checklist", key: .tasks, shortcut: .init("9", modifiers: [.command, .shift])),
        FormatItem(name: "引用", symbol: "text.quote", key: .quote, shortcut: .init("'", modifiers: [.command, .shift])),
    ]
    static let menu = heading + words + blocks

    static let table = "| 　 | 　 |\n| --- | --- |\n| 　 | 　 |"
}

#if os(iOS)
/// 写字时浮在键盘上面的一条，常用的不用切键盘。
struct FormatBar: View {
    let editor: Editor
    let addPicture: () -> Void
    let addInk: () -> Void
    @Environment(\.skin) private var skin

    var body: some View {
        ScrollView(.horizontal) {
            HStack(spacing: 2) {
                Menu {
                    ForEach(FormatItem.heading) { item in button(item) }
                } label: { icon("textformat.size", "标题") }
                ForEach(FormatItem.words.prefix(3)) { button($0) }
                ForEach(FormatItem.blocks) { button($0) }
                Button(action: addPicture) { icon("photo", "图片") }
                Button(action: addInk) { icon("pencil.and.scribble", "手写") }
                button(FormatItem.words[5])
                button(FormatItem.words[4])
                button(FormatItem.words[3])
                Button { editor.press(.insert(block: FormatItem.table)) } label: { icon("tablecells", "表格") }
                Button { editor.undoManager.undo() } label: { icon("arrow.uturn.backward", "撤销") }.disabled(!editor.canUndo)
                Button { editor.undoManager.redo() } label: { icon("arrow.uturn.forward", "重做") }.disabled(!editor.canRedo)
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

    private func button(_ item: FormatItem) -> some View {
        Button { editor.press(item.key) } label: { icon(item.symbol, item.name) }
    }

    private func icon(_ symbol: String, _ name: String) -> some View {
        Image(systemName: symbol).font(.system(size: 17, weight: .medium)).frame(width: 44, height: 44).contentShape(.rect).accessibilityLabel(name)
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

/// 打了 `[[`，接着写的字像哪一篇，点一下就连过去。
struct LinkSuggest: View {
    let editor: Editor
    let words: String
    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin

    var body: some View {
        let cards = model.docs.lazy.filter { $0.id != editor.doc && $0.original == nil && (words.isEmpty || $0.name.localizedStandardContains(words)) }.prefix(12)
        if !cards.isEmpty {
            ScrollView(.horizontal) {
                HStack(spacing: 4) {
                    ForEach(Array(cards)) { card in
                        Button { editor.link(to: card) } label: {
                            Text(card.name).themed(.ui, 15, weight: 500).lineLimit(1).padding(.horizontal, 14).frame(height: 40).contentShape(.rect)
                        }
                    }
                }
                .padding(.horizontal, 6)
            }
            .scrollIndicators(.hidden)
            .buttonStyle(.plain)
            .floating(in: .capsule, skin: skin)
            .padding(.horizontal, 12)
            .padding(.bottom, 6)
        }
    }
}
