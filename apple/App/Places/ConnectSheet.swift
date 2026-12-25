#if canImport(AuthenticationServices)
import AuthenticationServices
#endif
import MarkioLibrary
import SwiftUI

#if os(macOS)
import AppKit
#else
import UIKit
#endif

/// 连哪种远端来源。
enum RemoteKind: String, CaseIterable, Identifiable, Equatable {
    case peer
    case git
    case onedrive
    case dropbox
    case baidu
    case alipan
    case webdav
    case s3

    var id: String { rawValue }

    var title: String {
        switch self {
        case .peer: "另一台设备"
        case .git: "Git"
        case .onedrive: "OneDrive"
        case .dropbox: "Dropbox"
        case .baidu: "百度网盘"
        case .alipan: "阿里云盘"
        case .webdav: "WebDAV"
        case .s3: "S3"
        }
    }

    var symbol: String {
        switch self {
        case .peer: "laptopcomputer.and.iphone"
        case .git: "arrow.triangle.branch"
        case .onedrive: "icloud"
        case .dropbox: "shippingbox"
        case .baidu: "externaldrive.badge.icloud"
        case .alipan: "icloud.and.arrow.down"
        case .webdav: "externaldrive.connected.to.line.below"
        case .s3: "cylinder.split.1x2"
        }
    }

    static func of(_ origin: Place.Origin) -> RemoteKind {
        switch origin {
        case .peer: .peer
        case .git: .git
        case .onedrive: .onedrive
        case .dropbox: .dropbox
        case .baidu: .baidu
        case .alipan: .alipan
        case .s3: .s3
        case .webdav, .folder: .webdav
        }
    }
}

/// 统一的连接页与改地址/重新登录页：一排图标加名字，粘地址自动认，连好可一层一层点着挑文件夹。
struct ConnectSheet: View {
    var initialKind: RemoteKind = .webdav
    var initialLink: ConnectLink?
    var mending: Place?

    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin
    @Environment(\.dismiss) private var dismiss
    @Environment(\.openURL) private var openURL

    @State private var kind: RemoteKind = .webdav
    @State private var name = ""

    // Git
    @State private var gitAddress = ""
    @State private var gitBranch = ""
    @State private var gitFolder = ""
    @State private var gitAuthor = ""
    @State private var gitMail = ""
    @State private var usesGitToken = false
    @State private var surveyedRepo: GitRepo?

    // OneDrive / Dropbox / OAuth
    @State private var isChina = false
    @State private var customApp = ""
    @State private var grantSecret = ""
    @State private var deviceCode: DeviceCode?
    @State private var cloudOrigin: Place.Origin?
    @State private var cloudFolderLabel = ""

    // WebDAV / S3 / 设备直连
    @State private var davKind: DavKind = DavKind.all[0]
    @State private var address = ""
    @State private var user = ""
    @State private var secret = ""
    @State private var region = "us-east-1"
    @State private var bucket = ""
    @State private var prefix = ""
    @State private var peerHost = ""
    @State private var peerExpectedSpki = ""
    @State private var peerTicket = ""
    @State private var pairingSession: PeerPairingSession?
    @State private var isWaitingPeerConfirm = false
    @State private var usesReadOnlyToken = false
    #if os(iOS)
    @State private var isScanningQR = false
    #endif

    // 挑文件夹、自签证书、换地址确认
    @State private var browsingRoot: Place.Origin?
    @State private var certificate: CertificateQuestion?
    @State private var retryAfterTrust: (() -> Void)?
    @State private var doubtfulOrigin: (origin: Place.Origin, secret: String?, like: Likeness)?
    @State private var trouble: String?
    @State private var working: Task<Void, Never>?
    @State private var filled = false

