import CZlib
import Foundation
import MarkioText
#if canImport(FoundationXML)
import FoundationXML
#endif

// MARK: - 发布整合、图床（PicGo/PicList 与 S3 直传）及服务端公众号草稿箱客户端

public struct ImageBedS3Config: Codable, Equatable, Sendable {
    public var endpoint: String
    public var region: String
    public var bucket: String
    public var prefix: String
    public var accessKeyId: String
    public var secretAccessKey: String
    /// 必填：公开访问前缀（禁止拿上传端点地址充当公开地址）。
    public var publicBaseUrl: String

    public init(
        endpoint: String,
        region: String = "auto",
        bucket: String,
        prefix: String = "img",
        accessKeyId: String,
        secretAccessKey: String,
        publicBaseUrl: String
    ) {
        self.endpoint = endpoint
        self.region = region
        self.bucket = bucket
        self.prefix = prefix
        self.accessKeyId = accessKeyId
        self.secretAccessKey = secretAccessKey
        self.publicBaseUrl = publicBaseUrl
    }
}

public struct ImageBedPicGoConfig: Codable, Equatable, Sendable {
    public var host: String
    public var port: Int
    public var key: String
    public var allowNonLoopbackHttp: Bool

    public init(host: String = "127.0.0.1", port: Int = 36677, key: String = "", allowNonLoopbackHttp: Bool = false) {
        self.host = host
        self.port = port
        self.key = key
        self.allowNonLoopbackHttp = allowNonLoopbackHttp
    }
}

public enum ImageBedVerifyDiagnostic: Equatable, Sendable {
    case ok(publicUrl: String)
    case forbiddenNotPublic
    case forcesAttachmentDownload
    case wrongContentType(String)
    case notFoundOrUnreachable(Int)
}

public struct PublishPrecheckNotice: Equatable, Sendable {
    public var isClippedSource: Bool
    public var sourceUrl: String?
    public var copyrightReminder: String?

    public init(isClippedSource: Bool, sourceUrl: String? = nil, copyrightReminder: String? = nil) {
        self.isClippedSource = isClippedSource
        self.sourceUrl = sourceUrl
        self.copyrightReminder = copyrightReminder
    }
}

public enum NotePublisher {
    /// 公开发布前检查是否为网页剪藏来源，按著作权合规要求给出提醒。
    public static func precheckPublicNotice(markdown: String) -> PublishPrecheckNotice {
        let fm = analyze(markdown).front
        if case .text(let src)? = fm?["source"], (src.hasPrefix("http://") || src.hasPrefix("https://")) {
            return PublishPrecheckNotice(
                isClippedSource: true,
                sourceUrl: src,
                copyrightReminder: "这篇是剪来的，公开发布要有作者同意。"
            )
        }
        return PublishPrecheckNotice(isClippedSource: false)
    }

    /// 渲染公众号粘贴 HTML：自动将本地图片剥离 GPS EXIF 后编为 `<1 MB` data URL，并写入 `data-w` 真实像素宽。
    public static func prepareWeChat(
        markdown: String,
        fallbackTitle: String = "",
        theme: WeChatTheme = .warmMagazine,
        loadImageData: @escaping (String) -> Data? = { _ in nil }
    ) -> WeChatRenderedArticle {
        PublishTreeWriter.renderWeChat(
            markdown: markdown,
            fallbackTitle: fallbackTitle,
            theme: theme,
            imageResolver: { target in
                guard let raw = loadImageData(target), !raw.isEmpty else { return nil }
                let clean = ImportCrypto.stripJpegGpsExif(raw)
                guard clean.count <= 1_000_000 else { return nil }
                let mime = ImportCrypto.sniffImageType(clean)?.mime ?? "image/png"
                let w = ImageSize.of(clean)?.width
                let dataUrl = "data:\(mime);base64,\(clean.base64EncodedString())"
                return WeChatImageAsset(src: dataUrl, pixelWidth: w)
            }
        )
    }

    /// 服务端公众号草稿箱探活与保存（仅自建服务端可用，客户端只发 Markdown / 排版 HTML）。
    package static func checkServerWeChatEnabled(serverBaseUrl: URL, token: String, transport: any Transport) async -> Bool {
        guard let url = URL(string: "api/v1/wechat", relativeTo: serverBaseUrl)?.absoluteURL else { return false }
        let req = HTTPRequest(method: "GET", url: url, headers: ["Authorization": "Bearer \(token)"])
        guard let reply = try? await transport.send(req), reply.status == 200,
              let obj = (try? JSONSerialization.jsonObject(with: reply.body)) as? [String: Any] else {
            return false
        }
        return (obj["enabled"] as? Bool) == true
    }

    package static func saveToServerWeChatDraft(
        serverBaseUrl: URL,
        token: String,
        article: WeChatRenderedArticle,
        author: String = "",
        digest: String = "",
        sourceUrl: String = "",
        coverDataUrl: String = "",
        existingMediaId: String? = nil,
        transport: any Transport
    ) async throws -> String {
        if article.characterCount >= 20_000 {
            throw Trouble(.tooLarge, "文章带样式超过 2 万字符，微信草稿接口不收，请改用“拷到公众号”粘贴。")
        }
        guard let url = URL(string: "api/v1/wechat/draft", relativeTo: serverBaseUrl)?.absoluteURL else {
            throw Trouble(.badServer, "服务端地址无效")
        }
        var payload: [String: Any] = [
            "title": String(article.title.prefix(32)),
            "author": String(author.prefix(16)),
            "digest": String(digest.prefix(120)),
            "content": article.html,
            "content_source_url": sourceUrl,
        ]
        if !coverDataUrl.isEmpty { payload["cover_data_url"] = coverDataUrl }
        if let mid = existingMediaId, !mid.isEmpty { payload["media_id"] = mid }
        let body = try JSONSerialization.data(withJSONObject: payload)
        let req = HTTPRequest(
            method: "POST",
            url: url,
            headers: [
                "Authorization": "Bearer \(token)",
                "Content-Type": "application/json; charset=utf-8",
            ],
            body: body
        )
        let reply = try await transport.send(req)
        let obj = (try? JSONSerialization.jsonObject(with: reply.body)) as? [String: Any]
        if reply.isDone, let mediaId = obj?["media_id"] as? String, !mediaId.isEmpty {
            return mediaId
        }
        let msg = (obj?["error"] as? String) ?? "保存到公众号草稿箱失败（\(reply.status)）"
        throw Trouble(.badServer, msg)
    }
}

public enum ImageBedClient {
    public static func isLoopbackHost(_ rawHost: String) -> Bool {
        let h = rawHost.trimmingCharacters(in: CharacterSet(charactersIn: "[]")).lowercased()
        return h == "127.0.0.1" || h == "localhost" || h == "::1"
    }

    /// PicGo / PicList 探活：`POST /heartbeat` 校验 `{"success": true}`，拒绝非本机明文地址（除非用户显式确认）。
    package static func probePicGo(_ config: ImageBedPicGoConfig, transport: any Transport) async throws -> Bool {
        if !isLoopbackHost(config.host) && !config.allowNonLoopbackHttp {
            throw Trouble(.noPermission, "PicGo/PicList 默认只允许本机回环地址（127.0.0.1 / localhost）")
        }
        guard let url = URL(string: "http://\(config.host):\(config.port)/heartbeat") else {
            throw Trouble(.badServer, "PicGo 地址格式不对")
        }
        let req = HTTPRequest(method: "POST", url: url, headers: ["Content-Type": "application/json"], body: Data("{}".utf8))
        let reply = try await transport.send(req)
        guard reply.isDone,
              let obj = (try? JSONSerialization.jsonObject(with: reply.body)) as? [String: Any],
              (obj["success"] as? Bool) == true else {
            return false
        }
        return true
    }

    /// PicGo / PicList 单张字节流上传（`multipart/form-data` 字段名 `files`，绝不发空 `list`，并严格校验返回网址个数 == 1）。
    package static func uploadToPicGo(
        imageData: Data,
        config: ImageBedPicGoConfig,
        transport: any Transport
    ) async throws -> String {
        guard !imageData.isEmpty else {
            throw Trouble(.other, "图片内容为空，不向 PicGo 发送请求")
        }
        if !isLoopbackHost(config.host) && !config.allowNonLoopbackHttp {
            throw Trouble(.noPermission, "PicGo/PicList 非本机 HTTP 上传需先确认")
        }
        let cleaned = ImportCrypto.stripJpegGpsExif(imageData)
        let sniffed = ImportCrypto.sniffImageType(cleaned) ?? ("png", "image/png")
        let hash12 = String(Digest.hex(cleaned).prefix(12))
        let fileName = "\(hash12).\(sniffed.ext)"

        var urlStr = "http://\(config.host):\(config.port)/upload"
        if !config.key.isEmpty && isLoopbackHost(config.host) {
            let encKey = config.key.addingPercentEncoding(withAllowedCharacters: .urlQueryAllowed) ?? config.key
            urlStr += "?key=\(encKey)"
        }
        guard let url = URL(string: urlStr) else {
            throw Trouble(.badServer, "PicGo 地址无效")
        }

        let boundary = "MarkioPicGoBoundary\(hash12)"
        var body = Data()
        body.append(Data("--\(boundary)\r\n".utf8))
        body.append(Data("Content-Disposition: form-data; name=\"files\"; filename=\"\(fileName)\"\r\n".utf8))
        body.append(Data("Content-Type: \(sniffed.mime)\r\n\r\n".utf8))
        body.append(cleaned)
        body.append(Data("\r\n--\(boundary)--\r\n".utf8))

        var headers = ["Content-Type": "multipart/form-data; boundary=\(boundary)"]
        if !config.key.isEmpty {
            headers["Authorization"] = "Bearer \(config.key)"
            headers["X-PicGo-Secret"] = config.key
        }

        let reply = try await transport.send(HTTPRequest(method: "POST", url: url, headers: headers, body: body))
        guard let obj = (try? JSONSerialization.jsonObject(with: reply.body)) as? [String: Any],
              (obj["success"] as? Bool) == true else {
            let msg = ((try? JSONSerialization.jsonObject(with: reply.body)) as? [String: Any])?["message"] as? String
            throw Trouble(.badServer, msg ?? "PicGo/PicList 上传失败")
        }
        let results = (obj["result"] as? [String])?.filter { !$0.isEmpty } ?? []
        guard results.count == 1 else {
            throw Trouble(.badServer, "PicGo 返回的网址数量与上传图片数不符")
        }
        return results[0]
    }

    /// S3 兼容存储直传图床：必填公开地址前缀、剥除 JPEG GPS 位置、名字取内容 SHA-256 前 12 位、传真的 `image/*` 类型与一年 `immutable` 缓存头，并在上传后不带签名 GET 核验。
    package static func uploadToS3(
        imageData: Data,
        config: ImageBedS3Config,
        now: Date = .now,
        transport: any Transport
    ) async throws -> (publicUrl: String, diagnostic: ImageBedVerifyDiagnostic) {
        let publicBase = config.publicBaseUrl.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !publicBase.isEmpty, publicBase.hasPrefix("http://") || publicBase.hasPrefix("https://") else {
            throw Trouble(.other, "请先填写图床公开访问域名（不能用上传端点地址代替）")
        }
        guard let endpointUrl = URL(string: config.endpoint), endpointUrl.host() != nil else {
            throw Trouble(.badServer, "S3 端点地址格式不对")
        }

        let cleaned = ImportCrypto.stripJpegGpsExif(imageData)
        guard let sniffed = ImportCrypto.sniffImageType(cleaned) else {
            throw Trouble(.unreadable, "不支持的图片格式")
        }
        let hash12 = String(Digest.hex(cleaned).prefix(12))
        let folder = config.prefix.trimmingCharacters(in: CharacterSet(charactersIn: "/ "))
        let objectKey = folder.isEmpty ? "\(hash12).\(sniffed.ext)" : "\(folder)/\(hash12).\(sniffed.ext)"

        let s3 = S3(
            endpoint: endpointUrl,
            region: config.region,
            bucket: config.bucket,
            prefix: "",
            keyID: config.accessKeyId,
            secret: config.secretAccessKey,
            transport: transport
        )
        let extraHeaders = [
            "content-type": sniffed.mime,
            "cache-control": "public, max-age=31536000, immutable",
        ]
        let isHostStyle = (endpointUrl.host()?.hasPrefix(config.bucket + ".") == true)
            || (endpointUrl.host()?.contains(".aliyuncs.com") == true)
            || (endpointUrl.host()?.contains(".myqcloud.com") == true)
        let putReq = try s3.signed("PUT", objectKey, [], extraHeaders, cleaned, isHostStyle, now)
        let putReply = try await transport.send(putReq)
        guard putReply.isDone else {
            throw Trouble(.badServer, "S3 图床上传失败（\(putReply.status)）")
        }

        let trimmedBase = publicBase.hasSuffix("/") ? String(publicBase.dropLast()) : publicBase
        let encodedKey = StaticSiteHtmlWriter.encodePathSegments(objectKey)
        let publicUrlStr = "\(trimmedBase)/\(encodedKey)"
        let diag = try await verifyPublicImageUrl(publicUrlStr, transport: transport)
        return (publicUrlStr, diag)
    }

