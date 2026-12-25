package com.welape.markio.library

import com.welape.markio.text.Analysis
import com.welape.markio.text.Block
import com.welape.markio.text.DocxXmlWriter
import com.welape.markio.text.EpubChapterXhtml
import com.welape.markio.text.EpubXhtmlWriter
import com.welape.markio.text.FrontMatter
import com.welape.markio.text.Link
import com.welape.markio.text.MiniDom
import com.welape.markio.text.PublishTreeWriter
import com.welape.markio.text.StaticSiteHtmlWriter
import com.welape.markio.text.WeChatImageAsset
import com.welape.markio.text.WeChatRenderedArticle
import com.welape.markio.text.WeChatTheme
import com.welape.markio.text.analyze
import com.welape.markio.text.webSafe
import java.io.ByteArrayInputStream
import java.io.ByteArrayOutputStream
import java.io.File
import java.net.URLDecoder
import java.net.URLEncoder
import java.nio.charset.StandardCharsets
import java.nio.file.Files
import java.nio.file.StandardCopyOption
import java.text.Normalizer
import java.time.Instant
import java.util.Base64
import java.util.Locale
import java.util.UUID
import java.util.zip.Deflater
import java.util.zip.Inflater
import javax.xml.parsers.SAXParserFactory
import kotlin.math.cos
import kotlin.math.floor
import kotlin.math.max
import kotlin.math.min
import kotlin.math.roundToInt
import kotlin.math.sin
import kotlin.math.sqrt
import okhttp3.HttpUrl.Companion.toHttpUrlOrNull
import org.xml.sax.Attributes
import org.xml.sax.InputSource
import org.xml.sax.helpers.DefaultHandler

// MARK: - 发布整合、图床（PicGo/PicList 与 S3 直传）及服务端公众号草稿箱客户端

data class ImageBedS3Config(
    val endpoint: String,
    val region: String = "auto",
    val bucket: String,
    val prefix: String = "img",
    val accessKeyId: String,
    val secretAccessKey: String,
    /** 必填：公开访问前缀（禁止拿上传端点地址充当公开地址）。 */
    val publicBaseUrl: String,
)

data class ImageBedPicGoConfig(
    val host: String = "127.0.0.1",
    val port: Int = 36677,
    val key: String = "",
    val allowNonLoopbackHttp: Boolean = false,
)

sealed interface ImageBedVerifyDiagnostic {
    data class Ok(val publicUrl: String) : ImageBedVerifyDiagnostic
    data object ForbiddenNotPublic : ImageBedVerifyDiagnostic
    data object ForcesAttachmentDownload : ImageBedVerifyDiagnostic
    data class WrongContentType(val contentType: String) : ImageBedVerifyDiagnostic
    data class NotFoundOrUnreachable(val status: Int) : ImageBedVerifyDiagnostic
}

data class PublishPrecheckNotice(
    val isClippedSource: Boolean,
    val sourceUrl: String? = null,
    val copyrightReminder: String? = null,
)

object NotePublisher {
    fun precheckPublicNotice(markdown: String): PublishPrecheckNotice {
        val fm = analyze(markdown).front
        val src = (fm?.get("source") as? FrontMatter.Value.Text)?.value
        if (src != null && (src.startsWith("http://") || src.startsWith("https://"))) {
            return PublishPrecheckNotice(
                isClippedSource = true,
                sourceUrl = src,
                copyrightReminder = "这篇是剪来的，公开发布要有作者同意。",
            )
        }
        return PublishPrecheckNotice(isClippedSource = false)
    }

    fun prepareWeChat(
        markdown: String,
        fallbackTitle: String = "",
        theme: WeChatTheme = WeChatTheme.WARM_MAGAZINE,
        loadImageData: (String) -> ByteArray? = { null },
    ): WeChatRenderedArticle = PublishTreeWriter.renderWeChat(
        markdown = markdown,
        fallbackTitle = fallbackTitle,
        theme = theme,
        imageResolver = { target ->
            val raw = loadImageData(target)?.takeIf { it.isNotEmpty() } ?: return@renderWeChat null
            val clean = ImportCrypto.stripJpegGpsExif(raw)
            if (clean.size > 1_000_000) return@renderWeChat null
            val mime = ImportCrypto.sniffImageType(clean)?.second ?: "image/png"
            val w = ImageSize.of(clean)?.first
            val dataUrl = "data:$mime;base64,${Base64.getEncoder().encodeToString(clean)}"
            WeChatImageAsset(src = dataUrl, pixelWidth = w)
        },
    )

    internal suspend fun checkServerWeChatEnabled(serverBaseUrl: String, token: String, transport: Transport): Boolean {
        val base = serverBaseUrl.trimEnd('/').let { "$it/api/v1/wechat" }.toHttpUrlOrNull() ?: return false
        val reply = runCatching {
            transport.send(HttpRequest("GET", base, mapOf("Authorization" to "Bearer $token")))
        }.getOrNull() ?: return false
        if (reply.status != 200) return false
        val obj = Json.read(String(reply.body, StandardCharsets.UTF_8)) as? Map<*, *> ?: return false
        return obj["enabled"] == true
    }

    internal suspend fun saveToServerWeChatDraft(
        serverBaseUrl: String,
        token: String,
        article: WeChatRenderedArticle,
        author: String = "",
        digest: String = "",
        sourceUrl: String = "",
        coverDataUrl: String = "",
        existingMediaId: String? = null,
        transport: Transport,
    ): String {
        if (article.characterCount >= 20_000) {
            throw Trouble(Trouble.Code.TooLarge, "文章带样式超过 2 万字符，微信草稿接口不收，请改用“拷到公众号”粘贴。")
        }
        val url = serverBaseUrl.trimEnd('/').let { "$it/api/v1/wechat/draft" }.toHttpUrlOrNull()
            ?: throw Trouble(Trouble.Code.BadServer, "服务端地址无效")
        val payload = LinkedHashMap<String, Any>()
        payload["title"] = article.title.take(32)
        payload["author"] = author.take(16)
        payload["digest"] = digest.take(120)
        payload["content"] = article.html
        payload["content_source_url"] = sourceUrl
        if (coverDataUrl.isNotEmpty()) payload["cover_data_url"] = coverDataUrl
        if (!existingMediaId.isNullOrEmpty()) payload["media_id"] = existingMediaId

        val req = HttpRequest(
            method = "POST",
            url = url,
            headers = mapOf(
                "Authorization" to "Bearer $token",
                "Content-Type" to "application/json; charset=utf-8",
            ),
            body = Json.write(payload).toByteArray(StandardCharsets.UTF_8),
        )
        val reply = transport.send(req)
        val obj = Json.read(String(reply.body, StandardCharsets.UTF_8)) as? Map<*, *>
        val mediaId = obj?.get("media_id") as? String
        if (reply.isDone && !mediaId.isNullOrEmpty()) return mediaId
        val msg = (obj?.get("error") as? String) ?: "保存到公众号草稿箱失败（${reply.status}）"
        throw Trouble(Trouble.Code.BadServer, msg)
    }
}

object ImageBedClient {
    fun isLoopbackHost(rawHost: String): Boolean {
        val h = rawHost.trim('[', ']').lowercase(Locale.ROOT)
        return h == "127.0.0.1" || h == "localhost" || h == "::1"
    }

    internal suspend fun probePicGo(config: ImageBedPicGoConfig, transport: Transport): Boolean {
        if (!isLoopbackHost(config.host) && !config.allowNonLoopbackHttp) {
            throw Trouble(Trouble.Code.NoPermission, "PicGo/PicList 默认只允许本机回环地址（127.0.0.1 / localhost）")
        }
        val url = "http://${config.host}:${config.port}/heartbeat".toHttpUrlOrNull()
            ?: throw Trouble(Trouble.Code.BadServer, "PicGo 地址格式不对")
        val reply = transport.send(
            HttpRequest("POST", url, mapOf("Content-Type" to "application/json"), "{}".toByteArray(StandardCharsets.UTF_8)),
        )
        if (!reply.isDone) return false
        val obj = Json.read(String(reply.body, StandardCharsets.UTF_8)) as? Map<*, *> ?: return false
        return obj["success"] == true
    }

    internal suspend fun uploadToPicGo(
        imageData: ByteArray,
        config: ImageBedPicGoConfig,
        transport: Transport,
    ): String {
        if (imageData.isEmpty()) throw Trouble(Trouble.Code.Other, "图片内容为空，不向 PicGo 发送请求")
        if (!isLoopbackHost(config.host) && !config.allowNonLoopbackHttp) {
            throw Trouble(Trouble.Code.NoPermission, "PicGo/PicList 非本机 HTTP 上传需先确认")
        }
        val cleaned = ImportCrypto.stripJpegGpsExif(imageData)
        val (ext, mime) = ImportCrypto.sniffImageType(cleaned) ?: ("png" to "image/png")
        val hash12 = Digest.version(cleaned).take(12)
        val fileName = "$hash12.$ext"

        var urlStr = "http://${config.host}:${config.port}/upload"
        if (config.key.isNotEmpty() && isLoopbackHost(config.host)) {
            val encKey = URLEncoder.encode(config.key, StandardCharsets.UTF_8)
            urlStr += "?key=$encKey"
        }
        val url = urlStr.toHttpUrlOrNull() ?: throw Trouble(Trouble.Code.BadServer, "PicGo 地址无效")

        val boundary = "MarkioPicGoBoundary$hash12"
        val body = ByteArrayOutputStream().apply {
            write("--$boundary\r\n".toByteArray(StandardCharsets.UTF_8))
            write("Content-Disposition: form-data; name=\"files\"; filename=\"$fileName\"\r\n".toByteArray(StandardCharsets.UTF_8))
            write("Content-Type: $mime\r\n\r\n".toByteArray(StandardCharsets.UTF_8))
            write(cleaned)
            write("\r\n--$boundary--\r\n".toByteArray(StandardCharsets.UTF_8))
        }.toByteArray()

        val headers = LinkedHashMap<String, String>()
        headers["Content-Type"] = "multipart/form-data; boundary=$boundary"
        if (config.key.isNotEmpty()) {
            headers["Authorization"] = "Bearer ${config.key}"
            headers["X-PicGo-Secret"] = config.key
        }

        val reply = transport.send(HttpRequest("POST", url, headers, body))
        val obj = Json.read(String(reply.body, StandardCharsets.UTF_8)) as? Map<*, *>
        if (obj?.get("success") != true) {
            val msg = (obj?.get("message") as? String) ?: "PicGo/PicList 上传失败"
            throw Trouble(Trouble.Code.BadServer, msg)
        }
        val results = (obj["result"] as? List<*>)?.mapNotNull { (it as? String)?.takeIf { s -> s.isNotEmpty() } }.orEmpty()
        if (results.size != 1) {
            throw Trouble(Trouble.Code.BadServer, "PicGo 返回的网址数量与上传图片数不符")
        }
        return results[0]
    }

