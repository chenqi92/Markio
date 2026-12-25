import EventKit
import Foundation
import MarkioLibrary
import MarkioText
import SwiftUI
import UniformTypeIdentifiers
#if os(macOS)
import AppKit
#else
import UIKit
#endif

// MARK: - 1. 文档颜色小圆点（红 / 橙 / 黄 / 绿 / 蓝 / 灰，无紫色）与属性写回

extension DocColor {
    var dotColor: Color {
        switch self {
        case .red: Color(red: 0.84, green: 0.27, blue: 0.25)
        case .orange: Color(red: 0.88, green: 0.51, blue: 0.16)
        case .yellow: Color(red: 0.82, green: 0.66, blue: 0.15)
        case .green: Color(red: 0.22, green: 0.64, blue: 0.37)
        case .blue: Color(red: 0.18, green: 0.49, blue: 0.82)
        case .gray: Color(red: 0.55, green: 0.57, blue: 0.60)
        }
    }

    var chineseName: String {
        switch self {
        case .red: "红"
        case .orange: "橙"
        case .yellow: "黄"
        case .green: "绿"
        case .blue: "蓝"
        case .gray: "灰"
        }
    }
}

struct DocColorDot: View {
    let color: DocColor?

    var body: some View {
        if let color {
            Circle()
                .fill(color.dotColor)
                .frame(width: 7, height: 7)
                .accessibilityLabel(color.chineseName)
        }
    }
}

extension Store {
    /// 收集当前所有正打开编辑器的实时未存草稿，供附件盘点计算“正在写的引用”。
    func openEditorDrafts() -> [DocID: String] {
        var map: [DocID: String] = [:]
        for case let editor as Editor in unfinished.allObjects {
            editor.settle()
            map[editor.doc] = editor.draft.text
        }
        return map
    }
}

extension AppModel {
    func setDocColor(_ id: DocID, color: DocColor?) async {
        await attempt {
            let opened = try await library.open(id, quietly: true)
            let edits = if let color {
                try Edits.setField("color", to: .text(color.rawValue), in: opened.text)
            } else {
                try Edits.removeField("color", in: opened.text)
            }
            guard !edits.isEmpty else { return }
            let updated = try Edits.apply(edits, to: opened.text)
            _ = try await library.save(id, text: updated, from: opened.version, coding: opened.coding)
            store.wrote(id, by: nil)
            try await refresh()
        }
    }

    func toggleDocPinned(_ card: DocCard) async {
        await attempt {
            let opened = try await library.open(card.id, quietly: true)
            let edits = !card.isPinned
                ? try Edits.setField("pinned", to: .bool(true), in: opened.text)
                : try Edits.removeField("pinned", in: opened.text)
            guard !edits.isEmpty else { return }
            let updated = try Edits.apply(edits, to: opened.text)
            _ = try await library.save(card.id, text: updated, from: opened.version, coding: opened.coding)
            store.wrote(card.id, by: nil)
            try await refresh()
        }
    }

    func applyBookReorder(current: [DocCard], movedId: DocID, toIndex: Int) async {
        let updates = ChapterOrder.minimalOrderUpdates(current: current, movedId: movedId, toIndex: toIndex)
        guard !updates.isEmpty else { return }
        await attempt {
            for (docId, newOrder) in updates {
                let opened = try await library.open(docId, quietly: true)
                let edits = try Edits.setField("order", to: .number(Double(newOrder)), in: opened.text)
                guard !edits.isEmpty else { continue }
                let updated = try Edits.apply(edits, to: opened.text)
                _ = try await library.save(docId, text: updated, from: opened.version, coding: opened.coding)
                store.wrote(docId, by: nil)
            }
            try await refresh()
        }
    }

    func moveDocToAnotherPlace(_ id: DocID, targetPlace: Place.ID, folder: String = "") async {
        guard let moved = await attempt({ try await library.moveAcrossPlaces(id, to: targetPlace, folder: folder) }) else { return }
        await attempt { try await refresh() }
        if doc == id { show(moved.id) }
    }