    package static func verifyPublicImageUrl(_ publicUrlStr: String, transport: any Transport) async throws -> ImageBedVerifyDiagnostic {
        guard let url = URL(string: publicUrlStr) else {
            return .notFoundOrUnreachable(0)
        }
        // 不带任何签名直接匿名 GET 校验公开可读性与头信息
        let reply = try await transport.send(HTTPRequest(method: "GET", url: url))
        if reply.status == 403 {
            return .forbiddenNotPublic
        }
        guard reply.status == 200 else {
            return .notFoundOrUnreachable(reply.status)
        }
        let cd = (reply.headers["content-disposition"] ?? "").lowercased()
        let ossForce = (reply.headers["x-oss-force-download"] ?? "").lowercased()
        let cosForce = (reply.headers["x-cos-force-download"] ?? "").lowercased()
        if cd.contains("attachment") || ossForce == "true" || cosForce == "true" {
            return .forcesAttachmentDownload
        }
        let ct = (reply.headers["content-type"] ?? "").lowercased()
        if ct.contains("application/octet-stream") {
            return .wrongContentType(ct)
        }
        return .ok(publicUrl: publicUrlStr)
    }
}

// MARK: - Word (.docx) 打包器与 XSD 结构顺序校验器

public enum DocxExporter {
    private static let maxWidthEmu = 5_731_510 // A4 减边距 9026 twip
    private static let maxHeightEmu = 8_863_330 // 13958 twip

    public static func export(
        markdown: String,
        title: String = "未命名",
        author: String = "Markio",
        loadImageData: @escaping (String) -> Data? = { _ in nil }
    ) -> (data: Data, warnings: [String]) {
        var resolvedMedia: [String: (ext: String, data: Data, cx: Int, cy: Int)] = [:]

        let draft = DocxXmlWriter.write(
            markdown: markdown,
            title: title,
            author: author,
            imageSizer: { target in
                if let cached = resolvedMedia[target] {
                    return (cached.ext, cached.cx, cached.cy)
                }
                guard let raw = loadImageData(target), !raw.isEmpty else { return nil }
                let clean = ImportCrypto.stripJpegGpsExif(raw)
                let ext = ImportCrypto.sniffImageType(clean)?.ext ?? "png"
                let dims = ImageSize.of(clean) ?? (width: 600, height: 400)
                let rawCx = Double(dims.width) * 9525.0
                let rawCy = Double(dims.height) * 9525.0
                let scale = min(1.0, min(Double(maxWidthEmu) / max(1, rawCx), Double(maxHeightEmu) / max(1, rawCy)))
                let cx = max(9525, Int(rawCx * scale))
                let cy = max(9525, Int(rawCy * scale))
                resolvedMedia[target] = (ext == "jpg" ? "jpeg" : ext, clean, cx, cy)
                return (ext == "jpg" ? "jpeg" : ext, cx, cy)
            }
        )

        var zipEntries: [(path: String, data: Data, compress: Bool)] = []
        for path in draft.xmlParts.keys.sorted() {
            zipEntries.append((path, Data((draft.xmlParts[path] ?? "").utf8), true))
        }
        for img in draft.images {
            if let media = resolvedMedia[img.targetPath] {
                zipEntries.append(("word/media/\(img.mediaFileName)", media.data, false))
            }
        }
        return (SafeZip.writeZip(zipEntries), draft.warnings)
    }

    /// 校验生成的 `.docx` 包：部件齐全、全部 XML 良构、关系目标均存在、`pPr`/`tblPr`/`numbering` 符合 ISO 29500 XSD 子元素顺序、`ilvl <= 8`、`docPr/@id > 0` 唯一、表单元格必含 `w:p`、`m:oMath` 位于 `w:p` 内。
    public static func validateStructure(_ zipData: Data) throws {
        let entries = try SafeZip.readEntries(from: zipData)
        let byPath = Dictionary(uniqueKeysWithValues: entries.map { ($0.path, $0.data) })

        let baseRequired = [
            "[Content_Types].xml", "_rels/.rels", "docProps/core.xml",
            "word/document.xml", "word/_rels/document.xml.rels",
            "word/styles.xml", "word/numbering.xml", "word/settings.xml",
        ]
        for req in baseRequired where byPath[req] == nil {
            throw ImportTrouble.corrupted("DOCX 缺少必需部件：\(req)")
        }

        for (path, data) in byPath where path.hasSuffix(".xml") || path.hasSuffix(".rels") {
            let inspector = DocxXmlInspector(partName: path)
            let parser = XMLParser(data: data)
            parser.shouldProcessNamespaces = false
            parser.shouldResolveExternalEntities = false
            parser.delegate = inspector
            guard parser.parse() else {
                throw ImportTrouble.corrupted("DOCX XML 部件语法错误：\(path)")
            }
            if let err = inspector.validationError {
                throw ImportTrouble.corrupted("DOCX XSD 结构校验失败（\(path)）：\(err)")
            }
        }

        // 核对 word/_rels/document.xml.rels 内部关系目标全部存在
        if let relData = byPath["word/_rels/document.xml.rels"] {
            let relText = String(decoding: relData, as: UTF8.self)
            let dom = MiniDom.parse(relText)
            for rel in WebClipper.collectAll(in: dom, where: { $0.tag == "relationship" }) {
                if rel.attrs["targetmode"]?.lowercased() == "external" { continue }
                if let target = rel.attrs["target"], !target.isEmpty {
                    let full = target.hasPrefix("/") ? String(target.dropFirst()) : "word/\(target)"
                    if byPath[full] == nil {
                        throw ImportTrouble.corrupted("DOCX 关系引用了不存在的内部部件：\(full)")
                    }
                }
            }
        }
    }
}

private final class DocxXmlInspector: NSObject, XMLParserDelegate {
    let partName: String
    var validationError: String?

    private static let pPrOrder = [
        "w:pStyle", "w:keepNext", "w:keepLines", "w:pageBreakBefore", "w:framePr", "w:widowControl",
        "w:numPr", "w:suppressLineNumbers", "w:pBdr", "w:shd", "w:tabs", "w:suppressAutoHyphens",
        "w:kinsoku", "w:wordWrap", "w:overflowPunct", "w:topLinePunct", "w:autoSpaceDE", "w:autoSpaceDN",
        "w:bidi", "w:adjustRightInd", "w:snapToGrid", "w:spacing", "w:ind", "w:contextualSpacing",
        "w:mirrorIndents", "w:suppressOverlap", "w:jc", "w:textDirection", "w:textAlignment",
        "w:textboxTightWrap", "w:outlineLvl", "w:divId", "w:cnfStyle",
    ]
    private static let tblPrOrder = [
        "w:tblStyle", "w:tblpPr", "w:tblOverlap", "w:bidiVisual", "w:tblStyleRowBandSize", "w:tblStyleColBandSize",
        "w:tblW", "w:jc", "w:tblCellSpacing", "w:tblInd", "w:tblBorders", "w:shd", "w:tblLayout",
        "w:tblCellMar", "w:tblLook", "w:tblCaption", "w:tblDescription",
    ]

    private var stack: [String] = []
    private var childSeqIndex: [Int] = []
    private var seenNumInNumbering = false
    private var seenDocPrIds: Set<Int> = []
    private var tcHasParagraphStack: [Bool] = []
    private var trCellCountStack: [Int] = []

    init(partName: String) {
        self.partName = partName
    }

    func parser(
        _ parser: XMLParser,
        didStartElement elementName: String,
        namespaceURI: String?,
        qualifiedName qName: String?,
        attributes attributeDict: [String: String] = [:]
    ) {
        guard validationError == nil else { return }

        if let parent = stack.last {
            if parent == "w:pPr", let pos = Self.pPrOrder.firstIndex(of: elementName) {
                let lastPos = childSeqIndex.last ?? -1
                if pos < lastPos {
                    validationError = "w:pPr 子元素顺序违反 XSD：\(elementName)"
                    return
                }
                childSeqIndex[childSeqIndex.count - 1] = pos
            } else if parent == "w:tblPr", let pos = Self.tblPrOrder.firstIndex(of: elementName) {
                let lastPos = childSeqIndex.last ?? -1
                if pos < lastPos {
                    validationError = "w:tblPr 子元素顺序违反 XSD：\(elementName)"
                    return
                }
                childSeqIndex[childSeqIndex.count - 1] = pos
            } else if parent == "w:numbering" {
                if elementName == "w:num" {
                    seenNumInNumbering = true
                } else if elementName == "w:abstractNum" && seenNumInNumbering {
                    validationError = "w:numbering 中 w:abstractNum 必须全部排在 w:num 之前"
                    return
                }
            }
        }

        if elementName == "w:ilvl", let valStr = attributeDict["w:val"], let lv = Int(valStr) {
            if lv < 0 || lv > 8 {
                validationError = "w:ilvl 超出 0..8 范围：\(lv)"
                return
            }
        }
        if elementName == "wp:docPr", let idStr = attributeDict["id"], let id = Int(idStr) {
            if id <= 0 || id > 2_147_483_646 || seenDocPrIds.contains(id) {
                validationError = "wp:docPr id 非法或重复：\(id)"
                return
            }
            seenDocPrIds.insert(id)
        }
        if elementName == "m:oMath" || elementName == "m:oMathPara" {
            if !stack.contains("w:p") {
                validationError = "\(elementName) 必须位于 w:p 内部"
                return
            }
            if elementName == "m:oMath" && stack.contains("m:oMath") {
                validationError = "m:oMath 不能嵌套 m:oMath"
                return
            }
        }
        if elementName == "w:tr" {
            trCellCountStack.append(0)
        }
        if elementName == "w:tc" {
            if !trCellCountStack.isEmpty {
                trCellCountStack[trCellCountStack.count - 1] += 1
                if trCellCountStack[trCellCountStack.count - 1] > 63 {
                    validationError = "w:tr 单元格超过 63 列上限"
                    return
                }
            }
            tcHasParagraphStack.append(false)
        }
        if elementName == "w:p" && !tcHasParagraphStack.isEmpty {
            tcHasParagraphStack[tcHasParagraphStack.count - 1] = true
        }

        stack.append(elementName)
        childSeqIndex.append(-1)
    }

    func parser(
        _ parser: XMLParser,
        didEndElement elementName: String,
        namespaceURI: String?,
        qualifiedName qName: String?
    ) {
        _ = stack.popLast()
        _ = childSeqIndex.popLast()
        if elementName == "w:tc", let hasP = tcHasParagraphStack.popLast(), !hasP {
            if validationError == nil {
                validationError = "w:tc 单元格内缺少必需的 w:p"
            }
        }
        if elementName == "w:tr", let count = trCellCountStack.popLast(), count == 0 {
            if validationError == nil {
                validationError = "w:tr 不能为空行"
            }
        }
    }
}

// MARK: - EPUB 3.3 电子书导出器与结构自检器（`mimetype` 首项 STORED 0-extra + OPF 3.0 + nav + NCX）

public struct EpubChapterInput: Equatable, Sendable {
    public var title: String
    public var markdown: String
    public var sourcePath: String

    public init(title: String, markdown: String, sourcePath: String = "") {
        self.title = title
        self.markdown = markdown
        self.sourcePath = sourcePath
    }
}

