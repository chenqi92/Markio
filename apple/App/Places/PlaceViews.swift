import MarkioLibrary
import SwiftUI
import UniformTypeIdentifiers

extension Place {
    var symbol: String {
        switch origin {
        case .folder: "folder"
        case .webdav: "externaldrive.connected.to.line.below"
        case .s3: "cylinder.split.1x2"
        case .git: "arrow.triangle.branch"
        case .onedrive: "icloud"
        case .dropbox: "shippingbox"
        }
    }

    var kind: String {
        switch origin {
        case .folder: "文件夹"
        case .webdav: "WebDAV"
        case .s3: "S3"
        case .git: "Git"
        case let .onedrive(one): one.isChina ? "OneDrive（世纪互联）" : "OneDrive"
        case .dropbox: "Dropbox"
        }
    }
}

struct PlaceRow: View {
    let place: Place
    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin

    var body: some View {
        HStack(spacing: 11) {
            Image(systemName: place.symbol).frame(width: 18).foregroundStyle(skin.color(.ink2)).accessibilityHidden(true)
            Text(place.name).themed(.ui, 15, weight: 550).lineLimit(1)
            PlaceMark(status: model.status[place.id])
            Spacer()
            Text("\(model.docs(in: .place(place.id)).count) 篇").font(skin.digits(13)).foregroundStyle(skin.color(.ink3))
        }
        .padding(.vertical, 10)
        .contentShape(.rect)
    }
}

/// 在同步就转，没同步成就亮一下，平常什么都没有。
struct PlaceMark: View {
    let status: PlaceStatus?
    @Environment(\.skin) private var skin

    var body: some View {
        if let status {
            if let work = status.work {
                Text("\(work.done) / \(work.total)").font(skin.digits(12.5)).foregroundStyle(skin.color(.ink3)).lineLimit(1).fixedSize().accessibilityLabel("正在同步，\(work.total) 件做完了 \(work.done) 件")
            } else if status.isSyncing {
                ProgressView().controlSize(.mini).accessibilityLabel("正在同步")
            } else if let trouble = status.trouble {
                Image(systemName: "exclamationmark.circle.fill").foregroundStyle(skin.color(.need)).accessibilityLabel(trouble.message)
            }
        }
    }
}

struct PlaceMenu: View {
    let place: Place
    @Environment(AppModel.self) private var model

    var body: some View {
        let status = model.status[place.id]
        Section {
            Button("现在同步", systemImage: "arrow.triangle.2.circlepath") { Task { await sync() } }
            if !place.origin.takesGrant {
                Button(place.origin == .folder ? "重新选文件夹…" : "改地址和密码…", systemImage: place.origin == .folder ? "folder.badge.gearshape" : "key") { model.placing = .mend(place) }
            }
            Button("改名", systemImage: "pencil") { model.placing = .rename(place) }
            Toggle("只看不改", systemImage: "lock", isOn: .init { place.isReadOnly } set: { only in Task { await model.setReadOnly(only, place.id) } })
        } header: {
            if let line = status.flatMap(line) { Text(line) }
        }
        Section { Button("断开", systemImage: "minus.circle", role: .destructive) { Task { await model.leave(place) } } }
    }

    /// 现在怎么样，一句话。
    private func line(_ status: PlaceStatus) -> String? {
        if let work = status.work { return "正在同步，\(work.done) / \(work.total)" }
        let unsent = status.unsent > 0 ? "还有 \(status.unsent) 个没传" : nil
        let parts = [status.trouble?.message, status.lastSynced.map { "上次同步：" + $0.short }, unsent].compactMap(\.self)
        return parts.isEmpty ? nil : parts.joined(separator: "\n")
    }

    private func sync() async {
        await model.attempt { try await model.library.refresh(place.id) }
        await model.attempt { try await model.refresh() }
    }
}

/// 来源的事，要弹窗才做得完的。
enum PlaceTask: Equatable {
    case folder, webdav, s3
    /// 重新选文件夹，或者改地址和密码。
    case mend(Place)
    case rename(Place)
    /// 还有几个文件没传上去。
    case leave(Place, Int)
    /// 新选的文件夹里，原来的文档没找到几篇。
    case doubt(Place, URL, found: Int, known: Int)
}

