#if os(iOS)
import MarkioLibrary
import SwiftUI

/// 手机上的文件：一层一层点进去。最外面一层先是最近打开的。
struct FilesScreen: View {
    /// 空的是最外面一层。
    let folder: Where?
    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin
    @AppStorage("treeOrder") private var order = FileTree.Order.name
    @AppStorage("showsExtras") private var showsExtras = false

    private static let insets = EdgeInsets(top: 0, leading: 20, bottom: 0, trailing: 18)

    /// 只有一处来源的，最外面就是它里面的东西。
    private var here: Where? { folder ?? (model.places.count == 1 ? model.places.first.map { Where(place: $0.id, path: "") } : nil) }

    private var nodes: [FileNode] { here.flatMap { model.store.trees[$0.place]?.children(of: $0.path, order: order, showsExtras: showsExtras) } ?? [] }

    private var title: String {
        guard let folder else { return "文件" }
        return folder.path.isEmpty ? model.place(folder.place)?.name ?? "文件" : folder.name
    }

    private var isReady: Bool { model.isLoaded && here.map { model.store.trees[$0.place]?.isPartial == false } ?? true }

    var body: some View {
        List {
            if folder == nil { recents }
            Section {
                if let here { ForEach(nodes) { node in file(node, in: here.place, isFirst: node.id == nodes.first?.id) } } else {
                    ForEach(model.places) { place in
                        row(place.symbol, place.name, isFolder: true) { PlaceMark(status: model.status[place.id]) } act: { model.inside = .folder(Where(place: place.id, path: "")) }
                            .contextMenu { FolderMenu(own: Where(place: place.id, path: "")); PlaceMenu(place: place) }
                            .ruled(isFirst: place.id == model.places.first?.id)
                    }
                }
            } header: {
                if folder == nil, !model.store.recents.isEmpty { head("文件") }
            }
        }
        .listStyle(.plain)
        .environment(\.defaultMinListRowHeight, 48)
        .scrollContentBackground(.hidden)
        .background(skin.color(.list).ignoresSafeArea())
        .overlay { if folder != nil || model.store.recents.isEmpty, nodes.isEmpty, here != nil, isReady { ContentUnavailableView("还没有文件", systemImage: "folder") } }
        .screenTitle(title)
        .refreshable { for place in here.map({ [$0.place] }) ?? model.places.map(\.id) { await model.attempt { try await model.library.refresh(place) } } }
        .toolbar { ToolbarItemGroup(placement: .primaryAction) { more; make } }
        .task { await model.store.showTrees() }
        .modifier(FileErrands(isOn: isTop))
        .modifier(NamingFiles(isOn: isTop))
    }

    /// 一层一层叠着的几页都还在，要问的话只由最上面那一页来问。
    private var isTop: Bool { model.inside == folder.map(AppModel.Inside.folder) }

    // MARK: 最近

    @ViewBuilder private var recents: some View {
        let some = model.store.recents.prefix(6), twins = Set(Dictionary(grouping: some, by: \.name).filter { $1.count > 1 }.keys)
        if !some.isEmpty {
            Section {
                ForEach(some) { one in
                    row(TreeSymbol.of(one.path), one.name, isFolder: false) {
                        // 同名的几个，说在哪个文件夹。
                        if twins.contains(one.name), let folder = one.path.split(separator: "/").dropLast().last { Text(folder).themed(.ui, 14, .ink3).lineLimit(1) }
                    } act: { model.show(one.id) }
                        .contextMenu { RecentMenu(one: one) }
                        .ruled(isFirst: one.id == some.first?.id)
                }
            } header: {
                Button { model.inside = .all } label: {
                    HStack(spacing: 5) {
                        head("最近")
                        Text("全部").themed(.ui, 14.5, .ink2)
                        Image(systemName: "chevron.right").font(.system(size: 11, weight: .semibold)).foregroundStyle(skin.color(.ink3)).accessibilityHidden(true)
                    }
                    .frame(minHeight: 44).contentShape(.rect)
                }
                .buttonStyle(.plain)
                .accessibilityLabel("最近，看全部")
            }
        }
    }

    private func head(_ name: String) -> some View { Text(name).sectionTitle(skin).textCase(nil) }

    // MARK: 一行

