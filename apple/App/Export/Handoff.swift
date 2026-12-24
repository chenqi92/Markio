import MarkioLibrary
import MarkioText
import SwiftUI

/// 要带走哪几篇。
struct HandoffAsk: Identifiable, Equatable {
    var docs: [DocID]
    var name: String
    var id: [DocID] { docs }
}

/// 带走几篇：连同用到的图片抄成一个普通的文件夹。先看都有什么，去得掉不要的附件，原来的不动。
struct HandoffSheet: View {
    let ask: HandoffAsk
    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin
    @Environment(\.dismiss) private var dismiss
    @State private var plan: Outgoing?
    @State private var withLinked = false
    @State private var leaving: Set<String> = []
    @State private var done: Double?
    @State private var work: Task<Void, Never>?

    var body: some View {
        NavigationStack {
            List {
                Toggle("链接到的文档也带上", isOn: $withLinked).themed(.ui, 14.5).listRowBackground(skin.color(.page))
                if let plan {
                    Section {
                        ForEach(plan.files) { row($0) }
                    } header: { head("\(plan.files.count { !leaving.contains($0.path) }) 个文件，\(size(plan).formatted(.byteCount(style: .file)))") }
                    if !plan.left.isEmpty || !plan.away.isEmpty || plan.secrets > 0 {
                        Section {
                            if plan.secrets > 0 { note("\(plan.secrets) 块账号", "不带出去") }
                            ForEach(plan.away, id: \.self) { note($0, "还没下载到这台设备上") }
                            ForEach(Array(plan.left.enumerated()), id: \.offset) { note($0.element.link, why($0.element)) }
                        } header: { head("没带上的") }
                    }
                }
            }
            .listPaper(skin)
            .overlay { if plan == nil { ProgressView().controlSize(.small) } }
            .navigationTitle("带走")
            #if os(iOS)
            .navigationBarTitleDisplayMode(.inline)
            #endif
            .toolbar {
                ToolbarItem(placement: .cancellationAction) {
                    Button(done == nil ? "取消" : "停") { if let work { work.cancel() } else { dismiss() } }
                }
                ToolbarItem(placement: .confirmationAction) {
                    if let done { ProgressView(value: done).frame(width: 90) } else {
                        #if os(macOS)
                        Menu("存到…") {
                            Button("文件夹…") { start(isZip: false) }
                            Button("压缩包…") { start(isZip: true) }
                        } primaryAction: { start(isZip: false) }
                        .disabled(plan == nil)
                        #else
                        Button("压缩并分享") { start(isZip: true) }.disabled(plan == nil)
                        #endif
                    }
                }
            }
        }
        #if os(macOS)
        .frame(width: 480, height: 460)
        #endif
        .task(id: withLinked) {
            await model.store.saveAll()
            plan = await model.attempt { try await model.library.outgoing(ask.docs, withLinked: withLinked) }
            if plan == nil, !Task.isCancelled { dismiss() }
        }
        .interactiveDismissDisabled(done != nil)
        .onDisappear { work?.cancel() }
    }

    private func size(_ plan: Outgoing) -> Int { plan.files.reduce(0) { $0 + (leaving.contains($1.path) ? 0 : $1.size) } }
    private func head(_ words: String) -> some View { Text(words).themed(.ui, 12.5, weight: 600, .ink2).textCase(nil) }

    /// 选中的文档总是带的，附件能去掉。
    @ViewBuilder private func row(_ file: Outgoing.File) -> some View {
        let isOn = !leaving.contains(file.path)
        if file.isDoc { line(file, "doc.text", .ink2, isOn: true) } else {
            Button { if isOn { leaving.insert(file.path) } else { leaving.remove(file.path) } } label: {
                line(file, isOn ? "checkmark.circle.fill" : "circle", isOn ? .accent : .ink3, isOn: isOn).contentShape(.rect)
            }
            .buttonStyle(.plain).disabled(done != nil)
            .accessibilityAddTraits(isOn ? .isSelected : [])
            .listRowBackground(skin.color(.page))
        }
    }

    private func line(_ file: Outgoing.File, _ symbol: String, _ use: Skin.Use, isOn: Bool) -> some View {
        HStack(spacing: 10) {
            Image(systemName: symbol).foregroundStyle(skin.color(use)).frame(width: 18).accessibilityHidden(true)
            Text(file.goal).themed(.ui, 14, isOn ? .ink : .ink2).lineLimit(1).truncationMode(.middle).frame(maxWidth: .infinity, alignment: .leading)
            Text(file.size.formatted(.byteCount(style: .file))).font(skin.digits(12)).foregroundStyle(skin.color(.ink2))
        }
        .listRowBackground(skin.color(.page))
    }

