import MarkioLibrary
import MarkioText
import SwiftUI

/// 侧栏里几种看法共用的一行。
struct SideLine<Icon: View, Trailing: View>: View {
    let name: Text
    var depth = 0
    var isOn = false
    var isStrong = false
    @ViewBuilder var icon: Icon
    @ViewBuilder var trailing: Trailing
    @Environment(\.skin) private var skin

    #if os(macOS)
    static var size: CGFloat { 13.5 }
    #else
    static var size: CGFloat { 15.5 }
    #endif

    var body: some View {
        HStack(spacing: 6) {
            icon.foregroundStyle(skin.color(isOn ? .sideWashInk : .sideInk2)).frame(width: 18).accessibilityHidden(true)
            name.themed(.ui, Self.size, weight: isStrong ? 600 : 400, isOn ? .sideWashInk : .sideInk).lineLimit(1)
            Spacer(minLength: 4)
            trailing
        }
        .padding(.leading, 8 + CGFloat(depth) * 16).padding(.trailing, 8)
        .frame(maxHeight: .infinity)
        .background(isOn ? skin.color(.sideWash) : .clear, in: .rect(cornerRadius: min(skin.shape.radius, 7)))
        .padding(.horizontal, 8).padding(.vertical, 0.5)
        .contentShape(.rect)
    }
}

/// 全部标签，照 `/` 分层。点一个，在下面列出带它的文档。
struct TagsPane: View {
    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin
    @State private var open: Set<String> = []
    @State private var docs: [String: [DocCard]] = [:]
    /// 正在给哪一个改名。
    @State private var renaming: String?
    @State private var name = ""
    @State private var mergingTags: TagMergeAsk?

    private struct TagMergeAsk: Identifiable {
        let from: String
        let to: String
        let count: Int
        var id: String { "\(from)->\(to)" }
    }

    private enum Row: Identifiable {
        case tag(name: String, short: String, depth: Int, count: Int?, isOpen: Bool)
        case doc(DocCard, tag: String, depth: Int)

        var id: String {
            switch self {
            case let .tag(name, _, _, _, _): "#" + name
            case let .doc(card, tag, _): tag + " " + card.id.uuidString
            }
        }
    }

    private var rows: [Row] {
        let counts = Dictionary(model.tags.map { ($0.name, $0.count) }) { first, _ in first }
        // 只写了 `#项目/甲` 的，外面那层“项目”也要有。
        var names = Set(counts.keys), below: [String: [String]] = [:]
        for name in counts.keys {
            var parts = name.split(separator: "/")
            while parts.count > 1 { parts.removeLast(); names.insert(parts.joined(separator: "/")) }
        }
        for name in names { below[name.split(separator: "/").dropLast().joined(separator: "/"), default: []].append(name) }
        var out: [Row] = []
        func add(_ above: String, _ depth: Int) {
            for name in (below[above] ?? []).sorted(by: { $0.localizedStandardCompare($1) == .orderedAscending }) {
                let isOpen = open.contains(name)
                out.append(.tag(name: name, short: name.split(separator: "/").last.map(String.init) ?? name, depth: depth, count: counts[name], isOpen: isOpen))
                guard isOpen else { continue }
                add(name, depth + 1)
                out += (docs[name] ?? []).map { .doc($0, tag: name, depth: depth + 1) }
            }
        }
        add("", 0)
        return out
    }

    var body: some View {
        VStack(spacing: 0) {
            if let report = model.side.sweep.report { ReportBox(report: report).padding(.top, 4) }
            list
        }
        .alert("标签改名", isPresented: .init { renaming != nil } set: { if !$0 { renaming = nil } }, presenting: renaming) { old in
            TextField("名字", text: $name)
            Button("取消", role: .cancel) {}
            Button("改名") { model.side.sweep.rename(tag: old, to: name, model) }
        }
        .alert("合并标签", isPresented: .init { mergingTags != nil } set: { if !$0 { mergingTags = nil } }, presenting: mergingTags) { ask in
            Button("取消", role: .cancel) {}
            Button("并进去") { model.side.sweep.rename(tag: ask.from, to: ask.to, model) }
        } message: { ask in
            Text("把 #\(ask.from) 并进 #\(ask.to)（改 \(ask.count) 篇）？")
        }
    }

