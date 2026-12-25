import CryptoKit
import Foundation
import MarkioAssist
import MarkioLibrary
import MarkioText
import SwiftUI
import UniformTypeIdentifiers
import WebKit
#if os(macOS)
import AppKit
#else
import UIKit
#endif

// MARK: - 共享标识类型

enum SiteExportScope: Identifiable, Equatable {
    case place(Place.ID)
    case book(Book)

    var id: String {
        switch self {
        case let .place(pid): "place:\(pid.uuidString)"
        case let .book(b): "book:\(b.id)"
        }
    }
}

enum GraphScope: Identifiable, Equatable {
    case neighborhood(DocID)
    case full

    var id: String {
        switch self {
        case let .neighborhood(docId): "near:\(docId.uuidString)"
        case .full: "full"
        }
    }
}

struct ImportUndoTicket: Equatable {
    var place: Place.ID
    var createdPaths: [String]
    var summary: String
    var reportPath: String?
}

// MARK: - 1. 导入向导（先看单子后落盘、能停、导入记录、OPML 一键转订阅、底部撤销整批移入回收站）

extension ImportSourceKind {
    var displayTitle: String {
        switch self {
        case .auto: "自动识别"
        case .folder: "文件夹 / 单文件"
        case .obsidian: "Obsidian"
        case .bear: "Bear / TextBundle"
        case .docx: "Word (.docx / 飞书 / 腾讯 / WPS)"
        case .lakebook: "语雀 (.lakebook)"
        case .notion: "Notion"
        case .enex: "Evernote (.enex)"
        case .siyuan: "思源笔记 (.sy.zip)"
        case .flomo: "flomo"
        case .weread: "微信读书"
        case .logseq: "Logseq"
        case .roam: "Roam Research"
        }
    }
}

struct ImportWizardSheet: View {
    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin
    @Environment(\.dismiss) private var dismiss

    @State private var selectedPlace: Place.ID?
    @State private var targetFolder = "导入"
    @State private var pickedURL: URL?
    @State private var enexPassphrase = ""
    @State private var includeBearTrashed = false
    @State private var plan: ImportPlan?
    @State private var previewError: String?
    @State private var isPickingFile = false
    @State private var isRunning = false
    @State private var cancelFlag = CancelFlag()
    @State private var outcome: ImportOutcome?

    private final class CancelFlag: @unchecked Sendable {
        private let lock = NSLock()
        private var cancelled = false
        var isCancelled: Bool { lock.withLock { cancelled } }
        func cancel() { lock.withLock { cancelled = true } }
        func reset() { lock.withLock { cancelled = false } }
    }

    var body: some View {
        NavigationStack {
            Form {
                Section("放到哪里") {
                    Picker("来源", selection: $selectedPlace) {
                        ForEach(model.writable) { place in
                            Text(place.name).tag(Place.ID?.some(place.id))
                        }
                    }
                    LabeledContent("文件夹") {
                        TextField("留空放根目录", text: $targetFolder)
                            .multilineTextAlignment(.trailing)
                            .onSubmit { Task { await refreshPreview() } }
                    }
                }
                .listRowBackground(skin.color(.page))

                Section("来源包或文件夹") {
                    HStack(spacing: 8) {
                        Text(pickedURL?.lastPathComponent ?? "未选择")
                            .themed(.ui, 14, pickedURL == nil ? .ink3 : .ink)
                            .lineLimit(1)
                        Spacer()
                        SecondaryButton("选择文件…", symbol: "doc") { pickSource(folder: false) }
                        #if os(macOS)
                        ChipButton("文件夹…", symbol: "folder") { pickSource(folder: true) }
                        #endif
                    }
                    if pickedURL?.pathExtension.lowercased() == "enex" {
                        SecureField("加密片段口令（选填）", text: $enexPassphrase)
                            .onSubmit { Task { await refreshPreview() } }
                    }
                    if let ext = pickedURL?.pathExtension.lowercased(), ext == "bear2bk" || ext == "zip" {
                        Toggle("包含废纸篓条目", isOn: $includeBearTrashed)
                            .onChange(of: includeBearTrashed) { Task { await refreshPreview() } }
                    }
                }
                .listRowBackground(skin.color(.page))

                if let previewError {
                    Section {
                        Text(previewError).foregroundStyle(skin.color(.bad))
                    }
                    .listRowBackground(skin.color(.page))
                }

                if let plan {
                    if let rejected = plan.rejectedReason {
                        Section("导出方法") {
                            Text(rejected).themed(.ui, 14, .ink)
                        }
                        .listRowBackground(skin.color(.page))
                    } else {
                        Section("导入清单") {
                            LabeledContent("格式") { Text(plan.kind.displayTitle) }
                            LabeledContent("笔记") { Text("\(plan.docsCount) 篇").monospacedDigit() }
                            LabeledContent("附件") { Text("\(plan.attachmentsCount) 个").monospacedDigit() }
                            if let opml = plan.detectedOpml {
                                Button("这是订阅清单（OPML），加进订阅") {
                                    importOpmlToFeeds(opml)
                                }
                                .foregroundStyle(skin.color(.accent))
                            }
                        }
                        .listRowBackground(skin.color(.page))

                        if !plan.warnings.isEmpty {
                            Section("带不过来的地方（\(plan.warnings.count) 处，会存进《导入记录》）") {
                                ForEach(Array(plan.warnings.prefix(30).enumerated()), id: \.offset) { _, warn in
                                    VStack(alignment: .leading, spacing: 2) {
                                        Text(warn.docTitle).themed(.ui, 13.5, weight: 600, .ink)
                                        Text(warn.detail).themed(.ui, 12.5, .ink2)
                                    }
                                }
                            }
                            .listRowBackground(skin.color(.page))
                        }
                    }
                }

                if let outcome {
                    Section("结果") {
                        LabeledContent("新写") { Text("\(outcome.writtenCount) 篇").monospacedDigit() }
                        if outcome.updatedCount > 0 {
                            LabeledContent("更新") { Text("\(outcome.updatedCount) 篇").monospacedDigit() }
                        }
                        if outcome.skippedUnchangedCount > 0 {
                            LabeledContent("未变跳过") { Text("\(outcome.skippedUnchangedCount) 篇").monospacedDigit() }
                        }
                        if outcome.conflictBesideCount > 0 {
                            LabeledContent("两边都改过，另存") { Text("\(outcome.conflictBesideCount) 篇").monospacedDigit() }
                        }
                        if let stopped = outcome.stoppedError {
                            Text(stopped).foregroundStyle(skin.color(.bad))
                        }
                        if let reportPath = outcome.reportPath, let pid = selectedPlace {
                            ChipButton("打开《导入记录》", trailingSymbol: "arrow.up.right") {
                                Task {
                                    await model.open(Where(place: pid, path: reportPath))
                                    dismiss()
                                }
                            }
                        }
                    }
                    .listRowBackground(skin.color(.page))
                }
            }
            .formStyle(.grouped)
            .listPaper(skin)
            .navigationTitle("导入笔记")
            #if os(iOS)
            .navigationBarTitleDisplayMode(.inline)
            .fileImporter(isPresented: $isPickingFile, allowedContentTypes: [.data, .folder]) { result in
                if let url = try? result.get() {
                    pickedURL = url
                    Task { await refreshPreview() }
                }
            }
            #endif
            .toolbar {
                ToolbarItem(placement: .cancellationAction) {
                    if isRunning {
                        Button("停下") { cancelFlag.cancel() }
                    } else {
                        Button("关闭") { dismiss() }
                    }
                }
                ToolbarItem(placement: .confirmationAction) {
                    if outcome != nil {
                        Button("完成") { dismiss() }
                    } else {
                        Button("开始导入") {
                            Task { await executeImportNow() }
                        }
                        .disabled(isRunning || selectedPlace == nil || plan == nil || plan?.rejectedReason != nil || (plan?.docsCount == 0 && plan?.attachmentsCount == 0))
                    }
                }
            }
            .onAppear {
                if selectedPlace == nil {
                    selectedPlace = model.room?.place ?? model.writable.first?.id
                }
            }
        }
        #if os(macOS)
        .frame(width: 560, height: 540)
        #endif
    }

    private func pickSource(folder: Bool) {
        #if os(macOS)
        let panel = NSOpenPanel()
        panel.canChooseFiles = !folder
        panel.canChooseDirectories = folder
        panel.allowsMultipleSelection = false
        guard panel.runModal() == .OK, let url = panel.url else { return }
        pickedURL = url
        Task { await refreshPreview() }
        #else
        isPickingFile = true
        #endif
    }

    private func refreshPreview() async {
        guard let url = pickedURL else { return }
        previewError = nil
        outcome = nil
        let folder = targetFolder.trimmingCharacters(in: CharacterSet(charactersIn: "/ "))
        let pass = enexPassphrase.isEmpty ? nil : enexPassphrase
        let withTrash = includeBearTrashed

        let accessed = url.startAccessingSecurityScopedResource()
        defer { if accessed { url.stopAccessingSecurityScopedResource() } }

        do {
            var isDir: ObjCBool = false
            FileManager.default.fileExists(atPath: url.path, isDirectory: &isDir)
            let input: NoteImporter.Input
            if isDir.boolValue {
                let entries = try collectDirectoryEntries(root: url)
                input = NoteImporter.Input(
                    kind: .auto,
                    targetFolder: folder,
                    fileName: url.lastPathComponent,
                    entries: entries,
                    enexPassphrase: pass,
                    includeBearTrashed: withTrash
                )
            } else {
                let raw = try Data(contentsOf: url)
                input = NoteImporter.Input(
                    kind: .auto,
                    targetFolder: folder,
                    fileName: url.lastPathComponent,
                    rawData: raw,
                    enexPassphrase: pass,
                    includeBearTrashed: withTrash
                )
            }
            plan = try NoteImporter.preview(input)
        } catch {
            plan = nil
            previewError = error.localizedDescription
        }
    }

    private func collectDirectoryEntries(root: URL) throws -> [ArchiveEntry] {
        var out: [ArchiveEntry] = []
        let fm = FileManager.default
        let base = root.standardizedFileURL.path
        guard let enumerator = fm.enumerator(at: root, includingPropertiesForKeys: [.isRegularFileKey, .isSymbolicLinkKey, .contentModificationDateKey]) else {
            return []
        }
        var totalBytes = 0
        for case let fileURL as URL in enumerator {
            let vals = try? fileURL.resourceValues(forKeys: [.isRegularFileKey, .isSymbolicLinkKey, .contentModificationDateKey])
            if vals?.isSymbolicLink == true { continue }
            guard vals?.isRegularFile == true else { continue }
            let full = fileURL.standardizedFileURL.path
            guard full.hasPrefix(base + "/") else { continue }
            let rel = String(full.dropFirst(base.count + 1))
            let data = try Data(contentsOf: fileURL)
            totalBytes += data.count
            if totalBytes > ArchiveLimits.maxTotalBytes {
                throw ImportTrouble.maliciousArchive("文件夹总大小超过 4 GB 上限")
            }
            out.append(ArchiveEntry(path: rel, data: data, modified: vals?.contentModificationDate))
        }
        return out
    }

