package com.welape.markio.library.signin

import com.welape.markio.library.Digest
import com.welape.markio.library.Json
import com.welape.markio.library.Trouble
import com.welape.markio.library.decodedPlace
import com.welape.markio.library.encoded
import com.welape.markio.text.TextCodec
import java.security.SecureRandom
import okhttp3.HttpUrl
import okhttp3.HttpUrl.Companion.toHttpUrlOrNull
import okio.ByteString.Companion.toByteString

/**
 * 登录时要写的、要看懂的几样。只管文字，不碰网络。
 *
 * 报错的话里只有对面给的错误名，绝不带回应的原文：里面可能有令牌。
 */
internal object Tokens {
    /** 不到这么多秒就先换。 */
    private const val EARLY = 300

    /** 随机的一串，验证码和记号都用它。 */
    fun random(): String = plain(ByteArray(32).also(SecureRandom()::nextBytes))

    private fun plain(data: ByteArray) = data.toByteString().base64Url().trimEnd('=')

    fun challenge(verifier: String): String = plain(Digest.sha256(verifier.toByteArray()))

    fun form(vararg fields: Pair<String, String>): String = fields.joinToString("&") { (name, value) -> "${whole(name)}=${whole(value)}" }

    private fun whole(text: String) = encoded(text).replace("/", "%2F")

    /** 简化模式（如百度网盘公开客户端）直接在回调片段里返回访问令牌，不走 PKCE 授权码交换。 */
    fun isImplicit(service: Service): Boolean = service.extra["response_type"] == "token"

    /** 要在浏览器里打开的网页。 */
    fun page(service: Service, app: String, redirect: String, verifier: String, state: String): String {
        val extra = service.extra.filterKeys { it != "response_type" }.entries.sortedBy { it.key }.map { it.key to it.value }
        val base = if (isImplicit(service)) {
            listOf(
                "client_id" to app,
                "response_type" to "token",
                "redirect_uri" to redirect,
                "state" to state,
                "scope" to service.scope,
            )
        } else {
            listOf(
                "client_id" to app,
                "response_type" to "code",
                "redirect_uri" to redirect,
                "code_challenge" to challenge(verifier),
                "code_challenge_method" to "S256",
                "state" to state,
                "scope" to service.scope,
            )
        }
        return service.authorize + "?" + form(*(base + extra).toTypedArray())
    }

    /** 简化模式回调地址（`#access_token=…` 或本机回环转成的 `?access_token=…`）里的令牌。地址或 `state` 对不上返回空。 */
    fun implicit(address: String, redirect: String, state: String, at: Long, service: String, app: String): Grant? {
        val q = query(address)
        val f = fragment(address)
        val params = if (f.isNotEmpty()) f else q
        if (at(address) != at(redirect) || params["state"] != state) return null
        params["access_token"]?.takeIf { it.isNotEmpty() }?.let { access ->
            return Grant(
                Grant.Shape(
                    service = service,
                    app = app,
                    access = access,
                    refresh = null,
                    until = number(params, "expires_in")?.let { at + it },
                    account = null,
                    site = null,
                ),
            )
        }
        throw if (params["error"] == "access_denied" || params["error"] == "consent_required") cancelled() else expired(params["error"])
    }

    /** 登录好以后回来的那个地址里的授权码。地址、记号有一样对不上就是空的：不是我们发起的。 */
    fun code(address: String, redirect: String, state: String): String? {
        val query = query(address)
        if (at(address) != at(redirect) || query["state"] != state) return null
        query["code"]?.takeIf { it.isNotEmpty() }?.let { return it }
        throw if (query["error"] == "access_denied" || query["error"] == "consent_required") cancelled() else expired(query["error"])
    }

    /** 不带问号后面那一段的地址。只有主机的，末尾有没有斜杠都一样。 */
    private fun at(address: String): String = address.substringBefore('?').substringBefore('#').let { if (it.endsWith("/") && it.count { unit -> unit == '/' } == 3) it.dropLast(1) else it }

    private fun query(address: String): Map<String, String> = parsePairs(address.substringAfter('?', "").substringBefore('#'))

    private fun fragment(address: String): Map<String, String> = parsePairs(address.substringAfter('#', ""))

    private fun parsePairs(raw: String): Map<String, String> = raw.split('&').filter { it.indexOf('=') > 0 }.mapNotNull { part ->
        val name = decodedPlace(part.substringBefore('=')) ?: return@mapNotNull null
        decodedPlace(part.substringAfter('=').replace('+', ' '))?.let { name to it }
    }.toMap()

    fun exchange(app: String, code: String, redirect: String, verifier: String): String =
        form("client_id" to app, "grant_type" to "authorization_code", "code" to code, "redirect_uri" to redirect, "code_verifier" to verifier)

    fun refresh(app: String, refresh: String, scope: String? = null): String =
        if (scope == null) form("client_id" to app, "grant_type" to "refresh_token", "refresh_token" to refresh)
        else form("client_id" to app, "grant_type" to "refresh_token", "refresh_token" to refresh, "scope" to scope)

    /** 换回来的令牌。`at` 是这会儿，1970 年以来的秒数。`before` 是续之前的，没给新的续期令牌就接着用它的。 */
    fun read(body: ByteArray, at: Long, service: String, app: String, before: Grant? = null): Grant {
        val answer = answer(body)
        val access = answer["access_token"]?.takeIf { it.isNotEmpty() } ?: throw expired(answer["error"])
        val refresh = answer["refresh_token"]?.takeIf { it.isNotEmpty() } ?: before?.inside?.refresh
        val account = answer["account_id"]?.takeIf { it.isNotEmpty() } ?: before?.inside?.account
        return Grant(
            Grant.Shape(
                service = service,
                app = app,
                access = access,
                refresh = refresh,
                until = number(answer, "expires_in")?.let { at + it },
                account = account,
                site = before?.inside?.site,
            ),
        )
    }

