package com.welape.markio.library

import com.welape.markio.text.FrontMatter
import com.welape.markio.text.HtmlPaste
import com.welape.markio.text.Link
import com.welape.markio.text.MiniDom
import com.welape.markio.text.analyze
import com.welape.markio.text.webSafe
import java.io.ByteArrayInputStream
import java.io.ByteArrayOutputStream
import java.io.File
import java.net.InetAddress
import java.net.ServerSocket
import java.net.Socket
import java.net.URI
import java.net.URLDecoder
import java.nio.charset.StandardCharsets
import java.nio.file.Files
import java.nio.file.StandardCopyOption
import java.security.SecureRandom
import java.time.Instant
import java.time.LocalDate
import java.time.LocalDateTime
import java.time.ZoneId
import java.time.ZoneOffset
import java.time.ZonedDateTime
import java.time.format.DateTimeFormatter
import java.util.Locale
import java.util.UUID
import javax.xml.parsers.SAXParserFactory
import kotlin.math.max
import kotlin.math.min
import kotlin.math.pow
import org.xml.sax.Attributes
import org.xml.sax.InputSource
import org.xml.sax.ext.DefaultHandler2

// MARK: - 网页剪藏、收件箱队列、本机回环端口服务与订阅阅读引擎

data class ClipExtraction(
    val isBlocked: Boolean = false,
    val blockMessage: String? = null,
    val normalizedUrl: String,
    val title: String = "",
    val author: String = "",
    val site: String = "",
    val published: String = "",
    val markdownBody: String = "",
    val imageUrls: List<String> = emptyList(),
    val usedFullPageFallback: Boolean = false,
)

sealed interface DuplicateClipDecision {
    data object None : DuplicateClipDecision
    data class CanReplace(val existingPath: String) : DuplicateClipDecision
    data class EditedLocallyMustSaveBeside(val existingPath: String) : DuplicateClipDecision
}

data class ClipInboxItem(
    val v: Int = 1,
    val id: String = UUID.randomUUID().toString().lowercase(Locale.ROOT),
    val at: String = "",
    val via: String,
    val url: String,
    val base: String = "",
    val title: String = "",
    val html: String = "",
    val selection: String = "",
)

class ClipInboxQueue(val directory: File) {
    private val lock = Any()

    init {
        directory.mkdirs()
    }

    fun enqueue(item: ClipInboxItem) {
        val json = Json.write(
            mapOf(
                "v" to item.v, "id" to item.id, "at" to item.at, "via" to item.via,
                "url" to item.url, "base" to item.base, "title" to item.title,
                "html" to item.html, "selection" to item.selection,
            ),
        )
        synchronized(lock) {
            directory.mkdirs()
            val tmp = File(directory, ".tmp-${item.id}.json")
            val dst = File(directory, "clip-${item.id}.json")
            tmp.writeText(json, StandardCharsets.UTF_8)
            Files.move(tmp.toPath(), dst.toPath(), StandardCopyOption.REPLACE_EXISTING, StandardCopyOption.ATOMIC_MOVE)
        }
    }

    fun pendingItems(): List<ClipInboxItem> = synchronized(lock) {
        val files = directory.listFiles()?.filter { it.name.startsWith("clip-") && it.extension == "json" }?.sortedBy { it.name }.orEmpty()
        files.mapNotNull { f ->
            val obj = runCatching { Json.read(f.readText(StandardCharsets.UTF_8)) as? Map<*, *> }.getOrNull() ?: return@mapNotNull null
            ClipInboxItem(
                v = (obj["v"] as? Number)?.toInt() ?: 1,
                id = (obj["id"] as? String).orEmpty(),
                at = (obj["at"] as? String).orEmpty(),
                via = (obj["via"] as? String).orEmpty(),
                url = (obj["url"] as? String).orEmpty(),
                base = (obj["base"] as? String).orEmpty(),
                title = (obj["title"] as? String).orEmpty(),
                html = (obj["html"] as? String).orEmpty(),
                selection = (obj["selection"] as? String).orEmpty(),
            )
        }
    }

    fun markProcessed(id: String) = synchronized(lock) {
        File(directory, "clip-$id.json").delete()
    }
}

object WebClipper {
    const val BROWSER_OPEN_MESSAGE = "这个网站要先在浏览器里打开。打开以后用分享，或者用扩展收。"
    const val MAX_IMAGES_PER_CLIP = 100
    const val MAX_SINGLE_IMAGE_BYTES = 20 * 1024 * 1024

    private val trackingParams = setOf(
        "utm_source", "utm_medium", "utm_campaign", "utm_term", "utm_content", "utm_id",
        "spm", "from", "isappinstalled", "chksm", "mpshare", "scene", "srcid",
        "sharer_shareinfo", "sharer_shareid", "share_token", "fbclid", "gclid", "_hsenc", "mkt_tok",
    )

    fun normalizeUrl(raw: String): String {
        val unescaped = raw.trim().replace("&amp;", "&")
        val uri = runCatching { URI(unescaped) }.getOrNull() ?: return unescaped
        val host = (uri.host ?: "").lowercase(Locale.ROOT)
        val path = uri.rawPath ?: ""
        val rawQuery = uri.rawQuery

        val newQuery: String? = if (host == "mp.weixin.qq.com") {
            if (path.startsWith("/s/") && path.length > 3) null
            else if (path == "/s" && rawQuery != null) {
                val keepOrder = listOf("__biz", "mid", "idx", "sn")
                val map = LinkedHashMap<String, String>()
                for (pair in rawQuery.split('&')) {
                    val kv = pair.split('=', limit = 2)
                    if (kv.size == 2 && kv[0] in keepOrder && kv[0] !in map) map[kv[0]] = kv[1]
                }
                keepOrder.mapNotNull { k -> map[k]?.let { "$k=$it" } }.joinToString("&").ifEmpty { null }
            } else rawQuery
        } else if (rawQuery != null) {
            rawQuery.split('&').filter { pair ->
                val name = pair.substringBefore('=').lowercase(Locale.ROOT)
                !name.startsWith("utm_") && !name.startsWith("sharer_") && name !in trackingParams
            }.joinToString("&").ifEmpty { null }
        } else null

        val scheme = uri.scheme ?: "https"
        val portPart = if (uri.port > 0 && uri.port != 80 && uri.port != 443) ":${uri.port}" else ""
        return "$scheme://${uri.host ?: ""}$portPart$path" + (if (newQuery.isNullOrEmpty()) "" else "?$newQuery")
    }

    fun isPrivateOrLoopbackHost(rawHost: String): Boolean {
        val host = rawHost.trim('[', ']').lowercase(Locale.ROOT)
        if (host.isEmpty() || host == "localhost" || host.endsWith(".localhost") || host.endsWith(".local") || host.endsWith(".internal")) return true
        if (host == "::1" || host == "0:0:0:0:0:0:0:1" || host.startsWith("fe80:") || host.startsWith("fc") || host.startsWith("fd")) return true
        val parts = host.split('.').mapNotNull { it.toIntOrNull() }
        if (parts.size == 4 && parts.all { it in 0..255 }) {
            val (a, b) = parts[0] to parts[1]
            if (a == 0 || a == 10 || a == 127) return true
            if (a == 169 && b == 254) return true
            if (a == 172 && b in 16..31) return true
            if (a == 192 && b == 168) return true
            if (a == 100 && b in 64..127) return true
        }
        return false
    }

    fun isWeChatAntiHotlinkPlaceholder(data: ByteArray): Boolean =
        data.size == 2090 && (data[0].toInt() and 0xFF) == 0xFF && (data[1].toInt() and 0xFF) == 0xD8 && ImageSize.of(data) == (140 to 140)

