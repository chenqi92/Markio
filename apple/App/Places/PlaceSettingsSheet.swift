import MarkioLibrary
import SwiftUI
import UniformTypeIdentifiers

/// 每处来源在这台设备上的同步设置、按需附件批量拉取、未跟/未碰名单与同步记录。
struct PlaceSettingsSheet: View {
    let placeID: Place.ID

    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin
    @Environment(\.dismiss) private var dismiss

    @State private var direction: Direction = .both
    @State private var folders: FolderTicks = .all
    @State private var ignored: String = ""
    @State private var attachments: Attaching = .thrifty
    @State private var rhythm: Rhythm = .steady
    @State private var loaded = false
    @State private var savingTask: Task<Void, Never>?
    @State private var fetchingProgress: Fetched?
    @State private var fetchingTask: Task<Void, Never>?
    @State private var certificate: CertificateQuestion?

    private var place: Place? { model.place(placeID) }
    private var status: PlaceStatus? { model.status[placeID] }

    var body: some View {
        NavigationStack {
            Form {
                Group {
                    if let cert = status?.certificate {
                        Section {
                            Button {
                                certificate = cert
                            } label: {
                                HStack {
                                    Label(cert.isChanged ? "服务器换了证书，点此核对" : "核对服务器证书", systemImage: "lock.trianglebadge.exclamationmark")
                                        .foregroundStyle(skin.color(.need))
                                    Spacer()
                                    Image(systemName: "chevron.right").font(.caption).foregroundStyle(skin.color(.ink3))
                                }
                            }
                        }
                    }

                    if let refused = status?.refused {
                        Section {
                            Text(refused).themed(.ui, 13.5, .need)
                            Button("再试一次写入") {
                                Task {
                                    await model.attempt { try await model.library.retry(placeID) }
                                    await model.attempt { try await model.refresh() }
                                }
                            }
                        }
                    }

                    Section {
                        if place?.origin.isAlwaysReadOnly == true {
                            HStack {
                                Text("方向")
                                Spacer()
                                Text("只收").themed(.ui, 14, .ink2)
                            }
                        } else {
                            Picker("方向", selection: $direction) {
                                Text("两边都同步").tag(Direction.both)
                                Text("只收").tag(Direction.receive)
                                Text("只发").tag(Direction.send)
                            }
                            .onChange(of: direction) { applyHabits() }
                        }

                        NavigationLink {
                            FolderTicksView(placeID: placeID, ticks: $folders) { applyHabits() }
                        } label: {
                            HStack {
                                Text("同步的文件夹")
                                Spacer()
                                Text(folders.isAll ? "全部" : "部分")
                                    .themed(.ui, 14, .ink2)
                            }
                        }

                        Picker("附件", selection: $attachments) {
                            Text("不用流量取大的").tag(Attaching.thrifty)
                            Text("都取").tag(Attaching.all)
                            Text("点开再取").tag(Attaching.asked)
                        }
                        .onChange(of: attachments) { applyHabits() }

                        Picker("多久看一次", selection: $rhythm) {
                            Text("自动").tag(Rhythm.steady)
                            Text("只在点了以后").tag(Rhythm.asked)
                        }
                        .onChange(of: rhythm) { applyHabits() }
                    }

                    if let laterCount = status?.later, laterCount > 0 || fetchingTask != nil {
                        Section {
                            HStack {
                                if let progress = fetchingProgress, fetchingTask != nil {
                                    if let all = progress.all, all > 0 {
                                        Text("正在取附件 \(min(99, max(0, progress.done * 100 / all)))%")
                                            .font(skin.digits(14))
                                    } else {
                                        Text("正在取附件…")
                                    }
                                    Spacer()
                                    Button("停下") {
                                        fetchingTask?.cancel()
                                        fetchingTask = nil
                                    }
                                } else {
                                    Text("还有 \(laterCount) 个附件没取")
                                    Spacer()
                                    Button("全部取下来") { fetchAllLaters() }
                                }
                            }
                        }
                    }

                    Section("不同步的") {
                        TextField("一行一条，如 *.tmp 或 草稿/", text: $ignored, axis: .vertical)
                            .lineLimit(3...8)
                            .font(skin.font(.mono, 13))
                            .plainSheetInput()
                    }

                    Section {
                        NavigationLink("记录") {
                            SyncLogView(placeID: placeID, placeName: place?.name ?? "")
                        }
                    }

                    if let unfollowed = status?.unfollowed, !unfollowed.isEmpty {
                        Section("只发模式未跟随（\(unfollowed.count)）") {
                            ForEach(unfollowed.prefix(50), id: \.path) { item in
                                VStack(alignment: .leading, spacing: 2) {
                                    Text(item.path).themed(.mono, 12.5)
                                    Text(item.why).themed(.ui, 12, .ink3)
                                }
                            }
                        }
                    }

                    if let untouched = status?.untouched, !untouched.isEmpty {
                        Section("未碰的条目（\(untouched.count)）") {
                            ForEach(untouched.prefix(50), id: \.path) { item in
                                VStack(alignment: .leading, spacing: 2) {
                                    Text(item.path).themed(.mono, 12.5)
                                    Text(item.why).themed(.ui, 12, .ink3)
                                }
                            }
                        }
                    }
                }
                .listRowBackground(skin.color(.page))
            }
            .formStyle(.grouped)
            .listPaper(skin)
            .navigationTitle(place?.name ?? "同步设置")
            #if os(iOS)
            .navigationBarTitleDisplayMode(.inline)
            #endif
            .toolbar {
                ToolbarItem(placement: .confirmationAction) {
                    Button("完成") {
                        flushHabitsAndDismiss()
                    }
                }
            }
            .sheet(item: .init(
                get: { certificate.map { CertificateItem(question: $0) } },
                set: { if $0 == nil { certificate = nil } }
            )) { item in
                CertificateSheet(question: item.question, place: placeID)
            }
        }
        .onAppear(perform: loadOnce)
        #if os(macOS)
        .frame(width: 500, height: 540)
        #endif
    }

