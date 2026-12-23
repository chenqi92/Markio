import WebKit

/// 把 mermaid 写的图表画出来。用应用里带着的那一份程序，不连网络。
@MainActor
final class Diagrams: NSObject {
    static let shared = Diagrams()

    enum State {
        case loading, broken
        case ready(DiagramPicture)
    }

    private struct Key: Hashable {
        var source: String
        var skin: String
        var size: CGFloat
    }

    private struct Job {
        var key: Key
        var skin: Skin
    }

    private var done: [Key: State] = [:]
    private var waiting: [Key: [() -> Void]] = [:]
    private var queue: [Job] = []
    private var isBusy = false
    private var web: WKWebView?
    private var opening: CheckedContinuation<Void, any Error>?
    private var count = 0
    /// 正在写的那一块，上一回画成的样子。写到一半画不出来时先留着它。
    private var last: (source: String, picture: DiagramPicture)?

    func state(_ source: String, skin: Skin, size: CGFloat, isOpen: Bool, _ arrived: @escaping () -> Void) -> State {
        guard source.contains(where: { !$0.isWhitespace }), source.utf16.count < 50_000 else { return .broken }
        let key = Key(source: source, skin: skin.id, size: size), now = done[key]
        if case let .ready(picture)? = now {
            if isOpen { last = (source, picture) }
            return .ready(picture)
        }
        if now == nil {
            waiting[key, default: []].append(arrived)
            // 接着打字，前一个字的样子就不用画了。
            if isOpen { queue.removeAll { $0.key != key && Self.isNear($0.key.source, source) && drop($0.key) } }
            if waiting[key]?.count == 1 { queue.append(Job(key: key, skin: skin)) }
            if !isBusy { Task { await work() } }
        }
        if isOpen, let last, Self.isNear(last.source, source) { return .ready(last.picture) }
        return now ?? .loading
    }

    /// 等它画好。导出、打印的时候用。
    func picture(_ source: String, skin: Skin, size: CGFloat) async -> DiagramPicture? {
        for _ in 0..<2 {
            switch state(source, skin: skin, size: size, isOpen: false, {}) {
            case let .ready(picture): return picture
            case .broken: return nil
            case .loading: await withCheckedContinuation { next in _ = state(source, skin: skin, size: size, isOpen: false) { next.resume() } }
            }
        }
        return nil
    }

    private func drop(_ key: Key) -> Bool {
        waiting[key] = nil
        return true
    }

    /// 是不是同一张图改了几个字。
    private static func isNear(_ a: String, _ b: String) -> Bool { a.commonPrefix(with: b).count * 2 >= min(a.count, b.count) }

    private func work() async {
        guard !isBusy else { return }
        isBusy = true
        defer { isBusy = false }
        while !queue.isEmpty {
            let job = queue.removeFirst()
            let picture = await draw(job)
            if done.count > 150 { done = [:] }
            done[job.key] = picture.map(State.ready) ?? .broken
            let calls = waiting.removeValue(forKey: job.key) ?? []
            calls.forEach { $0() }
        }
    }

    // MARK: 画

    private func draw(_ job: Job) async -> DiagramPicture? {
        let drawing = Task { try await render(job) }
        // 有的写法会让它一直算下去。
        let limit = Task {
            try await Task.sleep(for: .seconds(12))
            drawing.cancel()
            stop()
        }
        defer { limit.cancel() }
        return try? await drawing.value
    }

    private func render(_ job: Job) async throws -> DiagramPicture? {
        let web = try await ready()
        count += 1
        var files: [Data] = [], drawings: [String] = [], size = CGSize.zero
        for isDark in [false, true] {
            web.frame = CGRect(x: 0, y: 0, width: 760, height: 600)
            let arguments: [String: Any] = ["source": job.key.source, "name": "d\(count)\(isDark ? "n" : "")", "look": Self.look(job.skin, size: job.key.size, isDark: isDark)]
            guard let out = try await web.callAsyncJavaScript(Self.script, arguments: arguments, contentWorld: .page) as? [String: Any],
                  let width = out["width"] as? Double, let height = out["height"] as? Double, let svg = out["svg"] as? String else { return nil }
            drawings.append(svg)
            if !isDark { size = CGSize(width: width, height: height) }
            web.frame.size = CGSize(width: max(width, 1), height: max(height, 1))
            let shape = WKPDFConfiguration()
            shape.rect = CGRect(x: 0, y: 0, width: width, height: height)
            shape.allowTransparentBackground = true
            files.append(try await web.pdf(configuration: shape))
        }
        return DiagramPicture(light: files[0], dark: files[1], svg: drawings[0], svgDark: drawings[1], size: size)
    }

