import MarkioLibrary
import MarkioText
import SwiftUI

/// 快速打开：打几个字找文件；`>` 做一件事，`:` 跳到第几行，`#` 跳到哪一节，`@` 找标签。
struct QuickOpen: View {
    /// 一打开就填着什么。
    struct Ask: Hashable { var words = "" }

    @Environment(AppModel.self) private var model
    @Environment(Seat.self) private var seat
    @Environment(\.skin) private var skin
    @Environment(\.openWindow) private var openWindow
    @State private var words: String
    @State private var files: [File] = []
    @State private var found: [Item] = []
    @State private var at = 0
    @FocusState private var isTyping: Bool

    init(_ ask: Ask) { _words = State(initialValue: ask.words) }

    /// 能打开的一个文件。
    struct File: Sendable {
        var id: DocID?
        var place: Place.ID?
        var path: String
        var name: String
        /// 最近打开过的排第几。
        var recent: Int?
    }

    struct Item: Identifiable {
        let id: String
        let name: AttributedString
        var note = ""
        let symbol: String
        /// 按住 command 是在新窗口打开。
        let act: @MainActor (Bool) -> Void
    }

    #if os(macOS)
    private static let height: CGFloat = 34
    #else
    private static let height: CGFloat = 44
    #endif
    private nonisolated static let most = 60

    var body: some View {
        VStack(spacing: 0) {
            TextField("文件名", text: $words)
                .textFieldStyle(.plain).focused($isTyping).themed(.ui, 18, .ink)
                .padding(.horizontal, 18).frame(height: 52)
                .onSubmit { pick(at) }
                .onKeyPress(keys: [.upArrow, .downArrow, .escape, .return], phases: [.down, .repeat], action: press)
            if !found.isEmpty {
                Hairline()
                Rows(items: found, height: Self.height, goal: found.indices.contains(at) ? RowGoal(id: found[at].id) : nil) { row($0) }
                    .frame(height: min(CGFloat(found.count), 10) * Self.height)
                    .padding(.vertical, 6)
            }
        }
        .frame(maxWidth: 580)
        .background(skin.color(.raised), in: .rect(cornerRadius: skin.shape.radiusLarge))
        .clipShape(.rect(cornerRadius: skin.shape.radiusLarge))
        .overlay { RoundedRectangle(cornerRadius: skin.shape.radiusLarge).strokeBorder(skin.color(.line), lineWidth: 1) }
        .shadow(color: .black.opacity(0.22), radius: 28, y: 12)
        .task {
            isTyping = true
            await gather()
        }
        .task(id: words) { await look() }
        .accessibilityAddTraits(.isModal)
    }

    private func row(_ item: Item) -> some View {
        let isOn = found.indices.contains(at) && found[at].id == item.id
        return Button { run(item) } label: {
            HStack(spacing: 10) {
                Image(systemName: item.symbol).font(.system(size: 13)).foregroundStyle(skin.color(isOn ? .washInk : .ink2)).frame(width: 18).accessibilityHidden(true)
                Text(item.name).themed(.ui, 14.5, isOn ? .washInk : .ink).lineLimit(1).layoutPriority(1)
                Spacer(minLength: 8)
                Text(item.note).themed(.ui, 12.5, isOn ? .washInk : .ink3).lineLimit(1).truncationMode(.head)
            }
            .padding(.horizontal, 12).frame(maxHeight: .infinity)
            .background(isOn ? skin.color(.wash) : .clear, in: .rect(cornerRadius: min(skin.shape.radius, 8)))
            .padding(.horizontal, 6)
            .contentShape(.rect)
        }
        .buttonStyle(.plain)
        .accessibilityAddTraits(isOn ? .isSelected : [])
    }

    private func press(_ key: KeyPress) -> KeyPress.Result {
        switch key.key {
        case .upArrow: at = max(0, at - 1)
        case .downArrow: at = min(max(0, found.count - 1), at + 1)
        case .escape: close()
        default:
            guard key.modifiers.contains(.command) else { return .ignored }
            pick(at, isApart: true)
        }
        return .handled
    }

    private func pick(_ index: Int, isApart: Bool = false) { if found.indices.contains(index) { run(found[index], isApart: isApart) } }

    private func run(_ item: Item, isApart: Bool = false) {
        close()
        item.act(isApart)
    }

    private func close() { model.quick = nil }

    // MARK: 找

    /// 几万个文件的名单，打开时备一次。
    private func gather() async {
        await model.store.showTrees()
        let trees = model.store.trees, recents = model.store.recents
        files = await Task.detached {
            var rank: [DocID: Int] = [:], out: [File] = []
            for (at, one) in recents.enumerated() { rank[one.id] = at }
            out = recents.filter { $0.place == nil }.map { File(id: $0.id, place: nil, path: $0.path, name: $0.name, recent: rank[$0.id]) }
            let paths = Dictionary(recents.compactMap { one in one.place.map { (Where(place: $0, path: one.path), rank[one.id]) } }) { first, _ in first }
            for (place, tree) in trees {
                for node in tree.files() where node.kind != .other {
                    out.append(File(id: node.doc, place: place, path: node.path, name: node.name, recent: paths[Where(place: place, path: node.path)] ?? nil))
                }
            }
            return out
        }.value
        await look()
    }

    private func look() async {
        let text = words, rest = String(text.dropFirst()).trimmingCharacters(in: .whitespaces)
        let next: [Item]
        switch text.first {
        case ">": next = acts(rest)
        case ":", "：": next = lines(rest)
        case "#": next = headings(rest)
        case "@": next = tags(rest)
        default: next = await documents(text.trimmingCharacters(in: .whitespaces))
        }
        if Task.isCancelled { return }
        (found, at) = (next, 0)
    }