    internal suspend fun uploadToS3(
        imageData: ByteArray,
        config: ImageBedS3Config,
        now: Instant = Instant.now(),
        transport: Transport,
    ): Pair<String, ImageBedVerifyDiagnostic> {
        val publicBase = config.publicBaseUrl.trim()
        if (publicBase.isEmpty() || (!publicBase.startsWith("http://") && !publicBase.startsWith("https://"))) {
            throw Trouble(Trouble.Code.Other, "请先填写图床公开访问域名（不能用上传端点地址代替）")
        }
        val endpointUrl = config.endpoint.toHttpUrlOrNull()
            ?: throw Trouble(Trouble.Code.BadServer, "S3 端点地址格式不对")

        val cleaned = ImportCrypto.stripJpegGpsExif(imageData)
        val (ext, mime) = ImportCrypto.sniffImageType(cleaned)
            ?: throw Trouble(Trouble.Code.Unreadable, "不支持的图片格式")
        val hash12 = Digest.version(cleaned).take(12)
        val folder = config.prefix.trim('/', ' ')
        val objectKey = if (folder.isEmpty()) "$hash12.$ext" else "$folder/$hash12.$ext"

        val signer = S3Signer(endpointUrl, config.region, config.bucket, config.accessKeyId, config.secretAccessKey)
        val extraHeaders = mapOf(
            "content-type" to mime,
            "cache-control" to "public, max-age=31536000, immutable",
        )
        val isHostStyle = endpointUrl.host.startsWith("${config.bucket}.") ||
            endpointUrl.host.contains(".aliyuncs.com") ||
            endpointUrl.host.contains(".myqcloud.com")
        val putReq = signer.sign("PUT", objectKey, emptyList(), extraHeaders, cleaned, isHostStyle, now)
        val putReply = transport.send(putReq)
        if (!putReply.isDone) {
            throw Trouble(Trouble.Code.BadServer, "S3 图床上传失败（${putReply.status}）")
        }

        val trimmedBase = publicBase.trimEnd('/')
        val encodedKey = StaticSiteHtmlWriter.encodePathSegments(objectKey)
        val publicUrlStr = "$trimmedBase/$encodedKey"
        val diag = verifyPublicImageUrl(publicUrlStr, transport)
        return publicUrlStr to diag
    }

    internal suspend fun verifyPublicImageUrl(publicUrlStr: String, transport: Transport): ImageBedVerifyDiagnostic {
        val url = publicUrlStr.toHttpUrlOrNull() ?: return ImageBedVerifyDiagnostic.NotFoundOrUnreachable(0)
        val reply = transport.send(HttpRequest("GET", url))
        if (reply.status == 403) return ImageBedVerifyDiagnostic.ForbiddenNotPublic
        if (reply.status != 200) return ImageBedVerifyDiagnostic.NotFoundOrUnreachable(reply.status)
        val lowerHeaders = reply.headers.entries.associate { it.key.lowercase(Locale.ROOT) to it.value }
        val cd = lowerHeaders["content-disposition"].orEmpty().lowercase(Locale.ROOT)
        val ossForce = lowerHeaders["x-oss-force-download"].orEmpty().lowercase(Locale.ROOT)
        val cosForce = lowerHeaders["x-cos-force-download"].orEmpty().lowercase(Locale.ROOT)
        if (cd.contains("attachment") || ossForce == "true" || cosForce == "true") {
            return ImageBedVerifyDiagnostic.ForcesAttachmentDownload
        }
        val ct = lowerHeaders["content-type"].orEmpty().lowercase(Locale.ROOT)
        if (ct.contains("application/octet-stream")) {
            return ImageBedVerifyDiagnostic.WrongContentType(ct)
        }
        return ImageBedVerifyDiagnostic.Ok(publicUrlStr)
    }
}

// MARK: - Word (.docx) 打包器与 XSD 结构顺序校验器

object DocxExporter {
    private const val MAX_WIDTH_EMU = 5_731_510
    private const val MAX_HEIGHT_EMU = 8_863_330

    private data class ResolvedMedia(val ext: String, val data: ByteArray, val cx: Int, val cy: Int)

    fun export(
        markdown: String,
        title: String = "未命名",
        author: String = "Markio",
        loadImageData: (String) -> ByteArray? = { null },
    ): Pair<ByteArray, List<String>> {
        val resolvedMedia = HashMap<String, ResolvedMedia>()
        val draft = DocxXmlWriter.write(
            markdown = markdown,
            title = title,
            author = author,
            imageSizer = { target ->
                val cached = resolvedMedia[target]
                if (cached != null) return@write Triple(cached.ext, cached.cx, cached.cy)
                val raw = loadImageData(target)?.takeIf { it.isNotEmpty() } ?: return@write null
                val clean = ImportCrypto.stripJpegGpsExif(raw)
                val rawExt = ImportCrypto.sniffImageType(clean)?.first ?: "png"
                val ext = if (rawExt == "jpg") "jpeg" else rawExt
                val (w, h) = ImageSize.of(clean) ?: (600 to 400)
                val rawCx = w * 9525.0
                val rawCy = h * 9525.0
                val scale = min(1.0, min(MAX_WIDTH_EMU / max(1.0, rawCx), MAX_HEIGHT_EMU / max(1.0, rawCy)))
                val cx = max(9525, (rawCx * scale).toInt())
                val cy = max(9525, (rawCy * scale).toInt())
                resolvedMedia[target] = ResolvedMedia(ext, clean, cx, cy)
                Triple(ext, cx, cy)
            },
        )

        val zipItems = ArrayList<SafeZip.WriteItem>()
        for (path in draft.xmlParts.keys.sorted()) {
            zipItems.add(SafeZip.WriteItem(path, draft.xmlParts[path].orEmpty().toByteArray(StandardCharsets.UTF_8), compress = true))
        }
        for (img in draft.images) {
            val media = resolvedMedia[img.targetPath]
            if (media != null) {
                zipItems.add(SafeZip.WriteItem("word/media/${img.mediaFileName}", media.data, compress = false))
            }
        }
        return SafeZip.write(zipItems) to draft.warnings
    }

    fun validateStructure(zipData: ByteArray) {
        val entries = SafeZip.readEntries(zipData)
        val byPath = entries.associate { it.path to it.data }

        val baseRequired = listOf(
            "[Content_Types].xml", "_rels/.rels", "docProps/core.xml",
            "word/document.xml", "word/_rels/document.xml.rels",
            "word/styles.xml", "word/numbering.xml", "word/settings.xml",
        )
        for (req in baseRequired) {
            if (!byPath.containsKey(req)) {
                throw ImportTrouble.Corrupted("DOCX 缺少必需部件：$req")
            }
        }

        val saxFactory = SAXParserFactory.newInstance().apply {
            isNamespaceAware = false
            runCatching { setFeature("http://apache.org/xml/features/disallow-doctype-decl", true) }
            runCatching { setFeature("http://xml.org/sax/features/external-general-entities", false) }
            runCatching { setFeature("http://xml.org/sax/features/external-parameter-entities", false) }
            runCatching { setFeature("http://apache.org/xml/features/nonvalidating/load-external-dtd", false) }
        }

        for ((path, data) in byPath) {
            if (!path.endsWith(".xml") && !path.endsWith(".rels")) continue
            val inspector = DocxXmlInspector()
            try {
                saxFactory.newSAXParser().parse(InputSource(ByteArrayInputStream(data)), inspector)
            } catch (e: Exception) {
                throw ImportTrouble.Corrupted("DOCX XML 部件语法错误（$path）：${e.message}")
            }
            inspector.validationError?.let { err ->
                throw ImportTrouble.Corrupted("DOCX XSD 结构校验失败（$path）：$err")
            }
        }

        val relData = byPath["word/_rels/document.xml.rels"]
        if (relData != null) {
            val dom = MiniDom.parse(String(relData, StandardCharsets.UTF_8))
            for (rel in WebClipper.collectAll(dom) { it.tag == "relationship" }) {
                if (rel.attrs["targetmode"]?.equals("external", ignoreCase = true) == true) continue
                val target = rel.attrs["target"].orEmpty()
                if (target.isNotEmpty()) {
                    val full = if (target.startsWith("/")) target.drop(1) else "word/$target"
                    if (!byPath.containsKey(full)) {
                        throw ImportTrouble.Corrupted("DOCX 关系引用了不存在的内部部件：$full")
                    }
                }
            }
        }
    }
}

private class DocxXmlInspector : DefaultHandler() {
    var validationError: String? = null

    private val stack = ArrayList<String>()
    private val childSeqIndex = ArrayList<Int>()
    private var seenNumInNumbering = false
    private val seenDocPrIds = HashSet<Int>()
    private val tcHasParagraphStack = ArrayList<Boolean>()
    private val trCellCountStack = ArrayList<Int>()

    override fun startElement(uri: String?, localName: String?, qName: String?, attributes: Attributes) {
        if (validationError != null) return
        val elementName = qName?.takeIf { it.isNotEmpty() } ?: localName.orEmpty()

        val parent = stack.lastOrNull()
        if (parent != null) {
            if (parent == "w:pPr") {
                val pos = pPrOrder.indexOf(elementName)
                if (pos >= 0) {
                    val lastPos = childSeqIndex.last()
                    if (pos < lastPos) {
                        validationError = "w:pPr 子元素顺序违反 XSD：$elementName"
                        return
                    }
                    childSeqIndex[childSeqIndex.lastIndex] = pos
                }
            } else if (parent == "w:tblPr") {
                val pos = tblPrOrder.indexOf(elementName)
                if (pos >= 0) {
                    val lastPos = childSeqIndex.last()
                    if (pos < lastPos) {
                        validationError = "w:tblPr 子元素顺序违反 XSD：$elementName"
                        return
                    }
                    childSeqIndex[childSeqIndex.lastIndex] = pos
                }
            } else if (parent == "w:numbering") {
                if (elementName == "w:num") {
                    seenNumInNumbering = true
                } else if (elementName == "w:abstractNum" && seenNumInNumbering) {
                    validationError = "w:numbering 中 w:abstractNum 必须全部排在 w:num 之前"
                    return
                }
            }
        }

        if (elementName == "w:ilvl") {
            val lv = attributes.getValue("w:val")?.toIntOrNull()
            if (lv != null && (lv < 0 || lv > 8)) {
                validationError = "w:ilvl 超出 0..8 范围：$lv"
                return
            }
        }
        if (elementName == "wp:docPr") {
            val id = attributes.getValue("id")?.toIntOrNull()
            if (id != null) {
                if (id <= 0 || id > 2_147_483_646 || !seenDocPrIds.add(id)) {
                    validationError = "wp:docPr id 非法或重复：$id"
                    return
                }
            }
        }
        if (elementName == "m:oMath" || elementName == "m:oMathPara") {
            if ("w:p" !in stack) {
                validationError = "$elementName 必须位于 w:p 内部"
                return
            }
            if (elementName == "m:oMath" && "m:oMath" in stack) {
                validationError = "m:oMath 不能嵌套 m:oMath"
                return
            }
        }
        if (elementName == "w:tr") {
            trCellCountStack.add(0)
        }
        if (elementName == "w:tc") {
            if (trCellCountStack.isNotEmpty()) {
                val nextCount = trCellCountStack.last() + 1
                trCellCountStack[trCellCountStack.lastIndex] = nextCount
                if (nextCount > 63) {
                    validationError = "w:tr 单元格超过 63 列上限"
                    return
                }
            }
            tcHasParagraphStack.add(false)
        }
        if (elementName == "w:p" && tcHasParagraphStack.isNotEmpty()) {
            tcHasParagraphStack[tcHasParagraphStack.lastIndex] = true
        }

        stack.add(elementName)
        childSeqIndex.add(-1)
    }

    override fun endElement(uri: String?, localName: String?, qName: String?) {
        val elementName = qName?.takeIf { it.isNotEmpty() } ?: localName.orEmpty()
        if (stack.isNotEmpty()) stack.removeAt(stack.lastIndex)
        if (childSeqIndex.isNotEmpty()) childSeqIndex.removeAt(childSeqIndex.lastIndex)
        if (elementName == "w:tc" && tcHasParagraphStack.isNotEmpty()) {
            val hasP = tcHasParagraphStack.removeAt(tcHasParagraphStack.lastIndex)
            if (!hasP && validationError == null) {
                validationError = "w:tc 单元格内缺少必需的 w:p"
            }
        }
        if (elementName == "w:tr" && trCellCountStack.isNotEmpty()) {
            val count = trCellCountStack.removeAt(trCellCountStack.lastIndex)
            if (count == 0 && validationError == null) {
                validationError = "w:tr 不能为空行"
            }
        }
    }