    fun extract(
        url: String,
        status: Int = 200,
        rawBytes: ByteArray? = null,
        html: String? = null,
        contentType: String? = null,
        baseUrl: String? = null,
        selectionHtml: String? = null,
    ): ClipExtraction {
        val normalized = normalizeUrl(url)
        val htmlText = html ?: rawBytes?.let { WebCharset.decode(it, contentType).first }.orEmpty()

        if (!selectionHtml.isNullOrBlank()) {
            val resolvedSel = resolveHtmlUrls(selectionHtml, url, baseUrl)
            val md = HtmlPaste.convert(resolvedSel).markdown
            val quoted = md.split('\n').joinToString("\n") { if (it.isEmpty()) ">" else "> $it" }
            return ClipExtraction(
                normalizedUrl = normalized,
                title = extractMeta(MiniDom.parse(htmlText)).let { it.ogTitle.ifEmpty { it.docTitle } }.ifEmpty { "网页摘录" },
                markdownBody = "$quoted\n\n来源：<$normalized>",
                imageUrls = collectMarkdownImages(quoted),
            )
        }

        val lowerUrl = url.lowercase(Locale.ROOT)
        if (status in setOf(401, 403, 429, 503, 521) ||
            listOf("captcha", "wappoc_appmsgcaptcha", "/login", "passport.", "/signin").any { it in lowerUrl }
        ) {
            return ClipExtraction(isBlocked = true, blockMessage = BROWSER_OPEN_MESSAGE, normalizedUrl = normalized)
        }

        val dom = MiniDom.parse(htmlText)
        val wholeText = domText(dom).trim()
        val host = (runCatching { URI(url).host }.getOrNull() ?: "").lowercase(Locale.ROOT)

        if (host == "mp.weixin.qq.com") {
            val jsContent = findFirst(dom) { it.attrs["id"] == "js_content" }
            val hasPicList = htmlText.contains("picture_page_info_list")
            if (jsContent == null && !hasPicList) {
                return ClipExtraction(isBlocked = true, blockMessage = BROWSER_OPEN_MESSAGE, normalizedUrl = normalized)
            }
            if (wholeText.length < 240 && listOf("环境异常", "参数错误", "已被发布者删除", "完成验证后即可继续访问").any { it in wholeText }) {
                return ClipExtraction(isBlocked = true, blockMessage = BROWSER_OPEN_MESSAGE, normalizedUrl = normalized)
            }
        } else if (wholeText.length < 200) {
            val gates = listOf("安全验证", "环境异常", "请完成验证", "完成验证后即可继续访问", "Just a moment", "JavaScript is not available", "请先登录")
            if (gates.any { it in wholeText } || htmlText.contains("id=\"zh-zse-ck\"")) {
                return ClipExtraction(isBlocked = true, blockMessage = BROWSER_OPEN_MESSAGE, normalizedUrl = normalized)
            }
        }

        val docBase = findFirst(dom) { it.tag == "base" && !it.attrs["href"].isNullOrEmpty() }?.attrs?.get("href") ?: baseUrl

        if (host == "mp.weixin.qq.com") return extractWeChat(dom, htmlText, url, docBase, normalized)
        if (host.endsWith("zhihu.com")) extractZhihu(dom, url, docBase, normalized)?.let { return it }
        if (host.endsWith("jianshu.com")) extractBySelector(dom, url, docBase, normalized, "简书") { it.tag == "article" }?.let { return it }
        if (host.endsWith("csdn.net")) extractBySelector(dom, url, docBase, normalized, "CSDN") { it.attrs["id"] == "content_views" }?.let { return it }
        if (host.endsWith("sspai.com")) extractBySelector(dom, url, docBase, normalized, "少数派") { hasClass(it, "wangEditor-txt") || hasClass(it, "article-body") }?.let { return it }
        if (host.endsWith("github.com")) extractBySelector(dom, url, docBase, normalized, "GitHub") { hasClass(it, "markdown-body") }?.let { return it }

        return extractWithChineseScorer(dom, url, docBase, normalized)
    }

    fun formatClippedMarkdown(clip: ClipExtraction, clippedDateIso: String, summaryLine: String? = null): String {
        val lines = ArrayList<String>()
        lines.add("---")
        if (clip.title.isNotEmpty()) lines.add("title: ${yamlEscape(clip.title)}")
        lines.add("source: ${clip.normalizedUrl}")
        if (clip.author.isNotEmpty()) lines.add("author: ${yamlEscape(clip.author)}")
        if (clip.site.isNotEmpty()) lines.add("site: ${yamlEscape(clip.site)}")
        if (clip.published.isNotEmpty()) lines.add("published: ${clip.published}")
        lines.add("clipped: $clippedDateIso")
        lines.add("---")
        lines.add("")
        if (!summaryLine.isNullOrBlank()) {
            lines.add("> ${summaryLine.trim()}")
            lines.add("")
        }
        lines.add(clip.markdownBody.trim())
        lines.add("")
        return lines.joinToString("\n")
    }

    fun checkDuplicate(
        normalizedUrl: String,
        existingDocs: List<Pair<String, String>>,
        recordedClipHashes: Map<String, String> = emptyMap(),
    ): DuplicateClipDecision {
        for ((path, md) in existingDocs) {
            val src = (analyze(md).front?.get("source") as? FrontMatter.Value.Text)?.value
            if (src != null && normalizeUrl(src) == normalizedUrl) {
                val curBodyHash = Digest.version(stripFrontMatter(md).toByteArray(StandardCharsets.UTF_8))
                val origHash = recordedClipHashes[path]
                return if (origHash != null && origHash != curBodyHash) DuplicateClipDecision.EditedLocallyMustSaveBeside(path)
                else DuplicateClipDecision.CanReplace(path)
            }
        }
        return DuplicateClipDecision.None
    }

    private fun stripFrontMatter(md: String): String {
        val lines = md.replace("\r\n", "\n").split('\n')
        if (lines.firstOrNull() == "---") {
            val end = lines.drop(1).indexOf("---")
            if (end >= 0) return lines.subList(end + 2, lines.size).joinToString("\n").trim()
        }
        return md.trim()
    }

    private fun yamlEscape(v: String): String =
        if (':' in v || '#' in v || '"' in v || v.startsWith('[') || v.startsWith('{')) "\"" + v.replace("\\", "\\\\").replace("\"", "\\\"") + "\"" else v

    private fun extractWeChat(dom: MiniDom.Element, rawHtml: String, pageUrl: String, docBase: String?, normalizedUrl: String): ClipExtraction {
        val meta = extractMeta(dom)
        val actTitle = findFirst(dom) { it.attrs["id"] == "activity-name" }?.let(::domText)?.trim().orEmpty()
        val title = actTitle.ifEmpty { meta.ogTitle.ifEmpty { meta.docTitle.ifEmpty { "微信文章" } } }
        val jsAuthor = findFirst(dom) { it.attrs["id"] == "js_author_name" }?.let(::domText)?.trim().orEmpty()
        val author = jsAuthor.ifEmpty { meta.author }
        val site = findFirst(dom) { it.attrs["id"] == "js_name" }?.let(::domText)?.trim().orEmpty()
        val published = extractWeChatPublishDate(rawHtml) ?: meta.published

        var bodyMd = ""
        val jsContent = findFirst(dom) { it.attrs["id"] == "js_content" }
        if (jsContent != null) {
            val cleaned = transformWeChatNode(jsContent)
            val resolved = resolveHtmlUrls(serializeElement(cleaned), pageUrl, docBase)
            bodyMd = HtmlPaste.convert(resolved, keepVisibilityHidden = true).markdown
        }
        if (bodyMd.isEmpty() && rawHtml.contains("picture_page_info_list")) {
            val urls = Regex("""cdn_url\s*:\s*['"]([^'"]+)['"]""").findAll(rawHtml).map { upgradeWeChatImg(it.groupValues[1].replace("\\x26amp;", "&").replace("&amp;", "&")) }.distinct().toList()
            bodyMd = urls.joinToString("\n\n") { "![]($it)" }
        }
        bodyMd = stripDuplicateLeadingH1(bodyMd, title)
        return ClipExtraction(normalizedUrl = normalizedUrl, title = title, author = author, site = site, published = published, markdownBody = bodyMd, imageUrls = collectMarkdownImages(bodyMd))
    }

    private fun transformWeChatNode(el: MiniDom.Element): MiniDom.Element {
        val attrs = LinkedHashMap(el.attrs)
        if (attrs["id"] == "js_content") {
            attrs["style"] = attrs["style"].orEmpty().replace("visibility: hidden", "").replace("visibility:hidden", "")
        }
        if (el.tag == "img") {
            for (k in listOf("data-src", "src")) {
                val v = attrs[k]
                if (v != null && "mmbiz.qpic.cn/" in v) attrs[k] = upgradeWeChatImg(v)
            }
        }
        val children = ArrayList<MiniDom.Node>()
        for (c in el.children) when (c) {
            is MiniDom.Node.Text -> children.add(c)
            is MiniDom.Node.Elem -> {
                if (hasClass(c.el, "code-snippet__line-index")) continue
                children.add(MiniDom.Node.Elem(transformWeChatNode(c.el)))
            }
        }
        return MiniDom.Element(el.tag, attrs, children)
    }

    private fun upgradeWeChatImg(url: String): String = when {
        "/640?" in url -> url.replaceFirst("/640?", "/0?")
        url.endsWith("/640") -> url.dropLast(4) + "/0"
        else -> url
    }

    private fun extractWeChatPublishDate(html: String): String? {
        for (marker in listOf("var ct = \"", "var ct=\"", "ori_create_time: '", "ori_create_time:'")) {
            val idx = html.indexOf(marker)
            if (idx >= 0) {
                val digits = html.substring(idx + marker.length).takeWhile { it.isDigit() }
                val sec = digits.toLongOrNull()
                if (sec != null && sec > 1_000_000_000L) {
                    val zdt = Instant.ofEpochSecond(sec).atZone(ZoneId.of("Asia/Shanghai"))
                    return String.format(Locale.ROOT, "%04d-%02d-%02d", zdt.year, zdt.monthValue, zdt.dayOfMonth)
                }
            }
        }
        return null
    }

