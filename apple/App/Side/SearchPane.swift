import MarkioLibrary
import MarkioText
import SwiftUI

/// 在很多文件里找和换。
struct SearchPane: View {
    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin
    @FocusState private var focus: Field?
    @State private var quotes = Quotes()
    @State private var savedSearches = SavedSearchStore.load()

    private enum Field { case words, filler, glob }

    #if os(macOS)
    private static let height: CGFloat = 25
    #else
    private static let height: CGFloat = 38
    #endif

    private var sweep: Sweep { model.side.sweep }

    var body: some View {
        @Bindable var sweep = sweep
        VStack(spacing: 0) {
            VStack(spacing: 6) {
                box(.words, "查找", $sweep.query.words) {
                    QueryOptions(query: $sweep.query, on: .sideWash, onInk: .sideWashInk, off: .sideInk2)
                }
                if sweep.isReplacing { box(.filler, "换成", $sweep.filler) {} }
                if sweep.isFiltering { box(.glob, "*.md, 日记/**, !归档/**", $sweep.glob) {} }
                HStack(spacing: 2) {
                    reach
                    Spacer(minLength: 4)
                    if !sweep.query.words.trimmingCharacters(in: .whitespaces).isEmpty {
                        Button {
                            savedSearches = SavedSearchStore.save(words: sweep.query.words, glob: sweep.isFiltering ? sweep.glob : "")
                        } label: {
                            Image(systemName: "pin").font(.system(size: 11, weight: .medium)).frame(width: 24, height: 22)
                                .foregroundStyle(skin.color(.sideInk2))
                        }
                        .buttonStyle(.plain).help("存下这次搜索")
                    }
                    toggle("只看这些文件", "line.3.horizontal.decrease", $sweep.isFiltering)
                    toggle("替换", "arrow.left.arrow.right", $sweep.isReplacing)
                }
                if !savedSearches.isEmpty, sweep.query.words.isEmpty {
                    ScrollView(.horizontal) {
                        HStack(spacing: 5) {
                            ForEach(savedSearches) { item in
                                Button {
                                    sweep.query.words = item.words
                                    if !item.glob.isEmpty {
                                        sweep.glob = item.glob
                                        sweep.isFiltering = true
                                    }
                                } label: {
                                    Text(item.words).themed(.ui, 11.5, .sideInk)
                                        .padding(.horizontal, 8).padding(.vertical, 3)
                                        .background(skin.color(.page), in: Capsule())
                                        .overlay { Capsule().strokeBorder(skin.color(.sideLine), lineWidth: 0.8) }
                                }
                                .buttonStyle(.plain)
                                .contextMenu {
                                    Button("删掉", role: .destructive) { savedSearches = SavedSearchStore.remove(id: item.id) }
                                }
                            }
                        }
                    }
                    .scrollIndicators(.hidden)
                }
            }
            .padding(.horizontal, 10).padding(.bottom, 8)
            if let report = sweep.report { ReportBox(report: report) } else if !sweep.query.words.isEmpty { summary }
            if !sweep.isReplacing, !quotes.found.isEmpty { spoken }
            Rows(items: sweep.rows, height: Self.height, goal: sweep.lead.map { RowGoal(id: $0) }) { row($0) }
        }
        .onChange(of: model.side.searching, initial: true) { focus = .words }
        .onChange(of: sweep.ask, initial: true) { sweep.look(model) }
        .task(id: sweep.ask) { await quotes.look(sweep.query.isRegex ? "" : sweep.query.words, in: sweep.scope(model), model) }
        .onChange(of: sweep.isFiltering) { if sweep.isFiltering { focus = .glob } }
        .onChange(of: sweep.isReplacing) { if sweep.isReplacing { focus = .filler } }
    }

    // MARK: 问什么

    private func box(_ own: Field, _ name: String, _ text: Binding<String>, @ViewBuilder trailing: () -> some View) -> some View {
        HStack(spacing: 0) {
            TextField(name, text: text).textFieldStyle(.plain).focused($focus, equals: own).themed(.ui, SideLine<EmptyView, EmptyView>.size, .ink)
                #if os(iOS)
                .autocorrectionDisabled().textInputAutocapitalization(.never)
                #endif
                .onKeyPress(.downArrow) { step(1) }
                .onKeyPress(.upArrow) { step(-1) }
                .onSubmit {
                    guard own != .filler else { return }
                    if sweep.files.isEmpty { sweep.look(model, isAgain: true) } else if own == .words { _ = step(1) }
                }
            trailing()
        }
        .padding(.leading, 9).padding(.trailing, 3).frame(minHeight: 28)
        .background(skin.color(.page), in: .rect(cornerRadius: min(skin.shape.radius, 8)))
        .overlay { RoundedRectangle(cornerRadius: min(skin.shape.radius, 8)).strokeBorder(skin.color(focus == own ? .accent : .sideLine), lineWidth: focus == own ? 1.5 : 1) }
    }

