import MarkioLibrary
import SwiftUI

struct ShelfScreen: View {
    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin
    @State private var isSetting = false
    @State private var width: CGFloat = 0
    @State private var clash: DocCard?

    @State private var adding: AddingPlace?

    private var isWide: Bool { width >= 760 }
    private var margin: CGFloat { width < 500 ? 20 : 32 }

    var body: some View {
        ScrollView {
            if model.isLoaded { content.padding(.top, 14).padding(.bottom, 48) }
        }
        .background(skin.color(.page).ignoresSafeArea())
        .onGeometryChange(for: CGFloat.self) { $0.size.width } action: { width = $0 }
        .screenTitle("书架")
        .refreshable { for place in model.places { await model.attempt { try await model.library.refresh(place.id) } } }
        .toolbar {
            ToolbarItemGroup(placement: .primaryAction) {
                Button("新建", systemImage: "plus") { Task { await model.newDoc() } }
                #if os(iOS)
                if !isWide {
                    Menu("更多", systemImage: "ellipsis") {
                        Button("今日笔记", systemImage: "calendar") { Task { await model.today() } }
                        AddPlaceMenu(adding: $adding) { Label("添加来源", systemImage: "externaldrive.badge.plus") }
                        Button("回收站", systemImage: "trash") { model.section = .bin }
                        Button("设置", systemImage: "gearshape") { isSetting = true }
                    }
                }
                #endif
            }
        }
        .addingPlace($adding)
        .sheet(isPresented: $isSetting) { NavigationStack { SettingsScreen() } }
        .sheet(item: $clash) { ClashScreen(copy: $0) }
    }

    private var content: some View {
        VStack(spacing: 30) {
            if isWide {
                grid
                HStack(alignment: .top, spacing: 56) {
                    recent
                    VStack(spacing: 30) { needs; sources }.frame(width: min(340, width * 0.32))
                }
                .padding(.horizontal, margin)
            } else {
                strip
                VStack(spacing: 30) { needs; recent }.padding(.horizontal, margin)
            }
        }
    }

    // MARK: 封面

    private var strip: some View {
        ScrollView(.horizontal) {
            HStack(alignment: .bottom, spacing: 0) {
                ForEach(model.books) { Volume(book: $0, gap: 14).frame(width: 154) }
            }
            .padding(.horizontal, margin - 14)
            // 架子两头一直伸到屏幕外面。
            .background(alignment: .top) { Hairline(use: .edge).padding(.horizontal, -400).offset(y: 126 / CoverArt.size.width * CoverArt.size.height) }
            .padding(.top, 6)
            .scrollTargetLayout()
        }
        .scrollIndicators(.hidden)
        .scrollTargetBehavior(.viewAligned)
    }

    private var grid: some View {
        let count = max(3, min(6, Int((width - 2 * margin) / 150)))
        let rows = stride(from: 0, to: model.books.count, by: count).map { Array(model.books[$0..<min($0 + count, model.books.count)]) }
        return VStack(spacing: 26) {
            ForEach(rows, id: \.first?.id) { row in
                HStack(alignment: .bottom, spacing: 0) {
                    ForEach(row) { Volume(book: $0, gap: 16) }
                    // 没放满的一层，架子照样到头。
                    ForEach(row.count..<count, id: \.self) { _ in
                        VStack(spacing: 0) { Hairline(use: .edge); Color.clear.frame(height: 26) }
                    }
                }
            }
        }
        .padding(.horizontal, margin - 16)
        .padding(.top, 6)
    }

    // MARK: 下面几栏

    private var recent: some View {
        VStack(spacing: 4) {
            Text("最近").sectionTitle(skin)
            ForEach(Array(model.docs.prefix(isWide ? 10 : 12).enumerated()), id: \.element.id) { index, card in
                if index > 0 { Hairline() }
                Button { model.show(card.id) } label: { DocRow(card: card, showsExcerpt: isWide) }.buttonStyle(.plain)
            }
        }
    }

    @ViewBuilder private var needs: some View {
        let held = model.places.filter { !(model.status[$0.id]?.held.isEmpty ?? true) }
        if !model.clashes.isEmpty || !held.isEmpty {
            VStack(spacing: 4) {
                Text("需要你").sectionTitle(skin)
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
    @State private var isHovered = false

    var body: some View {
        Button { model.section = .book(book.id) } label: {
            VStack(spacing: 0) {
                Cover(book: book).padding(.horizontal, gap).offset(y: isHovered ? -6 : 0)
                Hairline(use: .edge)
                HStack {
                    Text("\(book.count) 篇").font(skin.digits(13)).foregroundStyle(skin.color(.ink2))
                    Spacer()
                    if let place = model.place(book.place) {
                        Image(systemName: place.symbol).font(.system(size: 12)).foregroundStyle(skin.color(.ink3)).accessibilityHidden(true)
                    }
                }
                .padding(.horizontal, gap)
                .padding(.top, 10)
            }
            .contentShape(.rect)
        }
        .buttonStyle(PressLift())
        .accessibilityLabel("\(book.name)，\(book.count) 篇")
        .onHover { over in withAnimation(.snappy(duration: 0.22)) { isHovered = over } }
    }
}

/// 按下去时从架子上抽出来一点。
private struct PressLift: ButtonStyle {
    @Environment(\.accessibilityReduceMotion) private var isStill

    func makeBody(configuration: Configuration) -> some View {
        configuration.label
            .offset(y: configuration.isPressed && !isStill ? -5 : 0)
            .animation(.snappy(duration: 0.18), value: configuration.isPressed)
    }
}

struct NeedRow: View {
    let symbol: String
    let title: String
    let action: () -> Void
    @Environment(\.skin) private var skin

    var body: some View {
        Button(action: action) {
            HStack(spacing: 12) {
                Image(systemName: symbol).foregroundStyle(skin.color(.need))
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
