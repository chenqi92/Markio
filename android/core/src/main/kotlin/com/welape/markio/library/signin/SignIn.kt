package com.welape.markio.library.signin

import com.welape.markio.library.HttpRequest
import com.welape.markio.library.Transport
import com.welape.markio.library.Trouble
import kotlinx.coroutines.delay
import okhttp3.HttpUrl.Companion.toHttpUrl

/** 到网页上去填的几位字。 */
class DeviceCode internal constructor(
    /** 给人看的那几位，像 `WDJB-MJHT`。 */
    val words: String,
    /** 去哪里填。 */
    val page: String,
    /** 到什么时候作废，1970 年以来的秒数。 */
    val until: Long,
    internal val service: String, internal val app: String, internal val code: String, internal val interval: Int,
) {
    /** 换令牌用的那一串不能印出来。 */
    override fun toString() = words
}

/** 和登录的服务器说话：换令牌、续令牌、要几位字。 */
internal class SignIn(
    private val transport: Transport,
    /** 这会儿，1970 年以来的秒数。 */
    val now: () -> Long = { System.currentTimeMillis() / 1_000 },
    /** 歇多少毫秒。 */
    val rest: suspend (Long) -> Unit = { delay(it) },
) {
    /** 名单里的编号空着的，要人填自己的。 */
    fun app(service: Service, app: String): String =
        service.app.ifEmpty { app.trim() }.ifEmpty { throw Trouble(Trouble.Code.BadCredentials, "还没有填 ${service.name} 的应用编号") }

    /** 拿网页上带回来的授权码换令牌。 */
    suspend fun exchange(service: Service, app: String, code: String, redirect: String, verifier: String): Grant =
        Tokens.read(ask(service.token, Tokens.exchange(app, code, redirect, verifier)), now(), service.id, app)

    /** 要几位字来。 */
    suspend fun code(service: Service, app: String): DeviceCode {
        val id = app(service, app)
        val address = service.device ?: throw Trouble(Trouble.Code.Other, "${service.name} 不能这样登录")
        val form = if (service.scope.isEmpty()) Tokens.form("client_id" to id) else Tokens.form("client_id" to id, "scope" to service.scope)
        return Tokens.device(ask(address, form), now(), service.id, id)
    }

    /** 等人在网页上填好。`turn` 包着每一次去问：问到了的几位字就作废了，要在它里面存好。 */
    suspend fun wait(code: DeviceCode, turn: suspend (ask: suspend () -> Grant?) -> Grant? = { it() }): Grant {
        val service = Services.find(code.service) ?: throw Tokens.expired()
        val form = Tokens.form("client_id" to code.app, "device_code" to code.code, "grant_type" to "urn:ietf:params:oauth:grant-type:device_code")
        var pause = code.interval
        while (true) {
            rest(pause * 1_000L)
            if (now() >= code.until) throw Tokens.late()
            val grant = turn {
                val body = try {
                    ask(service.token, form)
                } catch (trouble: Trouble) {
                    // 断一下网不要紧，这几位字还没过期。
                    if (trouble.isAway || trouble.code == Trouble.Code.BadServer) return@turn null
                    throw trouble
                }
                val next = Tokens.pause(body, pause) ?: return@turn Tokens.read(body, now(), service.id, code.app)
                pause = next
                null
            }
            if (grant != null) return grant
        }
    }

    /** 拿续期令牌换一套新的。`host` 是只要这一台 SharePoint 的，空的是换接口用的。 */
    suspend fun renew(old: Grant, host: String? = null): Grant {
        val service = Services.find(old.serviceId) ?: throw Tokens.expired()
        val refresh = old.inside.refresh ?: throw Tokens.expired()
        val scope = when {
            host != null -> Tokens.site(host)
            service.id == "onedrive" || service.id == Services.china.id -> service.scope
            else -> null
        }
        val body = ask(service.token, Tokens.refresh(old.inside.app, refresh, scope))
        val at = now()
        return if (host != null) Tokens.site(body, at, host, old) else Tokens.read(body, at, service.id, old.inside.app, old)
    }

    private suspend fun ask(address: String, form: String): ByteArray {
        val headers = mapOf("Accept" to "application/json", "Content-Type" to "application/x-www-form-urlencoded", "Accept-Encoding" to "identity")
        // 不跟着跳转：表单里有续期令牌，只能给说好的那一家。
        val reply = transport.send(HttpRequest("POST", address.toHttpUrl(), headers, form.toByteArray()))
        return when (reply.status) {
            429 -> throw Trouble(Trouble.Code.Offline, "问得太勤，登录的服务器让歇一会儿")
            in 300..399, 404, in 500..999 -> throw Trouble(Trouble.Code.BadServer, "登录的服务器出错了（${reply.status}）")
            else -> reply.body
        }
    }
}