    private func importOpmlToFeeds(_ opml: String) {
        if let subs = try? FeedEngine.parseOpml(opml), !subs.isEmpty {
            for s in subs { model.store.feedStore.addSubscription(s) }
            model.store.syncFeedState()
            Task { await model.store.refreshDueFeeds(force: true) }
            dismiss()
            if model.isDesk {
                model.side.showFeeds()
            } else {
                model.showsFeedsSheet = true
            }
        }
    }

    private func executeImportNow() async {
        guard let plan, let placeId = selectedPlace else { return }
        isRunning = true
        cancelFlag.reset()
        let ledgerURL = model.store.home.appending(path: "import-ledger.json")
        let ledger = ImportLedger(fileURL: ledgerURL)
        if let res = await model.attempt({
            try await model.library.executeImport(plan, in: placeId, ledger: ledger) { [cancelFlag] in
                cancelFlag.isCancelled
            }
        }) {
            outcome = res
            try? await model.refresh()
            if !res.batchCreatedPaths.isEmpty {
                let summary = res.wasCancelled ? "已导入 \(res.writtenCount) 篇（中途停下）" : "已导入 \(res.writtenCount) 篇"
                Motion.run(Motion.quick) {
                    model.lastImportUndo = ImportUndoTicket(
                        place: placeId,
                        createdPaths: res.batchCreatedPaths,
                        summary: summary,
                        reportPath: res.reportPath
                    )
                }
            }
        }
        isRunning = false
    }
}

struct ImportUndoBanner: View {
    let ticket: ImportUndoTicket
    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin

    var body: some View {
        HStack(spacing: 12) {
            Text(ticket.summary).themed(.ui, 13.5, weight: 500, .ink)
            if let report = ticket.reportPath {
                Button("导入记录") {
                    Task { await model.open(Where(place: ticket.place, path: report)) }
                }
                .buttonStyle(.plain)
                .foregroundStyle(skin.color(.accent))
            }
            Button("撤销") {
                let current = ticket
                Motion.run(Motion.quick) { model.lastImportUndo = nil }
                Task {
                    await model.attempt {
                        try await model.library.undoImportBatch(current.createdPaths, in: current.place)
                        try await model.refresh()
                    }
                }
            }
            .buttonStyle(.plain)
            .font(.subheadline.weight(.semibold))
            .foregroundStyle(skin.color(.accent))

            Button {
                Motion.run(Motion.quick) { model.lastImportUndo = nil }
            } label: {
                Image(systemName: "xmark").font(.system(size: 11, weight: .semibold)).foregroundStyle(skin.color(.ink3))
            }
            .buttonStyle(.plain)
            .accessibilityLabel("关闭")
        }
        .padding(.horizontal, 16)
        .padding(.vertical, 10)
        .background(skin.color(.raised), in: Capsule())
        .overlay { Capsule().strokeBorder(skin.color(.line), lineWidth: 1) }
        .padding(.bottom, 14)
    }
}

// MARK: - 2. 网页剪藏（网址抓取 + 系统网页控件“看见了再剪” + 重复网址询问 + 可选一句话摘要）

struct WebClipSheet: View {
    let initialUrl: String
    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin
    @Environment(\.dismiss) private var dismiss

    @State private var urlText = ""
    @State private var selectedPlace: Place.ID?
    @State private var targetFolder = "剪藏"
    @State private var withOneLineSummary = false
    @State private var isFetching = false
    @State private var showLiveWeb = false
    @State private var blockHint: String?
    @State private var extracted: ClipExtraction?
    @State private var duplicateDecision: DuplicateClipDecision = .none

    var body: some View {
        NavigationStack {
            VStack(spacing: 0) {
                Form {
                    Section("网页地址") {
                        TextField("https://...", text: $urlText)
                            .autocorrectionDisabled()
                            #if os(iOS)
                            .textInputAutocapitalization(.never)
                            .keyboardType(.URL)
                            #endif
                            .onSubmit { Task { await fetchAndExtract() } }
                        Picker("放到来源", selection: $selectedPlace) {
                            ForEach(model.writable) { p in Text(p.name).tag(Place.ID?.some(p.id)) }
                        }
                        LabeledContent("文件夹") {
                            TextField("剪藏", text: $targetFolder).multilineTextAlignment(.trailing)
                        }
                        if model.store.mind.isReady {
                            Toggle("配一句话摘要", isOn: $withOneLineSummary)
                        }
                        HStack(spacing: 10) {
                            StrongButton("抓取正文", symbol: "arrow.down.doc", scale: .compact) { Task { await fetchAndExtract() } }
                                .disabled(isFetching || trimmedUrl.isEmpty)
                            Spacer()
                            ChipButton("打开网页，看见了再剪", symbol: "safari") { showLiveWeb = true }
                                .disabled(trimmedUrl.isEmpty)
                        }
                    }
                    .listRowBackground(skin.color(.page))

                    if let blockHint {
                        Section {
                            Text(blockHint).themed(.ui, 13.5, .ink)
                            Button("在应用里打开网页，看见了再剪") { showLiveWeb = true }
                                .foregroundStyle(skin.color(.accent))
                        }
                        .listRowBackground(skin.color(.page))
                    }

                    if let clip = extracted, !clip.isBlocked {
                        Section("预览") {
                            LabeledContent("题目") { Text(clip.title.isEmpty ? "网页剪藏" : clip.title) }
                            if !clip.site.isEmpty { LabeledContent("网站") { Text(clip.site) } }
                            if !clip.author.isEmpty { LabeledContent("作者") { Text(clip.author) } }
                            LabeledContent("图片") { Text("\(clip.imageUrls.count) 张").monospacedDigit() }
                            Text(String(clip.markdownBody.prefix(360)))
                                .themed(.text, 13, .ink2)
                                .lineLimit(8)
                        }
                        .listRowBackground(skin.color(.page))

                        switch duplicateDecision {
                        case .none:
                            EmptyView()
                        case let .canReplace(existingPath):
                            Section("已经剪过同一网址（\(existingPath)）") {
                                HStack(spacing: 10) {
                                    StrongButton("另存一篇", symbol: "doc.on.doc", scale: .lead) {
                                        Task { await commitClip(clip, replaceExistingPath: nil) }
                                    }
                                    SecondaryButton("换掉原来那篇的正文") {
                                        Task { await commitClip(clip, replaceExistingPath: existingPath) }
                                    }
                                }
                            }
                            .listRowBackground(skin.color(.page))
                        case let .editedLocallyMustSaveBeside(existingPath):
                            Section("原来那篇（\(existingPath)）已经改过，不覆盖") {
                                Button("另存一篇") {
                                    Task { await commitClip(clip, replaceExistingPath: nil) }
                                }
                            }
                            .listRowBackground(skin.color(.page))
                        }
                    }
                }
                .formStyle(.grouped)
                .listPaper(skin)
            }
            .navigationTitle("剪藏网页")
            #if os(iOS)
            .navigationBarTitleDisplayMode(.inline)
            #endif
            .toolbar {
                ToolbarItem(placement: .cancellationAction) { Button("取消") { dismiss() } }
                ToolbarItem(placement: .confirmationAction) {
                    if let clip = extracted, !clip.isBlocked, duplicateDecision == .none {
                        Button("收进资料库") {
                            Task { await commitClip(clip, replaceExistingPath: nil) }
                        }
                        .disabled(isFetching || selectedPlace == nil)
                    }
                }
            }
            .sheet(isPresented: $showLiveWeb) {
                if let u = URL(string: trimmedUrl) {
                    LiveWebViewClipperSheet(initialURL: u) { renderedUrl, renderedTitle, renderedHtml in
                        showLiveWeb = false
                        Task {
                            await applyExtracted(WebClipper.extract(
                                url: renderedUrl,
                                html: renderedHtml,
                                baseUrl: renderedUrl
                            ), fallbackTitle: renderedTitle)
                        }
                    }
                }
            }
            .onAppear {
                if urlText.isEmpty { urlText = initialUrl }
                if selectedPlace == nil { selectedPlace = model.room?.place ?? model.writable.first?.id }
            }
        }
        #if os(macOS)
        .frame(width: 560, height: 520)
        #endif
    }

    private var trimmedUrl: String {
        let s = urlText.trimmingCharacters(in: .whitespacesAndNewlines)
        if s.isEmpty { return "" }
        if s.lowercased().hasPrefix("http://") || s.lowercased().hasPrefix("https://") { return s }
        return "https://" + s
    }

    private func fetchAndExtract() async {
        guard let url = URL(string: trimmedUrl) else { return }
        isFetching = true
        blockHint = nil
        extracted = nil
        defer { isFetching = false }
        guard let reply = await model.attempt({ try await model.library.fetchPublicWebData(url: url) }) else { return }
        let clip = WebClipper.extract(
            url: url.absoluteString,
            status: reply.status,
            rawBytes: reply.body,
            contentType: reply.headers["content-type"],
            baseUrl: url.absoluteString
        )
        await applyExtracted(clip, fallbackTitle: nil)
    }

    private func applyExtracted(_ rawClip: ClipExtraction, fallbackTitle: String?) async {
        var clip = rawClip
        if clip.title.isEmpty, let ft = fallbackTitle, !ft.isEmpty { clip.title = ft }
        if clip.isBlocked {
            blockHint = clip.blockMessage ?? WebClipper.browserOpenMessage
            extracted = clip
            return
        }
        blockHint = nil
        extracted = clip
        if let pid = selectedPlace {
            duplicateDecision = await model.store.checkDuplicateClip(normalizedUrl: clip.normalizedUrl, in: pid)
        }
    }

    private func commitClip(_ clip: ClipExtraction, replaceExistingPath: String?) async {
        guard let pid = selectedPlace else { return }
        isFetching = true
        defer { isFetching = false }
        var summaryLine: String?
        if withOneLineSummary, model.store.mind.isReady {
            summaryLine = await model.store.generateOneSentenceClipSummary(markdown: clip.markdownBody)
        }
        if let docId = await model.store.saveExtractedClip(
            clip,
            in: pid,
            folder: targetFolder.trimmingCharacters(in: CharacterSet(charactersIn: "/ ")),
            summaryLine: summaryLine,
            replaceExistingPath: replaceExistingPath
        ) {
            try? await model.refresh()
            model.show(docId)
            dismiss()
        }
    }
}

private struct LiveWebViewClipperSheet: View {
    let initialURL: URL
    let onCapture: (String, String, String) -> Void
    @Environment(\.dismiss) private var dismiss
    @State private var bridge = LiveWebBridge()

