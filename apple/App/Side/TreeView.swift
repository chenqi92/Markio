import MarkioLibrary
import SwiftUI
import UniformTypeIdentifiers

extension UTType {
    /// 应用里自己拖来拖去的文件和文件夹。
    static let markioFiles = UTType(exportedAs: "com.welape.markio.files")
}

/// 最近、收藏和文件树。
struct TreeView: View {
    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin
    @Environment(\.openWindow) private var openWindow
    @Environment(\.supportsMultipleWindows) private var hasWindows
    @AppStorage("treeOrder") private var order = FileTree.Order.name
    @AppStorage("showsExtras") private var showsExtras = false
    @AppStorage("followsDoc") private var followsDoc = true
    @AppStorage("shutParts") private var shut = ""
    @FocusState private var isFocused: Bool
    /// 正拖到哪个文件夹上。
    @State private var hover: Where?
    /// 指针正停在哪一行上。
    @State private var pointerHover: Tree.Row.ID?
    /// 刚打的几个字，停一下就从头来。
    @State private var typed = (words: "", at: Date.distantPast)

    #if os(macOS)
    static let height: CGFloat = 28
    #else
    static let height: CGFloat = 40
    #endif

    private var tree: Tree { model.side.tree }

    var body: some View {
        Rows(items: tree.rows, height: Self.height, goal: tree.goal) { row($0) }
            .background { Color.clear.contentShape(.rect).onDrop(of: [.markioFiles, .fileURL], delegate: drop(on: tree.place.map { Where(place: $0, path: "") })) }
            .contextMenu { TreeBlankMenu(order: $order, showsExtras: $showsExtras, followsDoc: $followsDoc) }
            .focusable(true, interactions: .edit)
            .focused($isFocused)
            .focusEffectDisabled()
            .onKeyPress(phases: [.down, .repeat], action: press)
            .overlay { if tree.rows.isEmpty, model.isLoaded, tree.place.map({ model.store.trees[$0]?.isPartial == false }) ?? true { ContentUnavailableView("还没有文件", systemImage: "folder") } }
            .task { await model.store.showTrees() }
            .onAppear { tree.shut = Set(shut.split(separator: " ").compactMap { Tree.Part(rawValue: String($0)) }) }
            .modifier(FileErrands())
            .onChange(of: isFocused) { model.side.isInTree = isFocused }
            .onDisappear { model.side.isInTree = false }
            .onChange(of: tree.shut) { shut = tree.shut.map(\.rawValue).sorted().joined(separator: " ") }
            .onChange(of: model.doc, initial: true) { follow() }
            .onChange(of: model.store.turn == 0) { follow() }
    }

    /// 换了一篇，树跟过去。正在树里点的不用跟，已经在那里了。
    private func follow() {
        guard followsDoc, let doc = model.doc, let tab = model.tabs[doc], model.place(tab.place) != nil else { return }
        let own = Where(place: tab.place, path: tab.path)
        if tree.lead != .file(own), !(isFocused && model.isBrowsing) { tree.reveal(own) }
    }

    // MARK: 一行

    private func row(_ row: Tree.Row) -> some View {
        TreeRow(
            row: row,
            isOn: tree.picked.contains(row.id),
            isHere: isHere(row),
            isHover: isHover(row),
            isPointerHover: pointerHover == row.id,
            naming: naming(row)
        ) { done(row, $0) }
            .contentShape(.rect)
            .onHover { over in
                Motion.run(Motion.hover) {
                    if over {
                        pointerHover = row.id
                    } else if pointerHover == row.id {
                        pointerHover = nil
                    }
                }
            }
            .onTapGesture { tap(row) }
            .simultaneousGesture(TapGesture(count: 2).onEnded { keep(row) })
            .contextMenu { if naming(row) == nil { menu(row) } }
            .modifier(Dragging(files: targets(row), store: model.store))
            .onDrop(of: [.markioFiles, .fileURL], delegate: drop(on: goal(row)))
    }