    func batchAddTag(_ rawTag: String, to docIds: Set<DocID>) async {
        let cleanTag = rawTag.trimmingCharacters(in: CharacterSet(charactersIn: "# \t\n"))
        guard !cleanTag.isEmpty, !docIds.isEmpty else { return }
        await attempt {
            for id in docIds {
                let opened = try await library.open(id, quietly: true)
                let existing = analyze(opened.text).front?.fields.first { $0.key.lowercased() == "tags" }?.value
                let nextList: [String] = switch existing {
                case .list(let items)?: items.contains(cleanTag) ? items : items + [cleanTag]
                case .text(let s)?: s == cleanTag ? [s] : (s.isEmpty ? [cleanTag] : [s, cleanTag])
                default: [cleanTag]
                }
                let edits = try Edits.setField("tags", to: .list(nextList), in: opened.text)
                if !edits.isEmpty {
                    let updated = try Edits.apply(edits, to: opened.text)
                    _ = try await library.save(id, text: updated, from: opened.version, coding: opened.coding)
                    store.wrote(id, by: nil)
                }
            }
            try await refresh()
        }
    }
}

// MARK: - 2. 来源附件盘点页（缩略图、大小、哪几篇用到、“没用到的”删进回收站）

struct AttachmentsSheet: View {
    let place: Place
    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin
    @Environment(\.dismiss) private var dismiss
    @State private var usages: [AttachmentUsage]?
    @State private var confirmingCleanUnused = false

    private var unusedItems: [AttachmentUsage] { (usages ?? []).filter(\.isUnused) }
    private var usedItems: [AttachmentUsage] { (usages ?? []).filter { !$0.isUnused } }

    var body: some View {
        NavigationStack {
            List {
                if !unusedItems.isEmpty {
                    Section {
                        ForEach(unusedItems) { item in
                            attachmentRow(item)
                        }
                    } header: {
                        HStack {
                            Text("没用到的 (\(unusedItems.count))")
                            Spacer()
                            if model.isWritable(place.id) {
                                Button("移入回收站", role: .destructive) {
                                    confirmingCleanUnused = true
                                }
                                .font(.caption)
                            }
                        }
                    }
                    .listRowBackground(skin.color(.page))
                }

                if !usedItems.isEmpty {
                    Section("在用的 (\(usedItems.count))") {
                        ForEach(usedItems) { item in
                            attachmentRow(item)
                        }
                    }
                    .listRowBackground(skin.color(.page))
                }
            }
            .listPaper(skin)
            .overlay {
                if usages == nil {
                    ProgressView()
                } else if usages?.isEmpty == true {
                    ContentUnavailableView("没有附件", systemImage: "paperclip")
                }
            }
            .navigationTitle("\(place.name) · 附件")
            #if os(iOS)
            .navigationBarTitleDisplayMode(.inline)
            #endif
            .toolbar {
                ToolbarItem(placement: .confirmationAction) { Button("完成") { dismiss() } }
            }
            .alert("把 \(unusedItems.count) 个没用到的附件放进回收站？", isPresented: $confirmingCleanUnused) {
                Button("取消", role: .cancel) {}
                Button("移入回收站", role: .destructive) {
                    Task { await trashAllUnused() }
                }
            }
            .task { await reload() }
        }
        #if os(macOS)
        .frame(width: 560, height: 500)
        #endif
    }