    var body: some View {
        NavigationStack {
            Form {
                Group {
                    if mending == nil {
                        Section {
                            providerRow
                        }
                        Section {
                            HStack {
                                TextField("名字（可不填）", text: $name)
                                #if os(iOS)
                                Button {
                                    isScanningQR = true
                                } label: {
                                    Label("扫码", systemImage: "qrcode.viewfinder")
                                }
                                .buttonStyle(.borderless)
                                #endif
                                Button("粘贴连接码") { pasteConnectLink() }
                                    .buttonStyle(.borderless)
                            }
                        }
                    }

                    switch kind {
                    case .peer: peerSections
                    case .git: gitSections
                    case .onedrive, .dropbox, .baidu, .alipan: driveSections
                    case .webdav: webdavSections
                    case .s3: s3Sections
                    }

                    if isPlainHTTP {
                        Label("这个地址没有加密，密码会被同一网络里的人看到", systemImage: "lock.open")
                            .foregroundStyle(skin.color(.need))
                    }
                    if let trouble {
                        Label(trouble, systemImage: "exclamationmark.triangle")
                            .foregroundStyle(skin.color(.bad))
                    }
                }
                .listRowBackground(skin.color(.page))
            }
            .formStyle(.grouped)
            .listPaper(skin)
            .disabled(working != nil && deviceCode == nil)
            .navigationTitle(mending?.name ?? kind.title)
            #if os(iOS)
            .navigationBarTitleDisplayMode(.inline)
            #endif
            .toolbar {
                ToolbarItem(placement: .cancellationAction) {
                    Button("取消", role: .cancel) {
                        working?.cancel()
                        dismiss()
                    }
                }
                ToolbarItem(placement: .confirmationAction) {
                    if working != nil, deviceCode == nil {
                        ProgressView()
                    } else if kind != .peer || mending != nil {
                        Button(mending == nil ? "连接" : "保存") { connect() }
                            .disabled(!canConnect || working != nil)
                    }
                }
            }
            #if os(iOS)
            .sheet(isPresented: $isScanningQR) {
                QrScannerSheet { scanned in applyConnectText(scanned) }
            }
            #endif
            .sheet(item: .init(
                get: { browsingRoot.map { BrowsingTarget(origin: $0) } },
                set: { if $0 == nil { browsingRoot = nil } }
            )) { target in
                CloudFolderSheet(
                    root: target.origin,
                    place: keepsExistingGrantOrSecret ? mending?.id : nil,
                    secret: activeSecret ?? "",
                    onPick: applyPickedFolder
                )
            }
            .sheet(item: .init(
                get: { certificate.map { CertificateItem(question: $0) } },
                set: { if $0 == nil { certificate = nil } }
            )) { item in
                CertificateSheet(question: item.question, place: mending?.id) {
                    let resume = retryAfterTrust
                    retryAfterTrust = nil
                    resume?()
                }
            }
            .alert(
                doubtfulTitle,
                isPresented: .init(get: { doubtfulOrigin != nil }, set: { if !$0 { doubtfulOrigin = nil } }),
                presenting: doubtfulOrigin
            ) { pending in
                Button("取消", role: .cancel) { doubtfulOrigin = nil }
                Button("换过去") {
                    doubtfulOrigin = nil
                    performReconnect(origin: pending.origin, secret: pending.secret)
                }
            }
        }
        .onAppear(perform: fillOnce)
        #if os(macOS)
        .frame(width: 500, height: 520)
        #endif
    }

    // MARK: - 选哪一家（一排图标加名字，不写副标题）

    private var providerRow: some View {
        LazyVGrid(columns: [GridItem(.adaptive(minimum: 84), spacing: 8)], spacing: 8) {
            ForEach(RemoteKind.allCases) { item in
                let isSelected = kind == item
                Button {
                    if kind != item {
                        kind = item
                        trouble = nil
                        deviceCode = nil
                        pairingSession = nil
                    }
                } label: {
                    VStack(spacing: 6) {
                        Image(systemName: item.symbol)
                            .font(.system(size: 17, weight: .medium))
                            .frame(height: 21)
                        Text(item.title)
                            .themed(.ui, 11.5, weight: isSelected ? 600 : 450, isSelected ? .accent : .ink2)
                            .lineLimit(1)
                    }
                    .frame(maxWidth: .infinity)
                    .padding(.vertical, 8)
                    .background(skin.color(isSelected ? .wash : .page), in: .rect(cornerRadius: skin.shape.radius))
                    .overlay {
                        RoundedRectangle(cornerRadius: skin.shape.radius)
                            .strokeBorder(skin.color(isSelected ? .accent : .line), lineWidth: isSelected ? 1.5 : 1)
                    }
                    .foregroundStyle(skin.color(isSelected ? .accent : .ink2))
                }
                .buttonStyle(.plain)
                .accessibilityAddTraits(isSelected ? .isSelected : [])
            }
        }
        .padding(.vertical, 2)
    }

    // MARK: - 另一台设备（双向 TLS + 六位数字核对）

    @ViewBuilder private var peerSections: some View {
        Section {
            TextField("地址与端口，如 192.168.1.18:48721", text: $peerHost)
                .plainSheetInput(isAddress: true)
                .onChange(of: peerHost) {
                    if let parsed = ConnectLink.parse(peerHost) {
                        applyConnectLink(parsed)
                    }
                }
        }

        if mending == nil {
            Section {
                if let session = pairingSession {
                    VStack(alignment: .leading, spacing: 12) {
                        Text(PeerSAS.grouped(session.code))
                            .themed(.mono, 26, weight: 700, .accent)
                            .textSelection(.enabled)
                        if isWaitingPeerConfirm {
                            HStack(spacing: 8) {
                                ProgressView().controlSize(.small)
                                Text("等对面点“两边数字一样”…").themed(.ui, 13.5, .ink2)
                            }
                        } else {
                            HStack(spacing: 12) {
                                Button("两边数字一样") { confirmPeer(session, matched: true) }
                                    .buttonStyle(.borderedProminent)
                                Button("不一样", role: .destructive) { confirmPeer(session, matched: false) }
                                    .buttonStyle(.bordered)
                            }
                        }
                    }
                    .padding(.vertical, 4)
                } else {
                    Button("发起配对") { startPeerPairing() }
                        .disabled(!ConnectLink.isValidHostPort(peerHost.trimmingCharacters(in: .whitespacesAndNewlines)) || working != nil)
                }
            }
        }
    }

    // MARK: - Git

    private var detectedGitHost: GitHost? { GitHost.of(gitAddress) }

    private var gitService: Service? {
        guard !usesGitToken else { return nil }
        return detectedGitHost?.login
    }

