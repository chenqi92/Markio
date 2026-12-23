import WebKit

/// 一张不上屏的网页，用来印成 PDF 或者送去打印机。
@MainActor
final class WebSheet: NSObject {
    private let web: WKWebView
    private var loading: CheckedContinuation<Void, any Error>?
    #if os(macOS)
    private var printing: CheckedContinuation<Bool, Never>?
    /// 打印要有一个窗口托着。
    private lazy var window: NSWindow = {
        let window = NSWindow(contentRect: web.frame, styleMask: .borderless, backing: .buffered, defer: true)
        window.isReleasedWhenClosed = false
        window.contentView = web
        return window
    }()
    #endif

    /// A4，按点算。
    nonisolated static let paper = CGRect(x: 0, y: 0, width: 595.2, height: 841.8)

    override init() {
        let setup = WKWebViewConfiguration()
        setup.websiteDataStore = .nonPersistent()
        setup.defaultWebpagePreferences.allowsContentJavaScript = false
        web = WKWebView(frame: Self.paper, configuration: setup)
        super.init()
        web.navigationDelegate = self
        #if os(macOS)
        web.appearance = NSAppearance(named: .aqua)
        #else
        web.overrideUserInterfaceStyle = .light
        #endif
    }

    func load(_ html: String) async throws {
        try await withCheckedThrowingContinuation { next in
            loading = next
            web.loadHTMLString(html, baseURL: nil)
        }
    }

    #if os(macOS)
    func pdf() async throws -> Data {
        let url = FileManager.default.temporaryDirectory.appending(path: "\(UUID().uuidString).pdf")
        defer { try? FileManager.default.removeItem(at: url) }
        let info = NSPrintInfo()
        (info.paperSize, info.jobDisposition) = (Self.paper.size, .save)
        info.dictionary()[NSPrintInfo.AttributeKey.jobSavingURL] = url
        guard await run(info, title: nil) else { throw CocoaError(.fileWriteUnknown) }
        return try Data(contentsOf: url)
    }

    func print(_ title: String) async {
        _ = await run(NSPrintInfo.shared.copy() as! NSPrintInfo, title: title)
    }

    /// `title` 是空的就不弹出面板，直接存。
    private func run(_ info: NSPrintInfo, title: String?) async -> Bool {
        (info.topMargin, info.bottomMargin, info.leftMargin, info.rightMargin) = (0, 0, 0, 0)
        (info.horizontalPagination, info.verticalPagination) = (.automatic, .automatic)
        let job = web.printOperation(with: info)
        (job.showsPrintPanel, job.showsProgressPanel) = (title != nil, title != nil)
        if let title { job.jobTitle = title }
        // 不给大小的话，印出来是空的。
        job.view?.frame = web.bounds
        let host = title == nil ? window : NSApp.keyWindow ?? window
        return await withCheckedContinuation { next in
            printing = next
            job.runModal(for: host, delegate: self, didRun: #selector(ran), contextInfo: nil)
        }
    }

    /// 打印在后台线程上收尾，从那里叫过来。
    @objc nonisolated private func ran(_ job: NSPrintOperation, isDone: Bool, context: UnsafeMutableRawPointer?) {
        Task { @MainActor in
            printing?.resume(returning: isDone)
            printing = nil
        }
    }
    #else
    /// 纸的大小和四边由这里定，系统自己的那一个只能读。
    private final class Pages: UIPrintPageRenderer {
        override var paperRect: CGRect { WebSheet.paper }
        override var printableRect: CGRect { WebSheet.paper.insetBy(dx: 48, dy: 51) }
    }

    func pdf() async throws -> Data {
        let pages = Pages()
        pages.addPrintFormatter(web.viewPrintFormatter(), startingAtPageAt: 0)
        let data = NSMutableData()
        UIGraphicsBeginPDFContextToData(data, Self.paper, nil)
        defer { UIGraphicsEndPDFContext() }
        pages.prepare(forDrawingPages: NSRange(location: 0, length: pages.numberOfPages))
        for page in 0..<pages.numberOfPages {
            UIGraphicsBeginPDFPage()
            pages.drawPage(at: page, in: UIGraphicsGetPDFContextBounds())
        }
        UIGraphicsEndPDFContext()
        guard pages.numberOfPages > 0 else { throw CocoaError(.fileWriteUnknown) }
        return data as Data
    }

    func print(_ title: String) async {
        let job = UIPrintInteractionController.shared, info = UIPrintInfo.printInfo()
        info.jobName = title
        (job.printInfo, job.printFormatter) = (info, web.viewPrintFormatter())
        await withCheckedContinuation { next in
            if !job.present(animated: true, completionHandler: { _, _, _ in next.resume() }) { next.resume() }
        }
    }
    #endif
}

extension WebSheet: WKNavigationDelegate {
    func webView(_ web: WKWebView, didFinish navigation: WKNavigation!) { settle(nil) }
    func webView(_ web: WKWebView, didFail navigation: WKNavigation!, withError error: any Error) { settle(error) }
    func webView(_ web: WKWebView, didFailProvisionalNavigation navigation: WKNavigation!, withError error: any Error) { settle(error) }
    func webViewWebContentProcessDidTerminate(_ web: WKWebView) { settle(CocoaError(.fileReadUnknown)) }

    private func settle(_ error: (any Error)?) {
        if let error { loading?.resume(throwing: error) } else { loading?.resume() }
        loading = nil
    }

    /// 除了这一页，哪里都不去。
    func webView(_ web: WKWebView, decidePolicyFor action: WKNavigationAction) async -> WKNavigationActionPolicy {
        action.request.url?.absoluteString == "about:blank" ? .allow : .cancel
    }
}

#if os(macOS)
extension NSSavePanel {
    /// 有窗口就从窗口上落下来。
    func ask() async -> NSApplication.ModalResponse {
        guard let window = NSApp.keyWindow else { return runModal() }
        return await beginSheetModal(for: window)
    }
}
#else
import UIKit

extension UIWindow {
    /// 正在用的窗口最上面的那一层。
    static var topmost: UIViewController? {
        let scenes = UIApplication.shared.connectedScenes.compactMap { $0 as? UIWindowScene }
        let window = (scenes.first { $0.activationState == .foregroundActive } ?? scenes.first)?.keyWindow
        var top = window?.rootViewController
        while let next = top?.presentedViewController, !next.isBeingDismissed { top = next }
        return top
    }
}

extension Exporter {
    static func share(_ url: URL) {
        guard let top = UIWindow.topmost else { return }
        let sheet = UIActivityViewController(activityItems: [url], applicationActivities: nil)
        if let spot = sheet.popoverPresentationController {
            (spot.sourceView, spot.permittedArrowDirections) = (top.view, [])
            spot.sourceRect = CGRect(x: top.view.bounds.midX, y: top.view.bounds.midY, width: 0, height: 0)
        }
        top.present(sheet, animated: true)
    }
}
#endif