    private func toggle(_ name: String, _ symbol: String, _ isOn: Binding<Bool>) -> some View {
        Button { isOn.wrappedValue.toggle() } label: {
            Image(systemName: symbol).font(.system(size: 11.5, weight: .medium)).frame(width: 24, height: 22)
                .foregroundStyle(skin.color(isOn.wrappedValue ? .sideWashInk : .sideInk2))
                .background(isOn.wrappedValue ? skin.color(.sideWash) : .clear, in: .rect(cornerRadius: 5))
                .contentShape(.rect)
        }
        .buttonStyle(.plain).help(name).accessibilityLabel(name).accessibilityAddTraits(isOn.wrappedValue ? .isSelected : [])
    }

    private var reach: some View {
        @Bindable var sweep = sweep
        return Menu {
            Picker("在哪里找", selection: $sweep.reach) {
                Text("全部").tag(Sweep.Reach.all)
                ForEach(model.places) { Text($0.name).tag(Sweep.Reach.place($0.id)) }
                if case let .folder(own) = sweep.reach { Text(own.path).tag(sweep.reach) }
                Text("开着的标签").tag(Sweep.Reach.tabs)
            }.pickerStyle(.inline).labelsHidden()
        } label: {
            HStack(spacing: 4) {
                Text(name(sweep.reach)).lineLimit(1).truncationMode(.head)
                Image(systemName: "chevron.down").font(.system(size: 9, weight: .semibold)).accessibilityHidden(true)
            }
            .themed(.ui, 12.5, .sideInk2).padding(.leading, 2).frame(height: 22).contentShape(.rect)
        }
        .menuStyle(.button).buttonStyle(.plain).menuIndicator(.hidden).accessibilityLabel("在哪里找")
    }

    private func name(_ reach: Sweep.Reach) -> String {
        switch reach {
        case .all: "全部"
        case let .place(place): model.place(place)?.name ?? "全部"
        case let .folder(own): own.path
        case .tabs: "开着的标签"
        }
    }

    // MARK: 找到了什么

    /// 像在问一句话，原文摆在上面。
    private var spoken: some View {
        VStack(spacing: 0) {
            ForEach(quotes.found) { one in
                Button { model.show(one.card.id, at: one.range, isPassing: true) } label: { QuoteRow(cited: one, question: quotes.asked, size: 13.5).padding(.horizontal, 10).padding(.vertical, 8) }.buttonStyle(.plain)
                if one.id != quotes.found.last?.id { Rectangle().fill(skin.color(.line)).frame(height: 1) }
            }
        }
        .background(skin.color(.page), in: .rect(cornerRadius: min(skin.shape.radius, 8)))
        .overlay { RoundedRectangle(cornerRadius: min(skin.shape.radius, 8)).strokeBorder(skin.color(.sideLine)) }
        .padding(.horizontal, 10).padding(.bottom, 8)
    }

    private var summary: some View {
        HStack(spacing: 8) {
            Group {
                if let failure = sweep.failure { Text(failure).foregroundStyle(skin.color(.bad)).lineLimit(3) } else if sweep.count > 0 {
                    Text("\(sweep.files.count) 个文件，\(sweep.count) 处")
                } else if sweep.isDone { Text("没有找到") }
            }
            .themed(.ui, 12.5, .sideInk2)
            if sweep.isRunning { ProgressView().controlSize(.mini) }
            Spacer(minLength: 0)
            if sweep.isPaused { Button("接着找", action: sweep.more) } else if sweep.isRunning, sweep.count > 0 { Button("停", action: sweep.stop) }
            if sweep.isReplacing { Button("全部替换") { sweep.replaceAll(model) }.disabled(!sweep.canReplace) }
        }
        .buttonStyle(.bordered).controlSize(.small)
        .frame(minHeight: 24).padding(.horizontal, 12).padding(.bottom, 6)
    }

