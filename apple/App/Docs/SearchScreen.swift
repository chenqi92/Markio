import MarkioLibrary
import MarkioText
import SwiftUI

struct SavedSearchItem: Codable, Identifiable, Equatable {
    let id: String
    let words: String
    let glob: String
    var placeId: String?
    var bookFolder: String?
    var tag: String?
}

@MainActor
enum SavedSearchStore {
    private static let key = "savedSearches.v2"

    static func load() -> [SavedSearchItem] {
        guard let data = UserDefaults.standard.data(forKey: key),
              let list = try? JSONDecoder().decode([SavedSearchItem].self, from: data)
        else { return [] }
        return list
    }

    @discardableResult
    static func save(words: String, glob: String = "", placeId: Place.ID? = nil, bookFolder: String? = nil, tag: String? = nil) -> [SavedSearchItem] {
        let w = words.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !w.isEmpty else { return load() }
        var list = load()
        let id = "\(w)|\(glob)|\(placeId?.uuidString ?? "")|\(bookFolder ?? "")|\(tag ?? "")"
        list.removeAll { $0.id == id }
        list.insert(SavedSearchItem(id: id, words: w, glob: glob, placeId: placeId?.uuidString, bookFolder: bookFolder, tag: tag), at: 0)
        if list.count > 20 { list = Array(list.prefix(20)) }
        if let data = try? JSONEncoder().encode(list) { UserDefaults.standard.set(data, forKey: key) }
        return list
    }

    @discardableResult
    static func remove(id: String) -> [SavedSearchItem] {
        var list = load()
        list.removeAll { $0.id == id }
        if let data = try? JSONEncoder().encode(list) { UserDefaults.standard.set(data, forKey: key) }
        return list
    }
}

enum SearchTimeSpan: String, CaseIterable {
    case all = "任何时间"
    case week = "近 7 天"
    case month = "近 30 天"

    var seconds: TimeInterval? {
        switch self {
        case .all: nil
        case .week: 7 * 86400
        case .month: 30 * 86400
        }
    }
}

struct SearchScreen: View {
    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin
    @State private var words = ""
    @State private var found: [Found]?
    @State private var isSearching = true
    @State private var quotes = Quotes()
    @State private var filterPlace: Place.ID?
    @State private var filterBookFolder: String?
    @State private var filterTag: String?
    @State private var filterTime = SearchTimeSpan.all
    @State private var savedSearches = SavedSearchStore.load()
    @State private var showsTagTreeSheet = false

    private var filteredFound: [Found]? {
        guard let found else { return nil }
        let nowRef = Date.now.timeIntervalSinceReferenceDate
        return found.filter { hit in
            if let filterPlace, hit.card.place != filterPlace { return false }
            if let filterBookFolder, hit.card.folder != filterBookFolder && !hit.card.folder.hasPrefix(filterBookFolder + "/") { return false }
            if let span = filterTime.seconds, nowRef - hit.card.modified.timeIntervalSinceReferenceDate > span { return false }
            return true
        }
    }