    companion object {
        private val pPrOrder = listOf(
            "w:pStyle", "w:keepNext", "w:keepLines", "w:pageBreakBefore", "w:framePr", "w:widowControl",
            "w:numPr", "w:suppressLineNumbers", "w:pBdr", "w:shd", "w:tabs", "w:suppressAutoHyphens",
            "w:kinsoku", "w:wordWrap", "w:overflowPunct", "w:topLinePunct", "w:autoSpaceDE", "w:autoSpaceDN",
            "w:bidi", "w:adjustRightInd", "w:snapToGrid", "w:spacing", "w:ind", "w:contextualSpacing",
            "w:mirrorIndents", "w:suppressOverlap", "w:jc", "w:textDirection", "w:textAlignment",
            "w:textboxTightWrap", "w:outlineLvl", "w:divId", "w:cnfStyle",
        )
        private val tblPrOrder = listOf(
            "w:tblStyle", "w:tblpPr", "w:tblOverlap", "w:bidiVisual", "w:tblStyleRowBandSize", "w:tblStyleColBandSize",
            "w:tblW", "w:jc", "w:tblCellSpacing", "w:tblInd", "w:tblBorders", "w:shd", "w:tblLayout",
            "w:tblCellMar", "w:tblLook", "w:tblCaption", "w:tblDescription",
        )
    }
}

// MARK: - EPUB 3.3 电子书导出器与结构自检器（`mimetype` 首项 STORED 0-extra + OPF 3.0 + nav + NCX）

data class EpubChapterInput(
    val title: String,
    val markdown: String,
    val sourcePath: String = "",
)

object EpubExporter {
    private data class MediaItem(val id: String, val href: String, val mime: String, val data: ByteArray)
    private data class RenderedChapter(val id: String, val fileName: String, val chapter: EpubChapterXhtml)

    fun export(
        title: String,
        author: String = "Markio",
        identifierSeed: String? = null,
        modifiedIso: String = "2026-12-24T00:00:00Z",
        chapters: List<EpubChapterInput>,
        loadImageData: (String) -> ByteArray? = { null },
    ): ByteArray {
        val bookUid = deterministicUuidUrn(identifierSeed ?: "$title|$author")
        val effectiveChapters = chapters.ifEmpty { listOf(EpubChapterInput(title = title, markdown = "# $title\n")) }

        val pathToChapterHref = HashMap<String, String>()
        for ((idx, ch) in effectiveChapters.withIndex()) {
            if (ch.sourcePath.isEmpty()) continue
            val file = String.format(Locale.ROOT, "c%03d.xhtml", idx + 1)
            pathToChapterHref[ch.sourcePath] = file
            val stem = ch.sourcePath.substringBeforeLast('.', ch.sourcePath)
            pathToChapterHref[stem] = file
            pathToChapterHref[stem.substringAfterLast('/')] = file
        }

        val mediaItems = ArrayList<MediaItem>()
        val imageMap = HashMap<String, String>()

        fun registerImage(target: String): String? {
            imageMap[target]?.let { return "../$it" }
            val raw = loadImageData(target)?.takeIf { it.isNotEmpty() } ?: return null
            val clean = ImportCrypto.stripJpegGpsExif(raw)
            val (ext, mime) = ImportCrypto.sniffImageType(clean) ?: return null
            val idx = mediaItems.size + 1
            val href = "img/p$idx.$ext"
            mediaItems.add(MediaItem("img$idx", href, mime, clean))
            imageMap[target] = href
            return "../$href"
        }

        val renderedChapters = effectiveChapters.mapIndexed { idx, input ->
            val cid = "c${idx + 1}"
            val fileName = String.format(Locale.ROOT, "c%03d.xhtml", idx + 1)
            val xhtml = EpubXhtmlWriter.writeChapter(
                markdown = input.markdown,
                fallbackTitle = input.title,
                chapterIndex = idx + 1,
                cssRelativeHref = "../book.css",
                imageHrefResolver = { registerImage(it) },
                docHrefResolver = { targetPath, _ -> if (targetPath.isEmpty()) null else pathToChapterHref[targetPath] },
            )
            RenderedChapter(cid, fileName, xhtml)
        }

        val containerXml = """<?xml version="1.0" encoding="UTF-8"?>
<container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container"><rootfiles><rootfile full-path="OEBPS/package.opf" media-type="application/oebps-package+xml"/></rootfiles></container>"""

        val bookCss = """body{line-height:1.7;margin:0;padding:0 4%}
h1,h2,h3,h4,h5,h6{line-height:1.35;break-after:avoid}
pre{white-space:pre-wrap;overflow-wrap:anywhere;padding:.7em;background:#f6f6f6;font-size:.85em}
img,svg{max-width:100%}
table{border-collapse:collapse;width:100%}
td,th{border:1px solid #bfbfbf;padding:.3em .6em}
blockquote{margin:1em 0;padding-left:1em;border-left:.2em solid #bfbfbf}"""

        val manifestSb = StringBuilder()
        manifestSb.append("""<item id="nav" href="nav.xhtml" media-type="application/xhtml+xml" properties="nav"/>""").append('\n')
        manifestSb.append("""<item id="ncx" href="toc.ncx" media-type="application/x-dtbncx+xml"/>""").append('\n')
        manifestSb.append("""<item id="css" href="book.css" media-type="text/css"/>""")
        for (m in mediaItems) {
            manifestSb.append("\n<item id=\"${m.id}\" href=\"${m.href}\" media-type=\"${m.mime}\"/>")
        }
        val spineSb = StringBuilder()
        for (ch in renderedChapters) {
            val props = ArrayList<String>()
            if (ch.chapter.hasMathML) props.add("mathml")
            if (ch.chapter.hasSvg) props.add("svg")
            val propAttr = if (props.isEmpty()) "" else " properties=\"${props.joinToString(" ")}\""
            manifestSb.append("\n<item id=\"${ch.id}\" href=\"text/${ch.fileName}\" media-type=\"application/xhtml+xml\"$propAttr/>")
            spineSb.append("<itemref idref=\"${ch.id}\"/>")
        }

        val cleanModified = formatEpubModified(modifiedIso)
        val opfXml = """<?xml version="1.0" encoding="UTF-8"?>
<package xmlns="http://www.idpf.org/2007/opf" version="3.0" unique-identifier="uid" xml:lang="zh-Hans">
<metadata xmlns:dc="http://purl.org/dc/elements/1.1/">
<dc:identifier id="uid">${bookUid.webSafe}</dc:identifier>
<dc:title>${title.webSafe}</dc:title>
<dc:language>zh-Hans</dc:language>
<dc:creator>${author.webSafe}</dc:creator>
<meta property="dcterms:modified">$cleanModified</meta>
</metadata>
<manifest>
$manifestSb
</manifest>
<spine toc="ncx">$spineSb</spine>
</package>"""

        val navItems = StringBuilder()
        val ncxPoints = StringBuilder()
        var navSeq = 1
        for (ch in renderedChapters) {
            val label = ch.chapter.title.ifEmpty { title }
            val subHeadings = ch.chapter.headings.filter { it.level == 2 }
            if (subHeadings.isEmpty()) {
                navItems.append("<li><a href=\"text/${ch.fileName}\">${label.webSafe}</a></li>")
                ncxPoints.append("<navPoint id=\"n$navSeq\"><navLabel><text>${label.webSafe}</text></navLabel><content src=\"text/${ch.fileName}\"/></navPoint>")
                navSeq++
            } else {
                val pId = navSeq++
                navItems.append("<li><a href=\"text/${ch.fileName}\">${label.webSafe}</a><ol>")
                ncxPoints.append("<navPoint id=\"n$pId\"><navLabel><text>${label.webSafe}</text></navLabel><content src=\"text/${ch.fileName}\"/>")
                for (sub in subHeadings) {
                    navItems.append("<li><a href=\"text/${ch.fileName}#${sub.id}\">${sub.title.webSafe}</a></li>")
                    ncxPoints.append("<navPoint id=\"n$navSeq\"><navLabel><text>${sub.title.webSafe}</text></navLabel><content src=\"text/${ch.fileName}#${sub.id}\"/></navPoint>")
                    navSeq++
                }
                navItems.append("</ol></li>")
                ncxPoints.append("</navPoint>")
            }
        }

        val navXhtml = """<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE html>
<html xmlns="http://www.w3.org/1999/xhtml" xmlns:epub="http://www.idpf.org/2007/ops" lang="zh-Hans" xml:lang="zh-Hans"><head><meta charset="UTF-8"/><title>目录</title></head><body>
<nav epub:type="toc"><h1>目录</h1><ol>$navItems</ol></nav>
</body></html>"""

        val tocNcx = """<?xml version="1.0" encoding="UTF-8"?>
<ncx xmlns="http://www.daisy.org/z3986/2005/ncx/" version="2005-1" xml:lang="zh-Hans"><head><meta name="dtb:uid" content="${bookUid.webSafe}"/></head><docTitle><text>${title.webSafe}</text></docTitle><navMap>$ncxPoints</navMap></ncx>"""

        val zipItems = ArrayList<SafeZip.WriteItem>()
        zipItems.add(SafeZip.WriteItem("mimetype", "application/epub+zip".toByteArray(StandardCharsets.UTF_8), compress = false))
        zipItems.add(SafeZip.WriteItem("META-INF/container.xml", containerXml.toByteArray(StandardCharsets.UTF_8), compress = true))
        zipItems.add(SafeZip.WriteItem("OEBPS/package.opf", opfXml.toByteArray(StandardCharsets.UTF_8), compress = true))
        zipItems.add(SafeZip.WriteItem("OEBPS/nav.xhtml", navXhtml.toByteArray(StandardCharsets.UTF_8), compress = true))
        zipItems.add(SafeZip.WriteItem("OEBPS/toc.ncx", tocNcx.toByteArray(StandardCharsets.UTF_8), compress = true))
        zipItems.add(SafeZip.WriteItem("OEBPS/book.css", bookCss.toByteArray(StandardCharsets.UTF_8), compress = true))
        for (ch in renderedChapters) {
            zipItems.add(SafeZip.WriteItem("OEBPS/text/${ch.fileName}", ch.chapter.xhtml.toByteArray(StandardCharsets.UTF_8), compress = true))
        }
        for (m in mediaItems) {
            zipItems.add(SafeZip.WriteItem("OEBPS/${m.href}", m.data, compress = false))
        }
        return SafeZip.write(zipItems)
    }

    private fun deterministicUuidUrn(seed: String): String {
        val hex = Digest.version(seed.toByteArray(StandardCharsets.UTF_8))
        if (hex.length < 32) return "urn:uuid:5a0c6f0e-3a55-4b7c-9d3c-2f1f6f0b7a11"
        val chars = hex.substring(0, 32).toCharArray()
        chars[12] = '5'
        chars[16] = '9'
        val s = String(chars)
        return "urn:uuid:${s.substring(0, 8)}-${s.substring(8, 12)}-${s.substring(12, 16)}-${s.substring(16, 20)}-${s.substring(20, 32)}"
    }

    private fun formatEpubModified(raw: String): String =
        if (raw.length == 20 && raw.endsWith("Z") && raw.contains("T")) raw else "2026-12-24T00:00:00Z"
}

