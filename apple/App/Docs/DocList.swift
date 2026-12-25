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
                if showsExcerpt, !card.lead.isEmpty {
                    Text(card.lead).themed(.ui, 13, .ink3).lineLimit(1)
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
        .padding(.horizontal, 6)
        .contentShape(.rect)
        .pointerHover(cornerRadius: min(skin.shape.radius, 7), wash: skin.color(.wash).opacity(0.65))
    }
}

/// 列表那一栏里的一篇，题目下面有两行开头。
private struct DocCell: View {
    let card: DocCard
    let isOn: Bool
    var isHovered = false
    @Environment(\.skin) private var skin

    var body: some View {
        VStack(alignment: .leading, spacing: 4) {
            HStack(alignment: .firstTextBaseline) {
                Text(card.name).themed(.text, skin.type.rowSize, weight: 600, isOn ? .washInk : .ink).lineLimit(1)
                Spacer(minLength: 8)
                Text(card.modified.short).font(skin.digits(12.5)).foregroundStyle(skin.color(isOn ? .washInk : .ink3)).layoutPriority(1)
            }
            Text(card.lead.isEmpty ? " " : card.lead).themed(.ui, 13.5, isOn ? .washInk : .ink2).lineLimit(2, reservesSpace: false)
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
    @State private var displayedCards: [DocCard] = []
    @State private var hoveredId: DocID?

    #if os(macOS)
    private static let insets = EdgeInsets(top: 4, leading: 12, bottom: 4, trailing: 10)
    #else
    private static let insets = EdgeInsets(top: 4, leading: 20, bottom: 4, trailing: 18)
    #endif

    private var cards: [DocCard] { tagged ?? model.docs(in: section) }

    private var isTag: Bool { if case .tag = section { true } else { false } }

    /// 拖进来的文档放到哪里。
    private var goal: (place: Place.ID, folder: String)? {
        switch section {
        case .book, .place: model.room(in: section)
        default: nil
        }
    }

    private var bookInSection: Book? {
        if case let .book(id) = section { return model.book(id) }
        return nil
    }

    var body: some View {
        List {
            ForEach(displayedCards) { card in
                Button { model.show(card.id) } label: { DocCell(card: card, isOn: model.doc == card.id, isHovered: hoveredId == card.id) }
                    .buttonStyle(.plain)
                    .listRowInsets(Self.insets)
                    .listRowBackground(background(card))
                    .ruled(isFirst: card.id == displayedCards.first?.id)
                    .onHover { over in
                        Motion.run(Motion.hover) {
                            if over { hoveredId = card.id } else if hoveredId == card.id { hoveredId = nil }
                        }
                    }
                    .contextMenu { DocMenu(card: card) { renaming = card } }
                    .onDrag {
                        let own = Where(place: card.place, path: card.path)
                        model.store.dragging = [own]
                        return NSItemProvider(object: model.store.link(to: own) as NSString)
                    }
                    .swipeActions {
                        if model.isWritable(card.place) {
                            Button("删除", systemImage: "trash", role: .destructive) { Task { await model.trash(card) } }
                            Button("改名", systemImage: "pencil") { renaming = card }.tint(skin.color(.accent))
                        }
                    }
            }
        }
        .listStyle(.plain)
        .scrollContentBackground(.hidden)
        .background(skin.color(.list).ignoresSafeArea())
        .overlay { if displayedCards.isEmpty, model.isLoaded, !isTag || tagged != nil { ContentUnavailableView("还没有文档", systemImage: "doc.text") } }
        .bringing(into: goal)
        .screenTitle(model.title(of: section))
        .toolbar {
            if let book = bookInSection {
                ToolbarItem(placement: Self.bookBadgePlacement) {
                    HStack(spacing: 8) {
                        Cover(book: book).frame(width: 17)
                        #if os(macOS)
                        Text(book.name).themed(.heading, 15, weight: 600, .heading).lineLimit(1)
                        #endif
                    }
                    .accessibilityHidden(true)
                }
            }
            if case let .place(id) = section, let place = model.place(id), place.origin.isRemote {
                ToolbarItem(placement: .primaryAction) {
                    Button("同步设置", systemImage: "slider.horizontal.3") { model.placing = .settings(place) }
                }
            }
            if model.room(in: section) != nil {
                ToolbarItem(placement: .primaryAction) { Button("新建", systemImage: "plus") { Task { await model.newDoc() } } }
            }
        }
        .renaming($renaming)
        .onChange(of: cards, initial: true) { oldCards, newCards in
            applyRowChanges(from: oldCards, to: newCards)
        }
        .task(id: model.docs) {
            guard case let .tag(name) = section else { return }
            tagged = await model.attempt { try await model.library.docs(tagged: name) } ?? tagged ?? []
        }
    }

    private static var bookBadgePlacement: ToolbarItemPlacement {
        #if os(macOS)
        .navigation
        #else
        .principal
        #endif
    }

    /// 新建、删除、改名、放回时一行一行让位（0.28 秒）；一次变 40 行以上或初次装入时直接到位。
    private func applyRowChanges(from oldCards: [DocCard], to newCards: [DocCard]) {
        if displayedCards.isEmpty || oldCards.isEmpty {
            displayedCards = newCards
            return
        }
        let oldIds = Set(oldCards.map(\.id))
        let newIds = Set(newCards.map(\.id))
        let symDiff = oldIds.symmetricDifference(newIds).count
        let movedOrRenamed = zip(oldCards, newCards).count { $0.id != $1.id || $0.name != $1.name }
        let changedCount = max(symDiff, movedOrRenamed)
        if changedCount > 0 && changedCount < 40 {
            Motion.run(Motion.list) { displayedCards = newCards }
        } else {
            displayedCards = newCards
        }
    }

    @ViewBuilder private func background(_ card: DocCard) -> some View {
        if model.doc == card.id {
            RoundedRectangle(cornerRadius: min(skin.shape.radius, 10)).fill(skin.color(.wash)).padding(.horizontal, 8).padding(.vertical, 1)
        } else if hoveredId == card.id {
            RoundedRectangle(cornerRadius: min(skin.shape.radius, 10)).fill(skin.color(.wash).opacity(0.55)).padding(.horizontal, 8).padding(.vertical, 1)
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
    @Environment(\.openWindow) private var openWindow
    @Environment(\.supportsMultipleWindows) private var hasWindows

    var body: some View {
        if hasWindows {
            Button("在新窗口打开", systemImage: "macwindow.badge.plus") { openWindow(id: "doc", value: card.id) }
            Divider()
        }
        let isMine = model.isWritable(card.place)
        if isMine { Button("改名", systemImage: "pencil", action: rename) }
        if !model.writable.isEmpty { Button("再来一份", systemImage: "plus.square.on.square") { Task { await model.duplicate(card) } } }
        if isMine {
            Menu("移到", systemImage: "folder") {
                ForEach(model.books.filter { $0.place == card.place && $0.id != Book.id(of: card) }) { book in
                    Button(book.name) { Task { await model.move(card.id, into: book) } }
                }
            }
        }
        Button("拷贝双链", systemImage: "link") { Clipboard.put(model.store.link(to: Where(place: card.place, path: card.path))) }
        Button("带走一份…", systemImage: "shippingbox") { Task { await model.handOff([Where(place: card.place, path: card.path)]) } }
        #if os(macOS)
        Button("在访达中显示", systemImage: "folder") { Task { await model.reveal(card.id) } }
        #endif
        if isMine {
            Divider()
            Button("删除", systemImage: "trash", role: .destructive) { Task { await model.trash(card) } }
        }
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

@MainActor
enum Clipboard {
    static func put(_ text: String) {
        #if os(macOS)
        Clip.board.clearContents()
        Clip.board.setString(text, forType: .string)
        #else
        UIPasteboard.general.string = text
        #endif
    }

    #if os(macOS)
    /// 不跟着接力跑到别的设备上，也叫剪贴板软件别记下来。
    static func putSecret(_ text: String) {
        Clip.board.prepareForNewContents(with: .currentHostOnly)
        Clip.board.setString(text, forType: .string)
        Clip.board.setString("", forType: NSPasteboard.PasteboardType("org.nspasteboard.ConcealedType"))
    }
    #endif
}

private struct Bringing: ViewModifier {
    let goal: (place: Place.ID, folder: String)?
    @Environment(AppModel.self) private var model

    func body(content: Content) -> some View {
        if let goal, model.writable.contains(where: { $0.id == goal.place }) {
            content.dropDestination(for: URL.self) { urls, _ in
                let docs = urls.filter(\.isFileURL)
                guard !docs.isEmpty else { return false }
                Task { await model.bring(docs, to: goal.place, folder: goal.folder) }
                return true
            }
        } else {
            content
        }
    }
}

extension View {
    /// 从访达、“文件”里拖来的文档，抄一份放进这个文件夹。
    func bringing(into goal: (place: Place.ID, folder: String)?) -> some View { modifier(Bringing(goal: goal)) }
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
