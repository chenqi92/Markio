import Foundation
import MarkioText
#if canImport(Darwin)
import Darwin
#elseif canImport(Glibc)
import Glibc
#endif
#if canImport(FoundationXML)
import FoundationXML
#endif

// MARK: - 网页剪藏：网址归一、内网地址拦截、站点规则、中文正文打分器与落盘

public struct ClipExtraction: Equatable, Sendable {
    public var isBlocked: Bool
    public var blockMessage: String?
    public var normalizedUrl: String
    public var title: String
    public var author: String
    public var site: String
    public var published: String
    public var markdownBody: String
    public var imageUrls: [String]
    public var usedFullPageFallback: Bool

    public init(
        isBlocked: Bool = false,
        blockMessage: String? = nil,
        normalizedUrl: String,
        title: String = "",
        author: String = "",
        site: String = "",
        published: String = "",
        markdownBody: String = "",
        imageUrls: [String] = [],
        usedFullPageFallback: Bool = false
    ) {
        self.isBlocked = isBlocked
        self.blockMessage = blockMessage
        self.normalizedUrl = normalizedUrl
        self.title = title
        self.author = author
        self.site = site
        self.published = published
        self.markdownBody = markdownBody
        self.imageUrls = imageUrls
        self.usedFullPageFallback = usedFullPageFallback
    }
}

public enum DuplicateClipDecision: Equatable, Sendable {
    case none
    case canReplace(existingPath: String)
    case editedLocallyMustSaveBeside(existingPath: String)
}

public struct ClipInboxItem: Codable, Equatable, Sendable {
    public var v: Int
    public var id: String
    public var at: String
    public var via: String
    public var url: String
    public var base: String
    public var title: String
    public var html: String
    public var selection: String

    public init(
        v: Int = 1,
        id: String = UUID().uuidString.lowercased(),
        at: String = "",
        via: String,
        url: String,
        base: String = "",
        title: String = "",
        html: String = "",
        selection: String = ""
    ) {
        self.v = v
        self.id = id
        self.at = at
        self.via = via
        self.url = url
        self.base = base
        self.title = title
        self.html = html
        self.selection = selection
    }
}

/// App Group / 本地收件箱队列：先写临时文件再原子改名，处理失败留着收件可重试。
public final class ClipInboxQueue: @unchecked Sendable {
    public let directoryURL: URL
    private let lock = NSLock()

    public init(directoryURL: URL) {
        self.directoryURL = directoryURL
        try? FileManager.default.createDirectory(at: directoryURL, withIntermediateDirectories: true)
    }

    public func enqueue(_ item: ClipInboxItem) throws {
        let data = try JSONEncoder().encode(item)
        try lock.withLock {
            try FileManager.default.createDirectory(at: directoryURL, withIntermediateDirectories: true)
            let tmp = directoryURL.appendingPathComponent(".tmp-\(item.id).json")
            let dst = directoryURL.appendingPathComponent("clip-\(item.id).json")
            try data.write(to: tmp, options: .atomic)
            if FileManager.default.fileExists(atPath: dst.path) {
                try FileManager.default.removeItem(at: dst)
            }
            try FileManager.default.moveItem(at: tmp, to: dst)
        }
    }

    public func pendingItems() -> [ClipInboxItem] {
        lock.withLock {
            guard let files = try? FileManager.default.contentsOfDirectory(at: directoryURL, includingPropertiesForKeys: nil) else {
                return []
            }
            return files
                .filter { $0.lastPathComponent.hasPrefix("clip-") && $0.pathExtension == "json" }
                .sorted { $0.lastPathComponent < $1.lastPathComponent }
                .compactMap { url in
                    guard let raw = try? Data(contentsOf: url) else { return nil }
                    return try? JSONDecoder().decode(ClipInboxItem.self, from: raw)
                }
        }
    }

    public func markProcessed(id: String) {
        lock.withLock {
            let dst = directoryURL.appendingPathComponent("clip-\(id).json")
            try? FileManager.default.removeItem(at: dst)
        }
    }
}

public enum WebClipper {
    public static let browserOpenMessage = "这个网站要先在浏览器里打开。打开以后用分享，或者用扩展收。"
    public static let maxImagesPerClip = 100
    public static let maxSingleImageBytes = 20 * 1024 * 1024

    private static let trackingParams: Set<String> = [
        "utm_source", "utm_medium", "utm_campaign", "utm_term", "utm_content", "utm_id",
        "spm", "from", "isappinstalled", "chksm", "mpshare", "scene", "srcid",
        "sharer_shareinfo", "sharer_shareid", "share_token", "fbclid", "gclid", "_hsenc", "mkt_tok",
    ]

    /// 网址归一：微信 `/s/<短号>` 去参数，`/s?...` 只留 `__biz, mid, idx, sn`；其余网址去跟踪参数与锚点。
    public static func normalizeUrl(_ raw: String) -> String {
        let unescaped = raw.trimmingCharacters(in: .whitespacesAndNewlines)
            .replacingOccurrences(of: "&amp;", with: "&")
        guard var comp = URLComponents(string: unescaped) else { return unescaped }
        comp.fragment = nil
        let host = (comp.host ?? "").lowercased()
        if host == "mp.weixin.qq.com" {
            let path = comp.path
            if path.hasPrefix("/s/") && path.count > 3 {
                comp.queryItems = nil
                return comp.string ?? unescaped
            }
            if path == "/s", let items = comp.queryItems {
                let keepOrder = ["__biz", "mid", "idx", "sn"]
                var map: [String: String] = [:]
                for it in items where keepOrder.contains(it.name) {
                    if let v = it.value, map[it.name] == nil { map[it.name] = v }
                }
                let kept = keepOrder.compactMap { k -> URLQueryItem? in
                    guard let v = map[k] else { return nil }
                    return URLQueryItem(name: k, value: v)
                }
                comp.queryItems = kept.isEmpty ? nil : kept
                return comp.string ?? unescaped
            }
        }
        if let items = comp.queryItems {
            let filtered = items.filter { item in
                let lower = item.name.lowercased()
                if lower.hasPrefix("utm_") || lower.hasPrefix("sharer_") { return false }
                return !trackingParams.contains(lower)
            }
            comp.queryItems = filtered.isEmpty ? nil : filtered
        }
        return comp.string ?? unescaped
    }

    /// 拒绝本机与内网地址（防 SSRF）。
    public static func isPrivateOrLoopbackHost(_ rawHost: String) -> Bool {
        let host = rawHost.trimmingCharacters(in: CharacterSet(charactersIn: "[]")).lowercased()
        if host.isEmpty || host == "localhost" || host.hasSuffix(".localhost") || host.hasSuffix(".local") || host.hasSuffix(".internal") {
            return true
        }
        if host == "::1" || host == "0:0:0:0:0:0:0:1" || host.hasPrefix("fe80:") || host.hasPrefix("fc") || host.hasPrefix("fd") {
            return true
        }
        let parts = host.split(separator: ".").compactMap { Int($0) }
        if parts.count == 4 && parts.allSatisfy({ (0...255).contains($0) }) {
            let (a, b) = (parts[0], parts[1])
            if a == 0 || a == 10 || a == 127 { return true }
            if a == 169 && b == 254 { return true }
            if a == 172 && (16...31).contains(b) { return true }
            if a == 192 && b == 168 { return true }
            if a == 100 && (64...127).contains(b) { return true }
        }
        return false
    }

    /// 判断微信防盗链占位图（2090 字节 140x140 JPEG）。
    public static func isWeChatAntiHotlinkPlaceholder(_ data: Data) -> Bool {
        if data.count == 2090, data.starts(with: [0xFF, 0xD8]) {
            if let size = ImageSize.of(data), size.width == 140 && size.height == 140 {
                return true
            }
        }
        return false
    }

    /// 核心抽取流水线：解码 -> 容错 HTML 树 -> 验证/登录拦截 -> 站点规则 -> 中文打分器 -> 统一 `HtmlPaste` 转 Markdown。
    public static func extract(
        url: String,
        status: Int = 200,
        rawBytes: Data? = nil,
        html providedHtml: String? = nil,
        contentType: String? = nil,
        baseUrl: String? = nil,
        selectionHtml: String? = nil
    ) -> ClipExtraction {
        let normalized = normalizeUrl(url)
        let html: String
        if let providedHtml {
            html = providedHtml
        } else if let rawBytes {
            html = WebCharset.decode(rawBytes, httpContentType: contentType).text
        } else {
            html = ""
        }

        if let sel = selectionHtml?.trimmingCharacters(in: .whitespacesAndNewlines), !sel.isEmpty {
            let resolvedSel = resolveHtmlUrls(in: sel, pageUrl: url, explicitBase: baseUrl)
            let md = HtmlPaste.convert(resolvedSel).markdown
            let quoted = md.components(separatedBy: "\n").map { $0.isEmpty ? ">" : "> \($0)" }.joined(separator: "\n")
            return ClipExtraction(
                normalizedUrl: normalized,
                title: extractTitleFromDom(MiniDom.parse(html)) ?? "网页摘录",
                markdownBody: "\(quoted)\n\n来源：<\(normalized)>",
                imageUrls: collectMarkdownImages(quoted)
            )
        }

        let lowerUrl = url.lowercased()
        if [401, 403, 429, 503, 521].contains(status) {
            return ClipExtraction(isBlocked: true, blockMessage: browserOpenMessage, normalizedUrl: normalized)
        }
        if lowerUrl.contains("captcha") || lowerUrl.contains("wappoc_appmsgcaptcha")
            || lowerUrl.contains("/login") || lowerUrl.contains("passport.") || lowerUrl.contains("/signin") {
            return ClipExtraction(isBlocked: true, blockMessage: browserOpenMessage, normalizedUrl: normalized)
        }

        let dom = MiniDom.parse(html)
        let wholeText = domText(dom).trimmingCharacters(in: .whitespacesAndNewlines)
        let host = (URL(string: url)?.host ?? "").lowercased()

        // 微信公众平台验证页与异常页判定
        if host == "mp.weixin.qq.com" {
            let jsContent = findFirst(in: dom) { $0.attrs["id"] == "js_content" }
            let hasPicList = html.contains("picture_page_info_list")
            if jsContent == nil && !hasPicList {
                return ClipExtraction(isBlocked: true, blockMessage: browserOpenMessage, normalizedUrl: normalized)
            }
            if wholeText.count < 240 && (wholeText.contains("环境异常") || wholeText.contains("参数错误") || wholeText.contains("已被发布者删除") || wholeText.contains("完成验证后即可继续访问")) {
                return ClipExtraction(isBlocked: true, blockMessage: browserOpenMessage, normalizedUrl: normalized)
            }
        } else if wholeText.count < 200 {
            let gatePhrases = ["安全验证", "环境异常", "请完成验证", "完成验证后即可继续访问", "Just a moment", "JavaScript is not available", "请先登录"]
            if gatePhrases.contains(where: { wholeText.contains($0) }) || html.contains("id=\"zh-zse-ck\"") {
                return ClipExtraction(isBlocked: true, blockMessage: browserOpenMessage, normalizedUrl: normalized)
            }
        }

        let docBase = extractBaseHref(dom) ?? baseUrl

        // 1. 站点专属规则
        if host == "mp.weixin.qq.com" {
            return extractWeChat(dom: dom, rawHtml: html, pageUrl: url, docBase: docBase, normalizedUrl: normalized)
        }
        if host.hasSuffix("zhihu.com") {
            if let res = extractZhihu(dom: dom, pageUrl: url, docBase: docBase, normalizedUrl: normalized) {
                return res
            }
        }
        if host.hasSuffix("jianshu.com") {
            if let res = extractBySelector(dom: dom, pageUrl: url, docBase: docBase, normalizedUrl: normalized, siteFallback: "简书", match: { $0.tag == "article" }) {
                return res
            }
        }
        if host.hasSuffix("csdn.net") {
            if let res = extractBySelector(dom: dom, pageUrl: url, docBase: docBase, normalizedUrl: normalized, siteFallback: "CSDN", match: { $0.attrs["id"] == "content_views" }) {
                return res
            }
        }
        if host.hasSuffix("sspai.com") {
            if let res = extractBySelector(dom: dom, pageUrl: url, docBase: docBase, normalizedUrl: normalized, siteFallback: "少数派", match: { hasClass($0, "wangEditor-txt") || hasClass($0, "article-body") }) {
                return res
            }
        }
        if host.hasSuffix("github.com") {
            if let res = extractBySelector(dom: dom, pageUrl: url, docBase: docBase, normalizedUrl: normalized, siteFallback: "GitHub", match: { hasClass($0, "markdown-body") }) {
                return res
            }
        }

        // 2. 中文正文打分器（Readability 中文改良版）
        return extractWithChineseScorer(dom: dom, pageUrl: url, docBase: docBase, normalizedUrl: normalized)
    }