public enum EpubExporter {
    public static func export(
        title: String,
        author: String = "Markio",
        identifierSeed: String? = nil,
        modifiedIso: String = "2026-12-24T00:00:00Z",
        chapters: [EpubChapterInput],
        loadImageData: @escaping (String) -> Data? = { _ in nil }
    ) -> Data {
        let bookUid = deterministicUuidUrn(seed: identifierSeed ?? "\(title)|\(author)")
        let effectiveChapters = chapters.isEmpty ? [EpubChapterInput(title: title, markdown: "# \(title)\n")] : chapters

        // 建立文档路径 -> 章节文件名映射
        var pathToChapterHref: [String: String] = [:]
        for (idx, ch) in effectiveChapters.enumerated() where !ch.sourcePath.isEmpty {
            let file = String(format: "c%03d.xhtml", idx + 1)
            pathToChapterHref[ch.sourcePath] = file
            let stem = (ch.sourcePath as NSString).deletingPathExtension
            pathToChapterHref[stem] = file
            pathToChapterHref[(stem as NSString).lastPathComponent] = file
        }

        var mediaItems: [(id: String, href: String, mime: String, data: Data)] = []
        var imageMap: [String: String] = [:]

        func registerImage(_ target: String) -> String? {
            if let existing = imageMap[target] { return "../\(existing)" }
            guard let raw = loadImageData(target), !raw.isEmpty else { return nil }
            let clean = ImportCrypto.stripJpegGpsExif(raw)
            guard let sniffed = ImportCrypto.sniffImageType(clean) else { return nil }
            let idx = mediaItems.count + 1
            let href = "img/p\(idx).\(sniffed.ext)"
            mediaItems.append(("img\(idx)", href, sniffed.mime, clean))
            imageMap[target] = href
            return "../\(href)"
        }

        var renderedChapters: [(id: String, fileName: String, chapter: EpubChapterXhtml)] = []
        for (idx, input) in effectiveChapters.enumerated() {
            let cid = "c\(idx + 1)"
            let fileName = String(format: "c%03d.xhtml", idx + 1)
            let xhtml = EpubXhtmlWriter.writeChapter(
                markdown: input.markdown,
                fallbackTitle: input.title,
                chapterIndex: idx + 1,
                cssRelativeHref: "../book.css",
                imageHrefResolver: { registerImage($0) },
                docHrefResolver: { targetPath, _ in
                    if targetPath.isEmpty { return nil }
                    return pathToChapterHref[targetPath]
                }
            )
            renderedChapters.append((cid, fileName, xhtml))
        }

        let containerXml = """
        <?xml version="1.0" encoding="UTF-8"?>
        <container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container"><rootfiles><rootfile full-path="OEBPS/package.opf" media-type="application/oebps-package+xml"/></rootfiles></container>
        """

        let bookCss = """
        body{line-height:1.7;margin:0;padding:0 4%}
        h1,h2,h3,h4,h5,h6{line-height:1.35;break-after:avoid}
        pre{white-space:pre-wrap;overflow-wrap:anywhere;padding:.7em;background:#f6f6f6;font-size:.85em}
        img,svg{max-width:100%}
        table{border-collapse:collapse;width:100%}
        td,th{border:1px solid #bfbfbf;padding:.3em .6em}
        blockquote{margin:1em 0;padding-left:1em;border-left:.2em solid #bfbfbf}
        """

        // OPF 3.0 清单：严格按章节实际是否含 MathML / SVG 声明 properties（不漏写也不多写）
        var manifestXml = """
        <item id="nav" href="nav.xhtml" media-type="application/xhtml+xml" properties="nav"/>
        <item id="ncx" href="toc.ncx" media-type="application/x-dtbncx+xml"/>
        <item id="css" href="book.css" media-type="text/css"/>
        """
        for m in mediaItems {
            manifestXml += "\n<item id=\"\(m.id)\" href=\"\(m.href)\" media-type=\"\(m.mime)\"/>"
        }
        var spineXml = ""
        for ch in renderedChapters {
            var props: [String] = []
            if ch.chapter.hasMathML { props.append("mathml") }
            if ch.chapter.hasSvg { props.append("svg") }
            let propAttr = props.isEmpty ? "" : " properties=\"\(props.joined(separator: " "))\""
            manifestXml += "\n<item id=\"\(ch.id)\" href=\"text/\(ch.fileName)\" media-type=\"application/xhtml+xml\"\(propAttr)/>"
            spineXml += "<itemref idref=\"\(ch.id)\"/>"
        }

        let cleanModified = formatEpubModified(modifiedIso)
        let opfXml = """
        <?xml version="1.0" encoding="UTF-8"?>
        <package xmlns="http://www.idpf.org/2007/opf" version="3.0" unique-identifier="uid" xml:lang="zh-Hans">
        <metadata xmlns:dc="http://purl.org/dc/elements/1.1/">
        <dc:identifier id="uid">\(bookUid.webSafe)</dc:identifier>
        <dc:title>\(title.webSafe)</dc:title>
        <dc:language>zh-Hans</dc:language>
        <dc:creator>\(author.webSafe)</dc:creator>
        <meta property="dcterms:modified">\(cleanModified)</meta>
        </metadata>
        <manifest>
        \(manifestXml)
        </manifest>
        <spine toc="ncx">\(spineXml)</spine>
        </package>
        """

        // nav.xhtml 与 toc.ncx（顺序严格与 spine 一致）
        var navItems = ""
        var ncxPoints = ""
        var navSeq = 1
        for ch in renderedChapters {
            let label = ch.chapter.title.isEmpty ? title : ch.chapter.title
            let subHeadings = ch.chapter.headings.filter { $0.level == 2 }
            if subHeadings.isEmpty {
                navItems += "<li><a href=\"text/\(ch.fileName)\">\(label.webSafe)</a></li>"
                ncxPoints += "<navPoint id=\"n\(navSeq)\"><navLabel><text>\(label.webSafe)</text></navLabel><content src=\"text/\(ch.fileName)\"/></navPoint>"
                navSeq += 1
            } else {
                let pId = navSeq; navSeq += 1
                navItems += "<li><a href=\"text/\(ch.fileName)\">\(label.webSafe)</a><ol>"
                ncxPoints += "<navPoint id=\"n\(pId)\"><navLabel><text>\(label.webSafe)</text></navLabel><content src=\"text/\(ch.fileName)\"/>"
                for sub in subHeadings {
                    navItems += "<li><a href=\"text/\(ch.fileName)#\(sub.id)\">\(sub.title.webSafe)</a></li>"
                    ncxPoints += "<navPoint id=\"n\(navSeq)\"><navLabel><text>\(sub.title.webSafe)</text></navLabel><content src=\"text/\(ch.fileName)#\(sub.id)\"/></navPoint>"
                    navSeq += 1
                }
                navItems += "</ol></li>"
                ncxPoints += "</navPoint>"
            }
        }

        let navXhtml = """
        <?xml version="1.0" encoding="UTF-8"?>
        <!DOCTYPE html>
        <html xmlns="http://www.w3.org/1999/xhtml" xmlns:epub="http://www.idpf.org/2007/ops" lang="zh-Hans" xml:lang="zh-Hans"><head><meta charset="UTF-8"/><title>目录</title></head><body>
        <nav epub:type="toc"><h1>目录</h1><ol>\(navItems)</ol></nav>
        </body></html>
        """

        let tocNcx = """
        <?xml version="1.0" encoding="UTF-8"?>
        <ncx xmlns="http://www.daisy.org/z3986/2005/ncx/" version="2005-1" xml:lang="zh-Hans"><head><meta name="dtb:uid" content="\(bookUid.webSafe)"/></head><docTitle><text>\(title.webSafe)</text></docTitle><navMap>\(ncxPoints)</navMap></ncx>
        """

        var zipEntries: [(path: String, data: Data, compress: Bool)] = [
            ("mimetype", Data("application/epub+zip".utf8), false),
            ("META-INF/container.xml", Data(containerXml.utf8), true),
            ("OEBPS/package.opf", Data(opfXml.utf8), true),
            ("OEBPS/nav.xhtml", Data(navXhtml.utf8), true),
            ("OEBPS/toc.ncx", Data(tocNcx.utf8), true),
            ("OEBPS/book.css", Data(bookCss.utf8), true),
        ]
        for ch in renderedChapters {
            zipEntries.append(("OEBPS/text/\(ch.fileName)", Data(ch.chapter.xhtml.utf8), true))
        }
        for m in mediaItems {
            zipEntries.append(("OEBPS/\(m.href)", m.data, false))
        }
        return SafeZip.writeZip(zipEntries)
    }

    private static func deterministicUuidUrn(seed: String) -> String {
        let hex = Array(Digest.hex(Data(seed.utf8)))
        guard hex.count >= 32 else { return "urn:uuid:5a0c6f0e-3a55-4b7c-9d3c-2f1f6f0b7a11" }
        var chars = Array(hex[0..<32])
        chars[12] = "5"
        chars[16] = "9"
        return "urn:uuid:\(String(chars[0..<8]))-\(String(chars[8..<12]))-\(String(chars[12..<16]))-\(String(chars[16..<20]))-\(String(chars[20..<32]))"
    }

    private static func formatEpubModified(_ raw: String) -> String {
        if raw.count == 20 && raw.hasSuffix("Z") && raw.contains("T") { return raw }
        return "2026-12-24T00:00:00Z"
    }
}

public enum EpubValidator {
    /// 自写 EPUB 3.3 结构核验器：覆盖 `PKG_005/006/007`、`OPF_014/015`、`RSC_007/008/012`、`NAV_010/011` 与 `dtb:uid` 对账。
    public static func validate(_ zipData: Data) throws {
        // 1. 直接核查二进制本地文件头第 0 项：必须是 `mimetype`、STORED (method=0)、extraLen=0、正好 20 字节
        guard zipData.count >= 58,
              zipData[0] == 0x50, zipData[1] == 0x4B, zipData[2] == 0x03, zipData[3] == 0x04 else {
            throw ImportTrouble.corrupted("EPUB 不是合法的 ZIP 文件")
        }
        let method = UInt16(zipData[8]) | (UInt16(zipData[9]) << 8)
        let nameLen = Int(UInt16(zipData[26]) | (UInt16(zipData[27]) << 8))
        let extraLen = Int(UInt16(zipData[28]) | (UInt16(zipData[29]) << 8))
        guard nameLen == 8, String(decoding: zipData[30..<38], as: UTF8.self) == "mimetype" else {
            throw ImportTrouble.corrupted("EPUB PKG_006：第一个条目必须是 mimetype")
        }
        guard method == 0 else {
            throw ImportTrouble.corrupted("EPUB PKG_007：mimetype 必须为 STORED 未压缩")
        }
        guard extraLen == 0 else {
            throw ImportTrouble.corrupted("EPUB PKG_005：mimetype 本地头不能含 extra 字段")
        }
        guard String(decoding: zipData[38..<58], as: UTF8.self) == "application/epub+zip" else {
            throw ImportTrouble.corrupted("EPUB PKG_007：mimetype 内容不符")
        }

        let entries = try SafeZip.readEntries(from: zipData)
        let byPath = Dictionary(uniqueKeysWithValues: entries.map { ($0.path, $0.data) })

        // 2. 全部 XML / XHTML 严格解析良构性
        for (path, data) in byPath where path.hasSuffix(".xml") || path.hasSuffix(".opf") || path.hasSuffix(".xhtml") || path.hasSuffix(".ncx") {
            let parser = XMLParser(data: data)
            parser.shouldResolveExternalEntities = false
            guard parser.parse() else {
                throw ImportTrouble.corrupted("EPUB RSC_005：XML/XHTML 语法错误（\(path)）")
            }
        }

        guard let opfData = byPath["OEBPS/package.opf"] else {
            throw ImportTrouble.corrupted("EPUB 缺少 OEBPS/package.opf")
        }
        let opfText = String(decoding: opfData, as: UTF8.self)
        let opfDom = MiniDom.parse(opfText)

        let dcId = WebClipper.findFirst(in: opfDom) { $0.tag == "dc:identifier" || $0.tag == "identifier" }
            .map(WebClipper.domText)?.trimmingCharacters(in: .whitespacesAndNewlines) ?? ""
        guard !dcId.isEmpty else {
            throw ImportTrouble.corrupted("EPUB 缺少 dc:identifier")
        }

        // 3. 清单与实际 OEBPS 文件双向核对 + mathml / svg properties 精确匹配
        var manifestPaths: Set<String> = []
        var idToHref: [String: String] = [:]
        for item in WebClipper.collectAll(in: opfDom, where: { $0.tag == "item" }) {
            guard let id = item.attrs["id"], let href = item.attrs["href"] else { continue }
            let fullPath = "OEBPS/\(href)"
            guard let itemData = byPath[fullPath] else {
                throw ImportTrouble.corrupted("EPUB RSC_007：清单引用的文件不存在（\(fullPath)）")
            }
            manifestPaths.insert(fullPath)
            idToHref[id] = fullPath

            if fullPath.hasSuffix(".xhtml") && href != "nav.xhtml" {
                let text = String(decoding: itemData, as: UTF8.self)
                let props = Set((item.attrs["properties"] ?? "").split(whereSeparator: \.isWhitespace).map(String.init))
                let actualHasMath = text.contains("<math ") || text.contains("<math>")
                let actualHasSvg = text.contains("<svg ") || text.contains("<svg>")
                if actualHasMath != props.contains("mathml") {
                    throw ImportTrouble.corrupted("EPUB OPF_014/015：mathml 属性声明与正文不一致（\(fullPath)）")
                }
                if actualHasSvg != props.contains("svg") {
                    throw ImportTrouble.corrupted("EPUB OPF_014/015：svg 属性声明与正文不一致（\(fullPath)）")
                }
            }
        }
        for path in byPath.keys where path != "mimetype" && !path.hasPrefix("META-INF/") && path != "OEBPS/package.opf" {
            if !manifestPaths.contains(path) {
                throw ImportTrouble.corrupted("EPUB RSC_008：包内存在未列入清单的文件（\(path)）")
            }
        }

        // 4. dtb:uid 与 dc:identifier 一致
        if let ncxData = byPath["OEBPS/toc.ncx"] {
            let ncxDom = MiniDom.parse(String(decoding: ncxData, as: UTF8.self))
            let uidMeta = WebClipper.findFirst(in: ncxDom) { $0.tag == "meta" && $0.attrs["name"] == "dtb:uid" }
            if uidMeta?.attrs["content"] != dcId {
                throw ImportTrouble.corrupted("EPUB NCX dtb:uid 与 OPF dc:identifier 不一致")
            }
        }

        // 5. nav.xhtml 校验：无外链，且锚点与目标章节真实存在
        guard let navData = byPath["OEBPS/nav.xhtml"] else {
            throw ImportTrouble.corrupted("EPUB 缺少 OEBPS/nav.xhtml")
        }
        let navDom = MiniDom.parse(String(decoding: navData, as: UTF8.self))
        let tocNavs = WebClipper.collectAll(in: navDom) { $0.tag == "nav" && $0.attrs["epub:type"] == "toc" }
        guard tocNavs.count == 1 else {
            throw ImportTrouble.corrupted("EPUB nav.xhtml 必须恰好含一个 epub:type=\"toc\"")
        }
        let spineOrder = WebClipper.collectAll(in: opfDom) { $0.tag == "itemref" }
            .compactMap { $0.attrs["idref"].flatMap { idToHref[$0] } }
        var lastSpineIndex = -1
        for a in WebClipper.collectAll(in: tocNavs[0], where: { $0.tag == "a" }) {
            guard let href = a.attrs["href"], !href.isEmpty else { continue }
            if href.contains("://") {
                throw ImportTrouble.corrupted("EPUB NAV_010：目录内不能包含外链（\(href)）")
            }
            let parts = href.split(separator: "#", maxSplits: 1).map(String.init)
            let targetFile = "OEBPS/\(parts[0])"
            guard let targetData = byPath[targetFile] else {
                throw ImportTrouble.corrupted("EPUB RSC_007：目录目标不存在（\(targetFile)）")
            }
            if let sIdx = spineOrder.firstIndex(of: targetFile) {
                if sIdx < lastSpineIndex {
                    throw ImportTrouble.corrupted("EPUB NAV_011：目录顺序与 spine 不一致")
                }
                lastSpineIndex = sIdx
            }
            if parts.count == 2 {
                let anchor = parts[1]
                let targetText = String(decoding: targetData, as: UTF8.self)
                if !targetText.contains("id=\"\(anchor)\"") {
                    throw ImportTrouble.corrupted("EPUB RSC_012：目录指向的锚点不存在（\(href)）")
                }
            }
        }
    }
}