    private func attachmentRow(_ item: AttachmentUsage) -> some View {
        HStack(spacing: 12) {
            AttachmentThumbnail(place: place.id, path: item.path, isPicture: item.isPicture)
                .frame(width: 40, height: 40)

            VStack(alignment: .leading, spacing: 3) {
                Text(item.path.split(separator: "/").last.map(String.init) ?? item.path)
                    .themed(.ui, 13.5, weight: 500, .ink)
                    .lineLimit(1)
                HStack(spacing: 8) {
                    Text(ByteCountFormatter.string(fromByteCount: Int64(item.size), countStyle: .file))
                        .font(skin.digits(11.5))
                        .foregroundStyle(skin.color(.ink3))
                    if !item.usedBy.isEmpty {
                        Text(item.usedBy.map { ($0 as NSString).deletingPathExtension }.joined(separator: "、"))
                            .themed(.ui, 11.5, .ink2)
                            .lineLimit(1)
                    }
                }
            }
            Spacer()
            if item.isUnused, model.isWritable(place.id) {
                Button(role: .destructive) {
                    Task { await trashSingle(item.path) }
                } label: {
                    Image(systemName: "trash").font(.system(size: 12.5)).foregroundStyle(skin.color(.ink3))
                }
                .buttonStyle(.plain)
            }
        }
        .padding(.vertical, 2)
    }

    private func reload() async {
        let drafts = model.store.openEditorDrafts()
        usages = await model.attempt { try await model.library.attachments(in: place.id, openDrafts: drafts) } ?? []
    }

    private func trashSingle(_ path: String) async {
        await model.attempt {
            try await model.library.trash(path: path, in: place.id)
            try await model.refresh()
        }
        await reload()
    }

    private func trashAllUnused() async {
        let targets = unusedItems.map(\.path)
        await model.attempt {
            for path in targets {
                try await model.library.trash(path: path, in: place.id)
            }
            try await model.refresh()
        }
        await reload()
    }
}

private struct AttachmentThumbnail: View {
    let place: Place.ID
    let path: String
    let isPicture: Bool
    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin
    @State private var thumb: PlatformImage?

    var body: some View {
        ZStack {
            RoundedRectangle(cornerRadius: 6).fill(skin.color(.sunk))
            if let thumb {
                #if os(macOS)
                Image(nsImage: thumb).resizable().scaledToFill()
                #else
                Image(uiImage: thumb).resizable().scaledToFill()
                #endif
            } else {
                Image(systemName: isPicture ? "photo" : "doc").font(.system(size: 15)).foregroundStyle(skin.color(.ink3))
            }
        }
        .clipShape(RoundedRectangle(cornerRadius: 6))
        .task(id: path) {
            guard isPicture, let data = try? await model.library.read(path, in: place) else { return }
            thumb = await Pictures.decode(data, maxPixelSize: 120)
        }
    }
}

// MARK: - 3. 字数统计弹框与整个资料库统计页（自绘每月字数图，无第三方图库，无紫色）

struct DocStatsPopover: View {
    let editor: Editor
    @Environment(\.skin) private var skin

    var body: some View {
        let whole = TextStats.of(editor.draft.text)
        let selectedText: String? = {
            guard let sel = editor.selection, sel.length > 0 else { return nil }
            return editor.words(in: sel)
        }()
        let pickedStats = selectedText.map(TextStats.of)

        VStack(alignment: .leading, spacing: 8) {
            statRow("字数", whole.characters, picked: pickedStats?.characters)
            statRow("词数", whole.words, picked: pickedStats?.words)
            statRow("段落", whole.paragraphs, picked: pickedStats?.paragraphs)
            statRow("标点", whole.punctuation, picked: pickedStats?.punctuation)
            HStack {
                Text("预计阅读").themed(.ui, 12.5, .ink2)
                Spacer()
                Text(whole.readingMinutes == 0 ? "不到 1 分钟" : "\(whole.readingMinutes) 分钟")
                    .font(skin.digits(12.5))
                    .foregroundStyle(skin.color(.ink))
            }
        }
        .padding(14)
        .frame(width: 224)
        .background(skin.color(.raised))
    }

