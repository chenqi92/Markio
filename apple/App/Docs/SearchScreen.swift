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
                        .listRowSeparatorTint(skin.color(.line))
                }
            } else {
                ForEach(model.docs.filter { $0.opened != nil }.prefix(12)) { card in
                    Button { model.show(card.id) } label: { DocRow(card: card, showsExcerpt: false) }
                        .buttonStyle(.plain)
                        .listRowBackground(Color.clear)
                        .listRowSeparatorTint(skin.color(.line))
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

/// 找到的一处，命中的字垫着荧光。
struct FoundRow: View {
    let found: Found
    @Environment(\.skin) private var skin

    var body: some View {
        VStack(alignment: .leading, spacing: 4) {
            Text(found.card.name).themed(.text, skin.type.rowSize, weight: 600).lineLimit(1)
            if !found.snippet.isEmpty { Text(marked).themed(.ui, 14, .ink2).lineLimit(3).lineSpacing(3) }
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
                    ForEach(group.todos) { todo in row(todo) }
                } header: {
                    Text(group.card.name).themed(.ui, 13, weight: 500, .ink2)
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
        HStack(alignment: .firstTextBaseline, spacing: 12) {
            Button("做完了", systemImage: "square") { Task { await finish(todo) } }
                .labelStyle(.iconOnly).foregroundStyle(skin.color(.edge))
            Button { model.show(todo.card.id, at: todo.mark..<todo.mark) } label: {
                Text(todo.text).themed(.text, skin.type.rowSize).frame(maxWidth: .infinity, alignment: .leading).contentShape(.rect)
            }
        }
        .buttonStyle(.plain)
        .padding(.vertical, 4)
        .listRowBackground(Color.clear)
        .listRowSeparatorTint(skin.color(.line))
    }

    /// 只改方括号里那一个字。文档在这期间变过，就不动它，重新取一遍。
    private func finish(_ todo: Todo) async {
        await model.attempt {
            let opened = try await model.library.open(todo.card.id)
            let text = NSMutableString(string: opened.text)
            if todo.mark > 0, todo.mark + 1 < text.length, text.substring(with: NSRange(location: todo.mark - 1, length: 3)) == "[ ]" {
                text.replaceCharacters(in: NSRange(location: todo.mark, length: 1), with: "x")
                _ = try await model.library.save(todo.card.id, text: text as String, from: opened.version)
            }
            try await model.refresh()
        }
    }
}