/// 弹窗不能挂在菜单上：菜单一收，挂在上面的也跟着没了。所以都由 `placing` 挂在窗口上。
struct AddPlaceMenu<Label: View>: View {
    @ViewBuilder let label: Label
    @Environment(AppModel.self) private var model

    var body: some View {
        Menu {
            Button("打开文件夹", systemImage: "folder") { model.placing = .folder }
            Button("WebDAV", systemImage: "externaldrive.connected.to.line.below") { model.placing = .webdav }
            Button("S3", systemImage: "cylinder.split.1x2") { model.placing = .s3 }
        } label: { label }
        .menuIndicator(.hidden)
    }
}

private struct Placing: ViewModifier {
    @Bindable var model: AppModel
    /// 上面盖着设置那一页的时候，由那一页来弹。
    let isOn: Bool
    @State private var name = ""
    /// 正给哪个来源重新选文件夹。选好的时候 `placing` 已经清掉了。
    @State private var mending: Place?

    private var task: PlaceTask? { isOn ? model.placing : nil }

    private func shows(_ isIt: @escaping (PlaceTask) -> Bool) -> Binding<Bool> {
        .init { task.map(isIt) ?? false } set: { if !$0, let task = model.placing, isIt(task) { model.placing = nil } }
    }

    private struct Form: Identifiable {
        var isS3: Bool
        var place: Place?
        var id: String { "\(isS3) \(place?.id.uuidString ?? "")" }
    }

    private var form: Form? {
        switch task {
        case .webdav: Form(isS3: false)
        case .s3: Form(isS3: true)
        case let .mend(place):
            switch place.origin {
            case .folder: nil
            case .webdav: Form(isS3: false, place: place)
            case .s3: Form(isS3: true, place: place)
            // 连接页还没有，菜单上也先不给。
            case .git, .onedrive, .dropbox: nil
            }
        default: nil
        }
    }

    func body(content: Content) -> some View {
        content
            .background {
                // 一层界面只认一个选文件的窗口，外面那一层已经有了。
                Color.clear.fileImporter(isPresented: shows { if case let .mend(place) = $0 { place.origin == .folder } else { $0 == .folder } }, allowedContentTypes: [.folder]) { picked in
                    Task { [mending] in await take(picked, for: mending) }
                }
            }
            .sheet(item: .init { form } set: { if $0 == nil { model.placing = nil } }) { RemoteForm(isS3: $0.isS3, mending: $0.place) }
            .alert("改名", isPresented: shows { if case .rename = $0 { true } else { false } }, presenting: task) { task in
                if case let .rename(place) = task {
                    TextField("名字", text: $name)
                    Button("取消", role: .cancel) {}
                    Button("改名") { finish { try await model.library.rename(place: place.id, to: name) } }
                }
            }
            .alert(leaving, isPresented: shows { if case .leave = $0 { true } else { false } }, presenting: task) { task in
                if case let .leave(place, _) = task {
                    Button("取消", role: .cancel) {}
                    Button("断开", role: .destructive) { Task { await model.leave(place, asking: false) } }
                }
            } message: { task in
                if case let .leave(_, unsent) = task { Text("有 \(unsent) 个文件还没传上去，断开后只留在这台设备里。") }
            }
            .alert(doubt, isPresented: shows { if case .doubt = $0 { true } else { false } }, presenting: task) { task in
                if case let .doubt(place, url, _, _) = task {
                    Button("取消", role: .cancel) {}
                    Button("就用这个") { finish { try await model.library.relocate(place.id, to: url) } }
                }
            }
            .onChange(of: task) {
                switch task {
                case let .rename(place): name = place.name
                case let .mend(place): mending = place
                case .folder: mending = nil
                default: break
                }
            }
    }

    private var leaving: String { if case let .leave(place, _) = task { "断开“\(place.name)”？" } else { "" } }
    private var doubt: String {
        guard case let .doubt(_, _, found, known) = task else { return "" }
        return "这里只找得到 \(known) 篇里的 \(found) 篇，还用这个文件夹吗？"
    }

    private func finish(_ work: @escaping () async throws -> Void) {
        Task {
            await model.attempt(work)
            await model.attempt { try await model.refresh() }
        }
    }