    private func isHere(_ row: Tree.Row) -> Bool {
        guard let doc = model.doc, let tab = model.tabs[doc] else { return false }
        switch row {
        case let .recent(one): return one.id == doc
        case let .star(star): return star.place == tab.place && star.path == tab.path
        case let .file(node, place, _, _): return place == tab.place && node.path == tab.path
        default: return false
        }
    }

    private func isHover(_ row: Tree.Row) -> Bool { if case let .file(own) = row.id { own == hover } else { false } }

    @ViewBuilder private func menu(_ row: Tree.Row) -> some View {
        switch row {
        case .head, .fresh: EmptyView()
        case let .recent(one): RecentMenu(one: one)
        case let .place(place, _): FolderMenu(own: Where(place: place.id, path: "")); PlaceMenu(place: place)
        case let .star(star): TreeMenu(files: [Where(place: star.place, path: star.path)])
        case let .file(node, place, _, _): TreeMenu(files: targets(row).isEmpty ? [Where(place: place, path: node.path)] : targets(row))
        }
    }

    /// 右键、拖动管哪几个：点在选中的里面就是全部，不然只管这一个。
    private func targets(_ row: Tree.Row) -> [Where] {
        switch row {
        case let .file(node, place, _, _): tree.picked.contains(row.id) ? tree.files : [Where(place: place, path: node.path)]
        case let .star(star): [Where(place: star.place, path: star.path)]
        case let .recent(one): one.place.map { [Where(place: $0, path: one.path)] } ?? []
        default: []
        }
    }

    // MARK: 点

    private func tap(_ row: Tree.Row) {
        if naming(row) != nil { return }
        isFocused = true
        if case let .head(part) = row { return tree.toggle(part) }
        let keys = Keys.down
        if keys.contains(.command) { return tree.pick(row.id, .toggle) }
        if keys.contains(.shift) { return tree.pick(row.id, .extend) }
        if keys.contains(.option), hasWindows { return tree.pick(row.id) }
        tree.pick(row.id)
        open(row, isPassing: true)
    }

    private func open(_ row: Tree.Row, isPassing: Bool) {
        model.isBrowsing = isPassing
        switch row {
        case .head, .fresh: break
        case let .place(place, _): tree.toggle(Where(place: place.id, path: ""))
        case let .recent(one): model.show(one.id, isPassing: isPassing)
        case let .star(star):
            let own = Where(place: star.place, path: star.path)
            if star.isFolder {
                tree.reveal(own)
                tree.set(own, true)
            } else { Task { await model.open(own, isPassing: isPassing) } }
        case let .file(node, place, _, _): Task { await model.open(Where(place: place, path: node.path), isPassing: isPassing) }
        }
    }

    /// 双击、回车：固定住，接着就能写。按住 Option 双击则另开窗口。
    private func keep(_ row: Tree.Row) {
        switch row {
        case .head, .fresh, .place: return
        case let .file(node, _, _, _) where node.kind == .folder: return
        case let .star(star) where star.isFolder: return
        default:
            if Keys.down.contains(.option), hasWindows {
                openApart(row)
            } else {
                open(row, isPassing: false)
            }
        }
    }

    private func openApart(_ row: Tree.Row) {
        switch row {
        case let .recent(one):
            openWindow(id: "doc", value: one.id)
        case let .star(star) where !star.isFolder:
            Task {
                if let id = await model.docForWindow(Where(place: star.place, path: star.path)) {
                    openWindow(id: "doc", value: id)
                }
            }
        case let .file(node, place, _, _) where node.kind != .folder:
            Task {
                if let id = await model.docForWindow(Where(place: place, path: node.path)) {
                    openWindow(id: "doc", value: id)
                }
            }
        default:
            break
        }
    }

    // MARK: 起名字

    private func naming(_ row: Tree.Row) -> TreeRow.Naming? {
        switch (tree.naming, row) {
        case let (.new(_, isFolder), .fresh): TreeRow.Naming(name: "", isFolder: isFolder)
        case let (.old(own), .file(node, place, _, _)) where own == Where(place: place, path: node.path): TreeRow.Naming(name: node.name, isFolder: node.kind == .folder)
        default: nil
        }
    }