    var body: some View {
        NavigationStack {
            LiveWebRepresentable(initialURL: initialURL, bridge: bridge)
                .navigationTitle("看见了再剪")
                #if os(iOS)
                .navigationBarTitleDisplayMode(.inline)
                #endif
                .toolbar {
                    ToolbarItem(placement: .cancellationAction) { Button("取消") { dismiss() } }
                    ToolbarItem(placement: .confirmationAction) {
                        Button("剪下眼前这一页") {
                            Task {
                                if let snap = await bridge.captureOuterHTML() {
                                    onCapture(snap.url, snap.title, snap.html)
                                }
                            }
                        }
                    }
                }
        }
        #if os(macOS)
        .frame(width: 820, height: 640)
        #endif
    }
}

@MainActor
private final class LiveWebBridge {
    weak var webView: WKWebView?

    func captureOuterHTML() async -> (url: String, title: String, html: String)? {
        guard let webView else { return nil }
        let currentUrl = webView.url?.absoluteString ?? ""
        let currentTitle = webView.title ?? ""
        let html = (try? await webView.evaluateJavaScript("document.documentElement ? document.documentElement.outerHTML : ''") as? String) ?? ""
        guard !html.isEmpty else { return nil }
        return (currentUrl, currentTitle, html)
    }
}

#if os(macOS)
private struct LiveWebRepresentable: NSViewRepresentable {
    let initialURL: URL
    let bridge: LiveWebBridge

    func makeNSView(context: Context) -> WKWebView {
        let cfg = WKWebViewConfiguration()
        cfg.websiteDataStore = .nonPersistent()
        let web = WKWebView(frame: .zero, configuration: cfg)
        bridge.webView = web
        web.load(URLRequest(url: initialURL))
        return web
    }

    func updateNSView(_ nsView: WKWebView, context: Context) {}
}
#else
private struct LiveWebRepresentable: UIViewRepresentable {
    let initialURL: URL
    let bridge: LiveWebBridge

    func makeUIView(context: Context) -> WKWebView {
        let cfg = WKWebViewConfiguration()
        cfg.websiteDataStore = .nonPersistent()
        let web = WKWebView(frame: .zero, configuration: cfg)
        bridge.webView = web
        web.load(URLRequest(url: initialURL))
        return web
    }

    func updateUIView(_ uiView: WKWebView, context: Context) {}
}
#endif

// MARK: - 3. 订阅（侧栏按需显隐、OPML 进出、自动发现、点“留下”才存成笔记）

struct FeedsPane: View {
    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin
    @State private var selectedFeedUrl: String?
    @State private var selectedItem: FeedItem?
    @State private var showAddSheet = false
    @State private var isImportingOpml = false

    var body: some View {
        let _ = model.store.feedTurn
        let subs = model.store.feedStore.allSubscriptions
        let items = model.store.feedStore.items(forFeed: selectedFeedUrl)

        VStack(spacing: 0) {
            HStack(spacing: 6) {
                Menu {
                    Button("全部订阅") { selectedFeedUrl = nil }
                    Divider()
                    ForEach(subs) { sub in
                        Button(sub.isGone ? "\(sub.title)（已停更）" : sub.title) { selectedFeedUrl = sub.feedUrl }
                    }
                    if let current = selectedFeedUrl {
                        Divider()
                        Button("退订当前源", role: .destructive) {
                            model.store.feedStore.removeSubscription(feedUrl: current)
                            selectedFeedUrl = nil
                            model.store.syncFeedState()
                        }
                    }
                } label: {
                    HStack(spacing: 4) {
                        Text(subs.first { $0.feedUrl == selectedFeedUrl }?.title ?? "全部订阅")
                            .themed(.ui, 13, weight: 600, .sideInk)
                            .lineLimit(1)
                        Image(systemName: "chevron.down").font(.system(size: 10)).foregroundStyle(skin.color(.sideInk2))
                    }
                }
                .buttonStyle(.plain)

                Spacer()
                Button { Task { await model.store.refreshDueFeeds(force: true) } } label: {
                    Image(systemName: "arrow.clockwise").font(.system(size: 12.5)).foregroundStyle(skin.color(.sideInk2))
                }
                .buttonStyle(.plain)
                .help("刷新订阅")

                Menu {
                    Button("添加订阅…", systemImage: "plus") { showAddSheet = true }
                    Button("导入 OPML…", systemImage: "tray.and.arrow.down") { pickOpmlToImport() }
                    if !subs.isEmpty {
                        Button("导出 OPML…", systemImage: "square.and.arrow.up") { exportOpml(subs) }
                    }
                } label: {
                    Image(systemName: "plus.circle").font(.system(size: 13.5)).foregroundStyle(skin.color(.sideInk2))
                }
                .buttonStyle(.plain)
            }
            .padding(.horizontal, 12)
            .padding(.vertical, 6)

            if items.isEmpty {
                ContentUnavailableView("还没有条目", systemImage: "dot.radiowaves.up.forward")
            } else {
                ScrollView {
                    LazyVStack(alignment: .leading, spacing: 2) {
                        ForEach(items) { item in
                            Button {
                                model.store.feedStore.markRead(feedUrl: item.feedUrl, itemId: item.id)
                                model.store.syncFeedState()
                                selectedItem = item
                            } label: {
                                VStack(alignment: .leading, spacing: 3) {
                                    HStack(spacing: 6) {
                                        if !item.isRead {
                                            Circle().fill(skin.color(.accent)).frame(width: 6, height: 6)
                                        }
                                        Text(item.title)
                                            .themed(.ui, 13.5, weight: item.isRead ? 400 : 600, .sideInk)
                                            .lineLimit(2)
                                    }
                                    Text(item.publishedAt.formatted(date: .abbreviated, time: .omitted))
                                        .font(skin.digits(11))
                                        .foregroundStyle(skin.color(.sideInk2))
                                }
                                .frame(maxWidth: .infinity, alignment: .leading)
                                .padding(.horizontal, 10)
                                .padding(.vertical, 6)
                                .pointerHover(cornerRadius: 7, wash: skin.color(.sideWash).opacity(0.45))
                                .contentShape(.rect)
                            }
                            .buttonStyle(.plain)
                        }
                    }
                    .padding(.horizontal, 6)
                }
            }
        }
        .sheet(isPresented: $showAddSheet) { AddFeedSheet().environment(model) }
        .sheet(item: $selectedItem) { item in FeedReaderSheet(item: item).environment(model) }
        #if os(iOS)
        .fileImporter(isPresented: $isImportingOpml, allowedContentTypes: [.xml, .data]) { res in
            if let url = try? res.get() { importOpmlFile(url) }
        }
        #endif
    }

    private func pickOpmlToImport() {
        #if os(macOS)
        let panel = NSOpenPanel()
        panel.canChooseFiles = true
        panel.canChooseDirectories = false
        guard panel.runModal() == .OK, let url = panel.url else { return }
        importOpmlFile(url)
        #else
        isImportingOpml = true
        #endif
    }

    private func importOpmlFile(_ url: URL) {
        let accessed = url.startAccessingSecurityScopedResource()
        defer { if accessed { url.stopAccessingSecurityScopedResource() } }
        guard let raw = try? Data(contentsOf: url) else { return }
        let text = WebCharset.decode(raw).text
        if let subs = try? FeedEngine.parseOpml(text) {
            for s in subs { model.store.feedStore.addSubscription(s) }
            model.store.syncFeedState()
            Task { await model.store.refreshDueFeeds(force: true) }
        }
    }

    private func exportOpml(_ subs: [FeedSubscription]) {
        let xml = FeedEngine.exportOpml(subscriptions: subs)
        #if os(macOS)
        let panel = NSSavePanel()
        panel.nameFieldStringValue = "Markio-订阅.opml"
        if panel.runModal() == .OK, let url = panel.url {
            try? Data(xml.utf8).write(to: url, options: .atomic)
        }
        #else
        let tmp = URL.temporaryDirectory.appending(path: "Markio-订阅.opml")
        try? Data(xml.utf8).write(to: tmp, options: .atomic)
        model.previewing = tmp
        #endif
    }
}

struct FeedsSheet: View {
    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin
    @Environment(\.dismiss) private var dismiss

    var body: some View {
        NavigationStack {
            FeedsPane()
                .background(skin.color(.page))
                .navigationTitle("订阅")
                #if os(iOS)
                .navigationBarTitleDisplayMode(.inline)
                #endif
                .toolbar {
                    ToolbarItem(placement: .confirmationAction) { Button("完成") { dismiss() } }
                }
        }
        #if os(macOS)
        .frame(width: 480, height: 540)
        #endif
    }
}

private struct AddFeedSheet: View {
    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin
    @Environment(\.dismiss) private var dismiss
    @State private var urlInput = ""
    @State private var groupInput = ""
    @State private var isAdding = false

    var body: some View {
        NavigationStack {
            Form {
                Section("订阅地址或网站首页") {
                    TextField("https://example.com/feed.xml", text: $urlInput)
                        .autocorrectionDisabled()
                        #if os(iOS)
                        .textInputAutocapitalization(.never)
                        #endif
                    TextField("分组（选填）", text: $groupInput)
                }
                .listRowBackground(skin.color(.page))
            }
            .formStyle(.grouped)
            .listPaper(skin)
            .navigationTitle("添加订阅")
            #if os(iOS)
            .navigationBarTitleDisplayMode(.inline)
            #endif
            .toolbar {
                ToolbarItem(placement: .cancellationAction) { Button("取消") { dismiss() } }
                ToolbarItem(placement: .confirmationAction) {
                    Button("订阅") { Task { await subscribe() } }
                        .disabled(isAdding || urlInput.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty)
                }
            }
        }
        #if os(macOS)
        .frame(width: 420, height: 240)
        #endif
    }