    /// 组装带 YAML 文件头的剪藏 Markdown 文档。
    public static func formatClippedMarkdown(_ clip: ClipExtraction, clippedDateIso: String, summaryLine: String? = nil) -> String {
        var lines = ["---"]
        if !clip.title.isEmpty { lines.append("title: \(yamlEscape(clip.title))") }
        lines.append("source: \(clip.normalizedUrl)")
        if !clip.author.isEmpty { lines.append("author: \(yamlEscape(clip.author))") }
        if !clip.site.isEmpty { lines.append("site: \(yamlEscape(clip.site))") }
        if !clip.published.isEmpty { lines.append("published: \(clip.published)") }
        lines.append("clipped: \(clippedDateIso)")
        lines.append("---")
        lines.append("")
        if let summary = summaryLine?.trimmingCharacters(in: .whitespacesAndNewlines), !summary.isEmpty {
            lines.append("> \(summary)")
            lines.append("")
        }
        lines.append(clip.markdownBody.trimmingCharacters(in: .whitespacesAndNewlines))
        lines.append("")
        return lines.joined(separator: "\n")
    }

    /// 检查同一归一网址是否已剪藏过：未改过正文才允许“换掉正文”，改过正文只允许“另存一篇”。
    public static func checkDuplicate(
        normalizedUrl: String,
        existingDocs: [(path: String, markdown: String)],
        recordedClipHashes: [String: String] = [:]
    ) -> DuplicateClipDecision {
        for doc in existingDocs {
            let fm = analyze(doc.markdown).front
            if case .text(let src)? = fm?["source"], normalizeUrl(src) == normalizedUrl {
                let currentBodyHash = Digest.hex(Data(stripFrontMatter(doc.markdown).utf8))
                if let originalHash = recordedClipHashes[doc.path], originalHash != currentBodyHash {
                    return .editedLocallyMustSaveBeside(existingPath: doc.path)
                }
                if recordedClipHashes[doc.path] == nil {
                    // 未记录原始散列时保守起见仍看是否有本地编辑痕迹，若未记录则允许询问替换
                    return .canReplace(existingPath: doc.path)
                }
                return .canReplace(existingPath: doc.path)
            }
        }
        return .none
    }

    private static func stripFrontMatter(_ md: String) -> String {
        let lines = md.replacingOccurrences(of: "\r\n", with: "\n").components(separatedBy: "\n")
        if lines.first == "---", let end = lines.dropFirst().firstIndex(of: "---") {
            return lines[(end + 1)...].joined(separator: "\n").trimmingCharacters(in: .whitespacesAndNewlines)
        }
        return md.trimmingCharacters(in: .whitespacesAndNewlines)
    }

    private static func yamlEscape(_ value: String) -> String {
        if value.contains(":") || value.contains("#") || value.contains("\"") || value.hasPrefix("[") || value.hasPrefix("{") {
            let esc = value.replacingOccurrences(of: "\\", with: "\\\\").replacingOccurrences(of: "\"", with: "\\\"")
            return "\"\(esc)\""
        }
        return value
    }

    // MARK: 站点提取细节

    private static func extractWeChat(
        dom: MiniDom.Element,
        rawHtml: String,
        pageUrl: String,
        docBase: String?,
        normalizedUrl: String
    ) -> ClipExtraction {
        let meta = extractMeta(dom)
        let activityTitle = findFirst(in: dom) { $0.attrs["id"] == "activity-name" }.map(domText)?.trimmingCharacters(in: .whitespacesAndNewlines)
        let title = nonEmpty(activityTitle) ?? nonEmpty(meta.ogTitle) ?? nonEmpty(meta.docTitle) ?? "微信文章"
        let jsAuthor = findFirst(in: dom) { $0.attrs["id"] == "js_author_name" }.map(domText)?.trimmingCharacters(in: .whitespacesAndNewlines)
        let author = nonEmpty(jsAuthor) ?? nonEmpty(meta.author) ?? ""
        let jsName = findFirst(in: dom) { $0.attrs["id"] == "js_name" }.map(domText)?.trimmingCharacters(in: .whitespacesAndNewlines)
        let site = nonEmpty(jsName) ?? ""
        let published = extractWeChatPublishDate(rawHtml) ?? meta.published

        var bodyMarkdown = ""
        if let jsContent = findFirst(in: dom, where: { $0.attrs["id"] == "js_content" }) {
            let cleanedEl = transformWeChatNode(jsContent)
            let fragmentHtml = serializeElement(cleanedEl)
            let resolvedHtml = resolveHtmlUrls(in: fragmentHtml, pageUrl: pageUrl, explicitBase: docBase)
            bodyMarkdown = HtmlPaste.convert(resolvedHtml, keepVisibilityHidden: true).markdown
        }
        // 小绿书图片页（item_show_type == 8）从脚本中提取 picture_page_info_list
        if bodyMarkdown.isEmpty && rawHtml.contains("picture_page_info_list") {
            let picUrls = extractWeChatPictureList(rawHtml)
            bodyMarkdown = picUrls.map { "![](\($0))" }.joined(separator: "\n\n")
        }
        bodyMarkdown = stripDuplicateLeadingH1(bodyMarkdown, title: title)
        return ClipExtraction(
            normalizedUrl: normalizedUrl,
            title: title,
            author: author,
            site: site,
            published: published,
            markdownBody: bodyMarkdown,
            imageUrls: collectMarkdownImages(bodyMarkdown)
        )
    }

    private static func transformWeChatNode(_ el: MiniDom.Element) -> MiniDom.Element {
        var copy = el
        // 移除微信自身外层的 visibility:hidden
        if copy.attrs["id"] == "js_content", let st = copy.attrs["style"] {
            copy.attrs["style"] = st
                .replacingOccurrences(of: "visibility: hidden", with: "")
                .replacingOccurrences(of: "visibility:hidden", with: "")
        }
        if copy.tag == "img" {
            for key in ["data-src", "src"] {
                if let val = copy.attrs[key], val.contains("mmbiz.qpic.cn/") {
                    copy.attrs[key] = upgradeWeChatImageUrl(val)
                }
            }
        }
        if copy.tag == "mpvoice", let mediaId = copy.attrs["voice_encode_fileid"], !mediaId.isEmpty {
            let name = copy.attrs["name"] ?? "音频"
            return MiniDom.Element(tag: "p", attrs: [:], children: [
                .element(MiniDom.Element(tag: "a", attrs: ["href": "https://res.wx.qq.com/voice/getvoice?mediaid=\(mediaId)"], children: [.text(name)]))
            ])
        }
        if copy.tag == "iframe", let src = copy.attrs["data-src"] ?? copy.attrs["src"], !src.isEmpty {
            return MiniDom.Element(tag: "p", attrs: [:], children: [
                .element(MiniDom.Element(tag: "a", attrs: ["href": src], children: [.text("视频链接")]))
            ])
        }
        var newChildren: [MiniDom.Node] = []
        for child in copy.children {
            switch child {
            case .text:
                newChildren.append(child)
            case .element(let sub):
                if hasClass(sub, "code-snippet__line-index") { continue }
                newChildren.append(.element(transformWeChatNode(sub)))
            }
        }
        copy.children = newChildren
        return copy
    }

    private static func upgradeWeChatImageUrl(_ url: String) -> String {
        if let range = url.range(of: "/640?") {
            return url.replacingCharacters(in: range, with: "/0?")
        }
        if url.hasSuffix("/640") {
            return String(url.dropLast(4)) + "/0"
        }
        return url
    }

    private static func extractWeChatPublishDate(_ html: String) -> String? {
        for marker in ["var ct = \"", "var ct=\"", "ori_create_time: '", "ori_create_time:'"] {
            if let r = html.range(of: marker) {
                let digits = html[r.upperBound...].prefix { $0.isASCII && $0.isNumber }
                if let sec = TimeInterval(digits), sec > 1_000_000_000 {
                    let date = Date(timeIntervalSince1970: sec)
                    var cal = Calendar(identifier: .gregorian)
                    cal.timeZone = TimeZone(secondsFromGMT: 8 * 3600) ?? .gmt
                    let c = cal.dateComponents([.year, .month, .day], from: date)
                    if let y = c.year, let m = c.month, let d = c.day {
                        return String(format: "%04d-%02d-%02d", y, m, d)
                    }
                }
            }
        }
        return nil
    }

    private static func extractWeChatPictureList(_ html: String) -> [String] {
        var urls: [String] = []
        var searchFrom = html.startIndex
        while let r = html.range(of: "cdn_url:", range: searchFrom..<html.endIndex) {
            searchFrom = r.upperBound
            let rest = html[r.upperBound...].drop { $0 == " " || $0 == "'" || $0 == "\"" }
            let raw = rest.prefix { $0 != "'" && $0 != "\"" && $0 != " " && $0 != "," }
            let u = String(raw).replacingOccurrences(of: "\\x26amp;", with: "&").replacingOccurrences(of: "&amp;", with: "&")
            if u.hasPrefix("http") && !urls.contains(u) {
                urls.append(upgradeWeChatImageUrl(u))
            }
        }
        return urls
    }

    private static func extractZhihu(
        dom: MiniDom.Element,
        pageUrl: String,
        docBase: String?,
        normalizedUrl: String
    ) -> ClipExtraction? {
        guard let rich = findFirst(in: dom, where: { hasClass($0, "RichText") }) else { return nil }
        let meta = extractMeta(dom)
        let title = nonEmpty(meta.ogTitle) ?? stripSiteSuffix(meta.docTitle) ?? "知乎文章"
        let cleaned = transformZhihuNode(rich)
        let resolvedHtml = resolveHtmlUrls(in: serializeElement(cleaned), pageUrl: pageUrl, explicitBase: docBase)
        let md = stripDuplicateLeadingH1(HtmlPaste.convert(resolvedHtml).markdown, title: title)
        return ClipExtraction(
            normalizedUrl: normalizedUrl,
            title: title,
            author: meta.author,
            site: "知乎",
            published: meta.published,
            markdownBody: md,
            imageUrls: collectMarkdownImages(md)
        )
    }

    private static func transformZhihuNode(_ el: MiniDom.Element) -> MiniDom.Element {
        var copy = el
        if copy.tag == "a", let href = copy.attrs["href"], href.contains("link.zhihu.com") {
            if let comp = URLComponents(string: href),
               let target = comp.queryItems?.first(where: { $0.name == "target" })?.value,
               !target.isEmpty {
                copy.attrs["href"] = target
            }
        }
        var out: [MiniDom.Node] = []
        for child in copy.children {
            switch child {
            case .text:
                out.append(child)
            case .element(let sub):
                // 知乎 figure 里紧挨着真实懒加载 img 的 noscript 是重复低清图，直接跳过
                if sub.tag == "noscript" { continue }
                if sub.tag == "a" && sub.attrs["data-draft-type"] == "mcn-link-card" { continue }
                out.append(.element(transformZhihuNode(sub)))
            }
        }
        copy.children = out
        return copy
    }

    private static func extractBySelector(
        dom: MiniDom.Element,
        pageUrl: String,
        docBase: String?,
        normalizedUrl: String,
        siteFallback: String,
        match: (MiniDom.Element) -> Bool
    ) -> ClipExtraction? {
        guard let target = findFirst(in: dom, where: match) else { return nil }
        let meta = extractMeta(dom)
        let title = nonEmpty(meta.ogTitle) ?? stripSiteSuffix(meta.docTitle) ?? siteFallback
        let pruned = pruneNoise(target)
        let resolvedHtml = resolveHtmlUrls(in: serializeElement(pruned), pageUrl: pageUrl, explicitBase: docBase)
        let md = stripDuplicateLeadingH1(HtmlPaste.convert(resolvedHtml).markdown, title: title)
        guard !md.isEmpty else { return nil }
        return ClipExtraction(
            normalizedUrl: normalizedUrl,
            title: title,
            author: meta.author,
            site: nonEmpty(meta.siteName) ?? siteFallback,
            published: meta.published,
            markdownBody: md,
            imageUrls: collectMarkdownImages(md)
        )
    }

    // MARK: 中文正文打分器（12 个汉字 / 25 个字母起评，识别中文逗号顿号句号，按链接占比降权）