    @ViewBuilder private var gitSections: some View {
        Section {
            HStack {
                TextField("仓库地址", text: $gitAddress)
                    .plainSheetInput(isAddress: true)
                    .onChange(of: gitAddress) {
                        surveyedRepo = nil
                    }
                if let host = detectedGitHost {
                    Text(host.name).themed(.ui, 12.5, weight: 550, .ink2)
                }
            }
        }

        if let service = gitService {
            Section {
                Picker("验证", selection: $usesGitToken) {
                    Text("登录").tag(false)
                    Text("令牌").tag(true)
                }
                .pickerStyle(.segmented)
                oauthControls(service: service)
            }
        } else {
            Section {
                if detectedGitHost?.login != nil {
                    Picker("验证", selection: $usesGitToken) {
                        Text("登录").tag(false)
                        Text("令牌").tag(true)
                    }
                    .pickerStyle(.segmented)
                }
                if detectedGitHost?.needsUser == true || detectedGitHost?.id == "own" {
                    TextField("用户名", text: $user).plainSheetInput()
                }
                HStack {
                    SecureField("令牌" + (keepsSecret ? "（空着就不改）" : ""), text: $secret)
                    if let page = detectedGitHost?.tokenPage {
                        Button { openURL(page) } label: {
                            Image(systemName: "arrow.up.right.square")
                        }
                        .buttonStyle(.borderless)
                        .help("新建令牌")
                        .accessibilityLabel("新建令牌")
                    }
                }
            }
        }

        Section {
            if let repo = surveyedRepo {
                if !repo.branches.isEmpty {
                    Picker("分支", selection: $gitBranch) {
                        ForEach(repo.branches, id: \.self) { Text($0).tag($0) }
                    }
                } else {
                    TextField("分支", text: $gitBranch).plainSheetInput()
                }
                if let folders = repo.folders, !folders.isEmpty {
                    Picker("文件夹", selection: $gitFolder) {
                        Text("整个仓库").tag("")
                        ForEach(folders, id: \.self) { Text($0).tag($0) }
                    }
                } else {
                    folderRow(
                        label: gitFolder.isEmpty ? "整个仓库" : gitFolder,
                        canBrowse: canProbeCurrent
                    ) {
                        browsingRoot = .git(Place.Git(repo.origin.address, branch: gitBranch, folder: "", user: user, author: gitAuthor, mail: gitMail))
                    }
                }
            } else {
                Button("查看分支和文件夹") { surveyGit() }
                    .disabled(detectedGitHost == nil || (!hasGitAuth && !keepsSecret))
                TextField("分支（空着用默认）", text: $gitBranch).plainSheetInput()
                TextField("文件夹（空着同步整个仓库）", text: $gitFolder).plainSheetInput()
            }
        }

        Section {
            TextField("提交名字（可不填）", text: $gitAuthor)
            TextField("提交邮箱（可不填）", text: $gitMail).plainSheetInput()
        }
    }

    // MARK: - OneDrive & Dropbox

    private var driveService: Service? {
        switch kind {
        case .onedrive: isChina ? Services.china : Services.find("onedrive")
        case .dropbox: Services.find("dropbox")
        case .baidu: Services.find("baidu")
        case .alipan: Services.find("alipan")
        default: nil
        }
    }

    @ViewBuilder private var driveSections: some View {
        Section {
            if kind == .onedrive {
                Toggle("世纪互联", isOn: $isChina)
                    .onChange(of: isChina) {
                        grantSecret = ""
                        cloudOrigin = nil
                        cloudFolderLabel = ""
                    }
            }
            if kind == .baidu || kind == .alipan {
                Label("只收不发", systemImage: "arrow.down.doc")
                    .foregroundStyle(skin.color(.ink2))
                Toggle("直接填访问令牌", isOn: $usesReadOnlyToken)
            }
            if (kind == .baidu || kind == .alipan) && usesReadOnlyToken {
                SecureField("访问令牌" + (keepsSecret ? "（空着就不改）" : ""), text: $secret)
            } else if let service = driveService {
                oauthControls(service: service)
            }
        }

        if activeSecret != nil || keepsSecret {
            Section {
                folderRow(
                    label: cloudFolderLabel.isEmpty ? "整个网盘" : cloudFolderLabel,
                    canBrowse: true
                ) {
                    browsingRoot = defaultDriveRoot
                }
            }
        }
    }

    @ViewBuilder private func oauthControls(service: Service) -> some View {
        if service.app.isEmpty {
            HStack {
                TextField("应用编号", text: $customApp).plainSheetInput()
                Button { openURL(service.register) } label: {
                    Image(systemName: "arrow.up.right.square")
                }
                .buttonStyle(.borderless)
                .help("去登记")
                .accessibilityLabel("去登记")
            }
        }

        if let code = deviceCode {
            VStack(alignment: .leading, spacing: 10) {
                Text(code.words)
                    .themed(.mono, 20, weight: 700, .accent)
                    .textSelection(.enabled)
                HStack(spacing: 12) {
                    Button("复制并打开网页") {
                        copyText(code.words)
                        openURL(code.page)
                    }
                    Spacer()
                    ProgressView().controlSize(.small)
                    Button("取消") {
                        working?.cancel()
                        working = nil
                        deviceCode = nil
                    }
                }
            }
            .padding(.vertical, 4)
        } else {
            HStack {
                Button(grantSecret.isEmpty ? "登录 \(service.name)" : "重新登录") {
                    startSignIn(service: service)
                }
                .disabled(service.app.isEmpty && customApp.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty)
                Spacer()
                if !grantSecret.isEmpty {
                    Image(systemName: "checkmark.circle.fill")
                        .foregroundStyle(skin.color(.ok))
                        .accessibilityLabel("已登录")
                }
            }
        }
    }

