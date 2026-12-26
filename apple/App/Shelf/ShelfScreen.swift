import MarkioLibrary
import SwiftUI

struct ShelfScreen: View {
    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin
    @Environment(\.openWindow) private var openWindow
    @AppStorage("shelfShowsTimeline") private var showsTimeline = false
    @State private var width: CGFloat = 0
    @State private var clash: DocCard?
    @State private var showsAll = false
    @State private var showsCalendar = false
    @State private var renamingRecent: DocCard?
    @State private var hoveredRecentId: DocID?

    private var isWide: Bool { width >= 760 }
    private var margin: CGFloat { width < 500 ? 20 : 32 }
    private var sideHasUtilities: Bool { model.isDesk && model.side.isOut }

    var body: some View {
        ScrollView {
            // 总是撑满：里面还没东西时也不缩窄，不然量到的宽度是错的。
            if model.isLoaded { content.padding(.top, 14).padding(.bottom, 48).frame(maxWidth: .infinity) }
        }
        .background(skin.color(.page).ignoresSafeArea())
        .onGeometryChange(for: CGFloat.self) { $0.size.width } action: { width = $0 }
        .screenTitle("书架")
        .refreshable { for place in model.places { await model.attempt { try await model.library.refresh(place.id) } } }
        .toolbar {
            ToolbarItemGroup(placement: .automatic) {
                if !sideHasUtilities {
                    Button("今天", systemImage: "calendar") { showsCalendar.toggle() }
                        .controlSize(.small)
                }
                Button(showsTimeline ? "书架" : "时间线", systemImage: showsTimeline ? "books.vertical" : "calendar.day.timeline.left") {
                    Motion.run(Motion.list) { showsTimeline.toggle() }
                }
                .controlSize(.small)
            }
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
            ToolbarItem(placement: .primaryAction) {
                Menu("更多", systemImage: "ellipsis") {
                    Button("今日笔记", systemImage: "calendar") { Task { await model.today() } }
                    Button("从剪贴板新建", systemImage: "doc.on.clipboard") { Task { await model.newDocFromClipboard() } }
                    if !model.templateDocs.isEmpty {
                        Menu("从模板新建", systemImage: "doc.badge.plus") {
                            ForEach(model.templateDocs) { tpl in
                                Button(tpl.name) { Task { await model.newDocFromTemplate(tpl) } }
                            }
                        }
                    }
                    Button("随手记…", systemImage: "note.text.badge.plus") {
                        #if os(macOS)
                        openWindow(id: "quick-note")
                        #else
                        model.showsQuickNoteSheet = true
                        #endif
                    }
                    Button("新建文集", systemImage: "books.vertical") { model.nameBook() }
                    if !sideHasUtilities {
                        Button("统计…", systemImage: "chart.bar") { model.showsLibraryStats = true }
                    }
                    if let serverPlace = model.firstServerPlace {
                        Divider()
                        Button("网站公开…", systemImage: "globe.asia.australia") {
                            model.serverBookPublishTarget = ServerBookPublishTarget(place: serverPlace, localFolder: nil)
                        }
                        if !sideHasUtilities {
                            let waiting = model.store.totalWaitingQuestions
                            Button(waiting > 0 ? "访客问题（\(waiting)）…" : "访客问题…", systemImage: "questionmark.bubble") {
                                model.serverQuestionsPlace = serverPlace
                            }
                        }
                    }
                    #if os(iOS)
                    if !isWide {
                        Divider()
                        Button("助手", systemImage: Talk.symbol) { model.talk.open() }
                        Button("打开文件", systemImage: "folder") { model.isPicking = true }
                        AddPlaceMenu { Label("添加来源", systemImage: "externaldrive.badge.plus") }
                        Button("回收站", systemImage: "trash") { model.section = .bin }
                        Button("设置", systemImage: "gearshape") { model.isSetting = true }
                    }
                    #endif
                }
            }
        }
        .sheet(isPresented: $showsCalendar) { MonthlyCalendarPopover().environment(model) }
        .sheet(item: $clash) { ClashScreen(copy: $0) }
        .renaming($renamingRecent)
    }