    /// 选好了文件夹。换位置的先看一眼是不是原来那些文档，免得选错。
    private func take(_ picked: Result<URL, any Error>, for place: Place?) async {
        await model.attempt {
            let url = try picked.get()
            guard let place else { return _ = try await model.library.addFolder(url, name: nil) }
            let (found, known) = try await model.library.overlap(place.id, with: url)
            if found * 2 < known { return model.placing = .doubt(place, url, found: found, known: known) }
            try await model.library.relocate(place.id, to: url)
        }
        await model.attempt { try await model.refresh() }
    }
}

extension View {
    func placing(_ model: AppModel, isOn: Bool = true) -> some View { modifier(Placing(model: model, isOn: isOn)) }
}

/// 连一个 WebDAV 或者 S3，或者给连着的换地址、换密码。连得上才算数，连不上就说清楚差在哪里。
struct RemoteForm: View {
    let isS3: Bool
    var mending: Place?
    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin
    @Environment(\.dismiss) private var dismiss
    @State private var name = ""
    @State private var address = ""
    @State private var user = ""
    @State private var secret = ""
    @State private var region = "us-east-1"
    @State private var bucket = ""
    @State private var prefix = ""
    @State private var trouble: String?
    @State private var trying: Task<Void, Never>?

    var body: some View {
        NavigationStack {
            Form {
                Group {
                    Section {
                        if mending == nil { TextField("名字", text: $name) }
                        TextField(isS3 ? "服务地址" : "地址，如 https://nas.local/dav/笔记", text: $address).plainInput(isAddress: true)
                    }
                    Section {
                        if isS3 {
                            TextField("桶", text: $bucket).plainInput()
                            TextField("文件夹（可不填）", text: $prefix).plainInput()
                            TextField("区域", text: $region).plainInput()
                        }
                        TextField(isS3 ? "Access Key" : "用户名", text: $user).plainInput()
                        SecureField((isS3 ? "Secret Key" : "密码") + (keepsSecret ? "（空着就不改）" : ""), text: $secret)
                    }
                    if isPlain { Label("这个地址没有加密，密码会被同一网络里的人看到", systemImage: "lock.open") }
                    if let trouble { Label(trouble, systemImage: "exclamationmark.triangle").foregroundStyle(skin.color(.bad)) }
                }
                .listRowBackground(skin.color(.page))
            }
            .formStyle(.grouped)
            .listPaper(skin)
            .disabled(trying != nil)
            .navigationTitle(mending?.name ?? (isS3 ? "S3" : "WebDAV"))
            #if os(iOS)
            .navigationBarTitleDisplayMode(.inline)
            #endif
            .toolbar {
                ToolbarItem(placement: .cancellationAction) {
                    Button("取消", role: .cancel) { trying?.cancel(); dismiss() }
                }
                ToolbarItem(placement: .confirmationAction) {
                    if trying != nil { ProgressView() } else { Button("连接") { connect() }.disabled(origin == nil || secret.isEmpty && !keepsSecret) }
                }
            }
        }
        .onAppear(perform: fill)
        #if os(macOS)
        .frame(width: 460, height: 420)
        #endif
    }

    /// 原来填的都摆上，只有密码空着。
    private func fill() {
        guard address.isEmpty else { return }
        switch mending?.origin {
        case let .webdav(url, name): (address, user) = (url.absoluteString.removingPercentEncoding ?? url.absoluteString, name)
        case let .s3(url, area, box, folder, key): (address, region, bucket, prefix, user) = (url.absoluteString, area, box, folder, key)
        default: break
        }
    }

    private var url: URL? {
        let text = address.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !text.isEmpty else { return nil }
        let url = URL(string: text.contains("://") ? text : "https://" + text)
        return url?.host() == nil ? nil : url
    }

    private var isPlain: Bool { url?.scheme == "http" }

    /// 存着的那个还能用。没存着，或者已经知道不对，就得重新填。
    private var keepsSecret: Bool { mending.map { model.status[$0.id]?.trouble?.code != .badCredentials } ?? false }

    private var origin: Place.Origin? {
        guard let url, !user.isEmpty else { return nil }
        guard isS3 else { return .webdav(address: url, user: user) }
        return bucket.isEmpty ? nil : .s3(endpoint: url, region: region, bucket: bucket, prefix: prefix, keyID: user)
    }