    private func ready() async throws -> WKWebView {
        if let web { return web }
        guard let folder = Bundle.main.url(forResource: "diagrams", withExtension: nil) else { throw CocoaError(.fileNoSuchFile) }
        let program = try String(contentsOf: folder.appending(path: "mermaid.min.js"), encoding: .utf8)
        let setup = WKWebViewConfiguration()
        setup.websiteDataStore = .nonPersistent()
        setup.userContentController.addUserScript(WKUserScript(source: program, injectionTime: .atDocumentEnd, forMainFrameOnly: true))
        let web = WKWebView(frame: CGRect(x: 0, y: 0, width: 760, height: 600), configuration: setup)
        web.navigationDelegate = self
        self.web = web
        // 什么都不许从外面取。
        let rule = "default-src 'none'; style-src 'unsafe-inline'; img-src data:"
        try await withCheckedThrowingContinuation { next in
            opening = next
            web.loadHTMLString("<!doctype html><meta charset=utf-8><meta http-equiv=Content-Security-Policy content=\"\(rule)\"><style>html,body{margin:0;background:transparent}svg{display:block}</style><body></body>", baseURL: nil)
        }
        return web
    }

    private func stop() {
        opening?.resume(throwing: CancellationError())
        (opening, web) = (nil, nil)
    }

    private static let script = """
        mermaid.initialize(look);
        document.body.replaceChildren();
        const { svg } = await mermaid.render(name, source);
        document.body.innerHTML = svg;
        const it = document.body.firstElementChild, box = it.viewBox.baseVal;
        const width = Math.ceil(box && box.width || it.getBoundingClientRect().width), height = Math.ceil(box && box.height || it.getBoundingClientRect().height);
        it.removeAttribute('style');
        it.setAttribute('width', width);
        it.setAttribute('height', height);
        return { width, height, svg: it.outerHTML };
        """

