#if os(macOS)
import AppKit
#else
import UIKit
#endif
import MarkioLibrary
import SwiftUI

struct ServerBookPublishTarget: Identifiable, Equatable {
    var place: Place.ID
    var localFolder: String?

    var id: String { "\(place.uuidString)/\(localFolder ?? "*")" }
}

private func copyTextToSystemPasteboard(_ text: String) {
    #if os(macOS)
    NSPasteboard.general.clearContents()
    NSPasteboard.general.setString(text, forType: .string)
    #else
    UIPasteboard.general.string = text
    #endif
}

// MARK: - 1. 单篇“公开”弹层（先保存并同步到服务端再发 PUT /note，60 秒前台轮询，412 冲突重取）

struct ServerNotePublishSheet: View {
    let docId: DocID
    @Environment(AppModel.self) private var model
    @Environment(\.openURL) private var openURL
    @Environment(\.dismiss) private var dismiss

    @State private var detail: ServerNoteDetail?
    @State private var desiredFew = false
    @State private var hasEditedFew = false
    @State private var isLoading = true
    @State private var isWorking = false
    @State private var notice: String?

    private var card: DocCard? { model.known(docId) }

    var body: some View {
        NavigationStack {
            Form {
                if let card {
                    Section {
                        LabeledContent("文章", value: card.name)
                        if let detail {
                            LabeledContent("当前状态", value: stateDescription(detail))
                            LabeledContent("谁能打开", value: (hasEditedFew ? desiredFew : detail.few) ? "只给请来的人和站主看" : "所有人都能打开")
                            if !detail.isPublic && detail.state != "held" {
                                Toggle("只给请来的人看", isOn: .init(
                                    get: { hasEditedFew ? desiredFew : detail.few },
                                    set: { desiredFew = $0; hasEditedFew = true }
                                ))
                            }
                            if let urlStr = detail.url, let url = URL(string: urlStr) {
                                HStack(spacing: 6) {
                                    Text(urlStr).font(.footnote).foregroundStyle(.secondary).lineLimit(1).truncationMode(.middle)
                                    Spacer()
                                    ChipButton("复制网址", symbol: "doc.on.doc") { copyTextToSystemPasteboard(urlStr); notice = "已复制公开网址" }
                                    ChipButton("打开", trailingSymbol: "arrow.up.right") { openURL(url) }
                                }
                            }
                        } else if isLoading {
                            ProgressView("正在查询服务端状态…")
                        }
                    }

                    if let notice {
                        Section {
                            Text(notice).font(.footnote).foregroundStyle(.secondary)
                        }
                    }

                    if let detail {
                        Section {
                            if detail.state == "draft" {
                                Text("这篇开头写着 draft: true，服务端不会公开草稿。")
                                    .font(.footnote)
                                    .foregroundStyle(.secondary)
                            } else {
                                HStack(spacing: 12) {
                                    StrongButton(
                                        detail.isPublic ? (detail.state == "changed" ? "同步并更新公开内容" : "重新同步并更新") : "同步并公开这一篇",
                                        symbol: "globe",
                                        scale: .hero,
                                        fillsWidth: !detail.isPublic
                                    ) {
                                        Task { await publishNow(card: card) }
                                    }
                                    .disabled(isWorking)

                                    if detail.isPublic {
                                        Spacer()
                                        QuietButton("收回公开", isRisk: true) {
                                            Task { await withdrawNow(card: card) }
                                        }
                                        .disabled(isWorking)
                                    }
                                }
                                .padding(.vertical, 2)
                            }
                        }
                    }
                }
            }
            .formStyle(.grouped)
            .navigationTitle("公开到网站")
            #if os(iOS)
            .navigationBarTitleDisplayMode(.inline)
            #endif
            .toolbar {
                ToolbarItem(placement: .cancellationAction) {
                    Button("完成") { dismiss() }
                }
            }
            .task {
                await reload(syncFirst: false)
                while !Task.isCancelled {
                    try? await Task.sleep(for: .seconds(60))
                    if Task.isCancelled { break }
                    await reload(syncFirst: false)
                }
            }
        }
        #if os(macOS)
        .frame(minWidth: 460, minHeight: 320)
        #endif
    }