    // MARK: - WebDAV

    @ViewBuilder private var webdavSections: some View {
        Section {
            Picker("种类", selection: $davKind) {
                ForEach(DavKind.all) { item in
                    Text(item.name).tag(item)
                }
            }
            if davKind.fixed == nil {
                TextField(davKind.id == "other" ? "地址" : "主机或地址", text: $address)
                    .plainSheetInput(isAddress: true)
            }
        }
        Section {
            TextField("用户名", text: $user).plainSheetInput()
            HStack {
                SecureField("密码" + (keepsSecret ? "（空着就不改）" : ""), text: $secret)
                if let page = davKind.passwordPage {
                    Button { openURL(page) } label: {
                        Image(systemName: "arrow.up.right.square")
                    }
                    .buttonStyle(.borderless)
                    .help("应用密码")
                    .accessibilityLabel("应用密码")
                }
            }
            if let base = resolvedWebDAVOrigin {
                Button("挑文件夹…") { browsingRoot = base }
                    .disabled(secret.isEmpty && !keepsSecret)
            }
        }
    }

    // MARK: - S3

    @ViewBuilder private var s3Sections: some View {
        Section {
            TextField("服务地址", text: $address).plainSheetInput(isAddress: true)
            TextField("桶", text: $bucket).plainSheetInput()
            HStack {
                TextField("文件夹（可不填）", text: $prefix).plainSheetInput()
                if let base = resolvedS3RootOrigin {
                    Button("挑…") { browsingRoot = base }
                        .disabled(secret.isEmpty && !keepsSecret)
                }
            }
            TextField("区域", text: $region).plainSheetInput()
        }
        Section {
            TextField("Access Key", text: $user).plainSheetInput()
            SecureField("Secret Key" + (keepsSecret ? "（空着就不改）" : ""), text: $secret)
        }
    }

    private func folderRow(label: String, canBrowse: Bool, action: @escaping () -> Void) -> some View {
        HStack {
            Text("文件夹")
            Spacer()
            Text(label).themed(.ui, 14, .ink2).lineLimit(1)
            Button("挑…", action: action).disabled(!canBrowse)
        }
    }

    // MARK: - 组装与动作

    private var keepsSecret: Bool {
        guard let mending else { return false }
        let sameFamily = RemoteKind.of(mending.origin) == kind
        return sameFamily && model.status[mending.id]?.trouble?.code != .badCredentials
    }

    private var keepsExistingGrantOrSecret: Bool {
        keepsSecret && (activeSecret ?? "").isEmpty
    }

    private var hasGitAuth: Bool {
        if gitService != nil { return !grantSecret.isEmpty }
        if detectedGitHost?.needsUser == true && user.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty { return false }
        return !secret.isEmpty
    }

    private var activeSecret: String? {
        switch kind {
        case .peer:
            ""
        case .onedrive, .dropbox:
            grantSecret.isEmpty ? nil : grantSecret
        case .baidu, .alipan:
            if usesReadOnlyToken {
                secret.isEmpty ? nil : secret
            } else {
                grantSecret.isEmpty ? nil : grantSecret
            }
        case .git:
            if gitService != nil {
                grantSecret.isEmpty ? nil : grantSecret
            } else {
                secret.isEmpty ? nil : secret
            }
        case .webdav, .s3:
            secret.isEmpty ? nil : secret
        }
    }

    private var defaultDriveRoot: Place.Origin {
        switch kind {
        case .onedrive: .onedrive(Place.OneDrive(isChina: isChina))
        case .baidu: .baidu(Place.Baidu())
        case .alipan: .alipan(Place.Alipan())
        default: .dropbox(Place.Dropbox())
        }
    }

    private var resolvedWebDAVURL: URL? {
        guard let completed = try? davKind.address(address, user: user) else { return nil }
        return URL(string: completed)
    }

    private var resolvedWebDAVOrigin: Place.Origin? {
        let trimmedUser = user.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmedUser.isEmpty, let url = resolvedWebDAVURL else { return nil }
        return .webdav(address: url, user: trimmedUser)
    }

    private var s3URL: URL? {
        let text = address.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !text.isEmpty else { return nil }
        let url = URL(string: text.contains("://") ? text : "https://" + text)
        return url?.host() == nil ? nil : url
    }

    private var resolvedS3RootOrigin: Place.Origin? {
        let trimmedUser = user.trimmingCharacters(in: .whitespacesAndNewlines)
        let trimmedBucket = bucket.trimmingCharacters(in: .whitespacesAndNewlines)
        guard let url = s3URL, !trimmedUser.isEmpty, !trimmedBucket.isEmpty else { return nil }
        return .s3(endpoint: url, region: region.trimmingCharacters(in: .whitespacesAndNewlines), bucket: trimmedBucket, prefix: "", keyID: trimmedUser)
    }