// MARK: - PDF 末尾增量补丁器（追加大纲 `/Outlines`、`/Lang (zh-CN)` 与康熙/CJK 部首字 → 统一汉字 `/ToUnicode`）

public struct PdfOutlineHeading: Equatable, Sendable {
    public var level: Int
    public var title: String
    /// 1-based 页码
    public var pageIndex: Int
    public var yPoints: Double

    public init(level: Int, title: String, pageIndex: Int, yPoints: Double = 780) {
        self.level = level
        self.title = title
        self.pageIndex = pageIndex
        self.yPoints = yPoints
    }
}

public enum PdfTailPatcher {
    /// Unicode EquivalentUnifiedIdeograph 常用康熙部首（U+2F00..U+2FD5）与 CJK 部首补充（U+2E80..U+2EF3）到标准汉字的对照表。
    public static let radicalToIdeograph: [UInt32: UInt32] = {
        let kangxi214: [UInt32] = [
            0x4E00, 0x4E28, 0x4E36, 0x4E3F, 0x4E59, 0x4E85, 0x4E8C, 0x4EA0, 0x4EBA, 0x513F,
            0x5165, 0x516B, 0x5182, 0x5196, 0x51AB, 0x51E0, 0x51F5, 0x5200, 0x529B, 0x52F9,
            0x5315, 0x531A, 0x5338, 0x5341, 0x535C, 0x5369, 0x5382, 0x53B6, 0x53C8, 0x53E3,
            0x56D7, 0x571F, 0x58EB, 0x5902, 0x590A, 0x5915, 0x5927, 0x5973, 0x5B50, 0x5B80,
            0x5BF8, 0x5C0F, 0x5C22, 0x5C38, 0x5C6E, 0x5C71, 0x5DDB, 0x5DE5, 0x5DF1, 0x5DFE,
            0x5E72, 0x5E7A, 0x5E7F, 0x5EF4, 0x5EFE, 0x5F0B, 0x5F13, 0x5F50, 0x5F61, 0x5F73,
            0x5FC3, 0x6208, 0x6236, 0x624B, 0x652F, 0x6534, 0x6587, 0x6597, 0x65A4, 0x65B9,
            0x65E0, 0x65E5, 0x66F0, 0x6708, 0x6728, 0x6B20, 0x6B62, 0x6B79, 0x6BB3, 0x6BCB,
            0x6BD4, 0x6BDB, 0x6C0F, 0x6C14, 0x6C34, 0x706B, 0x722A, 0x7236, 0x723B, 0x723F,
            0x7247, 0x7259, 0x725B, 0x72AC, 0x7384, 0x7389, 0x74DC, 0x74E6, 0x7518, 0x751F,
            0x7528, 0x7530, 0x758B, 0x7592, 0x7676, 0x767D, 0x76AE, 0x76BF, 0x76EE, 0x77DB,
            0x77E2, 0x77F3, 0x793A, 0x79B8, 0x79BE, 0x7A74, 0x7ACB, 0x7AF9, 0x7C73, 0x7CF8,
            0x7F36, 0x7F51, 0x7F8A, 0x7FBD, 0x8001, 0x800C, 0x8012, 0x8033, 0x807F, 0x8089,
            0x81E3, 0x81EA, 0x81F3, 0x81FC, 0x820C, 0x821B, 0x821F, 0x826E, 0x8272, 0x8278,
            0x864D, 0x866B, 0x8840, 0x884C, 0x8863, 0x897E, 0x898B, 0x89D2, 0x8A00, 0x8C37,
            0x8C46, 0x8C55, 0x8C78, 0x8C9D, 0x8D64, 0x8D70, 0x8DB3, 0x8EAB, 0x8ECA, 0x8F9B,
            0x8FB0, 0x8FB5, 0x9091, 0x9149, 0x91C6, 0x91CC, 0x91D1, 0x9577, 0x9580, 0x961C,
            0x96B6, 0x96B9, 0x96E8, 0x9751, 0x975E, 0x9762, 0x9769, 0x97CB, 0x97ED, 0x97F3,
            0x9801, 0x98A8, 0x98DB, 0x98DF, 0x9996, 0x9999, 0x99AC, 0x9AA8, 0x9AD8, 0x9ADF,
            0x9B25, 0x9B2F, 0x9B32, 0x9B3C, 0x9B5A, 0x9CE5, 0x9E75, 0x9E7F, 0x9EA5, 0x9EBB,
            0x9EC3, 0x9ECD, 0x9ED1, 0x9EF9, 0x9EFD, 0x9F0E, 0x9F13, 0x9F20, 0x9F3B, 0x9F4A,
            0x9F52, 0x9F8D, 0x9F9C, 0x9FA0,
        ]
        var map: [UInt32: UInt32] = [:]
        for (i, target) in kangxi214.enumerated() {
            map[0x2F00 + UInt32(i)] = target
        }
        // CJK Radicals Supplement 高频等价字（含 ⻛ -> 风 98CE 等）
        let supplement: [(UInt32, UInt32)] = [
            (0x2E81, 0x5382), (0x2E84, 0x4E59), (0x2E85, 0x4EBB), (0x2E88, 0x5200), (0x2E89, 0x5202),
            (0x2E8E, 0x5140), (0x2E95, 0x5F50), (0x2E96, 0x5FC4), (0x2E97, 0x624C), (0x2E99, 0x6535),
            (0x2EA1, 0x6C35), (0x2EA3, 0x706C), (0x2EA8, 0x72AD), (0x2EAA, 0x758B), (0x2EAD, 0x793B),
            (0x2EAF, 0x7CF9), (0x2EB9, 0x8002), (0x2EBC, 0x6708), (0x2EBE, 0x8279), (0x2EC2, 0x8864),
            (0x2EC5, 0x89C1), (0x2ECA, 0x8DB3), (0x2ECB, 0x8F66), (0x2ECC, 0x8FB6), (0x2ED6, 0x9485),
            (0x2ED7, 0x957F), (0x2ED8, 0x95E8), (0x2EDB, 0x98CE), (0x2EDC, 0x98DE), (0x2EDE, 0x9963),
            (0x2EE0, 0x9A6C), (0x2EE5, 0x9C7C), (0x2EE6, 0x9E1F), (0x2EE8, 0x9EA6), (0x2EE9, 0x9EC4),
            (0x2EEB, 0x9F50), (0x2EED, 0x9F7F), (0x2EEE, 0x9F99), (0x2EEF, 0x9F9F),
        ]
        for (k, v) in supplement { map[k] = v }
        return map
    }()

    /// 对经典 xref PDF 追加增量更新（部首字 ToUnicode 修正 + 书签大纲 + 中文语言元数据）。若遇到 xref 流或加密 PDF，原样无损返回。
    public static func patch(
        pdfData: Data,
        title: String? = nil,
        headings: [PdfOutlineHeading] = []
    ) -> Data {
        guard let latin = String(data: pdfData, encoding: .isoLatin1),
              !latin.contains("/Encrypt"),
              let startXrefRange = latin.range(of: "startxref", options: .backwards) else {
            return pdfData
        }
        let afterStart = latin[startXrefRange.upperBound...].drop { $0 == " " || $0 == "\r" || $0 == "\n" }
        let offsetDigits = afterStart.prefix { $0.isASCII && $0.isNumber }
        guard let oldStartXref = Int(offsetDigits), oldStartXref > 0, oldStartXref < pdfData.count else {
            return pdfData
        }

        let xrefTail = String(data: Data(pdfData[oldStartXref...]), encoding: .isoLatin1) ?? ""
        guard xrefTail.hasPrefix("xref"),
              let trailerRange = xrefTail.range(of: "trailer") else {
            return pdfData
        }
        let trailerStr = String(xrefTail[trailerRange.upperBound...])
        guard let rootObjId = extractRefObjectId(in: trailerStr, key: "/Root"),
              let oldSize = extractIntValue(in: trailerStr, key: "/Size") else {
            return pdfData
        }

        // 解析经典 xref 表中的对象偏移
        let objOffsets = parseClassicXref(String(xrefTail[..<trailerRange.lowerBound]))
        guard let rootOffset = objOffsets[rootObjId],
              let rootDictBody = readObjectDict(in: latin, atOffset: rootOffset, expectedId: rootObjId) else {
            return pdfData
        }

        var updatedObjects: [(id: Int, bytes: Data)] = []

        // 1. 扫描并修复全部 `/CIDInit` ToUnicode CMap 流中的部首字码位
        for (objId, offset) in objOffsets.sorted(by: { $0.key < $1.key }) {
            if let patchedObj = tryPatchToUnicodeObject(pdfData: pdfData, latin: latin, objId: objId, offset: offset) {
                updatedObjects.append((objId, patchedObj))
            }
        }

        var nextObjId = oldSize

        // 2. 构建 `/Outlines` 书签对象树
        var outlinesRootId: Int?
        if !headings.isEmpty {
            let pageObjIds = collectPageObjectIds(latin: latin, objOffsets: objOffsets)
            let rootId = nextObjId; nextObjId += 1
            outlinesRootId = rootId
            let itemIds = headings.map { _ -> Int in defer { nextObjId += 1 }; return nextObjId }

            for (idx, h) in headings.enumerated() {
                let myId = itemIds[idx]
                let prevPart = idx > 0 ? " /Prev \(itemIds[idx - 1]) 0 R" : ""
                let nextPart = idx + 1 < itemIds.count ? " /Next \(itemIds[idx + 1]) 0 R" : ""
                let titleHex = utf16BeHex(h.title)
                let destPart: String
                let pIdx = max(0, min(pageObjIds.count - 1, h.pageIndex - 1))
                if !pageObjIds.isEmpty {
                    destPart = " /Dest [\(pageObjIds[pIdx]) 0 R /XYZ 0 \(Int(h.yPoints)) 0]"
                } else {
                    destPart = ""
                }
                let objStr = "\(myId) 0 obj\n<< /Title <\(titleHex)> /Parent \(rootId) 0 R\(prevPart)\(nextPart)\(destPart) >>\nendobj\n"
                updatedObjects.append((myId, Data(objStr.utf8)))
            }
            let firstId = itemIds.first!
            let lastId = itemIds.last!
            let rootOutlineStr = "\(rootId) 0 obj\n<< /Type /Outlines /First \(firstId) 0 R /Last \(lastId) 0 R /Count \(itemIds.count) >>\nendobj\n"
            updatedObjects.append((rootId, Data(rootOutlineStr.utf8)))
        }

        // 3. 追加 `/Info` 标题（若传入了 title）
        var infoObjId = extractRefObjectId(in: trailerStr, key: "/Info")
        if let title, !title.isEmpty {
            let iid = nextObjId; nextObjId += 1
            infoObjId = iid
            let infoStr = "\(iid) 0 obj\n<< /Title <\(utf16BeHex(title))> /Producer (Markio) >>\nendobj\n"
            updatedObjects.append((iid, Data(infoStr.utf8)))
        }

        // 4. 更新 `/Root` Catalog（补 `/Lang (zh-CN)` 与 `/Outlines`）
        var patchedRootDict = rootDictBody
        if !patchedRootDict.contains("/Lang") {
            patchedRootDict += " /Lang (zh-CN)"
        }
        if let outlinesRootId {
            patchedRootDict = stripDictKey(patchedRootDict, key: "/Outlines")
            patchedRootDict += " /Outlines \(outlinesRootId) 0 R /PageMode /UseOutlines"
        }
        if updatedObjects.isEmpty && patchedRootDict == rootDictBody {
            return pdfData
        }
        let rootObjStr = "\(rootObjId) 0 obj\n<<\(patchedRootDict)>>\nendobj\n"
        updatedObjects.append((rootObjId, Data(rootObjStr.utf8)))

        // 按对象号排序并写出增量段与精确 20 字节一行的经典 xref
        updatedObjects.sort { $0.id < $1.id }
        var out = pdfData
        if out.last != 0x0A { out.append(0x0A) }

        var newOffsets: [(id: Int, offset: Int)] = []
        for item in updatedObjects {
            newOffsets.append((item.id, out.count))
            out.append(item.bytes)
        }

        let newXrefOffset = out.count
        var xrefText = "xref\n0 1\n0000000000 65535 f \n"
        var idx = 0
        while idx < newOffsets.count {
            var runEnd = idx + 1
            while runEnd < newOffsets.count && newOffsets[runEnd].id == newOffsets[runEnd - 1].id + 1 {
                runEnd += 1
            }
            xrefText += "\(newOffsets[idx].id) \(runEnd - idx)\n"
            for j in idx..<runEnd {
                // 每行严格 20 字节：10 位偏移 + 空格 + 5 位代数 + 空格 + 'n' + 空格 + '\n'
                xrefText += String(format: "%010d 00000 n \n", newOffsets[j].offset)
            }
            idx = runEnd
        }

        var newTrailer = "trailer\n<< /Size \(nextObjId) /Root \(rootObjId) 0 R"
        if let infoObjId {
            newTrailer += " /Info \(infoObjId) 0 R"
        }
        newTrailer += " /Prev \(oldStartXref) >>\nstartxref\n\(newXrefOffset)\n%%EOF\n"
        out.append(Data((xrefText + newTrailer).utf8))
        return out
    }

