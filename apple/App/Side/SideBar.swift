import MarkioLibrary
import SwiftUI

/// 电脑和平板的侧栏：看哪一处、看哪一样，和最底下的几件事。
struct SideBar: View {
    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin

    var body: some View {
        @Bindable var model = model
        VStack(spacing: 0) {
            Switcher().padding(.horizontal, 10).padding(.bottom, 6)
            panes.padding(.horizontal, 10).padding(.bottom, 6)
            Group {
                switch model.side.view {
                case .files: TreeView()
                case .search: SearchPane()
                case .tags: TagsPane()
                case .todos: TodosPane()
                }
            }
            .frame(maxHeight: .infinity)
            Hairline(use: .sideLine)
            foot
        }
        .background(skin.color(.side).ignoresSafeArea())
    }

    /// 四种看法，一排图标。
    private var panes: some View {
        HStack(spacing: 4) {
            ForEach(Session.Side.View.all, id: \.self) { view in
                let isOn = model.side.view == view
                Button { model.side.view = view } label: {
                    Image(systemName: view.symbol).font(.system(size: 13, weight: isOn ? .semibold : .regular))
                        .foregroundStyle(skin.color(isOn ? .sideWashInk : .sideInk2))
                        .frame(maxWidth: .infinity, minHeight: SideFoot.height - 6)
                        .background(isOn ? skin.color(.sideWash) : .clear, in: .rect(cornerRadius: min(skin.shape.radius, 7)))
                        .contentShape(.rect)
                }
                .buttonStyle(.plain)
                .help(view.name)
                .accessibilityLabel(view.name)
                .accessibilityAddTraits(isOn ? .isSelected : [])
            }
        }
    }

    private var foot: some View {
        HStack(spacing: 2) {
            SideFoot(name: "回收站", symbol: "trash") { model.go(to: .bin) }
            #if os(macOS)
            SettingsLink { SideFoot.icon("gearshape", skin) }.buttonStyle(.plain).help("设置").accessibilityLabel("设置")
            #else
            SideFoot(name: "设置", symbol: "gearshape") { model.isSetting = true }
            #endif
            Spacer()
            SideFoot(name: "新建文件夹", symbol: "folder.badge.plus") { model.startNaming(in: nil, isFolder: true) }
            SideFoot(name: "新建文档", symbol: "square.and.pencil") { Task { await model.newDoc() } }
        }
        .padding(.horizontal, 8).padding(.vertical, 3)
    }
}

private struct SideFoot: View {
    let name: String
    let symbol: String
    let act: () -> Void
    @Environment(\.skin) private var skin

    #if os(macOS)
    static let height: CGFloat = 30
    #else
    static let height: CGFloat = 44
    #endif

    var body: some View { Button(action: act) { Self.icon(symbol, skin) }.buttonStyle(.plain).help(name).accessibilityLabel(name) }

    static func icon(_ symbol: String, _ skin: Skin) -> some View {
        Image(systemName: symbol).font(.system(size: 14)).foregroundStyle(skin.color(.sideInk2)).frame(width: height, height: height).contentShape(.rect)
    }
}

/// 看哪一处来源，或者全部一起看。
private struct Switcher: View {
    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin

    private var place: Place? { model.side.tree.place.flatMap(model.place) }

    var body: some View {
        Menu {
            Picker("来源", selection: .init { model.side.tree.place } set: { choose($0) }) {
                Label("全部来源", systemImage: "square.stack.3d.up").tag(Place.ID?.none)
                ForEach(model.places) { Label($0.name, systemImage: $0.symbol).tag(Place.ID?.some($0.id)) }
            }
            .pickerStyle(.inline).labelsHidden()
            Section { AddPlaceMenu { Label("添加来源", systemImage: "plus") } }
            if let place { PlaceMenu(place: place) }
        } label: {
            HStack(spacing: 8) {
                Image(systemName: place?.symbol ?? "square.stack.3d.up").font(.system(size: 13.5)).foregroundStyle(skin.color(.sideInk2)).accessibilityHidden(true)
                Text(place?.name ?? "全部来源").themed(.ui, 14.5, weight: 600, .sideInk).lineLimit(1)
                Spacer(minLength: 4)
                if let place { PlaceMark(status: model.status[place.id]) }
                Image(systemName: "chevron.up.chevron.down").font(.system(size: 10, weight: .semibold)).foregroundStyle(skin.color(.sideInk2)).accessibilityHidden(true)
            }
            .padding(.horizontal, 8).frame(minHeight: SideFoot.height).contentShape(.rect)
        }
        .menuStyle(.button).buttonStyle(.plain).menuIndicator(.hidden)
        .accessibilityLabel("来源：\(place?.name ?? "全部来源")")
    }

    private func choose(_ id: Place.ID?) {
        model.side.tree.place = id
        // 只看这一处，找也就在这一处找。
        model.side.sweep.reach = id.map(Sweep.Reach.place) ?? .all
        model.side.tree.build()
    }
}

/// 侧栏里的一小本，只看得到书脊和封皮的颜色。
struct Spine: View {
    let book: Book
    @Environment(\.skin) private var skin

    var body: some View {
        let shape = UnevenRoundedRectangle(topLeadingRadius: 1, bottomLeadingRadius: 1, bottomTrailingRadius: 2.5, topTrailingRadius: 2.5)
        shape.fill(Color(skin.coverColor(book.color)))
            .overlay(alignment: .leading) { Color.white.opacity(0.35).frame(width: 1).padding(.leading, 2.5) }
            .overlay { shape.stroke(skin.color(.sideInk).opacity(0.25), lineWidth: 0.5) }
            .frame(width: 12, height: 16)
    }
}