object EpubValidator {
    fun validate(zipData: ByteArray) {
        if (zipData.size < 58 ||
            (zipData[0].toInt() and 0xFF) != 0x50 ||
            (zipData[1].toInt() and 0xFF) != 0x4B ||
            (zipData[2].toInt() and 0xFF) != 0x03 ||
            (zipData[3].toInt() and 0xFF) != 0x04
        ) {
            throw ImportTrouble.Corrupted("EPUB 不是合法的 ZIP 文件")
        }
        val method = (zipData[8].toInt() and 0xFF) or ((zipData[9].toInt() and 0xFF) shl 8)
        val nameLen = (zipData[26].toInt() and 0xFF) or ((zipData[27].toInt() and 0xFF) shl 8)
        val extraLen = (zipData[28].toInt() and 0xFF) or ((zipData[29].toInt() and 0xFF) shl 8)
        if (nameLen != 8 || String(zipData, 30, 8, StandardCharsets.UTF_8) != "mimetype") {
            throw ImportTrouble.Corrupted("EPUB PKG_006：第一个条目必须是 mimetype")
        }
        if (method != 0) {
            throw ImportTrouble.Corrupted("EPUB PKG_007：mimetype 必须为 STORED 未压缩")
        }
        if (extraLen != 0) {
            throw ImportTrouble.Corrupted("EPUB PKG_005：mimetype 本地头不能含 extra 字段")
        }
        if (String(zipData, 38, 20, StandardCharsets.UTF_8) != "application/epub+zip") {
            throw ImportTrouble.Corrupted("EPUB PKG_007：mimetype 内容不符")
        }

        val entries = SafeZip.readEntries(zipData)
        val byPath = entries.associate { it.path to it.data }

        val saxFactory = SAXParserFactory.newInstance().apply {
            isNamespaceAware = true
            runCatching { setFeature("http://apache.org/xml/features/disallow-doctype-decl", false) }
            runCatching { setFeature("http://xml.org/sax/features/external-general-entities", false) }
            runCatching { setFeature("http://xml.org/sax/features/external-parameter-entities", false) }
            runCatching { setFeature("http://apache.org/xml/features/nonvalidating/load-external-dtd", false) }
        }

        for ((path, data) in byPath) {
            if (!path.endsWith(".xml") && !path.endsWith(".opf") && !path.endsWith(".xhtml") && !path.endsWith(".ncx")) continue
            // XHTML 5 / EPUB 3 允许无 DTD 的 `<!DOCTYPE html>`，但 XML 1.0 SAX 解析器要求无子集的 DOCTYPE 不能缺 SYSTEM/PUBLIC，剥除合法纯 `<!DOCTYPE html>` 头后再做严格 XML 语法校验，同时拒绝任何含 ENTITY 的外部实体声明
            val text = String(data, StandardCharsets.UTF_8)
            if (text.contains("<!ENTITY", ignoreCase = true)) {
                throw ImportTrouble.Corrupted("EPUB 安全拒绝含实体声明的 XML（$path）")
            }
            val xmlForSax = text.replaceFirst(Regex("""<!DOCTYPE\s+html\s*>""", RegexOption.IGNORE_CASE), "")
            try {
                saxFactory.newSAXParser().parse(InputSource(ByteArrayInputStream(xmlForSax.toByteArray(StandardCharsets.UTF_8))), DefaultHandler())
            } catch (e: Exception) {
                throw ImportTrouble.Corrupted("EPUB RSC_005：XML/XHTML 语法错误（$path）：${e.message}")
            }
        }

        val opfData = byPath["OEBPS/package.opf"] ?: throw ImportTrouble.Corrupted("EPUB 缺少 OEBPS/package.opf")
        val opfDom = MiniDom.parse(String(opfData, StandardCharsets.UTF_8))

        val dcId = WebClipper.findFirst(opfDom) { it.tag == "dc:identifier" || it.tag == "identifier" }
            ?.let(WebClipper::domText)?.trim().orEmpty()
        if (dcId.isEmpty()) throw ImportTrouble.Corrupted("EPUB 缺少 dc:identifier")

        val manifestPaths = HashSet<String>()
        val idToHref = HashMap<String, String>()
        for (item in WebClipper.collectAll(opfDom) { it.tag == "item" }) {
            val id = item.attrs["id"] ?: continue
            val href = item.attrs["href"] ?: continue
            val fullPath = "OEBPS/$href"
            val itemData = byPath[fullPath] ?: throw ImportTrouble.Corrupted("EPUB RSC_007：清单引用的文件不存在（$fullPath）")
            manifestPaths.add(fullPath)
            idToHref[id] = fullPath

            if (fullPath.endsWith(".xhtml") && href != "nav.xhtml") {
                val text = String(itemData, StandardCharsets.UTF_8)
                val props = item.attrs["properties"].orEmpty().split(Regex("\\s+")).filter { it.isNotEmpty() }.toSet()
                val actualHasMath = text.contains("<math ") || text.contains("<math>")
                val actualHasSvg = text.contains("<svg ") || text.contains("<svg>")
                if (actualHasMath != ("mathml" in props)) {
                    throw ImportTrouble.Corrupted("EPUB OPF_014/015：mathml 属性声明与正文不一致（$fullPath）")
                }
                if (actualHasSvg != ("svg" in props)) {
                    throw ImportTrouble.Corrupted("EPUB OPF_014/015：svg 属性声明与正文不一致（$fullPath）")
                }
            }
        }

        for (path in byPath.keys) {
            if (path != "mimetype" && !path.startsWith("META-INF/") && path != "OEBPS/package.opf") {
                if (path !in manifestPaths) {
                    throw ImportTrouble.Corrupted("EPUB RSC_008：包内存在未列入清单的文件（$path）")
                }
            }
        }

        val ncxData = byPath["OEBPS/toc.ncx"]
        if (ncxData != null) {
            val ncxDom = MiniDom.parse(String(ncxData, StandardCharsets.UTF_8))
            val uidMeta = WebClipper.findFirst(ncxDom) { it.tag == "meta" && it.attrs["name"] == "dtb:uid" }
            if (uidMeta?.attrs?.get("content") != dcId) {
                throw ImportTrouble.Corrupted("EPUB NCX dtb:uid 与 OPF dc:identifier 不一致")
            }
        }

        val navData = byPath["OEBPS/nav.xhtml"] ?: throw ImportTrouble.Corrupted("EPUB 缺少 OEBPS/nav.xhtml")
        val navDom = MiniDom.parse(String(navData, StandardCharsets.UTF_8))
        val tocNavs = WebClipper.collectAll(navDom) { it.tag == "nav" && it.attrs["epub:type"] == "toc" }
        if (tocNavs.size != 1) {
            throw ImportTrouble.Corrupted("EPUB nav.xhtml 必须恰好含一个 epub:type=\"toc\"")
        }
        val spineOrder = WebClipper.collectAll(opfDom) { it.tag == "itemref" }
            .mapNotNull { it.attrs["idref"]?.let(idToHref::get) }
        var lastSpineIndex = -1
        for (a in WebClipper.collectAll(tocNavs[0]) { it.tag == "a" }) {
            val href = a.attrs["href"].orEmpty()
            if (href.isEmpty()) continue
            if (href.contains("://")) {
                throw ImportTrouble.Corrupted("EPUB NAV_010：目录内不能包含外链（$href）")
            }
            val parts = href.split('#', limit = 2)
            val targetFile = "OEBPS/${parts[0]}"
            val targetData = byPath[targetFile] ?: throw ImportTrouble.Corrupted("EPUB RSC_007：目录目标不存在（$targetFile）")
            val sIdx = spineOrder.indexOf(targetFile)
            if (sIdx >= 0) {
                if (sIdx < lastSpineIndex) {
                    throw ImportTrouble.Corrupted("EPUB NAV_011：目录顺序与 spine 不一致")
                }
                lastSpineIndex = sIdx
            }
            if (parts.size == 2) {
                val anchor = parts[1]
                val targetText = String(targetData, StandardCharsets.UTF_8)
                if (!targetText.contains("id=\"$anchor\"")) {
                    throw ImportTrouble.Corrupted("EPUB RSC_012：目录指向的锚点不存在（$href）")
                }
            }
        }
    }
}

// MARK: - PDF 末尾增量补丁器（追加大纲 `/Outlines`、`/Lang (zh-CN)` 与康熙/CJK 部首字 → 统一汉字 `/ToUnicode`）

data class PdfOutlineHeading(
    val level: Int,
    val title: String,
    val pageIndex: Int,
    val yPoints: Double = 780.0,
)

object PdfTailPatcher {
    val radicalToIdeograph: Map<Int, Int> = run {
        val kangxi214 = intArrayOf(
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
        )
        val map = HashMap<Int, Int>(260)
        for ((i, target) in kangxi214.withIndex()) {
            map[0x2F00 + i] = target
        }
        val supplement = listOf(
            0x2E81 to 0x5382, 0x2E84 to 0x4E59, 0x2E85 to 0x4EBB, 0x2E88 to 0x5200, 0x2E89 to 0x5202,
            0x2E8E to 0x5140, 0x2E95 to 0x5F50, 0x2E96 to 0x5FC4, 0x2E97 to 0x624C, 0x2E99 to 0x6535,
            0x2EA1 to 0x6C35, 0x2EA3 to 0x706C, 0x2EA8 to 0x72AD, 0x2EAA to 0x758B, 0x2EAD to 0x793B,
            0x2EAF to 0x7CF9, 0x2EB9 to 0x8002, 0x2EBC to 0x6708, 0x2EBE to 0x8279, 0x2EC2 to 0x8864,
            0x2EC5 to 0x89C1, 0x2ECA to 0x8DB3, 0x2ECB to 0x8F66, 0x2ECC to 0x8FB6, 0x2ED6 to 0x9485,
            0x2ED7 to 0x957F, 0x2ED8 to 0x95E8, 0x2EDB to 0x98CE, 0x2EDC to 0x98DE, 0x2EDE to 0x9963,
            0x2EE0 to 0x9A6C, 0x2EE5 to 0x9C7C, 0x2EE6 to 0x9E1F, 0x2EE8 to 0x9EA6, 0x2EE9 to 0x9EC4,
            0x2EEB to 0x9F50, 0x2EED to 0x9F7F, 0x2EEE to 0x9F99, 0x2EEF to 0x9F9F,
        )
        for ((k, v) in supplement) map[k] = v
        map
    }