    var body: some View {
        List {
            filterStrip
                .listRowBackground(Color.clear)
                .listRowSeparator(.hidden)
                .listRowInsets(EdgeInsets(top: 4, leading: 0, bottom: 4, trailing: 0))

            if let hits = filteredFound {
                ForEach(quotes.found) { one in
                    Button { model.show(one.card.id, at: one.range) } label: { QuoteRow(cited: one, question: quotes.asked, size: 15.5, lines: 4).padding(.vertical, 6) }
                        .buttonStyle(.plain)
                        .listRowBackground(skin.color(.page))
                        .ruled(isFirst: one.id == quotes.found.first?.id)
                }
                ForEach(hits) { hit in
                    Button { model.show(hit.card.id, at: hit.jumpRange) } label: { FoundRow(found: hit) }
                        .buttonStyle(.plain)
                        .listRowBackground(Color.clear)
                        .ruled(isFirst: hit.id == hits.first?.id)
                }
            } else {
                if !savedSearches.isEmpty {
                    Section("存下来的搜索") {
                        ForEach(savedSearches) { item in
                            Button {
                                words = item.words
                                filterPlace = item.placeId.flatMap(UUID.init(uuidString:))
                                filterBookFolder = item.bookFolder
                                filterTag = item.tag
                            } label: {
                                HStack {
                                    Image(systemName: "pin").font(.system(size: 12)).foregroundStyle(skin.color(.ink3))
                                    Text(item.words).themed(.ui, 15, weight: 500, .ink)
                                    Spacer()
                                }
                            }
                            .buttonStyle(.plain)
                            .swipeActions {
                                Button("删除", role: .destructive) { savedSearches = SavedSearchStore.remove(id: item.id) }
                            }
                            .listRowBackground(Color.clear)
                        }
                    }
                }
                if !model.tags.isEmpty {
                    Tags { showsTagTreeSheet = true }
                        .listRowBackground(Color.clear).listRowSeparator(.hidden).listRowInsets(EdgeInsets())
                }
                let recent = model.docs.filter { $0.opened != nil }.prefix(12)
                ForEach(recent) { card in
                    Button { model.show(card.id) } label: { DocRow(card: card, showsExcerpt: false) }
                        .buttonStyle(.plain)
                        .listRowBackground(Color.clear)
                        .ruled(isFirst: card.id == recent.first?.id)
                }
            }
        }
        .listStyle(.plain)
        .scrollContentBackground(.hidden)
        .background(skin.color(.list).ignoresSafeArea())
        .overlay { if filteredFound?.isEmpty == true, quotes.found.isEmpty { ContentUnavailableView.search(text: words) } }
        .screenTitle("搜索")
        .searchable(text: $words, isPresented: $isSearching, prompt: "搜索全部来源")
        .sheet(isPresented: $showsTagTreeSheet) {
            NavigationStack {
                TagsPane()
                    .navigationTitle("全部标签")
                    #if os(iOS)
                    .navigationBarTitleDisplayMode(.inline)
                    #endif
            }
            .environment(model)
        }
        .task(id: words) { await quotes.look(words, in: filterPlace.map(Scope.place) ?? .all, model) }
        .task(id: SearchAsk(words: words, place: filterPlace, tag: filterTag)) {
            let words = words.trimmingCharacters(in: .whitespacesAndNewlines)
            guard !words.isEmpty else { return found = nil }
            try? await Task.sleep(for: .milliseconds(120))
            guard !Task.isCancelled else { return }
            var hits = await model.attempt { try await model.library.search(words, in: filterPlace) } ?? []
            if let filterTag, let taggedDocs = try? await model.library.docs(tagged: filterTag) {
                let allowed = Set(taggedDocs.map(\.id))
                hits = hits.filter { allowed.contains($0.card.id) }
            }
            if !Task.isCancelled { found = hits }
        }
    }

    private struct SearchAsk: Equatable {
        var words: String
        var place: Place.ID?
        var tag: String?
    }

    private var filterStrip: some View {
        ScrollView(.horizontal) {
            HStack(spacing: 8) {
                if model.places.count > 1 {
                    Menu {
                        Button("全部来源") { filterPlace = nil }
                        ForEach(model.places) { p in Button(p.name) { filterPlace = p.id } }
                    } label: { chip(filterPlace.flatMap(model.place)?.name ?? "来源", isActive: filterPlace != nil) }
                }
                if !model.books.isEmpty {
                    Menu {
                        Button("全部文集") { filterBookFolder = nil }
                        ForEach(model.books) { b in Button(b.name) { filterBookFolder = b.folder } }
                    } label: { chip(filterBookFolder ?? "文集", isActive: filterBookFolder != nil) }
                }
                if !model.tags.isEmpty {
                    Menu {
                        Button("全部标签") { filterTag = nil }
                        ForEach(model.tags.prefix(30)) { t in Button("#" + t.name) { filterTag = t.name } }
                    } label: { chip(filterTag.map { "#" + $0 } ?? "标签", isActive: filterTag != nil) }
                }
                Menu {
                    ForEach(SearchTimeSpan.allCases, id: \.self) { t in Button(t.rawValue) { filterTime = t } }
                } label: { chip(filterTime.rawValue, isActive: filterTime != .all) }

                if !words.trimmingCharacters(in: .whitespaces).isEmpty {
                    Button {
                        savedSearches = SavedSearchStore.save(words: words, placeId: filterPlace, bookFolder: filterBookFolder, tag: filterTag)
                    } label: { chip("存下搜索", isActive: false) }
                    .buttonStyle(.plain)
                }
            }
            .padding(.horizontal, 20)
        }
        .scrollIndicators(.hidden)
    }