    private var currentOrigin: Place.Origin? {
        switch kind {
        case .peer:
            let clean = peerHost.trimmingCharacters(in: .whitespacesAndNewlines)
            guard ConnectLink.isValidHostPort(clean),
                  let existing = mending,
                  case let .peer(oldPeer) = existing.origin,
                  let davURL = URL(string: "https://\(clean)/dav/")
            else { return nil }
            return .peer(Place.Peer(address: davURL, spki: oldPeer.spki, device: oldPeer.device))
        case .git:
            guard detectedGitHost != nil else { return nil }
            let addr = surveyedRepo?.origin.address ?? gitAddress.trimmingCharacters(in: .whitespacesAndNewlines)
            return .git(Place.Git(
                addr,
                branch: gitBranch.trimmingCharacters(in: .whitespacesAndNewlines),
                folder: gitFolder.trimmingCharacters(in: .whitespacesAndNewlines).trimmingCharacters(in: CharacterSet(charactersIn: "/")),
                user: user.trimmingCharacters(in: .whitespacesAndNewlines),
                author: gitAuthor.trimmingCharacters(in: .whitespacesAndNewlines),
                mail: gitMail.trimmingCharacters(in: .whitespacesAndNewlines)
            ))
        case .onedrive, .dropbox, .baidu, .alipan:
            return cloudOrigin ?? defaultDriveRoot
        case .webdav:
            return resolvedWebDAVOrigin
        case .s3:
            let trimmedUser = user.trimmingCharacters(in: .whitespacesAndNewlines)
            let trimmedBucket = bucket.trimmingCharacters(in: .whitespacesAndNewlines)
            guard let url = s3URL, !trimmedUser.isEmpty, !trimmedBucket.isEmpty else { return nil }
            return .s3(
                endpoint: url,
                region: region.trimmingCharacters(in: .whitespacesAndNewlines),
                bucket: trimmedBucket,
                prefix: prefix.trimmingCharacters(in: .whitespacesAndNewlines),
                keyID: trimmedUser
            )
        }
    }

    private var canProbeCurrent: Bool {
        currentOrigin != nil && (activeSecret != nil || keepsSecret)
    }