    private func stateDescription(_ d: ServerNoteDetail) -> String {
        switch d.state {
        case "same": d.isPublic ? "已公开（与库里一致）" : "未公开"
        case "changed": "公开后又改过，点更新即可生效"
        case "fresh": "尚未公开"
        case "held": "已设为不公开"
        case "draft": "草稿（不公开）"
        default: d.state
        }
    }

    private func reload(syncFirst: Bool) async {
        guard let card else { return }
        if detail == nil { isLoading = true }
        defer { isLoading = false }
        if syncFirst {
            await model.store.saveAll()
            await model.library.flush(within: .seconds(15))
        }
        do {
            let loaded = try await model.library.serverGetNote(in: card.place, localPath: card.path)
            detail = loaded
            if !hasEditedFew { desiredFew = loaded.few }
        } catch let err as ServerApiError where err.status == 404 {
            // 新建还没传到服务端时，先存盘同步一趟再查
            if !syncFirst {
                await reload(syncFirst: true)
            } else {
                notice = err.message
            }
        } catch {
            notice = error.localizedDescription
        }
    }

    private func publishNow(card: DocCard) async {
        isWorking = true
        notice = "正在把最新改动同步到服务端…"
        defer { isWorking = false }
        await model.store.saveAll()
        await model.library.flush(within: .seconds(15))
        do {
            let fewParam: Bool? = hasEditedFew ? desiredFew : nil
            let updated = try await model.library.serverPutNote(
                in: card.place,
                localPath: card.path,
                few: fewParam,
                ifMatch: detail?.etag
            )
            detail = updated
            hasEditedFew = false
            desiredFew = updated.few
            notice = "已公开到网站"
            await model.store.probeServerSites(only: card.place)
        } catch let err as ServerApiError where err.isChanged {
            notice = err.message
            await reload(syncFirst: false)
        } catch let err as ServerApiError where err.code == "few_differs" {
            hasEditedFew = false
            notice = err.message
            await reload(syncFirst: false)
        } catch {
            notice = error.localizedDescription
        }
    }

    private func withdrawNow(card: DocCard) async {
        isWorking = true
        defer { isWorking = false }
        do {
            let updated = try await model.library.serverDeleteNote(
                in: card.place,
                localPath: card.path,
                ifMatch: detail?.etag
            )
            detail = updated
            notice = "已从网站收回"
        } catch let err as ServerApiError where err.isChanged {
            notice = err.message
            await reload(syncFirst: false)
        } catch {
            notice = error.localizedDescription
        }
    }
}

// MARK: - 2. 整本文集 / 站点公开管理弹层（支持勾选公开篇目、auto、few、断链提醒、60 秒轮询与 412 重取）

struct ServerBookPublishSheet: View {
    let target: ServerBookPublishTarget
    @Environment(AppModel.self) private var model
    @Environment(\.openURL) private var openURL
    @Environment(\.dismiss) private var dismiss

    @State private var books: [ServerBookSummary] = []
    @State private var selectedFolder: String = ""
    @State private var detail: ServerBookDetail?
    @State private var chosenPaths: Set<String> = []
    @State private var autoPublish = false
    @State private var fewOnly = false
    @State private var isWorking = false
    @State private var notice: String?