    private var content: some View {
        VStack(spacing: 30) {
            if showsTimeline {
                ShelfTimelineView().padding(.horizontal, margin)
            } else if isWide {
                grid
                HStack(alignment: .top, spacing: 56) {
                    recent
                    VStack(spacing: 30) { needs; sources }.frame(width: min(340, width * 0.32))
                }
                .padding(.horizontal, margin)
            } else {
                // 两层时底下已经空着一截。
                strip.padding(.bottom, model.books.count > 4 ? -20 : 0)
                VStack(spacing: 30) { needs; recent }.padding(.horizontal, margin)
            }
        }
    }

    // MARK: 封面

    /// 书多了放两层，封面小一点，一眼看得到六本。
    private var strip: some View {
        let tiers = model.books.count > 4 ? 2 : 1, gap: CGFloat = tiers > 1 ? 9 : 14, each: CGFloat = tiers > 1 ? 118 : 154
        // 每一层：封面，加上底下写字和空着的地方。
        let board = (each - gap * 2) / CoverArt.size.width * CoverArt.size.height, tier = board + 52
        let columns = stride(from: 0, to: model.books.count, by: tiers).map { Array(model.books[$0..<min($0 + tiers, model.books.count)]) }
        return ScrollView(.horizontal) {
            HStack(alignment: .top, spacing: 0) {
                if model.books.isEmpty {
                    BlankVolume(gap: gap).frame(width: each, alignment: .top)
                }
                ForEach(columns, id: \.first?.id) { column in
                    VStack(spacing: 0) {
                        ForEach(column) { Volume(book: $0, gap: gap).frame(width: each, height: tiers > 1 ? tier : nil, alignment: .top) }
                    }
                }
            }
            .padding(.horizontal, margin - gap)
            // 架子两头一直伸到屏幕外面。
            .background(alignment: .top) {
                ForEach(0..<tiers, id: \.self) { Hairline(use: .edge).padding(.horizontal, -400).offset(y: board + CGFloat($0) * tier) }
            }
            .padding(.top, 6)
            .scrollTargetLayout()
        }
        .scrollIndicators(.hidden)
        .scrollTargetBehavior(.viewAligned)
    }

    private var grid: some View {
        let count = max(3, min(6, Int((width - 2 * margin) / 150)))
        let rows = stride(from: 0, to: model.books.count, by: count).map { Array(model.books[$0..<min($0 + count, model.books.count)]) }
        // 书太多就先摆两层，不把“最近”挤到底下去。
        let isLong = rows.count > 2
        return VStack(spacing: 26) {
            if model.books.isEmpty {
                HStack(alignment: .bottom, spacing: 0) {
                    BlankVolume(gap: 16)
                    ForEach(1..<count, id: \.self) { _ in
                        VStack(spacing: 0) { Hairline(use: .edge); Color.clear.frame(height: 26) }
                    }
                }
            }
            ForEach(isLong && !showsAll ? Array(rows.prefix(2)) : rows, id: \.first?.id) { row in
                HStack(alignment: .bottom, spacing: 0) {
                    ForEach(row) { Volume(book: $0, gap: 16) }
                    // 没放满的一层，架子照样到头。
                    ForEach(row.count..<count, id: \.self) { _ in
                        VStack(spacing: 0) { Hairline(use: .edge); Color.clear.frame(height: 26) }
                    }
                }
            }
            if isLong {
                ChipButton(
                    showsAll ? "收起" : "全部 \(model.books.count) 本",
                    trailingSymbol: showsAll ? "chevron.up" : "chevron.down"
                ) {
                    Motion.run(Motion.list) { showsAll.toggle() }
                }
                .frame(maxWidth: .infinity, alignment: .trailing)
                .padding(.horizontal, 16)
                .padding(.top, -8)
            }
        }
        .padding(.horizontal, margin - 16)
        .padding(.top, 6)
    }

    // MARK: 下面几栏