    private fun extractZhihu(dom: MiniDom.Element, pageUrl: String, docBase: String?, normalizedUrl: String): ClipExtraction? {
        val rich = findFirst(dom) { hasClass(it, "RichText") } ?: return null
        val meta = extractMeta(dom)
        val title = meta.ogTitle.ifEmpty { stripSiteSuffix(meta.docTitle) ?: "知乎文章" }
        fun cleanZh(el: MiniDom.Element): MiniDom.Element {
            val attrs = LinkedHashMap(el.attrs)
            if (el.tag == "a" && attrs["href"]?.contains("link.zhihu.com") == true) {
                val q = runCatching { URI(attrs["href"]!!).rawQuery }.getOrNull().orEmpty()
                for (pair in q.split('&')) {
                    val kv = pair.split('=', limit = 2)
                    if (kv.size == 2 && kv[0] == "target") {
                        attrs["href"] = URLDecoder.decode(kv[1], StandardCharsets.UTF_8)
                    }
                }
            }
            val kids = el.children.mapNotNull { c ->
                when (c) {
                    is MiniDom.Node.Text -> c
                    is MiniDom.Node.Elem -> {
                        if (c.el.tag == "noscript") null
                        else if (c.el.tag == "a" && c.el.attrs["data-draft-type"] == "mcn-link-card") null
                        else MiniDom.Node.Elem(cleanZh(c.el))
                    }
                }
            }
            return MiniDom.Element(el.tag, attrs, kids)
        }
        val resolved = resolveHtmlUrls(serializeElement(cleanZh(rich)), pageUrl, docBase)
        val md = stripDuplicateLeadingH1(HtmlPaste.convert(resolved).markdown, title)
        return ClipExtraction(normalizedUrl = normalizedUrl, title = title, author = meta.author, site = "知乎", published = meta.published, markdownBody = md, imageUrls = collectMarkdownImages(md))
    }

    private fun extractBySelector(
        dom: MiniDom.Element, pageUrl: String, docBase: String?, normalizedUrl: String, siteFallback: String, match: (MiniDom.Element) -> Boolean,
    ): ClipExtraction? {
        val target = findFirst(dom, match) ?: return null
        val meta = extractMeta(dom)
        val title = meta.ogTitle.ifEmpty { stripSiteSuffix(meta.docTitle) ?: siteFallback }
        val resolved = resolveHtmlUrls(serializeElement(pruneNoise(target)), pageUrl, docBase)
        val md = stripDuplicateLeadingH1(HtmlPaste.convert(resolved).markdown, title)
        if (md.isEmpty()) return null
        return ClipExtraction(normalizedUrl = normalizedUrl, title = title, author = meta.author, site = meta.siteName.ifEmpty { siteFallback }, published = meta.published, markdownBody = md, imageUrls = collectMarkdownImages(md))
    }

    private val dropTags = setOf("script", "style", "template", "nav", "footer", "aside", "form", "button", "select", "textarea", "dialog")
    private val dropRoles = setOf("menu", "menubar", "complementary", "navigation", "alert", "alertdialog", "dialog")
    private val negativeTokens = listOf("-ad-", "banner", "breadcrumbs", "combx", "comment", "community", "disqus", "footer", "gdpr", "header", "menu", "related", "remark", "replies", "rss", "sidebar", "social", "sponsor", "pagination", "pager", "popup", "recommend", "hot-tags")
    private val positiveTokens = listOf("article", "body", "column", "content", "entry", "main", "mathjax", "post", "text", "prose")

    private fun pruneNoise(el: MiniDom.Element): MiniDom.Element {
        val out = ArrayList<MiniDom.Node>()
        for ((idx, child) in el.children.withIndex()) when (child) {
            is MiniDom.Node.Text -> out.add(child)
            is MiniDom.Node.Elem -> {
                val sub = child.el
                if (sub.tag in dropTags) continue
                if (sub.attrs["role"]?.lowercase(Locale.ROOT) in dropRoles) continue
                if ("hidden" in sub.attrs) continue
                if (sub.attrs["style"]?.lowercase(Locale.ROOT)?.replace(" ", "")?.contains("display:none") == true) continue
                if (sub.tag == "noscript") {
                    val adjImg = listOf(idx - 1, idx + 1).any { j ->
                        val sib = el.children.getOrNull(j)
                        sib is MiniDom.Node.Elem && (sib.el.tag == "img" || findFirst(sib.el) { it.tag == "img" } != null)
                    }
                    if (!adjImg) findFirst(sub) { it.tag == "img" }?.let { out.add(MiniDom.Node.Elem(it)) }
                    continue
                }
                val ident = ((sub.attrs["class"] ?: "") + " " + (sub.attrs["id"] ?: "")).lowercase(Locale.ROOT)
                if (sub.tag != "body" && sub.tag != "a" && negativeTokens.any { it in ident } && positiveTokens.none { it in ident }) continue
                out.add(MiniDom.Node.Elem(pruneNoise(sub)))
            }
        }
        return MiniDom.Element(el.tag, el.attrs, out)
    }

    private fun extractWithChineseScorer(dom: MiniDom.Element, pageUrl: String, docBase: String?, normalizedUrl: String): ClipExtraction {
        val meta = extractMeta(dom)
        val title = meta.ogTitle.ifEmpty { stripSiteSuffix(meta.docTitle) ?: "网页剪藏" }
        val bodyRoot = findFirst(dom) { it.tag == "body" } ?: dom
        val cleanedRoot = pruneNoise(bodyRoot)
        val totalChars = countMeaningfulChars(domText(cleanedRoot))

        val semantic = collectAll(cleanedRoot) { it.tag == "article" || it.attrs["itemprop"] == "articleBody" || it.tag == "main" || it.attrs["role"] == "main" }
        if (semantic.size == 1 && countMeaningfulChars(domText(semantic[0])) >= 200) {
            val md = stripDuplicateLeadingH1(HtmlPaste.convert(resolveHtmlUrls(serializeElement(semantic[0]), pageUrl, docBase)).markdown, title)
            return ClipExtraction(normalizedUrl = normalizedUrl, title = title, author = meta.author, site = meta.siteName, published = meta.published, markdownBody = md, imageUrls = collectMarkdownImages(md))
        }

        val chosen = pickHighestScoringContainer(cleanedRoot) ?: cleanedRoot
        val extractedChars = countMeaningfulChars(domText(chosen))
        val fallback = extractedChars < 200 && totalChars > extractedChars * 3
        val finalEl = if (fallback) cleanedRoot else chosen
        val md = stripDuplicateLeadingH1(HtmlPaste.convert(resolveHtmlUrls(serializeElement(finalEl), pageUrl, docBase)).markdown, title)
        return ClipExtraction(normalizedUrl = normalizedUrl, title = title, author = meta.author, site = meta.siteName, published = meta.published, markdownBody = md, imageUrls = collectMarkdownImages(md), usedFullPageFallback = fallback)
    }

    private fun pickHighestScoringContainer(root: MiniDom.Element): MiniDom.Element? {
        val byPath = HashMap<List<Int>, MiniDom.Element>()
        val scores = HashMap<List<Int>, Double>()
        val punctSet = setOf('，', '、', '。', ',', ';', '；', '：', '！', '？')
        val blockTags = setOf("p", "div", "section", "pre", "table", "ul", "ol", "blockquote")

        fun classWeight(el: MiniDom.Element): Double {
            var w = 0.0
            for (s in listOfNotNull(el.attrs["class"], el.attrs["id"]).map { it.lowercase(Locale.ROOT) }) {
                if (positiveTokens.any { it in s }) w += 25.0
                if (negativeTokens.any { it in s }) w -= 25.0
            }
            when (el.tag) {
                "div", "article", "section" -> w += 5.0
                "pre", "td", "blockquote" -> w += 3.0
                "address", "ol", "ul", "dl", "dd", "dt", "li", "form" -> w -= 3.0
                "h1", "h2", "h3", "h4", "h5", "h6", "th" -> w -= 5.0
            }
            return w
        }

        fun walk(el: MiniDom.Element, path: List<Int>) {
            byPath[path] = el
            val hasBlockChild = el.children.any { it is MiniDom.Node.Elem && it.el.tag in blockTags }
            val scorable = el.tag in setOf("p", "pre", "td", "blockquote", "li") || ((el.tag == "div" || el.tag == "section") && !hasBlockChild)
            if (scorable) {
                val txt = domText(el).trim()
                val han = txt.count { it.code in 0x4E00..0x9FFF || it.code in 0x3400..0x4DBF }
                val latin = txt.count { it.code < 128 && it.isLetter() }
                if (han >= 12 || latin >= 25) {
                    val puncts = txt.count { it in punctSet }
                    val pts = 1.0 + puncts + min(((han + latin / 2) / 50).toDouble(), 3.0)
                    var anc = path
                    for (lv in 0..5) {
                        if (anc.isEmpty()) break
                        anc = anc.dropLast(1)
                        if (anc !in scores) byPath[anc]?.let { scores[anc] = classWeight(it) }
                        val factor = if (lv == 0) 1.0 else if (lv == 1) 0.5 else 1.0 / ((lv + 1) * 3.0)
                        scores[anc] = (scores[anc] ?: 0.0) + pts * factor
                    }
                }
            }
            for ((idx, c) in el.children.withIndex()) if (c is MiniDom.Node.Elem) walk(c.el, path + idx)
        }
        walk(root, emptyList())
        if (scores.isEmpty()) return null

        fun linkDensity(el: MiniDom.Element): Double {
            val total = max(1, domText(el).trim().length)
            val linkChars = collectAll(el) { it.tag == "a" }.sumOf { a ->
                val w = if (a.attrs["href"]?.startsWith("#") == true) 0.3 else 1.0
                domText(a).length * w
            }
            return min(0.95, linkChars / total)
        }

        val bestEntry = scores.entries.maxByOrNull { (p, sc) -> sc * (1.0 - linkDensity(byPath[p]!!)) } ?: return null
        return byPath[bestEntry.key]
    }