    private static func extractWithChineseScorer(
        dom: MiniDom.Element,
        pageUrl: String,
        docBase: String?,
        normalizedUrl: String
    ) -> ClipExtraction {
        let meta = extractMeta(dom)
        let title = nonEmpty(meta.ogTitle) ?? stripSiteSuffix(meta.docTitle) ?? "网页剪藏"
        let bodyRoot = findFirst(in: dom, where: { $0.tag == "body" }) ?? dom
        let cleanedRoot = pruneNoise(bodyRoot)
        let totalChars = countMeaningfulChars(domText(cleanedRoot))

        // 优先检查唯一的 article / [itemprop=articleBody] / main
        let semanticCandidates = collectAll(in: cleanedRoot) { el in
            el.tag == "article" || el.attrs["itemprop"] == "articleBody" || el.tag == "main" || el.attrs["role"] == "main"
        }
        if semanticCandidates.count == 1 && countMeaningfulChars(domText(semanticCandidates[0])) >= 200 {
            let resolved = resolveHtmlUrls(in: serializeElement(semanticCandidates[0]), pageUrl: pageUrl, explicitBase: docBase)
            let md = stripDuplicateLeadingH1(HtmlPaste.convert(resolved).markdown, title: title)
            return ClipExtraction(
                normalizedUrl: normalizedUrl,
                title: title,
                author: meta.author,
                site: meta.siteName,
                published: meta.published,
                markdownBody: md,
                imageUrls: collectMarkdownImages(md)
            )
        }

        // 构建带路径编号的打分树
        let bestElement = pickHighestScoringContainer(cleanedRoot)
        let chosen = bestElement ?? cleanedRoot
        let postCleaned = pruneHighLinkDensityBlocks(chosen)
        let extractedChars = countMeaningfulChars(domText(postCleaned))
        let fallback = (extractedChars < 200 && totalChars > extractedChars * 3)
        let finalEl = fallback ? cleanedRoot : postCleaned
        let resolvedHtml = resolveHtmlUrls(in: serializeElement(finalEl), pageUrl: pageUrl, explicitBase: docBase)
        let md = stripDuplicateLeadingH1(HtmlPaste.convert(resolvedHtml).markdown, title: title)

        return ClipExtraction(
            normalizedUrl: normalizedUrl,
            title: title,
            author: meta.author,
            site: meta.siteName,
            published: meta.published,
            markdownBody: md,
            imageUrls: collectMarkdownImages(md),
            usedFullPageFallback: fallback
        )
    }

    private static let dropTags: Set<String> = [
        "script", "style", "template", "nav", "footer", "aside", "form", "button", "select", "textarea", "dialog",
    ]
    private static let dropRoles: Set<String> = [
        "menu", "menubar", "complementary", "navigation", "alert", "alertdialog", "dialog",
    ]
    private static let negativeTokens = [
        "-ad-", "banner", "breadcrumbs", "combx", "comment", "community", "disqus", "footer", "gdpr",
        "header", "menu", "related", "remark", "replies", "rss", "sidebar", "social", "sponsor",
        "pagination", "pager", "popup", "recommend", "hot-tags",
    ]
    private static let positiveTokens = [
        "article", "body", "column", "content", "entry", "main", "mathjax", "post", "text", "prose",
    ]

    private static func pruneNoise(_ el: MiniDom.Element) -> MiniDom.Element {
        var copy = el
        var out: [MiniDom.Node] = []
        for (idx, child) in copy.children.enumerated() {
            switch child {
            case .text:
                out.append(child)
            case .element(let sub):
                if dropTags.contains(sub.tag) { continue }
                if let role = sub.attrs["role"]?.lowercased(), dropRoles.contains(role) { continue }
                if sub.attrs["hidden"] != nil { continue }
                if let style = sub.attrs["style"]?.lowercased().replacingOccurrences(of: " ", with: ""),
                   style.contains("display:none") {
                    continue
                }
                if sub.tag == "noscript" {
                    // 仅当相邻节点没有 img 时才救出 noscript 里的 img
                    let neighborHasImg = hasAdjacentImg(in: copy.children, around: idx)
                    if !neighborHasImg, let img = findFirst(in: sub, where: { $0.tag == "img" }) {
                        out.append(.element(img))
                    }
                    continue
                }
                if sub.tag != "body" && sub.tag != "a" && isLikelyBoilerplateAttr(sub) {
                    continue
                }
                out.append(.element(pruneNoise(sub)))
            }
        }
        copy.children = out
        return copy
    }

    private static func hasAdjacentImg(in siblings: [MiniDom.Node], around idx: Int) -> Bool {
        for offset in [-1, 1] {
            let j = idx + offset
            guard siblings.indices.contains(j), case .element(let el) = siblings[j] else { continue }
            if el.tag == "img" || findFirst(in: el, where: { $0.tag == "img" }) != nil {
                return true
            }
        }
        return false
    }

    private static func isLikelyBoilerplateAttr(_ el: MiniDom.Element) -> Bool {
        let ident = ((el.attrs["class"] ?? "") + " " + (el.attrs["id"] ?? "")).lowercased()
        guard !ident.trimmingCharacters(in: .whitespaces).isEmpty else { return false }
        let hasNeg = negativeTokens.contains { ident.contains($0) }
        let hasPos = positiveTokens.contains { ident.contains($0) }
        return hasNeg && !hasPos
    }

    private static func classWeight(_ el: MiniDom.Element) -> Double {
        var w = 0.0
        for attr in [el.attrs["class"], el.attrs["id"]] {
            guard let s = attr?.lowercased(), !s.isEmpty else { continue }
            if positiveTokens.contains(where: { s.contains($0) }) { w += 25 }
            if negativeTokens.contains(where: { s.contains($0) }) { w -= 25 }
        }
        switch el.tag {
        case "div", "article", "section": w += 5
        case "pre", "td", "blockquote": w += 3
        case "address", "ol", "ul", "dl", "dd", "dt", "li", "form": w -= 3
        case "h1", "h2", "h3", "h4", "h5", "h6", "th": w -= 5
        default: break
        }
        return w
    }

    private static func pickHighestScoringContainer(_ root: MiniDom.Element) -> MiniDom.Element? {
        var elementsByPath: [[Int]: MiniDom.Element] = [:]
        var scores: [[Int]: Double] = [:]
        let punctSet: Set<Character> = ["，", "、", "。", ",", ";", "；", "：", "！", "？"]
        let blockTags: Set<String> = ["p", "div", "section", "pre", "table", "ul", "ol", "blockquote"]

        func walk(_ el: MiniDom.Element, path: [Int]) {
            elementsByPath[path] = el
            let hasBlockChild = el.children.contains {
                if case .element(let c) = $0 { return blockTags.contains(c.tag) }
                return false
            }
            let isScorableLeaf = ["p", "pre", "td", "blockquote", "li"].contains(el.tag)
                || ((el.tag == "div" || el.tag == "section") && !hasBlockChild)

            if isScorableLeaf {
                let txt = domText(el).trimmingCharacters(in: .whitespacesAndNewlines)
                let hanCount = txt.unicodeScalars.filter { (0x4E00...0x9FFF).contains($0.value) || (0x3400...0x4DBF).contains($0.value) }.count
                let latinCount = txt.unicodeScalars.filter { $0.isASCII && $0.properties.isAlphabetic }.count
                if hanCount >= 12 || latinCount >= 25 {
                    let puncts = txt.filter { punctSet.contains($0) }.count
                    let unitLen = hanCount + latinCount / 2
                    let pts = 1.0 + Double(puncts) + min(Double(unitLen / 50), 3.0)
                    // 向上最多传播 5 层
                    var anc = path
                    for level in 0...5 {
                        guard !anc.isEmpty else { break }
                        anc.removeLast()
                        if scores[anc] == nil, let ancEl = elementsByPath[anc] {
                            scores[anc] = classWeight(ancEl)
                        }
                        let factor: Double = level == 0 ? 1.0 : (level == 1 ? 0.5 : 1.0 / Double((level + 1) * 3))
                        scores[anc, default: 0] += pts * factor
                    }
                }
            }

            for (idx, child) in el.children.enumerated() {
                if case .element(let sub) = child {
                    walk(sub, path: path + [idx])
                }
            }
        }

        walk(root, path: [])
        guard !scores.isEmpty else { return nil }

        // 乘以 (1 - 链接文字占比)
        var bestPath: [Int]?
        var bestScore = -Double.infinity
        for (path, rawScore) in scores {
            guard let el = elementsByPath[path] else { continue }
            let adjusted = rawScore * (1.0 - linkDensity(of: el))
            if adjusted > bestScore {
                bestScore = adjusted
                bestPath = path
            }
        }
        guard var chosenPath = bestPath, let chosenEl = elementsByPath[chosenPath] else { return nil }
        // 若父节点分数更高则上移；同时合并父节点下分数 ≥ 最高分×0.2 的兄弟节点
        if !chosenPath.isEmpty {
            let parentPath = Array(chosenPath.dropLast())
            if let parentEl = elementsByPath[parentPath] {
                let parentAdjusted = (scores[parentPath] ?? -1) * (1.0 - linkDensity(of: parentEl))
                if parentAdjusted >= bestScore {
                    chosenPath = parentPath
                    return parentEl
                }
                let threshold = max(8.0, bestScore * 0.2)
                var mergedChildren: [MiniDom.Node] = []
                for (idx, sibling) in parentEl.children.enumerated() {
                    let sibPath = parentPath + [idx]
                    if sibPath == chosenPath {
                        mergedChildren.append(sibling)
                    } else if case .element(let sibEl) = sibling {
                        let sibScore = (scores[sibPath] ?? 0) * (1.0 - linkDensity(of: sibEl))
                        if sibScore >= threshold || (sibEl.tag == "p" && countMeaningfulChars(domText(sibEl)) >= 20 && linkDensity(of: sibEl) < 0.2) {
                            mergedChildren.append(sibling)
                        }
                    }
                }
                if mergedChildren.count > 1 {
                    return MiniDom.Element(tag: "div", attrs: [:], children: mergedChildren)
                }
            }
        }
        return chosenEl
    }

    private static func pruneHighLinkDensityBlocks(_ el: MiniDom.Element) -> MiniDom.Element {
        var copy = el
        var out: [MiniDom.Node] = []
        for child in copy.children {
            switch child {
            case .text:
                out.append(child)
            case .element(let sub):
                if ["div", "ul", "section", "aside"].contains(sub.tag) {
                    let chars = countMeaningfulChars(domText(sub))
                    if chars < 80 && linkDensity(of: sub) > 0.5 && findFirst(in: sub, where: { $0.tag == "img" }) == nil {
                        continue
                    }
                }
                out.append(.element(pruneHighLinkDensityBlocks(sub)))
            }
        }
        copy.children = out
        return copy
    }

    private static func linkDensity(of el: MiniDom.Element) -> Double {
        let total = max(1, domText(el).trimmingCharacters(in: .whitespacesAndNewlines).count)
        let links = collectAll(in: el) { $0.tag == "a" }
        var linkChars = 0.0
        for a in links {
            let href = a.attrs["href"] ?? ""
            let weight = href.hasPrefix("#") ? 0.3 : 1.0
            linkChars += Double(domText(a).count) * weight
        }
        return min(0.95, linkChars / Double(total))
    }

    private static func countMeaningfulChars(_ s: String) -> Int {
        s.unicodeScalars.reduce(0) { acc, sc in
            if sc.properties.isWhitespace { return acc }
            if (0x4E00...0x9FFF).contains(sc.value) { return acc + 2 }
            return acc + 1
        }
    }

    // MARK: 元数据、相对地址补全与 DOM 辅助

    private struct PageMeta {
        var docTitle = ""
        var ogTitle = ""
        var author = ""
        var siteName = ""
        var published = ""
    }

