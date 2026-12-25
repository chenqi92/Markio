import Foundation
import MarkioLibrary
import MarkioText
import SwiftUI
import UserNotifications
#if os(macOS)
import AppKit
import Carbon.HIToolbox
#endif

// MARK: - 1. 日记、模板与剪贴板/网址新建

extension AppModel {
    static var dailyFolderSetting: String {
        let raw = UserDefaults.standard.string(forKey: "dailyFolder")?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
        return raw.isEmpty ? "日记" : raw
    }

    static var dailyFormatSetting: String {
        let raw = UserDefaults.standard.string(forKey: "dailyFormat")?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
        return raw.isEmpty ? "YYYY-MM-DD" : raw
    }

    static var dailyTemplateSetting: String {
        let raw = UserDefaults.standard.string(forKey: "dailyTemplate")?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
        return raw.isEmpty ? "日记.md" : raw
    }

    /// 打开或新建某一天的日记（自动采用来源下“模板/<dailyTemplate>”并展开变量）。
    func openDailyNote(for day: CalendarDay) async {
        guard let place = writable.first?.id else {
            trouble = "没有能写的来源，先添加一个文件夹"
            return
        }
        let nowComp = Calendar.current.dateComponents([.hour, .minute, .second], from: .now)
        let moment = Templates.Moment(day: day, hour: nowComp.hour ?? 9, minute: nowComp.minute ?? 0, second: nowComp.second ?? 0)
        let folder = Self.dailyFolderSetting
        let fileStem = Templates.formatMoment(moment, pattern: Self.dailyFormatSetting)
        let relPath = "\(folder)/\(fileStem).md"

        if let id = try? await library.id(of: relPath, in: place) {
            await head(for: id, nil, false) { id }
            return
        }

        let tplName = Self.dailyTemplateSetting
        let tplPath = tplName.hasSuffix(".md") ? "模板/\(tplName)" : "模板/\(tplName).md"
        var initialText = "# \(Templates.formatMoment(moment, pattern: "M月D日 dddd"))\n\n"
        var cursorPos: Int?
        if let tplId = try? await library.id(of: tplPath, in: place),
           let openedTpl = try? await library.open(tplId, quietly: true) {
            let expanded = Templates.expand(openedTpl.text, title: fileStem, folder: folder, now: moment)
            initialText = expanded.text
            cursorPos = expanded.cursor
        }
        guard let created = await add(in: place, folder: folder, name: fileStem, text: initialText) else { return }
        fresh = cursorPos == nil ? created.id : nil
        show(created.id, at: cursorPos.map { $0..<$0 })
    }

    /// 当前可写来源里“模板”文件夹下的全部模板文档。
    var templateDocs: [DocCard] {
        let targetPlace = room?.place ?? writable.first?.id
        return docs.filter { card in
            (targetPlace == nil || card.place == targetPlace) &&
                (card.folder == "模板" || card.path.hasPrefix("模板/"))
        }
    }

    func newDocFromTemplate(_ tpl: DocCard, customTitle: String = "") async {
        guard let target = room ?? writable.first.map({ Where(place: $0.id, path: "") }) else { return }
        guard let openedTpl = await attempt({ try await library.open(tpl.id, quietly: true) }) else { return }
        let now = Templates.Moment.from(.now)
        let stem = customTitle.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty ? "未命名" : customTitle.trimmingCharacters(in: .whitespacesAndNewlines)
        let expanded = Templates.expand(openedTpl.text, title: stem, folder: target.path, now: now)
        guard let created = await add(in: target.place, folder: target.path, name: stem, text: expanded.text) else { return }
        fresh = expanded.cursor == nil ? created.id : nil
        show(created.id, at: expanded.cursor.map { $0..<$0 })
    }

    /// 从剪贴板新建：如果是单个网址则留题目和链接；如果是 HTML 则转成 Markdown；否则照纯文字新建。
    func newDocFromClipboard() async {
        guard let target = room ?? writable.first.map({ Where(place: $0.id, path: "") }) else {
            trouble = "没有能写的来源，先添加一个文件夹"
            return
        }
        let plain = MarkioPasteboard.readPlainText()?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
        if let url = Self.singleWebURL(in: plain) {
            let hostTitle = url.host ?? "网页收藏"
            let body = "# \(hostTitle)\n\n<\(url.absoluteString)>\n"
            await create(in: target.place, folder: target.path, name: hostTitle, text: body)
            return
        }
        var content = plain
        if MarkioPasteboard.readRawMarkdown() == nil, let html = MarkioPasteboard.readHtml() {
            let md = HtmlPaste.toMarkdown(html)
            if !md.isEmpty { content = md }
        }
        let firstHeading = analyze(content).title
        let title = (firstHeading?.isEmpty == false ? firstHeading! : "剪贴板笔记").prefix(40)
        await create(in: target.place, folder: target.path, name: String(title), text: content)
    }