    private var builtHabits: Habits {
        Habits(direction: direction, folders: folders, ignored: ignored, attachments: attachments, rhythm: rhythm)
    }

    private func loadOnce() {
        guard !loaded, let place else { return }
        loaded = true
        direction = place.habits.direction
        folders = place.habits.folders
        ignored = place.habits.ignored
        attachments = place.habits.attachments
        rhythm = place.habits.rhythm
    }

    private func applyHabits() {
        guard loaded else { return }
        let next = builtHabits
        guard next != place?.habits else { return }
        savingTask?.cancel()
        savingTask = Task {
            await model.attempt { try await model.library.setHabits(next, for: placeID) }
            await model.attempt { try await model.refresh() }
        }
    }

    private func flushHabitsAndDismiss() {
        let next = builtHabits
        if loaded, next != place?.habits {
            Task {
                await model.attempt { try await model.library.setHabits(next, for: placeID) }
                await model.attempt { try await model.refresh() }
                dismiss()
            }
        } else {
            dismiss()
        }
    }

    private func fetchAllLaters() {
        fetchingProgress = Fetched(done: 0, all: nil)
        fetchingTask = Task {
            do {
                let tree = try await model.library.tree(of: placeID)
                let paths = tree.files(under: "").filter(\.isLater).map(\.path)
                if !paths.isEmpty {
                    try await model.library.fetch(paths, in: placeID) { got in
                        Task { @MainActor in fetchingProgress = got }
                    }
                    await model.attempt { try await model.refresh() }
                }
            } catch is CancellationError {
            } catch let t as Trouble where t.code == .cancelled {
            } catch {
                model.trouble = error.localizedDescription
            }
            fetchingTask = nil
            fetchingProgress = nil
        }
    }
}

/// 点着勾要同步哪些文件夹，默认全部。
private struct FolderTicksView: View {
    let placeID: Place.ID
    @Binding var ticks: FolderTicks
    let onChange: () -> Void

    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin
    @State private var choices: [FolderChoice] = []
    @State private var isLoading = true