    private func subscribe() async {
        var raw = urlInput.trimmingCharacters(in: .whitespacesAndNewlines)
        if !raw.lowercased().hasPrefix("http://") && !raw.lowercased().hasPrefix("https://") {
            raw = "https://" + raw
        }
        guard let url = URL(string: raw) else { return }
        isAdding = true
        defer { isAdding = false }

        if let reply = await model.attempt({ try await model.library.fetchPublicWebData(url: url) }) {
            let ct = reply.headers["content-type"]
            if let parsed = try? FeedEngine.parseFeed(data: reply.body, baseUrl: url.absoluteString, httpContentType: ct) {
                let sub = FeedSubscription(
                    title: parsed.title.isEmpty ? (url.host ?? raw) : parsed.title,
                    feedUrl: url.absoluteString,
                    siteUrl: parsed.siteUrl,
                    group: groupInput.trimmingCharacters(in: .whitespacesAndNewlines)
                )
                model.store.feedStore.addSubscription(sub)
                _ = model.store.feedStore.applyFetchResponse(feedUrl: url.absoluteString, status: reply.status, headers: reply.headers, body: reply.body)
                model.store.syncFeedState()
                dismiss()
                return
            }
            // HTML 首页：自动发现 <link rel="alternate"> 或常见订阅路径
            let html = WebCharset.decode(reply.body, httpContentType: ct).text
            let discovered = FeedEngine.discoverFeedUrls(inHtml: html, pageUrl: url.absoluteString)
            let candidates = discovered.map(\.url) + FeedEngine.commonFeedPaths.compactMap { URL(string: $0, relativeTo: url)?.absoluteURL.absoluteString }
            for cand in candidates {
                guard let cUrl = URL(string: cand),
                      let cReply = try? await model.library.fetchPublicWebData(url: cUrl),
                      cReply.status == 200,
                      let parsed = try? FeedEngine.parseFeed(data: cReply.body, baseUrl: cand, httpContentType: cReply.headers["content-type"])
                else { continue }
                let sub = FeedSubscription(
                    title: parsed.title.isEmpty ? (cUrl.host ?? cand) : parsed.title,
                    feedUrl: cand,
                    siteUrl: parsed.siteUrl,
                    group: groupInput.trimmingCharacters(in: .whitespacesAndNewlines)
                )
                model.store.feedStore.addSubscription(sub)
                _ = model.store.feedStore.applyFetchResponse(feedUrl: cand, status: cReply.status, headers: cReply.headers, body: cReply.body)
                model.store.syncFeedState()
                dismiss()
                return
            }
            model.trouble = "没有在这一页找到 RSS / Atom / JSON Feed 订阅源"
        }
    }
}

private struct FeedReaderSheet: View {
    let item: FeedItem
    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin
    @Environment(\.dismiss) private var dismiss
    @Environment(\.openURL) private var openURL

    var body: some View {
        NavigationStack {
            ScrollView {
                VStack(alignment: .leading, spacing: 14) {
                    Text(item.title).font(skin.font(.heading, 22, weight: skin.type.headingWeight)).foregroundStyle(skin.color(.heading))
                    HStack(spacing: 10) {
                        if !item.author.isEmpty { Text(item.author).themed(.ui, 12.5, .ink2) }
                        Text(item.publishedAt.formatted(date: .abbreviated, time: .shortened)).font(skin.digits(12.5)).foregroundStyle(skin.color(.ink3))
                        if let u = URL(string: item.url), !item.url.isEmpty {
                            Button("原网页") { openURL(u) }.font(.caption).foregroundStyle(skin.color(.accent))
                        }
                    }
                    Divider()
                    Text(item.markdown).font(skin.font(.text, 15.5)).foregroundStyle(skin.color(.ink)).textSelection(.enabled)
                }
                .padding(22)
            }
            .background(skin.color(.page))
            .navigationTitle("阅读")
            #if os(iOS)
            .navigationBarTitleDisplayMode(.inline)
            #endif
            .toolbar {
                ToolbarItem(placement: .cancellationAction) { Button("关闭") { dismiss() } }
                ToolbarItem(placement: .confirmationAction) {
                    Button("留下") {
                        Task { await keepAsNote() }
                    }
                    .disabled(model.writable.isEmpty)
                }
            }
        }
        #if os(macOS)
        .frame(width: 640, height: 560)
        #endif
    }

    private func keepAsNote() async {
        guard let place = model.room?.place ?? model.writable.first?.id else { return }
        let iso = ISO8601DateFormatter().string(from: .now)
        let kept = model.store.feedStore.renderNoteMarkdownForKeeping(item: item, clippedIso: iso)
        let stem = (kept.suggestedFileName as NSString).deletingPathExtension
        if let card = await model.add(in: place, folder: "剪藏", name: stem, text: kept.markdown) {
            dismiss()
            model.show(card.id)
        }
    }
}

#if os(macOS)
struct ClipLoopbackSettingsSection: View {
    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin

    var body: some View {
        let store = model.store
        Section("浏览器剪藏扩展") {
            Toggle("开启本机接收端口（仅 127.0.0.1）", isOn: .init(
                get: { store.isClipServerRunning },
                set: { on in store.setClipServerEnabled(on) }
            ))
            if store.isClipServerRunning {
                LabeledContent("当前端口") {
                    Text("127.0.0.1:\(store.clipServerPort)").font(skin.digits(13))
                }
            }
            if let pending = store.pendingClipPair {
                VStack(alignment: .leading, spacing: 8) {
                    Text("“\(pending.extensionName)”请求配对，核对六位码：\(pending.code)")
                        .themed(.ui, 13.5, weight: 600, .ink)
                    HStack(spacing: 10) {
                        StrongButton("允许", scale: .compact) { store.approvePendingClipPair(pairId: pending.pairId) }
                        QuietButton("忽略") { store.dismissPendingClipPair() }
                    }
                }
                .padding(.vertical, 4)
            }
            let paired = store.pairedClipExtensions
            if !paired.isEmpty {
                ForEach(paired) { ext in
                    HStack {
                        Text(ext.extensionName).themed(.ui, 13.5, .ink)
                        Spacer()
                        QuietButton("撤回", isRisk: true) {
                            store.revokeClipExtension(id: ext.id)
                        }
                    }
                }
            }
        }
        .listRowBackground(skin.color(.page))
    }
}
#endif

// MARK: - 4. 发布（公众号四套样式真预览与粘贴 / 服务端草稿箱 / 知乎 / 掘金 CSDN / 小红书 / 图床）

enum PublishChannel: String, CaseIterable, Identifiable {
    case wechat = "公众号"
    case zhihu = "知乎"
    case juejin = "掘金 / CSDN"
    case xiaohongshu = "小红书"
    var id: Self { self }
}

struct PublishSheet: View {
    let docId: DocID
    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin
    @Environment(\.dismiss) private var dismiss
    @Environment(\.openURL) private var openURL

    @State private var channel = PublishChannel.wechat
    @State private var wechatTheme = WeChatTheme.warmMagazine
    @State private var markdown = ""
    @State private var title = ""
    @State private var localImages: [String: Data] = [:]
    @State private var uploadedUrls: [String: String] = [:]
    @State private var wechatServerPlaces: [Place] = []
    @State private var selectedServerPlace: Place.ID?
    @State private var savedDraftMediaId: String?
    @State private var isUploadingImages = false
    @State private var isSavingDraft = false
    @State private var feedbackMessage: String?
    @State private var showsImageBedConfig = false

    @AppStorage("imageBedKind") private var imageBedKind = "none" // none, picgo, s3
    @AppStorage("picgoHost") private var picgoHost = "127.0.0.1"
    @AppStorage("picgoPort") private var picgoPort = 36677
    @AppStorage("picgoKey") private var picgoKey = ""
    @AppStorage("bedS3Endpoint") private var s3Endpoint = ""
    @AppStorage("bedS3Region") private var s3Region = "auto"
    @AppStorage("bedS3Bucket") private var s3Bucket = ""
    @AppStorage("bedS3Prefix") private var s3Prefix = "markio"
    @AppStorage("bedS3KeyId") private var s3KeyId = ""
    @AppStorage("bedS3PublicUrl") private var s3PublicUrl = ""
    @State private var s3Secret = ""

    var body: some View {
        let notice = NotePublisher.precheckPublicNotice(markdown: markdown)
        let wechatArticle = NotePublisher.prepareWeChat(
            markdown: markdownWithUploadedImages,
            fallbackTitle: title,
            theme: wechatTheme,
            loadImageData: { localImages[$0] }
        )
        let xhsPost = PublishTreeWriter.renderXiaohongshu(markdown: markdown, fallbackTitle: title)

        NavigationStack {
            VStack(spacing: 0) {
                if let reminder = notice.copyrightReminder {
                    HStack(spacing: 8) {
                        Image(systemName: "info.circle").foregroundStyle(skin.color(.need))
                        Text(reminder).themed(.ui, 13, .ink)
                        Spacer()
                    }
                    .padding(.horizontal, 16)
                    .padding(.vertical, 8)
                    .background(skin.color(.sunk))
                }

                VStack(spacing: 10) {
                    Picker("平台", selection: $channel) {
                        ForEach(PublishChannel.allCases) { Text($0.rawValue).tag($0) }
                    }
                    .pickerStyle(.segmented)

                    if channel == .wechat {
                        Picker("样式", selection: $wechatTheme) {
                            ForEach(WeChatTheme.allCases, id: \.self) { Text($0.displayName).tag($0) }
                        }
                        .pickerStyle(.segmented)
                    }
                }
                .padding(.horizontal, 16)
                .padding(.vertical, 10)

                Divider()

                // 预览主体
                Group {
                    switch channel {
                    case .wechat:
                        WeChatPreviewWebView(html: wechatArticle.html)
                    case .zhihu:
                        let html = PublishTreeWriter.renderZhihuHtml(markdown: markdownWithUploadedImages)
                        ScrollView {
                            Text(html).font(.system(size: 12.5, design: .monospaced)).foregroundStyle(skin.color(.ink)).padding(16).frame(maxWidth: .infinity, alignment: .leading)
                        }
                    case .juejin:
                        let md = PublishTreeWriter.renderStandardMarkdown(markdown: markdownWithUploadedImages)
                        ScrollView {
                            Text(md).font(.system(size: 13, design: .monospaced)).foregroundStyle(skin.color(.ink)).padding(16).frame(maxWidth: .infinity, alignment: .leading)
                        }
                    case .xiaohongshu:
                        ScrollView {
                            VStack(alignment: .leading, spacing: 10) {
                                Text(xhsPost.title).font(skin.font(.heading, 18, weight: 600)).foregroundStyle(skin.color(.heading))
                                Text(xhsPost.text).font(skin.font(.text, 14.5)).foregroundStyle(skin.color(.ink))
                                Text("共 \(xhsPost.wordCount) 字").font(skin.digits(12)).foregroundStyle(skin.color(.ink3))
                            }
                            .padding(16)
                            .frame(maxWidth: .infinity, alignment: .leading)
                        }
                    }
                }
                .frame(maxWidth: .infinity, maxHeight: .infinity)
                .background(skin.color(.page))

                Divider()

                // 底栏操作与图床/公众号草稿箱
                VStack(spacing: 8) {
                    if let feedbackMessage {
                        HStack {
                            Text(feedbackMessage).themed(.ui, 12.5, .ink2)
                            Spacer()
                            if savedDraftMediaId != nil, let mpUrl = URL(string: "https://mp.weixin.qq.com") {
                                Button("打开公众号后台") { openURL(mpUrl) }
                                    .font(.caption.weight(.semibold))
                                    .foregroundStyle(skin.color(.accent))
                            }
                        }
                    }

                    HStack(spacing: 10) {
                        ChipButton("图床…", symbol: "photo.on.rectangle") { showsImageBedConfig = true }
                        if imageBedKind != "none" && !localImages.isEmpty {
                            ChipButton(isUploadingImages ? "上传中…" : "上传本地图到图床（\(localImages.count)）", symbol: "icloud.and.arrow.up") {
                                Task { await uploadImagesToBed() }
                            }
                            .disabled(isUploadingImages)
                        }
                        Spacer()
                        if channel == .wechat, !wechatServerPlaces.isEmpty {
                            SecondaryButton(isSavingDraft ? "保存中…" : "存到公众号草稿箱", symbol: "tray.and.arrow.down") {
                                Task { await saveWeChatDraft(wechatArticle) }
                            }
                            .disabled(isSavingDraft)
                        }
                        StrongButton(primaryCopyButtonTitle, symbol: "doc.on.doc", scale: .lead) {
                            copyCurrentChannel(wechatArticle: wechatArticle, xhsPost: xhsPost)
                        }
                    }
                }
                .padding(.horizontal, 16)
                .padding(.vertical, 10)
                .background(skin.color(.bar))
            }
            .navigationTitle("发布预览")
            #if os(iOS)
            .navigationBarTitleDisplayMode(.inline)
            #endif
            .toolbar {
                ToolbarItem(placement: .cancellationAction) { Button("关闭") { dismiss() } }
            }
            .sheet(isPresented: $showsImageBedConfig) {
                ImageBedSettingsSheet(
                    kind: $imageBedKind,
                    picgoHost: $picgoHost,
                    picgoPort: $picgoPort,
                    picgoKey: $picgoKey,
                    s3Endpoint: $s3Endpoint,
                    s3Region: $s3Region,
                    s3Bucket: $s3Bucket,
                    s3Prefix: $s3Prefix,
                    s3KeyId: $s3KeyId,
                    s3PublicUrl: $s3PublicUrl,
                    s3Secret: $s3Secret
                )
                .environment(model)
            }
            .task { await loadNoteAndServers() }
        }
        #if os(macOS)
        .frame(width: 720, height: 640)
        #endif
    }