    private var recent: some View {
        VStack(spacing: 4) {
            if !model.docs.isEmpty { Text("最近").sectionTitle(skin) }
            ForEach(Array(model.docs.prefix(isWide ? 10 : 12).enumerated()), id: \.element.id) { index, card in
                if index > 0 { Hairline() }
                HStack(spacing: 4) {
                    Button { model.show(card.id) } label: { DocRow(card: card, showsExcerpt: isWide) }.buttonStyle(.plain)
                    #if os(macOS)
                    if hoveredRecentId == card.id {
                        Menu {
                            DocMenu(card: card) { renamingRecent = card }
                        } label: {
                            Image(systemName: "ellipsis")
                                .font(.system(size: 12, weight: .semibold))
                                .foregroundStyle(skin.color(.ink2))
                                .frame(width: 24, height: 24)
                                .contentShape(.rect)
                                .pointerHover(cornerRadius: 5, wash: skin.color(.wash))
                        }
                        .menuStyle(.borderlessButton)
                        .menuIndicator(.hidden)
                        .fixedSize()
                        .accessibilityLabel("更多操作")
                    }
                    #endif
                }
                .onHover { over in
                    Motion.run(Motion.hover) {
                        if over { hoveredRecentId = card.id } else if hoveredRecentId == card.id { hoveredRecentId = nil }
                    }
                }
                .contextMenu { DocMenu(card: card) { renamingRecent = card } }
            }
        }
    }

    @ViewBuilder private var needs: some View {
        let held = model.places.filter { !(model.status[$0.id]?.held.isEmpty ?? true) }
        if !model.store.rescues.isEmpty || !model.broken.isEmpty || !model.clashes.isEmpty || !held.isEmpty {
            VStack(spacing: 4) {
                Text("需要你").sectionTitle(skin)
                ForEach(model.store.rescues) { one in
                    NeedRow(symbol: "doc.badge.ellipsis", title: "“\(one.name)”还没存进去") { Task { await model.resume(one) } }
                }
                ForEach(model.broken) { place in
                    NeedRow(symbol: place.symbol, title: model.complaint(of: place)) { model.placing = .mend(place) }
                }
                ForEach(model.clashes) { copy in
                    NeedRow(symbol: "doc.on.doc", title: "《\(model.clashName(copy))》两边都改过") { clash = copy }
                }
                ForEach(held) { HeldRow(place: $0) }
            }
        }
    }

    private var sources: some View {
        VStack(spacing: 4) {
            Text("来源").sectionTitle(skin)
            ForEach(Array(model.places.enumerated()), id: \.element.id) { index, place in
                if index > 0 { Hairline() }
                Button { model.section = .place(place.id) } label: { PlaceRow(place: place) }
                    .buttonStyle(.plain)
                    .contextMenu { PlaceMenu(place: place) }
            }
        }
    }
}

/// 立在架子上的一本，下面写着有几篇。
private struct Volume: View {
    let book: Book
    let gap: CGFloat
    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin
    @Environment(\.bookZoomNamespace) private var bookZoom
    @State private var isHovered = false

    private var isSyncing: Bool { model.status[book.place]?.isSyncing == true }

    var body: some View {
        Button {
            Motion.run(Motion.open) { model.section = .book(book.id) }
        } label: {
            VStack(spacing: 0) {
                coverArt
                    .padding(.horizontal, gap)
                    .offset(y: isHovered ? Motion.offset(-6) : 0)
                Hairline(use: .edge)
                HStack {
                    Text("\(book.count) 篇").font(skin.digits(13)).foregroundStyle(skin.color(.ink2))
                    Spacer()
                    // 来源都一样时不用说在哪里。
                    if model.showsPlaces, let place = model.place(book.place) {
                        Image(systemName: place.symbol).font(.system(size: 12)).foregroundStyle(skin.color(.ink3)).accessibilityHidden(true)
                    }
                }
                .padding(.horizontal, gap)
                .padding(.top, 10)
            }
            .contentShape(.rect)
        }
        .buttonStyle(PressLift())
        .contextMenu { BookMenu(book: book) }
        .accessibilityLabel("\(book.name)，\(book.count) 篇")
        .onHover { over in Motion.run(Motion.hover) { isHovered = over } }
    }

