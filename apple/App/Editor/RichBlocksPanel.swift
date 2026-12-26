import MarkioLibrary
import MarkioText
import SwiftUI

// MARK: - 1. 属性表（Front Matter 就地编辑：日子 / 是否 / 标签 / 文字，用 Edits.setField 最小写回）

struct FrontMatterPropsBar: View {
    let editor: Editor
    @Environment(\.skin) private var skin
    #if os(iOS)
    @Environment(\.horizontalSizeClass) private var hSize
    #endif
    @State private var isExpanded = false
    @State private var didInitExpand = false
    @State private var addingKey = ""
    @State private var addingValue = ""
    @State private var showsAddField = false
    @State private var editingKey: String?
    @State private var editingText = ""

    private var fields: [FrontMatter.Field] {
        let raw = editor.draft.text
        guard raw.hasPrefix("---\n") || raw.hasPrefix("---\r\n") else { return [] }
        let ns = raw as NSString
        let head = ns.length <= 16_384 ? raw : ns.substring(to: 16_384)
        return analyze(head).front?.fields ?? []
    }

    private var isInteracting: Bool { showsAddField || editingKey != nil }

    var body: some View {
        let currentFields = fields
        Group {
            if (!currentFields.isEmpty || isInteracting) && (!editor.isScrolledDown || isInteracting) {
                VStack(alignment: .leading, spacing: 6) {
                    HStack(spacing: 8) {
                        Button {
                            Motion.run(Motion.quick) { isExpanded.toggle() }
                        } label: {
                            HStack(spacing: 5) {
                                Image(systemName: "chevron.right")
                                    .font(.system(size: 9.5, weight: .semibold))
                                    .rotationEffect(.degrees(isExpanded ? 90 : 0))
                                Text("属性 (\(currentFields.count))").themed(.ui, 12, weight: 600, .ink2)
                            }
                        }
                        .buttonStyle(.plain)

                        if !isExpanded {
                            ScrollView(.horizontal) {
                                HStack(spacing: 6) {
                                    ForEach(currentFields.prefix(5), id: \.key) { f in
                                        Text("\(f.key): \(compactSummary(f.value))")
                                            .themed(.ui, 11.5, .ink2)
                                            .lineLimit(1)
                                            .padding(.horizontal, 7)
                                            .padding(.vertical, 2)
                                            .background(skin.color(.sunk), in: .capsule)
                                    }
                                }
                            }
                            .scrollIndicators(.hidden)
                        }

                        Spacer(minLength: 4)
                        if !editor.isLocked {
                            Button {
                                showsAddField = true
                            } label: {
                                Image(systemName: "plus").font(.system(size: 11, weight: .semibold)).foregroundStyle(skin.color(.ink2))
                                    .frame(width: 22, height: 22)
                                    .contentShape(.rect)
                            }
                            .buttonStyle(.plain)
                            .help("添加属性")
                        }
                    }

                    if isExpanded {
                        VStack(spacing: 4) {
                            ForEach(currentFields, id: \.key) { field in
                                propRow(field)
                            }
                        }
                    }
                }
                .padding(.horizontal, 18)
                .padding(.vertical, 6)
                .background(skin.color(.page))
                .overlay(alignment: .bottom) { skin.color(.line).opacity(0.6).frame(height: 0.5) }
            }
        }
        .popover(isPresented: $showsAddField) { addFieldForm }
        .onAppear {
            if !didInitExpand {
                didInitExpand = true
                #if os(iOS)
                isExpanded = (hSize != .compact) && fields.count <= 4
                #else
                isExpanded = fields.count <= 4
                #endif
            }
        }
        .onChange(of: editor.wantsAddProperty) {
            if editor.wantsAddProperty {
                editor.wantsAddProperty = false
                showsAddField = true
            }
        }
    }

    private func compactSummary(_ val: FrontMatter.Value) -> String {
        switch val {
        case let .bool(b): b ? "是" : "否"
        case let .number(n): abs(n - n.rounded()) < 1e-9 ? String(Int(n.rounded())) : String(n)
        case let .text(s), let .raw(s): s
        case let .list(arr): arr.joined(separator: ", ")
        }
    }

