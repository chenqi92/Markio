package com.welape.markio.library

import java.net.URLEncoder
import java.nio.charset.StandardCharsets
import java.util.Base64
import okhttp3.HttpUrl.Companion.toHttpUrlOrNull

class ServerApiError(
    val status: Int,
    val code: String,
    override val message: String,
) : Exception(message) {
    val isChanged: Boolean get() = status == 412 || code == "changed"
    val isNotFound: Boolean get() = status == 404
}

data class ServerSiteInfo(
    val api: Int,
    val version: String,
    val name: String,
    val address: String,
    val takesQuestions: Boolean,
    val answers: Boolean,
    val waiting: Int,
    val wechat: Boolean = false,
    val etag: String? = null,
)

data class ServerBookSummary(
    val folder: String,
    val name: String,
    val color: Int,
    val docs: Int,
    val isPublic: Boolean,
    val url: String? = null,
    val auto: Boolean,
    val few: Boolean,
    val articles: Int,
    val changes: Int,
)

data class ServerBookNoteItem(
    val path: String,
    val title: String,
    val group: String? = null,
    val state: String,
    val isPublic: Boolean,
    val url: String? = null,
) {
    val canSelectForPublish: Boolean
        get() = state != "draft" && state != "broken" && state != "gone"

    val stateLabel: String
        get() = when (state) {
            "same" -> "已公开"
            "changed" -> "改过待更新"
            "fresh" -> "新写未公开"
            "held" -> "不公开"
            "draft" -> "草稿"
            "broken" -> "编码异常"
            "gone" -> "库里已删"
            "torn" -> "待修复"
            else -> state
        }
}

data class ServerLostLink(val title: String, val count: Int)

data class ServerPublicFile(val path: String, val size: Long)

data class ServerBookDetail(
    val summary: ServerBookSummary,
    val notes: List<ServerBookNoteItem>,
    val lost: List<ServerLostLink>,
    val pictures: Int,
    val files: List<ServerPublicFile>,
    val etag: String? = null,
)

data class ServerNoteDetail(
    val path: String,
    val title: String,
    val group: String? = null,
    val state: String,
    val isPublic: Boolean,
    val url: String? = null,
    val folder: String,
    val few: Boolean,
    val etag: String? = null,
)

data class ServerQuestionMessage(
    val mine: Boolean,
    val text: String,
    val time: String,
)

data class ServerQuestionItem(
    val id: String,
    val question: String,
    val state: String,
    val updated: String,
    val count: Int,
    val doc: String? = null,
    val last: ServerQuestionMessage,
) {
    val stateLabel: String
        get() = when (state) {
            "waiting" -> "等着回"
            "answered" -> "已回复"
            "solved" -> "已解决"
            "spam" -> "垃圾"
            else -> state
        }
}

data class ServerQuestionsPage(
    val waiting: Int,
    val more: Boolean,
    val questions: List<ServerQuestionItem>,
    val etag: String? = null,
)

data class ServerQuestionThread(
    val id: String,
    val question: String,
    val state: String,
    val updated: String,
    val count: Int,
    val doc: String? = null,
    val messages: List<ServerQuestionMessage>,
    val etag: String? = null,
)

data class ServerQuestionRef(
    val title: String,
    val section: String? = null,
    val url: String,
    val path: String,
    val text: String,
    val link: String,
)

data class ServerGapItem(
    val question: String,
    val count: Int,
    val last: String,
    val doc: String? = null,
)

