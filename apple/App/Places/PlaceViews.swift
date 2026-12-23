import MarkioLibrary
import SwiftUI
import UniformTypeIdentifiers

extension Place {
    var symbol: String {
        switch origin {
        case .folder: "folder"
        case .webdav: "externaldrive.connected.to.line.below"
        case .s3: "cylinder.split.1x2"
        }
    }

    var kind: String {
        switch origin {
        case .folder: "文件夹"
        case .webdav: "WebDAV"
        case .s3: "S3"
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
            if status.isSyncing {
                ProgressView().controlSize(.mini).accessibilityLabel("正在同步")
            } else if let trouble = status.trouble {
                Image(systemName: "exclamationmark.circle.fill").foregroundStyle(skin.color(.need)).accessibilityLabel(trouble)
            }
        }
    }
}

struct PlaceMenu: View {
    let place: Place
    @Environment(AppModel.self) private var model

    var body: some View {
        if let trouble = model.status[place.id]?.trouble { Text(trouble) }
        Button("现在同步", systemImage: "arrow.triangle.2.circlepath") { run { try await model.library.refresh(place.id) } }
        Toggle("只看不改", systemImage: "lock", isOn: .init { place.isReadOnly } set: { only in
            run { try await model.library.setReadOnly(only, place: place.id) }
        })
        Divider()
        Button("断开", systemImage: "minus.circle", role: .destructive) { run { try await model.library.remove(place: place.id) } }
    }

    private func run(_ work: @escaping () async throws -> Void) {
        Task {
            await model.attempt(work)
            await model.attempt { try await model.refresh() }
        }
    }
}

/// 要添加哪一种来源。
enum AddingPlace: String, Identifiable { case folder, webdav, s3; var id: Self { self } }

/// 弹窗不能挂在菜单上：菜单一收，挂在上面的也跟着没了。用的地方要自己加 `addingPlace`。
struct AddPlaceMenu<Label: View>: View {
    @Binding var adding: AddingPlace?
    @ViewBuilder let label: Label

    var body: some View {
        Menu {
            Button("打开文件夹", systemImage: "folder") { adding = .folder }
            Button("WebDAV", systemImage: "externaldrive.connected.to.line.below") { adding = .webdav }
            Button("S3", systemImage: "cylinder.split.1x2") { adding = .s3 }
        } label: { label }
        .menuIndicator(.hidden)
    }
}

private struct PlaceAdder: ViewModifier {
    @Binding var adding: AddingPlace?
    @Environment(AppModel.self) private var model

    func body(content: Content) -> some View {
        content
            .fileImporter(isPresented: .init { adding == .folder } set: { if !$0, adding == .folder { adding = nil } }, allowedContentTypes: [.folder]) { picked in
                Task {
                    await model.attempt { _ = try await model.library.addFolder(picked.get(), name: nil) }
                    await model.attempt { try await model.refresh() }
                }
            }
            .sheet(item: .init { adding == .folder ? nil : adding } set: { if $0 == nil { adding = nil } }) { RemoteForm(isS3: $0 == .s3) }
    }
}

extension View {
    func addingPlace(_ adding: Binding<AddingPlace?>) -> some View { modifier(PlaceAdder(adding: adding)) }
}

/// 连一个 WebDAV 或者 S3。连得上才加进来，连不上就说清楚差在哪里。
struct RemoteForm: View {
    let isS3: Bool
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
                        TextField("名字", text: $name)
                        TextField(isS3 ? "服务地址" : "地址，如 https://nas.local/dav/笔记", text: $address).plainInput(isAddress: true)
                    }
                    Section {
                        if isS3 {
                            TextField("桶", text: $bucket).plainInput()
                            TextField("文件夹（可不填）", text: $prefix).plainInput()
                            TextField("区域", text: $region).plainInput()
                        }
                        TextField(isS3 ? "Access Key" : "用户名", text: $user).plainInput()
                        SecureField(isS3 ? "Secret Key" : "密码", text: $secret)
                    }
                    if isPlain { Label("这个地址没有加密，密码会被同一网络里的人看到", systemImage: "lock.open") }
                    if let trouble { Label(trouble, systemImage: "exclamationmark.triangle").foregroundStyle(skin.color(.bad)) }
                }
                .listRowBackground(skin.color(.page))
            }
            .formStyle(.grouped)
            .listPaper(skin)
            .disabled(trying != nil)
            .navigationTitle(isS3 ? "S3" : "WebDAV")
            #if os(iOS)
            .navigationBarTitleDisplayMode(.inline)
            #endif
            .toolbar {
                ToolbarItem(placement: .cancellationAction) {
                    Button("取消", role: .cancel) { trying?.cancel(); dismiss() }
                }
                ToolbarItem(placement: .confirmationAction) {
                    if trying != nil { ProgressView() } else { Button("连接") { connect() }.disabled(origin == nil || secret.isEmpty) }
                }
            }
        }
        #if os(macOS)
        .frame(width: 460, height: 420)
        #endif
    }

    private var url: URL? {
        let text = address.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !text.isEmpty else { return nil }
        let url = URL(string: text.contains("://") ? text : "https://" + text)
        return url?.host() == nil ? nil : url
    }

    private var isPlain: Bool { url?.scheme == "http" }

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
                let label = name.isEmpty ? (isS3 ? bucket : url?.host() ?? "WebDAV") : name
                _ = try await model.library.addRemote(name: label, origin: origin, secret: secret)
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