    private static func singleWebURL(in text: String) -> URL? {
        guard !text.isEmpty, !text.contains("\n"), !text.contains(" "),
              (text.lowercased().hasPrefix("http://") || text.lowercased().hasPrefix("https://")),
              let url = URL(string: text), url.host != nil
        else { return nil }
        return url
    }

    /// 处理从小组件、分享扩展或系统深链进来的 `com.welape.markio://` 与 `markio://` 动作。
    func handleAppActionURL(_ url: URL) async -> Bool {
        let scheme = url.scheme?.lowercased() ?? ""
        guard scheme == "com.welape.markio" || scheme == "markio" else { return false }
        let host = (url.host ?? "").lowercased()
        switch host {
        case "today":
            await today()
            return true
        case "quick-note":
            showsQuickNoteSheet = true
            return true
        case "clip":
            let comps = URLComponents(url: url, resolvingAgainstBaseURL: false)
            let rawUrl = comps?.queryItems?.first(where: { $0.name == "url" })?.value?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
            // 绝不静默落盘，打开剪藏预览单子由用户核对点选
            webClipInitialUrl = rawUrl
            return true
        case "doc":
            let idStr = url.pathComponents.dropFirst().first ?? ""
            if let id = UUID(uuidString: idStr) {
                show(id)
                return true
            }
            return false
        case "capture":
            let comps = URLComponents(url: url, resolvingAgainstBaseURL: false)
            let rawText = comps?.queryItems?.first(where: { $0.name == "text" })?.value?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
            let rawTitle = comps?.queryItems?.first(where: { $0.name == "title" })?.value?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
            guard !rawText.isEmpty, let place = writable.first?.id else { return false }
            let title = rawTitle.isEmpty ? String((rawText.split(whereSeparator: \.isNewline).first ?? "分享摘录").prefix(30)) : String(rawTitle.prefix(40))
            let body: String = if Self.singleWebURL(in: rawText) != nil {
                "# \(title)\n\n<\(rawText)>\n"
            } else {
                rawText
            }
            await create(in: place, folder: "", name: title, text: body)
            return true
        default:
            return false
        }
    }