    private fun countMeaningfulChars(s: String): Int = s.sumOf {
        when {
            it.isWhitespace() -> 0
            it.code in 0x4E00..0x9FFF -> 2
            else -> 1
        } as Int
    }

    private data class PageMeta(var docTitle: String = "", var ogTitle: String = "", var author: String = "", var siteName: String = "", var published: String = "")

    private fun extractMeta(dom: MiniDom.Element): PageMeta {
        val m = PageMeta()
        findFirst(dom) { it.tag == "title" }?.let { m.docTitle = domText(it).trim() }
        for (el in collectAll(dom) { it.tag == "meta" }) {
            val k = (el.attrs["property"] ?: el.attrs["name"]).orEmpty().lowercase(Locale.ROOT)
            val v = el.attrs["content"].orEmpty().trim()
            if (v.isEmpty()) continue
            when (k) {
                "og:title", "twitter:title" -> if (m.ogTitle.isEmpty()) m.ogTitle = v
                "author", "article:author", "dc.creator" -> if (m.author.isEmpty()) m.author = v
                "og:site_name" -> if (v != "微信公众平台" && m.siteName.isEmpty()) m.siteName = v
                "article:published_time", "bytedance:published_time", "pubdate", "dc.date" -> if (m.published.isEmpty()) m.published = v.take(10)
            }
        }
        return m
    }

    private fun stripSiteSuffix(raw: String): String? {
        val s = raw.trim()
        if (s.isEmpty()) return null
        for (sep in listOf(" - ", " – ", " — ", " | ", "_")) {
            val idx = s.lastIndexOf(sep)
            if (idx >= 2) return s.substring(0, idx).trim()
        }
        return s
    }

    internal fun resolveRelativeUrl(raw: String, pageUrl: String, explicitBase: String? = null): String {
        val t = raw.trim()
        val low = t.lowercase(Locale.ROOT)
        if (t.isEmpty() || t.startsWith("#") || low.startsWith("data:") || low.startsWith("mailto:") || low.startsWith("javascript:")) return t
        if (low.startsWith("http://") || low.startsWith("https://")) return t
        val pageUri = runCatching { URI(pageUrl) }.getOrNull()
        if (t.startsWith("//")) return "${pageUri?.scheme ?: "https"}:$t"
        val baseUri = if (!explicitBase.isNullOrEmpty()) {
            runCatching {
                val b = URI(explicitBase)
                if (b.isAbsolute) b else pageUri?.resolve(b)
            }.getOrNull() ?: pageUri
        } else pageUri
        return runCatching { baseUri?.resolve(t)?.toString() }.getOrNull() ?: t
    }

    private fun resolveHtmlUrls(html: String, pageUrl: String, explicitBase: String?): String {
        fun walk(el: MiniDom.Element): MiniDom.Element {
            val attrs = LinkedHashMap(el.attrs)
            if (el.tag == "a" && !attrs["href"].isNullOrEmpty()) {
                val h = attrs["href"]!!
                if (h.startsWith("#")) attrs.remove("href") else attrs["href"] = resolveRelativeUrl(h, pageUrl, explicitBase)
            }
            if (el.tag == "img") {
                for (a in listOf("data-current-src", "currentsrc", "data-original", "data-original-src", "data-actualsrc", "data-src", "data-lazy-src", "src")) {
                    val v = attrs[a]
                    if (!v.isNullOrEmpty() && !v.lowercase(Locale.ROOT).startsWith("data:")) {
                        attrs[a] = resolveRelativeUrl(v, pageUrl, explicitBase)
                    }
                }
            }
            val kids = el.children.map {
                when (it) { is MiniDom.Node.Text -> it; is MiniDom.Node.Elem -> MiniDom.Node.Elem(walk(it.el)) }
            }
            return MiniDom.Element(el.tag, attrs, kids)
        }
        return serializeChildren(walk(MiniDom.parse(html)).children)
    }

    private fun stripDuplicateLeadingH1(md: String, title: String): String {
        val t = md.trim()
        if (title.isEmpty()) return t
        val lines = t.split('\n')
        if (lines.firstOrNull()?.startsWith("# ") == true && lines.first().drop(2).trim() == title) {
            return lines.drop(1).joinToString("\n").trim()
        }
        return t
    }

    private fun collectMarkdownImages(md: String): List<String> =
        analyze(md).links.filter { it.kind == Link.Kind.IMAGE && it.isExternal }.map { it.target }.distinct().take(MAX_IMAGES_PER_CLIP)

    internal fun hasClass(el: MiniDom.Element, token: String): Boolean =
        el.attrs["class"]?.lowercase(Locale.ROOT)?.split(Regex("\\s+"))?.contains(token.lowercase(Locale.ROOT)) == true

    internal fun findFirst(root: MiniDom.Element, predicate: (MiniDom.Element) -> Boolean): MiniDom.Element? {
        if (predicate(root)) return root
        for (c in root.children) if (c is MiniDom.Node.Elem) findFirst(c.el, predicate)?.let { return it }
        return null
    }

    internal fun collectAll(root: MiniDom.Element, predicate: (MiniDom.Element) -> Boolean): List<MiniDom.Element> {
        val list = ArrayList<MiniDom.Element>()
        fun visit(el: MiniDom.Element) {
            if (predicate(el)) list.add(el)
            for (c in el.children) if (c is MiniDom.Node.Elem) visit(c.el)
        }
        visit(root)
        return list
    }

    internal fun domText(el: MiniDom.Element): String = buildString {
        for (c in el.children) when (c) { is MiniDom.Node.Text -> append(c.text); is MiniDom.Node.Elem -> append(domText(c.el)) }
    }