    private var primaryCopyButtonTitle: String {
        switch channel {
        case .wechat: "拷到公众号"
        case .zhihu: "拷到知乎"
        case .juejin: "拷贝 Markdown"
        case .xiaohongshu: "拷贝标题和正文"
        }
    }

    private var markdownWithUploadedImages: String {
        guard !uploadedUrls.isEmpty else { return markdown }
        var out = markdown
        for (localTarget, publicUrl) in uploadedUrls {
            out = out.replacingOccurrences(of: "](\(localTarget))", with: "](\(publicUrl))")
        }
        return out
    }

    private func loadNoteAndServers() async {
        s3Secret = (try? Keychain().secret(for: "markio.imagebed.s3.secret")) ?? ""
        if let opened = await model.attempt({ try await model.library.open(docId, quietly: true) }) {
            title = opened.card.name
            let clean = Secrets.strip(opened.text).text
            markdown = clean
            var imgs: [String: Data] = [:]
            for link in analyze(clean).links where link.kind == .image && !link.isExternal {
                if imgs[link.target] != nil { continue }
                if let path = try? await model.library.locate(link.target, from: docId),
                   let data = try? await model.library.read(path, in: opened.card.place) {
                    imgs[link.target] = data
                }
            }
            localImages = imgs
        }

        var enabledPlaces: [Place] = []
        for p in model.places {
            if await model.library.checkServerWeChatEnabled(in: p.id) {
                enabledPlaces.append(p)
            }
        }
        wechatServerPlaces = enabledPlaces
        selectedServerPlace = enabledPlaces.first?.id
    }

    private func uploadImagesToBed() async {
        isUploadingImages = true
        feedbackMessage = nil
        defer { isUploadingImages = false }

        var mapping = uploadedUrls
        for (target, raw) in localImages where mapping[target] == nil {
            if imageBedKind == "picgo" {
                let cfg = ImageBedPicGoConfig(host: picgoHost, port: picgoPort, key: picgoKey)
                guard let url = await model.attempt({ try await model.library.uploadToPicGo(imageData: raw, config: cfg) }) else { return }
                mapping[target] = url
            } else if imageBedKind == "s3" {
                let cfg = ImageBedS3Config(
                    endpoint: s3Endpoint,
                    region: s3Region,
                    bucket: s3Bucket,
                    prefix: s3Prefix,
                    accessKeyId: s3KeyId,
                    secretAccessKey: s3Secret,
                    publicBaseUrl: s3PublicUrl
                )
                guard let (url, diag) = await model.attempt({ try await model.library.uploadToS3ImageBed(imageData: raw, config: cfg) }) else { return }
                switch diag {
                case .ok:
                    mapping[target] = url
                case .forbiddenNotPublic:
                    feedbackMessage = "已上传，但公开地址返回 403（存储桶未设公开读）"
                    return
                case .forcesAttachmentDownload:
                    feedbackMessage = "已上传，但存储桶强制下载附件，外部网页无法直接显示"
                    return
                case let .wrongContentType(ct):
                    feedbackMessage = "已上传，但返回类型 \(ct) 不是图片"
                    return
                case let .notFoundOrUnreachable(code):
                    feedbackMessage = "公开地址核验失败（HTTP \(code)），请核对公开域名"
                    return
                }
            }
        }
        uploadedUrls = mapping
        feedbackMessage = "已替换 \(mapping.count) 张图片为公开图床链接（原笔记未改动）"
    }

    private func saveWeChatDraft(_ article: WeChatRenderedArticle) async {
        guard let placeId = selectedServerPlace else { return }
        isSavingDraft = true
        defer { isSavingDraft = false }
        if let mediaId = await model.attempt({
            try await model.library.saveToServerWeChatDraft(
                in: placeId,
                article: article,
                existingMediaId: savedDraftMediaId
            )
        }) {
            savedDraftMediaId = mediaId
            feedbackMessage = "已存进公众号草稿箱，请到公众号后台核对发表"
        }
    }

    private func copyCurrentChannel(wechatArticle: WeChatRenderedArticle, xhsPost: XiaohongshuRenderedPost) {
        switch channel {
        case .wechat:
            let wrapped = "<meta charset=\"utf-8\">" + wechatArticle.html
            #if os(macOS)
            let board = Clip.board
            board.clearContents()
            // 严格不放 RTF，避免微信编辑器优先取走 RTF 而丢失 section 内联样式
            board.setString(wrapped, forType: .html)
            board.setString(wechatArticle.plainText, forType: .string)
            #else
            UIPasteboard.general.setItems([[
                UTType.html.identifier: Data(wrapped.utf8),
                UTType.utf8PlainText.identifier: wechatArticle.plainText,
            ]])
            #endif
            feedbackMessage = wechatArticle.missingImages.isEmpty
                ? "已拷贝公众号带样式内容，可直接粘贴到公众号后台"
                : "已拷贝（有 \(wechatArticle.missingImages.count) 张超过 1 MB 或未找到的图需手动补传）"
        case .zhihu:
            let html = PublishTreeWriter.renderZhihuHtml(markdown: markdownWithUploadedImages)
            let wrapped = "<meta charset=\"utf-8\">" + html
            let plain = CopyFormat.render(.plainText, markdown: markdownWithUploadedImages)
            #if os(macOS)
            let board = Clip.board
            board.clearContents()
            board.setString(wrapped, forType: .html)
            board.setString(plain, forType: .string)
            #else
            UIPasteboard.general.setItems([[
                UTType.html.identifier: Data(wrapped.utf8),
                UTType.utf8PlainText.identifier: plain,
            ]])
            #endif
            feedbackMessage = "已拷贝知乎纯净 HTML"
        case .juejin:
            let cleanMd = PublishTreeWriter.renderStandardMarkdown(markdown: markdownWithUploadedImages)
            Clipboard.put(cleanMd)
            feedbackMessage = "已拷贝掘金 / CSDN Markdown"
        case .xiaohongshu:
            let combined = xhsPost.title.isEmpty ? xhsPost.text : "\(xhsPost.title)\n\n\(xhsPost.text)"
            Clipboard.put(combined)
            feedbackMessage = "已拷贝小红书纯文字（\(xhsPost.wordCount) 字）"
        }
    }
}

private struct ImageBedSettingsSheet: View {
    @Binding var kind: String
    @Binding var picgoHost: String
    @Binding var picgoPort: Int
    @Binding var picgoKey: String
    @Binding var s3Endpoint: String
    @Binding var s3Region: String
    @Binding var s3Bucket: String
    @Binding var s3Prefix: String
    @Binding var s3KeyId: String
    @Binding var s3PublicUrl: String
    @Binding var s3Secret: String

    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin
    @Environment(\.dismiss) private var dismiss
    @State private var statusLine: String?

    var body: some View {
        NavigationStack {
            Form {
                Section("方式") {
                    Picker("图床", selection: $kind) {
                        Text("不用图床").tag("none")
                        Text("PicGo / PicList（本机）").tag("picgo")
                        Text("S3 兼容存储直传").tag("s3")
                    }
                    .pickerStyle(.segmented)
                }
                .listRowBackground(skin.color(.page))

                if kind == "picgo" {
                    Section("PicGo / PicList") {
                        LabeledContent("地址") { TextField("127.0.0.1", text: $picgoHost).multilineTextAlignment(.trailing) }
                        LabeledContent("端口") { TextField("36677", value: $picgoPort, format: .number).multilineTextAlignment(.trailing) }
                        LabeledContent("口令（选填）") { SecureField("", text: $picgoKey).multilineTextAlignment(.trailing) }
                        Button("检测连接") {
                            Task {
                                let cfg = ImageBedPicGoConfig(host: picgoHost, port: picgoPort, key: picgoKey)
                                if let ok = await model.attempt({ try await model.library.probePicGo(cfg) }) {
                                    statusLine = ok ? "PicGo / PicList 在线" : "未检测到 PicGo / PicList 响应"
                                }
                            }
                        }
                    }
                    .listRowBackground(skin.color(.page))
                } else if kind == "s3" {
                    Section("S3 直传（公开访问域名必填）") {
                        LabeledContent("上传端点") { TextField("https://s3.example.com", text: $s3Endpoint).multilineTextAlignment(.trailing) }
                        LabeledContent("区域") { TextField("auto", text: $s3Region).multilineTextAlignment(.trailing) }
                        LabeledContent("存储桶") { TextField("bucket", text: $s3Bucket).multilineTextAlignment(.trailing) }
                        LabeledContent("目录前缀") { TextField("markio", text: $s3Prefix).multilineTextAlignment(.trailing) }
                        LabeledContent("Access Key") { TextField("", text: $s3KeyId).multilineTextAlignment(.trailing) }
                        LabeledContent("Secret Key") {
                            SecureField("", text: $s3Secret)
                                .multilineTextAlignment(.trailing)
                                .onChange(of: s3Secret) { try? Keychain().set(s3Secret.isEmpty ? nil : s3Secret, for: "markio.imagebed.s3.secret") }
                        }
                        LabeledContent("公开域名") { TextField("https://img.example.com", text: $s3PublicUrl).multilineTextAlignment(.trailing) }
                    }
                    .listRowBackground(skin.color(.page))
                }

                if let statusLine {
                    Section { Text(statusLine).themed(.ui, 13, .ink2) }.listRowBackground(skin.color(.page))
                }
            }
            .formStyle(.grouped)
            .listPaper(skin)
            .navigationTitle("图床")
            #if os(iOS)
            .navigationBarTitleDisplayMode(.inline)
            #endif
            .toolbar {
                ToolbarItem(placement: .confirmationAction) { Button("完成") { dismiss() } }
            }
        }
        #if os(macOS)
        .frame(width: 480, height: 460)
        #endif
    }
}