    private static func extractMeta(_ dom: MiniDom.Element) -> PageMeta {
        var m = PageMeta()
        if let t = findFirst(in: dom, where: { $0.tag == "title" }) {
            m.docTitle = domText(t).trimmingCharacters(in: .whitespacesAndNewlines)
        }
        for el in collectAll(in: dom, where: { $0.tag == "meta" }) {
            let key = (el.attrs["property"] ?? el.attrs["name"] ?? "").lowercased()
            let content = (el.attrs["content"] ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
            guard !content.isEmpty else { continue }
            switch key {
            case "og:title", "twitter:title":
                if m.ogTitle.isEmpty { m.ogTitle = content }
            case "author", "article:author", "dc.creator":
                if m.author.isEmpty { m.author = content }
            case "og:site_name":
                if content != "微信公众平台" && m.siteName.isEmpty { m.siteName = content }
            case "article:published_time", "bytedance:published_time", "pubdate", "dc.date":
                if m.published.isEmpty { m.published = String(content.prefix(10)) }
            default:
                break
            }
        }
        return m
    }

    private static func extractTitleFromDom(_ dom: MiniDom.Element) -> String? {
        let m = extractMeta(dom)
        return nonEmpty(m.ogTitle) ?? stripSiteSuffix(m.docTitle)
    }

    private static func stripSiteSuffix(_ raw: String) -> String? {
        let s = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !s.isEmpty else { return nil }
        for sep in [" - ", " – ", " — ", " | ", "_"] {
            if let r = s.range(of: sep, options: .backwards) {
                let left = String(s[..<r.lowerBound]).trimmingCharacters(in: .whitespaces)
                if left.count >= 2 { return left }
            }
        }
        return s
    }

    private static func nonEmpty(_ s: String?) -> String? {
        guard let v = s?.trimmingCharacters(in: .whitespacesAndNewlines), !v.isEmpty else { return nil }
        return v
    }

    private static func extractBaseHref(_ dom: MiniDom.Element) -> String? {
        findFirst(in: dom) { $0.tag == "base" && ($0.attrs["href"]?.isEmpty == false) }?.attrs["href"]
    }

    fileprivate static func resolveRelativeUrl(_ raw: String, pageUrl: String, explicitBase: String? = nil) -> String {
        let trimmed = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        if trimmed.isEmpty || trimmed.hasPrefix("#") || trimmed.lowercased().hasPrefix("data:") || trimmed.lowercased().hasPrefix("mailto:") || trimmed.lowercased().hasPrefix("javascript:") {
            return trimmed
        }
        if trimmed.hasPrefix("http://") || trimmed.hasPrefix("https://") {
            return trimmed
        }
        let page = URL(string: pageUrl)
        if trimmed.hasPrefix("//") {
            let scheme = page?.scheme ?? "https"
            return "\(scheme):\(trimmed)"
        }
        var base = page
        if let explicitBase, !explicitBase.isEmpty {
            if let absBase = URL(string: explicitBase), absBase.scheme != nil {
                base = absBase
            } else if let page, let relBase = URL(string: explicitBase, relativeTo: page)?.absoluteURL {
                base = relBase
            }
        }
        if let base, let resolved = URL(string: trimmed, relativeTo: base)?.absoluteURL {
            return resolved.absoluteString
        }
        return trimmed
    }

    private static func resolveHtmlUrls(in html: String, pageUrl: String, explicitBase: String?) -> String {
        let root = MiniDom.parse(html)
        func walk(_ el: MiniDom.Element) -> MiniDom.Element {
            var copy = el
            if copy.tag == "a", let href = copy.attrs["href"], !href.isEmpty {
                if href.hasPrefix("#") {
                    copy.attrs.removeValue(forKey: "href")
                } else {
                    copy.attrs["href"] = resolveRelativeUrl(href, pageUrl: pageUrl, explicitBase: explicitBase)
                }
            }
            if copy.tag == "img" {
                for attr in ["data-current-src", "currentsrc", "data-original", "data-original-src", "data-actualsrc", "data-src", "data-lazy-src", "src"] {
                    if let val = copy.attrs[attr], !val.isEmpty, !val.lowercased().hasPrefix("data:") {
                        copy.attrs[attr] = resolveRelativeUrl(val, pageUrl: pageUrl, explicitBase: explicitBase)
                    }
                }
            }
            copy.children = copy.children.map {
                switch $0 {
                case .text: return $0
                case .element(let sub): return .element(walk(sub))
                }
            }
            return copy
        }
        return serializeChildren(walk(root).children)
    }

    private static func stripDuplicateLeadingH1(_ md: String, title: String) -> String {
        let trimmed = md.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !title.isEmpty else { return trimmed }
        var lines = trimmed.components(separatedBy: "\n")
        if let first = lines.first, first.hasPrefix("# ") {
            let h1 = first.dropFirst(2).trimmingCharacters(in: .whitespaces)
            if h1 == title {
                lines.removeFirst()
                return lines.joined(separator: "\n").trimmingCharacters(in: .whitespacesAndNewlines)
            }
        }
        return trimmed
    }

    private static func collectMarkdownImages(_ md: String) -> [String] {
        var urls: [String] = []
        for link in analyze(md).links where link.kind == .image && link.isExternal {
            if !urls.contains(link.target), urls.count < maxImagesPerClip {
                urls.append(link.target)
            }
        }
        return urls
    }

    static func hasClass(_ el: MiniDom.Element, _ token: String) -> Bool {
        guard let cls = el.attrs["class"]?.lowercased() else { return false }
        let target = token.lowercased()
        return cls.split(whereSeparator: \.isWhitespace).contains { $0 == target }
    }

    static func findFirst(in root: MiniDom.Element, where predicate: (MiniDom.Element) -> Bool) -> MiniDom.Element? {
        if predicate(root) { return root }
        for child in root.children {
            if case .element(let sub) = child, let found = findFirst(in: sub, where: predicate) {
                return found
            }
        }
        return nil
    }

    static func collectAll(in root: MiniDom.Element, where predicate: (MiniDom.Element) -> Bool) -> [MiniDom.Element] {
        var list: [MiniDom.Element] = []
        func visit(_ el: MiniDom.Element) {
            if predicate(el) { list.append(el) }
            for child in el.children {
                if case .element(let sub) = child { visit(sub) }
            }
        }
        visit(root)
        return list
    }

    static func domText(_ el: MiniDom.Element) -> String {
        var out = ""
        for child in el.children {
            switch child {
            case .text(let t): out += t
            case .element(let sub): out += domText(sub)
            }
        }
        return out
    }

    private static let voidHtmlTags: Set<String> = [
        "area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "param", "source", "track", "wbr",
    ]

    fileprivate static func serializeElement(_ el: MiniDom.Element) -> String {
        if el.tag == "root" { return serializeChildren(el.children) }
        var attrs = ""
        for k in el.attrs.keys.sorted() {
            attrs += " \(k)=\"\((el.attrs[k] ?? "").webSafe)\""
        }
        if voidHtmlTags.contains(el.tag) {
            return "<\(el.tag)\(attrs)/>"
        }
        return "<\(el.tag)\(attrs)>\(serializeChildren(el.children))</\(el.tag)>"
    }

    fileprivate static func serializeChildren(_ nodes: [MiniDom.Node]) -> String {
        var out = ""
        for n in nodes {
            switch n {
            case .text(let t): out += t.webSafe
            case .element(let sub): out += serializeElement(sub)
            }
        }
        return out
    }
}

// MARK: - 本机剪藏回环端口服务（默认关，只听 `127.0.0.1` 的 `27182..27186`，六位码配对，只写不读）

public struct PairedClipExtension: Codable, Equatable, Sendable, Identifiable {
    public var id: String
    public var extensionName: String
    public var tokenHash: String
    public var pairedAt: Date

    public init(id: String, extensionName: String, tokenHash: String, pairedAt: Date = .now) {
        self.id = id
        self.extensionName = extensionName
        self.tokenHash = tokenHash
        self.pairedAt = pairedAt
    }
}

public struct PendingClipPairSession: Equatable, Sendable {
    public var pairId: String
    public var code: String
    public var extensionName: String
    public var approved: Bool
    public var expiresAt: Date
}

public final class ClipLoopbackServer: @unchecked Sendable {
    public static let candidatePorts = [27182, 27183, 27184, 27185, 27186]
    public static let maxPayloadBytes = 20 * 1024 * 1024

    private let lock = NSLock()
    private var listenFd: Int32 = -1
    private var boundPort: Int = 0
    private var acceptThread: Thread?
    private var pendingPairs: [String: PendingClipPairSession] = [:]
    private var pairedExtensions: [PairedClipExtension] = []
    private let stateFileURL: URL?
    private let onPairRequested: (@Sendable (PendingClipPairSession) -> Void)?
    private let onSaveClip: @Sendable (ClipInboxItem) throws -> String

    public init(
        stateFileURL: URL? = nil,
        onPairRequested: (@Sendable (PendingClipPairSession) -> Void)? = nil,
        onSaveClip: @escaping @Sendable (ClipInboxItem) throws -> String
    ) {
        self.stateFileURL = stateFileURL
        self.onPairRequested = onPairRequested
        self.onSaveClip = onSaveClip
        if let url = stateFileURL, let raw = try? Data(contentsOf: url),
           let saved = try? JSONDecoder().decode([PairedClipExtension].self, from: raw) {
            self.pairedExtensions = saved
        }
    }

    deinit {
        stop()
    }

    public var isRunning: Bool { lock.withLock { listenFd >= 0 } }
    public var port: Int { lock.withLock { boundPort } }
    public var pairedList: [PairedClipExtension] { lock.withLock { pairedExtensions } }
    public var currentPendingPair: PendingClipPairSession? {
        let nowTs = Date.now.timeIntervalSinceReferenceDate
        return lock.withLock {
            pendingPairs.values.first { $0.expiresAt.timeIntervalSinceReferenceDate > nowTs }
        }
    }

    @discardableResult
    public func start(preferredPorts: [Int] = ClipLoopbackServer.candidatePorts) throws -> Int {
        if let runningPort = lock.withLock({ listenFd >= 0 ? boundPort : nil }) {
            return runningPort
        }
        var chosenFd: Int32 = -1
        var chosenPort = 0

        for candidate in preferredPorts {
            let fd = socket(AF_INET, SOCK_STREAM, 0)
            guard fd >= 0 else { continue }
            var yes: Int32 = 1
            _ = setsockopt(fd, SOL_SOCKET, SO_REUSEADDR, &yes, socklen_t(MemoryLayout<Int32>.size))

            var addr = sockaddr_in()
            #if canImport(Darwin)
            addr.sin_len = UInt8(MemoryLayout<sockaddr_in>.size)
            #endif
            addr.sin_family = sa_family_t(AF_INET)
            addr.sin_port = UInt16(candidate).bigEndian
            addr.sin_addr = in_addr(s_addr: UInt32(0x7F00_0001).bigEndian) // 严格只绑 127.0.0.1

            let bindRc = withUnsafePointer(to: &addr) { ptr in
                ptr.withMemoryRebound(to: sockaddr.self, capacity: 1) { sa in
                    bind(fd, sa, socklen_t(MemoryLayout<sockaddr_in>.size))
                }
            }
            if bindRc == 0 && listen(fd, 16) == 0 {
                if candidate == 0 {
                    var outAddr = sockaddr_in()
                    var len = socklen_t(MemoryLayout<sockaddr_in>.size)
                    _ = withUnsafeMutablePointer(to: &outAddr) { ptr in
                        ptr.withMemoryRebound(to: sockaddr.self, capacity: 1) { sa in
                            getsockname(fd, sa, &len)
                        }
                    }
                    chosenPort = Int(UInt16(bigEndian: outAddr.sin_port))
                } else {
                    chosenPort = candidate
                }
                chosenFd = fd
                break
            }
            _ = close(fd)
        }

        guard chosenFd >= 0 else {
            throw ImportTrouble.corrupted("本机剪藏端口（27182–27186）均被占用")
        }

        lock.withLock {
            self.listenFd = chosenFd
            self.boundPort = chosenPort
        }

        let finalFd = chosenFd
        let thread = Thread { [weak self] in
            self?.acceptLoop(serverFd: finalFd)
        }
        thread.name = "com.welape.markio.clip-loopback"
        lock.withLock { self.acceptThread = thread }
        thread.start()
        return chosenPort
    }

    public func stop() {
        let fd = lock.withLock { () -> Int32 in
            let old = listenFd
            listenFd = -1
            boundPort = 0
            acceptThread = nil
            return old
        }
        if fd >= 0 {
            _ = shutdown(fd, SHUT_RDWR)
            _ = close(fd)
        }
    }

    public func approvePairing(pairId: String) {
        lock.withLock {
            if var s = pendingPairs[pairId] {
                s.approved = true
                pendingPairs[pairId] = s
            }
        }
    }

    public func revokePairedExtension(id: String) {
        lock.withLock {
            pairedExtensions.removeAll { $0.id == id }
            persistPairedLocked()
        }
    }