    @ViewBuilder private var coverArt: some View {
        let base = Cover(book: book)
            .overlay(alignment: .bottom) {
                CoverSyncEdge(isSyncing: isSyncing)
            }
        #if os(iOS)
        if let bookZoom, !Motion.isReduced {
            base.matchedTransitionSource(id: book.id, in: bookZoom)
        } else {
            base
        }
        #else
        base
        #endif
    }
}

/// 书架还没有书时放的一本空白封面，点一下直接新建第一篇。
private struct BlankVolume: View {
    let gap: CGFloat
    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin
    @State private var isHovered = false

    var body: some View {
        Button { Task { await model.newDoc() } } label: {
            VStack(spacing: 0) {
                RoundedRectangle(cornerRadius: min(skin.shape.radius, 6))
                    .fill(skin.color(.coverPaper))
                    .overlay {
                        RoundedRectangle(cornerRadius: min(skin.shape.radius, 6))
                            .strokeBorder(skin.color(.edge), style: StrokeStyle(lineWidth: 1, dash: [4, 3]))
                    }
                    .overlay {
                        Image(systemName: "plus")
                            .font(.system(size: 22, weight: .medium))
                            .foregroundStyle(skin.color(.ink3))
                    }
                    .aspectRatio(CoverArt.size, contentMode: .fit)
                    .shadow(color: .black.opacity(0.08), radius: 3, y: 2)
                    .padding(.horizontal, gap)
                    .offset(y: isHovered ? Motion.offset(-6) : 0)
                Hairline(use: .edge)
                HStack {
                    Text("新建").themed(.ui, 13, .ink2)
                    Spacer()
                }
                .padding(.horizontal, gap)
                .padding(.top, 10)
            }
            .contentShape(.rect)
        }
        .buttonStyle(PressLift())
        .accessibilityLabel("新建第一篇文档")
        .onHover { over in Motion.run(Motion.hover) { isHovered = over } }
    }
}

/// 同步进行中时封面底边一条细线走过，传完淡掉。
private struct CoverSyncEdge: View {
    let isSyncing: Bool
    @Environment(\.skin) private var skin

    var body: some View {
        TimelineView(.animation(minimumInterval: 1.0 / 30.0, paused: !isSyncing)) { timeline in
            GeometryReader { geo in
                let w = geo.size.width
                let seg = max(18, w * 0.36)
                let t = timeline.date.timeIntervalSinceReferenceDate.truncatingRemainder(dividingBy: 1.1) / 1.1
                let x = Motion.isReduced ? 0 : CGFloat(t) * (w + seg) - seg
                Capsule()
                    .fill(skin.color(.accent))
                    .frame(width: Motion.isReduced ? w : seg, height: 2)
                    .offset(x: x)
            }
        }
        .frame(height: 2)
        .clipShape(.rect(cornerRadius: 1))
        .opacity(isSyncing ? 1 : 0)
        .motion(Motion.fade, snappy: false, value: isSyncing)
        .allowsHitTesting(false)
    }
}

/// 按下去时从架子上抽出来一点。
private struct PressLift: ButtonStyle {
    func makeBody(configuration: Configuration) -> some View {
        configuration.label
            .offset(y: configuration.isPressed ? Motion.offset(-5) : 0)
            .motion(Motion.hover, value: configuration.isPressed)
    }
}

extension EnvironmentValues {
    @Entry var bookZoomNamespace: Namespace.ID?
}

struct NeedRow: View {
    let symbol: String
    let title: String
    let action: () -> Void
    @Environment(\.skin) private var skin

    var body: some View {
        Button(action: action) {
            HStack(spacing: 12) {
                Image(systemName: symbol).frame(width: 22).foregroundStyle(skin.color(.need))
                Text(title).themed(.ui, 15, weight: 550).multilineTextAlignment(.leading)
                Spacer()
                Image(systemName: "chevron.right").font(.footnote.weight(.semibold)).foregroundStyle(skin.color(.ink3))
            }
            .padding(.vertical, 11)
            .contentShape(.rect)
        }
        .buttonStyle(.plain)
    }
}
