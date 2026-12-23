import MarkioLibrary
import SwiftUI

struct Sidebar: View {
    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin

    var body: some View {
        List {
            Section {
                row("搜索", "magnifyingglass", .search)
                Button { Task { await model.today() } } label: { SideRow(name: "今日笔记", isOn: false) { Image(systemName: "calendar") } }
                    .rowBackground(false, skin)
                row("书架", "books.vertical", .shelf)
                row("文档", "doc.text", .all)
                row("待办", "checklist", .todos)
                row("回收站", "trash", .bin)
            }
            Section {
                ForEach(model.books) { book in
                    link(.book(book.id)) {
                        SideRow(name: book.name, count: book.count, isOn: model.section == .book(book.id)) { Spine(book: book) }
                    }
                    .contextMenu { BookMenu(book: book) }
                    .onDrop(of: [.plainText], delegate: BookDrop(book: book, model: model))
                }
                Button { model.nameBook() } label: { SideRow(name: "新建文集", isOn: false) { Image(systemName: "plus") } }.rowBackground(false, skin)
            } header: { header("文集") }
            Section {
                ForEach(model.places) { place in
                    link(.place(place.id)) {
                        SideRow(name: place.name, isOn: model.section == .place(place.id)) { Image(systemName: place.symbol) } trailing: {
                            PlaceMark(status: model.status[place.id])
                        }
                    }
                    .contextMenu { PlaceMenu(place: place) }
                }
                AddPlaceMenu { SideRow(name: "添加来源", isOn: false) { Image(systemName: "plus") } }.rowBackground(false, skin)
            } header: { header("来源") }
            if !model.tags.isEmpty {
                Section {
                    ForEach(model.tags.prefix(30)) { tag in
                        link(.tag(tag.name)) {
                            SideRow(name: tag.name, count: tag.count, isOn: model.section == .tag(tag.name)) { Image(systemName: "number") }
                        }
                    }
                } header: { header("标签") }
            }
        }
        .listStyle(.sidebar)
        .buttonStyle(.plain)
        .scrollContentBackground(.hidden)
        .background(skin.color(.side).ignoresSafeArea())
        #if os(iOS)
        .toolbar {
            ToolbarItem(placement: .primaryAction) { Button("设置", systemImage: "gearshape") { model.isSetting = true } }
        }
        #endif
    }

    private func row(_ name: String, _ symbol: String, _ section: AppModel.Section) -> some View {
        link(section) { SideRow(name: name, isOn: model.section == section) { Image(systemName: symbol) } }
    }

    private func link(_ section: AppModel.Section, @ViewBuilder _ label: () -> some View) -> some View {
        Button { model.go(to: section) } label: { label() }
        .rowBackground(model.section == section, skin)
        .accessibilityAddTraits(model.section == section ? .isSelected : [])
    }

    private func header(_ name: String) -> some View {
        Text(name).themed(.ui, 12.5, weight: 500, .sideInk2)
    }
}

/// 一篇拖到文集上。只收同一个来源里的：跨来源是另一回事，放不下就别显示能放。
private struct BookDrop: DropDelegate {
    let book: Book
    let model: AppModel

    func validateDrop(info: DropInfo) -> Bool {
        guard let card = model.store.dragging else { return false }
        return card.place == book.place && card.folder != book.folder && model.isWritable(book.place)
    }

    func performDrop(info: DropInfo) -> Bool {
        guard validateDrop(info: info), let card = model.store.dragging else { return false }
        Task { await model.move(card.id, into: book) }
        return true
    }
}

private extension View {
    func rowBackground(_ isOn: Bool, _ skin: Skin) -> some View {
        listRowBackground(
            RoundedRectangle(cornerRadius: min(skin.shape.radius, 10)).fill(isOn ? skin.color(.sideWash) : .clear).padding(.horizontal, 8)
        )
        .listRowSeparator(.hidden)
    }
}

private struct SideRow<Icon: View, Trailing: View>: View {
    let name: String
    var count: Int?
    let isOn: Bool
    @ViewBuilder let icon: Icon
    @ViewBuilder var trailing: Trailing
    @Environment(\.skin) private var skin

    init(name: String, count: Int? = nil, isOn: Bool, @ViewBuilder icon: () -> Icon, @ViewBuilder trailing: () -> Trailing = { EmptyView() }) {
        (self.name, self.count, self.isOn, self.icon, self.trailing) = (name, count, isOn, icon(), trailing())
    }

    var body: some View {
        HStack(spacing: 10) {
            icon.frame(width: 18).foregroundStyle(skin.color(isOn ? .sideWashInk : .sideInk2)).accessibilityHidden(true)
            Text(name).themed(.ui, 14.5, weight: isOn ? 550 : 400, isOn ? .sideWashInk : .sideInk).lineLimit(1)
            Spacer(minLength: 4)
            if let count { Text(count, format: .number).font(skin.digits(12.5)).foregroundStyle(skin.color(isOn ? .sideWashInk : .sideInk2)) }
            trailing
        }
        .contentShape(.rect)
    }
}

/// 侧栏里的一小本，只看得到书脊和封皮的颜色。
struct Spine: View {
    let book: Book
    @Environment(\.skin) private var skin

    var body: some View {
        let color = Color(skin.coverColor(book.color))
        UnevenRoundedRectangle(topLeadingRadius: 1, bottomLeadingRadius: 1, bottomTrailingRadius: 2.5, topTrailingRadius: 2.5)
            .fill(color)
            .overlay(alignment: .leading) { Color.white.opacity(0.35).frame(width: 1).padding(.leading, 2.5) }
            .overlay { UnevenRoundedRectangle(topLeadingRadius: 1, bottomLeadingRadius: 1, bottomTrailingRadius: 2.5, topTrailingRadius: 2.5).stroke(skin.color(.sideInk).opacity(0.25), lineWidth: 0.5) }
            .frame(width: 12, height: 16)
    }
}