    /// 直接注入请求字节流处理，既供回环 socket 使用，也供确定性安全单测直接调用。
    public func handleHttpRequest(
        method: String,
        path: String,
        headers: [String: String],
        body: Data,
        activePort: Int? = nil
    ) -> (status: Int, headers: [String: String], body: Data) {
        let portToCheck = activePort ?? lock.withLock { boundPort }
        let hostHeader = (headers["host"] ?? "").trimmingCharacters(in: .whitespaces)
        if hostHeader != "127.0.0.1:\(portToCheck)" {
            return jsonReply(403, ["error": "Host 头不合法，拒绝访问"])
        }

        let origin = (headers["origin"] ?? "").trimmingCharacters(in: .whitespaces)
        let isAllowedExtensionOrigin = origin.hasPrefix("chrome-extension://") || origin.hasPrefix("moz-extension://")

        // CORS 预检（绝不返回 `*`，只回显合法浏览器扩展 Origin）
        if method == "OPTIONS" {
            guard isAllowedExtensionOrigin else {
                return jsonReply(403, ["error": "Origin 不受信任"])
            }
            return (204, [
                "Access-Control-Allow-Origin": origin,
                "Access-Control-Allow-Methods": "GET, POST, OPTIONS",
                "Access-Control-Allow-Headers": "Authorization, Content-Type",
            ], Data())
        }

        var extraHeaders: [String: String] = [:]
        if isAllowedExtensionOrigin {
            extraHeaders["Access-Control-Allow-Origin"] = origin
        }

        if method == "GET" && path == "/clip/health" {
            let hasPaired = lock.withLock { !pairedExtensions.isEmpty }
            return jsonReply(200, ["app": "markio", "protocol": 1, "paired": hasPaired], extraHeaders: extraHeaders)
        }

        // 写接口一律要求扩展 Origin 与 application/json
        guard isAllowedExtensionOrigin else {
            return jsonReply(403, ["error": "只允许浏览器剪藏扩展访问"], extraHeaders: extraHeaders)
        }
        let ct = (headers["content-type"] ?? "").lowercased()
        guard method == "POST", ct.hasPrefix("application/json") else {
            return jsonReply(415, ["error": "请求格式须为 application/json"], extraHeaders: extraHeaders)
        }
        guard body.count <= Self.maxPayloadBytes else {
            return jsonReply(413, ["error": "剪藏内容超过 20 MB 上限"], extraHeaders: extraHeaders)
        }

        if path == "/clip/pair/start" {
            let payload = (try? JSONSerialization.jsonObject(with: body)) as? [String: Any]
            let extName = (payload?["extension"] as? String)?.trimmingCharacters(in: .whitespacesAndNewlines) ?? "Markio Web Clipper"
            let pairId = UUID().uuidString.lowercased()
            let code = String(format: "%06d", Int.random(in: 0...999_999))
            let session = PendingClipPairSession(
                pairId: pairId,
                code: code,
                extensionName: extName,
                approved: false,
                expiresAt: Date(timeIntervalSinceNow: 120)
            )
            lock.withLock { pendingPairs[pairId] = session }
            onPairRequested?(session)
            return jsonReply(200, ["pairId": pairId, "code": code], extraHeaders: extraHeaders)
        }

        if path == "/clip/pair/confirm" {
            guard let payload = (try? JSONSerialization.jsonObject(with: body)) as? [String: Any],
                  let pairId = payload["pairId"] as? String else {
                return jsonReply(400, ["error": "缺少 pairId"], extraHeaders: extraHeaders)
            }
            let nowTs = Date.now.timeIntervalSinceReferenceDate
            enum ConfirmState { case missing, expired, pending, approved(PendingClipPairSession) }
            let state: ConfirmState = lock.withLock {
                guard let s = pendingPairs[pairId] else { return .missing }
                if s.expiresAt.timeIntervalSinceReferenceDate < nowTs {
                    pendingPairs.removeValue(forKey: pairId)
                    return .expired
                }
                if !s.approved { return .pending }
                pendingPairs.removeValue(forKey: pairId)
                return .approved(s)
            }
            switch state {
            case .missing, .expired:
                return jsonReply(410, ["error": "配对已过期，请重新发起"], extraHeaders: extraHeaders)
            case .pending:
                return jsonReply(202, ["status": "pending"], extraHeaders: extraHeaders)
            case .approved(let s):
                var rawBytes = [UInt8](repeating: 0, count: 32)
                for i in rawBytes.indices { rawBytes[i] = UInt8.random(in: 0...255) }
                let token = rawBytes.map { String(format: "%02x", $0) }.joined()
                let tokenHash = Digest.hex(Data(token.utf8))
                let entry = PairedClipExtension(id: UUID().uuidString.lowercased(), extensionName: s.extensionName, tokenHash: tokenHash)
                lock.withLock {
                    pairedExtensions.append(entry)
                    persistPairedLocked()
                }
                return jsonReply(200, ["status": "approved", "token": token], extraHeaders: extraHeaders)
            }
        }

        if path == "/clip/save" {
            let auth = headers["authorization"] ?? ""
            guard auth.hasPrefix("Bearer ") else {
                return jsonReply(401, ["error": "未配对或缺少口令"], extraHeaders: extraHeaders)
            }
            let token = String(auth.dropFirst("Bearer ".count)).trimmingCharacters(in: .whitespaces)
            let tokenHash = Digest.hex(Data(token.utf8))
            let valid = lock.withLock { pairedExtensions.contains { $0.tokenHash == tokenHash } }
            guard valid else {
                return jsonReply(401, ["error": "配对口令无效或已撤销"], extraHeaders: extraHeaders)
            }
            guard let obj = (try? JSONSerialization.jsonObject(with: body)) as? [String: Any],
                  let url = obj["url"] as? String, !url.isEmpty else {
                return jsonReply(400, ["error": "缺少网页网址"], extraHeaders: extraHeaders)
            }
            let item = ClipInboxItem(
                via: "extension",
                url: url,
                base: (obj["base"] as? String) ?? url,
                title: (obj["title"] as? String) ?? "",
                html: (obj["html"] as? String) ?? "",
                selection: (obj["selection"] as? String) ?? ""
            )
            do {
                let savedPath = try onSaveClip(item)
                return jsonReply(200, ["ok": true, "path": savedPath], extraHeaders: extraHeaders)
            } catch {
                return jsonReply(422, ["error": error.localizedDescription], extraHeaders: extraHeaders)
            }
        }

        return jsonReply(404, ["error": "未知接口"], extraHeaders: extraHeaders)
    }

    private func persistPairedLocked() {
        guard let url = stateFileURL else { return }
        if let data = try? JSONEncoder().encode(pairedExtensions) {
            try? FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
            try? data.write(to: url, options: .atomic)
        }
    }

    private func jsonReply(_ status: Int, _ dict: [String: Any], extraHeaders: [String: String] = [:]) -> (Int, [String: String], Data) {
        let data = (try? JSONSerialization.data(withJSONObject: dict)) ?? Data("{}".utf8)
        var hdrs = extraHeaders
        hdrs["Content-Type"] = "application/json; charset=utf-8"
        return (status, hdrs, data)
    }

    private func acceptLoop(serverFd: Int32) {
        while true {
            var clientAddr = sockaddr_in()
            var len = socklen_t(MemoryLayout<sockaddr_in>.size)
            let clientFd = withUnsafeMutablePointer(to: &clientAddr) { ptr in
                ptr.withMemoryRebound(to: sockaddr.self, capacity: 1) { sa in
                    accept(serverFd, sa, &len)
                }
            }
            if clientFd < 0 { break }
            #if canImport(Darwin)
            var noSigPipe: Int32 = 1
            _ = setsockopt(clientFd, SOL_SOCKET, SO_NOSIGPIPE, &noSigPipe, socklen_t(MemoryLayout<Int32>.size))
            #endif
            handleClientSocket(clientFd)
        }
    }

    private func handleClientSocket(_ fd: Int32) {
        defer { _ = close(fd) }
        var tv = timeval(tv_sec: 10, tv_usec: 0)
        _ = setsockopt(fd, SOL_SOCKET, SO_RCVTIMEO, &tv, socklen_t(MemoryLayout<timeval>.size))

        var buffer = Data()
        var chunk = [UInt8](repeating: 0, count: 16_384)
        var headerEndOffset: Int?
        var expectedBodyBytes = 0

        while buffer.count <= Self.maxPayloadBytes + 65_536 {
            let n = recv(fd, &chunk, chunk.count, 0)
            if n <= 0 { break }
            buffer.append(chunk, count: n)
            if headerEndOffset == nil, let sep = buffer.range(of: Data("\r\n\r\n".utf8)) {
                headerEndOffset = sep.upperBound
                let headStr = String(decoding: buffer[..<sep.lowerBound], as: UTF8.self)
                for line in headStr.components(separatedBy: "\r\n").dropFirst() {
                    let parts = line.split(separator: ":", maxSplits: 1)
                    if parts.count == 2 && parts[0].trimmingCharacters(in: .whitespaces).lowercased() == "content-length" {
                        expectedBodyBytes = Int(parts[1].trimmingCharacters(in: .whitespaces)) ?? 0
                    }
                }
            }
            if let hEnd = headerEndOffset, buffer.count - hEnd >= expectedBodyBytes {
                break
            }
        }

        guard let hEnd = headerEndOffset else { return }
        let headStr = String(decoding: buffer[..<(hEnd - 4)], as: UTF8.self)
        let lines = headStr.components(separatedBy: "\r\n")
        guard let reqLine = lines.first else { return }
        let reqParts = reqLine.split(separator: " ")
        guard reqParts.count >= 2 else { return }
        let method = String(reqParts[0])
        let fullTarget = String(reqParts[1])
        let pathOnly = String(fullTarget.split(separator: "?").first ?? Substring(fullTarget))

        var headers: [String: String] = [:]
        for line in lines.dropFirst() {
            let kv = line.split(separator: ":", maxSplits: 1)
            if kv.count == 2 {
                headers[kv[0].trimmingCharacters(in: .whitespaces).lowercased()] = kv[1].trimmingCharacters(in: .whitespaces)
            }
        }
        let body = Data(buffer[hEnd..<min(buffer.count, hEnd + expectedBodyBytes)])
        let reply = handleHttpRequest(method: method, path: pathOnly, headers: headers, body: body)
        writeHttpResponse(fd: fd, status: reply.status, headers: reply.headers, body: reply.body)
    }

    private func writeHttpResponse(fd: Int32, status: Int, headers: [String: String], body: Data) {
        let phrase = switch status {
        case 200: "OK"
        case 202: "Accepted"
        case 204: "No Content"
        case 400: "Bad Request"
        case 401: "Unauthorized"
        case 403: "Forbidden"
        case 404: "Not Found"
        case 410: "Gone"
        case 413: "Payload Too Large"
        case 415: "Unsupported Media Type"
        case 422: "Unprocessable Entity"
        default: "Error"
        }
        var resp = "HTTP/1.1 \(status) \(phrase)\r\nConnection: close\r\nContent-Length: \(body.count)\r\n"
        for (k, v) in headers {
            resp += "\(k): \(v)\r\n"
        }
        resp += "\r\n"
        var out = Data(resp.utf8)
        out.append(body)
        out.withUnsafeBytes { raw in
            guard let base = raw.baseAddress else { return }
            var sent = 0
            while sent < out.count {
                let w = send(fd, base.advanced(by: sent), out.count - sent, 0)
                if w <= 0 { break }
                sent += w
            }
        }
    }
}

// MARK: - 订阅（RSS 2.0 / RSS 1.0 RDF / Atom 1.0 / JSON Feed 1.1 / OPML 2.0 / 发现 / 缓存退避）

public struct FeedItem: Codable, Equatable, Sendable, Identifiable {
    public var id: String
    public var feedUrl: String
    public var title: String
    public var url: String
    public var author: String
    public var publishedAt: Date
    public var contentHtml: String
    public var markdown: String
    public var isRead: Bool
    public var readAt: Date?
    public var isStarred: Bool

    public init(
        id: String,
        feedUrl: String,
        title: String,
        url: String,
        author: String = "",
        publishedAt: Date = .now,
        contentHtml: String = "",
        markdown: String = "",
        isRead: Bool = false,
        readAt: Date? = nil,
        isStarred: Bool = false
    ) {
        self.id = id
        self.feedUrl = feedUrl
        self.title = title
        self.url = url
        self.author = author
        self.publishedAt = publishedAt
        self.contentHtml = contentHtml
        self.markdown = markdown
        self.isRead = isRead
        self.readAt = readAt
        self.isStarred = isStarred
    }
}

public struct ParsedFeed: Equatable, Sendable {
    public var title: String
    public var siteUrl: String
    public var ttlMinutes: Int?
    public var items: [FeedItem]

    public init(title: String, siteUrl: String, ttlMinutes: Int? = nil, items: [FeedItem]) {
        self.title = title
        self.siteUrl = siteUrl
        self.ttlMinutes = ttlMinutes
        self.items = items
    }
}

public struct FeedSubscription: Codable, Equatable, Sendable, Identifiable {
    public var id: String { feedUrl }
    public var title: String
    public var feedUrl: String
    public var siteUrl: String
    public var group: String
    public var etag: String?
    public var lastModified: String?
    public var lastBodyHash: String?
    public var nextFetchAt: Date
    public var consecutiveFailures: Int
    public var firstFailureAt: Date?
    public var isGone: Bool
    public var lastError: String?