    var body: some View {
        NavigationStack {
            Form {
                if !books.isEmpty {
                    Section {
                        Picker("文集", selection: $selectedFolder) {
                            ForEach(books) { b in
                                let badge = b.isPublic ? (b.changes > 0 ? "（已公开 · \(b.changes) 处待更新）" : "（已公开）") : ""
                                Text("\(b.name)\(badge)").tag(b.folder)
                            }
                        }
                        .onChange(of: selectedFolder) {
                            Task { await loadBookDetail(folder: selectedFolder, resetChecks: true) }
                        }
                    }
                }

                if let detail {
                    Section("公开设置") {
                        Toggle("改过的和新写的自动公开", isOn: $autoPublish)
                        Toggle("只给请来的人看", isOn: $fewOnly)
                        if let urlStr = detail.summary.url, let url = URL(string: urlStr) {
                            HStack(spacing: 6) {
                                Text(urlStr).font(.footnote).foregroundStyle(.secondary).lineLimit(1).truncationMode(.middle)
                                Spacer()
                                ChipButton("复制网址", symbol: "doc.on.doc") { copyTextToSystemPasteboard(urlStr); notice = "已复制文集网址" }
                                ChipButton("打开", trailingSymbol: "arrow.up.right") { openURL(url) }
                            }
                        }
                        if detail.pictures > 0 || !detail.files.isEmpty {
                            Text("跟随公开 \(detail.pictures) 张图片、\(detail.files.count) 个附件")
                                .font(.footnote)
                                .foregroundStyle(.secondary)
                        }
                        ForEach(Array(detail.lost.enumerated()), id: \.offset) { _, lost in
                            Text("《\(lost.title)》里有 \(lost.count) 处链接指向未公开文章，网页上只显示文字")
                                .font(.footnote)
                                .foregroundStyle(.orange)
                        }
                    }

                    Section("篇目（勾选要公开的文章）") {
                        HStack {
                            ChipButton("全选可公开篇目", symbol: "checkmark.circle") {
                                chosenPaths = Set(detail.notes.filter(\.canSelectForPublish).map(\.path))
                            }
                            Spacer()
                            Text("已选 \(chosenPaths.count) / \(detail.notes.count) 篇")
                                .font(.footnote)
                                .foregroundStyle(.secondary)
                        }
                        ForEach(detail.notes) { item in
                            Toggle(isOn: .init(
                                get: { chosenPaths.contains(item.path) },
                                set: { isOn in
                                    if isOn { chosenPaths.insert(item.path) } else { chosenPaths.remove(item.path) }
                                }
                            )) {
                                HStack {
                                    VStack(alignment: .leading, spacing: 2) {
                                        Text(item.title)
                                        if let grp = item.group, !grp.isEmpty {
                                            Text(grp).font(.caption).foregroundStyle(.secondary)
                                        }
                                    }
                                    Spacer()
                                    Text(item.stateLabel).font(.caption).foregroundStyle(.secondary)
                                }
                            }
                            .disabled(!item.canSelectForPublish)
                        }
                    }

                    if let notice {
                        Section {
                            Text(notice).font(.footnote).foregroundStyle(.secondary)
                        }
                    }

                    Section {
                        HStack(spacing: 12) {
                            StrongButton(
                                detail.summary.isPublic ? "保存并更新公开文集" : "公开所选篇目",
                                symbol: "globe",
                                scale: .hero,
                                fillsWidth: !detail.summary.isPublic
                            ) {
                                Task { await applyBookPublish() }
                            }
                            .disabled(isWorking || (!detail.summary.isPublic && chosenPaths.isEmpty))

                            if detail.summary.isPublic {
                                Spacer()
                                QuietButton("取消公开整本", isRisk: true) {
                                    Task { await withdrawBook() }
                                }
                                .disabled(isWorking)
                            }
                        }
                        .padding(.vertical, 2)
                    }
                } else if notice != nil {
                    Section { Text(notice ?? "").foregroundStyle(.secondary) }
                } else {
                    Section { ProgressView("正在读取服务端文集…") }
                }
            }
            .formStyle(.grouped)
            .navigationTitle("网站文集公开")
            #if os(iOS)
            .navigationBarTitleDisplayMode(.inline)
            #endif
            .toolbar {
                ToolbarItem(placement: .cancellationAction) {
                    Button("完成") { dismiss() }
                }
            }
            .task {
                await initialLoad()
                while !Task.isCancelled {
                    try? await Task.sleep(for: .seconds(60))
                    if Task.isCancelled { break }
                    await refreshQuietly()
                }
            }
        }
        #if os(macOS)
        .frame(minWidth: 540, minHeight: 480)
        #endif
    }

    private func initialLoad() async {
        await model.store.saveAll()
        await model.library.flush(within: .seconds(10))
        do {
            let all = try await model.library.serverListBooks(in: target.place)
            books = all
            if let preferred = target.localFolder {
                let d = try await model.library.serverGetBook(in: target.place, localFolder: preferred)
                selectedFolder = d.summary.folder
                adoptDetail(d, resetChecks: true)
            } else if let first = all.first {
                selectedFolder = first.folder
                await loadBookDetail(folder: first.folder, resetChecks: true)
            }
        } catch {
            notice = error.localizedDescription
        }
    }

    private func refreshQuietly() async {
        if let list = try? await model.library.serverListBooks(in: target.place) {
            books = list
        }
        if detail != nil {
            await loadBookDetail(folder: selectedFolder, resetChecks: false)
        }
    }