    private func chip(_ title: String, isActive: Bool) -> some View {
        Text(title)
            .themed(.ui, 13, weight: isActive ? 600 : 400, isActive ? .onAccent : .ink2)
            .padding(.horizontal, 11).padding(.vertical, 6)
            .background(skin.color(isActive ? .accent : .sunk), in: Capsule())
    }
}

/// 手机上没有侧栏，标签在这里，也能展开整棵标签树改名合并。
private struct Tags: View {
    let showAllTree: () -> Void
    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin

    var body: some View {
        ScrollView(.horizontal) {
            HStack(spacing: 8) {
                Button(action: showAllTree) {
                    Label("标签树", systemImage: "list.bullet.indent")
                        .themed(.ui, 14, weight: 550, .ink)
                        .padding(.horizontal, 13).frame(minHeight: 36)
                        .background(skin.color(.sunk), in: .rect(cornerRadius: min(skin.shape.radius, 18)))
                        .frame(minHeight: 44).contentShape(.rect)
                }
                .buttonStyle(.plain)

                ForEach(model.tags.prefix(30)) { tag in
                    Button { model.section = .tag(tag.name) } label: {
                        Text("#" + tag.name).themed(.ui, 14.5, weight: 500, .ink2)
                            .padding(.horizontal, 13).frame(minHeight: 36)
                            .background(skin.color(.sunk), in: .rect(cornerRadius: min(skin.shape.radius, 18)))
                            .frame(minHeight: 44).contentShape(.rect)
                    }
                    .buttonStyle(.plain)
                    .accessibilityLabel("标签 \(tag.name)，\(tag.count) 篇")
                }
            }
            .padding(.horizontal, 20)
        }
        .scrollIndicators(.hidden)
    }
}

/// 找到的一处，命中的字垫着荧光。
struct FoundRow: View {
    let found: Found
    @Environment(\.skin) private var skin

    var body: some View {
        VStack(alignment: .leading, spacing: 4) {
            // 命中的就是标题时，标在标题上，底下换成开头几句。
            let isTitle = found.snippet == found.card.name, below = isTitle ? AttributedString(found.card.lead) : found.marked(skin)
            Text(isTitle ? found.marked(skin) : AttributedString(found.card.name)).themed(.text, skin.type.rowSize, weight: 600).lineLimit(1)
            if !below.characters.isEmpty { Text(below).themed(.ui, 14, .ink2).lineLimit(isTitle ? 2 : 3).lineSpacing(3) }
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .padding(.vertical, 6)
        .contentShape(.rect)
    }

}

extension Found {
    /// 前后文，找到的字标出来。
    func marked(_ skin: Skin) -> AttributedString {
        var text = AttributedString(snippet)
        for mark in marks {
            guard let range = Range(NSRange(mark), in: text) else { continue }
            text[range].backgroundColor = skin.color(.mark)
            text[range].foregroundColor = skin.color(.ink)
        }
        return text
    }
}

struct TodoScreen: View {
    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin
    @State private var chores = Chores()

    #if os(macOS)
    private static let box: CGFloat = 16, reach: CGFloat = 32
    /// 电脑上的列表自己先缩进 8。
    private static let lead: CGFloat = 12
    #else
    private static let box: CGFloat = 20, reach: CGFloat = 44
    private static let lead: CGFloat = 20
    #endif

    private var bucketedTodos: [(bucket: TaskDates.Bucket, items: [(todo: Todo, parsed: TaskDates.ParsedTask)])] {
        let all = (chores.groups ?? []).flatMap(\.todos)
        guard !all.isEmpty else { return [] }
        let now = Templates.Moment.from(.now)
        var map: [TaskDates.Bucket: [(Todo, TaskDates.ParsedTask)]] = [:]
        for todo in all {
            let p = TaskDates.parse(todo.text)
            let b = TaskDates.group(day: p.day, at: p.at, now: now)
            map[b, default: []].append((todo, p))
        }
        return [TaskDates.Bucket.over, .today, .later, .none].compactMap { b in
            guard let items = map[b], !items.isEmpty else { return nil }
            return (b, items)
        }
    }

