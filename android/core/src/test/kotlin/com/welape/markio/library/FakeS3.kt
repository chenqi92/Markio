package com.welape.markio.library

import com.welape.markio.text.byCode
import java.time.Instant
import java.time.temporal.ChronoUnit
import okhttp3.HttpUrl
import okhttp3.HttpUrl.Companion.toHttpUrl
import kotlinx.coroutines.yield

/** 进程里的 S3。每个请求都照收到的样子重新算一遍签名，写法有一点不一致就不认。 */
internal class FakeS3(private val manner: Manner = Manner(), val prefix: String = "笔记/a+b &", private val now: () -> Instant = Instant::now) : FakeServer() {
    data class Manner(
        val guardsPut: Boolean = true,
        val guardsDelete: Boolean = true,
        val tellsTag: Boolean = true,
        /** 一页最多几条，逼着人翻页。 */
        val page: Int = 4,
        /** 桶名只能放在主机名里。 */
        val isHostOnly: Boolean = false,
    )

    private class File(val data: ByteArray, val version: Int, val modified: Instant) {
        val tag get() = "\"$version-${data.size}\""
    }

    private val stored = HashMap<String, File>()
    private var next = 0
    var secret = "钥匙"

    override fun remote(over: Transport): Remote = remote(over, BUCKET)

    fun remote(over: Transport, bucket: String) = S3(ENDPOINT, "cn-north-1", bucket, prefix, "AKIDEXAMPLE", "钥匙", over)

    /** 看得见的文件，不带前面那一段。 */
    override val all: Map<String, String>
        get() = synchronized(this) {
            stored.filterKeys { it.startsWith("$prefix/") && !Paths.name(it).startsWith(".") }.entries.associate { it.key.drop(prefix.length + 1) to String(it.value.data) }
        }

    override fun put(text: String, path: String) = store(text.toByteArray(), "$prefix/$path")

    override fun delete(path: String): Unit = synchronized(this) { stored.remove("$prefix/$path") }

    /** 桶里别人的东西。 */
    fun putOutside(text: String, key: String) = store(text.toByteArray(), key)

    private fun store(data: ByteArray, key: String): Unit = synchronized(this) {
        next += 1
        stored[key] = File(data, next, now())
    }

    override fun isList(request: HttpRequest) = request.method == "GET" && "list-type=2" in request.url.encodedQuery.orEmpty()

    // 接请求

    override suspend fun send(request: HttpRequest): HttpReply {
        val fault = note(request)
        yield()
        return synchronized(this) {
            when (fault) {
                // 对面整个收好才算数，断在半路就是没写。
                Fault.Lost, Fault.Cut -> throw broken()
                Fault.Silent -> throw silent()
                Fault.Login -> login
                is Fault.Status -> HttpReply(fault.code)
                is Fault.Slow -> HttpReply(fault.code, mapOf("retry-after" to "${fault.seconds}"))
                Fault.HalfList -> answer(request).let { if (isList(request)) HttpReply(it.status, it.headers, it.body.copyOf(it.body.size * 2 / 3)) else it }
                Fault.EmptyList -> if (isList(request)) page(emptyList(), null) else answer(request)
                Fault.ReplyLost -> {
                    answer(request)
                    throw broken()
                }
                null -> answer(request)
            }
        }
    }

    private fun reply(status: Int, headers: Map<String, String?> = emptyMap(), body: ByteArray = ByteArray(0)): HttpReply {
        val all = hashMapOf("content-length" to "${body.size}")
        for ((name, value) in headers) if (value != null) all[name] = value
        all["date"] = HttpDate.write(now())
        return HttpReply(status, all, body)
    }

    private fun refuse(status: Int, code: String) = reply(status, body = "<?xml version=\"1.0\"?><Error><Code>$code</Code></Error>".toByteArray())

    private fun answer(request: HttpRequest): HttpReply {
        if (!isSigned(request)) return refuse(403, "SignatureDoesNotMatch")
        val isHostStyle = request.url.host.startsWith("$BUCKET.")
        if (manner.isHostOnly && !isHostStyle) return refuse(400, "InvalidRequest")
        val path = request.url.encodedPath.drop(1)
        val bucket = if (isHostStyle) BUCKET else path.substringBefore('/')
        if (bucket != BUCKET) return refuse(404, "NoSuchBucket")
        val key = decodedPlace(if (isHostStyle) path else path.drop(bucket.length + 1)) ?: return refuse(400, "InvalidURI")
        if (isList(request)) return list(request.url)
        val file = stored[key]
        val about = mapOf("last-modified" to file?.let { HttpDate.write(it.modified) }, "etag" to file?.tag)
        return when (request.method) {
            "HEAD" -> if (file == null) reply(404) else reply(200, about + ("content-length" to "${file.data.size}"))
            "GET" -> if (file == null) refuse(404, "NoSuchKey") else reply(200, about, file.data)
            "PUT" -> {
                val wanted = request.header("If-Match")
                if (manner.guardsPut && wanted != null && file == null) return refuse(404, "NoSuchKey")
                if (manner.guardsPut && (wanted != null && wanted != file?.tag || request.header("If-None-Match") != null && file != null)) return refuse(412, "PreconditionFailed")
                store(request.body ?: ByteArray(0), key)
                reply(200, if (manner.tellsTag) mapOf("etag" to stored[key]!!.tag) else emptyMap())
            }
            "DELETE" -> {
                val wanted = request.header("If-Match")
                if (manner.guardsDelete && wanted != null && file != null && wanted != file.tag) return refuse(412, "PreconditionFailed")
                stored.remove(key)
                reply(204)
            }
            else -> refuse(405, "MethodNotAllowed")
        }
    }