    fun patch(
        pdfData: ByteArray,
        title: String? = null,
        headings: List<PdfOutlineHeading> = emptyList(),
    ): ByteArray {
        val latin = String(pdfData, StandardCharsets.ISO_8859_1)
        if (latin.contains("/Encrypt")) return pdfData
        val startXrefPos = latin.lastIndexOf("startxref")
        if (startXrefPos < 0) return pdfData

        val afterStart = latin.substring(startXrefPos + "startxref".length).trimStart(' ', '\r', '\n')
        val oldStartXref = afterStart.takeWhile { it in '0'..'9' }.toIntOrNull() ?: return pdfData
        if (oldStartXref <= 0 || oldStartXref >= pdfData.size) return pdfData

        val xrefTail = latin.substring(oldStartXref)
        if (!xrefTail.startsWith("xref")) return pdfData
        val trailerIdx = xrefTail.indexOf("trailer")
        if (trailerIdx < 0) return pdfData

        val trailerStr = xrefTail.substring(trailerIdx + "trailer".length)
        val rootObjId = extractRefObjectId(trailerStr, "/Root") ?: return pdfData
        val oldSize = extractRefObjectId(trailerStr, "/Size") ?: return pdfData

        val objOffsets = parseClassicXref(xrefTail.substring(0, trailerIdx))
        val rootOffset = objOffsets[rootObjId] ?: return pdfData
        val rootDictBody = readObjectDict(latin, rootOffset, rootObjId) ?: return pdfData

        val updatedObjects = ArrayList<Pair<Int, ByteArray>>()

        for ((objId, offset) in objOffsets.entries.sortedBy { it.key }) {
            val patchedObj = tryPatchToUnicodeObject(pdfData, objId, offset)
            if (patchedObj != null) updatedObjects.add(objId to patchedObj)
        }

        var nextObjId = oldSize
        var outlinesRootId: Int? = null
        if (headings.isNotEmpty()) {
            val pageObjIds = collectPageObjectIds(latin, objOffsets)
            val rootId = nextObjId++
            outlinesRootId = rootId
            val itemIds = headings.map { nextObjId++ }
            for ((idx, h) in headings.withIndex()) {
                val myId = itemIds[idx]
                val prevPart = if (idx > 0) " /Prev ${itemIds[idx - 1]} 0 R" else ""
                val nextPart = if (idx + 1 < itemIds.size) " /Next ${itemIds[idx + 1]} 0 R" else ""
                val titleHex = utf16BeHex(h.title)
                val destPart = if (pageObjIds.isNotEmpty()) {
                    val pIdx = (h.pageIndex - 1).coerceIn(0, pageObjIds.lastIndex)
                    " /Dest [${pageObjIds[pIdx]} 0 R /XYZ 0 ${h.yPoints.toInt()} 0]"
                } else ""
                val objStr = "$myId 0 obj\n<< /Title <$titleHex> /Parent $rootId 0 R$prevPart$nextPart$destPart >>\nendobj\n"
                updatedObjects.add(myId to objStr.toByteArray(StandardCharsets.UTF_8))
            }
            val rootOutlineStr = "$rootId 0 obj\n<< /Type /Outlines /First ${itemIds.first()} 0 R /Last ${itemIds.last()} 0 R /Count ${itemIds.size} >>\nendobj\n"
            updatedObjects.add(rootId to rootOutlineStr.toByteArray(StandardCharsets.UTF_8))
        }

        var infoObjId = extractRefObjectId(trailerStr, "/Info")
        if (!title.isNullOrEmpty()) {
            val iid = nextObjId++
            infoObjId = iid
            val infoStr = "$iid 0 obj\n<< /Title <${utf16BeHex(title)}> /Producer (Markio) >>\nendobj\n"
            updatedObjects.add(iid to infoStr.toByteArray(StandardCharsets.UTF_8))
        }

        var patchedRootDict = rootDictBody
        if (!patchedRootDict.contains("/Lang")) {
            patchedRootDict += " /Lang (zh-CN)"
        }
        if (outlinesRootId != null) {
            patchedRootDict = stripDictKey(patchedRootDict, "/Outlines")
            patchedRootDict += " /Outlines $outlinesRootId 0 R /PageMode /UseOutlines"
        }
        if (updatedObjects.isEmpty() && patchedRootDict == rootDictBody) return pdfData

        val rootObjStr = "$rootObjId 0 obj\n<<$patchedRootDict>>\nendobj\n"
        updatedObjects.add(rootObjId to rootObjStr.toByteArray(StandardCharsets.UTF_8))

        updatedObjects.sortBy { it.first }
        val out = ByteArrayOutputStream(pdfData.size + 4096)
        out.write(pdfData)
        if (pdfData.isEmpty() || pdfData.last() != 0x0A.toByte()) out.write(0x0A)

        val newOffsets = ArrayList<Pair<Int, Int>>()
        for ((id, bytes) in updatedObjects) {
            newOffsets.add(id to out.size())
            out.write(bytes)
        }

        val newXrefOffset = out.size()
        val xrefSb = StringBuilder("xref\n0 1\n0000000000 65535 f \n")
        var idx = 0
        while (idx < newOffsets.size) {
            var runEnd = idx + 1
            while (runEnd < newOffsets.size && newOffsets[runEnd].first == newOffsets[runEnd - 1].first + 1) runEnd++
            xrefSb.append("${newOffsets[idx].first} ${runEnd - idx}\n")
            for (j in idx until runEnd) {
                xrefSb.append(String.format(Locale.ROOT, "%010d 00000 n \n", newOffsets[j].second))
            }
            idx = runEnd
        }

        val trailerSb = StringBuilder("trailer\n<< /Size $nextObjId /Root $rootObjId 0 R")
        if (infoObjId != null) trailerSb.append(" /Info $infoObjId 0 R")
        trailerSb.append(" /Prev $oldStartXref >>\nstartxref\n$newXrefOffset\n%%EOF\n")
        out.write((xrefSb.toString() + trailerSb.toString()).toByteArray(StandardCharsets.UTF_8))
        return out.toByteArray()
    }

    fun rewriteToUnicodeCMap(cmap: String): Pair<String, Boolean> {
        var changed = false
        val lines = cmap.replace("\r\n", "\n").split('\n').toMutableList()
        var i = 0
        while (i < lines.size) {
            val trimmed = lines[i].trim()
            if (trimmed.endsWith("beginbfchar")) {
                i++
                while (i < lines.size && !lines[i].trim().startsWith("endbfchar")) {
                    val tokens = extractHexBrackets(lines[i])
                    if (tokens.size == 2) {
                        val dstVal = tokens[1].toIntOrNull(16)
                        val mapped = dstVal?.let(radicalToIdeograph::get)
                        if (mapped != null) {
                            lines[i] = "<${tokens[0]}> <${String.format(Locale.ROOT, "%04X", mapped)}>"
                            changed = true
                        }
                    }
                    i++
                }
            } else if (trimmed.endsWith("beginbfrange")) {
                i++
                while (i < lines.size && !lines[i].trim().startsWith("endbfrange")) {
                    val tokens = extractHexBrackets(lines[i])
                    if (tokens.size == 3 && !lines[i].contains('[')) {
                        val lo = tokens[0].toIntOrNull(16)
                        val hi = tokens[1].toIntOrNull(16)
                        val startDst = tokens[2].toIntOrNull(16)
                        if (lo != null && hi != null && startDst != null && hi >= lo && (hi - lo) <= 512) {
                            var hit = false
                            val arr = ArrayList<String>(hi - lo + 1)
                            for (step in 0..(hi - lo)) {
                                val code = startDst + step
                                val mapped = radicalToIdeograph[code]
                                if (mapped != null) {
                                    arr.add("<${String.format(Locale.ROOT, "%04X", mapped)}>")
                                    hit = true
                                } else {
                                    arr.add("<${String.format(Locale.ROOT, "%04X", code)}>")
                                }
                            }
                            if (hit) {
                                lines[i] = "<${tokens[0]}> <${tokens[1]}> [${arr.joinToString(" ")}]"
                                changed = true
                            }
                        }
                    }
                    i++
                }
            }
            i++
        }
        return lines.joinToString("\n") to changed
    }

    private fun tryPatchToUnicodeObject(pdfData: ByteArray, objId: Int, offset: Int): ByteArray? {
        if (offset < 0 || offset >= pdfData.size) return null
        val sliceLen = min(4096, pdfData.size - offset)
        val slice = String(pdfData, offset, sliceLen, StandardCharsets.ISO_8859_1)
        if (!slice.startsWith("$objId 0 obj")) return null
        val streamPos = slice.indexOf("stream")
        if (streamPos < 0) return null
        val headerPart = slice.substring(0, streamPos)
        var dataStart = offset + streamPos + "stream".length
        if (dataStart < pdfData.size && pdfData[dataStart] == 0x0D.toByte()) dataStart++
        if (dataStart < pdfData.size && pdfData[dataStart] == 0x0A.toByte()) dataStart++
        val len = extractRefObjectId(headerPart, "/Length") ?: return null
        if (len <= 0 || dataStart + len > pdfData.size) return null

        val rawStream = pdfData.copyOfRange(dataStart, dataStart + len)
        val isFlate = headerPart.contains("/FlateDecode")
        val decodedBytes = if (isFlate) zlibDecompress(rawStream) ?: return null else rawStream
        val cmapStr = String(decodedBytes, StandardCharsets.ISO_8859_1)
        if (!cmapStr.contains("/CIDInit") || (!cmapStr.contains("beginbfchar") && !cmapStr.contains("beginbfrange"))) {
            return null
        }
        val (patchedStr, changed) = rewriteToUnicodeCMap(cmapStr)
        if (!changed) return null

        val newStreamData: ByteArray
        val filterDict: String
        if (isFlate) {
            newStreamData = zlibCompress(patchedStr.toByteArray(StandardCharsets.UTF_8))
            filterDict = "/Filter /FlateDecode "
        } else {
            newStreamData = patchedStr.toByteArray(StandardCharsets.UTF_8)
            filterDict = ""
        }
        return ByteArrayOutputStream().apply {
            write("$objId 0 obj\n<< $filterDict/Length ${newStreamData.size} >>\nstream\n".toByteArray(StandardCharsets.UTF_8))
            write(newStreamData)
            write("\nendstream\nendobj\n".toByteArray(StandardCharsets.UTF_8))
        }.toByteArray()
    }

    internal fun zlibDecompress(data: ByteArray): ByteArray? {
        if (data.isEmpty()) return ByteArray(0)
        val inflater = Inflater(false)
        return try {
            inflater.setInput(data)
            val out = ByteArrayOutputStream()
            val buf = ByteArray(16_384)
            while (!inflater.finished()) {
                val n = inflater.inflate(buf)
                if (n > 0) out.write(buf, 0, n) else if (inflater.needsInput() || inflater.needsDictionary()) break
            }
            out.toByteArray()
        } catch (_: Exception) {
            null
        } finally {
            inflater.end()
        }
    }

    internal fun zlibCompress(data: ByteArray): ByteArray {
        val deflater = Deflater(Deflater.DEFAULT_COMPRESSION, false)
        return try {
            deflater.setInput(data)
            deflater.finish()
            val out = ByteArrayOutputStream()
            val buf = ByteArray(16_384)
            while (!deflater.finished()) {
                val n = deflater.deflate(buf)
                if (n > 0) out.write(buf, 0, n) else break
            }
            out.toByteArray()
        } finally {
            deflater.end()
        }
    }

    private fun extractHexBrackets(line: String): List<String> {
        val res = ArrayList<String>()
        var cur = 0
        while (cur < line.length) {
            val lt = line.indexOf('<', cur)
            if (lt < 0) break
            val gt = line.indexOf('>', lt + 1)
            if (gt < 0) break
            val inner = line.substring(lt + 1, gt).trim()
            if (inner.isNotEmpty() && inner.all { it in '0'..'9' || it in 'a'..'f' || it in 'A'..'F' }) {
                res.add(inner)
            }
            cur = gt + 1
        }
        return res
    }

    private fun parseClassicXref(text: String): Map<Int, Int> {
        val map = HashMap<Int, Int>()
        val lines = text.replace("\r\n", "\n").split('\n')
        var i = 0
        while (i < lines.size) {
            val parts = lines[i].trim().split(' ').filter { it.isNotEmpty() }
            if (parts.size == 2) {
                val firstId = parts[0].toIntOrNull()
                val count = parts[1].toIntOrNull()
                if (firstId != null && count != null) {
                    for (step in 0 until count) {
                        val rowIdx = i + 1 + step
                        if (rowIdx >= lines.size) break
                        val fields = lines[rowIdx].trim().split(' ').filter { it.isNotEmpty() }
                        if (fields.size >= 3 && fields[2] == "n") {
                            fields[0].toIntOrNull()?.let { off -> map[firstId + step] = off }
                        }
                    }
                    i += count + 1
                    continue
                }
            }
            i++
        }
        return map
    }

    private fun collectPageObjectIds(latin: String, objOffsets: Map<Int, Int>): List<Int> {
        val pages = ArrayList<Int>()
        for ((id, off) in objOffsets.entries.sortedBy { it.key }) {
            val dict = readObjectDict(latin, off, id) ?: continue
            if (dict.contains("/Type /Page") && !dict.contains("/Type /Pages")) {
                pages.add(id)
            }
        }
        return pages
    }

    private fun readObjectDict(latin: String, offset: Int, expectedId: Int): String? {
        if (offset < 0 || offset >= latin.length) return null
        val sub = latin.substring(offset, min(latin.length, offset + 4096))
        if (!sub.startsWith("$expectedId 0 obj")) return null
        val open = sub.indexOf("<<")
        val endObj = sub.indexOf("endobj")
        if (open < 0 || endObj < open) return null
        val between = sub.substring(open + 2, endObj)
        val close = between.lastIndexOf(">>")
        if (close < 0) return null
        return between.substring(0, close)
    }