    var body: some View {
        List {
            ForEach(bucketedTodos, id: \.bucket) { section in
                Section {
                    ForEach(section.items, id: \.todo.id) { pair in
                        row(pair.todo, parsed: pair.parsed, isOver: section.bucket == .over)
                            .ruled(isFirst: pair.todo.id == section.items.first?.todo.id)
                            .listRowSeparator(pair.todo.id == section.items.last?.todo.id ? .hidden : .automatic, edges: .bottom)
                    }
                } header: {
                    Text(section.bucket.displayTitle).themed(.ui, 13, weight: 600, section.bucket == .over ? .bad : .ink2)
                        #if os(macOS)
                        .padding(.leading, Self.lead)
                        #endif
                }
            }
        }
        .listStyle(.plain)
        .scrollContentBackground(.hidden)
        .background(skin.color(.list).ignoresSafeArea())
        .overlay { if chores.groups?.isEmpty == true { ContentUnavailableView("没有没做完的事", systemImage: "checkmark.circle") } }
        .screenTitle("待办")
        .task(id: model.docs) {
            await chores.load(model)
            await TodoReminderCenter.shared.syncReminders(todos: (chores.groups ?? []).flatMap(\.todos))
        }
        .onDisappear { Task { await chores.save() } }
    }

    private func row(_ todo: Todo, parsed: TaskDates.ParsedTask, isOver: Bool) -> some View {
        let isDone = chores.ticked.contains(todo.id), shape = RoundedRectangle(cornerRadius: min(skin.shape.radius, 5))
        let today = Templates.Moment.from(.now).day
        // 方框画得小，点得着的地方大。
        return HStack(alignment: .top, spacing: 0) {
            Button { Motion.run(Motion.image) { chores.tick(todo) } } label: {
                shape.fill(isDone ? skin.color(.accent) : .clear)
                    .overlay {
                        if isDone { Image(systemName: "checkmark").font(.system(size: Self.box * 0.6, weight: .bold)).foregroundStyle(skin.color(.onAccent)) } else {
                            shape.strokeBorder(skin.color(model.isWritable(todo.card.place) ? .edge : .line), lineWidth: 1.6)
                        }
                    }
                    .frame(width: Self.box, height: Self.box).frame(width: Self.reach, height: Self.reach).contentShape(.rect)
            }
            .disabled(!model.isWritable(todo.card.place))
            .accessibilityLabel(isDone ? "还没做完：\(parsed.show)" : "做完了：\(parsed.show)")
            Button { model.show(todo.card.id, at: todo.mark..<todo.mark) } label: {
                VStack(alignment: .leading, spacing: 3) {
                    Text(parsed.show.isEmpty ? todo.text : parsed.show).strikethrough(isDone).themed(.text, skin.type.rowSize, isDone ? .ink3 : .ink)
                    HStack(spacing: 8) {
                        Text(todo.card.name).themed(.ui, 12.5, .ink3).lineLimit(1)
                        if let d = parsed.day {
                            Text(parsed.at.map { "\(d.formatted) \($0)" } ?? d.formatted)
                                .font(skin.digits(12))
                                .foregroundStyle(skin.color(isOver ? .bad : .accent))
                        }
                    }
                }
                .frame(maxWidth: .infinity, minHeight: Self.box, alignment: .leading)
                .padding(.vertical, (Self.reach - Self.box) / 2).contentShape(.rect)
            }
        }
        .buttonStyle(.plain)
        .contextMenu {
            if model.isWritable(todo.card.place) {
                let nowMoment = Templates.Moment.from(.now)
                Button("今天") { Task { await model.setTodoDate(todo, day: today, at: parsed.at) } }
                Button("明天") { Task { await model.setTodoDate(todo, day: today.addingDays(1), at: parsed.at) } }
                if let nextMonToken = TaskDates.complete("下周一", now: nowMoment),
                   let nextMon = CalendarDay.parse(String(nextMonToken.dropFirst())) {
                    Button("下周一") { Task { await model.setTodoDate(todo, day: nextMon, at: parsed.at) } }
                }
                if parsed.day != nil {
                    Divider()
                    Button("去掉日子") { Task { await model.setTodoDate(todo, day: nil, at: nil) } }
                }
            }
        }
        .listRowInsets(EdgeInsets(top: 0, leading: Self.lead - (Self.reach - Self.box) / 2, bottom: 0, trailing: 20))
        .listRowBackground(Color.clear)
    }
}
