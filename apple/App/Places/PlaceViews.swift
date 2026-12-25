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
        case .baidu: "externaldrive.badge.icloud"
        case .alipan: "icloud.and.arrow.down"
        case .peer: "laptopcomputer.and.iphone"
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
        case .baidu: "百度网盘"
        case .alipan: "阿里云盘"
        case .peer: "另一台设备"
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
            if place.origin.isRemote {
                Button("同步设置与记录…", systemImage: "slider.horizontal.3") { model.placing = .settings(place) }
            } else {
                Button("让别的设备连这处…", systemImage: "laptopcomputer.and.iphone") { model.placing = .peerHost(place) }
            }
            Button(
                place.origin == .folder ? "重新选文件夹…" : (place.origin.takesGrant ? "改文件夹或重新登录…" : "改地址和密码…"),
                systemImage: place.origin == .folder ? "folder.badge.gearshape" : "key"
            ) { model.placing = .mend(place) }
            Button("改名", systemImage: "pencil") { model.placing = .rename(place) }
            Button("附件…", systemImage: "paperclip") { model.attachmentsPlace = place }
            if !place.isReadOnly {
                Button("导入笔记…", systemImage: "tray.and.arrow.down") { model.showsImportSheet = true }
            }
            if let site = model.serverSite(for: place.id) {
                Button("网站公开…", systemImage: "globe.asia.australia") {
                    model.serverBookPublishTarget = ServerBookPublishTarget(place: place.id, localFolder: nil)
                }
                let badge = site.waiting > 0 ? "（\(site.waiting)）" : ""
                Button("访客问题\(badge)…", systemImage: "questionmark.bubble") {
                    model.serverQuestionsPlace = place.id
                }
            }
            Button("导出成网站…", systemImage: "globe") { model.siteExportScope = .place(place.id) }
            if !place.origin.isAlwaysReadOnly {
                Toggle("只看不改", systemImage: "lock", isOn: .init { place.isReadOnly } set: { only in Task { await model.setReadOnly(only, place.id) } })
            }
        } header: {
            if let line = status.flatMap(line) { Text(line) }
        }
        Section { Button("断开", systemImage: "minus.circle", role: .destructive) { Task { await model.leave(place) } } }
    }

    /// 现在怎么样，一句话。
    private func line(_ status: PlaceStatus) -> String? {
        if let work = status.work { return "正在同步，\(work.done) / \(work.total)" }
        let unsent = status.unsent > 0 ? "还有 \(status.unsent) 个没传" : nil
        let later = status.later > 0 ? "还有 \(status.later) 个附件没取" : nil
        let parts = [status.why(), status.lastSynced.map { "上次同步：" + $0.short }, unsent, later].compactMap(\.self)
        return parts.isEmpty ? nil : parts.joined(separator: "\n")
    }

    private func sync() async {
        await model.attempt { try await model.library.refresh(place.id) }
        await model.attempt { try await model.refresh() }
    }
}

/// 来源的事，要弹窗才做得完的。
enum PlaceTask: Equatable {
    case folder
    case connect(RemoteKind)
    case connectLink(ConnectLink)
    /// 把这一处本机文件夹当成正本，让别的设备直连。
    case peerHost(Place)
    /// 重新选文件夹，或者改地址和密码、重新登录、核对新证书。
    case mend(Place)
    /// 每处来源自己的同步设置与记录。
    case settings(Place)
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
            Divider()
            ForEach(RemoteKind.allCases) { item in
                Button(item.title, systemImage: item.symbol) { model.placing = .connect(item) }
            }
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

    private struct FormItem: Identifiable {
        var kind: RemoteKind
        var link: ConnectLink?
        var place: Place?
        var id: String { "\(kind.rawValue) \(link?.urlString ?? "") \(place?.id.uuidString ?? "")" }
    }

    private struct CertMendItem: Identifiable {
        var place: Place
        var question: CertificateQuestion
        var id: String { "\(place.id.uuidString) \(question.now.fingerprint)" }
    }

    private var certMend: CertMendItem? {
        guard case let .mend(place) = task,
              let question = model.status[place.id]?.certificate
        else { return nil }
        return CertMendItem(place: place, question: question)
    }

    private var form: FormItem? {
        switch task {
        case let .connect(kind):
            FormItem(kind: kind)
        case let .connectLink(link):
            switch link {
            case .peer: FormItem(kind: .peer, link: link)
            case .webdav: FormItem(kind: .webdav, link: link)
            }
        case let .mend(place):
            if place.origin == .folder || model.status[place.id]?.certificate != nil {
                nil
            } else {
                FormItem(kind: RemoteKind.of(place.origin), place: place)
            }
        default:
            nil
        }
    }

    private var settingsPlace: Place? {
        if case let .settings(place) = task { return place }
        return nil
    }

    private var peerHostPlace: Place? {
        if case let .peerHost(place) = task { return place }
        return nil
    }

    func body(content: Content) -> some View {
        content
            .background {
                // 一层界面只认一个选文件的窗口，外面那一层已经有了。
                Color.clear.fileImporter(isPresented: shows { if case let .mend(place) = $0 { place.origin == .folder } else { $0 == .folder } }, allowedContentTypes: [.folder]) { picked in
                    Task { [mending] in await take(picked, for: mending) }
                }
            }
            .sheet(item: .init { form } set: { if $0 == nil { model.placing = nil } }) {
                ConnectSheet(initialKind: $0.kind, initialLink: $0.link, mending: $0.place)
            }
            .sheet(item: .init { certMend } set: { if $0 == nil { model.placing = nil } }) {
                CertificateSheet(question: $0.question, place: $0.place.id)
            }
            .sheet(item: .init { settingsPlace } set: { if $0 == nil { model.placing = nil } }) {
                PlaceSettingsSheet(placeID: $0.id)
            }
            .sheet(item: .init { peerHostPlace } set: { if $0 == nil { model.placing = nil } }) {
                PeerHostSheet(placeID: $0.id)
            }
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