    private func documents(_ words: String) async -> [Item] {
        let files = files
        let best = await Task.detached { () -> [(file: File, guess: Guess)] in
            var out: [(file: File, guess: Guess)] = []
            for file in files {
                // 没打字时只列最近打开的。
                if words.isEmpty, file.recent == nil { continue }
                guard var guess = Guess(words, name: file.name, path: file.path) else { continue }
                if let recent = file.recent { guess.score += words.isEmpty ? 1_000_000 - recent * 1000 : max(0, 40 - recent) * 400 }
                out.append((file, guess))
            }
            return Array(out.sorted { ($0.guess.score, $1.file.path) > ($1.guess.score, $0.file.path) }.prefix(Self.most))
        }.value
        let showsPlaces = model.places.count > 1
        var items = best.map { file, guess in
            let place = file.place.flatMap(model.place), folder = Where(place: file.place ?? UUID(), path: file.path).folder
            let note = [showsPlaces ? place?.name : nil, folder.isEmpty ? nil : folder].compactMap(\.self).joined(separator: " / ")
            return Item(id: (file.place?.uuidString ?? "") + file.path, name: marked(file.name, guess.marks), note: note, symbol: TreeSymbol.of(file.path)) { isApart in
                Task { await open(file, isApart) }
            }
        }
        if !words.isEmpty, !model.isAlone, !best.contains(where: { $0.file.name == words }), let room = model.room {
            let note = [showsPlaces ? model.place(room.place)?.name : nil, room.path.isEmpty ? nil : room.path].compactMap(\.self).joined(separator: " / ")
            items.append(Item(id: "+", name: AttributedString("新建“\(words)”"), note: note, symbol: "plus") { _ in Task { await model.make(words, in: room, isFolder: false) } })
        }
        return items
    }

    private func open(_ file: File, _ isApart: Bool) async {
        guard let place = file.place else {
            guard let id = file.id else { return }
            return isApart ? openWindow(id: "doc", value: id) : model.show(id)
        }
        let own = Where(place: place, path: file.path)
        guard isApart else { return await model.open(own) }
        if let id = await model.attempt({ try await model.library.id(of: file.path, in: place) }) { openWindow(id: "doc", value: id) }
    }

    private func acts(_ words: String) -> [Item] {
        let hands = Act.Hands(window: model, editor: seat.editor(model.doc), open: openWindow, store: model.store)
        let all = Act.all.filter { hands.can($0.need) }.compactMap { act in Guess(words, name: act.name).map { (act, $0) } }
        return (words.isEmpty ? all : all.sorted { $0.1.score > $1.1.score }).map { act, guess in
            Item(id: ">" + act.name, name: marked(act.name, guess.marks), note: act.key?.label ?? "", symbol: act.isOn?(hands) == true ? "checkmark" : "command") { _ in
                // 先把键盘还给正文，只管光标在的行的那些才知道是哪一行。
                hands.editor?.grab()
                act.run(hands)
            }
        }
    }

    private func lines(_ words: String) -> [Item] {
        guard let editor = seat.editor(model.doc) else { return [] }
        let parts = words.split(whereSeparator: { ":： ,".contains($0) }).compactMap { Int($0) }
        guard let line = parts.first else { return [] }
        let column = parts.count > 1 ? parts[1] : 1
        return [Item(id: ":", name: AttributedString("第 \(line) 行" + (column > 1 ? "，第 \(column) 个字" : "")), symbol: "arrow.right.to.line") { _ in editor.go(line: line, column: column) }]
    }

    private func headings(_ words: String) -> [Item] {
        guard let editor = seat.editor(model.doc) else { return [] }
        return editor.headings.enumerated().compactMap { index, heading in
            guard let guess = Guess(words, name: heading.text) else { return nil }
            return Item(id: "#\(index)", name: AttributedString(String(repeating: "    ", count: max(0, heading.level - 1))) + marked(heading.text, guess.marks), symbol: "number") { _ in
                model.leaving()
                editor.reveal(heading)
                editor.grab()
            }
        }
    }

    private func tags(_ words: String) -> [Item] {
        model.tags.compactMap { tag in Guess(words, name: tag.name).map { (tag, $0) } }.sorted { ($0.1.score, $0.0.count) > ($1.1.score, $1.0.count) }.prefix(Self.most).map { tag, guess in
            Item(id: "@" + tag.name, name: marked(tag.name, guess.marks), note: "\(tag.count) 篇", symbol: "tag") { _ in
                model.side.tag = tag.name
                model.look(.tags)
            }
        }
    }

    private func marked(_ name: String, _ marks: [Range<Int>]) -> AttributedString {
        var text = AttributedString(name)
        for mark in marks {
            guard let range = Range(NSRange(mark), in: text) else { continue }
            text[range].underlineStyle = .single
        }
        return text
    }
}

/// 盖在窗口上面，点到外面就收起来。
struct QuickLayer: ViewModifier {
    @Environment(AppModel.self) private var model

    func body(content: Content) -> some View {
        content.overlay(alignment: .top) {
            if let ask = model.quick {
                ZStack(alignment: .top) {
                    Color.black.opacity(0.001).ignoresSafeArea().contentShape(.rect).onTapGesture { model.quick = nil }.accessibilityHidden(true)
                    QuickOpen(ask).id(ask).padding(.top, 60).padding(.horizontal, 16)
                }
                .transition(.opacity)
            }
        }
        // 快速打开有两个快捷键，菜单里只写得下一个。
        .background { Button("") { model.quick = .init() }.keyboardShortcut("p").opacity(0).accessibilityHidden(true) }
    }
}