    private val voidTags = setOf("area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "param", "source", "track", "wbr")

    internal fun serializeElement(el: MiniDom.Element): String {
        if (el.tag == "root") return serializeChildren(el.children)
        val attrs = el.attrs.keys.sorted().joinToString("") { " $it=\"${el.attrs[it].orEmpty().webSafe}\"" }
        return if (el.tag in voidTags) "<${el.tag}$attrs/>" else "<${el.tag}$attrs>${serializeChildren(el.children)}</${el.tag}>"
    }

    internal fun serializeChildren(nodes: List<MiniDom.Node>): String = buildString {
        for (n in nodes) when (n) { is MiniDom.Node.Text -> append(n.text.webSafe); is MiniDom.Node.Elem -> append(serializeElement(n.el)) }
    }
}

// MARK: - 本机剪藏回环端口服务（默认关，只听 `127.0.0.1` 的 `27182..27186`，六位码配对，只写不读）

data class PairedClipExtension(val id: String, val extensionName: String, val tokenHash: String, val pairedAt: Instant = Instant.now())

data class PendingClipPairSession(val pairId: String, val code: String, val extensionName: String, var approved: Boolean, val expiresAt: Instant)

class ClipLoopbackServer(
    private val stateFile: File? = null,
    private val onPairRequested: ((PendingClipPairSession) -> Unit)? = null,
    private val onSaveClip: (ClipInboxItem) -> String,
) {
    companion object {
        val CANDIDATE_PORTS = listOf(27182, 27183, 27184, 27185, 27186)
        const val MAX_PAYLOAD_BYTES = 20 * 1024 * 1024
    }

    private val lock = Any()
    private val rng = SecureRandom()
    private var serverSocket: ServerSocket? = null
    private var boundPort = 0
    private val pendingPairs = HashMap<String, PendingClipPairSession>()
    private val pairedExtensions = ArrayList<PairedClipExtension>()

    init {
        val sf = stateFile
        if (sf != null && sf.isFile) {
            val arr = runCatching { Json.read(sf.readText(StandardCharsets.UTF_8)) as? List<*> }.getOrNull().orEmpty()
            for (it in arr) {
                val m = it as? Map<*, *> ?: continue
                pairedExtensions.add(
                    PairedClipExtension(
                        id = m["id"] as? String ?: continue,
                        extensionName = m["extensionName"] as? String ?: "Browser",
                        tokenHash = m["tokenHash"] as? String ?: continue,
                    ),
                )
            }
        }
    }

    val isRunning: Boolean get() = synchronized(lock) { serverSocket != null }
    val port: Int get() = synchronized(lock) { boundPort }
    val pairedList: List<PairedClipExtension> get() = synchronized(lock) { pairedExtensions.toList() }

    fun start(preferredPorts: List<Int> = CANDIDATE_PORTS): Int {
        synchronized(lock) { serverSocket?.let { return boundPort } }
        var sock: ServerSocket? = null
        val loopback = InetAddress.getByName("127.0.0.1")
        for (p in preferredPorts) {
            val candidate = runCatching { ServerSocket(p, 16, loopback) }.getOrNull()
            if (candidate != null) { sock = candidate; break }
        }
        val bound = sock ?: throw ImportTrouble.Corrupted("本机剪藏端口（27182–27186）均被占用")
        val actualPort = bound.localPort
        synchronized(lock) {
            serverSocket = bound
            boundPort = actualPort
        }
        Thread({
            while (!bound.isClosed) {
                val client = runCatching { bound.accept() }.getOrNull() ?: break
                handleSocket(client)
            }
        }, "markio-clip-loopback").apply { isDaemon = true; start() }
        return actualPort
    }

    fun stop() {
        val sock = synchronized(lock) {
            val old = serverSocket
            serverSocket = null
            boundPort = 0
            old
        }
        runCatching { sock?.close() }
    }

    fun approvePairing(pairId: String) = synchronized(lock) {
        pendingPairs[pairId]?.approved = true
    }

    fun revokePairedExtension(id: String) = synchronized(lock) {
        pairedExtensions.removeAll { it.id == id }
        persistPairedLocked()
    }

    fun handleHttpRequest(
        method: String,
        path: String,
        headers: Map<String, String>,
        body: ByteArray,
        activePort: Int? = null,
    ): Triple<Int, Map<String, String>, ByteArray> {
        val portToCheck = activePort ?: synchronized(lock) { boundPort }
        val hostHeader = headers["host"].orEmpty().trim()
        if (hostHeader != "127.0.0.1:$portToCheck") {
            return jsonReply(403, mapOf("error" to "Host 头不合法，拒绝访问"))
        }
        val origin = headers["origin"].orEmpty().trim()
        val allowedOrigin = origin.startsWith("chrome-extension://") || origin.startsWith("moz-extension://")

        if (method == "OPTIONS") {
            if (!allowedOrigin) return jsonReply(403, mapOf("error" to "Origin 不受信任"))
            return Triple(
                204,
                mapOf(
                    "Access-Control-Allow-Origin" to origin,
                    "Access-Control-Allow-Methods" to "GET, POST, OPTIONS",
                    "Access-Control-Allow-Headers" to "Authorization, Content-Type",
                ),
                ByteArray(0),
            )
        }
        val extra = if (allowedOrigin) mapOf("Access-Control-Allow-Origin" to origin) else emptyMap()

        if (method == "GET" && path == "/clip/health") {
            val hasPaired = synchronized(lock) { pairedExtensions.isNotEmpty() }
            return jsonReply(200, mapOf("app" to "markio", "protocol" to 1, "paired" to hasPaired), extra)
        }

        if (!allowedOrigin) return jsonReply(403, mapOf("error" to "只允许浏览器剪藏扩展访问"), extra)
        if (method != "POST" || !headers["content-type"].orEmpty().lowercase(Locale.ROOT).startsWith("application/json")) {
            return jsonReply(415, mapOf("error" to "请求格式须为 application/json"), extra)
        }
        if (body.size > MAX_PAYLOAD_BYTES) return jsonReply(413, mapOf("error" to "剪藏内容超过 20 MB 上限"), extra)

        val payload = Json.read(String(body, StandardCharsets.UTF_8)) as? Map<*, *>

        if (path == "/clip/pair/start") {
            val extName = (payload?.get("extension") as? String)?.trim().orEmpty().ifEmpty { "Markio Web Clipper" }
            val pairId = UUID.randomUUID().toString().lowercase(Locale.ROOT)
            val code = String.format(Locale.ROOT, "%06d", rng.nextInt(1_000_000))
            val session = PendingClipPairSession(pairId, code, extName, false, Instant.now().plusSeconds(120))
            synchronized(lock) { pendingPairs[pairId] = session }
            onPairRequested?.invoke(session)
            return jsonReply(200, mapOf("pairId" to pairId, "code" to code), extra)
        }

        if (path == "/clip/pair/confirm") {
            val pairId = payload?.get("pairId") as? String ?: return jsonReply(400, mapOf("error" to "缺少 pairId"), extra)
            val now = Instant.now()
            val session: PendingClipPairSession?
            val statusFlag: Int
            synchronized(lock) {
                val s = pendingPairs[pairId]
                when {
                    s == null || s.expiresAt.isBefore(now) -> { pendingPairs.remove(pairId); session = null; statusFlag = -1 }
                    !s.approved -> { session = null; statusFlag = 0 }
                    else -> { pendingPairs.remove(pairId); session = s; statusFlag = 1 }
                }
            }
            if (statusFlag < 0) return jsonReply(410, mapOf("error" to "配对已过期"), extra)
            if (statusFlag == 0) return jsonReply(202, mapOf("status" to "pending"), extra)
            val tokenBytes = ByteArray(32).also { rng.nextBytes(it) }
            val token = Digest.hex(tokenBytes)
            val tokenHash = Digest.version(token.toByteArray(StandardCharsets.UTF_8))
            synchronized(lock) {
                pairedExtensions.add(PairedClipExtension(UUID.randomUUID().toString().lowercase(Locale.ROOT), session!!.extensionName, tokenHash))
                persistPairedLocked()
            }
            return jsonReply(200, mapOf("status" to "approved", "token" to token), extra)
        }

        if (path == "/clip/save") {
            val auth = headers["authorization"].orEmpty()
            if (!auth.startsWith("Bearer ")) return jsonReply(401, mapOf("error" to "未配对或缺少口令"), extra)
            val tokenHash = Digest.version(auth.removePrefix("Bearer ").trim().toByteArray(StandardCharsets.UTF_8))
            val valid = synchronized(lock) { pairedExtensions.any { it.tokenHash == tokenHash } }
            if (!valid) return jsonReply(401, mapOf("error" to "配对口令无效或已撤销"), extra)
            val url = (payload?.get("url") as? String).orEmpty()
            if (url.isEmpty()) return jsonReply(400, mapOf("error" to "缺少网页网址"), extra)
            val item = ClipInboxItem(
                via = "extension", url = url, base = (payload?.get("base") as? String) ?: url,
                title = (payload?.get("title") as? String).orEmpty(),
                html = (payload?.get("html") as? String).orEmpty(),
                selection = (payload?.get("selection") as? String).orEmpty(),
            )
            return runCatching { onSaveClip(item) }.fold(
                onSuccess = { jsonReply(200, mapOf("ok" to true, "path" to it), extra) },
                onFailure = { jsonReply(422, mapOf("error" to (it.message ?: "保存失败")), extra) },
            )
        }
        return jsonReply(404, mapOf("error" to "未知接口"), extra)
    }

    private fun persistPairedLocked() {
        val f = stateFile ?: return
        val list = pairedExtensions.map { mapOf("id" to it.id, "extensionName" to it.extensionName, "tokenHash" to it.tokenHash) }
        runCatching { f.parentFile?.mkdirs(); f.writeText(Json.write(list), StandardCharsets.UTF_8) }
    }

    private fun jsonReply(status: Int, map: Map<String, Any?>, extra: Map<String, String> = emptyMap()): Triple<Int, Map<String, String>, ByteArray> {
        val hdrs = LinkedHashMap(extra)
        hdrs["Content-Type"] = "application/json; charset=utf-8"
        return Triple(status, hdrs, Json.write(map).toByteArray(StandardCharsets.UTF_8))
    }

    private fun handleSocket(sock: Socket) {
        sock.use { s ->
            s.soTimeout = 10_000
            val ins = s.getInputStream()
            val buf = ByteArrayOutputStream()
            val tmp = ByteArray(16_384)
            var headerEnd = -1
            var expectedLen = 0
            while (buf.size() <= MAX_PAYLOAD_BYTES + 65_536) {
                val n = ins.read(tmp)
                if (n <= 0) break
                buf.write(tmp, 0, n)
                if (headerEnd < 0) {
                    val str = String(buf.toByteArray(), StandardCharsets.ISO_8859_1)
                    val sep = str.indexOf("\r\n\r\n")
                    if (sep >= 0) {
                        headerEnd = sep + 4
                        for (line in str.substring(0, sep).split("\r\n").drop(1)) {
                            val kv = line.split(':', limit = 2)
                            if (kv.size == 2 && kv[0].trim().equals("content-length", ignoreCase = true)) {
                                expectedLen = kv[1].trim().toIntOrNull() ?: 0
                            }
                        }
                    }
                }
                if (headerEnd >= 0 && buf.size() - headerEnd >= expectedLen) break
            }
            if (headerEnd < 0) return
            val allBytes = buf.toByteArray()
            val headLines = String(allBytes, 0, headerEnd - 4, StandardCharsets.UTF_8).split("\r\n")
            val reqParts = headLines.firstOrNull()?.split(' ') ?: return
            if (reqParts.size < 2) return
            val headers = HashMap<String, String>()
            for (line in headLines.drop(1)) {
                val kv = line.split(':', limit = 2)
                if (kv.size == 2) headers[kv[0].trim().lowercase(Locale.ROOT)] = kv[1].trim()
            }
            val body = allBytes.copyOfRange(headerEnd, min(allBytes.size, headerEnd + expectedLen))
            val (st, hdrs, outBody) = handleHttpRequest(reqParts[0], reqParts[1].substringBefore('?'), headers, body)
            val sb = StringBuilder("HTTP/1.1 $st OK\r\nConnection: close\r\nContent-Length: ${outBody.size}\r\n")
            for ((k, v) in hdrs) sb.append("$k: $v\r\n")
            sb.append("\r\n")
            val outs = s.getOutputStream()
            outs.write(sb.toString().toByteArray(StandardCharsets.UTF_8))
            outs.write(outBody)
            outs.flush()
        }
    }
}

// MARK: - 订阅解析（RSS 2.0 / RSS 1.0 RDF / Atom 1.0 / JSON Feed 1.1 / OPML 2.0 / 自动发现 / 30 天清理）

data class FeedItem(
    val id: String,
    val feedUrl: String,
    var title: String,
    val url: String,
    val author: String = "",
    val publishedAt: Instant = Instant.now(),
    var contentHtml: String = "",
    var markdown: String = "",
    var isRead: Boolean = false,
    var readAt: Instant? = null,
    var isStarred: Boolean = false,
)

data class ParsedFeed(val title: String, val siteUrl: String, val ttlMinutes: Int? = null, val items: List<FeedItem>)

data class FeedSubscription(
    var title: String,
    val feedUrl: String,
    var siteUrl: String = "",
    var group: String = "",
    var etag: String? = null,
    var lastModified: String? = null,
    var lastBodyHash: String? = null,
    var nextFetchAt: Instant = Instant.EPOCH,
    var consecutiveFailures: Int = 0,
    var isGone: Boolean = false,
    var lastError: String? = null,
)

object FeedEngine {
    val COMMON_FEED_PATHS = listOf("/feed", "/rss", "/atom.xml", "/index.xml", "/feed.xml", "/feed.json")