    private func loadBookDetail(folder: String, resetChecks: Bool) async {
        do {
            let d = try await model.library.serverGetBook(in: target.place, localFolder: folder)
            adoptDetail(d, resetChecks: resetChecks)
        } catch {
            notice = error.localizedDescription
        }
    }

    private func adoptDetail(_ d: ServerBookDetail, resetChecks: Bool) {
        detail = d
        if resetChecks {
            autoPublish = d.summary.auto
            fewOnly = d.summary.few
            if d.summary.isPublic {
                chosenPaths = Set(d.notes.filter { $0.isPublic || ($0.state == "fresh" && d.summary.auto) }.map(\.path))
            } else {
                chosenPaths = Set(d.notes.filter(\.canSelectForPublish).map(\.path))
            }
        }
    }

    private func applyBookPublish() async {
        guard let cur = detail else { return }
        isWorking = true
        defer { isWorking = false }
        do {
            let docs = cur.notes.filter { chosenPaths.contains($0.path) && $0.canSelectForPublish }.map(\.path)
            let updated = try await model.library.serverPutBook(
                in: target.place,
                localFolder: selectedFolder,
                docs: docs,
                auto: autoPublish,
                few: fewOnly,
                ifMatch: cur.etag
            )
            adoptDetail(updated, resetChecks: true)
            if let list = try? await model.library.serverListBooks(in: target.place) { books = list }
            notice = "已更新公开文集"
        } catch let err as ServerApiError where err.isChanged {
            notice = err.message
            await loadBookDetail(folder: selectedFolder, resetChecks: true)
        } catch {
            notice = error.localizedDescription
        }
    }

    private func withdrawBook() async {
        guard let cur = detail else { return }
        isWorking = true
        defer { isWorking = false }
        do {
            try await model.library.serverDeleteBook(in: target.place, localFolder: selectedFolder, ifMatch: cur.etag)
            if let list = try? await model.library.serverListBooks(in: target.place) { books = list }
            await loadBookDetail(folder: selectedFolder, resetChecks: true)
            notice = "已取消公开"
        } catch let err as ServerApiError where err.isChanged {
            notice = err.message
            await loadBookDetail(folder: selectedFolder, resetChecks: true)
        } catch {
            notice = error.localizedDescription
        }
    }
}

// MARK: - 3. 访客问题与未写到空白面板（回复一键插入 [[引用]]、状态切换、60 秒前台轮询、不记录问题编号）

struct ServerQuestionsSheet: View {
    let initialPlace: Place.ID
    @Environment(AppModel.self) private var model
    @Environment(\.dismiss) private var dismiss

    private enum FilterTab: String, CaseIterable, Identifiable {
        case waiting = "等着回"
        case all = "全部提问"
        case gaps = "没写到的"
        var id: String { rawValue }
    }

    @State private var activePlace: Place.ID
    @State private var tab: FilterTab = .waiting
    @State private var questions: [ServerQuestionItem] = []
    @State private var gaps: [ServerGapItem] = []
    @State private var selectedQuestionId: String?
    @State private var thread: ServerQuestionThread?
    @State private var refs: [ServerQuestionRef] = []
    @State private var replyDraft = ""
    @State private var isSending = false
    @State private var notice: String?

    init(initialPlace: Place.ID) {
        self.initialPlace = initialPlace
        _activePlace = State(initialValue: initialPlace)
    }

    private var serverPlaces: [Place] {
        model.places.filter { model.store.serverSites[$0.id] != nil }
    }