    @ViewBuilder private func row(_ row: Sweep.Row) -> some View {
        switch row {
        case let .file(file, isOpen):
            FileLine(file: file, isOpen: isOpen, symbol: TreeSymbol.of(file.own.path), canDrop: sweep.isReplacing) { sweep.fold(file.id) } drop: { sweep.drop(file) }
                .contextMenu {
                    Button("打开") { open(file, nil) }
                    if sweep.isReplacing { Button("这个文件不换") { sweep.drop(file) } }
                    Divider()
                    Button("全部收起") { sweep.foldAll(true) }
                    Button("全部展开") { sweep.foldAll(false) }
                }
        case let .line(line, file):
            HitLine(line: line, change: sweep.isReplacing ? line.hit.map { $0.replaced(for: sweep.query, with: sweep.filler) } : nil, isOn: sweep.lead == line.id) {
                sweep.lead = line.id
                open(file, line)
            } drop: { sweep.drop(line, of: file) }
            .contextMenu {
                Button("打开") { open(file, line) }
                if sweep.isReplacing { Button("这一处不换") { sweep.drop(line, of: file) } }
            }
        case let .skippedHead(count, isOpen):
            Button { sweep.toggleSkipped() } label: {
                SideLine(name: Text("\(count) 个没能找")) { Image(systemName: isOpen ? "chevron.down" : "chevron.right").font(.system(size: 10, weight: .semibold)) } trailing: {}
            }.buttonStyle(.plain)
        case let .skipped(file):
            SideLine(name: Text(file.own.path.isEmpty ? model.place(file.own.place)?.name ?? "" : file.own.name), depth: 1) { Image(systemName: TreeSymbol.of(file.own.path)).font(.system(size: 12)) } trailing: {
                Text(file.found?.skipped ?? "").themed(.ui, 12, .sideInk2).lineLimit(1)
            }
            .help(file.found?.skipped ?? "")
        }
    }

    private func open(_ file: Sweep.File, _ line: Sweep.Line?) {
        if let doc = file.doc { model.show(doc, at: line?.range, isPassing: true) } else { Task { await model.open(file.own, at: line.map { .words($0.range) }, isPassing: true) } }
    }

    private func step(_ step: Int) -> KeyPress.Result {
        guard let (file, line) = sweep.walk(step) else { return .ignored }
        open(file, line)
        return .handled
    }
}

/// 不换这一处、这个文件的小叉。电脑上鼠标放上去才出来，触屏上一直在。
private struct DropMark: View {
    let name: String
    let drop: () -> Void
    @Environment(\.skin) private var skin

    #if os(macOS)
    private static let width: CGFloat = 22
    static let isAlways = false
    #else
    private static let width: CGFloat = 40
    static let isAlways = true
    #endif

    var body: some View {
        Button(name, systemImage: "xmark", action: drop).labelStyle(.iconOnly).buttonStyle(.plain)
            .font(.system(size: 10, weight: .bold)).foregroundStyle(skin.color(.sideInk2))
            .frame(width: Self.width).frame(maxHeight: .infinity).contentShape(.rect).help(name)
    }
}

/// 结果里的一个文件。
private struct FileLine: View {
    let file: Sweep.File
    let isOpen: Bool
    let symbol: String
    let canDrop: Bool
    let toggle: () -> Void
    let drop: () -> Void
    @Environment(\.skin) private var skin
    @State private var isOver = false

    private var showsDrop: Bool { canDrop && (isOver || DropMark.isAlways) }
    private var folder: some View { Text(file.own.folder).themed(.ui, 12, .sideInk2).lineLimit(1) }

    var body: some View {
        HStack(spacing: 0) {
            Button(action: toggle) {
                HStack(spacing: 5) {
                    Image(systemName: isOpen ? "chevron.down" : "chevron.right").font(.system(size: 9, weight: .semibold)).foregroundStyle(skin.color(.sideInk2)).frame(width: 12).accessibilityHidden(true)
                    Image(systemName: symbol).font(.system(size: 12)).foregroundStyle(skin.color(.sideInk2)).accessibilityHidden(true)
                    Text(file.own.name).themed(.ui, SideLine<EmptyView, EmptyView>.size, weight: 600, .sideInk).lineLimit(1).truncationMode(.middle).layoutPriority(1)
                    // 只剩一点点地方就不写了，挤成一个点看不懂。
                    ViewThatFits(in: .horizontal) {
                        folder
                        folder.truncationMode(.head).frame(minWidth: 44, idealWidth: 44, alignment: .leading)
                        Color.clear.frame(width: 0, height: 1)
                    }
                    Spacer(minLength: 4)
                    Text(file.lines.count, format: .number).font(skin.digits(12)).foregroundStyle(skin.color(.sideInk2)).fixedSize().layoutPriority(2)
                }
                .padding(.leading, 12).padding(.trailing, showsDrop ? 2 : 14).frame(maxHeight: .infinity).contentShape(.rect)
            }
            .buttonStyle(.plain)
            .accessibilityValue(isOpen ? "展开着" : "收着")
            if showsDrop { DropMark(name: "这个文件不换", drop: drop).padding(.trailing, 6) }
        }
        .onHover { isOver = $0 }
        .help(file.own.path)
    }
}

