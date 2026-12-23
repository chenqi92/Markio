import MarkioLibrary
import SwiftUI

struct SearchScreen: View {
    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin
    @State private var words = ""
    @State private var found: [Found]?
    @State private var isSearching = true

    var body: some View {
        List {
            if let found {
                ForEach(found) { hit in
                    Button { model.show(hit.card.id, at: hit.range) } label: { FoundRow(found: hit) }
                        .buttonStyle(.plain)
                        .listRowBackground(Color.clear)
                        .ruled(isFirst: hit.id == found.first?.id)
                }
            } else {
                if !model.tags.isEmpty { Tags().listRowBackground(Color.clear).listRowSeparator(.hidden).listRowInsets(EdgeInsets()) }
                let recent = model.docs.filter { $0.opened != nil }.prefix(12)
                ForEach(recent) { card in
                    Button { model.show(card.id) } label: { DocRow(card: card, showsExcerpt: false) }
                        .buttonStyle(.plain)
                        .listRowBackground(Color.clear)
                        .ruled(isFirst: card.id == recent.first?.id)
                }
            }
        }
        .listStyle(.plain)
        .scrollContentBackground(.hidden)
        .background(skin.color(.list).ignoresSafeArea())
        .overlay { if found?.isEmpty == true { ContentUnavailableView.search(text: words) } }
        .screenTitle("搜索")
        .searchable(text: $words, isPresented: $isSearching, prompt: "搜索全部来源")
        .task(id: words) {
            let words = words.trimmingCharacters(in: .whitespacesAndNewlines)
            guard !words.isEmpty else { return found = nil }
            try? await Task.sleep(for: .milliseconds(120))
            guard !Task.isCancelled else { return }
            let hits = await model.attempt { try await model.library.search(words) }
            if !Task.isCancelled { found = hits ?? [] }
        }
    }
}

/// 手机上没有侧栏，标签在这里。
private struct Tags: View {
    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin

    var body: some View {
        ScrollView(.horizontal) {
            HStack(spacing: 8) {
                ForEach(model.tags.prefix(30)) { tag in
                    Button { model.section = .tag(tag.name) } label: {
                        Text("#" + tag.name).themed(.ui, 14.5, weight: 500, .ink2)
                            .padding(.horizontal, 13).frame(minHeight: 36)
                            .background(skin.color(.sunk), in: .rect(cornerRadius: min(skin.shape.radius, 18)))
                            .frame(minHeight: 44).contentShape(.rect)
                    }
                    .buttonStyle(.plain)
                    .accessibilityLabel("标签 \(tag.name)，\(tag.count) 篇")
                }
            }
            .padding(.horizontal, 20)
        }
        .scrollIndicators(.hidden)
    }
}

/// 找到的一处，命中的字垫着荧光。
struct FoundRow: View {
    let found: Found
    @Environment(\.skin) private var skin

    var body: some View {
        VStack(alignment: .leading, spacing: 4) {
            // 命中的就是标题时，标在标题上，底下换成开头几句。
            let isTitle = found.snippet == found.card.name, below = isTitle ? AttributedString(found.card.lead) : marked
            Text(isTitle ? marked : AttributedString(found.card.name)).themed(.text, skin.type.rowSize, weight: 600).lineLimit(1)
            if !below.characters.isEmpty { Text(below).themed(.ui, 14, .ink2).lineLimit(isTitle ? 2 : 3).lineSpacing(3) }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .padding(.vertical, 6)
        .contentShape(.rect)
    }

    private var marked: AttributedString {
        var text = AttributedString(found.snippet)
        for mark in found.marks {
            guard let range = Range(NSRange(mark), in: text) else { continue }
            text[range].backgroundColor = skin.color(.mark)
            text[range].foregroundColor = skin.color(.ink)
        }
        return text
    }
}

struct TodoScreen: View {
    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin
    @State private var todos: [Todo]?

    #if os(macOS)
    private static let box: CGFloat = 16, reach: CGFloat = 32
    /// 电脑上的列表自己先缩进 8。
    private static let lead: CGFloat = 12
    #else
    private static let box: CGFloat = 20, reach: CGFloat = 44
    private static let lead: CGFloat = 20
    #endif

    private var groups: [(card: DocCard, todos: [Todo])] {
        var order: [DocCard] = [], groups: [DocID: [Todo]] = [:]
        for todo in todos ?? [] {
            if groups[todo.card.id] == nil { order.append(todo.card) }
            groups[todo.card.id, default: []].append(todo)
        }
        return order.map { ($0, groups[$0.id] ?? []) }
    }

    var body: some View {
        List {
            ForEach(groups, id: \.card.id) { group in
                Section {
                    ForEach(group.todos) { todo in
                        row(todo).ruled(isFirst: todo.id == group.todos.first?.id)
                            .listRowSeparator(todo.id == group.todos.last?.id ? .hidden : .automatic, edges: .bottom)
                    }
                } header: {
                    Text(group.card.name).themed(.ui, 13, weight: 500, .ink2)
                        #if os(macOS)
                        .padding(.leading, Self.lead)
                        #endif
                }
            }
        }
        .listStyle(.plain)
        .scrollContentBackground(.hidden)
        .background(skin.color(.list).ignoresSafeArea())
        .overlay { if todos?.isEmpty == true { ContentUnavailableView("没有没做完的事", systemImage: "checkmark.circle") } }
        .screenTitle("待办")
        .task(id: model.docs) { todos = await model.attempt { try await model.library.todos() } ?? [] }
    }

    private func row(_ todo: Todo) -> some View {
        // 方框画得小，点得着的地方大。
        HStack(alignment: .top, spacing: 0) {
            Button { Task { await finish(todo) } } label: {
                RoundedRectangle(cornerRadius: min(skin.shape.radius, 5)).strokeBorder(skin.color(model.isWritable(todo.card.place) ? .edge : .line), lineWidth: 1.6)
                    .frame(width: Self.box, height: Self.box).frame(width: Self.reach, height: Self.reach).contentShape(.rect)
            }
            .disabled(!model.isWritable(todo.card.place))
            .accessibilityLabel("做完了：\(todo.text)")
            Button { model.show(todo.card.id, at: todo.mark..<todo.mark) } label: {
                Text(todo.text).themed(.text, skin.type.rowSize)
                    .frame(maxWidth: .infinity, minHeight: Self.box, alignment: .leading)
                    .padding(.vertical, (Self.reach - Self.box) / 2).contentShape(.rect)
            }
        }
        .buttonStyle(.plain)
        .listRowInsets(EdgeInsets(top: 0, leading: Self.lead - (Self.reach - Self.box) / 2, bottom: 0, trailing: 20))
        .listRowBackground(Color.clear)
    }

    /// 只改方括号里那一个字。文档在这期间变过，就不动它，重新取一遍。
    private func finish(_ todo: Todo) async {
        await model.attempt {
            let opened = try await model.library.open(todo.card.id)
            let text = NSMutableString(string: opened.text)
            if todo.mark > 0, todo.mark + 1 < text.length, text.substring(with: NSRange(location: todo.mark - 1, length: 3)) == "[ ]" {
                text.replaceCharacters(in: NSRange(location: todo.mark, length: 1), with: "x")
                _ = try await model.library.save(todo.card.id, text: text as String, from: opened.version)
                // 旁边也许正开着这一篇。
                model.store.wrote(todo.card.id, by: nil)
            }
            try await model.refresh()
        }
    }
}
