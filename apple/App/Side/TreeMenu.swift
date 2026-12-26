import MarkioLibrary
import SwiftUI

/// 右键、长按一个或几个文件能做的事。只看不改的来源里，会动文件的那些不出现。
struct TreeMenu: View {
    let files: [Where]
    @Environment(AppModel.self) private var model
    @Environment(\.openWindow) private var openWindow
    @Environment(\.supportsMultipleWindows) private var hasWindows

    private var isMine: Bool { files.allSatisfy { model.isWritable($0.place) } }

    var body: some View {
        if let own = files.first, files.count == 1 { one(own) } else { some }
    }

    @ViewBuilder private func one(_ own: Where) -> some View {
        let kind = model.side.tree.node(own)?.kind ?? .of(own.name)
        let docCard = kind == .doc ? model.docs.first(where: { $0.place == own.place && $0.path == own.path }) : nil
        if kind == .folder { FolderMenu(own: own) } else {
            Button("打开", systemImage: "doc") { Task { await model.open(own) } }
            if hasWindows, kind == .doc || kind == .text {
                Button("在新窗口打开", systemImage: "macwindow.badge.plus") {
                    Task { if let id = await model.attempt({ try await model.library.id(of: own.path, in: own.place) }) { openWindow(id: "doc", value: id) } }
                }
            }
        }
        Divider()
        star(own)
        if isMine, let docCard {
            Button(docCard.isPinned ? "取消置顶" : "置顶", systemImage: docCard.isPinned ? "pin.slash" : "pin") {
                Task { await model.toggleDocPinned(docCard) }
            }
            Menu("颜色", systemImage: "circle.fill") {
                Button("无") { Task { await model.setDocColor(docCard.id, color: nil) } }
                Divider()
                ForEach(DocColor.allCases, id: \.self) { c in
                    Button(c.chineseName) { Task { await model.setDocColor(docCard.id, color: c) } }
                }
            }
        }
        if isMine {
            Button("改名", systemImage: "pencil") { model.startRenaming(own) }
            move
            if kind != .folder { Button("再来一份", systemImage: "plus.square.on.square") { Task { await model.duplicate(own) } } }
        }
        Divider()
        if kind == .doc {
            Button("拷贝双链", systemImage: "link") { Clipboard.put(model.store.link(to: own)) }
            if let docCard {
                if model.serverSite(for: own.place) != nil {
                    Button("公开到网站…", systemImage: "globe") { model.serverNotePublishDoc = docCard.id }
                }
                Button("发布预览…", systemImage: "paperplane") { model.publishingDoc = docCard.id }
                Button("这一篇附近的关系图…", systemImage: "point.3.connected.trianglepath.dotted") {
                    model.graphScope = .neighborhood(docCard.id)
                }
            }
        } else if kind == .folder, let book = model.books.first(where: { $0.place == own.place && $0.folder == own.path }) {
            if model.serverSite(for: own.place) != nil {
                Button("公开到网站…", systemImage: "globe.asia.australia") {
                    model.serverBookPublishTarget = ServerBookPublishTarget(place: book.place, localFolder: book.folder)
                }
            }
            Button("导出电子书 (.epub)…", systemImage: "book.closed") {
                Task { await BookEpubExporter.exportBook(book, model: model) }
            }
            Button("导出成网站…", systemImage: "globe") {
                model.siteExportScope = .book(book)
            }
        }
        if kind == .doc || kind == .folder { handOff }
        path
        #if os(macOS)
        Button("在访达中显示", systemImage: "arrow.up.forward.app") { Task { await model.reveal(own) } }
        #endif
        if kind == .doc || kind == .text { Button("以前的版本", systemImage: "clock.arrow.circlepath") { Task { await model.showHistory(own) } } }
        trash
    }

    @ViewBuilder private var some: some View {
        Button("打开", systemImage: "doc") { Task { for own in files { await model.open(own) } } }
        if isMine { move }
        if Set(files.map(\.place)).count == 1 { handOff }
        path
        trash
    }

    @ViewBuilder private func star(_ own: Where) -> some View {
        let isOn = model.isStarred(own)
        Button(isOn ? "不再收藏" : "收藏", systemImage: isOn ? "star.slash" : "star") { Task { await model.star(own, !isOn) } }
    }