    private var canConnect: Bool {
        guard currentOrigin != nil else { return false }
        if kind == .git, gitService == nil, detectedGitHost?.needsUser == true,
           user.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
            return false
        }
        return activeSecret != nil || keepsSecret
    }

    private var isPlainHTTP: Bool {
        switch kind {
        case .webdav: resolvedWebDAVURL?.scheme?.lowercased() == "http"
        case .s3: s3URL?.scheme?.lowercased() == "http"
        case .git: gitAddress.trimmingCharacters(in: .whitespacesAndNewlines).lowercased().hasPrefix("http://")
        case .peer, .onedrive, .dropbox, .baidu, .alipan: false
        }
    }

    private var defaultPlaceName: String {
        let trimmed = name.trimmingCharacters(in: .whitespacesAndNewlines)
        if !trimmed.isEmpty { return trimmed }
        switch kind {
        case .peer:
            if let s = pairingSession, !s.remotePlace.isEmpty { return s.remotePlace }
            return pairingSession?.remoteDevice ?? "另一台设备"
        case .git:
            if !gitFolder.isEmpty { return gitFolder.split(separator: "/").last.map(String.init) ?? "Git" }
            let clean = gitAddress.trimmingCharacters(in: .whitespacesAndNewlines)
                .replacingOccurrences(of: ".git", with: "")
            return clean.split(whereSeparator: { $0 == "/" || $0 == ":" }).last.map(String.init) ?? "Git"
        case .onedrive:
            return cloudFolderLabel.isEmpty ? (isChina ? "OneDrive（世纪互联）" : "OneDrive") : cloudFolderLabel.split(separator: "/").last.map(String.init) ?? "OneDrive"
        case .dropbox:
            return cloudFolderLabel.isEmpty ? "Dropbox" : cloudFolderLabel.split(separator: "/").last.map(String.init) ?? "Dropbox"
        case .baidu:
            return cloudFolderLabel.isEmpty ? "百度网盘" : cloudFolderLabel.split(separator: "/").last.map(String.init) ?? "百度网盘"
        case .alipan:
            return cloudFolderLabel.isEmpty ? "阿里云盘" : cloudFolderLabel.split(separator: "/").last.map(String.init) ?? "阿里云盘"
        case .webdav:
            if davKind.id != "other" { return davKind.name }
            return resolvedWebDAVURL?.host() ?? "WebDAV"
        case .s3:
            return bucket.trimmingCharacters(in: .whitespacesAndNewlines)
        }
    }

    private var doubtfulTitle: String {
        guard let pending = doubtfulOrigin else { return "" }
        return "这里只找得到 \(pending.like.known) 篇里的 \(pending.like.found) 篇，确定换到这里吗？"
    }

    private func fillOnce() {
        guard !filled else { return }
        filled = true
        if let initialLink {
            applyConnectLink(initialLink)
            return
        }
        guard let mending else {
            kind = initialKind
            return
        }
        kind = RemoteKind.of(mending.origin)
        switch mending.origin {
        case let .peer(peer):
            if let host = peer.address.host(percentEncoded: false) {
                let formatted = host.contains(":") && !host.hasPrefix("[") ? "[\(host)]" : host
                let port = peer.address.port ?? 443
                peerHost = "\(formatted):\(port)"
            }
            peerExpectedSpki = peer.spki
        case let .webdav(url, u):
            let decoded = url.absoluteString.removingPercentEncoding ?? url.absoluteString
            davKind = DavKind.of(url.absoluteString)
            address = davKind.fixed != nil ? "" : decoded
            user = u
        case let .s3(url, area, box, folder, key):
            (address, region, bucket, prefix, user) = (url.absoluteString, area, box, folder, key)
        case let .git(repo):
            (gitAddress, gitBranch, gitFolder, user, gitAuthor, gitMail) = (repo.address, repo.branch, repo.folder, repo.user, repo.author, repo.mail)
            if GitHost.of(repo.address)?.login == nil { usesGitToken = true }
        case let .onedrive(one):
            isChina = one.isChina
            cloudOrigin = .onedrive(one)
            cloudFolderLabel = one.path
        case let .dropbox(box):
            cloudOrigin = .dropbox(box)
            cloudFolderLabel = box.path
        case let .baidu(bd):
            cloudOrigin = .baidu(bd)
            cloudFolderLabel = bd.path
        case let .alipan(ali):
            cloudOrigin = .alipan(ali)
            cloudFolderLabel = ali.path
        case .folder:
            break
        }
    }

    private func applyPickedFolder(_ picked: Place.Origin) {
        switch picked {
        case let .webdav(url, _):
            davKind = DavKind.all.last!
            address = url.absoluteString.removingPercentEncoding ?? url.absoluteString
        case let .s3(_, _, _, folder, _):
            prefix = folder
        case let .git(repo):
            gitFolder = repo.folder
        case let .onedrive(one):
            cloudOrigin = .onedrive(one)
            cloudFolderLabel = one.path
        case let .dropbox(box):
            cloudOrigin = .dropbox(box)
            cloudFolderLabel = box.path
        case let .baidu(bd):
            cloudOrigin = .baidu(bd)
            cloudFolderLabel = bd.path
        case let .alipan(ali):
            cloudOrigin = .alipan(ali)
            cloudFolderLabel = ali.path
        case .peer, .folder:
            break
        }
    }

    private func pasteConnectLink() {
        #if os(macOS)
        let raw = NSPasteboard.general.string(forType: .string) ?? ""
        #else
        let raw = UIPasteboard.general.string ?? ""
        #endif
        applyConnectText(raw)
    }

    private func applyConnectText(_ raw: String) {
        let trimmed = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else {
            trouble = "剪贴板里没有连接码"
            return
        }
        if let link = ConnectLink.parse(trimmed) {
            trouble = nil
            applyConnectLink(link)
        } else if ConnectLink.isValidHostPort(trimmed) {
            trouble = nil
            kind = .peer
            peerHost = trimmed
        } else {
            trouble = "看不懂这段连接码"
        }
    }

    private func applyConnectLink(_ link: ConnectLink) {
        switch link {
        case let .peer(host, spki, ticket):
            kind = .peer
            peerHost = host
            peerExpectedSpki = spki
            peerTicket = ticket
            startPeerPairing()
        case let .webdav(addr, usr):
            kind = .webdav
            davKind = DavKind.of(addr)
            address = davKind.fixed != nil ? "" : addr
            if !usr.isEmpty { user = usr }
        }
    }

    private func startPeerPairing() {
        let cleanHost = peerHost.trimmingCharacters(in: .whitespacesAndNewlines)
        guard ConnectLink.isValidHostPort(cleanHost) else {
            trouble = "要填对面的地址和端口，如 192.168.1.18:48721"
            return
        }
        trouble = nil
        let spki = peerExpectedSpki
        let ticket = peerTicket
        peerTicket = ""
        working = Task {
            do {
                pairingSession = try await model.library.beginPeerPairing(
                    host: cleanHost,
                    expectedSpki: spki.isEmpty ? nil : spki,
                    ticket: ticket
                )
            } catch is CancellationError {
            } catch {
                trouble = error.localizedDescription
            }
            working = nil
        }
    }

    private func confirmPeer(_ session: PeerPairingSession, matched: Bool) {
        trouble = nil
        isWaitingPeerConfirm = matched
        working = Task {
            do {
                guard let peer = try await model.library.confirmPeerPairing(session, matched: matched) else {
                    pairingSession = nil
                    isWaitingPeerConfirm = false
                    working = nil
                    return
                }
                let label = defaultPlaceName
                _ = try await model.library.addRemote(name: label, origin: .peer(peer), secret: "")
                await model.attempt { try await model.refresh() }
                dismiss()
            } catch is CancellationError {
            } catch {
                trouble = error.localizedDescription
                pairingSession = nil
            }
            isWaitingPeerConfirm = false
            working = nil
        }
    }

    private func startSignIn(service: Service) {
        trouble = nil
        let appArg = service.app.isEmpty ? customApp.trimmingCharacters(in: .whitespacesAndNewlines) : nil
        working = Task {
            do {
                let grant: Grant
                if service.usesCode {
                    let code = try await model.library.askCode(service, app: appArg)
                    deviceCode = code
                    grant = try await model.library.signIn(code)
                    deviceCode = nil
                } else {
                    #if canImport(AuthenticationServices)
                    let door = SystemDoor(anchor: currentPresentationAnchor())
                    grant = try await model.library.signIn(service, app: appArg, door: door)
                    #else
                    throw Trouble(.other, "当前系统不支持网页登录")
                    #endif
                }
                grantSecret = grant.secret
                if kind == .git, detectedGitHost != nil {
                    working = nil
                    surveyGit()
                    return
                }
                if kind == .onedrive || kind == .dropbox || kind == .baidu || kind == .alipan {
                    browsingRoot = defaultDriveRoot
                }
            } catch is CancellationError {
            } catch let t as Trouble where t.code == .cancelled {
            } catch {
                trouble = error.localizedDescription
            }
            deviceCode = nil
            working = nil
        }
    }

    private func surveyGit() {
        let secretToUse = activeSecret ?? ""
        guard !secretToUse.isEmpty else {
            trouble = "请先登录或填令牌，再查看分支"
            return
        }
        trouble = nil
        let repo = Place.Git(
            gitAddress.trimmingCharacters(in: .whitespacesAndNewlines),
            branch: gitBranch.trimmingCharacters(in: .whitespacesAndNewlines),
            folder: gitFolder.trimmingCharacters(in: .whitespacesAndNewlines),
            user: user.trimmingCharacters(in: .whitespacesAndNewlines),
            author: gitAuthor.trimmingCharacters(in: .whitespacesAndNewlines),
            mail: gitMail.trimmingCharacters(in: .whitespacesAndNewlines)
        )
        working = Task {
            do {
                let got = try await model.library.survey(repo, secret: secretToUse)
                surveyedRepo = got
                if gitBranch.isEmpty { gitBranch = got.origin.branch }
            } catch is CancellationError {
            } catch let t as Trouble where t.code == .untrusted && t.certificate != nil {
                retryAfterTrust = { surveyGit() }
                certificate = t.certificate
            } catch {
                trouble = error.localizedDescription
            }
            working = nil
        }
    }

    private func connect() {
        trouble = nil
        if kind == .webdav {
            do {
                _ = try davKind.address(address, user: user)
            } catch {
                trouble = error.localizedDescription
                return
            }
        }
        guard let origin = currentOrigin else { return }
        let secretArg = activeSecret
        if let mending {
            working = Task {
                do {
                    let like = try await model.library.compare(mending.id, with: origin, secret: secretArg)
                    if like.isDoubtful {
                        doubtfulOrigin = (origin, secretArg, like)
                        working = nil
                        return
                    }
                    try await model.library.reconnect(mending.id, origin: origin, secret: secretArg)
                    await model.attempt { try await model.refresh() }
                    dismiss()
                } catch is CancellationError {
                } catch let t as Trouble where t.code == .untrusted && t.certificate != nil {
                    retryAfterTrust = { connect() }
                    certificate = t.certificate
                } catch {
                    trouble = error.localizedDescription
                }
                working = nil
            }
        } else {
            guard let secretArg else { return }
            let label = defaultPlaceName
            working = Task {
                do {
                    _ = try await model.library.addRemote(name: label, origin: origin, secret: secretArg)
                    await model.attempt { try await model.refresh() }
                    dismiss()
                } catch is CancellationError {
                } catch let t as Trouble where t.code == .untrusted && t.certificate != nil {
                    retryAfterTrust = { connect() }
                    certificate = t.certificate
                } catch {
                    trouble = error.localizedDescription
                }
                working = nil
            }
        }
    }

    private func performReconnect(origin: Place.Origin, secret: String?) {
        guard let mending else { return }
        trouble = nil
        working = Task {
            do {
                try await model.library.reconnect(mending.id, origin: origin, secret: secret)
                await model.attempt { try await model.refresh() }
                dismiss()
            } catch is CancellationError {
            } catch let t as Trouble where t.code == .untrusted && t.certificate != nil {
                retryAfterTrust = { performReconnect(origin: origin, secret: secret) }
                certificate = t.certificate
            } catch {
                trouble = error.localizedDescription
            }
            working = nil
        }
    }

    private func copyText(_ text: String) {
        #if os(macOS)
        NSPasteboard.general.clearContents()
        NSPasteboard.general.setString(text, forType: .string)
        #else
        UIPasteboard.general.string = text
        #endif
    }

    #if canImport(AuthenticationServices)
    private func currentPresentationAnchor() -> ASPresentationAnchor {
        #if os(macOS)
        NSApp.keyWindow ?? NSApp.windows.first ?? NSWindow()
        #else
        UIApplication.shared.connectedScenes
            .compactMap { $0 as? UIWindowScene }
            .flatMap(\.windows)
            .first(where: \.isKeyWindow) ?? UIWindow()
        #endif
    }
    #endif
}

