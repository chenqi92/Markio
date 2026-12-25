import MarkioLibrary
import SwiftUI

/// 电脑和平板的侧栏：看哪一处、看哪一样，和最底下的几件事。
struct SideBar: View {
    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin
    @State private var showsCalendar = false

    var body: some View {
        @Bindable var model = model
        VStack(spacing: 0) {
            Switcher().padding(.horizontal, 10).padding(.bottom, 6)
            panes.padding(.horizontal, 10).padding(.bottom, 6)
            Group {
                if model.side.isShowingFeeds && model.store.hasFeedSubscriptions {
                    FeedsPane()
                } else {
                    switch model.side.view {
                    case .files: TreeView()
                    case .search: SearchPane()
                    case .tags: TagsPane()
                    case .todos: TodosPane()
                    }
                }
            }
            .frame(maxHeight: .infinity)
            Hairline(use: .sideLine)
            foot
        }
        .background(skin.color(.side).ignoresSafeArea())
    }

    /// 四种看法（订过源时多出一栏“订阅”，没订过任何源绝不出现），整体沉入紧凑槽内，比上方来源主标题轻一阶。
    private var panes: some View {
        let showingFeeds = model.side.isShowingFeeds && model.store.hasFeedSubscriptions
        let trackRadius = min(skin.shape.radius + 1, 9)
        let pillRadius = min(skin.shape.radius, 7)
        return HStack(spacing: 2) {
            ForEach(Session.Side.View.all, id: \.self) { view in
                let isOn = !showingFeeds && model.side.view == view
                Button {
                    model.side.isShowingFeeds = false
                    model.side.view = view
                } label: {
                    Image(systemName: view.symbol).font(.system(size: 12, weight: isOn ? .semibold : .regular))
                        .foregroundStyle(skin.color(isOn ? .sideWashInk : .sideInk2))
                        .frame(maxWidth: .infinity, minHeight: SideFoot.compactHeight - 2)
                        .background(isOn ? skin.color(.sideWash) : .clear, in: .rect(cornerRadius: pillRadius))
                        .contentShape(.rect)
                }
                .buttonStyle(.plain)
                .help(view.name)
                .accessibilityLabel(view.name)
                .accessibilityAddTraits(isOn ? .isSelected : [])
            }
            if model.store.hasFeedSubscriptions {
                Button {
                    model.side.isShowingFeeds = true
                } label: {
                    Image(systemName: "dot.radiowaves.up.forward")
                        .font(.system(size: 12, weight: showingFeeds ? .semibold : .regular))
                        .foregroundStyle(skin.color(showingFeeds ? .sideWashInk : .sideInk2))
                        .frame(maxWidth: .infinity, minHeight: SideFoot.compactHeight - 2)
                        .background(showingFeeds ? skin.color(.sideWash) : .clear, in: .rect(cornerRadius: pillRadius))
                        .contentShape(.rect)
                }
                .buttonStyle(.plain)
                .help("订阅")
                .accessibilityLabel("订阅")
                .accessibilityAddTraits(showingFeeds ? .isSelected : [])
            }
        }
        .padding(2)
        .background(skin.color(.sideLine).opacity(0.42), in: .rect(cornerRadius: trackRadius))
    }

    private var foot: some View {
        HStack(spacing: 1) {
            SideFoot(name: "回收站", symbol: "trash") { model.go(to: .bin) }
            #if os(macOS)
            SettingsLink { SideFoot.icon("gearshape", skin) }.buttonStyle(.plain).help("设置").accessibilityLabel("设置")
            #else
            SideFoot(name: "设置", symbol: "gearshape") { model.isSetting = true }
            #endif
            SideFoot(name: "统计", symbol: "chart.bar") { model.showsLibraryStats = true }
            Button { showsCalendar.toggle() } label: { SideFoot.icon("calendar", skin) }
                .buttonStyle(.plain).help("今天与日历").accessibilityLabel("今天与日历")
                .popover(isPresented: $showsCalendar) { MonthlyCalendarPopover().environment(model) }
            if let serverPlace = model.firstServerPlace {
                let waiting = model.store.totalWaitingQuestions
                SideFoot(
                    name: waiting > 0 ? "访客问题（\(waiting) 条待回）" : "访客问题",
                    symbol: waiting > 0 ? "bubble.left.and.exclamationmark.bubble.right" : "questionmark.bubble"
                ) {
                    model.serverQuestionsPlace = serverPlace
                }
            }
            Spacer(minLength: 6)
            SideFoot(name: "新建文件夹", symbol: "folder.badge.plus", isMedium: true) { model.startNaming(in: nil, isFolder: true) }
            Button {
                Task { await model.newDoc() }
            } label: {
                HStack(spacing: 4) {
                    Image(systemName: "plus").font(.system(size: 11, weight: .bold))
                    Text("新建").font(skin.font(.ui, 12, weight: 620))
                }
                .foregroundStyle(skin.color(.sideWashInk))
                .padding(.horizontal, 9.5)
                .frame(height: SideFoot.pillHeight)
                .background(skin.color(.sideWash), in: .capsule)
                .contentShape(.capsule)
            }
            .buttonStyle(.plain)
            .help("新建文档")
            .accessibilityLabel("新建文档")
            .padding(.leading, 3)
        }
        .padding(.horizontal, 8).padding(.vertical, 5)
    }
}

private struct SideFoot: View {
    let name: String
    let symbol: String
    var isMedium = false
    let act: () -> Void
    @Environment(\.skin) private var skin

    #if os(macOS)
    static let height: CGFloat = 34
    static let compactHeight: CGFloat = 26
    static let pillHeight: CGFloat = 26
    #else
    static let height: CGFloat = 44
    static let compactHeight: CGFloat = 36
    static let pillHeight: CGFloat = 34
    #endif

    var body: some View {
        Button(action: act) { Self.icon(symbol, skin, isMedium: isMedium) }
            .buttonStyle(.plain)
            .help(name)
            .accessibilityLabel(name)
    }

    static func icon(_ symbol: String, _ skin: Skin, isMedium: Bool = false) -> some View {
        let box: CGFloat = isMedium ? (compactHeight + 2) : compactHeight
        let pt: CGFloat = isMedium ? 13.5 : 12.5
        return Image(systemName: symbol)
            .font(.system(size: pt, weight: isMedium ? .medium : .regular))
            .foregroundStyle(skin.color(isMedium ? .sideInk : .sideInk2))
            .frame(width: box, height: box)
            .contentShape(.rect)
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