    var body: some View {
        List {
            Section {
                Button {
                    let turnOn = !ticks.isAll
                    ticks = turnOn ? .all : FolderTicks.all.with("", isOn: false)
                    refreshChoicesLocal()
                    onChange()
                } label: {
                    HStack {
                        Image(systemName: ticks.isAll ? "checkmark.square.fill" : (ticks.state("") == .off ? "square" : "minus.square.fill"))
                            .foregroundStyle(skin.color(ticks.state("") == .off ? .ink3 : .accent))
                        Text("全部文件夹").themed(.ui, 15, weight: 550)
                        Spacer()
                    }
                }
                .buttonStyle(.plain)
                .listRowBackground(skin.color(.page))
            }

            Section {
                if isLoading {
                    HStack { Spacer(); ProgressView(); Spacer() }
                        .listRowBackground(skin.color(.page))
                } else if choices.isEmpty {
                    Text("还没有子文件夹")
                        .themed(.ui, 13.5, .ink3)
                        .listRowBackground(skin.color(.page))
                } else {
                    ForEach(choices) { item in
                        let depth = item.path.utf8.count(where: { $0 == 47 })
                        let state = ticks.state(item.path)
                        Button {
                            ticks = ticks.with(item.path, isOn: state != .on)
                            refreshChoicesLocal()
                            onChange()
                        } label: {
                            HStack(spacing: 10) {
                                Image(systemName: state == .on ? "checkmark.square.fill" : (state == .some ? "minus.square.fill" : "square"))
                                    .foregroundStyle(skin.color(state == .off ? .ink3 : .accent))
                                Text(item.path.split(separator: "/").last.map(String.init) ?? item.path)
                                    .themed(.ui, 14.5)
                                    .lineLimit(1)
                                Spacer()
                                if let count = item.files, count > 0 {
                                    Text("\(count)").font(skin.digits(12.5)).foregroundStyle(skin.color(.ink3))
                                }
                            }
                            .padding(.leading, CGFloat(depth) * 16)
                        }
                        .buttonStyle(.plain)
                        .listRowBackground(skin.color(.page))
                    }
                }
            }
        }
        .listPaper(skin)
        .navigationTitle("同步的文件夹")
        .task { await loadChoices() }
    }

    private func loadChoices() async {
        isLoading = true
        if let got = await model.attempt({ try await model.library.folderChoices(for: placeID) }) {
            choices = got.folders
        }
        isLoading = false
    }

    private func refreshChoicesLocal() {
        choices = choices.map { FolderChoice(path: $0.path, tick: ticks.state($0.path), spot: $0.spot, files: $0.files) }
    }
}

/// 同步记录：每趟一行，点开看每个文件，支持整份脱敏文本导出。
struct SyncLogView: View {
    let placeID: Place.ID
    let placeName: String

    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin

    @State private var passes: [SyncPass] = []
    @State private var expanded: Set<Int> = []
    @State private var stepsByPass: [Int: [SyncStep]] = [:]
    @State private var exportDocument: SyncLogDocument?
    @State private var isExporting = false
    @State private var hasMore = false

    private static let pageSize = 100

