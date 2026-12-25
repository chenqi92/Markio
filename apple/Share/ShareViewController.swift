import UIKit
import UniformTypeIdentifiers

@objc(ShareViewController)
final class ShareViewController: UIViewController {
    private let titleField = UITextField()
    private let bodyView = UITextView()

    private var capturedUrl = ""
    private var capturedBase = ""
    private var capturedHtml = ""
    private var capturedSelection = ""

    override func viewDidLoad() {
        super.viewDidLoad()
        view.backgroundColor = .systemBackground
        setupUI()
        Task { await extractSharedContent() }
    }

    private func setupUI() {
        let bar = UINavigationBar()
        bar.translatesAutoresizingMaskIntoConstraints = false
        let navItem = UINavigationItem(title: "收进 Markio")
        navItem.leftBarButtonItem = UIBarButtonItem(title: "取消", style: .plain, target: self, action: #selector(cancelTapped))
        navItem.rightBarButtonItem = UIBarButtonItem(title: "收下", style: .done, target: self, action: #selector(saveTapped))
        bar.setItems([navItem], animated: false)

        titleField.placeholder = "标题"
        titleField.font = .preferredFont(forTextStyle: .headline)
        titleField.borderStyle = .roundedRect
        titleField.translatesAutoresizingMaskIntoConstraints = false

        bodyView.font = .preferredFont(forTextStyle: .body)
        bodyView.layer.cornerRadius = 8
        bodyView.layer.borderWidth = 0.5
        bodyView.layer.borderColor = UIColor.separator.cgColor
        bodyView.translatesAutoresizingMaskIntoConstraints = false

        view.addSubview(bar)
        view.addSubview(titleField)
        view.addSubview(bodyView)

        NSLayoutConstraint.activate([
            bar.topAnchor.constraint(equalTo: view.safeAreaLayoutGuide.topAnchor),
            bar.leadingAnchor.constraint(equalTo: view.leadingAnchor),
            bar.trailingAnchor.constraint(equalTo: view.trailingAnchor),

            titleField.topAnchor.constraint(equalTo: bar.bottomAnchor, constant: 12),
            titleField.leadingAnchor.constraint(equalTo: view.leadingAnchor, constant: 16),
            titleField.trailingAnchor.constraint(equalTo: view.trailingAnchor, constant: -16),

            bodyView.topAnchor.constraint(equalTo: titleField.bottomAnchor, constant: 10),
            bodyView.leadingAnchor.constraint(equalTo: view.leadingAnchor, constant: 16),
            bodyView.trailingAnchor.constraint(equalTo: view.trailingAnchor, constant: -16),
            bodyView.bottomAnchor.constraint(equalTo: view.keyboardLayoutGuide.topAnchor, constant: -12),
        ])
    }

    private func extractSharedContent() async {
        guard let items = extensionContext?.inputItems as? [NSExtensionItem] else { return }
        var pieces: [String] = []
        var suggestedTitle = ""

        for item in items {
            if suggestedTitle.isEmpty,
               let attr = item.attributedContentText?.string.trimmingCharacters(in: .whitespacesAndNewlines),
               !attr.isEmpty {
                suggestedTitle = String((attr.split(whereSeparator: \.isNewline).first ?? "").prefix(48))
            }
            for provider in item.attachments ?? [] {
                if provider.hasItemConformingToTypeIdentifier(UTType.propertyList.identifier),
                   let raw = try? await provider.loadItem(forTypeIdentifier: UTType.propertyList.identifier) as? NSDictionary,
                   let js = raw[NSExtensionJavaScriptPreprocessingResultsKey] as? [String: Any] {
                    let url = (js["url"] as? String)?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
                    let base = (js["base"] as? String)?.trimmingCharacters(in: .whitespacesAndNewlines) ?? url
                    let title = (js["title"] as? String)?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
                    let html = (js["html"] as? String) ?? ""
                    let sel = (js["selection"] as? String) ?? ""
                    if !url.isEmpty { capturedUrl = url }
                    if !base.isEmpty { capturedBase = base }
                    if !html.isEmpty { capturedHtml = html }
                    if !sel.isEmpty { capturedSelection = sel }
                    if !title.isEmpty { suggestedTitle = title }
                    if !url.isEmpty && !pieces.contains(url) { pieces.append(url) }
                } else if provider.hasItemConformingToTypeIdentifier(UTType.html.identifier) {
                    if let htmlStr = try? await provider.loadItem(forTypeIdentifier: UTType.html.identifier) as? String, !htmlStr.isEmpty {
                        if capturedHtml.isEmpty { capturedHtml = htmlStr }
                    } else if let htmlData = try? await provider.loadItem(forTypeIdentifier: UTType.html.identifier) as? Data,
                              let htmlStr = String(data: htmlData, encoding: .utf8), !htmlStr.isEmpty {
                        if capturedHtml.isEmpty { capturedHtml = htmlStr }
                    }
                } else if provider.hasItemConformingToTypeIdentifier(UTType.url.identifier),
                          let url = try? await provider.loadItem(forTypeIdentifier: UTType.url.identifier) as? URL {
                    if capturedUrl.isEmpty { capturedUrl = url.absoluteString }
                    if suggestedTitle.isEmpty { suggestedTitle = url.host ?? "网页收藏" }
                    if !pieces.contains(url.absoluteString) { pieces.append(url.absoluteString) }
                } else if provider.hasItemConformingToTypeIdentifier(UTType.plainText.identifier),
                          let text = try? await provider.loadItem(forTypeIdentifier: UTType.plainText.identifier) as? String {
                    let trimmed = text.trimmingCharacters(in: .whitespacesAndNewlines)
                    if !trimmed.isEmpty { pieces.append(trimmed) }
                }
            }
        }
        titleField.text = suggestedTitle
        bodyView.text = pieces.joined(separator: "\n\n")
    }

    @objc private func cancelTapped() {
        extensionContext?.cancelRequest(withError: NSError(domain: "com.welape.markio.share", code: 0))
    }

    @objc private func saveTapped() {
        let text = (bodyView.text ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
        let title = (titleField.text ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
        let hasWebPayload = !capturedHtml.isEmpty || !capturedUrl.isEmpty
        if !text.isEmpty || hasWebPayload {
            let iso = ISO8601DateFormatter().string(from: Date())
            let id = UUID().uuidString.lowercased()
            let effectiveUrl = !capturedUrl.isEmpty ? capturedUrl : (text.hasPrefix("http://") || text.hasPrefix("https://") ? text : "")

            // 优先往 App Group 容器目录落一个独立收件 JSON 文件，不启动资料库引擎、不超扩展内存上限
            var wroteToContainer = false
            if let groupDir = FileManager.default.containerURL(forSecurityApplicationGroupIdentifier: "group.com.welape.markio")?
                .appendingPathComponent("clip-inbox", isDirectory: true) {
                try? FileManager.default.createDirectory(at: groupDir, withIntermediateDirectories: true)
                let payload: [String: Any] = [
                    "v": 1,
                    "id": id,
                    "at": iso,
                    "via": "ios-share",
                    "url": effectiveUrl,
                    "base": capturedBase.isEmpty ? effectiveUrl : capturedBase,
                    "title": title,
                    "html": capturedHtml.isEmpty ? text : capturedHtml,
                    "selection": capturedSelection,
                ]
                if let data = try? JSONSerialization.data(withJSONObject: payload) {
                    let dst = groupDir.appendingPathComponent("\(id).json")
                    if (try? data.write(to: dst, options: .atomic)) != nil {
                        wroteToContainer = true
                    }
                }
            }

            if !wroteToContainer {
                let shared = UserDefaults(suiteName: "group.com.welape.markio")
                var queued = (shared?.array(forKey: "pendingSharedCaptures") as? [[String: String]]) ?? []
                // UserDefaults 仅作无签名模拟器兜底，限制 HTML 大小以防超出偏好上限
                let boundedHtml = capturedHtml.count <= 250_000 ? capturedHtml : String(capturedHtml.prefix(250_000))
                queued.append([
                    "id": id,
                    "at": iso,
                    "title": title,
                    "text": text,
                    "url": effectiveUrl,
                    "base": capturedBase,
                    "html": boundedHtml,
                    "selection": capturedSelection,
                ])
                shared?.set(queued, forKey: "pendingSharedCaptures")
            }
        }
        extensionContext?.completeRequest(returningItems: nil)
    }
}
