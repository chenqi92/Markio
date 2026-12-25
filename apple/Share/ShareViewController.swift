import UIKit
import UniformTypeIdentifiers

@objc(ShareViewController)
final class ShareViewController: UIViewController {
    private let titleField = UITextField()
    private let bodyView = UITextView()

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
            if suggestedTitle.isEmpty, let attr = item.attributedContentText?.string.trimmingCharacters(in: .whitespacesAndNewlines), !attr.isEmpty {
                suggestedTitle = String((attr.split(whereSeparator: \.isNewline).first ?? "").prefix(36))
            }
            for provider in item.attachments ?? [] {
                if provider.hasItemConformingToTypeIdentifier(UTType.url.identifier),
                   let url = try? await provider.loadItem(forTypeIdentifier: UTType.url.identifier) as? URL {
                    if suggestedTitle.isEmpty { suggestedTitle = url.host ?? "网页收藏" }
                    pieces.append(url.absoluteString)
                } else if provider.hasItemConformingToTypeIdentifier(UTType.plainText.identifier),
                          let text = try? await provider.loadItem(forTypeIdentifier: UTType.plainText.identifier) as? String {
                    let trimmed = text.trimmingCharacters(in: .whitespacesAndNewlines)
                    if !trimmed.isEmpty { pieces.append(trimmed) }
                }
            }
        }
        let combined = pieces.joined(separator: "\n\n")
        titleField.text = suggestedTitle
        bodyView.text = combined
    }

    @objc private func cancelTapped() {
        extensionContext?.cancelRequest(withError: NSError(domain: "com.welape.markio.share", code: 0))
    }

    @objc private func saveTapped() {
        let text = (bodyView.text ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
        let title = (titleField.text ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
        if !text.isEmpty {
            let shared = UserDefaults(suiteName: "group.com.welape.markio")
            var queued = (shared?.array(forKey: "pendingSharedCaptures") as? [[String: String]]) ?? []
            queued.append(["title": title, "text": text])
            shared?.set(queued, forKey: "pendingSharedCaptures")
        }
        extensionContext?.completeRequest(returningItems: nil)
    }
}
