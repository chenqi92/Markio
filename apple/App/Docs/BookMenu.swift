import MarkioLibrary
import SwiftUI

/// 一个文集能做的事。改名、删除的弹窗挂在窗口上，菜单收起来了也还在。
struct BookMenu: View {
    let book: Book
    @Environment(AppModel.self) private var model

    var body: some View {
        if model.writable.contains(where: { $0.id == book.place }) {
            Button("在这里新建", systemImage: "square.and.pencil") {
                model.section = .book(book.id)
                Task { await model.newDoc() }
            }
            if book.isFolder {
                Button("改名", systemImage: "pencil") { model.renaming = book }
                #if os(macOS)
                Button("在访达中显示", systemImage: "folder") { Task { await model.reveal(book) } }
                #endif
            }
        }
        if model.serverSite(for: book.place) != nil {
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
        if model.writable.contains(where: { $0.id == book.place }), book.isFolder {
            Divider()
            Button("删除", systemImage: "trash", role: .destructive) { model.trashing = book }
        }
    }
}

private struct BookNaming: ViewModifier {
    @Bindable var model: AppModel
    @State private var name = ""

    private var trimmed: String { name.trimmingCharacters(in: .whitespacesAndNewlines) }

    func body(content: Content) -> some View {
        content
            .alert("新文集", isPresented: .init { model.naming != nil } set: { if !$0 { model.naming = nil } }, presenting: model.naming) { place in
                TextField("名字", text: $name)
                Button("取消", role: .cancel) {}
                Button("新建") { Task { await model.makeBook(trimmed, in: place) } }.disabled(trimmed.isEmpty)
            }
            .alert("改名", isPresented: .init { model.renaming != nil } set: { if !$0 { model.renaming = nil } }, presenting: model.renaming) { book in
                TextField("名字", text: $name)
                Button("取消", role: .cancel) {}
                Button("改名") { Task { await model.rename(book, to: trimmed) } }.disabled(trimmed.isEmpty)
            }
            .alert("删除“\(model.trashing?.name ?? "")”？", isPresented: .init { model.trashing != nil } set: { if !$0 { model.trashing = nil } }, presenting: model.trashing) { book in
                Button("取消", role: .cancel) {}
                Button("删除", role: .destructive) { Task { await model.trash(book) } }
            } message: { book in
                Text(book.count > 0 ? "里面的 \(book.count) 篇都放进回收站。" : "这个文集是空的。")
            }
            .onChange(of: model.naming) { if model.naming != nil { name = "" } }
            .onChange(of: model.renaming) { if let book = model.renaming { name = book.name } }
    }
}

extension View {
    func namingBook(_ model: AppModel) -> some View { modifier(BookNaming(model: model)) }
}