    /// 空的是不起了。
    private func done(_ row: Tree.Row, _ name: String?) {
        guard let naming = tree.naming else { return }
        tree.naming = nil
        isFocused = true
        guard let name else { return }
        Task {
            switch naming {
            case let .old(own): await model.rename(own, to: name)
            case let .new(folder, isFolder): await model.make(name, in: folder, isFolder: isFolder)
            }
        }
    }

    // MARK: 键盘

    private func press(_ key: KeyPress) -> KeyPress.Result {
        guard tree.naming == nil else { return .ignored }
        let isShift = key.modifiers.contains(.shift), isCommand = key.modifiers.contains(.command)
        switch key.key {
        case .upArrow: isCommand ? tree.moveToEnd(false) : tree.move(-1, isExtending: isShift)
        case .downArrow: isCommand ? tree.moveToEnd(true) : tree.move(1, isExtending: isShift)
        case .home: tree.moveToEnd(false)
        case .end: tree.moveToEnd(true)
        case .pageUp: for _ in 0..<15 { tree.move(-1) }
        case .pageDown: for _ in 0..<15 { tree.move(1) }
        case .leftArrow: tree.goOut()
        case .rightArrow: tree.goIn()
        case .return:
            guard let row = tree.leadRow else { return .ignored }
            open(row, isPassing: false)
        case .space:
            guard let row = tree.leadRow else { return .ignored }
            open(row, isPassing: true)
        case KeyEquivalent("\u{F705}"): model.renamePicked()
        case .delete, .deleteForward:
            guard isCommand || key.key == .deleteForward, !tree.files.isEmpty else { return .ignored }
            Task { await model.trash(tree.files) }
        default:
            guard key.modifiers.isDisjoint(with: [.command, .control, .option]), let letter = key.characters.first, letter.isLetter || letter.isNumber else { return .ignored }
            let isSoon = Date.now.timeIntervalSince(typed.at) < 0.8
            typed = ((isSoon ? typed.words : "") + key.characters, .now)
            tree.jump(typed.words)
        }
        return .handled
    }

    // MARK: 拖

    /// 放在这一行上，是放进哪个文件夹。
    private func goal(_ row: Tree.Row) -> Where? {
        switch row {
        case let .place(place, _): Where(place: place.id, path: "")
        case let .file(node, place, _, _): node.kind == .folder ? Where(place: place, path: node.path) : Where(place: place, path: node.path).above
        default: nil
        }
    }

    private func drop(on goal: Where?) -> TreeDrop { TreeDrop(goal: goal, model: model, hover: $hover) }
}

/// 看文件的地方都要的：磁盘上变了跟着变，删文件夹先问，挪到哪里去选。
struct FileErrands: ViewModifier {
    var isOn = true
    @Environment(AppModel.self) private var model
    @AppStorage("treeOrder") private var order = FileTree.Order.name
    @AppStorage("showsExtras") private var showsExtras = false

    private struct Setup: Equatable { var turn: Int, places: [Place], place: Place.ID?, order: FileTree.Order, showsExtras: Bool }

    func body(content: Content) -> some View {
        let tree = model.side.tree
        content
            .onChange(of: Setup(turn: model.store.turn, places: model.places, place: tree.place, order: order, showsExtras: showsExtras), initial: true) {
                (tree.order, tree.showsExtras) = (order, showsExtras)
                tree.use(.init(places: model.places, trees: model.store.trees, stars: model.store.stars, recents: model.store.recents))
            }
            .alert("删除\(model.throwing.count == 1 ? "“\(model.throwing[0].name)”" : "选中的 \(model.throwing.count) 个")？", isPresented: .init { isOn && !model.throwing.isEmpty } set: { if !$0, isOn { model.throwing = [] } }, presenting: model.throwing) { files in
                Button("取消", role: .cancel) {}
                Button("删除", role: .destructive) { Task { await model.trash(files, isSure: true) } }
            } message: { files in
                Text("里面的 \(files.reduce(0) { $0 + max(1, model.count(in: $1)) }) 个文件都放进回收站。")
            }
            .sheet(isPresented: .init { isOn && !model.moving.isEmpty } set: { if !$0, isOn { model.moving = [] } }) { FolderSheet(files: model.moving) }
    }
}