    fun parseFeed(data: ByteArray, baseUrl: String, httpContentType: String? = null): ParsedFeed =
        parseFeed(WebCharset.decode(data, httpContentType).first, baseUrl)

    fun parseFeed(raw: String, baseUrl: String): ParsedFeed {
        val trimmed = raw.trim()
        if (trimmed.isEmpty()) throw ImportTrouble.Corrupted("订阅内容为空")
        if (trimmed.startsWith("{")) return parseJsonFeed(trimmed, baseUrl)
        val firstLt = trimmed.indexOf('<')
        if (firstLt < 0) throw ImportTrouble.Corrupted("不是有效的订阅格式")
        val withoutDecl = stripXmlDeclaration(trimmed.substring(firstLt))
        return runCatching { parseXmlFeedOnce(withoutDecl, baseUrl) }.getOrElse {
            parseXmlFeedOnce(repairDirtyXml(withoutDecl), baseUrl)
        }
    }

    fun parseOpml(raw: String): List<FeedSubscription> {
        val cleaned = repairDirtyXml(stripXmlDeclaration(raw))
        val factory = secureSaxFactory(namespaceAware = false)
        val subs = ArrayList<FeedSubscription>()
        val groupStack = ArrayList<Pair<Int, String>>()
        var depth = 0

        factory.newSAXParser().parse(InputSource(ByteArrayInputStream(cleaned.toByteArray(StandardCharsets.UTF_8))), object : DefaultHandler2() {
            override fun startElement(uri: String?, localName: String?, qName: String?, attributes: Attributes) {
                depth++
                val tag = (qName ?: localName ?: "").lowercase(Locale.ROOT)
                if (!tag.endsWith("outline")) return
                val map = HashMap<String, String>()
                for (i in 0 until attributes.length) map[(attributes.getQName(i) ?: "").lowercase(Locale.ROOT)] = attributes.getValue(i)
                val title = (map["title"] ?: map["text"]).orEmpty().trim()
                val xmlUrl = map["xmlurl"]?.trim().orEmpty()
                if (xmlUrl.isNotEmpty()) {
                    val group = groupStack.lastOrNull()?.second ?: map["category"]?.trim('/', ' ').orEmpty()
                    subs.add(FeedSubscription(title.ifEmpty { xmlUrl }, xmlUrl, map["htmlurl"]?.trim().orEmpty(), group))
                } else if (title.isNotEmpty()) {
                    groupStack.add(depth to title)
                }
            }

            override fun endElement(uri: String?, localName: String?, qName: String?) {
                if (groupStack.lastOrNull()?.first == depth) groupStack.removeAt(groupStack.lastIndex)
                depth--
            }
        })
        return subs.distinctBy { it.feedUrl }
    }

    fun exportOpml(title: String = "Markio 订阅", subscriptions: List<FeedSubscription>): String {
        val byGroup = subscriptions.groupBy { it.group }
        val sb = StringBuilder("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<opml version=\"2.0\"><head><title>${title.webSafe}</title></head><body>\n")
        for ((g, list) in byGroup) {
            if (g.isEmpty()) {
                for (s in list) sb.append("  <outline type=\"rss\" text=\"${s.title.webSafe}\" title=\"${s.title.webSafe}\" xmlUrl=\"${s.feedUrl.webSafe}\"${if (s.siteUrl.isEmpty()) "" else " htmlUrl=\"${s.siteUrl.webSafe}\""}/>\n")
            } else {
                sb.append("  <outline text=\"${g.webSafe}\" title=\"${g.webSafe}\">\n")
                for (s in list) sb.append("    <outline type=\"rss\" text=\"${s.title.webSafe}\" title=\"${s.title.webSafe}\" xmlUrl=\"${s.feedUrl.webSafe}\"${if (s.siteUrl.isEmpty()) "" else " htmlUrl=\"${s.siteUrl.webSafe}\""}/>\n")
                sb.append("  </outline>\n")
            }
        }
        sb.append("</body></opml>\n")
        return sb.toString()
    }

    data class DiscoveredFeed(val title: String, val url: String)

    fun discoverFeedUrls(inHtml: String, pageUrl: String): List<DiscoveredFeed> {
        val dom = MiniDom.parse(inHtml)
        val baseHref = WebClipper.findFirst(dom) { it.tag == "base" && !it.attrs["href"].isNullOrEmpty() }?.attrs?.get("href")
        val mimes = setOf("application/rss+xml", "application/atom+xml", "application/feed+json", "application/json")
        val found = ArrayList<DiscoveredFeed>()
        for (link in WebClipper.collectAll(dom) { it.tag == "link" }) {
            val rels = link.attrs["rel"].orEmpty().lowercase(Locale.ROOT).split(Regex("\\s+"))
            if ("alternate" !in rels) continue
            val mime = link.attrs["type"].orEmpty().lowercase(Locale.ROOT).substringBefore(';')
            val href = link.attrs["href"]
            if (mime in mimes && !href.isNullOrEmpty()) {
                val resolved = WebClipper.resolveRelativeUrl(href, pageUrl, baseHref)
                if (found.none { it.url == resolved }) found.add(DiscoveredFeed(link.attrs["title"].orEmpty(), resolved))
            }
        }
        return found
    }

    private fun parseJsonFeed(raw: String, baseUrl: String): ParsedFeed {
        val obj = Json.read(raw) as? Map<*, *> ?: throw ImportTrouble.Corrupted("不是合法的 JSON Feed")
        val ver = obj["version"] as? String ?: ""
        if (!ver.startsWith("https://jsonfeed.org/version/")) throw ImportTrouble.Corrupted("不是合法的 JSON Feed")
        val feedTitle = (obj["title"] as? String)?.trim().orEmpty()
        val homeUrl = (obj["home_page_url"] as? String)?.let { WebClipper.resolveRelativeUrl(it, baseUrl) }.orEmpty()
        val rawItems = (obj["items"] as? List<*>)?.mapNotNull { it as? Map<*, *> }.orEmpty()
        val items = ArrayList<FeedItem>()

        for (it in rawItems) {
            val id = when (val rawId = it["id"]) {
                is String -> rawId.takeIf { it.isNotEmpty() }
                is Number -> rawId.toString()
                else -> null
            } ?: continue
            val itemUrlRaw = (it["url"] as? String) ?: (it["external_url"] as? String) ?: ""
            val itemUrl = if (itemUrlRaw.isEmpty()) "" else WebClipper.resolveRelativeUrl(itemUrlRaw, baseUrl)
            val itemTitle = (it["title"] as? String)?.trim().orEmpty()
            val author = ((it["authors"] as? List<*>)?.firstOrNull() as? Map<*, *>)?.get("name") as? String
                ?: (it["author"] as? Map<*, *>)?.get("name") as? String ?: ""
            val pub = parseFeedDate((it["date_published"] as? String) ?: (it["date_modified"] as? String) ?: "") ?: Instant.now()
            val rawHtml = (it["content_html"] as? String)?.takeIf { it.isNotEmpty() }
                ?: (it["content_text"] as? String)?.let { "<p>${it.webSafe}</p>" }
                ?: (it["summary"] as? String)?.let { "<p>${it.webSafe}</p>" }.orEmpty()
            val safeHtml = sanitizeFeedHtml(rawHtml, itemUrl.ifEmpty { baseUrl })
            items.add(FeedItem(id, baseUrl, itemTitle.ifEmpty { itemUrl.ifEmpty { "无题" } }, itemUrl, author, pub, safeHtml, HtmlPaste.convert(safeHtml).markdown))
        }
        return ParsedFeed(feedTitle, homeUrl, null, items)
    }