    /** 要一台 SharePoint 的令牌时写的权限：登记时勾了哪些就是哪些。一次只能要一台主机的。 */
    fun site(host: String): String = "https://$host/.default offline_access"

    /** 换回来的是一台 SharePoint 的：接口用的那一张不动，新的续期令牌接过来。 */
    fun site(body: ByteArray, at: Long, host: String, before: Grant): Grant {
        val answer = answer(body)
        val access = answer["access_token"]?.takeIf { it.isNotEmpty() } ?: throw denied(answer["error"], isConsent(body, answer))
        val refresh = answer["refresh_token"]?.takeIf { it.isNotEmpty() } ?: before.inside.refresh
        return Grant(
            before.inside.copy(
                refresh = refresh,
                site = Grant.Site(host, access, number(answer, "expires_in")?.let { at + it }),
            ),
        )
    }

    private fun denied(error: String?, isConsent: Boolean): Trouble = when {
        error == null -> Trouble(Trouble.Code.BadServer, "登录的服务器回的看不懂")
        error == "server_error" || error == "temporarily_unavailable" -> expired(error)
        (error == "invalid_grant" || error == "interaction_required") && !isConsent -> expired(error)
        else -> barred()
    }

    private fun isConsent(body: ByteArray, answer: Map<String, String>): Boolean {
        if (answer["suberror"] == "consent_required" || answer["error_description"]?.startsWith("AADSTS65001") == true) return true
        val page = TextCodec.strictly(body, Charsets.UTF_8)?.let { Json.read(it) as? Map<*, *> } ?: return false
        val codes = page["error_codes"] as? List<*> ?: return false
        return codes.any { (it as? Number)?.toLong() == 65001L }
    }

    fun barred() = Trouble(Trouble.Code.BadCredentials, "这个单位账号要先允许 Markio 写 SharePoint")

    fun elsewhere() = Trouble(Trouble.Code.BadCredentials, "换了地方，要重新登录")

    private fun number(answer: Map<String, String>, name: String): Long? = answer[name]?.toDoubleOrNull()?.takeIf { it > 0 && it < 1e12 }?.toLong()

    /** 回应里第一层的几样。原文、出错的位置都不往外带。 */
    private fun answer(body: ByteArray): Map<String, String> {
        val page = TextCodec.strictly(body, Charsets.UTF_8)?.let { Json.read(it) as? Map<*, *> } ?: throw Trouble(Trouble.Code.BadServer, "登录的服务器回的看不懂")
        return page.entries.filter { it.value is String || it.value is Number }.associate { "${it.key}" to "${it.value}" }
    }

    /** 该先换了。不知道什么时候到期的，等它说不行再换。 */
    fun isDue(until: Long?, at: Long): Boolean = until != null && until - at <= EARLY

    /** 设备码那种登录问了一次以后，还要等多久再问。空的是成了，`body` 里就是令牌。 */
    fun pause(body: ByteArray, interval: Int): Int? {
        val answer = answer(body)
        return when (val error = answer["error"]) {
            null -> null
            "authorization_pending" -> interval
            "slow_down" -> number(answer, "interval")?.let { maxOf(it.toInt(), interval) } ?: (interval + 5)
            "expired_token" -> throw late()
            "access_denied", "authorization_declined" -> throw cancelled()
            else -> throw expired(error)
        }
    }

    /** 对面给的几位字。`at` 是这会儿，1970 年以来的秒数。 */
    fun device(body: ByteArray, at: Long, service: String, app: String): DeviceCode {
        val answer = answer(body)
        val code = answer["device_code"].orEmpty()
        val words = answer["user_code"].orEmpty()
        if (code.isEmpty() || words.isEmpty()) throw expired(answer["error"])
        // 要在浏览器里打开的，只认网页。
        val page: HttpUrl? = answer["verification_uri"]?.toHttpUrlOrNull()
        if (page?.isHttps != true) throw Trouble(Trouble.Code.BadServer, "登录的服务器回的看不懂")
        return DeviceCode(words, "$page", at + (number(answer, "expires_in") ?: 900), service, app, code, number(answer, "interval")?.toInt() ?: 5)
    }

    fun cancelled() = Trouble(Trouble.Code.Cancelled, "没有同意登录")

    fun late() = Trouble(Trouble.Code.Slow, "等太久，这几位字已经过期了，重新来一次")

    /** 要重新登录。服务器自己出了错的不算。 */
    fun expired(error: String? = null): Trouble = when {
        error == "server_error" || error == "temporarily_unavailable" -> Trouble(Trouble.Code.BadServer, "登录的服务器出错了（$error）")
        // 编号填错了，重新登录多少次都没用。
        error == "invalid_client" || error == "unauthorized_client" || error == "incorrect_client_credentials" -> Trouble(Trouble.Code.BadCredentials, "应用编号不对（$error）")
        error == "device_flow_disabled" -> Trouble(Trouble.Code.BadCredentials, "这个应用编号没有打开设备码登录")
        !error.isNullOrEmpty() && error.length < 60 && error.all { it in 'a'..'z' || it == '_' } -> Trouble(Trouble.Code.BadCredentials, "要重新登录（$error）")
        else -> Trouble(Trouble.Code.BadCredentials, "要重新登录")
    }
}
