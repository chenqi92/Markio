import MarkioLibrary
import SwiftUI

#if os(iOS)
@preconcurrency import AVFoundation
import UIKit
#else
import AppKit
#endif

/// 纯矢量绘制的二维码，带 4 格静区。
struct QrCodeView: View {
    let code: QrCode
    var side: CGFloat = 188

    var body: some View {
        Canvas { ctx, size in
            let quiet = 4
            let total = CGFloat(code.size + quiet * 2)
            let cell = size.width / total
            ctx.fill(Path(CGRect(origin: .zero, size: size)), with: .color(.white))
            var dark = Path()
            for y in 0..<code.size {
                for x in 0..<code.size where code.modules[y][x] {
                    let rect = CGRect(
                        x: CGFloat(x + quiet) * cell,
                        y: CGFloat(y + quiet) * cell,
                        width: ceil(cell),
                        height: ceil(cell)
                    )
                    dark.addRect(rect)
                }
            }
            ctx.fill(dark, with: .color(.black))
        }
        .frame(width: side, height: side)
        .clipShape(.rect(cornerRadius: 10))
        .accessibilityLabel("连接二维码")
    }
}

/// 把这一处本机文件夹当成正本，让手机或另一台设备经双向 TLS + 六位短码直连同步。
struct PeerHostSheet: View {
    let placeID: Place.ID

    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin
    @Environment(\.dismiss) private var dismiss

    @State private var snap = PeerHostSnapshot()
    @State private var qrCode: QrCode?
    @State private var trouble: String?
    @State private var isBusy = false

    private var placeName: String { model.place(placeID)?.name ?? "设备直连" }