#if os(macOS)
private struct WeChatPreviewWebView: NSViewRepresentable {
    let html: String

    func makeNSView(context: Context) -> WKWebView {
        let cfg = WKWebViewConfiguration()
        cfg.websiteDataStore = .nonPersistent()
        return WKWebView(frame: .zero, configuration: cfg)
    }

    func updateNSView(_ web: WKWebView, context: Context) {
        let page = """
        <!doctype html><html><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
        <style>:root{--scrollbar-thumb:rgba(31,35,41,.28);--scrollbar-track:transparent}@media(prefers-contrast:more){:root{--scrollbar-thumb:#1f2329}}*{scrollbar-width:thin;scrollbar-color:var(--scrollbar-thumb) var(--scrollbar-track)}@supports not (scrollbar-color:auto){*{scrollbar-width:auto}::-webkit-scrollbar{width:5px;height:5px}::-webkit-scrollbar-track{background:transparent}::-webkit-scrollbar-thumb{background:var(--scrollbar-thumb);border-radius:999px}}body{margin:0;padding:24px;background:#ffffff;color:#1f2329;}</style></head>
        <body><div style="max-width:677px;margin:0 auto;">\(html)</div></body></html>
        """
        web.loadHTMLString(page, baseURL: nil)
    }
}
#else
private struct WeChatPreviewWebView: UIViewRepresentable {
    let html: String

    func makeUIView(context: Context) -> WKWebView {
        let cfg = WKWebViewConfiguration()
        cfg.websiteDataStore = .nonPersistent()
        return WKWebView(frame: .zero, configuration: cfg)
    }

    func updateUIView(_ web: WKWebView, context: Context) {
        let page = """
        <!doctype html><html><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
        <style>:root{--scrollbar-thumb:rgba(31,35,41,.28);--scrollbar-track:transparent}@media(prefers-contrast:more){:root{--scrollbar-thumb:#1f2329}}*{scrollbar-width:thin;scrollbar-color:var(--scrollbar-thumb) var(--scrollbar-track)}@supports not (scrollbar-color:auto){*{scrollbar-width:auto}::-webkit-scrollbar{width:5px;height:5px}::-webkit-scrollbar-track{background:transparent}::-webkit-scrollbar-thumb{background:var(--scrollbar-thumb);border-radius:999px}}body{margin:0;padding:18px;background:#ffffff;color:#1f2329;}</style></head>
        <body><div style="max-width:677px;margin:0 auto;">\(html)</div></body></html>
        """
        web.loadHTMLString(page, baseURL: nil)
    }
}
#endif

// MARK: - 5. 静态网站导出（导出前清单披露、私密草稿过滤、同名分流提示）与整本文集 EPUB 导出

struct StaticSiteExportSheet: View {
    let scope: SiteExportScope
    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin
    @Environment(\.dismiss) private var dismiss

    @State private var siteTitle = "我的文集"
    @State private var siteUrl = ""
    @State private var loadedFiles: [String: String] = [:]
    @State private var loadedAttachments: [String: Data] = [:]
    @State private var preflight: StaticSitePreflight?
    @State private var isLoading = true
    @State private var isExporting = false
    @State private var doneFolderURL: URL?

    var body: some View {
        NavigationStack {
            Form {
                Section("网站信息") {
                    LabeledContent("站点标题") { TextField("我的文集", text: $siteTitle).multilineTextAlignment(.trailing) }
                    LabeledContent("公开网址（选填）") { TextField("填了才生成 feed.xml 与 sitemap.xml", text: $siteUrl).multilineTextAlignment(.trailing) }
                }
                .listRowBackground(skin.color(.page))

                if let pf = preflight {
                    Section("将公开的内容") {
                        LabeledContent("公开笔记") { Text("\(pf.exportedPaths.count) 篇").monospacedDigit() }
                        LabeledContent("引用附件") { Text("\(pf.referencedAttachments.count) 个").monospacedDigit() }
                        LabeledContent("预计总大小") {
                            Text(ByteCountFormatter.string(fromByteCount: Int64(pf.totalBytes), countStyle: .file)).monospacedDigit()
                        }
                        if !pf.skippedPrivateOrDraft.isEmpty {
                            LabeledContent("跳过私密 / 草稿 / 模板") { Text("\(pf.skippedPrivateOrDraft.count) 篇").monospacedDigit() }
                        }
                        if !pf.unreferencedAttachments.isEmpty {
                            LabeledContent("未引用不带出的附件") { Text("\(pf.unreferencedAttachments.count) 个").monospacedDigit() }
                        }
                    }
                    .listRowBackground(skin.color(.page))

                    if !pf.clippedCopyrightPaths.isEmpty {
                        Section("剪藏来源提醒（共 \(pf.clippedCopyrightPaths.count) 篇）") {
                            Text("含网页剪藏笔记，公开到互联网前请确认原作者许可。").themed(.ui, 13, .ink2)
                        }
                        .listRowBackground(skin.color(.page))
                    }

                    if !pf.collisionRenames.isEmpty {
                        Section("同名文件自动分流") {
                            ForEach(Array(pf.collisionRenames.enumerated()), id: \.offset) { _, pair in
                                Text("\(pair.source) → \(pair.htmlPath)").themed(.ui, 12.5, .ink2)
                            }
                        }
                        .listRowBackground(skin.color(.page))
                    }

                    if !pf.largestFive.isEmpty {
                        Section("体积最大的文件") {
                            ForEach(Array(pf.largestFive.enumerated()), id: \.offset) { _, item in
                                LabeledContent(item.path) {
                                    Text(ByteCountFormatter.string(fromByteCount: Int64(item.bytes), countStyle: .file)).monospacedDigit()
                                }
                            }
                        }
                        .listRowBackground(skin.color(.page))
                    }
                }

                if let doneFolderURL {
                    Section {
                        Text("网站已生成到：\(doneFolderURL.lastPathComponent)").themed(.ui, 13.5, .ink)
                        #if os(macOS)
                        Button("在访达中查看") { NSWorkspace.shared.activateFileViewerSelecting([doneFolderURL]) }
                        #endif
                    }
                    .listRowBackground(skin.color(.page))
                }
            }
            .formStyle(.grouped)
            .listPaper(skin)
            .overlay { if isLoading { ProgressView() } }
            .navigationTitle("导出成网站")
            #if os(iOS)
            .navigationBarTitleDisplayMode(.inline)
            #endif
            .toolbar {
                ToolbarItem(placement: .cancellationAction) { Button("关闭") { dismiss() } }
                ToolbarItem(placement: .confirmationAction) {
                    Button("导出到文件夹…") { Task { await exportSite() } }
                        .disabled(isLoading || isExporting || preflight?.exportedPaths.isEmpty != false)
                }
            }
            .task { await preparePreflight() }
        }
        #if os(macOS)
        .frame(width: 560, height: 540)
        #endif
    }

    private func preparePreflight() async {
        isLoading = true
        defer { isLoading = false }
        let placeId: Place.ID
        let folderPrefix: String
        switch scope {
        case let .place(pid):
            placeId = pid
            folderPrefix = ""
            siteTitle = model.place(pid)?.name ?? "我的文集"
        case let .book(book):
            placeId = book.place
            folderPrefix = book.folder
            siteTitle = book.name
        }

        var mdFiles: [String: String] = [:]
        var assets: [String: Data] = [:]
        let matchingDocs = model.docs.filter { card in
            card.place == placeId && (folderPrefix.isEmpty || card.folder == folderPrefix || card.path.hasPrefix(folderPrefix + "/"))
        }

        for card in matchingDocs {
            if let opened = try? await model.library.open(card.id, quietly: true) {
                let rel = folderPrefix.isEmpty ? card.path : String(card.path.dropFirst(folderPrefix.count + 1))
                mdFiles[rel] = opened.text
                for link in analyze(opened.text).links where !link.isExternal {
                    if let assetPath = try? await model.library.locate(link.target, from: card.id),
                       let data = try? await model.library.read(assetPath, in: placeId) {
                        let relAsset = (folderPrefix.isEmpty || !assetPath.hasPrefix(folderPrefix + "/"))
                            ? assetPath
                            : String(assetPath.dropFirst(folderPrefix.count + 1))
                        assets[relAsset] = data
                    }
                }
            }
        }
        loadedFiles = mdFiles
        loadedAttachments = assets
        preflight = StaticSiteExporter.preflight(files: mdFiles, attachments: assets)
    }

    private func exportSite() async {
        isExporting = true
        defer { isExporting = false }
        #if os(macOS)
        let panel = NSOpenPanel()
        panel.canChooseDirectories = true
        panel.canChooseFiles = false
        panel.canCreateDirectories = true
        panel.prompt = "导出到这里"
        guard panel.runModal() == .OK, let dst = panel.url else { return }
        if await model.attempt({
            try StaticSiteExporter.exportToDirectory(
                files: loadedFiles,
                attachments: loadedAttachments,
                siteTitle: siteTitle,
                siteUrl: siteUrl,
                destinationURL: dst
            )
        }) != nil {
            doneFolderURL = dst
        }
        #else
        let dst = URL.temporaryDirectory.appending(path: "\(siteTitle)-site")
        try? FileManager.default.removeItem(at: dst)
        if await model.attempt({
            try StaticSiteExporter.exportToDirectory(
                files: loadedFiles,
                attachments: loadedAttachments,
                siteTitle: siteTitle,
                siteUrl: siteUrl,
                destinationURL: dst
            )
        }) != nil {
            doneFolderURL = dst
            model.previewing = dst.appending(path: "index.html")
        }
        #endif
    }
}