    public static func rewriteToUnicodeCMap(_ cmap: String) -> (patched: String, changed: Bool) {
        var changed = false
        var lines = cmap.replacingOccurrences(of: "\r\n", with: "\n").components(separatedBy: "\n")
        var i = 0
        while i < lines.count {
            let trimmed = lines[i].trimmingCharacters(in: .whitespaces)
            if trimmed.hasSuffix("beginbfchar") {
                i += 1
                while i < lines.count && !lines[i].trimmingCharacters(in: .whitespaces).hasPrefix("endbfchar") {
                    let tokens = extractHexBrackets(lines[i])
                    if tokens.count == 2, let dstVal = UInt32(tokens[1], radix: 16), let mapped = radicalToIdeograph[dstVal] {
                        lines[i] = "<\(tokens[0])> <\(String(format: "%04X", mapped))>"
                        changed = true
                    }
                    i += 1
                }
            } else if trimmed.hasSuffix("beginbfrange") {
                i += 1
                while i < lines.count && !lines[i].trimmingCharacters(in: .whitespaces).hasPrefix("endbfrange") {
                    let tokens = extractHexBrackets(lines[i])
                    if tokens.count == 3 && !lines[i].contains("["),
                       let lo = UInt32(tokens[0], radix: 16),
                       let hi = UInt32(tokens[1], radix: 16),
                       let startDst = UInt32(tokens[2], radix: 16),
                       hi >= lo && (hi - lo) <= 512 {
                        var hit = false
                        var arr: [String] = []
                        for step in 0...(hi - lo) {
                            let code = startDst + step
                            if let mapped = radicalToIdeograph[code] {
                                arr.append("<\(String(format: "%04X", mapped))>")
                                hit = true
                            } else {
                                arr.append("<\(String(format: "%04X", code))>")
                            }
                        }
                        if hit {
                            lines[i] = "<\(tokens[0])> <\(tokens[1])> [\(arr.joined(separator: " "))]"
                            changed = true
                        }
                    }
                    i += 1
                }
            }
            i += 1
        }
        return (lines.joined(separator: "\n"), changed)
    }

    private static func tryPatchToUnicodeObject(pdfData: Data, latin: String, objId: Int, offset: Int) -> Data? {
        guard offset >= 0 && offset < pdfData.count else { return nil }
        let slice = String(data: Data(pdfData[offset..<min(pdfData.count, offset + 4096)]), encoding: .isoLatin1) ?? ""
        guard slice.hasPrefix("\(objId) 0 obj"),
              let streamMarker = slice.range(of: "stream") else { return nil }
        let headerPart = String(slice[..<streamMarker.lowerBound])
        var dataStart = offset + headerPart.utf8.count + "stream".count
        if dataStart < pdfData.count && pdfData[dataStart] == 0x0D { dataStart += 1 }
        if dataStart < pdfData.count && pdfData[dataStart] == 0x0A { dataStart += 1 }
        guard let len = extractIntValue(in: headerPart, key: "/Length"),
              len > 0, dataStart + len <= pdfData.count else { return nil }

        let rawStream = Data(pdfData[dataStart..<(dataStart + len)])
        let isFlate = headerPart.contains("/FlateDecode")
        let decodedBytes: Data
        if isFlate {
            guard let inf = zlibDecompress(rawStream) else { return nil }
            decodedBytes = inf
        } else {
            decodedBytes = rawStream
        }
        let cmapStr = String(data: decodedBytes, encoding: .isoLatin1) ?? ""
        guard cmapStr.contains("/CIDInit") && (cmapStr.contains("beginbfchar") || cmapStr.contains("beginbfrange")) else {
            return nil
        }
        let (patchedStr, changed) = rewriteToUnicodeCMap(cmapStr)
        guard changed else { return nil }

        let newStreamData: Data
        let filterDict: String
        if isFlate, let comp = zlibCompress(Data(patchedStr.utf8)) {
            newStreamData = comp
            filterDict = "/Filter /FlateDecode "
        } else {
            newStreamData = Data(patchedStr.utf8)
            filterDict = ""
        }
        var out = Data("\(objId) 0 obj\n<< \(filterDict)/Length \(newStreamData.count) >>\nstream\n".utf8)
        out.append(newStreamData)
        out.append(Data("\nendstream\nendobj\n".utf8))
        return out
    }

    private static func zlibDecompress(_ data: Data) -> Data? {
        guard !data.isEmpty else { return Data() }
        return data.withUnsafeBytes { rawBuf -> Data? in
            guard let base = rawBuf.bindMemory(to: Bytef.self).baseAddress else { return nil }
            var strm = z_stream()
            strm.next_in = UnsafeMutablePointer<Bytef>(mutating: base)
            strm.avail_in = uInt(data.count)
            guard inflateInit_(&strm, ZLIB_VERSION, Int32(MemoryLayout<z_stream>.size)) == Z_OK else { return nil }
            defer { _ = inflateEnd(&strm) }
            var out = Data()
            var buf = [UInt8](repeating: 0, count: 16_384)
            while true {
                let rc = buf.withUnsafeMutableBytes { outRaw -> Int32 in
                    strm.next_out = outRaw.bindMemory(to: Bytef.self).baseAddress
                    strm.avail_out = uInt(outRaw.count)
                    return inflate(&strm, Z_NO_FLUSH)
                }
                let produced = buf.count - Int(strm.avail_out)
                if produced > 0 { out.append(buf, count: produced) }
                if rc == Z_STREAM_END { return out }
                if rc != Z_OK { return nil }
            }
        }
    }

    private static func zlibCompress(_ data: Data) -> Data? {
        var bound = compressBound(uLong(data.count))
        var out = Data(count: Int(bound))
        let rc = data.withUnsafeBytes { srcRaw -> Int32 in
            out.withUnsafeMutableBytes { dstRaw -> Int32 in
                guard let s = srcRaw.bindMemory(to: Bytef.self).baseAddress,
                      let d = dstRaw.bindMemory(to: Bytef.self).baseAddress else { return Z_MEM_ERROR }
                return compress2(d, &bound, s, uLong(data.count), Z_DEFAULT_COMPRESSION)
            }
        }
        guard rc == Z_OK else { return nil }
        out.count = Int(bound)
        return out
    }

    private static func extractHexBrackets(_ line: String) -> [String] {
        var res: [String] = []
        var cur = line.startIndex
        while let lt = line[cur...].firstIndex(of: "<"),
              let gt = line[lt...].firstIndex(of: ">") {
            let inner = String(line[line.index(after: lt)..<gt]).trimmingCharacters(in: .whitespaces)
            if !inner.isEmpty && inner.allSatisfy(\.isHexDigit) {
                res.append(inner)
            }
            cur = line.index(after: gt)
        }
        return res
    }

    private static func parseClassicXref(_ text: String) -> [Int: Int] {
        var map: [Int: Int] = [:]
        let lines = text.replacingOccurrences(of: "\r\n", with: "\n").components(separatedBy: "\n")
        var i = 0
        while i < lines.count {
            let t = lines[i].trimmingCharacters(in: .whitespaces)
            let parts = t.split(separator: " ")
            if parts.count == 2, let firstId = Int(parts[0]), let count = Int(parts[1]) {
                for step in 0..<count {
                    let rowIdx = i + 1 + step
                    guard rowIdx < lines.count else { break }
                    let fields = lines[rowIdx].trimmingCharacters(in: .whitespaces).split(separator: " ")
                    if fields.count >= 3 && fields[2] == "n", let off = Int(fields[0]) {
                        map[firstId + step] = off
                    }
                }
                i += count + 1
                continue
            }
            i += 1
        }
        return map
    }

    private static func collectPageObjectIds(latin: String, objOffsets: [Int: Int]) -> [Int] {
        var pages: [Int] = []
        for (id, off) in objOffsets.sorted(by: { $0.key < $1.key }) {
            if let dict = readObjectDict(in: latin, atOffset: off, expectedId: id),
               dict.contains("/Type /Page") && !dict.contains("/Type /Pages") {
                pages.append(id)
            }
        }
        return pages
    }

    private static func readObjectDict(in latin: String, atOffset offset: Int, expectedId: Int) -> String? {
        guard offset >= 0 && offset < latin.utf8.count else { return nil }
        let idx = latin.utf8.index(latin.utf8.startIndex, offsetBy: offset)
        let sub = String(latin[idx...].prefix(4096))
        guard sub.hasPrefix("\(expectedId) 0 obj"),
              let open = sub.range(of: "<<"),
              let endObj = sub.range(of: "endobj") else { return nil }
        let between = sub[open.upperBound..<endObj.lowerBound]
        guard let close = between.range(of: ">>", options: .backwards) else { return nil }
        return String(between[..<close.lowerBound])
    }

    private static func stripDictKey(_ dict: String, key: String) -> String {
        guard let r = dict.range(of: key) else { return dict }
        let tail = dict[r.upperBound...].drop { $0 == " " }
        let afterRef = tail.drop { $0.isNumber || $0 == " " || $0 == "R" }
        return String(dict[..<r.lowerBound]) + String(afterRef)
    }

    private static func extractRefObjectId(in text: String, key: String) -> Int? {
        guard let r = text.range(of: key) else { return nil }
        let rest = text[r.upperBound...].drop { $0 == " " || $0 == "\n" || $0 == "\r" }
        let digits = rest.prefix { $0.isASCII && $0.isNumber }
        return Int(digits)
    }

    private static func extractIntValue(in text: String, key: String) -> Int? {
        extractRefObjectId(in: text, key: key)
    }

    private static func utf16BeHex(_ text: String) -> String {
        var out = "FEFF"
        for unit in text.utf16 {
            out += String(format: "%04X", unit)
        }
        return out
    }
}

// MARK: - 文件夹转静态网站导出器（公开清单预检、大小写/NFC 重名消解、逐段编码链接、离线中文二元分词搜索、原子替换）

public struct StaticSitePreflight: Equatable, Sendable {
    public var exportedPaths: [String]
    public var skippedPrivateOrDraft: [String]
    public var clippedCopyrightPaths: [String]
    public var referencedAttachments: [String]
    public var unreferencedAttachments: [String]
    public var collisionRenames: [(source: String, htmlPath: String)]
    public var totalBytes: Int
    public var largestFive: [(path: String, bytes: Int)]

    public init(
        exportedPaths: [String],
        skippedPrivateOrDraft: [String],
        clippedCopyrightPaths: [String],
        referencedAttachments: [String],
        unreferencedAttachments: [String],
        collisionRenames: [(source: String, htmlPath: String)],
        totalBytes: Int,
        largestFive: [(path: String, bytes: Int)]
    ) {
        self.exportedPaths = exportedPaths
        self.skippedPrivateOrDraft = skippedPrivateOrDraft
        self.clippedCopyrightPaths = clippedCopyrightPaths
        self.referencedAttachments = referencedAttachments
        self.unreferencedAttachments = unreferencedAttachments
        self.collisionRenames = collisionRenames
        self.totalBytes = totalBytes
        self.largestFive = largestFive
    }

    public static func == (lhs: StaticSitePreflight, rhs: StaticSitePreflight) -> Bool {
        lhs.exportedPaths == rhs.exportedPaths
            && lhs.skippedPrivateOrDraft == rhs.skippedPrivateOrDraft
            && lhs.referencedAttachments == rhs.referencedAttachments
            && lhs.unreferencedAttachments == rhs.unreferencedAttachments
            && lhs.totalBytes == rhs.totalBytes
    }
}

public enum StaticSiteExporter {
    public static func shouldSkipNote(relativePath: String, markdown: String) -> Bool {
        let segments = relativePath.split(separator: "/")
        if segments.contains(where: { $0.hasPrefix(".") || $0 == "回收站" || $0 == "模板" || $0.lowercased() == "templates" || $0.lowercased() == ".trash" }) {
            return true
        }
        if let fm = analyze(markdown).front {
            if fm["private"] == .bool(true) || fm["draft"] == .bool(true) || fm["publish"] == .bool(false) {
                return true
            }
        }
        return false
    }

    public static func preflight(
        files: [String: String],
        attachments: [String: Data] = [:]
    ) -> StaticSitePreflight {
        let plan = buildSitePlan(files: files, attachments: attachments)
        var sized: [(path: String, bytes: Int)] = []
        for p in plan.exportedPaths {
            sized.append((p, (files[p] ?? "").utf8.count))
        }
        for a in plan.referencedAttachments {
            sized.append((a, attachments[a]?.count ?? 0))
        }
        let total = sized.reduce(0) { $0 + $1.bytes }
        let top5 = Array(sized.sorted { $0.bytes > $1.bytes }.prefix(5))
        return StaticSitePreflight(
            exportedPaths: plan.exportedPaths,
            skippedPrivateOrDraft: plan.skipped,
            clippedCopyrightPaths: plan.clippedPaths,
            referencedAttachments: plan.referencedAttachments,
            unreferencedAttachments: plan.unreferencedAttachments,
            collisionRenames: plan.collisions,
            totalBytes: total,
            largestFive: top5
        )
    }