    var body: some View {
        NavigationStack {
            VStack(spacing: 0) {
                HStack(spacing: 12) {
                    if serverPlaces.count > 1 {
                        Picker("站点", selection: $activePlace) {
                            ForEach(serverPlaces) { p in Text(p.name).tag(p.id) }
                        }
                        .frame(maxWidth: 180)
                        .onChange(of: activePlace) {
                            selectedQuestionId = nil
                            thread = nil
                            Task { await reloadList() }
                        }
                    }
                    Picker("筛选", selection: $tab) {
                        ForEach(FilterTab.allCases) { t in Text(t.rawValue).tag(t) }
                    }
                    .pickerStyle(.segmented)
                    .onChange(of: tab) {
                        Task { await reloadList() }
                    }
                }
                .padding(12)

                Divider()

                if tab == .gaps {
                    gapsView
                } else {
                    questionsSplitView
                }

                if let notice {
                    Divider()
                    Text(notice)
                        .font(.footnote)
                        .foregroundStyle(.secondary)
                        .frame(maxWidth: .infinity, alignment: .leading)
                        .padding(.horizontal, 14)
                        .padding(.vertical, 6)
                }
            }
            .navigationTitle(model.store.serverSites[activePlace]?.name.appending(" · 访客问题") ?? "访客问题")
            #if os(iOS)
            .navigationBarTitleDisplayMode(.inline)
            #endif
            .toolbar {
                ToolbarItem(placement: .primaryAction) {
                    Button("刷新", systemImage: "arrow.clockwise") { Task { await reloadList() } }
                }
                ToolbarItem(placement: .cancellationAction) {
                    Button("完成") { dismiss() }
                }
            }
            .task {
                await reloadList()
                while !Task.isCancelled {
                    try? await Task.sleep(for: .seconds(60))
                    if Task.isCancelled { break }
                    await reloadList()
                }
            }
        }
        #if os(macOS)
        .frame(minWidth: 700, minHeight: 500)
        #endif
    }

    private var gapsView: some View {
        List {
            if gaps.isEmpty {
                Text("暂无访客搜不到答案的问题").foregroundStyle(.secondary)
            }
            ForEach(gaps) { gap in
                HStack {
                    VStack(alignment: .leading, spacing: 4) {
                        Text(gap.question).font(.body.weight(.medium))
                        Text("被搜过 \(gap.count) 次").font(.caption).foregroundStyle(.secondary)
                    }
                    Spacer()
                    if model.isWritable(activePlace) {
                        SecondaryButton("写一篇", symbol: "square.and.pencil") {
                            Task { await createNoteFromGap(gap) }
                        }
                    }
                    QuietButton("不用管了", isRisk: true) {
                        Task { await dismissGap(gap) }
                    }
                }
                .padding(.vertical, 4)
            }
        }
    }

    private var questionsSplitView: some View {
        HStack(spacing: 0) {
            List(questions, selection: $selectedQuestionId) { item in
                VStack(alignment: .leading, spacing: 4) {
                    HStack {
                        Text(item.question).font(.subheadline.weight(item.state == "waiting" ? .semibold : .regular)).lineLimit(1)
                        Spacer()
                        Text(item.stateLabel).font(.caption2).foregroundStyle(.secondary)
                    }
                    Text(item.last.text).font(.caption).foregroundStyle(.secondary).lineLimit(2)
                }
                .padding(.vertical, 3)
                .tag(item.id)
            }
            .frame(minWidth: 220, maxWidth: 280)
            .onChange(of: selectedQuestionId) {
                if let qid = selectedQuestionId {
                    Task { await loadThread(id: qid) }
                }
            }

            Divider()

            if let thread {
                VStack(alignment: .leading, spacing: 10) {
                    HStack {
                        Text(thread.question).font(.headline)
                        Spacer()
                        Menu("状态：\(stateText(thread.state))") {
                            Button("标为已解决") { Task { await changeState(id: thread.id, to: "solved") } }
                            Button("重新标为等着回") { Task { await changeState(id: thread.id, to: "waiting") } }
                            Divider()
                            Button("标为垃圾", role: .destructive) { Task { await changeState(id: thread.id, to: "spam") } }
                        }
                    }

                    ScrollView {
                        VStack(alignment: .leading, spacing: 8) {
                            ForEach(Array(thread.messages.enumerated()), id: \.offset) { _, msg in
                                VStack(alignment: .leading, spacing: 3) {
                                    Text(msg.mine ? "站主" : "访客")
                                        .font(.caption.weight(.semibold))
                                        .foregroundStyle(.secondary)
                                    Text(msg.text)
                                        .padding(10)
                                        .background(Color.secondary.opacity(msg.mine ? 0.16 : 0.08), in: .rect(cornerRadius: 8))
                                }
                                .frame(maxWidth: .infinity, alignment: msg.mine ? .trailing : .leading)
                            }
                        }
                    }

                    if !refs.isEmpty {
                        ScrollView(.horizontal, showsIndicators: false) {
                            HStack(spacing: 8) {
                                ForEach(refs) { ref in
                                    Button {
                                        if !replyDraft.isEmpty && !replyDraft.hasSuffix(" ") { replyDraft += " " }
                                        replyDraft += ref.link
                                    } label: {
                                        Text("插入 \(ref.link)")
                                            .font(.caption)
                                            .padding(.horizontal, 8)
                                            .padding(.vertical, 4)
                                            .background(Color.secondary.opacity(0.12), in: .capsule)
                                    }
                                    .buttonStyle(.plain)
                                    .help(ref.text)
                                }
                            }
                        }
                    }

                    HStack(alignment: .bottom, spacing: 8) {
                        TextField("用 Markdown 回复访客…", text: $replyDraft, axis: .vertical)
                            .lineLimit(2...5)
                            .textFieldStyle(.roundedBorder)
                        StrongButton("发送", symbol: "paperplane.fill") {
                            Task { await sendReply(id: thread.id) }
                        }
                        .disabled(isSending || replyDraft.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty)
                    }
                }
                .padding(14)
                .frame(maxWidth: .infinity, maxHeight: .infinity)
            } else {
                Text(questions.isEmpty ? "当前没有待处理的访客提问" : "点左边一条提问查看对话与候选引用")
                    .foregroundStyle(.secondary)
                    .frame(maxWidth: .infinity, maxHeight: .infinity)
            }
        }
    }