@MainActor
enum BookEpubExporter {
    static func exportBook(_ book: Book, model: AppModel) async {
        let cards = ChapterOrder.sort(model.docs(in: .book(book.id)), mode: .custom)
        guard !cards.isEmpty else { return }
        await model.attempt {
            var chapters: [EpubChapterInput] = []
            var images: [String: Data] = [:]
            for card in cards {
                let opened = try await model.library.open(card.id, quietly: true)
                let clean = Secrets.strip(opened.text).text
                chapters.append(EpubChapterInput(title: card.name, markdown: clean, sourcePath: card.path))
                for link in analyze(clean).links where link.kind == .image && !link.isExternal {
                    if images[link.target] != nil { continue }
                    if let path = try? await model.library.locate(link.target, from: card.id),
                       let raw = try? await model.library.read(path, in: book.place) {
                        images[link.target] = raw
                    }
                }
            }
            let epubData = EpubExporter.export(
                title: book.name,
                identifierSeed: book.id,
                chapters: chapters,
                loadImageData: { images[$0] }
            )
            #if os(macOS)
            let panel = NSSavePanel()
            panel.nameFieldStringValue = "\(book.name).epub"
            panel.allowedContentTypes = [.epub]
            if panel.runModal() == .OK, let url = panel.url {
                try epubData.write(to: url, options: .atomic)
            }
            #else
            let tmp = URL.temporaryDirectory.appending(path: "\(book.name).epub")
            try epubData.write(to: tmp, options: .atomic)
            model.previewing = tmp
            #endif
        }
    }
}

// MARK: - 6. 关系图（这一篇附近 1-3 层 + 全库按文集具名色上色无紫色 + 拖拽让位持久化 + 键盘读屏清单）

extension GraphBookColor {
    var swiftUIColor: Color {
        switch self {
        case .teal: Color(red: 0.13, green: 0.53, blue: 0.55)
        case .amber: Color(red: 0.82, green: 0.53, blue: 0.14)
        case .moss: Color(red: 0.27, green: 0.58, blue: 0.34)
        case .coral: Color(red: 0.82, green: 0.34, blue: 0.27)
        case .cobalt: Color(red: 0.18, green: 0.46, blue: 0.76)
        case .ochre: Color(red: 0.72, green: 0.55, blue: 0.22)
        case .slate: Color(red: 0.38, green: 0.47, blue: 0.55)
        case .cedar: Color(red: 0.62, green: 0.37, blue: 0.24)
        }
    }
}

struct NoteGraphSheet: View {
    let initialScope: GraphScope
    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin
    @Environment(\.dismiss) private var dismiss

    @State private var isFullGraph = false
    @State private var hops = 1
    @State private var filterBook = ""
    @State private var filterTag = ""
    @State private var showListMode = false
    @State private var graphEngine: NoteGraph?
    @State private var centerPath: String?
    @State private var pathToDocId: [String: DocID] = [:]
    @State private var snapshot = GraphSnapshot(nodes: [], edges: [], isolatedCount: 0, accessibleRows: [])
    @State private var positions: [String: CGPoint] = [:]
    @State private var hoveredPath: String?
    @State private var selectedNode: GraphNode?
    @State private var panOffset: CGSize = .zero
    @State private var dragStartPan: CGSize?
    @State private var draggingNodePath: String?
    @State private var isBuilding = true

    var body: some View {
        NavigationStack {
            VStack(spacing: 0) {
                controlsBar
                Divider()
                ZStack(alignment: .bottomLeading) {
                    if isBuilding {
                        ProgressView().frame(maxWidth: .infinity, maxHeight: .infinity)
                    } else if showListMode {
                        accessibleListView
                    } else if snapshot.nodes.isEmpty {
                        ContentUnavailableView("没有相连的笔记", systemImage: "point.3.connected.trianglepath.dotted")
                    } else {
                        graphCanvas
                    }

                    if let node = selectedNode, !showListMode {
                        selectedNodeCard(node)
                            .padding(16)
                            .transition(.opacity)
                    }
                }
                .frame(maxWidth: .infinity, maxHeight: .infinity)
                .background(skin.color(.page))
            }
            .navigationTitle(isFullGraph ? "全库关系图" : "这一篇附近")
            #if os(iOS)
            .navigationBarTitleDisplayMode(.inline)
            #endif
            .toolbar {
                ToolbarItem(placement: .cancellationAction) { Button("关闭") { dismiss() } }
            }
            .task { await buildGraph() }
        }
        #if os(macOS)
        .frame(width: 840, height: 620)
        #endif
    }

    private var controlsBar: some View {
        HStack(spacing: 10) {
            if centerPath != nil {
                Picker("范围", selection: $isFullGraph) {
                    Text("这一篇附近").tag(false)
                    Text("全库").tag(true)
                }
                .pickerStyle(.segmented)
                .frame(width: 170)
                .onChange(of: isFullGraph) { recomputeSnapshot() }
            }

            if !isFullGraph && centerPath != nil {
                Picker("层数", selection: $hops) {
                    Text("1 层").tag(1)
                    Text("2 层").tag(2)
                    Text("3 层").tag(3)
                }
                .pickerStyle(.segmented)
                .frame(width: 150)
                .onChange(of: hops) { recomputeSnapshot() }
            }

            let bookNames = Array(Set(model.books.map(\.name))).sorted()
            if !bookNames.isEmpty {
                Menu(filterBook.isEmpty ? "全部文集" : filterBook) {
                    Button("全部文集") { filterBook = ""; recomputeSnapshot() }
                    Divider()
                    ForEach(bookNames, id: \.self) { b in
                        Button(b) { filterBook = b; recomputeSnapshot() }
                    }
                }
                .font(.caption)
            }

            if !model.tags.isEmpty {
                Menu(filterTag.isEmpty ? "全部标签" : "#\(filterTag)") {
                    Button("全部标签") { filterTag = ""; recomputeSnapshot() }
                    Divider()
                    ForEach(model.tags.prefix(30)) { t in
                        Button("#\(t.name)") { filterTag = t.name; recomputeSnapshot() }
                    }
                }
                .font(.caption)
            }

            Spacer()

            if snapshot.isolatedCount > 0 {
                Text("未连上 \(snapshot.isolatedCount) 篇")
                    .font(skin.digits(12))
                    .foregroundStyle(skin.color(.ink3))
            }

            Toggle("清单", isOn: $showListMode)
                .toggleStyle(.button)
                .controlSize(.small)
        }
        .padding(.horizontal, 14)
        .padding(.vertical, 8)
        .background(skin.color(.bar))
    }

    private var graphCanvas: some View {
        GeometryReader { geo in
            let center = CGPoint(x: geo.size.width / 2 + panOffset.width, y: geo.size.height / 2 + panOffset.height)
            let activeNeighbors = connectedSet(for: hoveredPath ?? selectedNode?.path)

            Canvas { ctx, _ in
                for edge in snapshot.edges {
                    guard let p1 = positions[edge.source], let p2 = positions[edge.target] else { continue }
                    let a = CGPoint(x: center.x + p1.x, y: center.y + p1.y)
                    let b = CGPoint(x: center.x + p2.x, y: center.y + p2.y)
                    let isHighlighted = activeNeighbors.isEmpty || (activeNeighbors.contains(edge.source) && activeNeighbors.contains(edge.target))
                    var line = Path()
                    line.move(to: a)
                    line.addLine(to: b)
                    ctx.stroke(
                        line,
                        with: .color(skin.color(.line).opacity(isHighlighted ? 0.78 : 0.16)),
                        lineWidth: isHighlighted ? 1.3 : 0.8
                    )
                }

                for node in snapshot.nodes {
                    guard let p = positions[node.path] else { continue }
                    let pt = CGPoint(x: center.x + p.x, y: center.y + p.y)
                    let radius = min(14, 5.5 + CGFloat(node.degree) * 1.1)
                    let isFocused = activeNeighbors.isEmpty || activeNeighbors.contains(node.path)
                    let alpha = isFocused ? 1.0 : 0.22
                    let rect = CGRect(x: pt.x - radius, y: pt.y - radius, width: radius * 2, height: radius * 2)
                    ctx.fill(Path(ellipseIn: rect), with: .color(node.color.swiftUIColor.opacity(alpha)))
                    if node.path == centerPath || node.path == selectedNode?.path {
                        ctx.stroke(Path(ellipseIn: rect.insetBy(dx: -2, dy: -2)), with: .color(skin.color(.ink).opacity(alpha)), lineWidth: 1.5)
                    }
                    if snapshot.nodes.count <= 180 || isFocused {
                        let label = Text(node.title).font(skin.font(.ui, 11.5)).foregroundStyle(skin.color(.ink).opacity(alpha))
                        ctx.draw(label, at: CGPoint(x: pt.x, y: pt.y + radius + 9), anchor: .top)
                    }
                }
            }
            .contentShape(.rect)
            #if os(macOS)
            .onContinuousHover { phase in
                switch phase {
                case let .active(loc):
                    hoveredPath = hitNode(at: loc, center: center)?.path
                case .ended:
                    hoveredPath = nil
                }
            }
            #endif
            .gesture(
                DragGesture(minimumDistance: 2)
                    .onChanged { val in
                        if draggingNodePath == nil && dragStartPan == nil {
                            if let hit = hitNode(at: val.startLocation, center: center) {
                                draggingNodePath = hit.path
                            } else {
                                dragStartPan = panOffset
                            }
                        }
                        if let nodePath = draggingNodePath, let engine = graphEngine {
                            let targetX = Double(val.location.x - center.x)
                            let targetY = Double(val.location.y - center.y)
                            let updated = engine.dragNode(path: nodePath, toX: targetX, toY: targetY, in: snapshot)
                            snapshot.nodes = updated
                            for u in updated {
                                positions[u.path] = CGPoint(x: u.x, y: u.y)
                            }
                        } else if let basePan = dragStartPan {
                            panOffset = CGSize(width: basePan.width + val.translation.width, height: basePan.height + val.translation.height)
                        }
                    }
                    .onEnded { _ in
                        draggingNodePath = nil
                        dragStartPan = nil
                    }
            )
            .simultaneousGesture(
                SpatialTapGesture(count: 2)
                    .onEnded { val in
                        if let hit = hitNode(at: val.location, center: center), let id = pathToDocId[hit.path] {
                            dismiss()
                            model.show(id)
                        }
                    }
            )
            .simultaneousGesture(
                SpatialTapGesture(count: 1)
                    .onEnded { val in
                        let hit = hitNode(at: val.location, center: center)
                        Motion.run(Motion.quick) { selectedNode = hit }
                    }
            )
            .accessibilityElement(children: .ignore)
            .accessibilityLabel("关系图，共 \(snapshot.nodes.count) 篇笔记，\(snapshot.edges.count) 条连接。可点右上角切换到清单浏览。")
        }
    }

    private func selectedNodeCard(_ node: GraphNode) -> some View {
        VStack(alignment: .leading, spacing: 6) {
            HStack {
                Circle().fill(node.color.swiftUIColor).frame(width: 8, height: 8)
                Text(node.title).themed(.ui, 14, weight: 600, .ink)
                Spacer()
                if let id = pathToDocId[node.path] {
                    Button("打开") {
                        dismiss()
                        model.show(id)
                    }
                    .font(.caption.weight(.semibold))
                    .foregroundStyle(skin.color(.accent))
                }
            }
            if !node.excerpt.isEmpty {
                Text(node.excerpt).themed(.text, 12.5, .ink2).lineLimit(3)
            }
        }
        .padding(12)
        .frame(maxWidth: 320, alignment: .leading)
        .background(skin.color(.raised), in: RoundedRectangle(cornerRadius: 10))
        .overlay { RoundedRectangle(cornerRadius: 10).strokeBorder(skin.color(.line), lineWidth: 1) }
    }