    public init(
        title: String,
        feedUrl: String,
        siteUrl: String = "",
        group: String = "",
        etag: String? = nil,
        lastModified: String? = nil,
        lastBodyHash: String? = nil,
        nextFetchAt: Date = .distantPast,
        consecutiveFailures: Int = 0,
        firstFailureAt: Date? = nil,
        isGone: Bool = false,
        lastError: String? = nil
    ) {
        self.title = title
        self.feedUrl = feedUrl
        self.siteUrl = siteUrl
        self.group = group
        self.etag = etag
        self.lastModified = lastModified
        self.lastBodyHash = lastBodyHash
        self.nextFetchAt = nextFetchAt
        self.consecutiveFailures = consecutiveFailures
        self.firstFailureAt = firstFailureAt
        self.isGone = isGone
        self.lastError = lastError
    }
}

public enum FeedEngine {
    public static let commonFeedPaths = ["/feed", "/rss", "/atom.xml", "/index.xml", "/feed.xml", "/feed.json"]

    public static func parseFeed(data: Data, baseUrl: String, httpContentType: String? = nil) throws -> ParsedFeed {
        let decoded = WebCharset.decode(data, httpContentType: httpContentType).text
        return try parseFeed(raw: decoded, baseUrl: baseUrl)
    }

    public static func parseFeed(raw: String, baseUrl: String) throws -> ParsedFeed {
        let trimmed = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else {
            throw ImportTrouble.corrupted("订阅内容为空")
        }
        if trimmed.hasPrefix("{") {
            return try parseJsonFeed(trimmed, baseUrl: baseUrl)
        }
        guard let firstLt = trimmed.firstIndex(of: "<") else {
            throw ImportTrouble.corrupted("不是有效的订阅格式")
        }
        let xmlSlice = String(trimmed[firstLt...])
        let withoutDecl = stripXmlDeclaration(xmlSlice)
        if let parsed = try? parseXmlFeedOnce(withoutDecl, baseUrl: baseUrl) {
            return parsed
        }
        let repaired = repairDirtyXml(withoutDecl)
        return try parseXmlFeedOnce(repaired, baseUrl: baseUrl)
    }

    // MARK: OPML 2.0 进出

    public static func parseOpml(_ raw: String) throws -> [FeedSubscription] {
        let withoutDecl = stripXmlDeclaration(raw)
        let repaired = repairDirtyXml(withoutDecl)
        let handler = OpmlSaxHandler()
        let parser = XMLParser(data: Data(repaired.utf8))
        parser.shouldResolveExternalEntities = false
        parser.delegate = handler
        guard parser.parse() else {
            throw ImportTrouble.corrupted("OPML 解析失败")
        }
        var seen: Set<String> = []
        var out: [FeedSubscription] = []
        for sub in handler.subscriptions {
            guard !seen.contains(sub.feedUrl) else { continue }
            seen.insert(sub.feedUrl)
            out.append(sub)
        }
        return out
    }

    public static func exportOpml(title: String = "Markio 订阅", subscriptions: [FeedSubscription]) -> String {
        var byGroup: [String: [FeedSubscription]] = [:]
        var groupOrder: [String] = []
        for sub in subscriptions {
            if byGroup[sub.group] == nil { groupOrder.append(sub.group) }
            byGroup[sub.group, default: []].append(sub)
        }
        var out = "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<opml version=\"2.0\"><head><title>\(title.webSafe)</title></head><body>\n"
        for g in groupOrder {
            let list = byGroup[g] ?? []
            if g.isEmpty {
                for s in list { out += opmlOutlineLine(s) }
            } else {
                out += "  <outline text=\"\(g.webSafe)\" title=\"\(g.webSafe)\">\n"
                for s in list { out += "  " + opmlOutlineLine(s) }
                out += "  </outline>\n"
            }
        }
        out += "</body></opml>\n"
        return out
    }

    private static func opmlOutlineLine(_ s: FeedSubscription) -> String {
        let htmlAttr = s.siteUrl.isEmpty ? "" : " htmlUrl=\"\(s.siteUrl.webSafe)\""
        return "  <outline type=\"rss\" text=\"\(s.title.webSafe)\" title=\"\(s.title.webSafe)\" xmlUrl=\"\(s.feedUrl.webSafe)\"\(htmlAttr)/>\n"
    }

    // MARK: 网页订阅地址自动发现

    public static func discoverFeedUrls(inHtml html: String, pageUrl: String) -> [(title: String, url: String)] {
        let dom = MiniDom.parse(html)
        let baseHref = WebClipper.findFirst(in: dom) { $0.tag == "base" && ($0.attrs["href"]?.isEmpty == false) }?.attrs["href"]
        let feedMimes: Set<String> = [
            "application/rss+xml", "application/atom+xml", "application/feed+json", "application/json",
        ]
        var found: [(title: String, url: String)] = []
        for link in WebClipper.collectAll(in: dom, where: { $0.tag == "link" }) {
            let rels = (link.attrs["rel"] ?? "").lowercased().split(whereSeparator: \.isWhitespace)
            guard rels.contains("alternate") else { continue }
            let mime = (link.attrs["type"] ?? "").lowercased().split(separator: ";").first.map(String.init) ?? ""
            guard feedMimes.contains(mime), let href = link.attrs["href"], !href.isEmpty else { continue }
            let resolved = WebClipper.resolveRelativeUrl(href, pageUrl: pageUrl, explicitBase: baseHref)
            if !found.contains(where: { $0.url == resolved }) {
                found.append((link.attrs["title"] ?? "", resolved))
            }
        }
        return found
    }

    // MARK: JSON Feed 1.1

    private static func parseJsonFeed(_ raw: String, baseUrl: String) throws -> ParsedFeed {
        guard let obj = (try? JSONSerialization.jsonObject(with: Data(raw.utf8))) as? [String: Any],
              let version = obj["version"] as? String,
              version.hasPrefix("https://jsonfeed.org/version/") else {
            throw ImportTrouble.corrupted("不是合法的 JSON Feed")
        }
        let feedTitle = (obj["title"] as? String)?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
        let homeUrl = (obj["home_page_url"] as? String).map { WebClipper.resolveRelativeUrl($0, pageUrl: baseUrl) } ?? ""
        let rawItems = (obj["items"] as? [[String: Any]]) ?? []
        var items: [FeedItem] = []

        for it in rawItems {
            let idStr: String?
            if let s = it["id"] as? String, !s.isEmpty { idStr = s }
            else if let n = it["id"] as? NSNumber { idStr = n.stringValue }
            else { idStr = nil }
            // JSON Feed 规范：没有 id 的条目必须丢弃
            guard let id = idStr else { continue }

            let itemUrlRaw = (it["url"] as? String) ?? (it["external_url"] as? String) ?? ""
            let itemUrl = itemUrlRaw.isEmpty ? "" : WebClipper.resolveRelativeUrl(itemUrlRaw, pageUrl: baseUrl)
            let itemTitle = (it["title"] as? String)?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""

            var author = ""
            if let authors = it["authors"] as? [[String: Any]], let first = authors.first?["name"] as? String {
                author = first
            } else if let aObj = it["author"] as? [String: Any], let n = aObj["name"] as? String {
                author = n
            }

            let dateStr = (it["date_published"] as? String) ?? (it["date_modified"] as? String) ?? ""
            let pubDate = parseFeedDate(dateStr) ?? .now

            let rawHtml: String
            if let ch = it["content_html"] as? String, !ch.isEmpty {
                rawHtml = ch
            } else if let ct = it["content_text"] as? String, !ct.isEmpty {
                rawHtml = "<p>\(ct.webSafe)</p>"
            } else if let sum = it["summary"] as? String {
                rawHtml = "<p>\(sum.webSafe)</p>"
            } else {
                rawHtml = ""
            }
            let safeHtml = sanitizeFeedHtml(rawHtml, baseUrl: itemUrl.isEmpty ? baseUrl : itemUrl)
            let md = HtmlPaste.convert(safeHtml).markdown
            items.append(FeedItem(
                id: id,
                feedUrl: baseUrl,
                title: itemTitle.isEmpty ? (itemUrl.isEmpty ? "无题" : itemUrl) : itemTitle,
                url: itemUrl,
                author: author,
                publishedAt: pubDate,
                contentHtml: safeHtml,
                markdown: md
            ))
        }
        return ParsedFeed(title: feedTitle, siteUrl: homeUrl, items: items)
    }

    // MARK: RSS 2.0 / RSS 1.0 RDF / Atom 1.0 SAX 解析

    private static func parseXmlFeedOnce(_ xml: String, baseUrl: String) throws -> ParsedFeed {
        let handler = XmlFeedSaxHandler(baseUrl: baseUrl)
        let parser = XMLParser(data: Data(xml.utf8))
        parser.shouldProcessNamespaces = true
        parser.shouldResolveExternalEntities = false
        parser.delegate = handler
        guard parser.parse(), handler.recognizedRoot else {
            throw ImportTrouble.corrupted("XML 订阅解析失败")
        }
        return handler.buildParsedFeed()
    }

    fileprivate static func sanitizeFeedHtml(_ html: String, baseUrl: String, keepRemoteImages: Bool = true) -> String {
        let dom = MiniDom.parse(html)
        let forbidden: Set<String> = ["script", "style", "iframe", "frame", "frameset", "object", "embed", "applet", "link", "meta", "form"]
        func clean(_ el: MiniDom.Element) -> MiniDom.Element? {
            if forbidden.contains(el.tag) { return nil }
            if el.tag == "img" && !keepRemoteImages { return nil }
            var copy = el
            var cleanAttrs: [String: String] = [:]
            for (k, v) in copy.attrs {
                let lk = k.lowercased()
                if lk.hasPrefix("on") || lk == "style" { continue }
                if (lk == "href" || lk == "src") && v.trimmingCharacters(in: .whitespacesAndNewlines).lowercased().hasPrefix("javascript:") {
                    continue
                }
                if lk == "href" || lk == "src" {
                    cleanAttrs[k] = WebClipper.resolveRelativeUrl(v, pageUrl: baseUrl)
                } else {
                    cleanAttrs[k] = v
                }
            }
            copy.attrs = cleanAttrs
            copy.children = copy.children.compactMap { node in
                switch node {
                case .text: return node
                case .element(let sub): return clean(sub).map { .element($0) }
                }
            }
            return copy
        }
        guard let root = clean(dom) else { return "" }
        return WebClipper.serializeChildren(root.children)
    }

    fileprivate static func stripXmlDeclaration(_ xml: String) -> String {
        let t = xml.trimmingCharacters(in: .whitespacesAndNewlines)
        if t.lowercased().hasPrefix("<?xml"), let end = t.range(of: "?>") {
            return String(t[end.upperBound...])
        }
        return t
    }

    fileprivate static func repairDirtyXml(_ xml: String) -> String {
        let htmlEntities: [String: String] = [
            "&nbsp;": "&#160;", "&mdash;": "&#8212;", "&ndash;": "&#8211;",
            "&ldquo;": "&#8220;", "&rdquo;": "&#8221;", "&lsquo;": "&#8216;", "&rsquo;": "&#8217;",
            "&hellip;": "&#8230;", "&copy;": "&#169;", "&reg;": "&#174;", "&trade;": "&#8482;",
        ]
        var cleaned = ""
        for sc in xml.unicodeScalars {
            let v = sc.value
            if v == 0x09 || v == 0x0A || v == 0x0D || (v >= 0x20 && v <= 0xD7FF) || (v >= 0xE000 && v <= 0xFFFD) || v >= 0x10000 {
                cleaned.unicodeScalars.append(sc)
            }
        }
        for (k, r) in htmlEntities {
            cleaned = cleaned.replacingOccurrences(of: k, with: r)
        }
        // 修复孤立的 `&`（保留合法实体与 CDATA 内部）
        var out = ""
        var i = cleaned.startIndex
        while i < cleaned.endIndex {
            if cleaned[i...].hasPrefix("<![CDATA["),
               let endCdata = cleaned.range(of: "]]>", range: i..<cleaned.endIndex) {
                out += cleaned[i..<endCdata.upperBound]
                i = endCdata.upperBound
                continue
            }
            if cleaned[i] == "&" {
                let tail = cleaned[cleaned.index(after: i)...].prefix(12)
                if let semi = tail.firstIndex(of: ";") {
                    let name = String(tail[..<semi])
                    let isValidEntity = ["amp", "lt", "gt", "quot", "apos"].contains(name)
                        || (name.hasPrefix("#x") && name.dropFirst(2).allSatisfy(\.isHexDigit))
                        || (name.hasPrefix("#") && name.dropFirst().allSatisfy(\.isNumber))
                    if isValidEntity {
                        out.append("&")
                        i = cleaned.index(after: i)
                        continue
                    }
                }
                out += "&amp;"
                i = cleaned.index(after: i)
                continue
            }
            out.append(cleaned[i])
            i = cleaned.index(after: i)
        }
        return out
    }