    /// 照主题的颜色和字体来。
    private static func look(_ skin: Skin, size: CGFloat, isDark: Bool) -> [String: Any] {
        let colors = isDark ? skin.dark : skin.light, covers = isDark ? skin.coversDark : skin.covers
        func hex(_ use: Skin.Use) -> String { colors[use.rawValue] ?? "#808080" }
        let fonts = (skin.fonts.ui.map { $0.hasPrefix("-") ? $0 : "\"\($0)\"" } + ["sans-serif"]).joined(separator: ", ")
        var theme: [String: Any] = [
            "darkMode": isDark, "background": hex(.page), "fontFamily": fonts, "fontSize": "\(Int((size * 0.88).rounded()))px",
            "primaryColor": hex(.sunk), "primaryTextColor": hex(.ink), "primaryBorderColor": hex(.edge),
            "secondaryColor": hex(.wash), "secondaryTextColor": hex(.washInk), "secondaryBorderColor": hex(.edge),
            "tertiaryColor": hex(.page), "tertiaryTextColor": hex(.ink), "tertiaryBorderColor": hex(.line),
            "mainBkg": hex(.sunk), "nodeBorder": hex(.edge), "nodeTextColor": hex(.ink), "clusterBkg": hex(.page), "clusterBorder": hex(.edge),
            "lineColor": hex(.ink2), "textColor": hex(.ink), "titleColor": hex(.ink), "edgeLabelBackground": hex(.page), "labelTextColor": hex(.ink),
            "noteBkgColor": hex(.wash), "noteTextColor": hex(.washInk), "noteBorderColor": hex(.edge),
            "actorBkg": hex(.sunk), "actorBorder": hex(.edge), "actorTextColor": hex(.ink), "actorLineColor": hex(.edge), "signalColor": hex(.ink2), "signalTextColor": hex(.ink),
            "labelBoxBkgColor": hex(.sunk), "labelBoxBorderColor": hex(.edge), "loopTextColor": hex(.ink), "activationBkgColor": hex(.wash), "activationBorderColor": hex(.edge),
            "sectionBkgColor": hex(.sunk), "altSectionBkgColor": hex(.page), "sectionBkgColor2": hex(.sunk), "gridColor": hex(.line), "todayLineColor": hex(.need),
            "taskBkgColor": covers[0], "taskBorderColor": covers[0], "taskTextColor": hex(.coverInk), "taskTextLightColor": hex(.coverInk), "taskTextOutsideColor": hex(.ink), "taskTextDarkColor": hex(.ink),
            "activeTaskBkgColor": covers[1 % covers.count], "activeTaskBorderColor": covers[1 % covers.count], "doneTaskBkgColor": hex(.line), "doneTaskBorderColor": hex(.edge),
            "critBkgColor": hex(.bad), "critBorderColor": hex(.bad), "pieTitleTextColor": hex(.ink), "pieSectionTextColor": hex(.coverInk), "pieLegendTextColor": hex(.ink),
            "pieStrokeColor": hex(.page), "pieOuterStrokeColor": hex(.page), "pieOpacity": "1", "pieTitleTextSize": "\(Int(size))px", "pieSectionTextSize": "\(Int(size * 0.85))px", "pieLegendTextSize": "\(Int(size * 0.85))px",
        ]
        for index in 0..<12 {
            let color = covers[index % covers.count]
            (theme["pie\(index + 1)"], theme["cScale\(index)"], theme["cScaleLabel\(index)"]) = (color, color, hex(.coverInk))
            if index < 8 { (theme["git\(index)"], theme["gitBranchLabel\(index)"], theme["fillType\(index)"]) = (color, hex(.coverInk), color) }
        }
        theme["xyChart"] = [
            "backgroundColor": hex(.page), "titleColor": hex(.ink), "xAxisLabelColor": hex(.ink2), "yAxisLabelColor": hex(.ink2), "xAxisTitleColor": hex(.ink), "yAxisTitleColor": hex(.ink),
            "xAxisLineColor": hex(.edge), "yAxisLineColor": hex(.edge), "xAxisTickColor": hex(.edge), "yAxisTickColor": hex(.edge), "plotColorPalette": covers.joined(separator: ","),
        ]
        let plain = ["htmlLabels": false, "useMaxWidth": false]
        return [
            "startOnLoad": false, "securityLevel": "strict", "suppressErrorRendering": true, "theme": "base", "themeVariables": theme, "fontFamily": fonts, "htmlLabels": false,
            "flowchart": plain, "sequence": ["useMaxWidth": false], "gantt": ["useMaxWidth": false, "useWidth": 720], "class": plain, "state": plain, "er": ["useMaxWidth": false],
            "pie": ["useMaxWidth": false], "mindmap": ["useMaxWidth": false], "timeline": ["useMaxWidth": false], "journey": ["useMaxWidth": false], "gitGraph": ["useMaxWidth": false],
        ]
    }
}

extension Diagrams: WKNavigationDelegate {
    func webView(_ web: WKWebView, didFinish navigation: WKNavigation!) {
        opening?.resume()
        opening = nil
    }

    func webView(_ web: WKWebView, didFail navigation: WKNavigation!, withError error: any Error) { stop() }
    func webView(_ web: WKWebView, didFailProvisionalNavigation navigation: WKNavigation!, withError error: any Error) { stop() }
    /// 系统收回了内存，下次用到再开。
    func webViewWebContentProcessDidTerminate(_ web: WKWebView) { stop() }

    /// 除了自己那一页，哪里都不去。
    func webView(_ web: WKWebView, decidePolicyFor action: WKNavigationAction) async -> WKNavigationActionPolicy {
        action.request.url?.absoluteString == "about:blank" ? .allow : .cancel
    }
}