    private var list: some View {
        let rows = rows
        return Rows(items: rows, height: TreeView.height) { row in
            switch row {
            case let .tag(name, short, depth, count, isOpen):
                Button { toggle(name) } label: {
                    SideLine(name: Text(short), depth: depth) {
                        Image(systemName: "chevron.right").font(.system(size: 9, weight: .bold)).rotationEffect(.degrees(isOpen ? 90 : 0))
                    } trailing: {
                        if let count { Text(count, format: .number).font(skin.digits(12)).foregroundStyle(skin.color(.sideInk2)) }
                    }
                }
                .buttonStyle(.plain)
                .draggable(name)
                .dropDestination(for: String.self) { dropped, _ in
                    guard !model.writable.isEmpty, let source = dropped.first, source != name, !name.hasPrefix(source + "/") else { return false }
                    let affected = model.tags.first { $0.name == source }?.count ?? 0
                    mergingTags = TagMergeAsk(from: source, to: name, count: affected)
                    return true
                }
                .contextMenu {
                    if !model.writable.isEmpty { Button("改名", systemImage: "pencil") { (self.name, renaming) = (name, name) } }
                    Button("拷贝", systemImage: "doc.on.doc") { Clipboard.put("#" + name) }
                }
                .accessibilityLabel("标签 \(name)，\(count ?? 0) 篇").accessibilityValue(isOpen ? "展开着" : "收着")
            case let .doc(card, _, depth):
                Button { model.show(card.id, isPassing: true) } label: {
                    SideLine(name: Text(card.name), depth: depth, isOn: model.doc == card.id) { Image(systemName: "doc.text").font(.system(size: 13)) } trailing: {}
                }
                .buttonStyle(.plain)
                .contextMenu { TreeMenu(files: [Where(place: card.place, path: card.path)]) }
            }
        }
        .overlay { if rows.isEmpty, model.isLoaded { ContentUnavailableView("还没有标签", systemImage: "number") } }
        .task(id: model.docs) { for name in open { await load(name) } }
        .onChange(of: model.side.tag, initial: true) {
            guard let tag = model.side.tag else { return }
            model.side.tag = nil
            var parts = tag.split(separator: "/")
            while !parts.isEmpty {
                open.insert(parts.joined(separator: "/"))
                parts.removeLast()
            }
            Task { await load(tag) }
        }
    }

    private func toggle(_ name: String) {
        if open.remove(name) != nil { return }
        open.insert(name)
        Task { await load(name) }
    }

    private func load(_ name: String) async {
        // 里面一层的标签在它自己那里列，这里只列正好带这一个的。
        docs[name] = await model.attempt { try await model.library.docs(tagged: name) } ?? docs[name]
    }
}

/// 没做完的事，按日子分成四组：过了 / 今天 / 以后 / 没定日子。
struct TodosPane: View {
    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin
    @State private var chores = Chores()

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
        ScrollView {
            LazyVStack(alignment: .leading, spacing: 0) {
                ForEach(bucketedTodos, id: \.bucket) { section in
                    Text(section.bucket.displayTitle)
                        .themed(.ui, SideLine<EmptyView, EmptyView>.size - 1, weight: 600, section.bucket == .over ? .bad : .sideInk2)
                        .lineLimit(1)
                        .padding(.horizontal, 18).padding(.top, 12).padding(.bottom, 4)
                    ForEach(section.items, id: \.todo.id) { pair in
                        row(pair.todo, parsed: pair.parsed, isOver: section.bucket == .over)
                    }
                }
            }
            .padding(.bottom, 12)
        }
        .overlay { if chores.groups?.isEmpty == true { ContentUnavailableView("没有没做完的事", systemImage: "checkmark.circle") } }
        .task(id: model.docs) {
            await chores.load(model)
            await TodoReminderCenter.shared.syncReminders(todos: (chores.groups ?? []).flatMap(\.todos))
        }
        .onDisappear { Task { await chores.save() } }
    }

    private func row(_ todo: Todo, parsed: TaskDates.ParsedTask, isOver: Bool) -> some View {
        let isDone = chores.ticked.contains(todo.id)
        let today = Templates.Moment.from(.now).day
        return HStack(alignment: .firstTextBaseline, spacing: 8) {
            Button { Motion.run(Motion.image) { chores.tick(todo) } } label: {
                Image(systemName: isDone ? "checkmark.square.fill" : "square").font(.system(size: 14)).foregroundStyle(skin.color(isDone ? .accent : .sideInk2)).frame(width: 20, height: 22).contentShape(.rect)
            }
            .disabled(!model.isWritable(todo.card.place))
            .accessibilityLabel(isDone ? "还没做完：\(parsed.show)" : "做完了：\(parsed.show)")
            Button { model.show(todo.card.id, at: todo.mark..<todo.mark, isPassing: true) } label: {
                VStack(alignment: .leading, spacing: 2) {
                    Text(parsed.show.isEmpty ? todo.text : parsed.show)
                        .strikethrough(isDone)
                        .themed(.ui, SideLine<EmptyView, EmptyView>.size, isDone ? .sideInk2 : .sideInk)
                        .lineLimit(3)
                    HStack(spacing: 6) {
                        Text(todo.card.name).themed(.ui, 11.5, .sideInk2).lineLimit(1)
                        if let d = parsed.day {
                            Text(parsed.at.map { "\(d.formatted) \($0)" } ?? d.formatted)
                                .font(skin.digits(11))
                                .foregroundStyle(skin.color(isOver ? .bad : .accent))
                        }
                    }
                }
                .frame(maxWidth: .infinity, alignment: .leading).contentShape(.rect)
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
        .padding(.leading, 16).padding(.trailing, 14).padding(.vertical, 3)
    }
}