    private func statRow(_ title: String, _ total: Int, picked: Int?) -> some View {
        HStack {
            Text(title).themed(.ui, 12.5, .ink2)
            Spacer()
            if let picked {
                Text("\(picked.formatted()) / \(total.formatted())")
                    .font(skin.digits(12.5))
                    .foregroundStyle(skin.color(.ink))
            } else {
                Text(total.formatted())
                    .font(skin.digits(12.5))
                    .foregroundStyle(skin.color(.ink))
            }
        }
    }
}

struct LibraryStatsSheet: View {
    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin
    @Environment(\.dismiss) private var dismiss
    @State private var months: [MonthlyWriting] = []

    var body: some View {
        let totalDocs = model.docs.count
        let totalWords = model.docs.reduce(0) { $0 + $1.words }

        NavigationStack {
            ScrollView {
                VStack(alignment: .leading, spacing: 24) {
                    HStack(spacing: 16) {
                        metricBox(value: totalDocs.formatted(), label: "篇")
                        metricBox(value: totalWords.formatted(), label: "字")
                    }

                    if !months.isEmpty {
                        VStack(alignment: .leading, spacing: 12) {
                            Text("每月写了多少").themed(.ui, 13.5, weight: 600, .ink2)
                            MonthlyWritingChart(months: Array(months.suffix(12)))
                                .frame(height: 196)
                        }
                        .padding(16)
                        .background(skin.color(.sunk).opacity(0.6), in: RoundedRectangle(cornerRadius: 10))
                    }
                }
                .padding(22)
            }
            .background(skin.color(.page))
            .navigationTitle("统计")
            #if os(iOS)
            .navigationBarTitleDisplayMode(.inline)
            #endif
            .toolbar {
                ToolbarItem(placement: .confirmationAction) { Button("完成") { dismiss() } }
            }
            .task { months = await model.library.monthlyWritingStats() }
        }
        #if os(macOS)
        .frame(width: 520, height: 420)
        #endif
    }

    private func metricBox(value: String, label: String) -> some View {
        VStack(alignment: .leading, spacing: 4) {
            Text(value).font(skin.digits(26)).foregroundStyle(skin.color(.heading))
            Text(label).themed(.ui, 12.5, .ink2)
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .padding(16)
        .background(skin.color(.sunk).opacity(0.6), in: RoundedRectangle(cornerRadius: 10))
    }
}

private struct MonthlyWritingChart: View {
    let months: [MonthlyWriting]
    @Environment(\.skin) private var skin