/// 结果里的一处。要换的时候旧的划掉，新的标出来。
struct HitLine: View {
    let line: Sweep.Line
    let change: String?
    let isOn: Bool
    let open: () -> Void
    let drop: () -> Void
    @Environment(\.skin) private var skin
    @State private var isOver = false

    var body: some View {
        HStack(spacing: 0) {
            Button(action: open) {
                HStack(spacing: 4) {
                    Text(words).themed(.ui, SideLine<EmptyView, EmptyView>.size - 0.5, isOn ? .sideWashInk : .sideInk2).lineLimit(1)
                    Spacer(minLength: 0)
                }
                .padding(.leading, 28).padding(.trailing, 8).frame(maxHeight: .infinity).contentShape(.rect)
            }
            .buttonStyle(.plain)
            if change != nil, isOver || DropMark.isAlways { DropMark(name: "这一处不换", drop: drop) }
        }
        .background(isOn ? skin.color(.sideWash) : .clear, in: .rect(cornerRadius: min(skin.shape.radius, 7)))
        .padding(.horizontal, 8).padding(.vertical, 0.5)
        .onHover { isOver = $0 }
    }

    /// 命中的前面最多留 `room` 这么宽，汉字算两格。别从一个字的中间切开。
    static func start(_ units: [UInt16], _ first: Int, _ from: Int, room: Int) -> Int {
        var (at, left) = (min(first, units.count), room)
        while at > from, left > 0 {
            at -= 1
            left -= units[at] < 0x2E80 ? 1 : 2
        }
        return at < units.count && at > from && UTF16.isTrailSurrogate(units[at]) ? at + 1 : at
    }

    /// 侧栏窄，前面太长就从命中的地方附近说起。
    private var words: AttributedString {
        let units = Array(line.text.utf16), first = line.marks.first?.lowerBound ?? 0
        var from = units.firstIndex { $0 != 32 && $0 != 9 } ?? 0
        let start = Self.start(units, first, from, room: change == nil ? 20 : 12), isCut = start > from
        from = start
        func part(_ range: Range<Int>) -> AttributedString { AttributedString(String(decoding: units[range], as: UTF16.self)) }
        var (out, at) = (AttributedString(isCut ? "…" : ""), min(from, units.count))
        for mark in line.marks where mark.lowerBound >= at && mark.upperBound <= units.count {
            out += part(at..<mark.lowerBound)
            var hit = part(mark)
            if let change {
                hit.strikethroughStyle = .single
                hit.foregroundColor = skin.color(.bad)
                var new = AttributedString(change)
                (new.backgroundColor, new.foregroundColor) = (skin.color(.mark), skin.color(.ink))
                out += hit + new
            } else {
                (hit.backgroundColor, hit.foregroundColor) = (skin.color(.mark), skin.color(.ink))
                out += hit
            }
            at = mark.upperBound
        }
        return out + part(at..<units.count)
    }
}

/// 改完了说一声：改了多少，哪些没改，能撤销。
struct ReportBox: View {
    let report: ReplaceReport
    @Environment(AppModel.self) private var model

    var body: some View {
        let sweep = model.side.sweep
        VStack(alignment: .leading, spacing: 4) {
            HStack(spacing: 8) {
                Text(report.changed.isEmpty ? "一处也没改" : "改了 \(report.changed.count) 个文件里的 \(report.count) 处").themed(.ui, 12.5, weight: 600, .sideInk)
                Spacer(minLength: 0)
                if report.canUndo { Button("撤销") { sweep.undo(model) }.disabled(sweep.isWriting) }
            }
            ForEach(report.skipped.prefix(6), id: \.self) { one in
                Text("\(Where(place: one.place, path: one.path).name)：\(one.why)").themed(.ui, 12, .sideInk2).lineLimit(2)
            }
            if report.skipped.count > 6 { Text("还有 \(report.skipped.count - 6) 个没改").themed(.ui, 12, .sideInk2) }
        }
        .buttonStyle(.bordered).controlSize(.small)
        .padding(.horizontal, 12).padding(.bottom, 8)
    }
}