/// 只有真的能拖的才挂上，标题和正在起名字的那一行不行。
private struct Dragging: ViewModifier {
    let files: [Where]
    let store: Store

    func body(content: Content) -> some View {
        if files.isEmpty { content } else { content.onDrag { store.drag(files) } }
    }
}

extension Store {
    /// 指到这一篇的双链。同一个来源里还有同名的，就把文件夹也写上，不然不知道指谁。
    func link(to own: Where) -> String {
        let stem = { (path: String) in (path as NSString).deletingPathExtension }, name = stem(own.name)
        let isTwin = docs.contains { $0.place == own.place && $0.path != own.path && $0.stem.localizedCaseInsensitiveCompare(name) == .orderedSame }
        return "[[\(isTwin ? stem(own.path) : name)]]"
    }

    /// 拖到正文里是链接，拖到文件夹上是移动。
    func drag(_ files: [Where]) -> NSItemProvider {
        dragging = files
        let words = files.map { own in
            FileNode.Kind.of(own.name) == .doc ? link(to: own) : own.path
        }
        let provider = NSItemProvider(object: words.joined(separator: "\n") as NSString)
        provider.registerDataRepresentation(forTypeIdentifier: UTType.markioFiles.identifier, visibility: .ownProcess) { done in
            done(Data(), nil)
            return nil
        }
        return provider
    }
}

/// 自己的是移动，别处来的是抄一份。放不下就不显示能放。
private struct TreeDrop: DropDelegate {
    let goal: Where?
    let model: AppModel
    @Binding var hover: Where?

    private func isOwn(_ info: DropInfo) -> Bool { info.hasItemsConforming(to: [.markioFiles]) }

    func validateDrop(info: DropInfo) -> Bool {
        guard let goal else { return false }
        return isOwn(info) ? model.canMove(model.store.dragging, into: goal) : model.isWritable(goal.place)
    }

    func dropEntered(info: DropInfo) {
        guard validateDrop(info: info), let goal else { return }
        hover = goal
        // 停一会儿就展开，放得到里面去。
        Task {
            try? await Task.sleep(for: .milliseconds(700))
            if hover == goal { model.side.tree.set(goal, true) }
        }
    }

    func dropExited(info: DropInfo) { if hover == goal { hover = nil } }
    func dropUpdated(info: DropInfo) -> DropProposal? { DropProposal(operation: isOwn(info) ? .move : .copy) }

    func performDrop(info: DropInfo) -> Bool {
        hover = nil
        guard validateDrop(info: info), let goal else { return false }
        if isOwn(info) {
            let files = model.store.dragging
            Task { await model.move(files, into: goal) }
        } else {
            let items = info.itemProviders(for: [.fileURL])
            Task {
                var urls: [URL] = []
                for item in items { if let url = await item.fileURL { urls.append(url) } }
                await model.bring(urls, to: goal.place, folder: goal.path)
            }
        }
        return true
    }
}

extension NSItemProvider {
    @MainActor fileprivate var fileURL: URL? {
        get async { await withCheckedContinuation { done in _ = loadObject(ofClass: URL.self) { url, _ in done.resume(returning: url) } } }
    }
}

/// 树里的一行长什么样。
private struct TreeRow: View {
    struct Naming: Equatable { var name: String, isFolder: Bool }

    let row: Tree.Row
    let isOn: Bool
    /// 就是正开着的那一篇。
    let isHere: Bool
    let isHover: Bool
    let isPointerHover: Bool
    let naming: Naming?
    let done: (String?) -> Void
    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin

    #if os(macOS)
    private static let step: CGFloat = 14, size: CGFloat = 13.5
    #else
    private static let step: CGFloat = 18, size: CGFloat = 15.5
    #endif