    var body: some View {
        let maxWords = max(1, months.map(\.words).max() ?? 1)
        VStack(spacing: 8) {
            Canvas { context, size in
                guard !months.isEmpty else { return }
                let slotWidth = size.width / CGFloat(months.count)
                let barWidth = min(28, max(8, slotWidth * 0.52))
                let barColor = skin.color(.accent)
                let trackColor = skin.color(.line).opacity(0.45)

                for yShare in [0.25, 0.5, 0.75, 1.0] {
                    let y = size.height * (1 - yShare)
                    var rule = Path()
                    rule.move(to: CGPoint(x: 0, y: y))
                    rule.addLine(to: CGPoint(x: size.width, y: y))
                    context.stroke(rule, with: .color(trackColor), lineWidth: 0.5)
                }

                for (idx, item) in months.enumerated() {
                    let h = max(3, (CGFloat(item.words) / CGFloat(maxWords)) * (size.height - 8))
                    let x = CGFloat(idx) * slotWidth + (slotWidth - barWidth) / 2
                    let rect = CGRect(x: x, y: size.height - h, width: barWidth, height: h)
                    context.fill(Path(roundedRect: rect, cornerRadius: 3), with: .color(barColor))
                }
            }
            HStack(spacing: 0) {
                ForEach(months) { item in
                    Text(String(item.month.suffix(2)))
                        .font(skin.digits(10.5))
                        .foregroundStyle(skin.color(.ink3))
                        .frame(maxWidth: .infinity)
                }
            }
        }
    }
}

// MARK: - 4. 五种拷成格式（Markdown / 带样式 / HTML / 纯文字 / 微信公众号）及发邮件与加进系统提醒事项

extension CopyFormat {
    var menuTitle: String {
        switch self {
        case .markdown: "Markdown"
        case .richText: "带样式"
        case .html: "HTML"
        case .plainText: "纯文字"
        case .wechat: "微信公众号"
        }
    }
}

@MainActor
enum ShareAndSystemExport {
    static func copy(_ editor: Editor, as format: CopyFormat) async {
        let source = editor.picked
        guard source.contains(where: { !$0.isWhitespace }) else { return }
        switch format {
        case .markdown:
            MarkioPasteboard.writeRawMarkdown(source)
        case .richText:
            await Exporter.copy(editor, asCode: false)
        case .html:
            await Exporter.copy(editor, asCode: true)
        case .plainText:
            Clipboard.put(CopyFormat.render(.plainText, markdown: source))
        case .wechat:
            let inlineHtml = CopyFormat.render(.wechat, markdown: source)
            let wrapped = "<meta charset=\"utf-8\">" + inlineHtml
            #if os(macOS)
            let board = Clip.board
            board.clearContents()
            board.setString(wrapped, forType: .html)
            if let rich = NSAttributedString(html: Data(wrapped.utf8), documentAttributes: nil),
               let rtf = rich.rtf(from: NSRange(location: 0, length: rich.length), documentAttributes: [:]) {
                board.setData(rtf, forType: .rtf)
                board.setString(rich.string, forType: .string)
            } else {
                board.setString(inlineHtml, forType: .string)
            }
            #else
            UIPasteboard.general.setItems([[
                UTType.html.identifier: Data(wrapped.utf8),
                UTType.utf8PlainText.identifier: CopyFormat.render(.plainText, markdown: source),
            ]])
            #endif
        }
    }

    static func sendMail(editor: Editor, openURL: OpenURLAction) {
        let subject = editor.card.name
        let body = CopyFormat.render(.plainText, markdown: editor.picked)
        #if os(macOS)
        if let service = NSSharingService(named: .composeEmail) {
            service.subject = subject
            service.perform(withItems: [body])
            return
        }
        #endif
        var comps = URLComponents()
        comps.scheme = "mailto"
        comps.queryItems = [
            URLQueryItem(name: "subject", value: subject),
            URLQueryItem(name: "body", value: body),
        ]
        if let url = comps.url {
            openURL(url)
        }
    }

    static func addToSystemReminders(editor: Editor) async {
        let store = EKEventStore()
        let granted = (try? await store.requestFullAccessToReminders()) ?? false
        guard granted, let list = store.defaultCalendarForNewReminders() else {
            editor.model.trouble = "没有提醒事项权限"
            return
        }
        let source = editor.picked
        let openTasks = analyze(source).tasks.filter { !$0.isDone }
        let items: [(title: String, day: CalendarDay?, at: String?)] = if !openTasks.isEmpty {
            openTasks.map { t in
                let p = TaskDates.parse(t.text)
                return (p.show.isEmpty ? editor.card.name : p.show, p.day, p.at)
            }
        } else {
            [(editor.card.name, nil, nil)]
        }

        do {
            for item in items {
                let reminder = EKReminder(eventStore: store)
                reminder.calendar = list
                reminder.title = item.title
                if let d = item.day {
                    var dc = DateComponents()
                    (dc.year, dc.month, dc.day) = (d.year, d.month, d.day)
                    if let at = item.at {
                        let cols = at.split(separator: ":")
                        if cols.count == 2, let h = Int(cols[0]), let m = Int(cols[1]) {
                            (dc.hour, dc.minute) = (h, m)
                        }
                    }
                    reminder.dueDateComponents = dc
                }
                try store.save(reminder, commit: false)
            }
            try store.commit()
        } catch {
            editor.model.trouble = error.localizedDescription
        }
    }
}