    private func connect() {
        guard let origin else { return }
        trouble = nil
        trying = Task {
            do {
                if let mending {
                    try await model.library.reconnect(mending.id, origin: origin, secret: secret.isEmpty ? nil : secret)
                } else {
                    let label = name.isEmpty ? (isS3 ? bucket : url?.host() ?? "WebDAV") : name
                    _ = try await model.library.addRemote(name: label, origin: origin, secret: secret)
                }
                await model.attempt { try await model.refresh() }
                dismiss()
            } catch is CancellationError {
            } catch {
                trouble = error.localizedDescription
            }
            trying = nil
        }
    }
}

private extension View {
    /// 填地址、用户名这些，别自作主张改大小写。
    func plainInput(isAddress: Bool = false) -> some View {
        #if os(iOS)
        textInputAutocapitalization(.never).autocorrectionDisabled().keyboardType(isAddress ? .URL : .asciiCapable)
        #else
        autocorrectionDisabled()
        #endif
    }
}

/// 对面一下少了一大批，删不删由人定。
struct HeldRow: View {
    let place: Place
    @Environment(AppModel.self) private var model
    @State private var isAsking = false

    var body: some View {
        let held = model.status[place.id]?.held ?? []
        NeedRow(symbol: "tray.and.arrow.down", title: "“\(place.name)”少了 \(held.count) 篇，是你删的吗？") { isAsking = true }
            .confirmationDialog("“\(place.name)”少了 \(held.count) 篇", isPresented: $isAsking, titleVisibility: .visible) {
                Button("不是，补回来") { answer(false) }
                Button("是我删的", role: .destructive) { answer(true) }
            } message: {
                Text(held.prefix(6).joined(separator: "\n") + (held.count > 6 ? "\n……" : ""))
            }
    }

    private func answer(_ isGone: Bool) {
        Task { await model.attempt { try await model.library.answerHeld(place.id, reallyGone: isGone) } }
    }
}

/// 两边都改过、合不到一起的一篇：看一看，留哪一份。
struct ClashScreen: View {
    let copy: DocCard
    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin
    @Environment(\.dismiss) private var dismiss
    @State private var texts: (original: String, copy: String)?
    @State private var showsCopy = false
    @State private var width: CGFloat = 0

    var body: some View {
        NavigationStack {
            Group {
                if width >= 620 {
                    HStack(spacing: 0) {
                        sheet("原来的", texts?.original, texts?.copy)
                        skin.color(.line).frame(width: 1)
                        sheet("另一份", texts?.copy, texts?.original)
                    }
                } else {
                    VStack(spacing: 0) {
                        Picker("看哪一份", selection: $showsCopy) {
                            Text("原来的").tag(false)
                            Text("另一份").tag(true)
                        }
                        .pickerStyle(.segmented).labelsHidden().padding()
                        if showsCopy { sheet(nil, texts?.copy, texts?.original) } else { sheet(nil, texts?.original, texts?.copy) }
                    }
                }
            }
            .frame(maxWidth: .infinity, maxHeight: .infinity)
            .onGeometryChange(for: CGFloat.self) { $0.size.width } action: { width = $0 }
            .background(skin.color(.page))
            .navigationTitle(model.clashName(copy))
            #if os(iOS)
            .navigationBarTitleDisplayMode(.inline)
            #endif
            .toolbar {
                ToolbarItem(placement: .cancellationAction) { Button("以后再说") { dismiss() } }
                ToolbarItem(placement: .confirmationAction) {
                    Menu("留哪一份") {
                        Button("留原来的") { settle(keepCopy: false) }
                        Button("留另一份") { settle(keepCopy: true) }
                    }
                }
            }
        }
        .task {
            guard let original = copy.original else { return }
            await model.attempt {
                texts = try await (model.library.open(original).text, model.library.open(copy.id).text)
            }
        }
        #if os(macOS)
        .frame(width: 860, height: 600)
        #endif
    }

    private func sheet(_ title: String?, _ text: String?, _ other: String?) -> some View {
        ScrollView {
            VStack(alignment: .leading, spacing: 14) {
                if let title { Text(title).themed(.ui, 13, weight: 550, .ink2) }
                if let text, let other { Compared(text: text, other: other) }
            }
            .frame(maxWidth: .infinity, alignment: .leading)
            .padding(22)
        }
    }

    private func settle(keepCopy: Bool) {
        Task {
            await model.attempt { try await model.library.settle(copy: copy.id, keepCopy: keepCopy) }
            await model.attempt { try await model.refresh() }
            dismiss()
        }
    }
}
