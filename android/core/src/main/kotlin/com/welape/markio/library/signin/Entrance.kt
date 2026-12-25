package com.welape.markio.library.signin

import com.welape.markio.library.Json
import com.welape.markio.library.SecretStore
import com.welape.markio.library.Trouble
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext

/**
 * 正在登录的那一次：去了网页还没回来的，和登录好了还没用上的。
 *
 * 都放在密钥库里。人在浏览器里的时候应用随时会被系统收走，回来也要接得上。
 */
internal class Entrance(private val secrets: SecretStore, private val signIn: SignIn) {
    private val lock = Mutex()

    // 去网页上登录

    /** 返回要用系统浏览器打开的网页。上一次没登完的就算了。`back` 是回来的地址，不给就照名单里的。 */
    fun start(service: Service, app: String, back: String? = null): String {
        val id = signIn.app(service, app)
        if (service.authorize == null || service.redirect == null) throw Trouble(Trouble.Code.Other, "${service.name} 不能在网页上登录")
        val redirect = back ?: service.redirect.replace("APP", id)
        val verifier = Tokens.random()
        val state = Tokens.random()
        secrets.set(null, DONE)
        secrets.set(Json.write(mapOf("service" to service.id, "app" to id, "verifier" to verifier, "state" to state, "redirect" to redirect, "until" to signIn.now() + LONGEST)), GOING)
        return Tokens.page(service, id, redirect, verifier, state)
    }

    /** 从网页上回来了，带着这个地址。不是我们发起的、早就用过的是空的，接着等。 */
    suspend fun finish(address: String): Grant? = lock.withLock {
        val going = going() ?: return null
        val service = Services.find(going["service"]) ?: return null
        val verifier = going["verifier"] ?: return null
        val redirect = going.getValue("redirect")
        val state = going.getValue("state")
        if (Tokens.isImplicit(service)) {
            val grant = try {
                Tokens.implicit(address, redirect, state, signIn.now(), service.id, going.getValue("app")) ?: return null
            } catch (trouble: Trouble) {
                drop(state)
                throw trouble
            }
            return done(grant, state)
        }
        val code = try {
            Tokens.code(address, redirect, state) ?: return null
        } catch (trouble: Trouble) {
            // 没有同意的，这一次就到此为止。
            drop(state)
            throw trouble
        }
        val grant = try {
            patiently { signIn.exchange(service, going.getValue("app"), code, redirect, verifier) }
        } catch (trouble: Trouble) {
            // 授权码只能用一次，要从头来。
            drop(state)
            throw trouble
        }
        done(grant, state)
    }

    /**
     * 从浏览器切回来的那一下，网络常常还没醒。断了的说不清送到没有：没送到的再试就成了，送到了的授权码反正已经作废，再试也不多丢什么。
     * 等太久的不试。
     */
    private suspend fun <T> patiently(work: suspend () -> T): T {
        for (pause in listOf(1_000L, 3_000L)) {
            try {
                return work()
            } catch (trouble: Trouble) {
                if (trouble.code != Trouble.Code.Offline) throw trouble
                signIn.rest(pause)
            }
        }
        return work()
    }

    // 填几位字登录

    suspend fun code(service: Service, app: String): DeviceCode {
        val code = signIn.code(service, app)
        secrets.set(null, DONE)
        secrets.set(
            Json.write(mapOf("service" to code.service, "app" to code.app, "code" to code.code, "words" to code.words, "page" to code.page, "interval" to code.interval, "until" to code.until)), GOING,
        )
        return code
    }

    /** 等人在网页上填好。不想等了随时能停；正好在问的那一次问完才停：对面一给令牌，几位字就作废了，回音不能丢。 */
    suspend fun wait(code: DeviceCode): Grant = try {
        signIn.wait(code) { ask ->
            withContext(NonCancellable) {
                // 刚停下的那一个可能还在问，等它问完；它要是问到了，就是这一份。
                lock.withLock { (if (stored()?.get("code") == code.code) null else done()) ?: ask()?.let { done(it, code.code) } }
            }
        }
    } catch (trouble: Trouble) {
        drop(code.code)
        throw trouble
    }

    /** 显示过、还没填好也没过期的那几位字。 */
    fun waiting(): DeviceCode? {
        val going = going() ?: return null
        return DeviceCode(
            going["words"] ?: return null, going.getValue("page"), going.getValue("until").toLong(), going.getValue("service"), going.getValue("app"), going.getValue("code"),
            going.getValue("interval").toInt(),
        )
    }

    // 登录好了

    private fun done(grant: Grant, mark: String): Grant {
        // 先放好再划掉：断在中间，最多是再登一次。
        secrets.set(grant.secret, DONE)
        drop(mark)
        return grant
    }

    /** `mark` 那一次到此为止。人又点过一次登录、等着的已经是另一次的，不动它。 */
    private fun drop(mark: String) {
        val going = stored() ?: return
        if (going["state"] == mark || going["code"] == mark) secrets.set(null, GOING)
    }

    /** 登录好了、还没用来连上的那一份。 */
    fun done(): Grant? = quietly(DONE)?.let(Grant::of)

    /** 看仓库的时候换过令牌，换成新的那一份。 */
    fun renewed(secret: String) {
        if (done() != null) secrets.set(secret, DONE)
    }

    /** 用它连上了一处，以后由那一处存着。 */
    fun used(secret: String) {
        if (done()?.secret == secret) secrets.set(null, DONE)
    }

    /** 不登了，登好了的也不要了。 */
    fun forget() {
        for (name in listOf(GOING, DONE)) if (quietly(name) != null) secrets.set(null, name)
    }

    /** 正等着的那一次。过期的不算。 */
    private fun going(): Map<String, String>? = stored()?.takeIf { signIn.now() < (it["until"]?.toLongOrNull() ?: return null) }

    /** 存着的那一次，过没过期都给。 */
    private fun stored(): Map<String, String>? = (quietly(GOING)?.let(Json::read) as? Map<*, *>)?.entries?.associate { (name, value) -> "$name" to if (value is Double) "${value.toLong()}" else "$value" }

    /** 钥匙没了、打不开的，当成没有。 */
    private fun quietly(name: String): String? = try {
        secrets.secret(name)
    } catch (_: Trouble) {
        null
    }

    private companion object {
        const val GOING = "sign-in"
        const val DONE = "signed-in"

        /** 一个小时还没回来的不等了。 */
        const val LONGEST = 3_600L
    }
}