    @ViewBuilder
    private func propRow(_ field: FrontMatter.Field) -> some View {
        HStack(alignment: .center, spacing: 12) {
            Text(field.key)
                .themed(.ui, 12.5, weight: 500, .ink2)
                .frame(width: 84, alignment: .leading)
                .lineLimit(1)

            valueEditor(for: field)
            Spacer(minLength: 0)

            if !editor.isLocked {
                Button {
                    removeField(field.key)
                } label: {
                    Image(systemName: "xmark").font(.system(size: 10)).foregroundStyle(skin.color(.ink3))
                }
                .buttonStyle(.plain)
                .help("去掉此项")
            }
        }
        .padding(.vertical, 2)
    }

    @ViewBuilder
    private func valueEditor(for field: FrontMatter.Field) -> some View {
        switch field.value {
        case .bool(let flag):
            Toggle("", isOn: .init(
                get: { flag },
                set: { setField(field.key, .bool($0)) }
            ))
            .labelsHidden()
            .controlSize(.small)
            .disabled(editor.isLocked)

        case .list(let items):
            ScrollView(.horizontal) {
                HStack(spacing: 5) {
                    ForEach(items, id: \.self) { tag in
                        HStack(spacing: 3) {
                            Text(tag).themed(.ui, 12, .ink)
                            if !editor.isLocked {
                                Button {
                                    setField(field.key, .list(items.filter { $0 != tag }))
                                } label: {
                                    Image(systemName: "xmark").font(.system(size: 8.5)).foregroundStyle(skin.color(.ink3))
                                }
                                .buttonStyle(.plain)
                            }
                        }
                        .padding(.horizontal, 7).padding(.vertical, 2)
                        .background(skin.color(.page), in: Capsule())
                        .overlay { Capsule().strokeBorder(skin.color(.line), lineWidth: 0.8) }
                    }
                    if !editor.isLocked {
                        Button("+") {
                            editingKey = field.key
                            editingText = ""
                        }
                        .font(.caption)
                        .buttonStyle(.plain)
                        .foregroundStyle(skin.color(.ink2))
                        .popover(isPresented: .init(get: { editingKey == field.key }, set: { if !$0 { editingKey = nil } })) {
                            HStack(spacing: 6) {
                                TextField("新标签", text: $editingText)
                                    .textFieldStyle(.roundedBorder)
                                    .frame(width: 140)
                                    .onSubmit {
                                        let v = editingText.trimmingCharacters(in: .whitespacesAndNewlines)
                                        if !v.isEmpty && !items.contains(v) { setField(field.key, .list(items + [v])) }
                                        editingKey = nil
                                    }
                                Button("加") {
                                    let v = editingText.trimmingCharacters(in: .whitespacesAndNewlines)
                                    if !v.isEmpty && !items.contains(v) { setField(field.key, .list(items + [v])) }
                                    editingKey = nil
                                }
                            }
                            .padding(10)
                        }
                    }
                }
            }
            .scrollIndicators(.hidden)

        case .text(let str), .raw(let str):
            if let day = CalendarDay.parse(str) {
                datePickerCell(key: field.key, day: day)
            } else {
                inlineTextCell(key: field.key, current: str, isNumber: false)
            }

        case .number(let num):
            let display = abs(num - num.rounded()) < 1e-9 ? String(Int(num.rounded())) : String(num)
            inlineTextCell(key: field.key, current: display, isNumber: true)
        }
    }

    private func datePickerCell(key: String, day: CalendarDay) -> some View {
        let binding = Binding<Date>(
            get: {
                var comps = DateComponents()
                (comps.year, comps.month, comps.day) = (day.year, day.month, day.day)
                return Calendar.current.date(from: comps) ?? .now
            },
            set: { newDate in
                let c = Calendar.current.dateComponents([.year, .month, .day], from: newDate)
                let next = CalendarDay(year: c.year ?? day.year, month: c.month ?? day.month, day: c.day ?? day.day)
                setField(key, .text(next.formatted))
            }
        )
        return DatePicker("", selection: binding, displayedComponents: .date)
            .labelsHidden()
            .controlSize(.small)
            .disabled(editor.isLocked)
    }