    private fun stripDictKey(dict: String, key: String): String {
        val idx = dict.indexOf(key)
        if (idx < 0) return dict
        val tail = dict.substring(idx + key.length).trimStart(' ')
        val afterRef = tail.dropWhile { it.isDigit() || it == ' ' || it == 'R' }
        return dict.substring(0, idx) + afterRef
    }

    private fun extractRefObjectId(text: String, key: String): Int? {
        val idx = text.indexOf(key)
        if (idx < 0) return null
        val rest = text.substring(idx + key.length).trimStart(' ', '\n', '\r')
        return rest.takeWhile { it in '0'..'9' }.toIntOrNull()
    }

    private fun utf16BeHex(text: String): String {
        val sb = StringBuilder("FEFF")
        for (ch in text) {
            sb.append(String.format(Locale.ROOT, "%04X", ch.code))
        }
        return sb.toString()
    }
}

// MARK: - 文件夹转静态网站导出器（公开清单预检、大小写/NFC 重名消解、逐段编码链接、离线中文二元分词搜索、原子替换）

data class StaticSitePreflight(
    val exportedPaths: List<String>,
    val skippedPrivateOrDraft: List<String>,
    val clippedCopyrightPaths: List<String>,
    val referencedAttachments: List<String>,
    val unreferencedAttachments: List<String>,
    val collisionRenames: List<Pair<String, String>>,
    val totalBytes: Int,
    val largestFive: List<Pair<String, Int>>,
)

object StaticSiteExporter {
    fun shouldSkipNote(relativePath: String, markdown: String): Boolean {
        val segments = relativePath.split('/').filter { it.isNotEmpty() }
        if (segments.any {
                it.startsWith(".") || it == "回收站" || it == "模板" ||
                    it.equals("templates", ignoreCase = true) || it.equals(".trash", ignoreCase = true)
            }
        ) {
            return true
        }
        val fm = analyze(markdown).front
        if (fm != null) {
            if ((fm["private"] as? FrontMatter.Value.Bool)?.value == true ||
                (fm["draft"] as? FrontMatter.Value.Bool)?.value == true ||
                (fm["publish"] as? FrontMatter.Value.Bool)?.value == false
            ) {
                return true
            }
        }
        return false
    }

    fun preflight(
        files: Map<String, String>,
        attachments: Map<String, ByteArray> = emptyMap(),
    ): StaticSitePreflight {
        val plan = buildSitePlan(files, attachments)
        val sized = ArrayList<Pair<String, Int>>()
        for (p in plan.exportedPaths) sized.add(p to files[p].orEmpty().toByteArray(StandardCharsets.UTF_8).size)
        for (a in plan.referencedAttachments) sized.add(a to (attachments[a]?.size ?: 0))
        val total = sized.sumOf { it.second }
        val top5 = sized.sortedByDescending { it.second }.take(5)
        return StaticSitePreflight(
            exportedPaths = plan.exportedPaths,
            skippedPrivateOrDraft = plan.skipped,
            clippedCopyrightPaths = plan.clippedPaths,
            referencedAttachments = plan.referencedAttachments,
            unreferencedAttachments = plan.unreferencedAttachments,
            collisionRenames = plan.collisions,
            totalBytes = total,
            largestFive = top5,
        )
    }

    fun buildFiles(
        files: Map<String, String>,
        attachments: Map<String, ByteArray> = emptyMap(),
        siteTitle: String,
        siteUrl: String = "",
        author: String = "Markio",
    ): Map<String, ByteArray> {
        val plan = buildSitePlan(files, attachments)
        val out = LinkedHashMap<String, ByteArray>()
        out[".nojekyll"] = ByteArray(0)
        out["style.css"] = SITE_CSS.toByteArray(StandardCharsets.UTF_8)
        out["search.js"] = OFFLINE_SEARCH_JS.toByteArray(StandardCharsets.UTF_8)

        val cleanSiteUrl = siteUrl.trim().trimEnd('/')
        val searchEntries = ArrayList<Map<String, String>>()
        data class FeedEntry(val title: String, val htmlPath: String, val updated: String, val excerpt: String)
        val feedEntries = ArrayList<FeedEntry>()

        for (srcPath in plan.exportedPaths) {
            val md = files[srcPath] ?: continue
            val htmlPath = plan.sourceToHtmlPath[srcPath] ?: continue
            val analysis = analyze(md)
            val pageTitle = analysis.title ?: srcPath.substringAfterLast('/').substringBeforeLast('.')
            val depth = htmlPath.count { it == '/' }
            val rootPrefix = if (depth > 0) "../".repeat(depth) else ""

            val (articleHtml, _) = StaticSiteHtmlWriter.renderArticleBody(
                markdown = md,
                resolveDocHref = { target, anchor ->
                    val dstHtml = resolveNoteTarget(target, srcPath, plan.lookupToHtmlPath) ?: return@renderArticleBody null
                    StaticSiteHtmlWriter.relativeEncodedHref(htmlPath, dstHtml, anchor)
                },
                resolveAssetHref = { assetTarget ->
                    val dstAsset = resolveAssetTarget(assetTarget, srcPath, attachments) ?: return@renderArticleBody null
                    StaticSiteHtmlWriter.relativeEncodedHref(htmlPath, dstAsset)
                },
            )

            val feedLinkTag = if (cleanSiteUrl.isEmpty()) "" else "<link rel=\"alternate\" type=\"application/atom+xml\" href=\"${rootPrefix}feed.xml\">"
            val fullHtml = """<!doctype html><html lang="zh-CN"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>${pageTitle.webSafe} - ${siteTitle.webSafe}</title><link rel="stylesheet" href="${rootPrefix}style.css">$feedLinkTag</head><body data-root="$rootPrefix"><header class="site-head"><a class="site-brand" href="${rootPrefix}index.html">${siteTitle.webSafe}</a><input id="site-search-input" type="search" placeholder="搜索笔记…"><div id="site-search-results"></div></header><main><article>$articleHtml</article></main><script src="${rootPrefix}search-data.js" defer></script><script src="${rootPrefix}search.js" defer></script></body></html>"""
            out[htmlPath] = fullHtml.toByteArray(StandardCharsets.UTF_8)

            val plainExcerpt = analysis.blocks
                .filter { it.kind != Block.Kind.CREDENTIAL }
                .joinToString(" ") { it.text }
                .trim()
            searchEntries.add(
                mapOf(
                    "u" to StaticSiteHtmlWriter.encodePathSegments(htmlPath),
                    "t" to pageTitle,
                    "x" to plainExcerpt.take(4000),
                ),
            )

            val updatedDate = ((analysis.front?.get("updated") as? FrontMatter.Value.Text)?.value?.takeIf { it.length >= 10 }?.take(10))
                ?: ((analysis.front?.get("date") as? FrontMatter.Value.Text)?.value?.takeIf { it.length >= 10 }?.take(10))
                ?: "2026-12-24"
            feedEntries.add(FeedEntry(pageTitle, htmlPath, updatedDate, plainExcerpt.take(240)))
        }

        if (!out.containsKey("index.html")) {
            val listHtml = buildString {
                append("<h1>${siteTitle.webSafe}</h1><ul class=\"note-list\">")
                for (item in feedEntries) {
                    val href = StaticSiteHtmlWriter.encodePathSegments(item.htmlPath)
                    append("<li><a href=\"${href.webSafe}\">${item.title.webSafe}</a></li>")
                }
                append("</ul>")
            }
            val indexPage = """<!doctype html><html lang="zh-CN"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>${siteTitle.webSafe}</title><link rel="stylesheet" href="style.css"></head><body data-root=""><header class="site-head"><a class="site-brand" href="index.html">${siteTitle.webSafe}</a><input id="site-search-input" type="search" placeholder="搜索笔记…"><div id="site-search-results"></div></header><main><article>$listHtml</article></main><script src="search-data.js" defer></script><script src="search.js" defer></script></body></html>"""
            out["index.html"] = indexPage.toByteArray(StandardCharsets.UTF_8)
        }

        val homeLink404 = if (cleanSiteUrl.isEmpty()) "" else "<p><a href=\"${cleanSiteUrl.webSafe}/index.html\">返回首页</a></p>"
        val page404 = "<!doctype html><html lang=\"zh-CN\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"><title>未找到页面 - ${siteTitle.webSafe}</title></head><body><main style=\"max-width:640px;margin:64px auto;padding:0 20px;\"><h1>未找到这一页</h1>$homeLink404</main></body></html>"
        out["404.html"] = page404.toByteArray(StandardCharsets.UTF_8)

        val safeJson = Json.write(searchEntries)
            .replace("<", "\\u003c")
            .replace("\u2028", "\\u2028")
            .replace("\u2029", "\\u2029")
        out["search-data.js"] = "window.siteSearch=$safeJson;\n".toByteArray(StandardCharsets.UTF_8)

        for (assetPath in plan.referencedAttachments) {
            attachments[assetPath]?.let { raw -> out[assetPath] = ImportCrypto.stripJpegGpsExif(raw) }
        }

        if (cleanSiteUrl.isNotEmpty()) {
            val atom = buildString {
                append("<?xml version=\"1.0\" encoding=\"utf-8\"?>\n")
                append("<feed xmlns=\"http://www.w3.org/2005/Atom\" xml:lang=\"zh-CN\"><title>${siteTitle.webSafe}</title><id>${cleanSiteUrl.webSafe}/</id><updated>2026-12-24T00:00:00Z</updated><author><name>${author.webSafe}</name></author><link rel=\"self\" href=\"${cleanSiteUrl.webSafe}/feed.xml\"/><link href=\"${cleanSiteUrl.webSafe}/\"/>\n")
                for (item in feedEntries.take(20)) {
                    val absHref = "$cleanSiteUrl/${StaticSiteHtmlWriter.encodePathSegments(item.htmlPath)}"
                    val uid = "urn:uuid:" + Digest.version(item.htmlPath.toByteArray(StandardCharsets.UTF_8)).take(32)
                    append("<entry><title>${item.title.webSafe}</title><id>$uid</id><link href=\"${absHref.webSafe}\"/><updated>${item.updated}T00:00:00Z</updated><content type=\"html\">&lt;p&gt;${item.excerpt.webSafe.webSafe}&lt;/p&gt;</content></entry>\n")
                }
                append("</feed>\n")
            }
            out["feed.xml"] = atom.toByteArray(StandardCharsets.UTF_8)

            val sitemap = buildString {
                append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<urlset xmlns=\"http://www.sitemaps.org/schemas/sitemap/0.9\">\n")
                for (item in feedEntries.take(50_000)) {
                    val absHref = "$cleanSiteUrl/${StaticSiteHtmlWriter.encodePathSegments(item.htmlPath)}"
                    if (absHref.length < 2048) {
                        append("<url><loc>${absHref.webSafe}</loc><lastmod>${item.updated}</lastmod></url>\n")
                    }
                }
                append("</urlset>\n")
            }
            out["sitemap.xml"] = sitemap.toByteArray(StandardCharsets.UTF_8)
        }