    var body: some View {
        switch row {
        case let .head(part): head(part)
        case let .star(star):
            line(depth: 0, isOpen: nil, symbol: star.isFolder ? "folder" : TreeSymbol.of(star.path), name: star.name) {
                HStack(spacing: 3) {
                    folder(star.name, star.path)
                    hoverQuickActions(
                        newInFolder: star.isFolder && model.isWritable(star.place) ? Where(place: star.place, path: star.path) : nil
                    ) { TreeMenu(files: [Where(place: star.place, path: star.path)]) }
                }
            }
        case let .recent(one):
            line(depth: 0, isOpen: nil, symbol: TreeSymbol.of(one.path), name: one.name) {
                HStack(spacing: 3) {
                    folder(one.name, one.path)
                    hoverQuickActions(newInFolder: nil) { RecentMenu(one: one) }
                }
            }
        case let .place(place, isOpen):
            line(depth: 0, isOpen: isOpen, symbol: place.symbol, name: place.name) {
                HStack(spacing: 3) {
                    PlaceMark(status: model.status[place.id])
                    hoverQuickActions(
                        newInFolder: model.isWritable(place.id) ? Where(place: place.id, path: "") : nil
                    ) {
                        FolderMenu(own: Where(place: place.id, path: ""))
                        PlaceMenu(place: place)
                    }
                }
            }
        case let .file(node, place, depth, isOpen):
            let docCard = node.doc.flatMap(model.card)
            let own = Where(place: place, path: node.path)
            line(depth: depth, isOpen: node.kind == .folder ? isOpen : nil, symbol: TreeSymbol.of(node.kind), name: node.name) {
                HStack(spacing: 4) {
                    if docCard?.isPinned == true {
                        Image(systemName: "pin.fill").font(.system(size: 9)).foregroundStyle(ink2).accessibilityLabel("已置顶")
                    }
                    DocColorDot(color: docCard?.color)
                    if node.isAway || node.isLater { Image(systemName: "icloud.and.arrow.down").font(.system(size: 11)).foregroundStyle(ink2).accessibilityLabel("还没下载") }
                    hoverQuickActions(
                        newInFolder: node.kind == .folder && model.isWritable(place) ? own : nil
                    ) { TreeMenu(files: [own]) }
                }
            }
        case let .fresh(depth): line(depth: depth, isOpen: nil, symbol: naming?.isFolder == true ? "folder" : "doc.text", name: "")
        }
    }

    @ViewBuilder
    private func hoverQuickActions<MenuItems: View>(newInFolder: Where?, @ViewBuilder menuItems: () -> MenuItems) -> some View {
        #if os(macOS)
        if isPointerHover && naming == nil {
            HStack(spacing: 1) {
                if let folderTarget = newInFolder {
                    Button {
                        model.startNaming(in: folderTarget, isFolder: false)
                    } label: {
                        Image(systemName: "plus")
                            .font(.system(size: 10, weight: .bold))
                            .foregroundStyle(ink2)
                            .frame(width: 18, height: 18)
                            .contentShape(.rect)
                    }
                    .buttonStyle(.plain)
                    .help("在此新建文档")
                }
                Menu {
                    menuItems()
                } label: {
                    Image(systemName: "ellipsis")
                        .font(.system(size: 10.5, weight: .semibold))
                        .foregroundStyle(ink2)
                        .frame(width: 18, height: 18)
                        .contentShape(.rect)
                }
                .menuStyle(.borderlessButton)
                .menuIndicator(.hidden)
                .fixedSize()
                .help("更多操作")
            }
        }
        #endif
    }

    /// 同名的几个，说在哪个文件夹里。
    @ViewBuilder private func folder(_ name: String, _ path: String) -> some View {
        if model.side.tree.twins.contains(name), let folder = path.split(separator: "/").dropLast().last { Text(folder).themed(.ui, Self.size - 1.5, isOn ? .sideWashInk : .sideInk2).lineLimit(1) }
    }

    private var ink: Skin.Use { isOn ? .sideWashInk : .sideInk }
    private var ink2: Color { skin.color(isOn ? .sideWashInk : .sideInk2) }