private struct BrowsingTarget: Identifiable {
    let origin: Place.Origin
    var id: Int { origin.hashValue }
}

struct CertificateItem: Identifiable {
    let question: CertificateQuestion
    var id: String { "\(question.address)|\(question.now.fingerprint)" }
}

/// 一层一层点着挑远端文件夹，并可在当前层新建文件夹。
struct CloudFolderSheet: View {
    let root: Place.Origin
    var place: Place.ID?
    let secret: String
    let onPick: (Place.Origin) -> Void

    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin
    @Environment(\.dismiss) private var dismiss

    @State private var stack: [(name: String, origin: Place.Origin)] = []
    @State private var children: [CloudFolder] = []
    @State private var isLoading = false
    @State private var trouble: String?
    @State private var isCreating = false
    @State private var newFolderName = ""
    @State private var certificate: CertificateQuestion?

    private var currentOrigin: Place.Origin { stack.last?.origin ?? root }
    private var currentTitle: String { stack.last?.name ?? "挑文件夹" }

    var body: some View {
        NavigationStack {
            List {
                Section {
                    Button {
                        onPick(currentOrigin)
                        dismiss()
                    } label: {
                        HStack {
                            Label(stack.isEmpty ? "就用整个目录" : "就用“\(currentTitle)”", systemImage: "checkmark.circle")
                            Spacer()
                        }
                    }
                    .listRowBackground(skin.color(.page))
                }

                if let trouble {
                    Section {
                        Label(trouble, systemImage: "exclamationmark.triangle")
                            .foregroundStyle(skin.color(.bad))
                            .listRowBackground(skin.color(.page))
                    }
                }

                Section {
                    if isLoading {
                        HStack {
                            Spacer()
                            ProgressView()
                            Spacer()
                        }
                        .listRowBackground(skin.color(.page))
                    } else if children.isEmpty {
                        Text("这一层没有子文件夹")
                            .themed(.ui, 13.5, .ink3)
                            .listRowBackground(skin.color(.page))
                    } else {
                        ForEach(children, id: \.self) { item in
                            Button {
                                stack.append((item.name, item.origin))
                                loadLevel()
                            } label: {
                                HStack {
                                    Image(systemName: "folder").foregroundStyle(skin.color(.accent))
                                    Text(item.name).themed(.ui, 15)
                                    Spacer()
                                    Image(systemName: "chevron.right")
                                        .font(.system(size: 12, weight: .semibold))
                                        .foregroundStyle(skin.color(.ink3))
                                }
                            }
                            .buttonStyle(.plain)
                            .listRowBackground(skin.color(.page))
                        }
                    }
                }
            }
            .listPaper(skin)
            .navigationTitle(currentTitle)
            #if os(iOS)
            .navigationBarTitleDisplayMode(.inline)
            #endif
            .toolbar {
                ToolbarItem(placement: .cancellationAction) {
                    if stack.isEmpty {
                        Button("取消") { dismiss() }
                    } else {
                        Button("上一层") {
                            _ = stack.popLast()
                            loadLevel()
                        }
                    }
                }
                if !root.isAlwaysReadOnly {
                    ToolbarItem(placement: .primaryAction) {
                        Button("新建文件夹", systemImage: "folder.badge.plus") {
                            newFolderName = ""
                            isCreating = true
                        }
                        .disabled(isLoading)
                    }
                }
            }
            .alert("新建文件夹", isPresented: $isCreating) {
                TextField("名字", text: $newFolderName)
                Button("取消", role: .cancel) {}
                Button("新建") { createFolder() }
            }
            .sheet(item: .init(
                get: { certificate.map { CertificateItem(question: $0) } },
                set: { if $0 == nil { certificate = nil } }
            )) { item in
                CertificateSheet(question: item.question, place: place) {
                    loadLevel()
                }
            }
        }
        .onAppear(perform: loadLevel)
        #if os(macOS)
        .frame(width: 440, height: 460)
        #endif
    }