    private fun parseXmlFeedOnce(xml: String, baseUrl: String): ParsedFeed {
        val factory = secureSaxFactory(namespaceAware = true)
        var recognized = false
        var kind = ""
        var feedTitle = ""
        var siteUrl = ""
        var ttl: Int? = null

        data class RawEntry(var id: String = "", var guidPerma: Boolean = true, var title: String = "", var link: String = "", var author: String = "", var date: String = "", var desc: String = "", var encoded: String = "", var xmlBase: String = "")
        val entries = ArrayList<RawEntry>()
        var cur: RawEntry? = null
        var inFeedAuthor = false
        var inEntryAuthor = false
        val textBuf = StringBuilder()
        val baseStack = ArrayList<String>()

        factory.newSAXParser().parse(InputSource(ByteArrayInputStream(xml.toByteArray(StandardCharsets.UTF_8))), object : DefaultHandler2() {
            override fun startElement(uri: String?, localName: String?, qName: String?, attributes: Attributes) {
                val local = (localName?.takeIf { it.isNotEmpty() } ?: qName?.substringAfterLast(':') ?: "").lowercase(Locale.ROOT)
                val inherited = baseStack.lastOrNull() ?: baseUrl
                val ownBase = attributes.getValue("xml:base")?.let { WebClipper.resolveRelativeUrl(it, inherited) } ?: inherited
                baseStack.add(ownBase)

                if (baseStack.size == 1) {
                    when (local) {
                        "rss" -> { recognized = true; kind = "rss" }
                        "rdf" -> { recognized = true; kind = "rdf" }
                        "feed" -> { recognized = true; kind = "atom" }
                    }
                    return
                }
                textBuf.clear()
                if ((kind == "rss" || kind == "rdf") && local == "item") {
                    val about = attributes.getValue("http://www.w3.org/1999/02/22-rdf-syntax-ns#", "about") ?: attributes.getValue("rdf:about") ?: ""
                    cur = RawEntry(id = about, xmlBase = ownBase)
                    return
                }
                if (kind == "atom" && local == "entry") {
                    cur = RawEntry(xmlBase = ownBase)
                    return
                }
                if (local == "author") { if (cur != null) inEntryAuthor = true else inFeedAuthor = true }
                if (kind == "atom" && local == "link") {
                    val rel = (attributes.getValue("rel") ?: "alternate").lowercase(Locale.ROOT)
                    val href = attributes.getValue("href")
                    if (rel == "alternate" && !href.isNullOrEmpty()) {
                        val resolved = WebClipper.resolveRelativeUrl(href, ownBase)
                        if (cur != null) { if (cur!!.link.isEmpty()) cur!!.link = resolved } else if (siteUrl.isEmpty()) siteUrl = resolved
                    }
                }
                if (local == "guid" && attributes.getValue("isPermaLink")?.equals("false", ignoreCase = true) == true) {
                    cur?.guidPerma = false
                }
            }

            override fun characters(ch: CharArray, start: Int, length: Int) {
                textBuf.append(ch, start, length)
            }

            override fun endElement(uri: String?, localName: String?, qName: String?) {
                val ns = (uri ?: "").lowercase(Locale.ROOT)
                val local = (localName?.takeIf { it.isNotEmpty() } ?: qName?.substringAfterLast(':') ?: "").lowercase(Locale.ROOT)
                val curBase = baseStack.removeLastOrNull() ?: baseUrl
                val v = textBuf.toString().trim()

                if (local == "author") {
                    if (cur != null) { if (v.isNotEmpty() && cur!!.author.isEmpty()) cur!!.author = v; inEntryAuthor = false } else inFeedAuthor = false
                    textBuf.clear(); return
                }
                if (((kind == "rss" || kind == "rdf") && local == "item") || (kind == "atom" && local == "entry")) {
                    cur?.let { entries.add(it) }
                    cur = null; textBuf.clear(); return
                }
                if (cur != null) {
                    val e = cur!!
                    when {
                        inEntryAuthor && local == "name" && v.isNotEmpty() -> e.author = v
                        (local == "guid" || (kind == "atom" && local == "id")) && v.isNotEmpty() -> e.id = v
                        local == "title" -> e.title = WebClipper.domText(MiniDom.parse(v))
                        local == "link" && kind != "atom" && v.isNotEmpty() -> e.link = WebClipper.resolveRelativeUrl(v, curBase)
                        (local == "creator" || ("dc/elements" in ns && local == "creator")) && v.isNotEmpty() -> e.author = v
                        (local == "pubdate" || local == "published" || local == "date") && e.date.isEmpty() -> e.date = v
                        local == "updated" && e.date.isEmpty() -> e.date = v
                        (local == "encoded" || (kind == "atom" && local == "content")) && v.isNotEmpty() -> e.encoded = v
                        (local == "description" || local == "summary") && v.isNotEmpty() -> e.desc = v
                    }
                } else if (!inFeedAuthor) {
                    when {
                        local == "title" && feedTitle.isEmpty() -> feedTitle = WebClipper.domText(MiniDom.parse(v))
                        local == "link" && kind != "atom" && siteUrl.isEmpty() && v.isNotEmpty() -> siteUrl = WebClipper.resolveRelativeUrl(v, curBase)
                        local == "ttl" -> v.toIntOrNull()?.takeIf { it > 0 }?.let { ttl = it }
                    }
                }
                textBuf.clear()
            }
        })
        if (!recognized) throw ImportTrouble.Corrupted("未知的 XML 订阅格式")

        val outItems = entries.map { e ->
            var link = e.link
            if (link.isEmpty() && e.guidPerma && (e.id.startsWith("http://") || e.id.startsWith("https://"))) link = e.id
            val itemId = e.id.ifEmpty { if (link.isNotEmpty()) WebClipper.normalizeUrl(link) else Digest.version("${e.title}|${e.date}".toByteArray()) }
            val rawBody = e.encoded.ifEmpty { e.desc }
            val safeHtml = sanitizeFeedHtml(rawBody, link.ifEmpty { e.xmlBase.ifEmpty { baseUrl } })
            FeedItem(itemId, baseUrl, e.title.ifEmpty { link.ifEmpty { "无题" } }, link, e.author, parseFeedDate(e.date) ?: Instant.now(), safeHtml, HtmlPaste.convert(safeHtml).markdown)
        }
        return ParsedFeed(feedTitle, siteUrl, ttl, outItems)
    }

    internal fun sanitizeFeedHtml(html: String, baseUrl: String, keepRemoteImages: Boolean = true): String {
        val forbidden = setOf("script", "style", "iframe", "frame", "frameset", "object", "embed", "applet", "link", "meta", "form")
        fun clean(el: MiniDom.Element): MiniDom.Element? {
            if (el.tag in forbidden) return null
            if (el.tag == "img" && !keepRemoteImages) return null
            val attrs = LinkedHashMap<String, String>()
            for ((k, v) in el.attrs) {
                val lk = k.lowercase(Locale.ROOT)
                if (lk.startsWith("on") || lk == "style") continue
                if ((lk == "href" || lk == "src") && v.trim().lowercase(Locale.ROOT).startsWith("javascript:")) continue
                attrs[k] = if (lk == "href" || lk == "src") WebClipper.resolveRelativeUrl(v, baseUrl) else v
            }
            val kids = el.children.mapNotNull {
                when (it) { is MiniDom.Node.Text -> it; is MiniDom.Node.Elem -> clean(it.el)?.let(MiniDom.Node::Elem) }
            }
            return MiniDom.Element(el.tag, attrs, kids)
        }
        return clean(MiniDom.parse(html))?.let { WebClipper.serializeChildren(it.children) }.orEmpty()
    }

    private fun secureSaxFactory(namespaceAware: Boolean): SAXParserFactory = SAXParserFactory.newInstance().apply {
        isNamespaceAware = namespaceAware
        runCatching { setFeature("http://apache.org/xml/features/disallow-doctype-decl", false) }
        runCatching { setFeature("http://xml.org/sax/features/external-general-entities", false) }
        runCatching { setFeature("http://xml.org/sax/features/external-parameter-entities", false) }
        runCatching { setFeature("http://apache.org/xml/features/nonvalidating/load-external-dtd", false) }
    }

    private fun stripXmlDeclaration(xml: String): String {
        val t = xml.trim()
        if (t.lowercase(Locale.ROOT).startsWith("<?xml")) {
            val end = t.indexOf("?>")
            if (end >= 0) return t.substring(end + 2)
        }
        return t
    }