    public static func parseFeedDate(_ raw: String) -> Date? {
        let s = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !s.isEmpty else { return nil }
        if let httpDate = HTTPDate.read(s) { return httpDate }

        let iso = ISO8601DateFormatter()
        iso.formatOptions = [.withInternetDateTime, .withFractionalSeconds]
        if let d = iso.date(from: s) { return d }
        iso.formatOptions = [.withInternetDateTime]
        if let d = iso.date(from: s) { return d }

        let enLocale = Locale(identifier: "en_US_POSIX")
        let patterns = [
            "EEE, dd MMM yyyy HH:mm:ss Z",
            "EEE, d MMM yyyy HH:mm:ss Z",
            "dd MMM yyyy HH:mm:ss Z",
            "EEE, dd MMM yy HH:mm:ss Z",
            "yyyy-MM-dd HH:mm:ss",
            "yyyy-MM-dd",
        ]
        let df = DateFormatter()
        df.locale = enLocale
        df.timeZone = TimeZone(secondsFromGMT: 8 * 3600)
        for p in patterns {
            df.dateFormat = p
            if let d = df.date(from: s) { return d }
        }
        return nil
    }
}

private final class XmlFeedSaxHandler: NSObject, XMLParserDelegate {
    private let baseUrl: String
    var recognizedRoot = false
    private var kind = "" // rss, rdf, atom

    private var feedTitle = ""
    private var siteUrl = ""
    private var ttlMinutes: Int?

    private struct RawEntry {
        var id = ""
        var guidIsPermaLink = true
        var title = ""
        var link = ""
        var author = ""
        var date = ""
        var description = ""
        var contentEncoded = ""
        var xmlBase = ""
    }

    private var entries: [RawEntry] = []
    private var currentEntry: RawEntry?
    private var inChannel = false
    private var inFeedAuthor = false
    private var inEntryAuthor = false
    private var textBuffer = ""
    private var tagStack: [(ns: String, local: String, xmlBase: String)] = []
    private var xhtmlDepth = 0
    private var xhtmlBuffer = ""

    init(baseUrl: String) {
        self.baseUrl = baseUrl
    }

    func parser(
        _ parser: XMLParser,
        didStartElement elementName: String,
        namespaceURI: String?,
        qualifiedName qName: String?,
        attributes attributeDict: [String: String] = [:]
    ) {
        let ns = (namespaceURI ?? "").lowercased()
        let local = elementName.split(separator: ":").last.map { String($0).lowercased() } ?? elementName.lowercased()
        let inheritedBase = tagStack.last?.xmlBase ?? baseUrl
        let ownBase = attributeDict["xml:base"].map { WebClipper.resolveRelativeUrl($0, pageUrl: inheritedBase) } ?? inheritedBase
        tagStack.append((ns, local, ownBase))

        if tagStack.count == 1 {
            if local == "rss" {
                recognizedRoot = true; kind = "rss"
            } else if local == "rdf" {
                recognizedRoot = true; kind = "rdf"
            } else if local == "feed" {
                recognizedRoot = true; kind = "atom"
            }
            return
        }

        if xhtmlDepth > 0 {
            xhtmlDepth += 1
            var attrs = ""
            for (k, v) in attributeDict.sorted(by: { $0.key < $1.key }) where !k.hasPrefix("xmlns") {
                attrs += " \(k)=\"\(v.webSafe)\""
            }
            xhtmlBuffer += "<\(local)\(attrs)>"
            return
        }

        textBuffer = ""

        if local == "channel" {
            inChannel = true
            return
        }
        if (kind == "rss" || kind == "rdf") && local == "item" {
            var entry = RawEntry()
            entry.xmlBase = ownBase
            if let about = attributeDict["rdf:about"] ?? attributeDict["about"], !about.isEmpty {
                entry.id = about
            }
            currentEntry = entry
            return
        }
        if kind == "atom" && local == "entry" {
            var entry = RawEntry()
            entry.xmlBase = ownBase
            currentEntry = entry
            return
        }

        if local == "author" {
            if currentEntry != nil { inEntryAuthor = true } else { inFeedAuthor = true }
        }

        if kind == "atom" && local == "link" {
            let rel = (attributeDict["rel"] ?? "alternate").lowercased()
            if rel == "alternate", let href = attributeDict["href"], !href.isEmpty {
                let resolved = WebClipper.resolveRelativeUrl(href, pageUrl: ownBase)
                if currentEntry != nil {
                    if currentEntry?.link.isEmpty == true { currentEntry?.link = resolved }
                } else if siteUrl.isEmpty {
                    siteUrl = resolved
                }
            }
        }

        if local == "guid", let isPerma = attributeDict["isPermaLink"]?.lowercased(), isPerma == "false" {
            currentEntry?.guidIsPermaLink = false
        }

        if kind == "atom" && (local == "content" || local == "summary"),
           attributeDict["type"]?.lowercased() == "xhtml" {
            xhtmlDepth = 1
            xhtmlBuffer = ""
        }
    }

    func parser(_ parser: XMLParser, foundCharacters string: String) {
        if xhtmlDepth > 0 {
            xhtmlBuffer += string.webSafe
        } else {
            textBuffer += string
        }
    }

    func parser(_ parser: XMLParser, foundCDATA CDATABlock: Data) {
        let s = String(decoding: CDATABlock, as: UTF8.self)
        if xhtmlDepth > 0 {
            xhtmlBuffer += s
        } else {
            textBuffer += s
        }
    }

    func parser(
        _ parser: XMLParser,
        didEndElement elementName: String,
        namespaceURI: String?,
        qualifiedName qName: String?
    ) {
        let ns = (namespaceURI ?? "").lowercased()
        let local = elementName.split(separator: ":").last.map { String($0).lowercased() } ?? elementName.lowercased()
        let popped = tagStack.popLast()
        let curBase = popped?.xmlBase ?? baseUrl

        if xhtmlDepth > 0 {
            xhtmlDepth -= 1
            if xhtmlDepth > 0 {
                xhtmlBuffer += "</\(local)>"
                return
            }
            // Atom type="xhtml" 外层那层 div 由我们剥掉或交给转换器
            let val = xhtmlBuffer.trimmingCharacters(in: .whitespacesAndNewlines)
            if local == "content" { currentEntry?.contentEncoded = val }
            else if local == "summary" && currentEntry?.description.isEmpty == true { currentEntry?.description = val }
            xhtmlBuffer = ""
            return
        }

        let val = textBuffer.trimmingCharacters(in: .whitespacesAndNewlines)

        if local == "channel" {
            inChannel = false
            return
        }
        if local == "author" {
            if currentEntry != nil {
                if !val.isEmpty && currentEntry?.author.isEmpty == true { currentEntry?.author = val }
                inEntryAuthor = false
            } else {
                inFeedAuthor = false
            }
            textBuffer = ""
            return
        }

        if (kind == "rss" || kind == "rdf") && local == "item" {
            if let entry = currentEntry { entries.append(entry) }
            currentEntry = nil
            textBuffer = ""
            return
        }
        if kind == "atom" && local == "entry" {
            if let entry = currentEntry { entries.append(entry) }
            currentEntry = nil
            textBuffer = ""
            return
        }

        if currentEntry != nil {
            if inEntryAuthor && local == "name" {
                if !val.isEmpty { currentEntry?.author = val }
            } else if local == "guid" || (kind == "atom" && local == "id") {
                if !val.isEmpty { currentEntry?.id = val }
            } else if local == "title" {
                currentEntry?.title = decodeHtmlEntitiesOnce(val)
            } else if local == "link" && kind != "atom" {
                if !val.isEmpty { currentEntry?.link = WebClipper.resolveRelativeUrl(val, pageUrl: curBase) }
            } else if local == "creator" || (ns.contains("dc/elements") && local == "creator") {
                if !val.isEmpty { currentEntry?.author = val }
            } else if local == "pubdate" || local == "published" || local == "date" {
                if currentEntry?.date.isEmpty == true { currentEntry?.date = val }
            } else if local == "updated" && currentEntry?.date.isEmpty == true {
                currentEntry?.date = val
            } else if local == "encoded" || (ns.contains("rss/1.0/modules/content") && local == "encoded") || (kind == "atom" && local == "content") {
                if !val.isEmpty { currentEntry?.contentEncoded = val }
            } else if local == "description" || local == "summary" {
                if !val.isEmpty { currentEntry?.description = val }
            }
        } else if !inFeedAuthor {
            if local == "title" && feedTitle.isEmpty {
                feedTitle = decodeHtmlEntitiesOnce(val)
            } else if local == "link" && kind != "atom" && siteUrl.isEmpty && !val.isEmpty {
                siteUrl = WebClipper.resolveRelativeUrl(val, pageUrl: curBase)
            } else if local == "ttl", let mins = Int(val), mins > 0 {
                ttlMinutes = mins
            }
        }
        textBuffer = ""
    }

    private func decodeHtmlEntitiesOnce(_ s: String) -> String {
        guard s.contains("&") else { return s }
        return WebClipper.domText(MiniDom.parse(s))
    }

    func buildParsedFeed() -> ParsedFeed {
        var outItems: [FeedItem] = []
        for e in entries {
            var link = e.link
            if link.isEmpty && e.guidIsPermaLink && (e.id.hasPrefix("http://") || e.id.hasPrefix("https://")) {
                link = e.id
            }
            let itemId: String
            if !e.id.isEmpty {
                itemId = e.id
            } else if !link.isEmpty {
                itemId = WebClipper.normalizeUrl(link)
            } else {
                itemId = Digest.hex(Data("\(e.title)|\(e.date)".utf8))
            }
            let rawBody = !e.contentEncoded.isEmpty ? e.contentEncoded : e.description
            let resolveBase = !link.isEmpty ? link : (!e.xmlBase.isEmpty ? e.xmlBase : baseUrl)
            let safeHtml = FeedEngine.sanitizeFeedHtml(rawBody, baseUrl: resolveBase)
            let md = HtmlPaste.convert(safeHtml).markdown
            let pubDate = FeedEngine.parseFeedDate(e.date) ?? .now
            outItems.append(FeedItem(
                id: itemId,
                feedUrl: baseUrl,
                title: e.title.isEmpty ? (link.isEmpty ? "无题" : link) : e.title,
                url: link,
                author: e.author,
                publishedAt: pubDate,
                contentHtml: safeHtml,
                markdown: md
            ))
        }
        return ParsedFeed(title: feedTitle, siteUrl: siteUrl, ttlMinutes: ttlMinutes, items: outItems)
    }
}

private final class OpmlSaxHandler: NSObject, XMLParserDelegate {
    var subscriptions: [FeedSubscription] = []
    private var groupStack: [(depth: Int, name: String)] = []
    private var depth = 0