    private func loadLevel() {
        trouble = nil
        isLoading = true
        let target = currentOrigin
        Task {
            do {
                if let place {
                    children = try await model.library.folders(in: target, place: place)
                } else {
                    children = try await model.library.folders(in: target, secret: secret)
                }
            } catch is CancellationError {
            } catch let t as Trouble where t.code == .untrusted && t.certificate != nil {
                certificate = t.certificate
            } catch {
                trouble = error.localizedDescription
            }
            isLoading = false
        }
    }

    private func createFolder() {
        let trimmed = newFolderName.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else { return }
        trouble = nil
        isLoading = true
        let target = currentOrigin
        Task {
            do {
                let made: CloudFolder = if let place {
                    try await model.library.makeFolder(trimmed, in: target, place: place)
                } else {
                    try await model.library.makeFolder(trimmed, in: target, secret: secret)
                }
                stack.append((made.name, made.origin))
                if let place {
                    children = try await model.library.folders(in: made.origin, place: place)
                } else {
                    children = try await model.library.folders(in: made.origin, secret: secret)
                }
            } catch let t as Trouble where t.code == .untrusted && t.certificate != nil {
                certificate = t.certificate
            } catch {
                trouble = error.localizedDescription
            }
            isLoading = false
        }
    }
}

extension View {
    func plainSheetInput(isAddress: Bool = false) -> some View {
        #if os(iOS)
        textInputAutocapitalization(.never).autocorrectionDisabled().keyboardType(isAddress ? .URL : .asciiCapable)
        #else
        autocorrectionDisabled()
        #endif
    }
}