        return out
    }

    fun exportToDirectory(
        files: Map<String, String>,
        attachments: Map<String, ByteArray> = emptyMap(),
        siteTitle: String,
        siteUrl: String = "",
        author: String = "Markio",
        destinationDir: File,
    ) {
        if (destinationDir.exists()) {
            val children = destinationDir.list().orEmpty()
            val markerExists = File(destinationDir, ".nojekyll").exists() && File(destinationDir, "search-data.js").exists()
            if (children.isNotEmpty() && !markerExists) {
                throw ImportTrouble.UnsupportedFormat("目标文件夹里已有其他非网站导出的文件，为防误删已停止，请换一个空文件夹。")
            }
        }

        val built = buildFiles(files, attachments, siteTitle, siteUrl, author)
        val parent = destinationDir.canonicalFile.parentFile ?: File(".")
        parent.mkdirs()
        val staging = File(parent, ".${destinationDir.name}-staging-${UUID.randomUUID().toString().take(8)}")
        staging.mkdirs()

        try {
            for ((relPath, data) in built) {
                val dst = File(staging, relPath)
                dst.parentFile?.mkdirs()
                dst.writeBytes(data)
            }
            if (destinationDir.exists()) {
                val backup = File(parent, ".${destinationDir.name}-old-${UUID.randomUUID().toString().take(6)}")
                Files.move(destinationDir.toPath(), backup.toPath(), StandardCopyOption.REPLACE_EXISTING)
                try {
                    Files.move(staging.toPath(), destinationDir.toPath(), StandardCopyOption.REPLACE_EXISTING)
                    backup.deleteRecursively()
                } catch (e: Exception) {
                    runCatching { Files.move(backup.toPath(), destinationDir.toPath(), StandardCopyOption.REPLACE_EXISTING) }
                    throw e
                }
            } else {
                Files.move(staging.toPath(), destinationDir.toPath(), StandardCopyOption.REPLACE_EXISTING)
            }
        } catch (e: Exception) {
            staging.deleteRecursively()
            throw e
        }
    }

    private class SitePlan {
        val exportedPaths = ArrayList<String>()
        val skipped = ArrayList<String>()
        val clippedPaths = ArrayList<String>()
        val sourceToHtmlPath = LinkedHashMap<String, String>()
        val lookupToHtmlPath = HashMap<String, String>()
        val collisions = ArrayList<Pair<String, String>>()
        var referencedAttachments: List<String> = emptyList()
        var unreferencedAttachments: List<String> = emptyList()
    }

    private fun buildSitePlan(files: Map<String, String>, attachments: Map<String, ByteArray>): SitePlan {
        val plan = SitePlan()
        val usedHtmlLower = HashSet<String>()

        val sortedKeys = files.keys.sortedWith { a, b ->
            val aStem = stripExt(a)
            val bStem = stripExt(b)
            if (aStem == bStem) {
                val aIsMd = a.lowercase(Locale.ROOT).endsWith(".md")
                val bIsMd = b.lowercase(Locale.ROOT).endsWith(".md")
                if (aIsMd != bIsMd) return@sortedWith if (aIsMd) -1 else 1
            }
            a.compareTo(b)
        }

        val hasRootIndexMd = sortedKeys.any { Normalizer.normalize(it, Normalizer.Form.NFC).equals("index.md", ignoreCase = true) }

        for (rawKey in sortedKeys) {
            val nfcPath = Normalizer.normalize(rawKey, Normalizer.Form.NFC)
            val md = files[rawKey].orEmpty()
            if (shouldSkipNote(nfcPath, md)) {
                plan.skipped.add(rawKey)
                continue
            }
            plan.exportedPaths.add(rawKey)
            if (NotePublisher.precheckPublicNotice(md).isClippedSource) {
                plan.clippedPaths.add(rawKey)
            }

            val dir = parentDir(nfcPath)
            val fileName = nfcPath.substringAfterLast('/')
            val stem = stripExt(fileName)

            val candidateBase = when {
                dir.isEmpty() && stem.equals("index", ignoreCase = true) -> "index"
                dir.isEmpty() && !hasRootIndexMd && stem.equals("readme", ignoreCase = true) -> "index"
                dir.isEmpty() -> stem
                else -> "$dir/$stem"
            }

            var htmlPath = "$candidateBase.html"
            var foldKey = htmlPath.lowercase(Locale.ROOT)
            if (foldKey in usedHtmlLower) {
                var n = 2
                while ("${candidateBase.lowercase(Locale.ROOT)}-$n.html" in usedHtmlLower) n++
                htmlPath = "$candidateBase-$n.html"
                foldKey = htmlPath.lowercase(Locale.ROOT)
                plan.collisions.add(rawKey to htmlPath)
            }
            usedHtmlLower.add(foldKey)
            plan.sourceToHtmlPath[rawKey] = htmlPath

            for (k in listOf(nfcPath, candidateBase, stripExt(nfcPath), stem)) {
                val lk = Normalizer.normalize(k, Normalizer.Form.NFC).lowercase(Locale.ROOT)
                plan.lookupToHtmlPath.putIfAbsent(lk, htmlPath)
            }
        }

        val refSet = HashSet<String>()
        for (srcPath in plan.exportedPaths) {
            val md = files[srcPath] ?: continue
            for (link in analyze(md).links) {
                if (!link.isExternal) {
                    resolveAssetTarget(link.target, srcPath, attachments)?.let(refSet::add)
                }
            }
        }
        plan.referencedAttachments = attachments.keys.filter { it in refSet }.sorted()
        plan.unreferencedAttachments = attachments.keys.filter { it !in refSet }.sorted()
        return plan
    }

    private fun resolveNoteTarget(rawTarget: String, fromSource: String, lookup: Map<String, String>): String? {
        val decoded = Normalizer.normalize(percentDecodeSafe(rawTarget), Normalizer.Form.NFC)
        if (decoded.isEmpty()) return null
        val dir = parentDir(Normalizer.normalize(fromSource, Normalizer.Form.NFC))
        val candidates = if (dir.isEmpty()) listOf(decoded) else listOf("$dir/$decoded", decoded)
        for (c in candidates) {
            val norm = normalizeRelativePath(c).lowercase(Locale.ROOT)
            lookup[norm]?.let { return it }
            lookup[stripExt(norm)]?.let { return it }
        }
        return null
    }

    private fun resolveAssetTarget(rawTarget: String, fromSource: String, attachments: Map<String, ByteArray>): String? {
        val decoded = Normalizer.normalize(percentDecodeSafe(rawTarget), Normalizer.Form.NFC)
        if (decoded.isEmpty()) return null
        val dir = parentDir(Normalizer.normalize(fromSource, Normalizer.Form.NFC))
        val candidates = if (dir.isEmpty()) {
            listOf(normalizeRelativePath(decoded))
        } else {
            listOf(normalizeRelativePath("$dir/$decoded"), normalizeRelativePath(decoded))
        }
        return candidates.firstOrNull { attachments.containsKey(it) }
    }

    private fun percentDecodeSafe(s: String): String {
        if ('%' !in s) return s
        return runCatching { URLDecoder.decode(s.replace("+", "%2B"), StandardCharsets.UTF_8) }.getOrDefault(s)
    }

    private fun normalizeRelativePath(path: String): String {
        val stack = ArrayList<String>()
        for (seg in path.split('/')) {
            if (seg == "." || seg.isEmpty()) continue
            if (seg == "..") {
                if (stack.isNotEmpty()) stack.removeAt(stack.lastIndex)
            } else {
                stack.add(seg)
            }
        }
        return stack.joinToString("/")
    }

    internal fun parentDir(path: String): String =
        if ('/' in path) path.substringBeforeLast('/') else ""

    internal fun stripExt(path: String): String {
        val slash = path.lastIndexOf('/')
        val dot = path.lastIndexOf('.')
        return if (dot > slash + 1) path.substring(0, dot) else path
    }

    private const val SITE_CSS = """:root{color-scheme:light dark;--bg:#faf9f5;--fg:#1d1d1f;--muted:#6b7280;--accent:#1f5f8b;--border:#e5e2dc;--card:#f2f0ea;--scrollbar-thumb:color-mix(in srgb,var(--muted) 45%,transparent);--scrollbar-track:transparent}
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
blockquote,.mk-callout{margin:16px 0;padding:10px 14px;border-left:3px solid var(--accent);background:var(--card)}"""

    private const val OFFLINE_SEARCH_JS = """(function(){
  const fold=s=>s.normalize('NFKC').toLowerCase();
  const C='\\p{sc=Han}\\p{sc=Hiragana}\\p{sc=Katakana}\\p{sc=Hangul}';
  const word=new RegExp('['+C+']+|[\\p{L}\\p{N}_]+','gu'), cjk=new RegExp('['+C+']','u');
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
})();"""
}

// MARK: - 笔记关系图（1–3 跳近邻、全库按文集具名色上色无紫色、孤岛计数、无障碍清单、5000 点 20000 线网格加速布局与位置持久化）

enum class GraphBookColor(val wire: String) {
    TEAL("teal"),
    AMBER("amber"),
    MOSS("moss"),
    CORAL("coral"),
    COBALT("cobalt"),
    OCHRE("ochre"),
    SLATE("slate"),
    CEDAR("cedar");
}

data class GraphNode(
    val path: String,
    val title: String,
    val book: String,
    val color: GraphBookColor,
    val tags: List<String>,
    val excerpt: String,
    val degree: Int,
    var x: Double = 0.0,
    var y: Double = 0.0,
)

data class GraphEdge(val source: String, val target: String)

data class GraphAccessibleRow(
    val path: String,
    val title: String,
    val book: String,
    val outgoingTitles: List<String>,
    val incomingTitles: List<String>,
)

data class GraphSnapshot(
    val nodes: List<GraphNode>,
    val edges: List<GraphEdge>,
    val isolatedCount: Int,
    val accessibleRows: List<GraphAccessibleRow>,
)