    private var accessibleListView: some View {
        List(snapshot.accessibleRows) { row in
            Button {
                if let id = pathToDocId[row.path] {
                    dismiss()
                    model.show(id)
                }
            } label: {
                VStack(alignment: .leading, spacing: 4) {
                    HStack {
                        Text(row.title).themed(.ui, 14, weight: 600, .ink)
                        Spacer()
                        Text(row.book).themed(.ui, 12, .ink3)
                    }
                    if !row.outgoingTitles.isEmpty {
                        Text("指向：\(row.outgoingTitles.joined(separator: "、"))").themed(.ui, 12.5, .ink2).lineLimit(2)
                    }
                    if !row.incomingTitles.isEmpty {
                        Text("被提及：\(row.incomingTitles.joined(separator: "、"))").themed(.ui, 12.5, .ink2).lineLimit(2)
                    }
                }
                .frame(maxWidth: .infinity, alignment: .leading)
                .contentShape(.rect)
            }
            .buttonStyle(.plain)
            .listRowBackground(skin.color(.page))
        }
        .listPaper(skin)
    }

    private func connectedSet(for focusPath: String?) -> Set<String> {
        guard let focusPath else { return [] }
        var set: Set<String> = [focusPath]
        for e in snapshot.edges {
            if e.source == focusPath { set.insert(e.target) }
            if e.target == focusPath { set.insert(e.source) }
        }
        return set
    }

    private func hitNode(at point: CGPoint, center: CGPoint) -> GraphNode? {
        for node in snapshot.nodes.reversed() {
            guard let p = positions[node.path] else { continue }
            let dx = (center.x + p.x) - point.x
            let dy = (center.y + p.y) - point.y
            if dx * dx + dy * dy <= 289 { return node }
        }
        return nil
    }

    private func buildGraph() async {
        isBuilding = true
        var docsMap: [String: String] = [:]
        var idMap: [String: DocID] = [:]
        var resolvedCenter: String?

        switch initialScope {
        case let .neighborhood(docId):
            isFullGraph = false
            resolvedCenter = model.card(docId)?.path
        case .full:
            isFullGraph = true
        }

        let targetPlace: Place.ID? = switch initialScope {
        case let .neighborhood(docId): model.card(docId)?.place
        case .full: model.side.tree.place
        }

        for card in model.docs where targetPlace == nil || card.place == targetPlace {
            if let opened = try? await model.library.open(card.id, quietly: true) {
                let key = targetPlace == nil ? "\(model.place(card.place)?.name ?? "")/\(card.path)" : card.path
                docsMap[key] = opened.text
                idMap[key] = card.id
                if case let .neighborhood(centerId) = initialScope, card.id == centerId {
                    resolvedCenter = key
                }
            }
        }

        let storageURL = model.store.home.appending(path: "graph-positions.json")
        let built = await Task.detached {
            NoteGraph(documents: docsMap, storageFileURL: storageURL)
        }.value

        pathToDocId = idMap
        centerPath = resolvedCenter
        graphEngine = built
        isBuilding = false
        recomputeSnapshot()
    }

    private func recomputeSnapshot() {
        guard let engine = graphEngine else { return }
        let bookOpt = filterBook.isEmpty ? nil : filterBook
        let tagOpt = filterTag.isEmpty ? nil : filterTag
        let snap: GraphSnapshot
        if !isFullGraph, let center = centerPath {
            snap = engine.neighborhood(center: center, maxHops: hops, filterBook: bookOpt, filterTag: tagOpt)
        } else {
            snap = engine.fullGraph(filterBook: bookOpt, filterTag: tagOpt)
        }
        snapshot = snap
        let reduced = Motion.isReduced
        Task.detached {
            let layoutNodes = engine.computeLayout(for: snap, iterations: 48, reduceMotion: reduced)
            await MainActor.run {
                var cgMap: [String: CGPoint] = [:]
                for n in layoutNodes { cgMap[n.path] = CGPoint(x: n.x, y: n.y) }
                positions = cgMap
            }
        }
    }
}

// MARK: - Store 剪藏入库、本地回环接收器、订阅轮询辅助

extension Store {
    func syncFeedState() {
        hasFeedSubscriptions = feedStore.hasSubscriptions
        feedTurn += 1
    }

    func refreshDueFeeds(force: Bool = false) async {
        feedStore.pruneOldItems(now: .now)
        let subs = feedStore.allSubscriptions
        let nowTs = Date.now.timeIntervalSinceReferenceDate
        for sub in subs where !sub.isGone {
            if !force && sub.nextFetchAt.timeIntervalSinceReferenceDate > nowTs { continue }
            guard let url = URL(string: sub.feedUrl) else { continue }
            let cond = feedStore.conditionalHeaders(for: sub.feedUrl)
            if let reply = try? await library.fetchPublicWebData(url: url, headers: cond) {
                _ = feedStore.applyFetchResponse(
                    feedUrl: sub.feedUrl,
                    status: reply.status,
                    headers: reply.headers,
                    body: reply.body,
                    now: .now
                )
            } else {
                _ = feedStore.applyFetchResponse(
                    feedUrl: sub.feedUrl,
                    status: 503,
                    headers: [:],
                    body: Data(),
                    now: .now
                )
            }
        }
        syncFeedState()
    }

    func checkDuplicateClip(normalizedUrl: String, in place: Place.ID) async -> DuplicateClipDecision {
        var existing: [(path: String, markdown: String)] = []
        for card in docs where card.place == place {
            if let opened = try? await library.open(card.id, quietly: true) {
                existing.append((card.path, opened.text))
            }
        }
        return WebClipper.checkDuplicate(normalizedUrl: normalizedUrl, existingDocs: existing)
    }

    func generateOneSentenceClipSummary(markdown: String) async -> String? {
        guard mind.isReady,
              let provider = mind.provider,
              let info = mind.model,
              mind.isAllowed(provider),
              let summaryJob = mind.catalogue.jobs.first(where: { $0.id == "summary" }) ?? mind.catalogue.jobs.first
        else { return nil }
        let clean = Secrets.strip(markdown).text
        let nsLen = (clean as NSString).length
        guard nsLen > 0 else { return nil }
        let errand = Errand(
            summaryJob,
            mind.catalogue,
            text: clean,
            range: 0..<min(nsLen, 6000),
            words: "用一句话概括核心内容，不超过 60 字，不要换行。",
            language: mind.saved.language,
            to: provider,
            info
        )
        guard let key = try? await mind.key(for: provider) else { return nil }
        let call = mind.phone.ask(errand.ask, key: key)
        var raw = ""
        var endedOk = false
        for await heard in call.heard {
            switch heard {
            case let .event(.text(more)):
                raw += more
            case let .over(end, _, _, _):
                endedOk = (end == .done)
            default:
                break
            }
        }
        guard endedOk else { return nil }
        let tidied = errand.tidied(raw, isAfter: true)
            .replacingOccurrences(of: "\n", with: " ")
            .trimmingCharacters(in: .whitespacesAndNewlines)
        return tidied.isEmpty ? nil : String(tidied.prefix(140))
    }

    func saveExtractedClip(
        _ clip: ClipExtraction,
        in place: Place.ID,
        folder: String = "剪藏",
        summaryLine: String? = nil,
        replaceExistingPath: String? = nil
    ) async -> DocID? {
        var updatedClip = clip
        let attachFolder = folder.isEmpty ? "附件" : "\(folder)/附件"
        var downloadedCount = 0

        for remoteImg in clip.imageUrls.prefix(WebClipper.maxImagesPerClip) {
            guard let imgUrl = URL(string: remoteImg),
                  let reply = try? await library.fetchPublicWebData(url: imgUrl),
                  reply.status == 200,
                  !reply.body.isEmpty,
                  reply.body.count <= WebClipper.maxSingleImageBytes,
                  !WebClipper.isWeChatAntiHotlinkPlaceholder(reply.body)
            else { continue }
            let clean = ImportCrypto.stripJpegGpsExif(reply.body)
            let ext = ImportCrypto.sniffImageType(clean)?.ext ?? "jpg"
            let hash12 = SHA256.hash(data: clean).prefix(6).map { String(format: "%02x", $0) }.joined()
            if let savedPath = try? await library.attach(clean, name: "\(hash12).\(ext)", folder: attachFolder, in: place) {
                let relToDoc = folder.isEmpty ? savedPath : (savedPath.hasPrefix(folder + "/") ? String(savedPath.dropFirst(folder.count + 1)) : savedPath)
                updatedClip.markdownBody = updatedClip.markdownBody.replacingOccurrences(of: remoteImg, with: relToDoc)
                downloadedCount += 1
            }
        }
        _ = downloadedCount

        let todayIso = AppModel.day(.now)
        let md = WebClipper.formatClippedMarkdown(updatedClip, clippedDateIso: todayIso, summaryLine: summaryLine)

        if let existingPath = replaceExistingPath,
           let existingId = try? await library.id(of: existingPath, in: place),
           let opened = try? await library.open(existingId, quietly: true) {
            _ = try? await library.save(existingId, text: md, from: opened.version, coding: opened.coding)
            wrote(existingId, by: nil)
            return existingId
        }

        let safeTitle = ImportNames.sanitizeFileName(updatedClip.title.isEmpty ? "网页剪藏" : updatedClip.title)
        if let created = try? await library.create(in: place, folder: folder, name: safeTitle, text: md) {
            return created.id
        }
        return nil
    }

    func drainAllClipInboxes() async {
        guard let place = places.first(where: { !$0.isReadOnly })?.id else { return }
        var queues: [ClipInboxQueue] = [clipInbox]
        if let groupDir = FileManager.default.containerURL(forSecurityApplicationGroupIdentifier: "group.com.welape.markio")?
            .appendingPathComponent("clip-inbox", isDirectory: true) {
            queues.append(ClipInboxQueue(directoryURL: groupDir))
        }
        var addedAny = false
        for q in queues {
            for item in q.pendingItems() {
                let clip = WebClipper.extract(
                    url: item.url,
                    html: item.html,
                    baseUrl: item.base.isEmpty ? item.url : item.base,
                    selectionHtml: item.selection.isEmpty ? nil : item.selection
                )
                var finalClip = clip
                if finalClip.title.isEmpty && !item.title.isEmpty { finalClip.title = item.title }
                if !finalClip.isBlocked {
                    _ = await saveExtractedClip(finalClip, in: place, folder: "剪藏")
                    addedAny = true
                }
                q.markProcessed(id: item.id)
            }
        }
        if addedAny {
            try? await refresh()
        }
    }
}