    private func inlineTextCell(key: String, current: String, isNumber: Bool) -> some View {
        Button {
            guard !editor.isLocked else { return }
            editingKey = key
            editingText = current
        } label: {
            Text(current.isEmpty ? "—" : current)
                .themed(.ui, 12.5, current.isEmpty ? .ink3 : .ink)
                .padding(.horizontal, 6).padding(.vertical, 2)
                .background(skin.color(.page), in: RoundedRectangle(cornerRadius: 4))
        }
        .buttonStyle(.plain)
        .popover(isPresented: .init(get: { editingKey == key }, set: { if !$0 { editingKey = nil } })) {
            HStack(spacing: 6) {
                TextField(key, text: $editingText)
                    .textFieldStyle(.roundedBorder)
                    .frame(width: 180)
                    .onSubmit { commitInlineText(key: key, isNumber: isNumber) }
                Button("好") { commitInlineText(key: key, isNumber: isNumber) }
            }
            .padding(10)
        }
    }

    private func commitInlineText(key: String, isNumber: Bool) {
        let trimmed = editingText.trimmingCharacters(in: .whitespacesAndNewlines)
        if isNumber, let d = Double(trimmed) {
            setField(key, .number(d))
        } else if let b = (trimmed == "true" ? true : (trimmed == "false" ? false : nil)) {
            setField(key, .bool(b))
        } else {
            setField(key, .text(trimmed))
        }
        editingKey = nil
    }

    private var addFieldForm: some View {
        VStack(spacing: 10) {
            TextField("属性名", text: $addingKey).textFieldStyle(.roundedBorder)
            TextField("值", text: $addingValue).textFieldStyle(.roundedBorder)
            HStack {
                Button("取消") { showsAddField = false }
                Spacer()
                Button("添加") {
                    let k = addingKey.trimmingCharacters(in: .whitespacesAndNewlines)
                    let v = addingValue.trimmingCharacters(in: .whitespacesAndNewlines)
                    if !k.isEmpty {
                        if v == "true" || v == "是" { setField(k, .bool(true)) }
                        else if v == "false" || v == "否" { setField(k, .bool(false)) }
                        else if let n = Double(v) { setField(k, .number(n)) }
                        else { setField(k, .text(v)) }
                    }
                    (addingKey, addingValue, showsAddField) = ("", "", false)
                }
                .disabled(addingKey.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty)
            }
        }
        .padding(12)
        .frame(width: 240)
    }

    private func setField(_ key: String, _ value: FrontMatter.Value) {
        editor.settle()
        guard let edits = try? Edits.setField(key, to: value, in: editor.draft.text), !edits.isEmpty else { return }
        editor.change(TextChange(edits: edits, select: editor.selection.flatMap(Range.init)))
    }

    private func removeField(_ key: String) {
        editor.settle()
        guard let edits = try? Edits.removeField(key, in: editor.draft.text), !edits.isEmpty else { return }
        editor.change(TextChange(edits: edits, select: editor.selection.flatMap(Range.init)))
    }
}

// MARK: - 2. 正文里的嵌入（`![[甲]]`、`![[甲#节]]` 三层展开）与按属性查（```` ```查询 ```` 表/清单/看板拖拽）

struct DocRichBlocksDeck: View {
    let editor: Editor
    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin
    #if os(iOS)
    @Environment(\.horizontalSizeClass) private var hSize
    #endif
    @State private var embeds: [EmbeddedNote] = []
    @State private var queries: [(id: Int, source: String, eval: PropQuery.Evaluation)] = []
    @State private var isExpanded = true
    @State private var didInit = false