    /// 同步最近几篇到 App Group，并消费分享扩展与本机剪藏收件箱暂存的待收条目。
    func syncWidgetSnapshotAndDrainShareInbox() async {
        await store.drainAllClipInboxes()
        let shared = UserDefaults(suiteName: "group.com.welape.markio")
        let recentsPayload: [[String: String]] = store.recents.prefix(5).map {
            ["id": $0.id.uuidString, "name": $0.name]
        }
        shared?.set(recentsPayload, forKey: "widgetRecents")

        if let queued = shared?.array(forKey: "pendingSharedCaptures") as? [[String: String]], !queued.isEmpty,
           let place = writable.first?.id {
            shared?.removeObject(forKey: "pendingSharedCaptures")
            for item in queued {
                let rawHtml = item["html"] ?? ""
                let rawUrl = (item["url"] ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
                let rawBase = (item["base"] ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
                let rawSel = item["selection"] ?? ""
                let rawTitle = (item["title"] ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
                if !rawHtml.isEmpty || !rawUrl.isEmpty {
                    var clip = WebClipper.extract(
                        url: rawUrl,
                        html: rawHtml.isEmpty ? nil : rawHtml,
                        baseUrl: rawBase.isEmpty ? rawUrl : rawBase,
                        selectionHtml: rawSel.isEmpty ? nil : rawSel
                    )
                    if clip.title.isEmpty && !rawTitle.isEmpty { clip.title = rawTitle }
                    if !clip.isBlocked && !clip.markdownBody.isEmpty {
                        _ = await store.saveExtractedClip(clip, in: place, folder: "剪藏")
                        continue
                    }
                }
                let text = (item["text"] ?? rawUrl).trimmingCharacters(in: .whitespacesAndNewlines)
                guard !text.isEmpty else { continue }
                let title = rawTitle.isEmpty ? String((text.split(whereSeparator: \.isNewline).first ?? "分享摘录").prefix(30)) : String(rawTitle.prefix(40))
                let body = Self.singleWebURL(in: text) != nil ? "# \(title)\n\n<\(text)>\n" : text
                _ = await add(in: place, folder: "", name: title, text: body)
            }
        }
    }
}

// MARK: - 2. 侧栏与书架“今天”月历（写过的那天有点，左右翻月，点哪天开哪天）

struct MonthlyCalendarPopover: View {
    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin
    @State private var shownMonth: CalendarDay = {
        let now = Templates.Moment.from(.now).day
        return CalendarDay(year: now.year, month: now.month, day: 1)
    }()

    private static let weekdayLabels = ["一", "二", "三", "四", "五", "六", "日"]

    private var writtenDaysInMonth: Set<Int> {
        let ymPrefix = String(format: "%04d-%02d-", shownMonth.year, shownMonth.month)
        var days = Set<Int>()
        let cal = Calendar.current
        for card in model.docs {
            if card.stem.hasPrefix(ymPrefix), let d = CalendarDay.parse(String(card.stem.prefix(10))) {
                days.insert(d.day)
            } else {
                let c = cal.dateComponents([.year, .month, .day], from: card.modified)
                if c.year == shownMonth.year && c.month == shownMonth.month, let d = c.day {
                    days.insert(d)
                }
            }
        }
        return days
    }

    var body: some View {
        let today = Templates.Moment.from(.now).day
        let totalDays = CalendarDay.daysInMonth(year: shownMonth.year, month: shownMonth.month)
        let firstWeekday = shownMonth.isoWeekday // 1..7
        let leadingBlanks = firstWeekday - 1
        let written = writtenDaysInMonth

        VStack(spacing: 10) {
            HStack {
                Button { shownMonth = shownMonth.addingMonths(-1) } label: {
                    Image(systemName: "chevron.left").frame(width: 26, height: 26)
                }
                .buttonStyle(.plain)
                Spacer()
                Text(String(format: "%04d年%d月", shownMonth.year, shownMonth.month))
                    .themed(.ui, 13.5, weight: 600, .ink)
                Spacer()
                Button("今天") {
                    shownMonth = CalendarDay(year: today.year, month: today.month, day: 1)
                    Task { await model.openDailyNote(for: today) }
                }
                .font(.caption.weight(.medium))
                .buttonStyle(.plain)
                .foregroundStyle(skin.color(.accent))
                Button { shownMonth = shownMonth.addingMonths(1) } label: {
                    Image(systemName: "chevron.right").frame(width: 26, height: 26)
                }
                .buttonStyle(.plain)
            }

            LazyVGrid(columns: Array(repeating: GridItem(.flexible(), spacing: 2), count: 7), spacing: 6) {
                ForEach(Self.weekdayLabels, id: \.self) { label in
                    Text(label).themed(.ui, 11, .ink3)
                }
                ForEach(0..<leadingBlanks, id: \.self) { _ in
                    Color.clear.frame(height: 28)
                }
                ForEach(1...totalDays, id: \.self) { d in
                    let dayObj = CalendarDay(year: shownMonth.year, month: shownMonth.month, day: d)
                    let isToday = dayObj == today
                    let hasDoc = written.contains(d)
                    Button {
                        Task { await model.openDailyNote(for: dayObj) }
                    } label: {
                        VStack(spacing: 2) {
                            Text("\(d)")
                                .font(skin.digits(12.5))
                                .foregroundStyle(skin.color(isToday ? .onAccent : .ink))
                            Circle()
                                .fill(hasDoc ? skin.color(isToday ? .onAccent : .accent) : .clear)
                                .frame(width: 4, height: 4)
                        }
                        .frame(width: 28, height: 28)
                        .background(isToday ? skin.color(.accent) : .clear, in: RoundedRectangle(cornerRadius: 6))
                        .contentShape(.rect)
                    }
                    .buttonStyle(.plain)
                }
            }
        }
        .padding(12)
        .frame(width: 248)
        .background(skin.color(.raised))
    }
}

// MARK: - 3. 书架时间线视图（按天排全部文档，左边一条日期线）

struct ShelfTimelineView: View {
    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin

    private var groupedByDay: [(day: String, cards: [DocCard])] {
        var buckets: [String: [DocCard]] = [:]
        var order: [String] = []
        for card in model.docs {
            let d = AppModel.day(card.modified)
            if buckets[d] == nil {
                order.append(d)
                buckets[d] = []
            }
            buckets[d]?.append(card)
        }
        return order.map { ($0, buckets[$0] ?? []) }
    }

    var body: some View {
        LazyVStack(alignment: .leading, spacing: 0) {
            ForEach(groupedByDay, id: \.day) { section in
                HStack(alignment: .top, spacing: 16) {
                    VStack(alignment: .trailing, spacing: 4) {
                        Text(section.day)
                            .font(skin.digits(12.5))
                            .foregroundStyle(skin.color(.ink2))
                            .frame(width: 92, alignment: .trailing)
                    }
                    .padding(.top, 11)

                    VStack(spacing: 0) {
                        Circle().fill(skin.color(.accent)).frame(width: 7, height: 7).padding(.top, 15)
                        Rectangle().fill(skin.color(.line)).frame(width: 1).frame(maxHeight: .infinity)
                    }

                    VStack(alignment: .leading, spacing: 2) {
                        ForEach(section.cards) { card in
                            Button { model.show(card.id) } label: {
                                DocRow(card: card, showsExcerpt: true)
                            }
                            .buttonStyle(.plain)
                        }
                    }
                    .padding(.bottom, 18)
                }
            }
        }
    }
}

// MARK: - 4. 待办按日子分成四组（过了 / 今天 / 以后 / 没定日子）+ 本地通知提醒（含“做完了”动作）

@MainActor
final class TodoReminderCenter: NSObject, @preconcurrency UNUserNotificationCenterDelegate {
    static let shared = TodoReminderCenter()
    private static let categoryId = "MARKIO_TODO_REMINDER"
    private static let markDoneActionId = "MARKIO_TODO_DONE"
    private static let askedPermissionKey = "askedTodoNotificationPermission"

    weak var store: Store?

    func configure(store: Store) {
        self.store = store
        let center = UNUserNotificationCenter.current()
        center.delegate = self
        let doneAction = UNNotificationAction(identifier: Self.markDoneActionId, title: "做完了", options: [])
        let category = UNNotificationCategory(identifier: Self.categoryId, actions: [doneAction], intentIdentifiers: [])
        center.setNotificationCategories([category])
    }

    /// 第一次出现带钟点的待办时才向用户申请通知权限；做完并同步过的自动撤掉通知。
    func syncReminders(todos: [Todo]) async {
        let now = Templates.Moment.from(.now)
        var timedTodos: [(todo: Todo, parsed: TaskDates.ParsedTask, hour: Int, minute: Int)] = []
        for todo in todos {
            let parsed = TaskDates.parse(todo.text)
            guard let day = parsed.day, let at = parsed.at else { continue }
            let cols = at.split(separator: ":")
            guard cols.count == 2, let h = Int(cols[0]), let m = Int(cols[1]) else { continue }
            if TaskDates.group(day: day, at: at, now: now) != .over {
                timedTodos.append((todo, parsed, h, m))
            }
        }

        let center = UNUserNotificationCenter.current()
        let activeIds = Set(timedTodos.map { reminderIdentifier(for: $0.todo) })

        // 移除已完成或已不在列表里的待办通知
        let pending = await center.pendingNotificationRequests()
        let staleIds = pending.map(\.identifier).filter { $0.hasPrefix("markio.todo.") && !activeIds.contains($0) }
        if !staleIds.isEmpty {
            center.removePendingNotificationRequests(withIdentifiers: staleIds)
            center.removeDeliveredNotifications(withIdentifiers: staleIds)
        }

        guard !timedTodos.isEmpty else { return }
        if !UserDefaults.standard.bool(forKey: Self.askedPermissionKey) {
            UserDefaults.standard.set(true, forKey: Self.askedPermissionKey)
            _ = try? await center.requestAuthorization(options: [.alert, .sound])
        }
        let settings = await center.notificationSettings()
        guard settings.authorizationStatus == .authorized || settings.authorizationStatus == .provisional else { return }

        for item in timedTodos.prefix(60) {
            guard let day = item.parsed.day else { continue }
            let reqId = reminderIdentifier(for: item.todo)
            var comps = DateComponents()
            (comps.year, comps.month, comps.day, comps.hour, comps.minute) = (day.year, day.month, day.day, item.hour, item.minute)
            let content = UNMutableNotificationContent()
            content.title = item.todo.card.name
            content.body = item.parsed.show
            content.sound = .default
            content.categoryIdentifier = Self.categoryId
            content.userInfo = [
                "docId": item.todo.card.id.uuidString,
                "mark": item.todo.mark,
                "text": item.todo.text,
            ]
            let trigger = UNCalendarNotificationTrigger(dateMatching: comps, repeats: false)
            try? await center.add(UNNotificationRequest(identifier: reqId, content: content, trigger: trigger))
        }
    }

    private func reminderIdentifier(for todo: Todo) -> String {
        "markio.todo.\(todo.card.id.uuidString).\(todo.mark)"
    }

    func userNotificationCenter(
        _ center: UNUserNotificationCenter,
        didReceive response: UNNotificationResponse
    ) async {
        guard response.actionIdentifier == Self.markDoneActionId,
              let store,
              let docStr = response.notification.request.content.userInfo["docId"] as? String,
              let docId = UUID(uuidString: docStr),
              let mark = response.notification.request.content.userInfo["mark"] as? Int,
              let text = response.notification.request.content.userInfo["text"] as? String,
              let card = store.cards[docId]
        else { return }
        let todo = Todo(card: card, text: text, mark: mark)
        let helper = AppModel(store)
        _ = await helper.finish(todo)
    }
}

extension TaskDates.Bucket {
    var displayTitle: String {
        switch self {
        case .over: "过了"
        case .today: "今天"
        case .later: "以后"
        case .none: "没定日子"
        }
    }
}

extension AppModel {
    /// 修改一条待办上的 `@YYYY-MM-DD[ HH:mm]` 日子（最小改动写回）。
    func setTodoDate(_ todo: Todo, day: CalendarDay?, at: String?) async {
        await attempt {
            let opened = try await library.open(todo.card.id, quietly: true)
            guard let task = analyze(opened.text).tasks.first(where: { !$0.isDone && ($0.mark.lowerBound == todo.mark || $0.text == todo.text) }) else { return }
            let ns = opened.text as NSString
            let rawTask = ns.substring(with: NSRange(task.range))
            guard let updatedTask = TaskDates.setDate(in: rawTask, day: day, at: at) else { return }
            let newDocText = ns.replacingCharacters(in: NSRange(task.range), with: updatedTask)
            _ = try await library.save(todo.card.id, text: newDocText, from: opened.version, coding: opened.coding)
            store.wrote(todo.card.id, by: nil)
            try await refresh()
        }
    }
}

// MARK: - 5. 随手记小框（关掉也留着草稿）、钉在角上的待办（总在最前）与菜单栏图标

struct QuickNotePanel: View {
    let store: Store
    @AppStorage("quickNoteDraft") private var draft = ""
    @Environment(\.skin) private var skin
    @Environment(\.dismiss) private var dismiss
    @FocusState private var isFocused: Bool

    var body: some View {
        VStack(spacing: 0) {
            TextEditor(text: $draft)
                .font(skin.font(.text, 15))
                .scrollContentBackground(.hidden)
                .padding(12)
                .focused($isFocused)
                .background(skin.color(.page))

            HStack {
                if !draft.isEmpty {
                    Button("清空") { draft = "" }
                        .buttonStyle(.plain)
                        .foregroundStyle(skin.color(.ink3))
                }
                Spacer()
                Button("收进资料库") {
                    Task { await commitNote() }
                }
                .keyboardShortcut(.return, modifiers: .command)
                .buttonStyle(.borderedProminent)
                .controlSize(.small)
                .disabled(draft.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty)
            }
            .padding(.horizontal, 12)
            .padding(.vertical, 8)
            .background(skin.color(.bar))
        }
        .onAppear { isFocused = true }
    }

    private func commitNote() async {
        let text = draft.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !text.isEmpty else { return }
        await store.begin()
        guard let place = store.places.first(where: { !$0.isReadOnly })?.id else { return }
        let title = Reading_openerFallback(text)
        if (try? await store.library.create(in: place, folder: "", name: title, text: draft)) != nil {
            draft = ""
            try? await store.refresh()
            dismiss()
        }
    }

    private func Reading_openerFallback(_ text: String) -> String {
        if let t = analyze(text).title, !t.isEmpty { return String(t.prefix(30)) }
        let first = text.split(whereSeparator: \.isNewline).first.map(String.init) ?? "随手记"
        return String(first.trimmingCharacters(in: .whitespaces).prefix(24))
    }
}

#if os(macOS)
struct FloatingWindowLevelSetter: NSViewRepresentable {
    func makeNSView(context: Context) -> NSView {
        let view = NSView()
        DispatchQueue.main.async {
            view.window?.level = .floating
            view.window?.collectionBehavior.insert(.canJoinAllSpaces)
        }
        return view
    }

    func updateNSView(_ nsView: NSView, context: Context) {
        nsView.window?.level = .floating
    }
}

struct PinnedTodosWindowView: View {
    let store: Store
    @State private var model: AppModel
    @State private var chores = Chores()
    @Environment(\.skin) private var skin

    init(store: Store) {
        self.store = store
        _model = State(initialValue: AppModel(store))
    }

    var body: some View {
        let allTodos = (chores.groups ?? []).flatMap(\.todos)
        VStack(spacing: 0) {
            if allTodos.isEmpty {
                ContentUnavailableView("没有待办", systemImage: "checkmark.circle")
            } else {
                List(allTodos) { todo in
                    let isDone = chores.ticked.contains(todo.id)
                    let parsed = TaskDates.parse(todo.text)
                    HStack(spacing: 8) {
                        Button {
                            Motion.run(Motion.image) { chores.tick(todo) }
                        } label: {
                            Image(systemName: isDone ? "checkmark.square.fill" : "square")
                                .foregroundStyle(skin.color(isDone ? .accent : .ink2))
                        }
                        .buttonStyle(.plain)

                        VStack(alignment: .leading, spacing: 2) {
                            Text(parsed.show)
                                .themed(.text, 13, isDone ? .ink3 : .ink)
                                .strikethrough(isDone)
                                .lineLimit(2)
                            HStack(spacing: 6) {
                                Text(todo.card.name).themed(.ui, 11, .ink3).lineLimit(1)
                                if let d = parsed.day {
                                    Text(parsed.at.map { "\(d.formatted) \($0)" } ?? d.formatted)
                                        .font(skin.digits(11))
                                        .foregroundStyle(skin.color(.accent))
                                }
                            }
                        }
                    }
                    .listRowBackground(skin.color(.page))
                }
                .listStyle(.plain)
                .scrollContentBackground(.hidden)
            }
        }
        .background(skin.color(.page))
        .background(FloatingWindowLevelSetter())
        .task(id: store.docs) { await chores.load(model) }
    }
}

struct MarkioMenuBarMenu: View {
    let store: Store
    @Environment(\.openWindow) private var openWindow

    var body: some View {
        Button("随手记…") {
            NSApp.activate(ignoringOtherApps: true)
            openWindow(id: "quick-note")
        }
        Button("今天") {
            NSApp.activate(ignoringOtherApps: true)
            if !store.hand({ await $0.today() }) {
                Errands.shared.ask(.today)
                openWindow(id: "main")
            }
        }
        Button("钉住的待办") {
            NSApp.activate(ignoringOtherApps: true)
            openWindow(id: "pinned-todos")
        }
        if !store.recents.isEmpty {
            Divider()
            Menu("最近几篇") {
                ForEach(store.recents.prefix(8)) { recent in
                    Button(recent.name) {
                        NSApp.activate(ignoringOtherApps: true)
                        if !store.hand({ $0.show(recent.id) }) {
                            openWindow(id: "doc", value: recent.id)
                        }
                    }
                }
            }
        }
        Divider()
        Button("现在同步") {
            Task {
                for place in store.places {
                    try? await store.library.refresh(place.id)
                }
                try? await store.refresh()
            }
        }
        Divider()
        Button("打开主窗口") {
            NSApp.activate(ignoringOtherApps: true)
            openWindow(id: "main")
        }
    }
}

// MARK: - 6. macOS 服务菜单与全局快捷键（默认不设，由用户在设置里定）

@MainActor
final class MacSystemCaptureBridge: NSObject {
    static let shared = MacSystemCaptureBridge()
    weak var store: Store?
    var openQuickNote: (() -> Void)?
    private var hotKeyRef: EventHotKeyRef?
    private var handlerRef: EventHandlerRef?

    func install(store: Store, openQuickNote: @escaping () -> Void) {
        self.store = store
        self.openQuickNote = openQuickNote
        NSApp.servicesProvider = self
        applySavedGlobalHotKey()
    }

    /// macOS 服务菜单入口：把别的软件选中的文字收进 Markio。
    @objc func captureToMarkio(_ pboard: NSPasteboard, userData: String?, error: AutoreleasingUnsafeMutablePointer<NSString?>) {
        guard let text = pboard.string(forType: .string)?.trimmingCharacters(in: .whitespacesAndNewlines),
              !text.isEmpty, let store
        else { return }
        Task { @MainActor in
            await store.begin()
            guard let place = store.places.first(where: { !$0.isReadOnly })?.id else { return }
            let title = String((text.split(whereSeparator: \.isNewline).first ?? "摘录").prefix(24))
            if let card = try? await store.library.create(in: place, folder: "", name: title, text: text) {
                try? await store.refresh()
                _ = store.hand { $0.show(card.id) }
            }
        }
    }

    /// 全局快捷键设置格式：如 `"⌃⌥M"`，默认为空（不抢系统快捷键）。
    func applySavedGlobalHotKey() {
        if let ref = hotKeyRef {
            UnregisterEventHotKey(ref)
            hotKeyRef = nil
        }
        let raw = UserDefaults.standard.string(forKey: "globalQuickNoteHotKey")?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
        guard let (keyCode, modifiers) = Self.parseHotKey(raw) else { return }

        if handlerRef == nil {
            var eventType = EventTypeSpec(eventClass: OSType(kEventClassKeyboard), eventKind: UInt32(kEventHotKeyPressed))
            InstallEventHandler(GetApplicationEventTarget(), { _, _, _ -> OSStatus in
                Task { @MainActor in
                    NSApp.activate(ignoringOtherApps: true)
                    MacSystemCaptureBridge.shared.openQuickNote?()
                }
                return noErr
            }, 1, &eventType, nil, &handlerRef)
        }

        let hkID = EventHotKeyID(signature: OSType(0x4D4B494F), id: 1) // 'MKIO'
        RegisterEventHotKey(keyCode, modifiers, hkID, GetApplicationEventTarget(), 0, &hotKeyRef)
    }

    private static func parseHotKey(_ spec: String) -> (UInt32, UInt32)? {
        let s = spec.uppercased()
        guard !s.isEmpty else { return nil }
        var mods: UInt32 = 0
        if s.contains("⌘") || s.contains("CMD") { mods |= UInt32(cmdKey) }
        if s.contains("⌥") || s.contains("OPT") || s.contains("ALT") { mods |= UInt32(optionKey) }
        if s.contains("⌃") || s.contains("CTRL") { mods |= UInt32(controlKey) }
        if s.contains("⇧") || s.contains("SHIFT") { mods |= UInt32(shiftKey) }
        guard mods != 0, let last = s.unicodeScalars.last else { return nil }
        let keyMap: [Unicode.Scalar: Int] = [
            "A": kVK_ANSI_A, "B": kVK_ANSI_B, "C": kVK_ANSI_C, "D": kVK_ANSI_D, "E": kVK_ANSI_E,
            "F": kVK_ANSI_F, "G": kVK_ANSI_G, "H": kVK_ANSI_H, "I": kVK_ANSI_I, "J": kVK_ANSI_J,
            "K": kVK_ANSI_K, "L": kVK_ANSI_L, "M": kVK_ANSI_M, "N": kVK_ANSI_N, "O": kVK_ANSI_O,
            "P": kVK_ANSI_P, "Q": kVK_ANSI_Q, "R": kVK_ANSI_R, "S": kVK_ANSI_S, "T": kVK_ANSI_T,
            "U": kVK_ANSI_U, "V": kVK_ANSI_V, "W": kVK_ANSI_W, "X": kVK_ANSI_X, "Y": kVK_ANSI_Y,
            "Z": kVK_ANSI_Z, " ": kVK_Space,
        ]
        guard let code = keyMap[last] else { return nil }
        return (UInt32(code), mods)
    }
}
#endif