    /// 导出整套静态网站到内存字典（同时供落盘与跨端用例核验）。
    public static func buildFiles(
        files: [String: String],
        attachments: [String: Data] = [:],
        siteTitle: String,
        siteUrl: String = "",
        author: String = "Markio"
    ) -> [String: Data] {
        let plan = buildSitePlan(files: files, attachments: attachments)
        var out: [String: Data] = [:]
        out[".nojekyll"] = Data()
        out["style.css"] = Data(siteCss.utf8)
        out["search.js"] = Data(offlineSearchJs.utf8)

        let cleanSiteUrl = siteUrl.trimmingCharacters(in: .whitespacesAndNewlines).replacingOccurrences(of: "/+$", with: "", options: .regularExpression)

        var searchEntries: [[String: String]] = []
        var feedEntries: [(title: String, htmlPath: String, updated: String, excerpt: String)] = []

        for srcPath in plan.exportedPaths {
            guard let md = files[srcPath], let htmlPath = plan.sourceToHtmlPath[srcPath] else { continue }
            let analysis = analyze(md)
            let pageTitle = analysis.title ?? (((srcPath as NSString).lastPathComponent as NSString).deletingPathExtension)
            let depth = htmlPath.split(separator: "/").count - 1
            let rootPrefix = depth > 0 ? String(repeating: "../", count: depth) : ""

            let (articleHtml, _) = StaticSiteHtmlWriter.renderArticleBody(
                markdown: md,
                resolveDocHref: { target, anchor in
                    guard let dstHtml = resolveNoteTarget(target, fromSource: srcPath, lookup: plan.lookupToHtmlPath) else {
                        return nil
                    }
                    return StaticSiteHtmlWriter.relativeEncodedHref(from: htmlPath, to: dstHtml, anchor: anchor)
                },
                resolveAssetHref: { assetTarget in
                    guard let dstAsset = resolveAssetTarget(assetTarget, fromSource: srcPath, attachments: attachments) else {
                        return nil
                    }
                    return StaticSiteHtmlWriter.relativeEncodedHref(from: htmlPath, to: dstAsset)
                }
            )

            let feedLinkTag = cleanSiteUrl.isEmpty ? "" : "<link rel=\"alternate\" type=\"application/atom+xml\" href=\"\(rootPrefix)feed.xml\">"
            let fullHtml = """
            <!doctype html><html lang="zh-CN"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>\(pageTitle.webSafe) - \(siteTitle.webSafe)</title><link rel="stylesheet" href="\(rootPrefix)style.css">\(feedLinkTag)</head><body data-root="\(rootPrefix)"><header class="site-head"><a class="site-brand" href="\(rootPrefix)index.html">\(siteTitle.webSafe)</a><input id="site-search-input" type="search" placeholder="搜索笔记…"><div id="site-search-results"></div></header><main><article>\(articleHtml)</article></main><script src="\(rootPrefix)search-data.js" defer></script><script src="\(rootPrefix)search.js" defer></script></body></html>
            """
            out[htmlPath] = Data(fullHtml.utf8)

            let plainExcerpt = analysis.blocks
                .filter { $0.kind != .credential }
                .map(\.text)
                .joined(separator: " ")
                .trimmingCharacters(in: .whitespacesAndNewlines)
            searchEntries.append([
                "u": StaticSiteHtmlWriter.encodePathSegments(htmlPath),
                "t": pageTitle,
                "x": String(plainExcerpt.prefix(4000)),
            ])

            let updatedDate: String = {
                if case .text(let u)? = analysis.front?["updated"], u.count >= 10 { return String(u.prefix(10)) }
                if case .text(let d)? = analysis.front?["date"], d.count >= 10 { return String(d.prefix(10)) }
                return "2026-12-24"
            }()
            feedEntries.append((pageTitle, htmlPath, updatedDate, String(plainExcerpt.prefix(240))))
        }

        // 若用户自己没有 `index.md` 或 `README.md`，才自动生成目录首页，绝不覆盖用户自己的首页
        if out["index.html"] == nil {
            var listHtml = "<h1>\(siteTitle.webSafe)</h1><ul class=\"note-list\">"
            for item in feedEntries {
                let href = StaticSiteHtmlWriter.encodePathSegments(item.htmlPath)
                listHtml += "<li><a href=\"\(href.webSafe)\">\(item.title.webSafe)</a></li>"
            }
            listHtml += "</ul>"
            let indexPage = """
            <!doctype html><html lang="zh-CN"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>\(siteTitle.webSafe)</title><link rel="stylesheet" href="style.css"></head><body data-root=""><header class="site-head"><a class="site-brand" href="index.html">\(siteTitle.webSafe)</a><input id="site-search-input" type="search" placeholder="搜索笔记…"><div id="site-search-results"></div></header><main><article>\(listHtml)</article></main><script src="search-data.js" defer></script><script src="search.js" defer></script></body></html>
            """
            out["index.html"] = Data(indexPage.utf8)
        }

        // 404.html（可在任意深度触发：填了站点地址用绝对链接，否则不放相对链接）
        let homeLink404 = cleanSiteUrl.isEmpty ? "" : "<p><a href=\"\(cleanSiteUrl.webSafe)/index.html\">返回首页</a></p>"
        let page404 = "<!doctype html><html lang=\"zh-CN\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"><title>未找到页面 - \(siteTitle.webSafe)</title></head><body><main style=\"max-width:640px;margin:64px auto;padding:0 20px;\"><h1>未找到这一页</h1>\(homeLink404)</main></body></html>"
        out["404.html"] = Data(page404.utf8)

        // search-data.js（转义 `<`、U+2028、U+2029，支持双击 `file://` 直接离线搜索）
        let jsonBytes = (try? JSONSerialization.data(withJSONObject: searchEntries)) ?? Data("[]".utf8)
        let safeJson = String(decoding: jsonBytes, as: UTF8.self)
            .replacingOccurrences(of: "<", with: "\\u003c")
            .replacingOccurrences(of: "\u{2028}", with: "\\u2028")
            .replacingOccurrences(of: "\u{2029}", with: "\\u2029")
        out["search-data.js"] = Data("window.siteSearch=\(safeJson);\n".utf8)

        // 拷贝被引用到的附件（JPEG 自动去除 GPS 位置 EXIF）
        for assetPath in plan.referencedAttachments {
            if let raw = attachments[assetPath] {
                out[assetPath] = ImportCrypto.stripJpegGpsExif(raw)
            }
        }

        // 填写了站点地址时生成 Atom `feed.xml` 与 `sitemap.xml`
        if !cleanSiteUrl.isEmpty {
            var atom = "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<feed xmlns=\"http://www.w3.org/2005/Atom\" xml:lang=\"zh-CN\"><title>\(siteTitle.webSafe)</title><id>\(cleanSiteUrl.webSafe)/</id><updated>2026-12-24T00:00:00Z</updated><author><name>\(author.webSafe)</name></author><link rel=\"self\" href=\"\(cleanSiteUrl.webSafe)/feed.xml\"/><link href=\"\(cleanSiteUrl.webSafe)/\"/>\n"
            for item in feedEntries.prefix(20) {
                let absHref = "\(cleanSiteUrl)/\(StaticSiteHtmlWriter.encodePathSegments(item.htmlPath))"
                let uid = "urn:uuid:" + String(Digest.hex(Data(item.htmlPath.utf8)).prefix(32))
                atom += "<entry><title>\(item.title.webSafe)</title><id>\(uid)</id><link href=\"\(absHref.webSafe)\"/><updated>\(item.updated)T00:00:00Z</updated><content type=\"html\">\("&lt;p&gt;\(item.excerpt.webSafe.webSafe)&lt;/p&gt;")</content></entry>\n"
            }
            atom += "</feed>\n"
            out["feed.xml"] = Data(atom.utf8)

            var sitemap = "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<urlset xmlns=\"http://www.sitemaps.org/schemas/sitemap/0.9\">\n"
            for item in feedEntries.prefix(50_000) {
                let absHref = "\(cleanSiteUrl)/\(StaticSiteHtmlWriter.encodePathSegments(item.htmlPath))"
                if absHref.count < 2048 {
                    sitemap += "<url><loc>\(absHref.webSafe)</loc><lastmod>\(item.updated)</lastmod></url>\n"
                }
            }
            sitemap += "</urlset>\n"
            out["sitemap.xml"] = Data(sitemap.utf8)
        }

        return out
    }

    /// 原子落盘导出：先写旁边的临时目录，确认目标目录无无关用户文件后再整棵替换。
    public static func exportToDirectory(
        files: [String: String],
        attachments: [String: Data] = [:],
        siteTitle: String,
        siteUrl: String = "",
        author: String = "Markio",
        destinationURL: URL
    ) throws {
        let fm = FileManager.default
        if fm.fileExists(atPath: destinationURL.path) {
            let contents = (try? fm.contentsOfDirectory(atPath: destinationURL.path)) ?? []
            let markerExists = fm.fileExists(atPath: destinationURL.appendingPathComponent(".nojekyll").path)
                && fm.fileExists(atPath: destinationURL.appendingPathComponent("search-data.js").path)
            if !contents.isEmpty && !markerExists {
                throw ImportTrouble.unsupportedFormat("目标文件夹里已有其他非网站导出的文件，为防误删已停止，请换一个空文件夹。")
            }
        }

        let built = buildFiles(files: files, attachments: attachments, siteTitle: siteTitle, siteUrl: siteUrl, author: author)
        let parent = destinationURL.deletingLastPathComponent()
        try fm.createDirectory(at: parent, withIntermediateDirectories: true)
        let staging = parent.appendingPathComponent(".\(destinationURL.lastPathComponent)-staging-\(UUID().uuidString.prefix(8))")
        try fm.createDirectory(at: staging, withIntermediateDirectories: true)

        do {
            for (relPath, data) in built {
                let dst = staging.appendingPathComponent(relPath)
                try fm.createDirectory(at: dst.deletingLastPathComponent(), withIntermediateDirectories: true)
                try data.write(to: dst, options: .atomic)
            }
            if fm.fileExists(atPath: destinationURL.path) {
                _ = try fm.replaceItemAt(destinationURL, withItemAt: staging)
            } else {
                try fm.moveItem(at: staging, to: destinationURL)
            }
        } catch {
            try? fm.removeItem(at: staging)
            throw error
        }
    }

    private struct SitePlan {
        var exportedPaths: [String] = []
        var skipped: [String] = []
        var clippedPaths: [String] = []
        var sourceToHtmlPath: [String: String] = [:]
        var lookupToHtmlPath: [String: String] = [:]
        var collisions: [(source: String, htmlPath: String)] = []
        var referencedAttachments: [String] = []
        var unreferencedAttachments: [String] = []
    }

    private static func buildSitePlan(files: [String: String], attachments: [String: Data]) -> SitePlan {
        var plan = SitePlan()
        var usedHtmlLower: Set<String> = []

        // 排序规则：`.md` 优先于 `.markdown`，其余按字典序，保证 `绿茶.md` -> `绿茶.html`、`绿茶.markdown` -> `绿茶-2.html`
        let sortedKeys = files.keys.sorted { a, b in
            let aStem = (a as NSString).deletingPathExtension
            let bStem = (b as NSString).deletingPathExtension
            if aStem == bStem {
                let aIsMd = a.lowercased().hasSuffix(".md")
                let bIsMd = b.lowercased().hasSuffix(".md")
                if aIsMd != bIsMd { return aIsMd }
            }
            return a < b
        }

        let hasRootIndexMd = sortedKeys.contains { $0.precomposedStringWithCanonicalMapping.lowercased() == "index.md" }

        for rawKey in sortedKeys {
            let nfcPath = rawKey.precomposedStringWithCanonicalMapping
            let md = files[rawKey] ?? ""
            if shouldSkipNote(relativePath: nfcPath, markdown: md) {
                plan.skipped.append(rawKey)
                continue
            }
            plan.exportedPaths.append(rawKey)
            if NotePublisher.precheckPublicNotice(markdown: md).isClippedSource {
                plan.clippedPaths.append(rawKey)
            }

            let dir = (nfcPath as NSString).deletingLastPathComponent
            let fileName = (nfcPath as NSString).lastPathComponent
            let stem = (fileName as NSString).deletingPathExtension

            let candidateBase: String
            if dir.isEmpty && stem.lowercased() == "index" {
                candidateBase = "index"
            } else if dir.isEmpty && !hasRootIndexMd && stem.lowercased() == "readme" {
                candidateBase = "index"
            } else {
                candidateBase = dir.isEmpty ? stem : "\(dir)/\(stem)"
            }

            var htmlPath = "\(candidateBase).html"
            var foldKey = htmlPath.lowercased()
            if usedHtmlLower.contains(foldKey) {
                var n = 2
                while usedHtmlLower.contains("\(candidateBase.lowercased())-\(n).html") {
                    n += 1
                }
                htmlPath = "\(candidateBase)-\(n).html"
                foldKey = htmlPath.lowercased()
                plan.collisions.append((rawKey, htmlPath))
            }
            usedHtmlLower.insert(foldKey)
            plan.sourceToHtmlPath[rawKey] = htmlPath

            // 注册查找键：完整相对路径、去后缀路径、短文件名（无歧义首次优先）
            for k in [nfcPath, candidateBase, (nfcPath as NSString).deletingPathExtension, stem] {
                let lk = k.precomposedStringWithCanonicalMapping.lowercased()
                if plan.lookupToHtmlPath[lk] == nil {
                    plan.lookupToHtmlPath[lk] = htmlPath
                }
            }
        }

        // 统计被实际引用的附件
        var refSet: Set<String> = []
        for srcPath in plan.exportedPaths {
            guard let md = files[srcPath] else { continue }
            for link in analyze(md).links where !link.isExternal {
                if let resolved = resolveAssetTarget(link.target, fromSource: srcPath, attachments: attachments) {
                    refSet.insert(resolved)
                }
            }
        }
        plan.referencedAttachments = attachments.keys.filter { refSet.contains($0) }.sorted()
        plan.unreferencedAttachments = attachments.keys.filter { !refSet.contains($0) }.sorted()
        return plan
    }

    private static func resolveNoteTarget(_ rawTarget: String, fromSource: String, lookup: [String: String]) -> String? {
        let decoded = (rawTarget.removingPercentEncoding ?? rawTarget).precomposedStringWithCanonicalMapping
        guard !decoded.isEmpty else { return nil }
        let dir = (fromSource.precomposedStringWithCanonicalMapping as NSString).deletingLastPathComponent
        let candidates = dir.isEmpty ? [decoded] : ["\(dir)/\(decoded)", decoded]
        for c in candidates {
            let norm = normalizeRelativePath(c).lowercased()
            if let hit = lookup[norm] { return hit }
            let withoutExt = (norm as NSString).deletingPathExtension
            if let hit = lookup[withoutExt] { return hit }
        }
        return nil
    }