    private func stateText(_ s: String) -> String {
        switch s {
        case "waiting": "等着回"
        case "answered": "已回复"
        case "solved": "已解决"
        case "spam": "垃圾"
        default: s
        }
    }

    private func reloadList() async {
        notice = nil
        do {
            if tab == .gaps {
                gaps = try await model.library.serverListGaps(in: activePlace)
            } else {
                let filter = tab == .waiting ? "waiting" : nil
                let page = try await model.library.serverListQuestions(in: activePlace, state: filter)
                questions = page.questions
                if let curId = selectedQuestionId, questions.contains(where: { $0.id == curId }) {
                    await loadThread(id: curId)
                } else if let first = questions.first {
                    selectedQuestionId = first.id
                    await loadThread(id: first.id)
                } else {
                    thread = nil
                    refs = []
                }
            }
            await model.store.probeServerSites(only: activePlace)
        } catch {
            notice = error.localizedDescription
        }
    }

    private func loadThread(id: String) async {
        do {
            async let t = model.library.serverGetQuestion(in: activePlace, id: id)
            async let r = model.library.serverGetQuestionRefs(in: activePlace, id: id)
            thread = try await t
            refs = (try? await r) ?? []
        } catch {
            notice = error.localizedDescription
        }
    }

    private func sendReply(id: String) async {
        let text = replyDraft.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !text.isEmpty else { return }
        isSending = true
        defer { isSending = false }
        do {
            let updated = try await model.library.serverReplyQuestion(in: activePlace, id: id, text: text, ifMatch: thread?.etag)
            thread = updated
            replyDraft = ""
            await reloadList()
        } catch let err as ServerApiError where err.isChanged {
            notice = err.message
            await loadThread(id: id)
        } catch {
            notice = error.localizedDescription
        }
    }

    private func changeState(id: String, to nextState: String) async {
        do {
            let updated = try await model.library.serverSetQuestionState(in: activePlace, id: id, state: nextState, ifMatch: thread?.etag)
            thread = updated
            await reloadList()
        } catch let err as ServerApiError where err.isChanged {
            notice = err.message
            await loadThread(id: id)
        } catch {
            notice = error.localizedDescription
        }
    }

    private func dismissGap(_ gap: ServerGapItem) async {
        do {
            try await model.library.serverDeleteGap(in: activePlace, question: gap.question)
            gaps.removeAll { $0.question == gap.question }
        } catch {
            notice = error.localizedDescription
        }
    }

    private func createNoteFromGap(_ gap: ServerGapItem) async {
        let cleanTitle = ImportNames.sanitizeFileName(gap.question)
        if let card = await model.attempt({ try await model.library.create(in: activePlace, folder: "", name: cleanTitle, text: "# \(gap.question)\n\n") }) {
            try? await model.refresh()
            dismiss()
            model.show(card.id)
        }
    }
}