    private func note(_ words: String, _ why: String) -> some View {
        HStack(spacing: 10) {
            Text(words).themed(.ui, 13.5).lineLimit(1).truncationMode(.middle).frame(maxWidth: .infinity, alignment: .leading)
            Text(why).themed(.ui, 12.5, .ink2).lineLimit(1).fixedSize()
        }
        .listRowBackground(skin.color(.page))
    }

    private func why(_ left: Handoff.Left) -> String {
        switch left.why {
        case .missing: "找不到"
        case .network: "网上的图片"
        case .doc: "没一起带的文档"
        case .unwritable: "写法留着原样"
        }
    }

    private func start(isZip: Bool) {
        guard let plan else { return }
        #if os(macOS)
        Task {
            if isZip {
                let panel = NSSavePanel()
                (panel.nameFieldStringValue, panel.canCreateDirectories, panel.allowedContentTypes) = ("\(ask.name).zip", true, [.zip])
                guard await panel.ask() == .OK, let url = panel.url else { return }
                run(plan) { step in
                    let made = try await zip(plan, step)
                    defer { try? FileManager.default.removeItem(at: made.deletingLastPathComponent()) }
                    // 同名的，刚才的对话框已经问过要不要换。
                    if FileManager.default.fileExists(atPath: url.path(percentEncoded: false)) { _ = try FileManager.default.replaceItemAt(url, withItemAt: made) } else { try FileManager.default.moveItem(at: made, to: url) }
                    NSWorkspace.shared.activateFileViewerSelecting([url])
                }
            } else {
                let panel = NSOpenPanel()
                (panel.canChooseDirectories, panel.canChooseFiles, panel.canCreateDirectories, panel.prompt) = (true, false, true, "放在这里")
                guard await panel.ask() == .OK, let folder = panel.url else { return }
                run(plan) { step in
                    let made = try await model.library.handOff(plan, leaving: leaving, into: folder, named: ask.name, progress: step)
                    NSWorkspace.shared.activateFileViewerSelecting([made])
                }
            }
        }
        #else
        run(plan) { step in
            let made = try await zip(plan, step)
            dismiss()
            // 这一张收起来了，分享的那一张才升得上来。
            try? await Task.sleep(for: .milliseconds(500))
            Exporter.share(made)
        }
        #endif
    }

    private typealias Step = @Sendable (Int, Int) -> Void

    private func run(_ plan: Outgoing, _ job: @escaping (@escaping Step) async throws -> Void) {
        done = 0
        work = Task {
            defer { (done, work) = (nil, nil) }
            let isDone = await model.attempt {
                try await job { at, all in Task { @MainActor in if done != nil { done = Double(at) / Double(max(all, 1)) } } }
                return true
            }
            if isDone == true { dismiss() }
        }
    }

    /// 先抄成文件夹，再让系统压成一个文件。都在临时文件夹里。
    private func zip(_ plan: Outgoing, _ step: @escaping Step) async throws -> URL {
        let room = URL.temporaryDirectory.appending(path: "带走-\(UUID().uuidString)")
        try FileManager.default.createDirectory(at: room, withIntermediateDirectories: true)
        do {
            let folder = try await model.library.handOff(plan, leaving: leaving, into: room, named: ask.name, progress: step)
            return try await Task.detached {
                var (out, failure): (Result<URL, any Error>?, NSError?)
                NSFileCoordinator().coordinate(readingItemAt: folder, options: .forUploading, error: &failure) { packed in
                    out = Result {
                        let goal = room.appending(path: folder.lastPathComponent + ".zip")
                        try FileManager.default.copyItem(at: packed, to: goal)
                        return goal
                    }
                }
                if let failure { throw failure }
                try? FileManager.default.removeItem(at: folder)
                return try out!.get()
            }.value
        } catch {
            try? FileManager.default.removeItem(at: room)
            throw error
        }
    }
}

extension AppModel {
    /// 带走这几个。文件夹是里面的全部文档。
    func handOff(_ files: [Where]) async {
        var docs: [DocID] = []
        for own in files {
            // 侧栏没开过的，手边还没有树，自己去要一份。
            guard let tree = await attempt({ try await library.tree(of: own.place) }) else { return }
            let paths = tree.node(at: own.path)?.kind == .folder ? tree.files(under: own.path).filter { $0.kind == .doc && !$0.isAside }.map(\.path).sorted() : [own.path]
            for path in paths { if let id = try? await library.id(of: path, in: own.place), !docs.contains(id) { docs.append(id) } }
        }
        guard let first = files.first, !docs.isEmpty else { return }
        handing = HandoffAsk(docs: docs, name: files.count == 1 ? (first.name as NSString).deletingPathExtension : place(first.place)?.name ?? first.name)
    }
}
