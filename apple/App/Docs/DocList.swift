import MarkioLibrary
import SwiftUI

/// 一行：题目、开头、什么时候、在哪里。
struct DocRow: View {
    let card: DocCard
    var showsExcerpt = true
    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin

    var body: some View {
        HStack(spacing: 14) {
            VStack(alignment: .leading, spacing: 3) {
                Text(card.name).themed(.text, skin.type.rowSize, weight: 550).lineLimit(1)
                if showsExcerpt, !card.excerpt.isEmpty {
                    Text(card.excerpt).themed(.ui, 13, .ink3).lineLimit(1)
                }
            }
            Spacer(minLength: 0)
            if card.original != nil {
                Text("另一份").font(.caption).foregroundStyle(skin.color(.need))
                    .padding(.horizontal, 6).padding(.vertical, 2)
                    .overlay { RoundedRectangle(cornerRadius: min(skin.shape.radius, 5)).stroke(skin.color(.need), lineWidth: 1) }
            }
            if model.showsPlaces, let place = model.place(card.place) {
                Image(systemName: place.symbol).font(.system(size: 13)).foregroundStyle(skin.color(.ink3)).accessibilityLabel(place.name)
            }
            Text(card.modified.short).font(skin.digits(13)).foregroundStyle(skin.color(.ink3)).lineLimit(1)
        }
        .padding(.vertical, showsExcerpt ? 10 : 13)
        .contentShape(.rect)
    }
}

/// 列表那一栏里的一篇，题目下面有两行开头。
private struct DocCell: View {
    let card: DocCard
    let isOn: Bool
    @Environment(\.skin) private var skin

    var body: some View {
        VStack(alignment: .leading, spacing: 4) {
            HStack(alignment: .firstTextBaseline) {
                Text(card.name).themed(.text, skin.type.rowSize, weight: 600, isOn ? .washInk : .ink).lineLimit(1)
                Spacer(minLength: 8)
                Text(card.modified.short).font(skin.digits(12.5)).foregroundStyle(skin.color(isOn ? .washInk : .ink3)).layoutPriority(1)
            }
            Text(card.excerpt.isEmpty ? " " : card.excerpt).themed(.ui, 13.5, isOn ? .washInk : .ink2).lineLimit(2, reservesSpace: false)
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .padding(.vertical, 6)
        .contentShape(.rect)
    }
}

struct DocList: View {
    let section: AppModel.Section
    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin
    @State private var tagged: [DocCard]?
    @State private var renaming: DocCard?

    #if os(macOS)
    private static let insets = EdgeInsets(top: 4, leading: 12, bottom: 4, trailing: 10)
    #else
    private static let insets = EdgeInsets(top: 4, leading: 20, bottom: 4, trailing: 18)
    #endif

    private var cards: [DocCard] { tagged ?? model.docs(in: section) }

    private var title: String {
        switch section {
        case let .book(id): model.book(id)?.name ?? ""
        case let .place(id): model.place(id)?.name ?? ""
        case let .tag(name): "#" + name
        default: "文档"
        }
    }

    var body: some View {
        List {
            ForEach(cards) { card in
                Button { model.show(card.id) } label: { DocCell(card: card, isOn: model.doc == card.id) }
                    .buttonStyle(.plain)
                    .listRowInsets(Self.insets)
                    .listRowBackground(background(card))
                    .ruled(isFirst: card.id == cards.first?.id)
                    .contextMenu { DocMenu(card: card) { renaming = card } }
                    .swipeActions {
                        Button("删除", systemImage: "trash", role: .destructive) { Task { await model.trash(card) } }
                        Button("改名", systemImage: "pencil") { renaming = card }.tint(skin.color(.accent))
                    }
            }
        }
        .listStyle(.plain)
        .scrollContentBackground(.hidden)
        .background(skin.color(.list).ignoresSafeArea())
        .overlay { if cards.isEmpty, model.isLoaded { ContentUnavailableView("还没有文档", systemImage: "doc.text") } }
        .screenTitle(title)
        .toolbar {
            ToolbarItem(placement: .primaryAction) { Button("新建", systemImage: "plus") { Task { await model.newDoc() } } }
        }
        .renaming($renaming)
        .task(id: model.docs) {
            guard case let .tag(name) = section else { return }
            tagged = await model.attempt { try await model.library.docs(tagged: name) } ?? []
        }
    }

    @ViewBuilder private func background(_ card: DocCard) -> some View {
        if model.doc == card.id {
            RoundedRectangle(cornerRadius: min(skin.shape.radius, 10)).fill(skin.color(.wash)).padding(.horizontal, 8).padding(.vertical, 1)
        } else {
            Color.clear
        }
    }
}

/// 长按、右键能做的事。
struct DocMenu: View {
    let card: DocCard
    let rename: () -> Void
    @Environment(AppModel.self) private var model

    var body: some View {
        Button("改名", systemImage: "pencil", action: rename)
        Menu("移到", systemImage: "folder") {
            ForEach(model.books.filter { $0.place == card.place && $0.id != Book.id(of: card) }) { book in
                Button(book.name) {
                    let file = card.path.split(separator: "/").last.map(String.init) ?? card.path
                    Task { await model.move(card, to: book.folder.isEmpty ? file : book.folder + "/" + file) }
                }
            }
        }
        Divider()
        Button("删除", systemImage: "trash", role: .destructive) { Task { await model.trash(card) } }
    }
}

private struct Renaming: ViewModifier {
    @Binding var card: DocCard?
    @State private var name = ""
    @Environment(AppModel.self) private var model

    func body(content: Content) -> some View {
        content
            .alert("改名", isPresented: .init { card != nil } set: { if !$0 { card = nil } }, presenting: card) { card in
                TextField("名字", text: $name)
                Button("取消", role: .cancel) {}
                Button("改名") { Task { await model.rename(card, to: name) } }
            }
            .onChange(of: card) {
                guard let file = card?.path.split(separator: "/").last else { return }
                name = file.hasSuffix(".md") ? String(file.dropLast(3)) : String(file)
            }
    }
}

extension View {
    func renaming(_ card: Binding<DocCard?>) -> some View { modifier(Renaming(card: card)) }
}

/// 行和行之间画线的主题，线只画在两行中间，第一行上头没有。
private struct Ruled: ViewModifier {
    let isFirst: Bool
    @Environment(\.skin) private var skin

    func body(content: Content) -> some View {
        content.listRowSeparatorTint(skin.color(.line)).listRowSeparator(isFirst ? .hidden : .automatic, edges: .top)
    }
}

extension View {
    func ruled(isFirst: Bool) -> some View { modifier(Ruled(isFirst: isFirst)) }
}