    func parser(
        _ parser: XMLParser,
        didStartElement elementName: String,
        namespaceURI: String?,
        qualifiedName qName: String?,
        attributes attributeDict: [String: String] = [:]
    ) {
        depth += 1
        guard elementName.lowercased().hasSuffix("outline") else { return }
        var lowerAttrs: [String: String] = [:]
        for (k, v) in attributeDict { lowerAttrs[k.lowercased()] = v }

        let title = (lowerAttrs["title"] ?? lowerAttrs["text"] ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
        if let xmlUrl = lowerAttrs["xmlurl"]?.trimmingCharacters(in: .whitespacesAndNewlines), !xmlUrl.isEmpty {
            let htmlUrl = (lowerAttrs["htmlurl"] ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
            let groupName: String
            if let top = groupStack.last {
                groupName = top.name
            } else if let cat = lowerAttrs["category"]?.trimmingCharacters(in: CharacterSet(charactersIn: "/ ")) {
                groupName = cat
            } else {
                groupName = ""
            }
            subscriptions.append(FeedSubscription(
                title: title.isEmpty ? xmlUrl : title,
                feedUrl: xmlUrl,
                siteUrl: htmlUrl,
                group: groupName
            ))
        } else if !title.isEmpty {
            groupStack.append((depth, title))
        }
    }

    func parser(
        _ parser: XMLParser,
        didEndElement elementName: String,
        namespaceURI: String?,
        qualifiedName qName: String?
    ) {
        if let top = groupStack.last, top.depth == depth {
            groupStack.removeLast()
        }
        depth -= 1
    }
}

// MARK: - 订阅应用数据存储与条件轮询调度器（不污染文档库，看过 30 天清理，点“留下”才成笔记）

public final class FeedStore: @unchecked Sendable {
    public let storageDirectory: URL
    private let lock = NSLock()
    private var subscriptions: [FeedSubscription] = []
    private var itemsByFeed: [String: [FeedItem]] = [:]

    public init(storageDirectory: URL) {
        self.storageDirectory = storageDirectory
        try? FileManager.default.createDirectory(at: storageDirectory, withIntermediateDirectories: true)
        loadFromDisk()
    }

    public var hasSubscriptions: Bool { lock.withLock { !subscriptions.isEmpty } }
    public var allSubscriptions: [FeedSubscription] { lock.withLock { subscriptions } }

    public func items(forFeed feedUrl: String? = nil) -> [FeedItem] {
        lock.withLock {
            let list: [FeedItem]
            if let feedUrl {
                list = itemsByFeed[feedUrl] ?? []
            } else {
                list = itemsByFeed.values.flatMap { $0 }
            }
            return list.sorted { $0.publishedAt.timeIntervalSinceReferenceDate > $1.publishedAt.timeIntervalSinceReferenceDate }
        }
    }

    public func addSubscription(_ sub: FeedSubscription) {
        lock.withLock {
            guard !subscriptions.contains(where: { $0.feedUrl == sub.feedUrl }) else { return }
            subscriptions.append(sub)
            saveToDiskLocked()
        }
    }

    public func removeSubscription(feedUrl: String) {
        lock.withLock {
            subscriptions.removeAll { $0.feedUrl == feedUrl }
            itemsByFeed.removeValue(forKey: feedUrl)
            saveToDiskLocked()
        }
    }

    public func markRead(feedUrl: String, itemId: String, isRead: Bool = true, now: Date = .now) {
        lock.withLock {
            guard var list = itemsByFeed[feedUrl],
                  let idx = list.firstIndex(where: { $0.id == itemId }) else { return }
            list[idx].isRead = isRead
            list[idx].readAt = isRead ? now : nil
            itemsByFeed[feedUrl] = list
            saveToDiskLocked()
        }
    }

    public func toggleStar(feedUrl: String, itemId: String) {
        lock.withLock {
            guard var list = itemsByFeed[feedUrl],
                  let idx = list.firstIndex(where: { $0.id == itemId }) else { return }
            list[idx].isStarred.toggle()
            itemsByFeed[feedUrl] = list
            saveToDiskLocked()
        }
    }

    /// 清理读过超过 30 天且未加星的旧条目；每个订阅最多保留最近 500 条（加星始终保留）。
    public func pruneOldItems(now: Date = .now) {
        let cutoff = now.timeIntervalSinceReferenceDate - 30 * 24 * 3600
        lock.withLock {
            for (feedUrl, list) in itemsByFeed {
                let kept = list.filter { item in
                    if item.isStarred { return true }
                    if item.isRead, let rAt = item.readAt, rAt.timeIntervalSinceReferenceDate < cutoff {
                        return false
                    }
                    return true
                }
                let starred = kept.filter(\.isStarred)
                let unstarred = kept.filter { !$0.isStarred }
                    .sorted { $0.publishedAt.timeIntervalSinceReferenceDate > $1.publishedAt.timeIntervalSinceReferenceDate }
                    .prefix(500)
                itemsByFeed[feedUrl] = starred + unstarred
            }
            saveToDiskLocked()
        }
    }

    /// 构造条件请求头（原样回传 `If-None-Match` 与 `If-Modified-Since`）。
    public func conditionalHeaders(for feedUrl: String) -> [String: String] {
        var hdrs = [
            "Accept": "application/feed+json, application/atom+xml, application/rss+xml, application/xml;q=0.9, */*;q=0.1",
            "User-Agent": "Markio/2.0",
        ]
        if let sub = lock.withLock({ subscriptions.first { $0.feedUrl == feedUrl } }) {
            if let etag = sub.etag, !etag.isEmpty { hdrs["If-None-Match"] = etag }
            if let lm = sub.lastModified, !lm.isEmpty { hdrs["If-Modified-Since"] = lm }
        }
        return hdrs
    }

    /// 应用一次 HTTP 抓取结果：处理 304、200 摘要去重、`max-age`、`Retry-After`、410 停拉与指数退避。
    @discardableResult
    public func applyFetchResponse(
        feedUrl: String,
        status: Int,
        headers: [String: String],
        body: Data,
        now: Date = .now,
        defaultIntervalSeconds: TimeInterval = 3600
    ) -> Int {
        var lowerHeaders: [String: String] = [:]
        for (k, v) in headers { lowerHeaders[k.lowercased()] = v }

        return lock.withLock {
            guard let subIdx = subscriptions.firstIndex(where: { $0.feedUrl == feedUrl }) else { return 0 }
            var sub = subscriptions[subIdx]

            if status == 410 {
                sub.isGone = true
                sub.lastError = "对方已关闭此订阅源（410）"
                sub.nextFetchAt = .distantFuture
                subscriptions[subIdx] = sub
                saveToDiskLocked()
                return 0
            }

            if status == 304 {
                sub.consecutiveFailures = 0
                sub.firstFailureAt = nil
                sub.lastError = nil
                let waitSec = nextSuccessDelay(headers: lowerHeaders, ttlMinutes: nil, base: defaultIntervalSeconds)
                sub.nextFetchAt = Date(timeInterval: waitSec, since: now)
                subscriptions[subIdx] = sub
                saveToDiskLocked()
                return 0
            }

            if status == 429 || status == 503 {
                sub.consecutiveFailures += 1
                if sub.firstFailureAt == nil { sub.firstFailureAt = now }
                let retrySec = parseRetryAfterSeconds(lowerHeaders["retry-after"], now: now) ?? (4 * 3600)
                sub.nextFetchAt = Date(timeInterval: min(86_400, max(60, retrySec)), since: now)
                sub.lastError = "请求受限（\(status)）"
                subscriptions[subIdx] = sub
                saveToDiskLocked()
                return 0
            }

            guard (200..<300).contains(status) else {
                sub.consecutiveFailures += 1
                if sub.firstFailureAt == nil { sub.firstFailureAt = now }
                let expHours = min(24.0, pow(2.0, Double(max(0, sub.consecutiveFailures - 1))))
                sub.nextFetchAt = Date(timeInterval: expHours * 3600, since: now)
                sub.lastError = "拉取失败（\(status)）"
                subscriptions[subIdx] = sub
                saveToDiskLocked()
                return 0
            }

            // 200 也先核对内容摘要（压缩传输下弱 ETag 即使内容未变也可能返回 200）
            let bodyHash = Digest.hex(body)
            if sub.lastBodyHash == bodyHash {
                sub.consecutiveFailures = 0
                sub.firstFailureAt = nil
                sub.lastError = nil
                if let etag = lowerHeaders["etag"] { sub.etag = etag }
                if let lm = lowerHeaders["last-modified"] { sub.lastModified = lm }
                let waitSec = nextSuccessDelay(headers: lowerHeaders, ttlMinutes: nil, base: defaultIntervalSeconds)
                sub.nextFetchAt = Date(timeInterval: waitSec, since: now)
                subscriptions[subIdx] = sub
                saveToDiskLocked()
                return 0
            }

            guard let parsed = try? FeedEngine.parseFeed(data: body, baseUrl: feedUrl, httpContentType: lowerHeaders["content-type"]) else {
                // 解析失败时绝不保存新的 ETag，以免后续一直 304 看不到修复后的内容
                sub.consecutiveFailures += 1
                if sub.firstFailureAt == nil { sub.firstFailureAt = now }
                let expHours = min(24.0, pow(2.0, Double(max(0, sub.consecutiveFailures - 1))))
                sub.nextFetchAt = Date(timeInterval: expHours * 3600, since: now)
                sub.lastError = "订阅内容格式无法解析"
                subscriptions[subIdx] = sub
                saveToDiskLocked()
                return 0
            }

            if sub.title.isEmpty || sub.title == sub.feedUrl, !parsed.title.isEmpty {
                sub.title = parsed.title
            }
            if sub.siteUrl.isEmpty, !parsed.siteUrl.isEmpty {
                sub.siteUrl = parsed.siteUrl
            }
            sub.etag = lowerHeaders["etag"]
            sub.lastModified = lowerHeaders["last-modified"]
            sub.lastBodyHash = bodyHash
            sub.consecutiveFailures = 0
            sub.firstFailureAt = nil
            sub.lastError = nil
            let waitSec = nextSuccessDelay(headers: lowerHeaders, ttlMinutes: parsed.ttlMinutes, base: defaultIntervalSeconds)
            sub.nextFetchAt = Date(timeInterval: waitSec, since: now)
            subscriptions[subIdx] = sub

            var existing = itemsByFeed[feedUrl] ?? []
            var addedCount = 0
            for incoming in parsed.items {
                if let idx = existing.firstIndex(where: { $0.id == incoming.id }) {
                    // 正文更新但保持已读/加星状态不变，不反弹未读数
                    existing[idx].title = incoming.title
                    existing[idx].contentHtml = incoming.contentHtml
                    existing[idx].markdown = incoming.markdown
                } else {
                    existing.append(incoming)
                    addedCount += 1
                }
            }
            itemsByFeed[feedUrl] = existing
            saveToDiskLocked()
            return addedCount
        }
    }

    /// 点“留下”把一条订阅转成真正的 `.md` 笔记文本（走剪藏同一格式）。
    public func renderNoteMarkdownForKeeping(item: FeedItem, clippedIso: String) -> (suggestedFileName: String, markdown: String) {
        let subTitle = lock.withLock { subscriptions.first { $0.feedUrl == item.feedUrl }?.title ?? "" }
        let pubDateStr: String = {
            var cal = Calendar(identifier: .gregorian)
            cal.timeZone = TimeZone(secondsFromGMT: 8 * 3600) ?? .gmt
            let c = cal.dateComponents([.year, .month, .day], from: item.publishedAt)
            if let y = c.year, let m = c.month, let d = c.day {
                return String(format: "%04d-%02d-%02d", y, m, d)
            }
            return ""
        }()
        let clip = ClipExtraction(
            normalizedUrl: item.url.isEmpty ? item.feedUrl : WebClipper.normalizeUrl(item.url),
            title: item.title,
            author: item.author,
            site: subTitle,
            published: pubDateStr,
            markdownBody: item.markdown
        )
        let md = WebClipper.formatClippedMarkdown(clip, clippedDateIso: clippedIso)
        let fileName = ImportNames.cleanSegment(item.title, fallback: "订阅留存") + ".md"
        return (fileName, md)
    }

    private func nextSuccessDelay(headers: [String: String], ttlMinutes: Int?, base: TimeInterval) -> TimeInterval {
        var sec = base
        if let cc = headers["cache-control"]?.lowercased() {
            for part in cc.split(separator: ",") {
                let kv = part.trimmingCharacters(in: .whitespaces).split(separator: "=")
                if kv.count == 2 && kv[0] == "max-age", let v = TimeInterval(kv[1]) {
                    sec = max(sec, v)
                }
            }
        }
        if let ttl = ttlMinutes, ttl > 0 {
            sec = max(sec, TimeInterval(ttl * 60))
        }
        return min(86_400, max(900, sec))
    }

    private func parseRetryAfterSeconds(_ raw: String?, now: Date) -> TimeInterval? {
        guard let s = raw?.trimmingCharacters(in: .whitespacesAndNewlines), !s.isEmpty else { return nil }
        if let secs = TimeInterval(s) { return secs }
        if let date = HTTPDate.read(s) {
            return max(0, date.timeIntervalSinceReferenceDate - now.timeIntervalSinceReferenceDate)
        }
        return nil
    }

    private func loadFromDisk() {
        let subFile = storageDirectory.appendingPathComponent("subscriptions.json")
        if let data = try? Data(contentsOf: subFile),
           let decoded = try? JSONDecoder().decode([FeedSubscription].self, from: data) {
            subscriptions = decoded
        }
        let itemsFile = storageDirectory.appendingPathComponent("feed_items.json")
        if let data = try? Data(contentsOf: itemsFile),
           let decoded = try? JSONDecoder().decode([String: [FeedItem]].self, from: data) {
            itemsByFeed = decoded
        }
    }

    private func saveToDiskLocked() {
        let subFile = storageDirectory.appendingPathComponent("subscriptions.json")
        if let data = try? JSONEncoder().encode(subscriptions) {
            try? data.write(to: subFile, options: .atomic)
        }
        let itemsFile = storageDirectory.appendingPathComponent("feed_items.json")
        if let data = try? JSONEncoder().encode(itemsByFeed) {
            try? data.write(to: itemsFile, options: .atomic)
        }
    }
}