    var body: some View {
        NavigationStack {
            Form {
                Group {
                    Section {
                        Toggle("让别的设备连这处", isOn: .init(
                            get: { snap.isRunning },
                            set: { on in toggleHost(on) }
                        ))
                        .disabled(isBusy)

                        if snap.isRunning, snap.port > 0 {
                            ForEach(snap.addresses, id: \.self) { ip in
                                let endpoint = ip.contains(":") ? "[\(ip)]:\(snap.port)" : "\(ip):\(snap.port)"
                                HStack {
                                    Text(endpoint)
                                        .themed(.mono, 13.5)
                                        .textSelection(.enabled)
                                    Spacer()
                                    Button("复制") { copyText(endpoint) }
                                        .buttonStyle(.borderless)
                                }
                            }
                        }
                    }

                    Section {
                        if snap.cooldownSeconds > 0 {
                            Label("核对失败太多次，过 \(snap.cooldownSeconds) 秒再试", systemImage: "hourglass")
                                .foregroundStyle(skin.color(.need))
                        } else if let code = snap.pendingCode, let session = snap.pendingSession {
                            VStack(alignment: .leading, spacing: 12) {
                                if let peer = snap.pendingPeerName, !peer.isEmpty {
                                    Text(peer).themed(.ui, 13.5, weight: 600, .ink2)
                                }
                                Text(PeerSAS.grouped(code))
                                    .themed(.mono, 26, weight: 700, .accent)
                                    .textSelection(.enabled)
                                if snap.hostApproved {
                                    HStack(spacing: 8) {
                                        ProgressView().controlSize(.small)
                                        Text("等对面点“两边数字一样”…").themed(.ui, 13.5, .ink2)
                                    }
                                } else {
                                    HStack(spacing: 12) {
                                        Button("两边数字一样") { answer(session: session, matched: true) }
                                            .buttonStyle(.borderedProminent)
                                        Button("不一样", role: .destructive) { answer(session: session, matched: false) }
                                            .buttonStyle(.bordered)
                                    }
                                }
                            }
                            .padding(.vertical, 4)
                        } else if snap.isAcceptingPairing {
                            VStack(spacing: 12) {
                                if let qrCode {
                                    QrCodeView(code: qrCode)
                                        .padding(.top, 4)
                                }
                                HStack(spacing: 12) {
                                    if let link = snap.qrLink {
                                        Button("复制连接码") { copyText(link) }
                                    }
                                    Button("停止配对") { closePairing() }
                                }
                            }
                            .frame(maxWidth: .infinity)
                            .padding(.vertical, 4)
                        } else {
                            Button("配对新设备") { openPairing() }
                                .disabled(isBusy)
                        }
                    }

                    if !snap.peers.isEmpty {
                        Section("已配对的设备") {
                            ForEach(snap.peers) { peer in
                                HStack {
                                    VStack(alignment: .leading, spacing: 2) {
                                        Text(peer.name).themed(.ui, 14.5, weight: 500)
                                        Text(String(peer.spki.prefix(16)))
                                            .themed(.mono, 12, .ink3)
                                    }
                                    Spacer()
                                    Button("移除", role: .destructive) { removePeer(peer.spki) }
                                        .buttonStyle(.borderless)
                                }
                            }
                        }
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
            .navigationTitle(placeName)
            #if os(iOS)
            .navigationBarTitleDisplayMode(.inline)
            #endif
            .toolbar {
                ToolbarItem(placement: .confirmationAction) {
                    Button("完成") {
                        Task {
                            _ = await model.library.closePeerPairing(for: placeID)
                            dismiss()
                        }
                    }
                }
            }
        }
        .task { await pollLoop() }
        #if os(macOS)
        .frame(width: 460, height: 520)
        #endif
    }

    private func refreshQR(_ next: PeerHostSnapshot) {
        snap = next
        if let link = next.qrLink {
            qrCode = try? QrCode.encode(link)
        } else {
            qrCode = nil
        }
    }

    private func pollLoop() async {
        refreshQR(await model.library.peerHostStatus(for: placeID))
        while !Task.isCancelled {
            try? await Task.sleep(for: .milliseconds(450))
            guard !Task.isCancelled else { break }
            refreshQR(await model.library.peerHostStatus(for: placeID))
        }
    }

    private func toggleHost(_ on: Bool) {
        trouble = nil
        isBusy = true
        Task {
            do {
                if on {
                    refreshQR(try await model.library.startPeerHost(for: placeID))
                } else {
                    refreshQR(await model.library.stopPeerHost(for: placeID))
                }
            } catch {
                trouble = error.localizedDescription
            }
            isBusy = false
        }
    }

    private func openPairing() {
        trouble = nil
        isBusy = true
        Task {
            do {
                refreshQR(try await model.library.openPeerPairing(for: placeID))
            } catch {
                trouble = error.localizedDescription
            }
            isBusy = false
        }
    }

    private func closePairing() {
        Task {
            refreshQR(await model.library.closePeerPairing(for: placeID))
        }
    }

    private func answer(session: String, matched: Bool) {
        trouble = nil
        Task {
            do {
                refreshQR(try await model.library.approvePeerPairing(for: placeID, session: session, matched: matched))
            } catch {
                trouble = error.localizedDescription
            }
        }
    }

    private func removePeer(_ spki: String) {
        Task {
            refreshQR(await model.library.removePairedPeer(spki, for: placeID))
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
}

#if os(iOS)
/// iOS 原生摄像头二维码扫描页。
struct QrScannerSheet: View {
    let onScan: (String) -> Void
    @Environment(\.dismiss) private var dismiss
    @State private var trouble: String?

    var body: some View {
        NavigationStack {
            ZStack {
                if let trouble {
                    ContentUnavailableView("无法打开相机", systemImage: "camera", description: Text(trouble))
                } else {
                    QrCameraView(
                        onFound: { value in
                            onScan(value)
                            dismiss()
                        },
                        onFail: { msg in trouble = msg }
                    )
                    .ignoresSafeArea()
                }
            }
            .navigationTitle("扫码连接")
            .navigationBarTitleDisplayMode(.inline)
            .toolbar {
                ToolbarItem(placement: .cancellationAction) {
                    Button("取消") { dismiss() }
                }
            }
        }
    }
}

private struct QrCameraView: UIViewControllerRepresentable {
    let onFound: (String) -> Void
    let onFail: (String) -> Void

    func makeUIViewController(context: Context) -> ScannerController {
        let vc = ScannerController()
        vc.onFound = onFound
        vc.onFail = onFail
        return vc
    }

    func updateUIViewController(_ uiViewController: ScannerController, context: Context) {}

    final class ScannerController: UIViewController, @preconcurrency AVCaptureMetadataOutputObjectsDelegate {
        var onFound: ((String) -> Void)?
        var onFail: ((String) -> Void)?
        private let session = AVCaptureSession()
        private var preview: AVCaptureVideoPreviewLayer?
        private var reported = false

        override func viewDidLoad() {
            super.viewDidLoad()
            view.backgroundColor = .black
            switch AVCaptureDevice.authorizationStatus(for: .video) {
            case .authorized:
                setupSession()
            case .notDetermined:
                AVCaptureDevice.requestAccess(for: .video) { [weak self] granted in
                    DispatchQueue.main.async {
                        if granted { self?.setupSession() } else { self?.onFail?("未授予相机权限，也可以用系统相机扫码或直接粘连接码") }
                    }
                }
            default:
                onFail?("未授予相机权限，也可以用系统相机扫码或直接粘连接码")
            }
        }

        private func setupSession() {
            guard let device = AVCaptureDevice.default(for: .video),
                  let input = try? AVCaptureDeviceInput(device: device),
                  session.canAddInput(input)
            else {
                onFail?("当前设备没有可用相机，可直接粘贴连接码")
                return
            }
            session.addInput(input)
            let output = AVCaptureMetadataOutput()
            guard session.canAddOutput(output) else {
                onFail?("相机不支持二维码识别")
                return
            }
            session.addOutput(output)
            output.setMetadataObjectsDelegate(self, queue: .main)
            if output.availableMetadataObjectTypes.contains(.qr) {
                output.metadataObjectTypes = [.qr]
            }
            let layer = AVCaptureVideoPreviewLayer(session: session)
            layer.videoGravity = .resizeAspectFill
            layer.frame = view.bounds
            view.layer.addSublayer(layer)
            preview = layer
            let capSession = session
            DispatchQueue.global(qos: .userInitiated).async { capSession.startRunning() }
        }

        override func viewDidLayoutSubviews() {
            super.viewDidLayoutSubviews()
            preview?.frame = view.bounds
        }

        override func viewWillDisappear(_ animated: Bool) {
            super.viewWillDisappear(animated)
            let capSession = session
            if capSession.isRunning {
                DispatchQueue.global(qos: .userInitiated).async { capSession.stopRunning() }
            }
        }

        func metadataOutput(_ output: AVCaptureMetadataOutput, didOutput metadataObjects: [AVMetadataObject], from connection: AVCaptureConnection) {
            guard !reported,
                  let obj = metadataObjects.first as? AVMetadataMachineReadableCodeObject,
                  obj.type == .qr,
                  let text = obj.stringValue, !text.isEmpty
            else { return }
            reported = true
            let capSession = session
            DispatchQueue.global(qos: .userInitiated).async { capSession.stopRunning() }
            onFound?(text)
        }
    }
}
#endif