    private func head(_ part: Tree.Part) -> some View {
        let isShut = model.side.tree.shut.contains(part)
        return HStack(spacing: 5) {
            Text(part.name).themed(.ui, Self.size - 1.5, weight: 550, .sideInk2)
            Image(systemName: "chevron.right").font(.system(size: 8.5, weight: .bold)).rotationEffect(.degrees(isShut ? 0 : 90)).foregroundStyle(skin.color(.sideInk2)).accessibilityHidden(true)
            Spacer(minLength: 0)
        }
        .padding(.leading, 16).padding(.top, 5)
        .frame(maxHeight: .infinity)
        .accessibilityElement(children: .combine)
        .accessibilityAddTraits([.isHeader, .isButton])
        .accessibilityValue(isShut ? "收着" : "展开着")
    }

    private func line(depth: Int, isOpen: Bool?, symbol: String, name: String, @ViewBuilder trailing: () -> some View = { EmptyView() }) -> some View {
        HStack(spacing: 0) {
            Image(systemName: "chevron.right").font(.system(size: 9, weight: .bold))
                .rotationEffect(.degrees(isOpen == true ? 90 : 0)).foregroundStyle(ink2)
                .frame(width: 16).opacity(isOpen == nil ? 0 : 1).accessibilityHidden(true)
            Image(systemName: symbol).font(.system(size: symbol.hasPrefix("chevron") ? Self.size - 4 : Self.size - 0.5)).foregroundStyle(ink2).frame(width: 20).accessibilityHidden(true)
            if let naming {
                NameField(name: naming.name, size: Self.size, done: done).padding(.leading, 4)
            } else {
                Text(name).themed(.ui, Self.size, weight: isHere ? 600 : 400, ink).lineLimit(1).truncationMode(.middle).padding(.leading, 6)
            }
            Spacer(minLength: 4)
            trailing()
        }
        .padding(.leading, 6 + CGFloat(depth) * Self.step).padding(.trailing, 8)
        .frame(maxHeight: .infinity)
        .background {
            let shape = RoundedRectangle(cornerRadius: min(skin.shape.radius, 7))
            shape.fill(isOn ? skin.color(.sideWash) : (isPointerHover ? skin.color(.sideWash).opacity(0.45) : .clear))
                .overlay { if isHover { shape.strokeBorder(skin.color(.accent), lineWidth: 1.5) } }
        }
        .padding(.horizontal, 8).padding(.vertical, 0.5)
        .accessibilityElement(children: naming == nil ? .combine : .contain)
        .accessibilityAddTraits(isOn ? [.isButton, .isSelected] : .isButton)
        .accessibilityValue(isOpen.map { $0 ? "展开着" : "收着" } ?? "")
    }
}

extension Tree.Part {
    fileprivate var name: String {
        switch self {
        case .stars: "收藏"
        case .recents: "最近"
        case .files: "文件"
        }
    }
}

/// 就地起名：回车算数，esc 不要了，点到别处也算数。
struct NameField: View {
    let size: CGFloat
    let done: (String?) -> Void
    @State private var name: String
    @State private var isDone = false
    @FocusState private var isOn: Bool
    @Environment(\.skin) private var skin

    init(name: String, size: CGFloat, done: @escaping (String?) -> Void) { (self.size, self.done, _name) = (size, done, State(initialValue: name)) }

    var body: some View {
        TextField("名字", text: $name)
            .textFieldStyle(.plain)
            .font(skin.font(.ui, size)).foregroundStyle(skin.color(.ink))
            .padding(.horizontal, 4).padding(.vertical, 2)
            .background(skin.color(.page), in: .rect(cornerRadius: 4))
            .overlay { RoundedRectangle(cornerRadius: 4).strokeBorder(skin.color(.accent), lineWidth: 1.5) }
            .focused($isOn)
            .onAppear { isOn = true }
            .onSubmit { finish(name) }
            .onKeyPress(.escape) {
                finish(nil)
                return .handled
            }
            .onChange(of: isOn) { if !isOn { finish(name) } }
    }

    /// 回车以后光标又会离开一次，只算一回。
    private func finish(_ name: String?) {
        guard !isDone else { return }
        isDone = true
        done(name)
    }
}
