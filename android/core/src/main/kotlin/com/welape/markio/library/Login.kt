package com.welape.markio.library

import java.util.Locale
import java.util.UUID
import okio.ByteString.Companion.encodeUtf8

/**
 * WebDAV 的账号密码怎么递过去。
 *
 * 走 https 的直接给，少跑一趟。明文的先问对面要哪一种：会摘要认证的就不把密码原样发出去。
 */
internal class Login(private val user: String, private val password: String, private var sendsBasic: Boolean) {
    private var digest: Map<String, String>? = null
    private var count = 0

    @Synchronized
    fun sign(request: HttpRequest): Map<String, String> {
        val header = when {
            user.isEmpty() && password.isEmpty() -> null
            digest != null -> answer(digest!!, request)
            sendsBasic -> "Basic " + "$user:$password".encodeUtf8().base64()
            else -> null
        }
        return header?.let { mapOf("Authorization" to it) }.orEmpty()
    }

    /** 被拦下来以后看看对面要什么。换了一种给法、值得再试一次时是真。 */
    @Synchronized
    fun learn(reply: HttpReply): Boolean {
        val asks = reply.headers["www-authenticate"]
        if (reply.status != 401 || asks == null) return false
        val start = asks.indexOf("digest ", ignoreCase = true)
        if (start >= 0) {
            val fields = fields(asks.substring(start + 7))
            val isNew = digest?.get("nonce") != fields["nonce"]
            digest = fields
            count = 0
            return isNew
        }
        if (sendsBasic || !asks.contains("basic", ignoreCase = true)) return false
        sendsBasic = true
        return true
    }

    private fun answer(ask: Map<String, String>, request: HttpRequest): String {
        val algorithm = ask["algorithm"]
        val isLong = algorithm?.uppercase(Locale.ROOT)?.startsWith("SHA-256") == true
        val hash = { text: String -> if (isLong) Digest.version(text.toByteArray()) else Digest.md5(text) }
        count += 1
        val realm = ask["realm"].orEmpty()
        val nonce = ask["nonce"].orEmpty()
        val target = request.url.encodedPath + (request.url.encodedQuery?.let { "?$it" } ?: "")
        val turn = String.format(Locale.ROOT, "%08x", count)
        val own = UUID.randomUUID().toString()
        var secret = hash("$user:$realm:$password")
        if (algorithm?.lowercase(Locale.ROOT)?.endsWith("-sess") == true) secret = hash("$secret:$nonce:$own")
        val what = hash("${request.method}:$target")
        val hasQuality = ask["qop"]?.contains("auth") == true
        val response = hash(if (hasQuality) "$secret:$nonce:$turn:$own:auth:$what" else "$secret:$nonce:$what")
        val out = StringBuilder("Digest username=\"$user\", realm=\"$realm\", nonce=\"$nonce\", uri=\"$target\", response=\"$response\"")
        if (hasQuality) out.append(", qop=auth, nc=$turn, cnonce=\"$own\"")
        if (algorithm != null) out.append(", algorithm=$algorithm")
        ask["opaque"]?.let { out.append(", opaque=\"$it\"") }
        return out.toString()
    }

    private companion object {
        /** `realm="…", nonce="…", qop="auth,auth-int"`，引号里可以有逗号。 */
        val field = Regex("([A-Za-z]+)\\s*=\\s*(?:\"([^\"]*)\"|([^\\s,]+))")

        /** 一样的写了两遍，认前一个。 */
        fun fields(text: String): Map<String, String> = field.findAll(text).toList().asReversed()
            .associate { it.groupValues[1].lowercase(Locale.ROOT) to it.groupValues[2].ifEmpty { it.groupValues[3] } }
    }
}