    private func file(_ node: FileNode, in place: Place.ID, isFirst: Bool) -> some View {
        let own = Where(place: place, path: node.path)
        return row(TreeSymbol.of(node.kind), node.name, isFolder: node.kind == .folder) {
            if node.isAway || node.isLater { Image(systemName: "icloud.and.arrow.down").font(.system(size: 13)).foregroundStyle(skin.color(.ink3)).accessibilityLabel("还没下载") }
            if node.kind != .folder { Text(node.modified.short).font(skin.digits(13)).foregroundStyle(skin.color(.ink3)).lineLimit(1) }
        } act: {
            if node.kind == .folder { model.inside = .folder(own) } else { Task { await model.open(own) } }
        }
        .contextMenu { TreeMenu(files: [own]) }
        .swipeActions {
            if model.isWritable(place) {
                Button("删除", systemImage: "trash", role: .destructive) { Task { await model.trash([own]) } }
                Button("改名", systemImage: "pencil") { model.side.tree.naming = .old(own) }.tint(skin.color(.accent))
            }
        }
        .ruled(isFirst: isFirst)
    }

    private func row(_ symbol: String, _ name: String, isFolder: Bool, @ViewBuilder trailing: () -> some View, act: @escaping () -> Void) -> some View {
        Button(action: act) {
            HStack(spacing: 12) {
                Image(systemName: symbol).font(.system(size: symbol.hasPrefix("chevron") ? 13 : 17)).foregroundStyle(skin.color(isFolder ? .accent : .ink2)).frame(width: 24).accessibilityHidden(true)
                Text(name).themed(.ui, 16.5, weight: isFolder ? 550 : 400).lineLimit(1).truncationMode(.middle)
                Spacer(minLength: 8)
                trailing()
                if isFolder { Image(systemName: "chevron.right").font(.system(size: 12, weight: .semibold)).foregroundStyle(skin.color(.ink3)).accessibilityHidden(true) }
            }
            .frame(minHeight: 48).contentShape(.rect)
        }
        .buttonStyle(.plain)
        .listRowInsets(Self.insets)
        .listRowBackground(Color.clear)
    }

    // MARK: 顶上

    @ViewBuilder private var make: some View {
        let room = here ?? model.writable.first.map { Where(place: $0.id, path: "") }
        if let room, model.isWritable(room.place) {
            Menu("新建", systemImage: "plus") {
                Button("新建文档", systemImage: "square.and.pencil") { model.side.tree.naming = .new(in: room, isFolder: false) }
                Button("新建文件夹", systemImage: "folder.badge.plus") { model.side.tree.naming = .new(in: room, isFolder: true) }
            }
        }
    }

    private var more: some View {
        Menu("排列", systemImage: "arrow.up.arrow.down") {
            Picker("排列", selection: $order) {
                Text("按名字").tag(FileTree.Order.name)
                Text("按名字倒过来").tag(FileTree.Order.nameDown)
                Text("新改的在前").tag(FileTree.Order.modified)
            }
            .pickerStyle(.inline).labelsHidden()
            Toggle("显示附件", isOn: $showsExtras)
        }
    }
}

/// 手机上起名字弹一个小框，键盘上来了也看得见。
private struct NamingFiles: ViewModifier {
    let isOn: Bool
    @Environment(AppModel.self) private var model
    @State private var name = ""

    private var title: String {
        switch model.side.tree.naming {
        case .old: "改名"
        case .new(_, true): "新建文件夹"
        default: "新建文档"
        }
    }

    func body(content: Content) -> some View {
        content
            .alert(title, isPresented: .init { isOn && model.side.tree.naming != nil } set: { if !$0, isOn { model.side.tree.naming = nil } }, presenting: model.side.tree.naming) { naming in
                TextField("名字", text: $name)
                Button("取消", role: .cancel) {}
                Button("好") {
                    let name = name
                    Task {
                        switch naming {
                        case let .old(own): await model.rename(own, to: name)
                        case let .new(folder, isFolder): await model.make(name, in: folder, isFolder: isFolder)
                        }
                    }
                }
            }
            .onChange(of: model.side.tree.naming) { if case let .old(own) = $1 { name = model.nameToEdit(own) } else if $1 != nil { name = "" } }
    }
}
#endif
