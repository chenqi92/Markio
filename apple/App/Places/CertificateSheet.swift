import MarkioLibrary
import SwiftUI

/// 系统不信对面的证书时弹出的核对页：连接已在握手阶段断开，密码未发出。新旧公钥不一致时并排展示两张指纹。
struct CertificateSheet: View {
    let question: CertificateQuestion
    var place: Place.ID?
    var onTrusted: (() -> Void)?

    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin
    @Environment(\.dismiss) private var dismiss
    @State private var trouble: String?
    @State private var isTrusting = false

    var body: some View {
        NavigationStack {
            ScrollView {
                VStack(alignment: .leading, spacing: 16) {
                    VStack(alignment: .leading, spacing: 6) {
                        Text(question.address)
                            .themed(.mono, 16, weight: 600)
                            .textSelection(.enabled)
                        if !question.reasons.isEmpty {
                            Text(question.reasons.joined(separator: "、"))
                                .themed(.ui, 13.5, question.isChanged ? .bad : .need)
                        }
                    }

                    if let known = question.known {
                        ViewThatFits(in: .horizontal) {
                            HStack(alignment: .top, spacing: 12) {
                                card(title: "现在这张", cert: question.now, tint: .bad)
                                card(title: "以前认的", cert: known, tint: .ink2)
                            }
                            VStack(alignment: .leading, spacing: 12) {
                                card(title: "现在这张", cert: question.now, tint: .bad)
                                card(title: "以前认的", cert: known, tint: .ink2)
                            }
                        }
                    } else {
                        card(title: nil, cert: question.now, tint: .ink)
                    }

                    if let trouble {
                        Label(trouble, systemImage: "exclamationmark.triangle")
                            .themed(.ui, 13.5, .bad)
                    }
                }
                .padding(20)
            }
            .background(skin.color(.list).ignoresSafeArea())
            .navigationTitle(question.isChanged ? "证书变了" : "核对证书")
            #if os(iOS)
            .navigationBarTitleDisplayMode(.inline)
            #endif
            .toolbar {
                ToolbarItem(placement: .cancellationAction) {
                    Button("断开", role: .cancel) { dismiss() }
                }
                ToolbarItem(placement: .confirmationAction) {
                    if isTrusting {
                        ProgressView()
                    } else {
                        Button("就认这一张") { accept() }
                    }
                }
            }
        }
        #if os(macOS)
        .frame(minWidth: question.isChanged ? 620 : 460, minHeight: 340)
        #endif
    }

    private func card(title: String?, cert: ServerCertificate, tint: Skin.Use) -> some View {
        VStack(alignment: .leading, spacing: 10) {
            if let title {
                Text(title).themed(.ui, 13, weight: 600, tint)
            }
            if !cert.name.isEmpty {
                labeled("名称", cert.name, isMono: false)
            }
            if !cert.hosts.isEmpty {
                labeled("主机", cert.hosts.joined(separator: ", "), isMono: true)
            }
            VStack(alignment: .leading, spacing: 4) {
                Text("SHA-256 指纹").themed(.ui, 12, .ink3)
                Text(cert.fingerprint)
                    .themed(.mono, 12.5, weight: 500, tint)
                    .textSelection(.enabled)
                    .fixedSize(horizontal: false, vertical: true)
            }
            labeled("有效期", "\(day(cert.from)) 至 \(day(cert.until))", isMono: true)
        }
        .frame(maxWidth: .infinity, alignment: .leading)
        .padding(14)
        .background(skin.color(.page), in: .rect(cornerRadius: skin.shape.radiusLarge))
        .overlay {
            RoundedRectangle(cornerRadius: skin.shape.radiusLarge)
                .strokeBorder(skin.color(.line), lineWidth: 1)
        }
    }

    private func labeled(_ label: String, _ value: String, isMono: Bool) -> some View {
        VStack(alignment: .leading, spacing: 2) {
            Text(label).themed(.ui, 12, .ink3)
            Text(value)
                .themed(isMono ? .mono : .ui, 13)
                .textSelection(.enabled)
        }
    }

    private func day(_ date: Date) -> String {
        date.formatted(.dateTime.year().month(.twoDigits).day(.twoDigits))
    }

    private func accept() {
        trouble = nil
        isTrusting = true
        Task {
            do {
                try await model.library.trust(question, for: place)
                await model.attempt { try await model.refresh() }
                dismiss()
                onTrusted?()
            } catch {
                trouble = error.localizedDescription
            }
            isTrusting = false
        }
    }
}