    private fun isSigned(request: HttpRequest): Boolean {
        val match = SIGNED.matchEntire(request.header("Authorization") ?: return false) ?: return false
        val (scope, day, region, all, signature) = match.destructured
        val hash = request.header("X-Amz-Content-Sha256")
        val names = all.split(';')
        if (hash != Digest.version(request.body ?: ByteArray(0)) || "host" !in names || names != names.sorted()) return false
        val url = request.url
        val host = request.header("Host") ?: (url.host + if (url.port == HttpUrl.defaultPort(url.scheme)) "" else ":${url.port}")
        val lines = names.joinToString("") { "$it:${if (it == "host") host else request.header(it).orEmpty()}\n" }
        val query = url.encodedQuery.orEmpty().split('&').sorted().joinToString("&")
        val whole = listOf(request.method, url.encodedPath, query, lines, all, hash).joinToString("\n")
        val key = listOf(day, region, "s3", "aws4_request").fold("AWS4$secret".toByteArray()) { last, step -> Digest.hmac(last, step) }
        return Digest.hex(Digest.hmac(key, "AWS4-HMAC-SHA256\n${request.header("X-Amz-Date")}\n$scope\n${Digest.version(whole.toByteArray())}")) == signature
    }

    private fun list(url: HttpUrl): HttpReply {
        val askedPrefix = url.queryParameter("prefix").orEmpty()
        val delimiter = url.queryParameter("delimiter")
        val allMatching = stored.keys.filter { it.startsWith(askedPrefix) }.sortedWith(byCode)
        if (delimiter == "/") {
            val directKeys = ArrayList<String>()
            val commonPrefixes = LinkedHashSet<String>()
            for (k in allMatching) {
                val rest = k.drop(askedPrefix.length)
                val slash = rest.indexOf('/')
                if (slash < 0) directKeys += k
                else commonPrefixes += askedPrefix + rest.substring(0, slash + 1)
            }
            val entries = (directKeys.map { it to false } + commonPrefixes.map { it to true }).sortedWith(compareBy(byCode) { it.first })
            val from = url.queryParameter("continuation-token")?.drop(3)?.toInt() ?: 0
            val some = entries.drop(from).take(manner.page)
            val nextToken = if (from + some.size < entries.size) "页/=${from + some.size}" else null
            return pageEntries(askedPrefix, some, nextToken)
        }
        val from = url.queryParameter("continuation-token")?.drop(3)?.toInt() ?: 0
        val some = allMatching.drop(from).take(manner.page)
        return page(some, if (from + some.size < allMatching.size) "页/=${from + some.size}" else null, askedPrefix)
    }

    /** 名字照要求编过码，空格写成加号。 */
    private fun page(keys: List<String>, token: String?, askedPrefix: String = "$prefix/"): HttpReply =
        pageEntries(askedPrefix, keys.map { it to false }, token)

    private fun pageEntries(askedPrefix: String, entries: List<Pair<String, Boolean>>, token: String?): HttpReply {
        fun plain(text: String) = encoded(text).replace("%20", "+")
        val items = entries.filter { !it.second }.joinToString("") { (key, _) ->
            val file = stored.getValue(key)
            "<Contents><Key>${plain(key)}</Key><LastModified>${file.modified.truncatedTo(ChronoUnit.MILLIS)}</LastModified>" +
                "<ETag>${file.tag.replace("\"", "&quot;")}</ETag><Size>${file.data.size}</Size></Contents>"
        }
        val prefixesXml = entries.filter { it.second }.joinToString("") { (p, _) ->
            "<CommonPrefixes><Prefix>${plain(p)}</Prefix></CommonPrefixes>"
        }
        val more = token?.let { "<NextContinuationToken>$it</NextContinuationToken>" }.orEmpty()
        val xml = "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<ListBucketResult xmlns=\"http://s3.amazonaws.com/doc/2006-03-01/\"><Name>$BUCKET</Name>" +
            "<Prefix>${plain(askedPrefix)}</Prefix><KeyCount>${entries.size}</KeyCount><EncodingType>url</EncodingType><IsTruncated>${token != null}</IsTruncated>$more$items$prefixesXml</ListBucketResult>"
        return reply(200, mapOf("content-type" to "application/xml"), xml.toByteArray())
    }

    companion object {
        val ENDPOINT = "https://s3.example".toHttpUrl()
        const val BUCKET = "bi-ji"
        private val SIGNED = Regex("AWS4-HMAC-SHA256 Credential=AKIDEXAMPLE/((\\d{8})/(.*?)/s3/aws4_request), SignedHeaders=(.*?), Signature=([0-9a-f]{64})")
        val careless = Manner(guardsPut = false, guardsDelete = false)
    }
}