    /// 几个来源的混在一起选的，挪不到一处去。
    @ViewBuilder private var move: some View {
        if Set(files.map(\.place)).count == 1 { Button("移动到…", systemImage: "folder") { model.moving = files } }
    }

    private var handOff: some View { Button("带走一份…", systemImage: "shippingbox") { Task { await model.handOff(files) } } }

    private var path: some View { Button("拷贝路径", systemImage: "doc.on.clipboard") { Task { await model.copyPath(files) } } }

    @ViewBuilder private var trash: some View {
        if isMine {
            Divider()
            Button("删除", systemImage: "trash", role: .destructive) { Task { await model.trash(files) } }
        }
    }
}

/// 文件夹和来源都有的几样。
struct FolderMenu: View {
    let own: Where
    @Environment(AppModel.self) private var model

    var body: some View {
        if model.isWritable(own.place) {
            Button("新建文档", systemImage: "square.and.pencil") { model.startNaming(in: own, isFolder: false) }
            Button("新建文件夹", systemImage: "folder.badge.plus") { model.startNaming(in: own, isFolder: true) }
        }
        if model.isDesk {
            Button("在这里搜索", systemImage: "magnifyingglass") {
                model.side.sweep.reach = own.path.isEmpty ? .place(own.place) : .folder(own)
                model.look(.search)
            }
        }
    }
}

struct RecentMenu: View {
    let one: Recent
    @Environment(AppModel.self) private var model

    var body: some View {
        if let place = one.place { TreeMenu(files: [Where(place: place, path: one.path)]) }
        Divider()
        Button("从最近里去掉", systemImage: "minus.circle") { Task { await model.forgetRecent(one.id) } }
    }
}

/// 空白处的右键，管整棵树怎么排。
struct TreeBlankMenu: View {
    @Binding var order: FileTree.Order
    @Binding var showsExtras: Bool
    @Binding var followsDoc: Bool
    @Environment(AppModel.self) private var model

    var body: some View {
        if let own = model.side.tree.place.map({ Where(place: $0, path: "") }) { FolderMenu(own: own) }
        Divider()
        Picker("排列", selection: $order) {
            Text("按名字").tag(FileTree.Order.name)
            Text("按名字倒过来").tag(FileTree.Order.nameDown)
            Text("新改的在前").tag(FileTree.Order.modified)
        }
        .pickerStyle(.inline)
        Toggle("显示附件", isOn: $showsExtras)
        Toggle("跟着正开着的那一篇", isOn: $followsDoc)
        Button("全部收起") { model.side.tree.shutAll() }
    }
}

/// 移动到哪个文件夹。
struct FolderSheet: View {
    let files: [Where]
    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin
    @Environment(\.dismiss) private var dismiss
    @State private var words = ""

    private var folders: [Where] {
        guard let place = files.first?.place, let tree = model.store.trees[place] else { return [] }
        var out = [Where(place: place, path: "")]
        func add(_ folder: String) {
            for node in tree.children(of: folder, showsExtras: true) where node.kind == .folder {
                out.append(Where(place: place, path: node.path))
                add(node.path)
            }
        }
        add("")
        return out.filter { model.canMove(files, into: $0) && (words.isEmpty || $0.path.localizedStandardContains(words)) }
    }

    var body: some View {
        NavigationStack {
            List(folders, id: \.self) { own in
                Button {
                    Task { await model.move(files, into: own) }
                    dismiss()
                } label: {
                    Label(own.path.isEmpty ? model.place(own.place)?.name ?? "" : own.path.replacingOccurrences(of: "/", with: " / "), systemImage: own.path.isEmpty ? model.place(own.place)?.symbol ?? "folder" : "folder")
                        .themed(.ui, 14.5).frame(maxWidth: .infinity, alignment: .leading).contentShape(.rect)
                }
                .buttonStyle(.plain)
                .listRowBackground(skin.color(.page))
            }
            .listPaper(skin)
            .searchable(text: $words, prompt: "文件夹")
            .navigationTitle("移动到")
            #if os(iOS)
            .navigationBarTitleDisplayMode(.inline)
            #endif
            .toolbar { ToolbarItem(placement: .cancellationAction) { Button("取消") { dismiss() } } }
        }
        #if os(macOS)
        .frame(width: 420, height: 460)
        #endif
    }
}