class NoteGraph(
    analyzedDocuments: Map<String, Analysis>,
    private val storageFile: File? = null,
) {
    companion object {
        fun fromMarkdown(documents: Map<String, String>, storageFile: File? = null): NoteGraph = NoteGraph(
            analyzedDocuments = documents.mapValues { (_, md) -> analyze(md) },
            storageFile = storageFile,
        )
    }

    private data class DocMeta(
        val path: String,
        val title: String,
        val book: String,
        val color: GraphBookColor,
        val tags: List<String>,
        val excerpt: String,
    )

    private val docsByPath: Map<String, DocMeta>
    private val outgoing: Map<String, Set<String>>
    private val incoming: Map<String, Set<String>>
    private val lock = Any()
    private val savedPositions = LinkedHashMap<String, Pair<Double, Double>>()

    init {
        val sf = storageFile
        if (sf != null && sf.isFile) {
            val raw = runCatching { Json.read(sf.readText(StandardCharsets.UTF_8)) as? Map<*, *> }.getOrNull()
            raw?.forEach { (k, v) ->
                val path = k as? String ?: return@forEach
                val arr = v as? List<*> ?: return@forEach
                if (arr.size == 2) {
                    val x = (arr[0] as? Number)?.toDouble() ?: return@forEach
                    val y = (arr[1] as? Number)?.toDouble() ?: return@forEach
                    savedPositions[path] = x to y
                }
            }
        }

        val sortedPaths = analyzedDocuments.keys.sorted()
        val booksOrder = ArrayList<String>()
        val bookColorMap = HashMap<String, GraphBookColor>()
        val palette = GraphBookColor.entries

        val lookup = HashMap<String, String>(sortedPaths.size * 3)
        for (path in sortedPaths) {
            val book = if ('/' in path) path.substringBefore('/') else "根目录"
            if (!bookColorMap.containsKey(book)) {
                bookColorMap[book] = palette[booksOrder.size % palette.size]
                booksOrder.add(book)
            }
            val nfc = Normalizer.normalize(path, Normalizer.Form.NFC)
            val noExt = StaticSiteExporter.stripExt(nfc)
            val shortName = noExt.substringAfterLast('/')
            for (key in listOf(nfc.lowercase(Locale.ROOT), noExt.lowercase(Locale.ROOT), shortName.lowercase(Locale.ROOT))) {
                lookup.putIfAbsent(key, path)
            }
        }

        val metaMap = HashMap<String, DocMeta>(sortedPaths.size)
        val outEdges = HashMap<String, MutableSet<String>>()
        val inEdges = HashMap<String, MutableSet<String>>()

        for (path in sortedPaths) {
            val a = analyzedDocuments[path] ?: continue
            val shortStem = StaticSiteExporter.stripExt(path.substringAfterLast('/'))
            val title = a.title ?: shortStem
            val book = if ('/' in path) path.substringBefore('/') else "根目录"
            val color = bookColorMap[book] ?: GraphBookColor.TEAL
            val tags = a.tags.map { it.name }.distinct().sorted()
            val excerpt = a.blocks
                .filter { it.kind != Block.Kind.CREDENTIAL && it.kind != Block.Kind.HEADING }
                .joinToString(" ") { it.text }
                .take(120)
            metaMap[path] = DocMeta(path, title, book, color, tags, excerpt)

            val dir = StaticSiteExporter.parentDir(path)
            for (link in a.links) {
                if (link.isExternal || link.kind == Link.Kind.IMAGE || link.target.isEmpty()) continue
                val rawT = Normalizer.normalize(link.target, Normalizer.Form.NFC)
                val candidates = if (dir.isEmpty()) listOf(rawT) else listOf("$dir/$rawT", rawT)
                var resolved: String? = null
                for (c in candidates) {
                    val lk = c.lowercase(Locale.ROOT)
                    val hit = lookup[lk] ?: lookup[StaticSiteExporter.stripExt(lk)]
                    if (hit != null) {
                        resolved = hit
                        break
                    }
                }
                if (resolved != null && resolved != path) {
                    outEdges.getOrPut(path) { HashSet() }.add(resolved)
                    inEdges.getOrPut(resolved) { HashSet() }.add(path)
                }
            }
        }

        docsByPath = metaMap
        outgoing = outEdges
        incoming = inEdges
    }

    fun neighborhood(
        center: String,
        maxHops: Int = 1,
        filterBook: String? = null,
        filterTag: String? = null,
    ): GraphSnapshot {
        if (!docsByPath.containsKey(center)) {
            return GraphSnapshot(emptyList(), emptyList(), 0, emptyList())
        }
        val clampedHops = maxHops.coerceIn(1, 3)
        val visited = HashSet<String>().apply { add(center) }
        var frontier = HashSet<String>().apply { add(center) }

        repeat(clampedHops) {
            val next = HashSet<String>()
            for (cur in frontier) {
                val neighbors = outgoing[cur].orEmpty() + incoming[cur].orEmpty()
                for (nb in neighbors) {
                    if (nb !in visited && matchesFilter(nb, filterBook, filterTag)) {
                        visited.add(nb)
                        next.add(nb)
                    }
                }
            }
            if (next.isEmpty()) return@repeat
            frontier = next
        }
        return buildSnapshot(visited, 0)
    }

    fun fullGraph(
        filterBook: String? = null,
        filterTag: String? = null,
        includeIsolated: Boolean = false,
    ): GraphSnapshot {
        val candidates = docsByPath.keys.filter { matchesFilter(it, filterBook, filterTag) }
        val candidateSet = candidates.toHashSet()
        val connected = HashSet<String>()
        var isolated = 0

        for (p in candidates) {
            val deg = outgoing[p].orEmpty().count { it in candidateSet } +
                incoming[p].orEmpty().count { it in candidateSet }
            if (deg == 0) {
                isolated++
                if (includeIsolated) connected.add(p)
            } else {
                connected.add(p)
            }
        }
        return buildSnapshot(connected, isolated)
    }

    fun dragNode(path: String, toX: Double, toY: Double, snapshot: GraphSnapshot): List<GraphNode> {
        val nodes = snapshot.nodes.map { it.copy() }
        val idx = nodes.indexOfFirst { it.path == path }
        if (idx < 0) return nodes
        nodes[idx].x = toX
        nodes[idx].y = toY

        val minGap = 48.0
        for (i in nodes.indices) {
            if (i == idx) continue
            val dx = nodes[i].x - toX
            val dy = nodes[i].y - toY
            val distSq = dx * dx + dy * dy
            if (distSq < minGap * minGap) {
                val dist = max(1.0, sqrt(distSq))
                val push = (minGap - dist) * 0.65
                nodes[i].x += (dx / dist) * push
                nodes[i].y += (dy / dist) * push
            }
        }
        persistPositions(nodes)
        return nodes
    }

    fun computeLayout(
        snapshot: GraphSnapshot,
        iterations: Int = 24,
        reduceMotion: Boolean = false,
    ): List<GraphNode> {
        val nodes = snapshot.nodes.map { it.copy() }
        val n = nodes.size
        if (n <= 1) return nodes

        val indexByPath = HashMap<String, Int>(n * 2)
        for ((idx, node) in nodes.withIndex()) indexByPath[node.path] = idx
        val edgeU = IntArray(snapshot.edges.size)
        val edgeV = IntArray(snapshot.edges.size)
        var edgeCount = 0
        for (e in snapshot.edges) {
            val u = indexByPath[e.source] ?: continue
            val v = indexByPath[e.target] ?: continue
            edgeU[edgeCount] = u
            edgeV[edgeCount] = v
            edgeCount++
        }

        val existingMap = synchronized(lock) { HashMap(savedPositions) }
        var allSaved = true
        val radius = max(120.0, sqrt(n.toDouble()) * 28.0)
        for (i in 0 until n) {
            val pos = existingMap[nodes[i].path]
            if (pos != null) {
                nodes[i].x = pos.first
                nodes[i].y = pos.second
            } else {
                allSaved = false
                val angle = i * 2.399963229728653
                val r = radius * sqrt((i + 1).toDouble() / n.toDouble())
                nodes[i].x = cos(angle) * r
                nodes[i].y = sin(angle) * r
            }
        }
        if (allSaved) return nodes

        val k = max(42.0, sqrt((radius * radius * 4.0) / n.toDouble()))
        val cellSize = k * 2.0
        val xs = DoubleArray(n) { nodes[it].x }
        val ys = DoubleArray(n) { nodes[it].y }
        val dispX = DoubleArray(n)
        val dispY = DoubleArray(n)

        val totalIters = max(4, iterations)
        val neighborOffsetsX = intArrayOf(0, 1, 0, 1, -1)
        val neighborOffsetsY = intArrayOf(0, 0, 1, 1, 1)
        val maxRepelSq = (k * 2.2) * (k * 2.2)

        for (step in 0 until totalIters) {
            val temp = radius * 0.25 * (1.0 - step.toDouble() / totalIters.toDouble())
            dispX.fill(0.0)
            dispY.fill(0.0)

            val grid = HashMap<Long, ArrayList<Int>>(n)
            for (i in 0 until n) {
                val gx = floor(xs[i] / cellSize).toLong()
                val gy = floor(ys[i] / cellSize).toLong()
                val key = (gx shl 32) xor (gy and 0xFFFF_FFFFL)
                grid.getOrPut(key) { ArrayList(4) }.add(i)
            }

            for ((key, bucket) in grid) {
                val gx = key shr 32
                val gy = key.toInt().toLong()
                for (oi in 0 until 5) {
                    val ox = neighborOffsetsX[oi].toLong()
                    val oy = neighborOffsetsY[oi].toLong()
                    val nKey = ((gx + ox) shl 32) xor ((gy + oy) and 0xFFFF_FFFFL)
                    val other = grid[nKey] ?: continue
                    if (ox == 0L && oy == 0L) {
                        val c = bucket.size
                        for (a in 0 until c) {
                            val u = bucket[a]
                            for (b in (a + 1) until c) {
                                applyRepulsion(u, bucket[b], k, maxRepelSq, xs, ys, dispX, dispY)
                            }
                        }
                    } else {
                        for (u in bucket) {
                            for (v in other) {
                                applyRepulsion(u, v, k, maxRepelSq, xs, ys, dispX, dispY)
                            }
                        }
                    }
                }
            }

            for (ei in 0 until edgeCount) {
                val u = edgeU[ei]
                val v = edgeV[ei]
                val dx = xs[v] - xs[u]
                val dy = ys[v] - ys[u]
                val dist = max(1.0, sqrt(dx * dx + dy * dy))
                val force = (dist * dist) / k
                val fx = (dx / dist) * force * 0.5
                val fy = (dy / dist) * force * 0.5
                dispX[u] += fx; dispY[u] += fy
                dispX[v] -= fx; dispY[v] -= fy
            }

            for (i in 0 until n) {
                dispX[i] -= xs[i] * 0.02
                dispY[i] -= ys[i] * 0.02
                val d = sqrt(dispX[i] * dispX[i] + dispY[i] * dispY[i])
                if (d > 0.0) {
                    val stepLen = min(d, temp)
                    xs[i] += (dispX[i] / d) * stepLen
                    ys[i] += (dispY[i] / d) * stepLen
                }
            }
        }

        for (i in 0 until n) {
            nodes[i].x = (xs[i] * 100.0).roundToInt() / 100.0
            nodes[i].y = (ys[i] * 100.0).roundToInt() / 100.0
        }
        persistPositions(nodes)
        return nodes
    }

    private fun applyRepulsion(
        u: Int,
        v: Int,
        k: Double,
        maxSq: Double,
        xs: DoubleArray,
        ys: DoubleArray,
        dispX: DoubleArray,
        dispY: DoubleArray,
    ) {
        var dx = xs[u] - xs[v]
        var dy = ys[u] - ys[v]
        val distSq = dx * dx + dy * dy
        if (distSq > maxSq) return
        if (distSq < 0.01) {
            dx = 0.5
            dy = 0.5
        }
        val dist = max(0.5, sqrt(dx * dx + dy * dy))
        val force = (k * k) / dist
        val fx = (dx / dist) * force
        val fy = (dy / dist) * force
        dispX[u] += fx; dispY[u] += fy
        dispX[v] -= fx; dispY[v] -= fy
    }

    private fun matchesFilter(path: String, book: String?, tag: String?): Boolean {
        val meta = docsByPath[path] ?: return false
        if (!book.isNullOrEmpty() && meta.book != book) return false
        if (!tag.isNullOrEmpty() && meta.tags.none { it == tag || it.startsWith("$tag/") }) return false
        return true
    }

    private fun buildSnapshot(includedPaths: Set<String>, isolatedCount: Int): GraphSnapshot {
        val sorted = includedPaths.sorted()
        val saved = synchronized(lock) { HashMap(savedPositions) }
        val edges = ArrayList<GraphEdge>()
        for (src in sorted) {
            for (dst in outgoing[src].orEmpty().sorted()) {
                if (dst in includedPaths) edges.add(GraphEdge(src, dst))
            }
        }

        val nodes = ArrayList<GraphNode>(sorted.size)
        val rows = ArrayList<GraphAccessibleRow>(sorted.size)
        for (path in sorted) {
            val m = docsByPath[path] ?: continue
            val outs = outgoing[path].orEmpty().filter { it in includedPaths }.sorted()
            val ins = incoming[path].orEmpty().filter { it in includedPaths }.sorted()
            val pos = saved[path] ?: (0.0 to 0.0)
            nodes.add(
                GraphNode(
                    path = path,
                    title = m.title,
                    book = m.book,
                    color = m.color,
                    tags = m.tags,
                    excerpt = m.excerpt,
                    degree = outs.size + ins.size,
                    x = pos.first,
                    y = pos.second,
                ),
            )
            rows.add(
                GraphAccessibleRow(
                    path = path,
                    title = m.title,
                    book = m.book,
                    outgoingTitles = outs.mapNotNull { docsByPath[it]?.title },
                    incomingTitles = ins.mapNotNull { docsByPath[it]?.title },
                ),
            )
        }
        return GraphSnapshot(nodes, edges, isolatedCount, rows)
    }

    private fun persistPositions(nodes: List<GraphNode>) {
        val snapshotDict = synchronized(lock) {
            for (n in nodes) savedPositions[n.path] = n.x to n.y
            if (storageFile == null) emptyMap()
            else savedPositions.mapValues { (_, p) -> listOf(p.first, p.second) }
        }
        val f = storageFile ?: return
        if (snapshotDict.isNotEmpty()) {
            runCatching {
                f.parentFile?.mkdirs()
                f.writeText(Json.write(snapshotDict), StandardCharsets.UTF_8)
            }
        }
    }
}