    var body: some View {
        let total = embeds.count + queries.count
        Group {
            if total > 0 && !editor.isFocusing {
                VStack(alignment: .leading, spacing: isExpanded ? 10 : 0) {
                    HStack(spacing: 6) {
                        Button {
                            Motion.run(Motion.quick) { isExpanded.toggle() }
                        } label: {
                            HStack(spacing: 5) {
                                Image(systemName: "chevron.right")
                                    .font(.system(size: 9.5, weight: .semibold))
                                    .rotationEffect(.degrees(isExpanded ? 90 : 0))
                                Text("嵌入与查询 (\(total))")
                                    .themed(.ui, 12, weight: 600, .ink2)
                            }
                            .contentShape(.rect)
                        }
                        .buttonStyle(.plain)
                        Spacer()
                        if isExpanded {
                            QuietButton("收起") {
                                Motion.run(Motion.quick) { isExpanded = false }
                            }
                        }
                    }

                    if isExpanded {
                        ScrollView {
                            VStack(alignment: .leading, spacing: 10) {
                                ForEach(Array(embeds.enumerated()), id: \.offset) { _, note in
                                    EmbedCardView(note: note, depth: 1) { path, anchor in
                                        openEmbedded(path: path, anchor: anchor)
                                    }
                                }
                                ForEach(queries, id: \.id) { q in
                                    QueryBlockCardView(editor: editor, eval: q.eval)
                                }
                            }
                        }
                        .frame(maxHeight: 220)
                    }
                }
                .padding(.horizontal, 18)
                .padding(.vertical, isExpanded ? 8 : 5)
                .background(skin.color(.sunk).opacity(0.45))
                .overlay(alignment: .top) { skin.color(.line).frame(height: 0.5) }
            }
        }
        .onAppear {
            if !didInit {
                didInit = true
                #if os(iOS)
                isExpanded = hSize != .compact
                #endif
            }
        }
        .task(id: RefreshKey(doc: editor.doc, count: editor.count, docsTurn: model.docs.count)) {
            await reloadRichBlocks()
        }
    }

    private struct RefreshKey: Equatable {
        var doc: DocID
        var count: Int
        var docsTurn: Int
    }

    private func openEmbedded(path: String, anchor: String?) {
        if let hit = model.docs.first(where: { $0.place == editor.card.place && $0.path == path }) {
            model.show(hit.id, at: anchor.map(AppModel.Spot.heading))
        }
    }

    private func reloadRichBlocks() async {
        let docText = editor.draft.text
        let ns = docText as NSString
        let fullRange = NSRange(location: 0, length: ns.length)
        let mayHaveEmbed = ns.range(of: "![[", options: [], range: fullRange).location != NSNotFound
        let mayHaveQuery = ns.range(of: "```查询", options: [], range: fullRange).location != NSNotFound
            || ns.range(of: "~~~查询", options: [], range: fullRange).location != NSNotFound
            || ns.range(of: "```query", options: [.caseInsensitive], range: fullRange).location != NSNotFound
            || ns.range(of: "~~~query", options: [.caseInsensitive], range: fullRange).location != NSNotFound
        guard mayHaveEmbed || mayHaveQuery else {
            if !embeds.isEmpty { embeds = [] }
            if !queries.isEmpty { queries = [] }
            return
        }
        let about = analyze(docText)
        let place = editor.card.place
        let nearDocs = model.docs.filter { $0.place == place }

        // 1) 笔记嵌入（最多三层，遇环即停）
        let noteEmbedLinks = about.links.filter { $0.kind == .embed && !$0.isExternal && !$0.target.isEmpty && FileNode.Kind.of($0.target.contains(".") ? $0.target : $0.target + ".md") == .doc }
        if !noteEmbedLinks.isEmpty {
            var docMap: [String: String] = [editor.card.path: docText]
            for card in nearDocs where docMap[card.path] == nil {
                if let opened = try? await model.library.open(card.id, quietly: true) {
                    docMap[card.path] = opened.text
                }
            }
            var cat = Links.Catalog(Array(docMap.keys))
            for card in nearDocs {
                if case .list(let aliases)? = card.props["aliases"] {
                    for a in aliases { cat.add(alias: a, for: card.path) }
                }
            }
            let resolved = EmbedResolver.resolveEmbeds(in: docText, fromPath: editor.card.path, catalog: cat) { docMap[$0] }
            embeds = resolved.keys.sorted { $0.lowerBound < $1.lowerBound }.compactMap { resolved[$0] }
        } else {
            embeds = []
        }

        // 2) ```查询 代码块
        var outQueries: [(id: Int, source: String, eval: PropQuery.Evaluation)] = []
        let entries = nearDocs.map { PropQuery.DocEntry(path: $0.path, props: $0.props) }
        let todayStr = AppModel.day(.now)
        for block in about.blocks where block.kind == .code {
            let rawBlock = ns.substring(with: NSRange(block.range))
            let firstLine = rawBlock.split(separator: "\n", maxSplits: 1).first.map(String.init) ?? ""
            let info = firstLine.drop { $0 == "`" || $0 == "~" }.trimmingCharacters(in: .whitespaces)
            if info == "查询" || info.lowercased() == "query" {
                let eval = PropQuery.run(block.text, docs: entries, today: todayStr)
                outQueries.append((block.range.lowerBound, block.text, eval))
            }
        }
        queries = outQueries
    }
}