    private static func resolveAssetTarget(_ rawTarget: String, fromSource: String, attachments: [String: Data]) -> String? {
        let decoded = (rawTarget.removingPercentEncoding ?? rawTarget).precomposedStringWithCanonicalMapping
        guard !decoded.isEmpty else { return nil }
        let dir = (fromSource.precomposedStringWithCanonicalMapping as NSString).deletingLastPathComponent
        let candidates = dir.isEmpty ? [decoded] : [normalizeRelativePath("\(dir)/\(decoded)"), normalizeRelativePath(decoded)]
        for c in candidates where attachments[c] != nil {
            return c
        }
        return nil
    }

    private static func normalizeRelativePath(_ path: String) -> String {
        var stack: [String] = []
        for seg in path.split(separator: "/") {
            if seg == "." || seg.isEmpty { continue }
            if seg == ".." { _ = stack.popLast() }
            else { stack.append(String(seg)) }
        }
        return stack.joined(separator: "/")
    }

    private static let siteCss = """
    :root{color-scheme:light dark;--bg:#faf9f5;--fg:#1d1d1f;--muted:#6b7280;--accent:#1f5f8b;--border:#e5e2dc;--card:#f2f0ea;--scrollbar-thumb:color-mix(in srgb,var(--muted) 45%,transparent);--scrollbar-track:transparent}
    @media(prefers-color-scheme:dark){:root{--bg:#161718;--fg:#e8e6e1;--muted:#9ca3af;--accent:#5ca4d6;--border:#2d3034;--card:#202225}}
    @media(prefers-contrast:more){:root{--scrollbar-thumb:var(--fg)}}
    *{box-sizing:border-box;scrollbar-width:thin;scrollbar-color:var(--scrollbar-thumb) var(--scrollbar-track)}
    @supports not (scrollbar-color:auto){*{scrollbar-width:auto}::-webkit-scrollbar{width:5px;height:5px}::-webkit-scrollbar-track,::-webkit-scrollbar-corner{background:var(--scrollbar-track)}::-webkit-scrollbar-thumb{background:var(--scrollbar-thumb);border-radius:999px}}
    body{margin:0;background:var(--bg);color:var(--fg);font:16px/1.75 -apple-system,BlinkMacSystemFont,"PingFang SC","Microsoft YaHei",sans-serif}
    .site-head{max-width:760px;margin:0 auto;padding:18px 20px;display:flex;gap:16px;align-items:center;border-bottom:1px solid var(--border);position:relative}
    .site-brand{font-weight:700;color:var(--fg);text-decoration:none}
    #site-search-input{margin-left:auto;padding:6px 10px;border:1px solid var(--border);border-radius:6px;background:var(--card);color:var(--fg)}
    #site-search-results{position:absolute;right:20px;top:56px;background:var(--card);border:1px solid var(--border);border-radius:8px;max-width:360px;z-index:20}
    #site-search-results a{display:block;padding:8px 12px;color:var(--fg);text-decoration:none;border-bottom:1px solid var(--border)}
    main{max-width:760px;margin:28px auto;padding:0 20px 64px}
    a{color:var(--accent)}pre{padding:14px;border-radius:8px;background:var(--card);overflow-x:auto}
    img{max-width:100%}table{border-collapse:collapse;width:100%}td,th{border:1px solid var(--border);padding:8px 10px}
    blockquote,.mk-callout{margin:16px 0;padding:10px 14px;border-left:3px solid var(--accent);background:var(--card)}
    """

    private static let offlineSearchJs = """
    (function(){
      const fold=s=>s.normalize('NFKC').toLowerCase();
      const C='\\\\p{sc=Han}\\\\p{sc=Hiragana}\\\\p{sc=Katakana}\\\\p{sc=Hangul}';
      const word=new RegExp('['+C+']+|[\\\\p{L}\\\\p{N}_]+','gu'), cjk=new RegExp('['+C+']','u');
      function terms(s){
        const o=[];
        for(const [w] of fold(s).matchAll(word)){
          if(!cjk.test(w)){o.push(w);continue;}
          const c=[...w];
          if(c.length<2)o.push(w);
          for(let i=0;i+1<c.length;i++)o.push(c[i]+c[i+1]);
        }
        return o;
      }
      function find(q){
        const data=window.siteSearch||[];
        const ts=[...new Set(terms(q))];
        if(!ts.length)return[];
        const strict=data.map(d=>{
          const t=fold(d.t),x=fold(d.x);let s=0;
          for(const k of ts){const a=t.includes(k),b=x.includes(k);if(!a&&!b)return null;s+=a?5:1;}
          return{u:d.u,t:d.t,s};
        }).filter(Boolean).sort((a,b)=>b.s-a.s);
        if(strict.length)return strict.slice(0,12);
        const minHits=Math.ceil(ts.length/2);
        return data.map(d=>{
          const t=fold(d.t),x=fold(d.x);let hits=0,s=0;
          for(const k of ts){const a=t.includes(k),b=x.includes(k);if(a||b){hits++;s+=a?5:1;}}
          return hits>=minHits?{u:d.u,t:d.t,s}:null;
        }).filter(Boolean).sort((a,b)=>b.s-a.s).slice(0,12);
      }
      window.markioSiteFind=find;
      document.addEventListener('DOMContentLoaded',()=>{
        const input=document.getElementById('site-search-input'),box=document.getElementById('site-search-results');
        if(!input||!box)return;
        const root=document.body.getAttribute('data-root')||'';
        input.addEventListener('input',()=>{
          const items=find(input.value);
          box.innerHTML=items.map(it=>'<a href="'+root+it.u+'">'+it.t.replace(/[<>&]/g,'')+'</a>').join('');
        });
      });
    })();
    """
}

// MARK: - 笔记关系图（1–3 跳近邻、全库按文集具名色上色无紫色、孤岛计数、无障碍清单、5000 点 20000 线网格加速布局与位置持久化）

/// 主题具名语义色（严格不含任何紫色 / 靛紫）。
public enum GraphBookColor: String, Codable, CaseIterable, Sendable {
    case teal
    case amber
    case moss
    case coral
    case cobalt
    case ochre
    case slate
    case cedar
}

public struct GraphNode: Codable, Equatable, Sendable, Identifiable {
    public var id: String { path }
    public var path: String
    public var title: String
    public var book: String
    public var color: GraphBookColor
    public var tags: [String]
    public var excerpt: String
    public var degree: Int
    public var x: Double
    public var y: Double

    public init(
        path: String,
        title: String,
        book: String,
        color: GraphBookColor,
        tags: [String],
        excerpt: String,
        degree: Int,
        x: Double = 0,
        y: Double = 0
    ) {
        self.path = path
        self.title = title
        self.book = book
        self.color = color
        self.tags = tags
        self.excerpt = excerpt
        self.degree = degree
        self.x = x
        self.y = y
    }
}

public struct GraphEdge: Codable, Equatable, Hashable, Sendable {
    public var source: String
    public var target: String

    public init(source: String, target: String) {
        self.source = source
        self.target = target
    }
}

public struct GraphAccessibleRow: Equatable, Sendable, Identifiable {
    public var id: String { path }
    public var path: String
    public var title: String
    public var book: String
    public var outgoingTitles: [String]
    public var incomingTitles: [String]
}

public struct GraphSnapshot: Equatable, Sendable {
    public var nodes: [GraphNode]
    public var edges: [GraphEdge]
    public var isolatedCount: Int
    public var accessibleRows: [GraphAccessibleRow]

    public init(
        nodes: [GraphNode] = [],
        edges: [GraphEdge] = [],
        isolatedCount: Int = 0,
        accessibleRows: [GraphAccessibleRow] = []
    ) {
        self.nodes = nodes
        self.edges = edges
        self.isolatedCount = isolatedCount
        self.accessibleRows = accessibleRows
    }
}

public final class NoteGraph: @unchecked Sendable {
    private struct DocMeta {
        var path: String
        var title: String
        var book: String
        var color: GraphBookColor
        var tags: [String]
        var excerpt: String
    }

    private let docsByPath: [String: DocMeta]
    private let outgoing: [String: Set<String>]
    private let incoming: [String: Set<String>]
    private let storageFileURL: URL?
    private let lock = NSLock()
    private var savedPositions: [String: (x: Double, y: Double)] = [:]

    /// 从路径与正文（或已解析好的 `Analysis`）构建关系图索引。
    public convenience init(documents: [String: String], storageFileURL: URL? = nil) {
        var analyzed: [String: Analysis] = [:]
        analyzed.reserveCapacity(documents.count)
        for (path, md) in documents {
            analyzed[path] = analyze(md)
        }
        self.init(analyzedDocuments: analyzed, storageFileURL: storageFileURL)
    }

    public init(analyzedDocuments: [String: Analysis], storageFileURL: URL? = nil) {
        self.storageFileURL = storageFileURL
        if let url = storageFileURL,
           let data = try? Data(contentsOf: url),
           let raw = (try? JSONSerialization.jsonObject(with: data)) as? [String: [Double]] {
            for (k, arr) in raw where arr.count == 2 {
                savedPositions[k] = (arr[0], arr[1])
            }
        }

        let sortedPaths = analyzedDocuments.keys.sorted()
        var booksOrder: [String] = []
        var bookColorMap: [String: GraphBookColor] = [:]
        let palette = GraphBookColor.allCases

        var lookup: [String: String] = [:]
        for path in sortedPaths {
            let book = path.contains("/") ? String(path.split(separator: "/").first!) : "根目录"
            if bookColorMap[book] == nil {
                bookColorMap[book] = palette[booksOrder.count % palette.count]
                booksOrder.append(book)
            }
            let nfc = path.precomposedStringWithCanonicalMapping
            let noExt = (nfc as NSString).deletingPathExtension
            let shortName = (noExt as NSString).lastPathComponent
            for key in [nfc.lowercased(), noExt.lowercased(), shortName.lowercased()] where lookup[key] == nil {
                lookup[key] = path
            }
        }

        var metaMap: [String: DocMeta] = [:]
        var outEdges: [String: Set<String>] = [:]
        var inEdges: [String: Set<String>] = [:]

        for path in sortedPaths {
            guard let a = analyzedDocuments[path] else { continue }
            let shortStem = (((path as NSString).lastPathComponent) as NSString).deletingPathExtension
            let title = a.title ?? shortStem
            let book = path.contains("/") ? String(path.split(separator: "/").first!) : "根目录"
            let color = bookColorMap[book] ?? .teal
            let tags = Array(Set(a.tags.map(\.name))).sorted()
            let excerpt = String(
                a.blocks
                    .filter { $0.kind != .credential && $0.kind != .heading }
                    .map(\.text)
                    .joined(separator: " ")
                    .prefix(120)
            )
            metaMap[path] = DocMeta(path: path, title: title, book: book, color: color, tags: tags, excerpt: excerpt)

            let dir = (path as NSString).deletingLastPathComponent
            for link in a.links where !link.isExternal && link.kind != .image && !link.target.isEmpty {
                let rawT = link.target.precomposedStringWithCanonicalMapping
                let candidates = dir.isEmpty ? [rawT] : ["\(dir)/\(rawT)", rawT]
                var resolved: String?
                for c in candidates {
                    let lk = c.lowercased()
                    if let hit = lookup[lk] ?? lookup[(lk as NSString).deletingPathExtension] {
                        resolved = hit
                        break
                    }
                }
                if let dst = resolved, dst != path {
                    outEdges[path, default: []].insert(dst)
                    inEdges[dst, default: []].insert(path)
                }
            }
        }

        self.docsByPath = metaMap
        self.outgoing = outEdges
        self.incoming = inEdges
    }

    /// “这一篇附近”：1 到 3 层直接相连的邻居。
    public func neighborhood(
        center: String,
        maxHops: Int = 1,
        filterBook: String? = nil,
        filterTag: String? = nil
    ) -> GraphSnapshot {
        guard docsByPath[center] != nil else {
            return GraphSnapshot(nodes: [], edges: [], isolatedCount: 0, accessibleRows: [])
        }
        let clampedHops = max(1, min(3, maxHops))
        var visited: Set<String> = [center]
        var frontier: Set<String> = [center]

        for _ in 0..<clampedHops {
            var next: Set<String> = []
            for cur in frontier {
                let neighbors = (outgoing[cur] ?? []).union(incoming[cur] ?? [])
                for nb in neighbors where !visited.contains(nb) && matchesFilter(nb, book: filterBook, tag: filterTag) {
                    visited.insert(nb)
                    next.appendIfNeeded(nb)
                }
            }
            if next.isEmpty { break }
            frontier = next
        }

        return buildSnapshot(includedPaths: visited, isolatedCount: 0)
    }

    /// 全库关系图：按文集上色、支持按标签/文集收窄；默认不画孤岛节点并报告 `isolatedCount`。
    public func fullGraph(
        filterBook: String? = nil,
        filterTag: String? = nil,
        includeIsolated: Bool = false
    ) -> GraphSnapshot {
        let candidates = docsByPath.keys.filter { matchesFilter($0, book: filterBook, tag: filterTag) }
        let candidateSet = Set(candidates)
        var connected: Set<String> = []
        var isolated = 0

        for p in candidates {
            let deg = ((outgoing[p] ?? []).intersection(candidateSet).count)
                + ((incoming[p] ?? []).intersection(candidateSet).count)
            if deg == 0 {
                isolated += 1
                if includeIsolated { connected.insert(p) }
            } else {
                connected.insert(p)
            }
        }
        return buildSnapshot(includedPaths: connected, isolatedCount: isolated)
    }