internal class ServerApiClient(
    rawSiteBase: String,
    rawBelow: String = "",
    private val auth: AuthStyle,
    private val transport: Transport,
) {
    sealed interface AuthStyle {
        data class Bearer(val token: String) : AuthStyle
        data class Basic(val user: String, val password: String) : AuthStyle
        data object None : AuthStyle
    }

    private data class CachedEntry(val etag: String, val body: ByteArray)

    val siteBase: String = rawSiteBase.trim().trimEnd('/')
    val below: String = rawBelow.trim('/')
    private val gate = Any()
    private val cache = HashMap<String, CachedEntry>()

    fun serverPath(localPath: String): String {
        val clean = localPath.trim('/')
        if (below.isEmpty()) return clean
        return if (clean.isEmpty()) below else "$below/$clean"
    }

    fun serverFolder(localFolder: String): String {
        val clean = localFolder.trim('/')
        if (below.isEmpty()) return clean
        if (clean.isEmpty()) return below.substringBefore('/')
        return "$below/$clean".substringBefore('/')
    }

    private fun putCache(subpath: String, etag: String?, body: ByteArray) {
        if (etag.isNullOrEmpty()) return
        synchronized(gate) { cache[subpath] = CachedEntry(etag, body) }
    }

    private fun getCache(subpath: String): CachedEntry? =
        synchronized(gate) { cache[subpath] }

    private fun clearCache(subpath: String) {
        synchronized(gate) { cache.remove(subpath) }
    }

    private fun makeRequest(
        method: String,
        apiSubpath: String,
        jsonBody: Map<String, Any?>? = null,
        ifNoneMatch: String? = null,
        ifMatch: String? = null,
    ): HttpRequest {
        val url = "$siteBase/api/v1$apiSubpath".toHttpUrlOrNull()
            ?: throw ServerApiError(400, "bad_url", "服务端接口地址无效")
        val headers = LinkedHashMap<String, String>()
        headers["Accept"] = "application/json"
        when (val a = auth) {
            is AuthStyle.Bearer -> if (a.token.isNotEmpty()) headers["Authorization"] = "Bearer ${a.token}"
            is AuthStyle.Basic -> {
                val cred = Base64.getEncoder().encodeToString("${a.user}:${a.password}".toByteArray(StandardCharsets.UTF_8))
                headers["Authorization"] = "Basic $cred"
            }
            AuthStyle.None -> Unit
        }
        if (!ifNoneMatch.isNullOrEmpty()) headers["If-None-Match"] = ifNoneMatch
        if (!ifMatch.isNullOrEmpty()) headers["If-Match"] = ifMatch

        val bodyBytes = jsonBody?.let {
            headers["Content-Type"] = "application/json"
            Json.write(it).toByteArray(StandardCharsets.UTF_8)
        }
        return HttpRequest(method, url, headers, bodyBytes)
    }

    private suspend fun sendGet(
        subpath: String,
        explicitIfNoneMatch: String? = null,
        redactedContext: String,
    ): Pair<ByteArray, String?> {
        val cached = getCache(subpath)
        val req = makeRequest("GET", subpath, ifNoneMatch = explicitIfNoneMatch ?: cached?.etag)
        val reply = transport.send(req)
        if (reply.status == 304 && cached != null) return cached.body to cached.etag
        if (reply.status != 200) throw decodeError(reply.status, reply.body, redactedContext)
        val etag = extractETag(reply.headers)
        putCache(subpath, etag, reply.body)
        return reply.body to etag
    }

    suspend fun probeSite(explicitIfNoneMatch: String? = null): ServerSiteInfo? {
        val subpath = "/site"
        val cached = getCache(subpath)
        val req = makeRequest("GET", subpath, ifNoneMatch = explicitIfNoneMatch ?: cached?.etag)
        val reply = transport.send(req)
        if (reply.status == 304 && cached != null) return parseSiteInfo(cached.body, cached.etag)
        if (reply.status == 404) return null
        if (reply.status != 200) throw decodeError(reply.status, reply.body, "网站信息")
        val etag = extractETag(reply.headers)
        val parsed = parseSiteInfo(reply.body, etag) ?: return null
        putCache(subpath, etag, reply.body)
        return parsed
    }

    suspend fun listBooks(explicitIfNoneMatch: String? = null): Pair<List<ServerBookSummary>, String?> {
        val (data, etag) = sendGet("/books", explicitIfNoneMatch, "文集列表")
        val obj = parseMap(data) ?: throw ServerApiError(500, "bad_reply", "文集列表格式不可识别")
        val rawList = obj["books"] as? List<*> ?: emptyList<Any?>()
        return rawList.mapNotNull { (it as? Map<*, *>)?.let(::parseBookSummary) } to etag
    }

    suspend fun getBook(folder: String, explicitIfNoneMatch: String? = null): ServerBookDetail {
        val subpath = "/book?folder=${encodeQuery(folder)}"
        val (data, etag) = sendGet(subpath, explicitIfNoneMatch, "文集详情")
        return parseBookDetail(data, etag)
    }

    suspend fun putBook(
        folder: String,
        docs: List<String>? = null,
        auto: Boolean? = null,
        few: Boolean? = null,
        ifMatch: String? = null,
    ): ServerBookDetail {
        val subpath = "/book?folder=${encodeQuery(folder)}"
        val body = LinkedHashMap<String, Any?>()
        if (docs != null) body["docs"] = docs
        if (auto != null) body["auto"] = auto
        if (few != null) body["few"] = few
        val reply = transport.send(makeRequest("PUT", subpath, jsonBody = body, ifMatch = ifMatch))
        if (reply.status == 412) clearCache(subpath)
        if (reply.status != 200) throw decodeError(reply.status, reply.body, "公开文集")
        val etag = extractETag(reply.headers)
        putCache(subpath, etag, reply.body)
        return parseBookDetail(reply.body, etag)
    }

    suspend fun deleteBook(folder: String, ifMatch: String? = null, ignoreNotFoundOnRetry: Boolean = false) {
        val subpath = "/book?folder=${encodeQuery(folder)}"
        val reply = transport.send(makeRequest("DELETE", subpath, ifMatch = ifMatch))
        clearCache(subpath)
        if (reply.status == 204 || (ignoreNotFoundOnRetry && reply.status == 404)) return
        throw decodeError(reply.status, reply.body, "取消公开文集")
    }

    suspend fun getNote(path: String, explicitIfNoneMatch: String? = null): ServerNoteDetail {
        val subpath = "/note?path=${encodeQuery(path)}"
        val (data, etag) = sendGet(subpath, explicitIfNoneMatch, "文章公开状态")
        return parseNoteDetail(data, etag)
    }

    suspend fun putNote(path: String, few: Boolean? = null, ifMatch: String? = null): ServerNoteDetail {
        val subpath = "/note?path=${encodeQuery(path)}"
        val body = few?.let { mapOf<String, Any?>("few" to it) }
        val reply = transport.send(makeRequest("PUT", subpath, jsonBody = body, ifMatch = ifMatch))
        if (reply.status == 412) clearCache(subpath)
        if (reply.status != 200) throw decodeError(reply.status, reply.body, "公开单篇文章")
        val etag = extractETag(reply.headers)
        putCache(subpath, etag, reply.body)
        return parseNoteDetail(reply.body, etag)
    }

    suspend fun deleteNote(path: String, ifMatch: String? = null): ServerNoteDetail {
        val subpath = "/note?path=${encodeQuery(path)}"
        val reply = transport.send(makeRequest("DELETE", subpath, ifMatch = ifMatch))
        if (reply.status == 412) clearCache(subpath)
        if (reply.status != 200) throw decodeError(reply.status, reply.body, "收回公开文章")
        val etag = extractETag(reply.headers)
        putCache(subpath, etag, reply.body)
        return parseNoteDetail(reply.body, etag)
    }

    suspend fun listQuestions(state: String? = null, explicitIfNoneMatch: String? = null): ServerQuestionsPage {
        val subpath = if (!state.isNullOrEmpty()) "/questions?state=${encodeQuery(state)}" else "/questions"
        val (data, etag) = sendGet(subpath, explicitIfNoneMatch, "访客问题列表")
        val obj = parseMap(data) ?: throw ServerApiError(500, "bad_reply", "问题列表格式不可识别")
        val raw = obj["questions"] as? List<*> ?: emptyList<Any?>()
        val items = raw.mapNotNull { entry ->
            val q = entry as? Map<*, *> ?: return@mapNotNull null
            val id = q["id"] as? String ?: return@mapNotNull null
            val question = q["question"] as? String ?: return@mapNotNull null
            val lastMsg = (q["last"] as? Map<*, *>)?.let(::parseMessage) ?: return@mapNotNull null
            ServerQuestionItem(
                id = id,
                question = question,
                state = (q["state"] as? String) ?: "waiting",
                updated = (q["updated"] as? String) ?: "",
                count = asInt(q["count"], 1),
                doc = q["doc"] as? String,
                last = lastMsg,
            )
        }
        return ServerQuestionsPage(
            waiting = asInt(obj["waiting"], 0),
            more = obj["more"] == true,
            questions = items,
            etag = etag,
        )
    }

    suspend fun getQuestion(id: String, explicitIfNoneMatch: String? = null): ServerQuestionThread {
        val subpath = "/questions/${encodeSegment(id)}"
        val (data, etag) = sendGet(subpath, explicitIfNoneMatch, "访客提问详情")
        return parseQuestionThread(data, etag)
    }

    suspend fun getQuestionRefs(id: String, explicitIfNoneMatch: String? = null): List<ServerQuestionRef> {
        val subpath = "/questions/${encodeSegment(id)}/refs"
        val (data, _) = sendGet(subpath, explicitIfNoneMatch, "候选引用段落")
        val obj = parseMap(data) ?: return emptyList()
        val raw = obj["refs"] as? List<*> ?: return emptyList()
        return raw.mapNotNull { entry ->
            val r = entry as? Map<*, *> ?: return@mapNotNull null
            val title = r["title"] as? String ?: return@mapNotNull null
            val path = r["path"] as? String ?: return@mapNotNull null
            val link = r["link"] as? String ?: return@mapNotNull null
            ServerQuestionRef(
                title = title,
                section = r["section"] as? String,
                url = (r["url"] as? String) ?: "",
                path = path,
                text = (r["text"] as? String) ?: "",
                link = link,
            )
        }
    }

    suspend fun replyQuestion(id: String, text: String, ifMatch: String? = null): ServerQuestionThread {
        val threadSubpath = "/questions/${encodeSegment(id)}"
        val reply = transport.send(makeRequest("POST", "$threadSubpath/messages", jsonBody = mapOf("text" to text), ifMatch = ifMatch))
        if (reply.status == 412) clearCache(threadSubpath)
        if (reply.status != 200) throw decodeError(reply.status, reply.body, "回复访客提问")
        val etag = extractETag(reply.headers)
        putCache(threadSubpath, etag, reply.body)
        return parseQuestionThread(reply.body, etag)
    }

    suspend fun setQuestionState(id: String, state: String, ifMatch: String? = null): ServerQuestionThread {
        val subpath = "/questions/${encodeSegment(id)}"
        val reply = transport.send(makeRequest("PUT", subpath, jsonBody = mapOf("state" to state), ifMatch = ifMatch))
        if (reply.status == 412) clearCache(subpath)
        if (reply.status != 200) throw decodeError(reply.status, reply.body, "更新问题状态")
        val etag = extractETag(reply.headers)
        putCache(subpath, etag, reply.body)
        return parseQuestionThread(reply.body, etag)
    }

    suspend fun listGaps(explicitIfNoneMatch: String? = null): List<ServerGapItem> {
        val (data, _) = sendGet("/gaps", explicitIfNoneMatch, "未覆盖提问列表")
        val obj = parseMap(data) ?: return emptyList()
        val raw = obj["gaps"] as? List<*> ?: return emptyList()
        return raw.mapNotNull { entry ->
            val g = entry as? Map<*, *> ?: return@mapNotNull null
            val question = g["question"] as? String ?: return@mapNotNull null
            ServerGapItem(
                question = question,
                count = asInt(g["count"], 1),
                last = (g["last"] as? String) ?: "",
                doc = g["doc"] as? String,
            )
        }
    }

    suspend fun deleteGap(question: String, ignoreNotFoundOnRetry: Boolean = false) {
        val subpath = "/gaps?question=${encodeQuery(question)}"
        val reply = transport.send(makeRequest("DELETE", subpath))
        clearCache("/gaps")
        if (reply.status == 204 || (ignoreNotFoundOnRetry && reply.status == 404)) return
        throw decodeError(reply.status, reply.body, "忽略未覆盖提问")
    }

    companion object {
        private fun encodeQuery(value: String): String =
            URLEncoder.encode(value, StandardCharsets.UTF_8).replace("+", "%20").replace("%2F", "/")

        private fun encodeSegment(segment: String): String =
            URLEncoder.encode(segment, StandardCharsets.UTF_8).replace("+", "%20")

        private fun extractETag(headers: Map<String, String>): String? =
            headers.entries.firstOrNull { it.key.equals("etag", ignoreCase = true) }?.value

        private fun parseMap(data: ByteArray): Map<*, *>? =
            runCatching { Json.read(String(data, StandardCharsets.UTF_8)) as? Map<*, *> }.getOrNull()

        private fun asInt(v: Any?, fallback: Int = 0): Int = when (v) {
            is Number -> v.toInt()
            is String -> v.toIntOrNull() ?: fallback
            else -> fallback
        }

        private fun asLong(v: Any?, fallback: Long = 0L): Long = when (v) {
            is Number -> v.toLong()
            is String -> v.toLongOrNull() ?: fallback
            else -> fallback
        }

        private fun decodeError(status: Int, body: ByteArray, redactedContext: String): ServerApiError {
            val errObj = parseMap(body)?.get("error") as? Map<*, *>
            val code = errObj?.get("code") as? String
            val msg = errObj?.get("message") as? String
            if (code != null && msg != null) return ServerApiError(status, code, msg)
            return when (status) {
                401 -> ServerApiError(401, "unauthorized", "设备密码不对，或者已经收回")
                404 -> ServerApiError(404, "not_found", "没有找到$redactedContext")
                412 -> ServerApiError(412, "changed", "别处刚改过，先拿新的再改")
                429 -> ServerApiError(429, "slow_down", "请求太频繁，稍后再试")
                else -> ServerApiError(status, "failed", "${redactedContext}失败（$status）")
            }
        }

        private fun parseSiteInfo(data: ByteArray, etag: String?): ServerSiteInfo? {
            val obj = parseMap(data) ?: return null
            val api = (obj["api"] as? Number)?.toInt() ?: return null
            val name = obj["name"] as? String ?: return null
            val address = obj["address"] as? String ?: return null
            return ServerSiteInfo(
                api = api,
                version = (obj["version"] as? String) ?: "",
                name = name,
                address = address,
                takesQuestions = obj["takesQuestions"] == true,
                answers = obj["answers"] == true,
                waiting = asInt(obj["waiting"], 0),
                wechat = obj["wechat"] == true,
                etag = etag,
            )
        }

        private fun parseBookSummary(obj: Map<*, *>): ServerBookSummary? {
            val folder = obj["folder"] as? String ?: return null
            val name = obj["name"] as? String ?: return null
            return ServerBookSummary(
                folder = folder,
                name = name,
                color = asInt(obj["color"], 0),
                docs = asInt(obj["docs"], 0),
                isPublic = obj["public"] == true,
                url = obj["url"] as? String,
                auto = obj["auto"] == true,
                few = obj["few"] == true,
                articles = asInt(obj["articles"], 0),
                changes = asInt(obj["changes"], 0),
            )
        }

        private fun parseBookDetail(data: ByteArray, etag: String?): ServerBookDetail {
            val obj = parseMap(data) ?: throw ServerApiError(500, "bad_reply", "文集详情格式不可识别")
            val summary = parseBookSummary(obj) ?: throw ServerApiError(500, "bad_reply", "文集详情缺少字段")
            val notes = (obj["notes"] as? List<*>).orEmpty().mapNotNull { entry ->
                val item = entry as? Map<*, *> ?: return@mapNotNull null
                val path = item["path"] as? String ?: return@mapNotNull null
                val title = item["title"] as? String ?: return@mapNotNull null
                ServerBookNoteItem(
                    path = path,
                    title = title,
                    group = item["group"] as? String,
                    state = (item["state"] as? String) ?: "",
                    isPublic = item["public"] == true,
                    url = item["url"] as? String,
                )
            }
            val lost = (obj["lost"] as? List<*>).orEmpty().mapNotNull { entry ->
                val item = entry as? Map<*, *> ?: return@mapNotNull null
                val title = item["title"] as? String ?: return@mapNotNull null
                ServerLostLink(title, asInt(item["count"], 0))
            }
            val files = (obj["files"] as? List<*>).orEmpty().mapNotNull { entry ->
                val item = entry as? Map<*, *> ?: return@mapNotNull null
                val path = item["path"] as? String ?: return@mapNotNull null
                ServerPublicFile(path, asLong(item["size"], 0L))
            }
            return ServerBookDetail(
                summary = summary,
                notes = notes,
                lost = lost,
                pictures = asInt(obj["pictures"], 0),
                files = files,
                etag = etag,
            )
        }

        private fun parseNoteDetail(data: ByteArray, etag: String?): ServerNoteDetail {
            val obj = parseMap(data) ?: throw ServerApiError(500, "bad_reply", "单篇状态格式不可识别")
            val path = obj["path"] as? String ?: throw ServerApiError(500, "bad_reply", "单篇状态缺少 path")
            val title = obj["title"] as? String ?: throw ServerApiError(500, "bad_reply", "单篇状态缺少 title")
            return ServerNoteDetail(
                path = path,
                title = title,
                group = obj["group"] as? String,
                state = (obj["state"] as? String) ?: "",
                isPublic = obj["public"] == true,
                url = obj["url"] as? String,
                folder = (obj["folder"] as? String) ?: "",
                few = obj["few"] == true,
                etag = etag,
            )
        }

        private fun parseMessage(obj: Map<*, *>): ServerQuestionMessage? {
            val text = obj["text"] as? String ?: return null
            return ServerQuestionMessage(
                mine = obj["mine"] == true,
                text = text,
                time = (obj["time"] as? String) ?: "",
            )
        }

        private fun parseQuestionThread(data: ByteArray, etag: String?): ServerQuestionThread {
            val obj = parseMap(data) ?: throw ServerApiError(500, "bad_reply", "问题对话格式不可识别")
            val id = obj["id"] as? String ?: throw ServerApiError(500, "bad_reply", "问题对话缺少 id")
            val question = obj["question"] as? String ?: throw ServerApiError(500, "bad_reply", "问题对话缺少 question")
            val msgs = (obj["messages"] as? List<*>).orEmpty().mapNotNull { (it as? Map<*, *>)?.let(::parseMessage) }
            return ServerQuestionThread(
                id = id,
                question = question,
                state = (obj["state"] as? String) ?: "waiting",
                updated = (obj["updated"] as? String) ?: "",
                count = asInt(obj["count"], msgs.size),
                doc = obj["doc"] as? String,
                messages = msgs,
                etag = etag,
            )
        }
    }
}