private struct EmbedCardView: View {
    let note: EmbeddedNote
    let depth: Int
    let onOpen: (String, String?) -> Void
    @Environment(\.skin) private var skin

    var body: some View {
        HStack(alignment: .top, spacing: 10) {
            RoundedRectangle(cornerRadius: 1.5)
                .fill(skin.color(.accent))
                .frame(width: 3)

            VStack(alignment: .leading, spacing: 6) {
                Button {
                    onOpen(note.path, note.anchor)
                } label: {
                    HStack(spacing: 4) {
                        Text(note.anchor.map { "\(note.title) · \($0)" } ?? note.title)
                            .themed(.heading, 13.5, weight: 600, .heading)
                        Image(systemName: "arrow.up.forward").font(.system(size: 10)).foregroundStyle(skin.color(.ink3))
                    }
                }
                .buttonStyle(.plain)

                if !note.body.isEmpty {
                    Text(note.body)
                        .themed(.text, 13.5, .ink)
                        .lineLimit(depth == 1 ? 10 : 5)
                }

                if depth < EmbedResolver.maxDepth, !note.nested.isEmpty {
                    ForEach(Array(note.nested.enumerated()), id: \.offset) { _, child in
                        EmbedCardView(note: child, depth: depth + 1, onOpen: onOpen)
                    }
                }
            }
        }
        .padding(.vertical, 6)
    }
}

private struct QueryBlockCardView: View {
    let editor: Editor
    let eval: PropQuery.Evaluation
    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin

    private var cardsByPath: [String: DocCard] {
        Dictionary(model.docs.filter { $0.place == editor.card.place }.map { ($0.path, $0) }) { a, _ in a }
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            if let errLine = eval.errorLine {
                Text("查询第 \(errLine) 行写法有误").themed(.ui, 13, .bad)
            } else if eval.paths.isEmpty {
                Text("没有符合条件的文档").themed(.ui, 13, .ink3)
            } else {
                switch eval.layout {
                case .list:
                    VStack(alignment: .leading, spacing: 4) {
                        ForEach(eval.paths, id: \.self) { path in
                            if let card = cardsByPath[path] {
                                Button { model.show(card.id) } label: {
                                    HStack(spacing: 6) {
                                        Circle().fill(skin.color(.ink3)).frame(width: 4, height: 4)
                                        Text(card.name).themed(.text, 13.5, weight: 500, .ink)
                                    }
                                }
                                .buttonStyle(.plain)
                            }
                        }
                    }

                case .table:
                    let cols = eval.columns.isEmpty ? ["名称"] : eval.columns
                    ScrollView(.horizontal) {
                        VStack(alignment: .leading, spacing: 0) {
                            HStack(spacing: 0) {
                                Text("文档").themed(.ui, 12, weight: 600, .ink2).frame(width: 150, alignment: .leading).padding(6)
                                ForEach(cols, id: \.self) { col in
                                    Text(col).themed(.ui, 12, weight: 600, .ink2).frame(width: 110, alignment: .leading).padding(6)
                                }
                            }
                            .background(skin.color(.sunk))

                            ForEach(eval.paths, id: \.self) { path in
                                if let card = cardsByPath[path] {
                                    HStack(spacing: 0) {
                                        Button { model.show(card.id) } label: {
                                            Text(card.name).themed(.text, 13, weight: 500, .accent).lineLimit(1)
                                        }
                                        .buttonStyle(.plain)
                                        .frame(width: 150, alignment: .leading).padding(6)

                                        ForEach(cols, id: \.self) { col in
                                            Text(displayProp(card.props[col])).themed(.ui, 12.5, .ink2).lineLimit(1)
                                                .frame(width: 110, alignment: .leading).padding(6)
                                        }
                                    }
                                    .overlay(alignment: .top) { skin.color(.line).frame(height: 0.5) }
                                }
                            }
                        }
                        .background(skin.color(.page), in: RoundedRectangle(cornerRadius: 6))
                        .overlay { RoundedRectangle(cornerRadius: 6).strokeBorder(skin.color(.line), lineWidth: 0.8) }
                    }

                case .board:
                    ScrollView(.horizontal) {
                        HStack(alignment: .top, spacing: 10) {
                            ForEach(eval.groups, id: \.key) { group in
                                kanbanColumn(group: group)
                            }
                        }
                    }
                }
            }
        }
        .padding(10)
        .background(skin.color(.page), in: RoundedRectangle(cornerRadius: min(8, skin.shape.radius)))
        .overlay { RoundedRectangle(cornerRadius: min(8, skin.shape.radius)).strokeBorder(skin.color(.line), lineWidth: 0.8) }
    }

    private func kanbanColumn(group: PropQuery.BoardGroup) -> some View {
        VStack(alignment: .leading, spacing: 6) {
            HStack {
                Text(group.key.isEmpty ? "未填写" : group.key).themed(.ui, 12.5, weight: 600, .ink2)
                Spacer()
                Text("\(group.paths.count)").font(skin.digits(11.5)).foregroundStyle(skin.color(.ink3))
            }
            ForEach(group.paths, id: \.self) { path in
                if let card = cardsByPath[path] {
                    Button { model.show(card.id) } label: {
                        Text(card.name)
                            .themed(.text, 13, weight: 500, .ink)
                            .frame(maxWidth: .infinity, alignment: .leading)
                            .padding(8)
                            .background(skin.color(.raised), in: RoundedRectangle(cornerRadius: 6))
                            .overlay { RoundedRectangle(cornerRadius: 6).strokeBorder(skin.color(.line), lineWidth: 0.6) }
                    }
                    .buttonStyle(.plain)
                    .draggable(card.id.uuidString)
                }
            }
        }
        .padding(8)
        .frame(width: 176)
        .background(skin.color(.sunk), in: RoundedRectangle(cornerRadius: 8))
        .dropDestination(for: String.self) { items, _ in
            guard let idStr = items.first, let docId = UUID(uuidString: idStr), let by = eval.groupBy else { return false }
            Task { await moveKanbanCard(docId: docId, field: by, toValue: group.key) }
            return true
        }
    }

    private func moveKanbanCard(docId: DocID, field: String, toValue: String) async {
        await model.attempt {
            let opened = try await model.library.open(docId, quietly: true)
            let edits = toValue.isEmpty
                ? try Edits.removeField(field, in: opened.text)
                : try Edits.setField(field, to: .text(toValue), in: opened.text)
            guard !edits.isEmpty else { return }
            let nextText = try Edits.apply(edits, to: opened.text)
            _ = try await model.library.save(docId, text: nextText, from: opened.version, coding: opened.coding)
            model.store.wrote(docId, by: nil)
            try await model.refresh()
        }
    }

    private func displayProp(_ v: FrontMatter.Value?) -> String {
        guard let v else { return "" }
        return switch v {
        case .bool(let b): b ? "是" : "否"
        case .number(let n): abs(n - n.rounded()) < 1e-9 ? String(Int(n.rounded())) : String(n)
        case .text(let s), .raw(let s): s
        case .list(let arr): arr.joined(separator: ", ")
        }
    }
}

// MARK: - 3. “插入查询…”点选条件构造器

struct QueryBuilderSheet: View {
    let onInsert: (String) -> Void
    @Environment(\.dismiss) private var dismiss
    @Environment(\.skin) private var skin
    @State private var folder = ""
    @State private var field = ""
    @State private var op = "="
    @State private var value = ""
    @State private var sortField = ""
    @State private var sortDesc = false
    @State private var limitText = ""
    @State private var layout: PropQuery.LayoutKind = .table
    @State private var columnsText = ""
    @State private var boardField = "状态"