    /// 拖拽单个节点时，更新该节点位置并让相邻节点自然让开，随后存盘。
    public func dragNode(path: String, toX: Double, toY: Double, in snapshot: GraphSnapshot) -> [GraphNode] {
        var nodes = snapshot.nodes
        guard let idx = nodes.firstIndex(where: { $0.path == path }) else { return nodes }
        nodes[idx].x = toX
        nodes[idx].y = toY

        let minGap = 48.0
        for i in nodes.indices where i != idx {
            let dx = nodes[i].x - toX
            let dy = nodes[i].y - toY
            let distSq = dx * dx + dy * dy
            if distSq < minGap * minGap {
                let dist = max(1.0, sqrt(distSq))
                let push = (minGap - dist) * 0.65
                nodes[i].x += (dx / dist) * push
                nodes[i].y += (dy / dist) * push
            }
        }
        persistPositions(nodes)
        return nodes
    }

    /// O(N + E) 空间均匀网格加速力导向布局：5000 篇 2 万条线在后台百毫秒级收敛；减弱动态效果（`reduceMotion`）或复开时直接给出最终稳定位置并持久化。
    public func computeLayout(
        for snapshot: GraphSnapshot,
        iterations: Int = 24,
        reduceMotion: Bool = false
    ) -> [GraphNode] {
        var nodes = snapshot.nodes
        let n = nodes.count
        guard n > 1 else { return nodes }

        let indexByPath = Dictionary(uniqueKeysWithValues: nodes.enumerated().map { ($0.element.path, $0.offset) })
        let edgePairs: [(Int, Int)] = snapshot.edges.compactMap { e in
            guard let u = indexByPath[e.source], let v = indexByPath[e.target] else { return nil }
            return (u, v)
        }

        // 已有持久化坐标的节点从上次位置起步，只微调新加节点，重开绝不乱跳
        let existingMap = lock.withLock { savedPositions }
        var allSaved = true
        let radius = max(120.0, sqrt(Double(n)) * 28.0)
        for i in 0..<n {
            if let pos = existingMap[nodes[i].path] {
                nodes[i].x = pos.x
                nodes[i].y = pos.y
            } else {
                allSaved = false
                // 确定性黄金角螺旋初始分布
                let angle = Double(i) * 2.399963229728653
                let r = radius * sqrt(Double(i + 1) / Double(n))
                nodes[i].x = cos(angle) * r
                nodes[i].y = sin(angle) * r
            }
        }
        if allSaved {
            return nodes
        }

        let k = max(42.0, sqrt((radius * radius * 4.0) / Double(n)))
        let cellSize = k * 2.0
        var xs = nodes.map(\.x)
        var ys = nodes.map(\.y)
        var dispX = [Double](repeating: 0, count: n)
        var dispY = [Double](repeating: 0, count: n)

        let totalIters = max(4, iterations)
        _ = reduceMotion

        for step in 0..<totalIters {
            let temp = radius * 0.25 * (1.0 - Double(step) / Double(totalIters))
            for i in 0..<n {
                dispX[i] = 0
                dispY[i] = 0
            }

            // 1. 空间网格哈希桶计算局部斥力（每桶与自身及右/下/对角相邻 4 桶配对，避免 O(N^2)）
            var grid: [Int64: [Int]] = [:]
            grid.reserveCapacity(n)
            for i in 0..<n {
                let gx = Int64(floor(xs[i] / cellSize))
                let gy = Int64(floor(ys[i] / cellSize))
                let key = (gx << 32) ^ (gy & 0xFFFF_FFFF)
                grid[key, default: []].append(i)
            }

            let neighborOffsets: [(Int64, Int64)] = [(0, 0), (1, 0), (0, 1), (1, 1), (-1, 1)]
            let maxRepelSq = (k * 2.2) * (k * 2.2)

            for (key, bucket) in grid {
                let gx = key >> 32
                let gy = Int64(Int32(truncatingIfNeeded: key & 0xFFFF_FFFF))
                for (ox, oy) in neighborOffsets {
                    let nKey = ((gx + ox) << 32) ^ ((gy + oy) & 0xFFFF_FFFF)
                    guard let other = grid[nKey] else { continue }
                    if ox == 0 && oy == 0 {
                        let c = bucket.count
                        for a in 0..<c {
                            let u = bucket[a]
                            for b in (a + 1)..<c {
                                let v = bucket[b]
                                applyRepulsion(u: u, v: v, k: k, maxSq: maxRepelSq, xs: xs, ys: ys, dispX: &dispX, dispY: &dispY)
                            }
                        }
                    } else {
                        for u in bucket {
                            for v in other {
                                applyRepulsion(u: u, v: v, k: k, maxSq: maxRepelSq, xs: xs, ys: ys, dispX: &dispX, dispY: &dispY)
                            }
                        }
                    }
                }
            }

            // 2. 连边引力 O(E)
            for (u, v) in edgePairs {
                let dx = xs[v] - xs[u]
                let dy = ys[v] - ys[u]
                let dist = max(1.0, sqrt(dx * dx + dy * dy))
                let force = (dist * dist) / k
                let fx = (dx / dist) * force * 0.5
                let fy = (dy / dist) * force * 0.5
                dispX[u] += fx; dispY[u] += fy
                dispX[v] -= fx; dispY[v] -= fy
            }

            // 3. 轻微向心约束 + 温度限幅更新
            for i in 0..<n {
                dispX[i] -= xs[i] * 0.02
                dispY[i] -= ys[i] * 0.02
                let d = sqrt(dispX[i] * dispX[i] + dispY[i] * dispY[i])
                if d > 0 {
                    let stepLen = min(d, temp)
                    xs[i] += (dispX[i] / d) * stepLen
                    ys[i] += (dispY[i] / d) * stepLen
                }
            }
        }

        for i in 0..<n {
            nodes[i].x = (xs[i] * 100).rounded() / 100
            nodes[i].y = (ys[i] * 100).rounded() / 100
        }
        persistPositions(nodes)
        return nodes
    }

    @inline(__always)
    private func applyRepulsion(
        u: Int,
        v: Int,
        k: Double,
        maxSq: Double,
        xs: [Double],
        ys: [Double],
        dispX: inout [Double],
        dispY: inout [Double]
    ) {
        var dx = xs[u] - xs[v]
        var dy = ys[u] - ys[v]
        let distSq = dx * dx + dy * dy
        if distSq > maxSq { return }
        if distSq < 0.01 {
            dx = 0.5
            dy = 0.5
        }
        let dist = max(0.5, sqrt(dx * dx + dy * dy))
        let force = (k * k) / dist
        let fx = (dx / dist) * force
        let fy = (dy / dist) * force
        dispX[u] += fx; dispY[u] += fy
        dispX[v] -= fx; dispY[v] -= fy
    }

    private func matchesFilter(_ path: String, book: String?, tag: String?) -> Bool {
        guard let meta = docsByPath[path] else { return false }
        if let book, !book.isEmpty, meta.book != book { return false }
        if let tag, !tag.isEmpty, !meta.tags.contains(where: { $0 == tag || $0.hasPrefix(tag + "/") }) {
            return false
        }
        return true
    }

    private func buildSnapshot(includedPaths: Set<String>, isolatedCount: Int) -> GraphSnapshot {
        let sorted = includedPaths.sorted()
        let saved = lock.withLock { savedPositions }
        var edges: [GraphEdge] = []
        for src in sorted {
            for dst in (outgoing[src] ?? []).sorted() where includedPaths.contains(dst) {
                edges.append(GraphEdge(source: src, target: dst))
            }
        }

        var nodes: [GraphNode] = []
        var rows: [GraphAccessibleRow] = []
        nodes.reserveCapacity(sorted.count)
        rows.reserveCapacity(sorted.count)

        for path in sorted {
            guard let m = docsByPath[path] else { continue }
            let outs = (outgoing[path] ?? []).intersection(includedPaths).sorted()
            let ins = (incoming[path] ?? []).intersection(includedPaths).sorted()
            let pos = saved[path] ?? (0, 0)
            nodes.append(GraphNode(
                path: path,
                title: m.title,
                book: m.book,
                color: m.color,
                tags: m.tags,
                excerpt: m.excerpt,
                degree: outs.count + ins.count,
                x: pos.x,
                y: pos.y
            ))
            rows.append(GraphAccessibleRow(
                path: path,
                title: m.title,
                book: m.book,
                outgoingTitles: outs.compactMap { docsByPath[$0]?.title },
                incomingTitles: ins.compactMap { docsByPath[$0]?.title }
            ))
        }

        return GraphSnapshot(nodes: nodes, edges: edges, isolatedCount: isolatedCount, accessibleRows: rows)
    }

    private func persistPositions(_ nodes: [GraphNode]) {
        let snapshotDict: [String: [Double]] = lock.withLock {
            for n in nodes {
                savedPositions[n.path] = (n.x, n.y)
            }
            guard storageFileURL != nil else { return [:] }
            return savedPositions.mapValues { [$0.x, $0.y] }
        }
        if let url = storageFileURL, !snapshotDict.isEmpty,
           let data = try? JSONSerialization.data(withJSONObject: snapshotDict) {
            try? FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
            try? data.write(to: url, options: .atomic)
        }
    }
}

private extension Set where Element == String {
    mutating func appendIfNeeded(_ element: String) {
        insert(element)
    }
}

// MARK: - Library 面向客户端界面的公共桥接（网络剪藏、图床、服务端公众号草稿箱）

extension Library {
    public nonisolated var homeDirectory: URL { home }

    /// 探查该来源是否为开启了公众号草稿箱的自建 Markio 服务端。
    public func checkServerWeChatEnabled(in place: Place.ID) async -> Bool {
        guard let about = places.first(where: { $0.id == place }),
              case let .webdav(address, _) = about.origin,
              let (site, _) = WebDAV.postOf(address),
              let baseUrl = URL(string: site + "/"),
              let storedKey = try? key(of: place),
              !storedKey.secret.isEmpty
        else { return false }
        let wire = wires.wire(for: place, origin: about.origin)
        return await NotePublisher.checkServerWeChatEnabled(
            serverBaseUrl: baseUrl,
            token: storedKey.secret,
            transport: wire
        )
    }

    /// 将当前排版好的文章保存到自建 Markio 服务端的公众号草稿箱。
    public func saveToServerWeChatDraft(
        in place: Place.ID,
        article: WeChatRenderedArticle,
        author: String = "",
        digest: String = "",
        sourceUrl: String = "",
        coverDataUrl: String = "",
        existingMediaId: String? = nil
    ) async throws -> String {
        guard let about = places.first(where: { $0.id == place }),
              case let .webdav(address, _) = about.origin,
              let (site, _) = WebDAV.postOf(address),
              let baseUrl = URL(string: site + "/")
        else {
            throw Trouble(.badServer, "这一处不是 Markio 服务端来源")
        }
        guard let storedKey = try key(of: place), !storedKey.secret.isEmpty else {
            throw Trouble(.badCredentials, "缺少服务端访问口令")
        }
        let wire = wires.wire(for: place, origin: about.origin)
        return try await NotePublisher.saveToServerWeChatDraft(
            serverBaseUrl: baseUrl,
            token: storedKey.secret,
            article: article,
            author: author,
            digest: digest,
            sourceUrl: sourceUrl,
            coverDataUrl: coverDataUrl,
            existingMediaId: existingMediaId,
            transport: wire
        )
    }

    /// 安全拉取公网网页、订阅源或外链图片（严格拦截本机与内网地址防 SSRF，微信图片不带 Referer）。
    public func fetchPublicWebData(
        url initialUrl: URL,
        headers: [String: String] = [:]
    ) async throws -> (status: Int, headers: [String: String], body: Data) {
        var current = initialUrl
        for _ in 0..<5 {
            guard let scheme = current.scheme?.lowercased(), scheme == "http" || scheme == "https",
                  let host = current.host, !WebClipper.isPrivateOrLoopbackHost(host)
            else {
                throw Trouble(.noPermission, "不允许访问本机或内网地址")
            }
            var reqHeaders = headers
            if reqHeaders["User-Agent"] == nil {
                reqHeaders["User-Agent"] = "Mozilla/5.0 (Macintosh; Intel Mac OS X 14_0) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/18.0 Safari/605.1.15"
            }
            if host.lowercased().hasSuffix("qpic.cn") {
                reqHeaders.removeValue(forKey: "Referer")
                reqHeaders.removeValue(forKey: "referer")
            }
            var req = HTTPRequest(method: "GET", url: current, headers: reqHeaders)
            req.patience = 20
            let reply = try await wires.plain.send(req)
            if [301, 302, 303, 307, 308].contains(reply.status),
               let loc = reply.headers["location"],
               let next = URL(string: loc, relativeTo: current)?.absoluteURL {
                current = next
                continue
            }
            return (reply.status, reply.headers, reply.body)
        }
        throw Trouble(.badServer, "网页跳转次数过多")
    }

    public func probePicGo(_ config: ImageBedPicGoConfig) async throws -> Bool {
        try await ImageBedClient.probePicGo(config, transport: wires.plain)
    }

    public func uploadToPicGo(imageData: Data, config: ImageBedPicGoConfig) async throws -> String {
        try await ImageBedClient.uploadToPicGo(imageData: imageData, config: config, transport: wires.plain)
    }

    public func uploadToS3ImageBed(
        imageData: Data,
        config: ImageBedS3Config
    ) async throws -> (publicUrl: String, diagnostic: ImageBedVerifyDiagnostic) {
        try await ImageBedClient.uploadToS3(imageData: imageData, config: config, transport: wires.plain)
    }
}
