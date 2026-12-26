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
                HStack(spacing: 6) {
                    if card.isPinned {
                        Image(systemName: "pin.fill").font(.system(size: 10.5)).foregroundStyle(skin.color(.accent)).accessibilityLabel("已置顶")
                    }
                    DocColorDot(color: card.color)
                    Text(card.name).themed(.text, skin.type.rowSize, weight: 550).lineLimit(1)
                }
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
            HStack(alignment: .firstTextBaseline, spacing: 6) {
                if card.isPinned {
                    Image(systemName: "pin.fill").font(.system(size: 10.5)).foregroundStyle(skin.color(isOn ? .washInk : .accent)).accessibilityLabel("已置顶")
                }
                DocColorDot(color: card.color)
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

extension BookSortMode {
    var menuLabel: String {
        switch self {
        case .custom: "自己排"
        case .recent: "最近"
        case .name: "名字"
        }
    }
}

struct DocList: View {
    let section: AppModel.Section
    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin
    @AppStorage("bookSortMode") private var bookSort = BookSortMode.custom
    @State private var tagged: [DocCard]?
    @State private var renaming: DocCard?
    @State private var displayedCards: [DocCard] = []
    @State private var hoveredId: DocID?
    @State private var collapsedChapters: Set<String> = []
    @State private var isSelecting = false
    @State private var selectedDocs: Set<DocID> = []
    @State private var askingBatchTag = false
    @State private var batchTagInput = ""

    #if os(macOS)
    private static let insets = EdgeInsets(top: 4, leading: 12, bottom: 4, trailing: 10)
    #else
    private static let insets = EdgeInsets(top: 4, leading: 20, bottom: 4, trailing: 18)
    #endif

    private var rawCards: [DocCard] { tagged ?? model.docs(in: section) }

    private var cards: [DocCard] {
        let base = rawCards
        if bookInSection != nil {
            return ChapterOrder.sort(base, mode: bookSort)
        }
        return base.sorted { a, b in
            if a.isPinned != b.isPinned { return a.isPinned }
            return false
        }
    }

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

    private var chapterGroups: [BookChapter]? {
        guard let book = bookInSection else { return nil }
        let groups = ChapterOrder.chapters(of: displayedCards, bookFolder: book.folder, mode: bookSort)
        let hasNamedChapter = groups.contains { !$0.subfolder.isEmpty }
        return hasNamedChapter ? groups : nil
    }

    var body: some View {
        listContent
            .listStyle(.plain)
            .scrollContentBackground(.hidden)
            .background(skin.color(.list).ignoresSafeArea())
            .overlay { if displayedCards.isEmpty, model.isLoaded, !isTag || tagged != nil { ContentUnavailableView("还没有文档", systemImage: "doc.text") } }
            .bringing(into: goal)
            .screenTitle(model.title(of: section))
            .toolbar { listToolbar }
            .alert("一起加标签", isPresented: $askingBatchTag) {
                TextField("标签名", text: $batchTagInput)
                Button("取消", role: .cancel) {}
                Button("加上") {
                    let tag = batchTagInput
                    let ids = selectedDocs
                    (batchTagInput, isSelecting) = ("", false)
                    selectedDocs.removeAll()
                    Task { await model.batchAddTag(tag, to: ids) }
                }
            }
            .renaming($renaming)
            .onChange(of: cards, initial: true) { oldCards, newCards in
                applyRowChanges(from: oldCards, to: newCards)
            }
            .onChange(of: bookSort) { displayedCards = cards }
            .task(id: model.docs) {
                guard case let .tag(name) = section else { return }
                tagged = await model.attempt { try await model.library.docs(tagged: name) } ?? tagged ?? []
            }
    }

    private var listContent: some View {
        let moveAction: ((IndexSet, Int) -> Void)? = canReorderBook ? { moveBookRows(from: $0, to: $1) } : nil
        return List {
            if let chapterGroups {
                ForEach(chapterGroups) { group in
                    chapterSectionView(group)
                }
            } else {
                ForEach(displayedCards) { card in
                    docListRow(card, firstId: displayedCards.first?.id)
                }
                .onMove(perform: moveAction)
            }
        }
    }

    @ViewBuilder
    private func chapterSectionView(_ group: BookChapter) -> some View {
        if group.subfolder.isEmpty {
            ForEach(group.docs) { card in docListRow(card, firstId: group.docs.first?.id) }
        } else {
            let isCollapsed = collapsedChapters.contains(group.id)
            Section {
                if !isCollapsed {
                    ForEach(group.docs) { card in docListRow(card, firstId: group.docs.first?.id) }
                }
            } header: {
                chapterHeaderButton(group: group, isCollapsed: isCollapsed)
            }
        }
    }

    private func chapterHeaderButton(group: BookChapter, isCollapsed: Bool) -> some View {
        Button {
            Motion.run(Motion.quick) {
                if collapsedChapters.remove(group.id) == nil {
                    collapsedChapters.insert(group.id)
                }
            }
        } label: {
            HStack(spacing: 5) {
                Image(systemName: "chevron.right")
                    .font(.system(size: 10, weight: .semibold))
                    .rotationEffect(.degrees(isCollapsed ? 0 : 90))
                Text(group.subfolder).themed(.ui, 12.5, weight: 600, .ink2)
                Spacer()
                Text("\(group.docs.count)").font(skin.digits(11.5)).foregroundStyle(skin.color(.ink3))
            }
        }
        .buttonStyle(.plain)
    }

    @ToolbarContentBuilder
    private var listToolbar: some ToolbarContent {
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
        if case let .place(id) = section, let place = model.place(id) {
            ToolbarItem(placement: .primaryAction) {
                Button("附件", systemImage: "paperclip") { model.attachmentsPlace = place }
            }
            if place.origin.isRemote {
                ToolbarItem(placement: .primaryAction) {
                    Button("同步设置", systemImage: "slider.horizontal.3") { model.placing = .settings(place) }
                }
            }
        }
        if bookInSection != nil {
            ToolbarItem(placement: .primaryAction) {
                Menu("排序", systemImage: "arrow.up.arrow.down") {
                    Picker("排序", selection: $bookSort) {
                        ForEach(BookSortMode.allCases, id: \.self) { Text($0.menuLabel).tag($0) }
                    }
                }
            }
        }
        #if os(iOS)
        if !displayedCards.isEmpty {
            ToolbarItem(placement: .automatic) {
                if isSelecting {
                    HStack(spacing: 8) {
                        ChipButton("加标签", symbol: "tag") { askingBatchTag = true }.disabled(selectedDocs.isEmpty)
                        StrongButton("完成", scale: .compact) {
                            isSelecting = false
                            selectedDocs.removeAll()
                        }
                    }
                } else {
                    Button("多选", systemImage: "checkmark.circle") {
                        isSelecting = true
                        selectedDocs.removeAll()
                    }
                    .controlSize(.small)
                }
            }
        }
        #endif
        if model.room(in: section) != nil {
            ToolbarItem(placement: .primaryAction) {
                Button {
                    Task { await model.newDoc() }
                } label: {
                    Label("新建", systemImage: "plus")
                }
                .buttonStyle(.borderedProminent)
                .tint(skin.color(.accent))
                .accessibilityLabel("新建")
            }
        }
    }

    private var canReorderBook: Bool {
        guard let book = bookInSection, bookSort == .custom else { return false }
        return model.isWritable(book.place)
    }

    private func moveBookRows(from source: IndexSet, to destination: Int) {
        guard let fromIdx = source.first, displayedCards.indices.contains(fromIdx) else { return }
        let movedCard = displayedCards[fromIdx]
        let targetIdx = destination > fromIdx ? max(0, destination - 1) : destination
        let snapshot = displayedCards
        Task { await model.applyBookReorder(current: snapshot, movedId: movedCard.id, toIndex: targetIdx) }
    }

    @ViewBuilder
    private func docListRow(_ card: DocCard, firstId: DocID?) -> some View {
        HStack(spacing: 6) {
            Button {
                if isSelecting {
                    if selectedDocs.remove(card.id) == nil { selectedDocs.insert(card.id) }
                } else {
                    model.show(card.id)
                }
            } label: {
                HStack(spacing: 10) {
                    if isSelecting {
                        Image(systemName: selectedDocs.contains(card.id) ? "checkmark.circle.fill" : "circle")
                            .foregroundStyle(skin.color(selectedDocs.contains(card.id) ? .accent : .ink3))
                    }
                    DocCell(card: card, isOn: model.doc == card.id, isHovered: hoveredId == card.id)
                }
            }
            .buttonStyle(.plain)

            #if os(macOS)
            if hoveredId == card.id, !isSelecting {
                Menu {
                    DocMenu(card: card) { renaming = card }
                } label: {
                    Image(systemName: "ellipsis")
                        .font(.system(size: 12, weight: .semibold))
                        .foregroundStyle(skin.color(model.doc == card.id ? .washInk : .ink2))
                        .frame(width: 24, height: 24)
                        .contentShape(.rect)
                        .pointerHover(cornerRadius: 5, wash: skin.color(.line).opacity(0.45))
                }
                .menuStyle(.borderlessButton)
                .menuIndicator(.hidden)
                .fixedSize()
                .accessibilityLabel("更多操作")
            }
            #endif
        }
        .listRowInsets(Self.insets)
        .listRowBackground(background(card))
        .ruled(isFirst: card.id == firstId)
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
                Button(card.isPinned ? "取消置顶" : "置顶", systemImage: card.isPinned ? "pin.slash" : "pin") {
                    Task { await model.toggleDocPinned(card) }
                }
            }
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

/// 统一的文档上下文操作菜单（书架最近、文集列表与行尾 `…` 共用）。
struct DocMenu: View {
    let card: DocCard
    let rename: () -> Void
    @Environment(AppModel.self) private var model
    @Environment(\.openWindow) private var openWindow
    @Environment(\.supportsMultipleWindows) private var hasWindows

    private var own: Where { Where(place: card.place, path: card.path) }

    var body: some View {
        Button("打开", systemImage: "doc") { model.show(card.id) }
        if hasWindows {
            Button("在新窗口打开", systemImage: "macwindow.badge.plus") { openWindow(id: "doc", value: card.id) }
        }
        Divider()
        let starred = model.isStarred(own)
        Button(starred ? "不再收藏" : "收藏", systemImage: starred ? "star.slash" : "star") {
            Task { await model.star(own, !starred) }
        }
        let isMine = model.isWritable(card.place)
        if isMine {
            Button(card.isPinned ? "取消置顶" : "置顶", systemImage: card.isPinned ? "pin.slash" : "pin") {
                Task { await model.toggleDocPinned(card) }
            }
            Menu("颜色", systemImage: "circle.fill") {
                Button("无") { Task { await model.setDocColor(card.id, color: nil) } }
                Divider()
                ForEach(DocColor.allCases, id: \.self) { c in
                    Button(c.chineseName) { Task { await model.setDocColor(card.id, color: c) } }
                }
            }
        }
        Divider()
        if card.isDoc {
            Button("拷贝双链", systemImage: "link") { Clipboard.put(model.store.link(to: own)) }
            if !card.isLoose, model.serverSite(for: card.place) != nil {
                Button("公开到网站…", systemImage: "globe") { model.serverNotePublishDoc = card.id }
            }
            Button("发布预览…", systemImage: "paperplane") { model.publishingDoc = card.id }
            Button("这一篇附近的关系图…", systemImage: "point.3.connected.trianglepath.dotted") {
                model.graphScope = .neighborhood(card.id)
            }
        }
        Button("带走一份…", systemImage: "shippingbox") { Task { await model.handOff([own]) } }
        Button("拷贝路径", systemImage: "doc.on.clipboard") { Task { await model.copyPath([own]) } }
        Button("以前的版本", systemImage: "clock.arrow.circlepath") { Task { await model.showHistory(own) } }
        #if os(macOS)
        Button("在访达中显示", systemImage: "folder") { Task { await model.reveal(card.id) } }
        #endif
        if isMine || !model.writable.isEmpty {
            Divider()
            if isMine {
                Button("改名", systemImage: "pencil", action: rename)
                let samePlaceBooks = model.books.filter { $0.place == card.place && $0.id != Book.id(of: card) }
                let otherWritablePlaces = model.writable.filter { $0.id != card.place }
                if !samePlaceBooks.isEmpty || !otherWritablePlaces.isEmpty {
                    Menu("移到", systemImage: "folder") {
                        ForEach(samePlaceBooks) { book in
                            Button(book.name) { Task { await model.move(card.id, into: book) } }
                        }
                        if !samePlaceBooks.isEmpty && !otherWritablePlaces.isEmpty { Divider() }
                        ForEach(otherWritablePlaces) { targetPlace in
                            Button("来源：\(targetPlace.name)") {
                                Task { await model.moveDocToAnotherPlace(card.id, targetPlace: targetPlace.id) }
                            }
                        }
                    }
                }
            }
            if !model.writable.isEmpty {
                Button("再来一份", systemImage: "plus.square.on.square") { Task { await model.duplicate(card) } }
            }
        }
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
