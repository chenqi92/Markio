package com.welape.markio.library

import java.time.Instant
import java.time.ZoneOffset
import java.time.format.DateTimeFormatter
import java.util.Locale
import okhttp3.HttpUrl
import okhttp3.HttpUrl.Companion.toHttpUrl

/** 给 S3 的请求签名，第四版。 */
internal class S3Signer(private val endpoint: HttpUrl, private val region: String, private val bucket: String, private val keyID: String, private val secret: String) {
    fun sign(
        method: String, key: String, query: List<Pair<String, String>>, headers: Map<String, String>, body: ByteArray?, isHostStyle: Boolean, now: Instant,
    ): HttpRequest {
        val name = if (isHostStyle && !endpoint.host.startsWith("$bucket.")) "$bucket.${endpoint.host}" else endpoint.host
        // 默认的端口不写，网络库发出去的 Host 里也没有。
        val host = (if (':' in name) "[$name]" else name) + if (endpoint.port == HttpUrl.defaultPort(endpoint.scheme)) "" else ":${endpoint.port}"
        val path = (if (isHostStyle) "/" else "/${encoded(bucket)}/") + encoded(key)
        val tail = query.map { whole(it.first) to whole(it.second) }.sortedWith(compareBy({ it.first }, { it.second })).joinToString("&") { "${it.first}=${it.second}" }
        val url = "${endpoint.scheme}://$host$path${if (tail.isEmpty()) "" else "?$tail"}".toHttpUrl()

        val time = clock.format(now)
        val day = time.take(8)
        val hash = Digest.version(body ?: ByteArray(0))
        val all = sortedMapOf("host" to host, "x-amz-content-sha256" to hash, "x-amz-date" to time)
        for ((header, value) in headers) all[header.lowercase(Locale.ROOT)] = value
        val signed = all.keys.joinToString(";")
        val canonical = listOf(method, path, tail, all.entries.joinToString("") { "${it.key}:${it.value}\n" }, signed, hash).joinToString("\n")
        val scope = "$day/$region/s3/aws4_request"
        val what = "AWS4-HMAC-SHA256\n$time\n$scope\n${Digest.version(canonical.toByteArray())}"
        val signing = listOf(day, region, "s3", "aws4_request").fold("AWS4$secret".toByteArray()) { last, step -> Digest.hmac(last, step) }
        all["authorization"] = "AWS4-HMAC-SHA256 Credential=$keyID/$scope, SignedHeaders=$signed, Signature=${Digest.hex(Digest.hmac(signing, what))}"
        all["accept-encoding"] = "identity"
        all.remove("host")
        return HttpRequest(method, url, all, body)
    }

    private fun whole(text: String): String = encoded(text).replace("/", "%2F")

    private companion object {
        val clock: DateTimeFormatter = DateTimeFormatter.ofPattern("uuuuMMdd'T'HHmmss'Z'", Locale.ROOT).withZone(ZoneOffset.UTC)
    }
}