    var body: some View {
        NavigationStack {
            Form {
                Section {
                    Picker("看法", selection: $layout) {
                        Text("表").tag(PropQuery.LayoutKind.table)
                        Text("清单").tag(PropQuery.LayoutKind.list)
                        Text("看板").tag(PropQuery.LayoutKind.board)
                    }
                    .pickerStyle(.segmented)
                    if layout == .table {
                        TextField("列（空格隔开，如 状态 评分）", text: $columnsText)
                    } else if layout == .board {
                        TextField("按哪个属性分列", text: $boardField)
                    }
                }
                Section {
                    TextField("来自文件夹（可选）", text: $folder)
                    HStack {
                        TextField("属性名", text: $field)
                        Picker("", selection: $op) {
                            ForEach(["=", "!=", ">", ">=", "<", "<=", "包含"], id: \.self) { Text($0).tag($0) }
                        }
                        .labelsHidden()
                        .frame(width: 76)
                        TextField("值", text: $value)
                    }
                    HStack {
                        TextField("排序属性（可选）", text: $sortField)
                        Toggle("倒序", isOn: $sortDesc)
                    }
                    TextField("最多几篇（可选）", text: $limitText)
                }
            }
            .formStyle(.grouped)
            .listPaper(skin)
            .navigationTitle("插入查询")
            #if os(iOS)
            .navigationBarTitleDisplayMode(.inline)
            #endif
            .toolbar {
                ToolbarItem(placement: .cancellationAction) { Button("取消") { dismiss() } }
                ToolbarItem(placement: .confirmationAction) {
                    Button("插入") {
                        onInsert(buildQueryCodeBlock())
                        dismiss()
                    }
                }
            }
        }
        #if os(macOS)
        .frame(width: 420, height: 380)
        #endif
    }

    private func buildQueryCodeBlock() -> String {
        var lines: [String] = []
        switch layout {
        case .table:
            let cols = columnsText.trimmingCharacters(in: .whitespaces)
            lines.append(cols.isEmpty ? "表" : "列 \(cols)")
        case .list:
            lines.append("清单")
        case .board:
            let bf = boardField.trimmingCharacters(in: .whitespaces)
            lines.append("看板 \(bf.isEmpty ? "状态" : bf)")
        }
        let fFolder = folder.trimmingCharacters(in: .whitespaces)
        if !fFolder.isEmpty { lines.append("来自 \(fFolder)") }
        let fKey = field.trimmingCharacters(in: .whitespaces)
        let fVal = value.trimmingCharacters(in: .whitespaces)
        if !fKey.isEmpty && !fVal.isEmpty { lines.append("\(fKey) \(op) \(fVal)") }
        else if !fKey.isEmpty { lines.append(fKey) }
        let sKey = sortField.trimmingCharacters(in: .whitespaces)
        if !sKey.isEmpty { lines.append(sortDesc ? "排序 \(sKey) 倒" : "排序 \(sKey)") }
        if let n = Int(limitText.trimmingCharacters(in: .whitespaces)), n > 0 { lines.append("最多 \(n)") }
        return "```查询\n" + lines.joined(separator: "\n") + "\n```"
    }
}

// MARK: - 4. 大纲栏里的“提到但没连上”（一处一个“连上”、也能“全部连上”并可一步撤销）

struct UnlinkedMentionsSection: View {
    let editor: Editor
    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin
    @State private var items: [DocMentions] = []
    @State private var lastUndo: [(docId: DocID, previousText: String)] = []
    @State private var confirmingLinkAll = false

    struct DocMentions: Identifiable {
        let card: DocCard
        let hits: [Mentions.Hit]
        var id: DocID { card.id }
    }

    private var totalCount: Int { items.reduce(0) { $0 + $1.hits.count } }