    private fun repairDirtyXml(xml: String): String {
        var cleaned = buildString(xml.length) {
            for (ch in xml) {
                val v = ch.code
                if (v == 0x09 || v == 0x0A || v == 0x0D || v >= 0x20) append(ch)
            }
        }
        val ents = mapOf("&nbsp;" to "&#160;", "&mdash;" to "&#8212;", "&ndash;" to "&#8211;", "&hellip;" to "&#8230;", "&copy;" to "&#169;")
        for ((k, r) in ents) cleaned = cleaned.replace(k, r)
        return cleaned
    }

    fun parseFeedDate(raw: String): Instant? {
        val s = raw.trim()
        if (s.isEmpty()) return null
        HttpDate.read(s)?.let { return it }
        runCatching { Instant.parse(s) }.getOrNull()?.let { return it }
        runCatching { ZonedDateTime.parse(s, DateTimeFormatter.ISO_OFFSET_DATE_TIME).toInstant() }.getOrNull()?.let { return it }
        runCatching { ZonedDateTime.parse(s, DateTimeFormatter.RFC_1123_DATE_TIME).toInstant() }.getOrNull()?.let { return it }
        runCatching { LocalDateTime.parse(s, DateTimeFormatter.ofPattern("yyyy-MM-dd HH:mm:ss", Locale.ROOT)).toInstant(ZoneOffset.ofHours(8)) }.getOrNull()?.let { return it }
        runCatching { LocalDate.parse(s, DateTimeFormatter.ISO_LOCAL_DATE).atStartOfDay().toInstant(ZoneOffset.ofHours(8)) }.getOrNull()?.let { return it }
        return null
    }
}

class FeedStore(val storageDirectory: File) {
    private val lock = Any()
    private val subscriptions = ArrayList<FeedSubscription>()
    private val itemsByFeed = LinkedHashMap<String, MutableList<FeedItem>>()

    init {
        storageDirectory.mkdirs()
    }

    val hasSubscriptions: Boolean get() = synchronized(lock) { subscriptions.isNotEmpty() }
    val allSubscriptions: List<FeedSubscription> get() = synchronized(lock) { subscriptions.toList() }

    fun items(feedUrl: String? = null): List<FeedItem> = synchronized(lock) {
        val list = if (feedUrl != null) itemsByFeed[feedUrl].orEmpty() else itemsByFeed.values.flatten()
        list.sortedByDescending { it.publishedAt }
    }

    fun addSubscription(sub: FeedSubscription) = synchronized(lock) {
        if (subscriptions.none { it.feedUrl == sub.feedUrl }) subscriptions.add(sub)
    }

    fun removeSubscription(feedUrl: String) = synchronized(lock) {
        subscriptions.removeAll { it.feedUrl == feedUrl }
        itemsByFeed.remove(feedUrl)
    }

    fun markRead(feedUrl: String, itemId: String, isRead: Boolean = true, now: Instant = Instant.now()) = synchronized(lock) {
        itemsByFeed[feedUrl]?.firstOrNull { it.id == itemId }?.let {
            it.isRead = isRead
            it.readAt = if (isRead) now else null
        }
    }

    fun toggleStar(feedUrl: String, itemId: String) = synchronized(lock) {
        itemsByFeed[feedUrl]?.firstOrNull { it.id == itemId }?.let { it.isStarred = !it.isStarred }
    }

    fun pruneOldItems(now: Instant = Instant.now()) = synchronized(lock) {
        val cutoff = now.minusSeconds(30L * 24 * 3600)
        for ((feedUrl, list) in itemsByFeed) {
            val kept = list.filter { item ->
                item.isStarred || !(item.isRead && item.readAt != null && item.readAt!!.isBefore(cutoff))
            }
            val starred = kept.filter { it.isStarred }
            val unstarred = kept.filter { !it.isStarred }.sortedByDescending { it.publishedAt }.take(500)
            itemsByFeed[feedUrl] = (starred + unstarred).toMutableList()
        }
    }

    fun conditionalHeaders(feedUrl: String): Map<String, String> {
        val hdrs = LinkedHashMap<String, String>()
        hdrs["Accept"] = "application/feed+json, application/atom+xml, application/rss+xml, application/xml;q=0.9, */*;q=0.1"
        hdrs["User-Agent"] = "Markio/2.0"
        synchronized(lock) { subscriptions.firstOrNull { it.feedUrl == feedUrl } }?.let { sub ->
            if (!sub.etag.isNullOrEmpty()) hdrs["If-None-Match"] = sub.etag!!
            if (!sub.lastModified.isNullOrEmpty()) hdrs["If-Modified-Since"] = sub.lastModified!!
        }
        return hdrs
    }

    fun applyFetchResponse(
        feedUrl: String,
        status: Int,
        headers: Map<String, String>,
        body: ByteArray,
        now: Instant = Instant.now(),
        defaultIntervalSeconds: Long = 3600L,
    ): Int = synchronized(lock) {
        val lower = headers.entries.associate { it.key.lowercase(Locale.ROOT) to it.value }
        val sub = subscriptions.firstOrNull { it.feedUrl == feedUrl } ?: return 0

        if (status == 410) {
            sub.isGone = true
            sub.lastError = "对方已关闭此订阅源（410）"
            sub.nextFetchAt = Instant.MAX
            return 0
        }
        if (status == 304) {
            sub.consecutiveFailures = 0
            sub.lastError = null
            sub.nextFetchAt = now.plusSeconds(nextDelay(lower, null, defaultIntervalSeconds))
            return 0
        }
        if (status == 429 || status == 503) {
            sub.consecutiveFailures++
            val retrySec = lower["retry-after"]?.trim()?.toLongOrNull() ?: (4L * 3600)
            sub.nextFetchAt = now.plusSeconds(retrySec.coerceIn(60L, 86_400L))
            return 0
        }
        if (status !in 200..299) {
            sub.consecutiveFailures++
            val expHours = min(24.0, 2.0.pow(max(0, sub.consecutiveFailures - 1))).toLong()
            sub.nextFetchAt = now.plusSeconds(expHours * 3600L)
            return 0
        }

        val bodyHash = Digest.version(body)
        if (sub.lastBodyHash == bodyHash) {
            sub.consecutiveFailures = 0
            lower["etag"]?.let { sub.etag = it }
            lower["last-modified"]?.let { sub.lastModified = it }
            sub.nextFetchAt = now.plusSeconds(nextDelay(lower, null, defaultIntervalSeconds))
            return 0
        }

        val parsed = runCatching { FeedEngine.parseFeed(body, feedUrl, lower["content-type"]) }.getOrNull() ?: run {
            sub.consecutiveFailures++
            return 0
        }
        if (sub.title.isEmpty() || sub.title == sub.feedUrl) sub.title = parsed.title
        if (sub.siteUrl.isEmpty()) sub.siteUrl = parsed.siteUrl
        sub.etag = lower["etag"]
        sub.lastModified = lower["last-modified"]
        sub.lastBodyHash = bodyHash
        sub.consecutiveFailures = 0
        sub.nextFetchAt = now.plusSeconds(nextDelay(lower, parsed.ttlMinutes, defaultIntervalSeconds))

        val existing = itemsByFeed.getOrPut(feedUrl) { ArrayList() }
        var added = 0
        for (incoming in parsed.items) {
            val prev = existing.firstOrNull { it.id == incoming.id }
            if (prev != null) {
                prev.title = incoming.title
                prev.contentHtml = incoming.contentHtml
                prev.markdown = incoming.markdown
            } else {
                existing.add(incoming)
                added++
            }
        }
        added
    }

    fun renderNoteMarkdownForKeeping(item: FeedItem, clippedIso: String): Pair<String, String> {
        val subTitle = synchronized(lock) { subscriptions.firstOrNull { it.feedUrl == item.feedUrl }?.title.orEmpty() }
        val zdt = item.publishedAt.atZone(ZoneId.of("Asia/Shanghai"))
        val pubDate = String.format(Locale.ROOT, "%04d-%02d-%02d", zdt.year, zdt.monthValue, zdt.dayOfMonth)
        val clip = ClipExtraction(
            normalizedUrl = if (item.url.isEmpty()) item.feedUrl else WebClipper.normalizeUrl(item.url),
            title = item.title, author = item.author, site = subTitle, published = pubDate, markdownBody = item.markdown,
        )
        return "${ImportNames.cleanSegment(item.title, "订阅留存")}.md" to WebClipper.formatClippedMarkdown(clip, clippedIso)
    }

    private fun nextDelay(headers: Map<String, String>, ttlMinutes: Int?, base: Long): Long {
        var sec = base
        headers["cache-control"]?.lowercase(Locale.ROOT)?.split(',')?.forEach { part ->
            val kv = part.trim().split('=')
            if (kv.size == 2 && kv[0] == "max-age") kv[1].toLongOrNull()?.let { sec = max(sec, it) }
        }
        if (ttlMinutes != null && ttlMinutes > 0) sec = max(sec, ttlMinutes * 60L)
        return sec.coerceIn(900L, 86_400L)
    }
}