    var body: some View {
        List {
            if passes.isEmpty {
                Text("还没有同步记录")
                    .themed(.ui, 14, .ink3)
                    .listRowBackground(skin.color(.page))
            } else {
                ForEach(passes) { pass in
                    VStack(alignment: .leading, spacing: 8) {
                        Button {
                            toggle(pass)
                        } label: {
                            HStack(alignment: .firstTextBaseline, spacing: 10) {
                                VStack(alignment: .leading, spacing: 3) {
                                    Text(pass.summary.isEmpty ? "已同步" : pass.summary)
                                        .themed(.ui, 14.5, weight: 500, pass.why == nil ? .ink : .need)
                                    Text(timeLabel(for: pass))
                                        .font(skin.digits(12))
                                        .foregroundStyle(skin.color(.ink3))
                                }
                                Spacer()
                                Image(systemName: expanded.contains(pass.id) ? "chevron.up" : "chevron.down")
                                    .font(.system(size: 11, weight: .semibold))
                                    .foregroundStyle(skin.color(.ink3))
                            }
                            .contentShape(.rect)
                        }
                        .buttonStyle(.plain)

                        if expanded.contains(pass.id) {
                            let steps = stepsByPass[pass.id] ?? []
                            if steps.isEmpty {
                                Text("没有单独的文件记录").themed(.ui, 12.5, .ink3)
                            } else {
                                VStack(alignment: .leading, spacing: 5) {
                                    ForEach(Array(steps.enumerated()), id: \.offset) { _, step in
                                        HStack(alignment: .firstTextBaseline, spacing: 8) {
                                            Text(stepLabel(step.kind))
                                                .themed(.ui, 11.5, weight: 600, step.kind == .failed ? .bad : .ink2)
                                                .frame(width: 34, alignment: .leading)
                                            VStack(alignment: .leading, spacing: 1) {
                                                if !step.path.isEmpty {
                                                    Text(step.path).themed(.mono, 12).textSelection(.enabled)
                                                }
                                                if let why = step.why, !why.isEmpty {
                                                    Text(why).themed(.ui, 12, .ink3)
                                                }
                                            }
                                        }
                                    }
                                }
                                .padding(.top, 4)
                            }
                        }
                    }
                    .padding(.vertical, 4)
                    .listRowBackground(skin.color(.page))
                }

                if hasMore {
                    Button("更早的记录") { loadMore() }
                        .listRowBackground(skin.color(.page))
                }
            }
        }
        .listPaper(skin)
        .navigationTitle("记录")
        .toolbar {
            if !passes.isEmpty {
                ToolbarItem(placement: .primaryAction) {
                    Button("导出", systemImage: "square.and.arrow.up") { exportText() }
                }
            }
        }
        .fileExporter(
            isPresented: $isExporting,
            document: exportDocument,
            contentType: .plainText,
            defaultFilename: "\(placeName.isEmpty ? "同步" : placeName)-同步记录.txt"
        ) { _ in
            exportDocument = nil
        }
        .task { await loadInitial() }
    }

    private func timeLabel(for pass: SyncPass) -> String {
        let start = pass.date.short
        guard let until = pass.until else { return start }
        return "\(start) – \(until.short)"
    }

    private func stepLabel(_ kind: StepKind) -> String {
        switch kind {
        case .taken: "收"
        case .sent: "传"
        case .trashed: "回收"
        case .removed: "删"
        case .moved: "改名"
        case .split: "另存"
        case .failed: "失败"
        case .left: "未跟"
        case .later: "待取"
        case .said: "记"
        }
    }

    private func loadInitial() async {
        if let got = await model.attempt({ try await model.library.syncLog(for: placeID, most: Self.pageSize) }) {
            passes = got
            hasMore = got.count == Self.pageSize
        }
    }

    private func loadMore() {
        guard let last = passes.last?.id else { return }
        Task {
            if let more = await model.attempt({ try await model.library.syncLog(for: placeID, most: Self.pageSize, before: last) }) {
                passes.append(contentsOf: more)
                hasMore = more.count == Self.pageSize
            }
        }
    }

    private func toggle(_ pass: SyncPass) {
        if expanded.contains(pass.id) {
            expanded.remove(pass.id)
        } else {
            expanded.insert(pass.id)
            if stepsByPass[pass.id] == nil {
                Task {
                    if let steps = await model.attempt({ try await model.library.syncLog(for: placeID, in: pass) }) {
                        stepsByPass[pass.id] = steps
                    }
                }
            }
        }
    }

    private func exportText() {
        Task {
            if let text = await model.attempt({ try await model.library.syncLogText(for: placeID) }) {
                exportDocument = SyncLogDocument(text: text)
                isExporting = true
            }
        }
    }
}

private struct SyncLogDocument: FileDocument {
    static var readableContentTypes: [UTType] { [.plainText] }
    var text: String

    init(text: String) { self.text = text }

    init(configuration: ReadConfiguration) throws {
        text = configuration.file.regularFileContents.flatMap { String(data: $0, encoding: .utf8) } ?? ""
    }

    func fileWrapper(configuration _: WriteConfiguration) throws -> FileWrapper {
        FileWrapper(regularFileWithContents: Data(text.utf8))
    }
}