    var body: some View {
        VStack(alignment: .leading, spacing: 4) {
            if !lastUndo.isEmpty {
                HStack {
                    Text("已连上 \(lastUndo.count) 篇").themed(.ui, 12, .ink2)
                    Spacer()
                    Button("撤销") { Task { await undoLastLink() } }
                        .font(.caption.weight(.semibold))
                        .buttonStyle(.plain)
                        .foregroundStyle(skin.color(.accent))
                }
                .padding(.horizontal, 8).padding(.vertical, 5)
                .background(skin.color(.sunk), in: RoundedRectangle(cornerRadius: 6))
            }

            if !items.isEmpty {
                HStack {
                    Text("提到但没连上").themed(.ui, 12.5, weight: 600, .ink2)
                    Spacer()
                    if !editor.isLocked, totalCount > 1 {
                        Button("全部连上") {
                            if items.count > 1 {
                                confirmingLinkAll = true
                            } else {
                                Task { await linkAllMentions() }
                            }
                        }
                        .font(.caption)
                        .buttonStyle(.plain)
                        .foregroundStyle(skin.color(.accent))
                    }
                }
                .padding(.horizontal, 8).padding(.top, 14).padding(.bottom, 4)

                ForEach(items) { group in
                    ForEach(Array(group.hits.enumerated()), id: \.offset) { hitIdx, hit in
                        HStack(alignment: .top, spacing: 6) {
                            Button {
                                model.show(group.card.id, at: hit.range, isPassing: true)
                            } label: {
                                VStack(alignment: .leading, spacing: 2) {
                                    Text(group.card.name).themed(.ui, 13, weight: 600).lineLimit(1)
                                    Text(hit.markedLine).themed(.ui, 12, .ink2).lineLimit(2)
                                }
                                .frame(maxWidth: .infinity, alignment: .leading)
                            }
                            .buttonStyle(.plain)

                            if model.isWritable(group.card.place) {
                                Button("连上") {
                                    Task { await linkSingle(card: group.card, index: hitIdx) }
                                }
                                .font(.caption)
                                .buttonStyle(.bordered)
                                .controlSize(.mini)
                            }
                        }
                        .padding(.horizontal, 8).padding(.vertical, 4)
                    }
                }
            }
        }
        .alert("改 \(items.count) 篇 \(totalCount) 处？", isPresented: $confirmingLinkAll) {
            Button("取消", role: .cancel) {}
            Button("全部连上") { Task { await linkAllMentions() } }
        }
        .task(id: ScanKey(doc: editor.doc, name: editor.card.name, docsCount: model.docs.count)) {
            await scanMentions()
        }
    }

    private struct ScanKey: Equatable {
        var doc: DocID
        var name: String
        var docsCount: Int
    }

    private var currentAliases: [String] {
        analyze(editor.draft.text).front?.aliases ?? []
    }

    private func scanMentions() async {
        let targetTitle = editor.card.stem
        let aliases = currentAliases
        let candidates = model.docs.filter { $0.place == editor.card.place && $0.id != editor.doc && $0.original == nil }
        var found: [DocMentions] = []
        for card in candidates.prefix(200) {
            guard let opened = try? await model.library.open(card.id, quietly: true) else { continue }
            let hits = Mentions.find(in: opened.text, title: targetTitle, aliases: aliases)
            if !hits.isEmpty {
                found.append(DocMentions(card: card, hits: hits))
            }
        }
        items = found
    }

    private func linkSingle(card: DocCard, index: Int) async {
        let targetTitle = editor.card.stem
        let aliases = currentAliases
        await model.attempt {
            let opened = try await model.library.open(card.id, quietly: true)
            guard let updated = Mentions.link(in: opened.text, at: index, title: targetTitle, aliases: aliases) else { return }
            _ = try await model.library.save(card.id, text: updated, from: opened.version, coding: opened.coding)
            lastUndo = [(card.id, opened.text)]
            model.store.wrote(card.id, by: nil)
            try await model.refresh()
        }
        await scanMentions()
    }

    private func linkAllMentions() async {
        let targetTitle = editor.card.stem
        let aliases = currentAliases
        var undoRecords: [(DocID, String)] = []
        await model.attempt {
            for group in items where model.isWritable(group.card.place) {
                let opened = try await model.library.open(group.card.id, quietly: true)
                guard let updated = Mentions.linkAll(in: opened.text, title: targetTitle, aliases: aliases) else { continue }
                _ = try await model.library.save(group.card.id, text: updated, from: opened.version, coding: opened.coding)
                undoRecords.append((group.card.id, opened.text))
                model.store.wrote(group.card.id, by: nil)
            }
            try await model.refresh()
        }
        lastUndo = undoRecords
        await scanMentions()
    }

    private func undoLastLink() async {
        let records = lastUndo
        lastUndo = []
        await model.attempt {
            for (docId, prevText) in records {
                let opened = try await model.library.open(docId, quietly: true)
                _ = try await model.library.save(docId, text: prevText, from: opened.version, coding: opened.coding)
                model.store.wrote(docId, by: nil)
            }
            try await model.refresh()
        }
        await scanMentions()
    }
}
