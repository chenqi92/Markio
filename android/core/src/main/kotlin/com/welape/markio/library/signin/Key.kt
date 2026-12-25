package com.welape.markio.library.signin

import com.welape.markio.library.Trouble
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.Deferred
import kotlinx.coroutines.async

/** 递给对面的凭据：人填的密码，或者会过期的令牌。一处来源只有这一个，所以同时只有一个人在换。 */
internal class Key(private val typed: String, private val signIn: SignIn, private val scope: CoroutineScope) {
    private var grant = Grant.of(typed)
    private var renewing: Deferred<String>? = null

    /** 换到了新的，还没存进密钥库。旧的已经作废，丢了就要重新登录，所以先留着，存好才用。 */
    private var isUnsaved = false

    /** 换到了新的存到哪里。还没定下是哪一处来源的时候没有。 */
    private val stores = LinkedHashMap<Any, (String) -> Unit>()

    /** `who` 是替谁存的，同一个再来就换掉。 */
    @Synchronized
    fun store(who: Any, save: (String) -> Unit) {
        stores[who] = save
    }

    /** 不替他存了：断开了、换了别的密码，晚到的不能把新的盖掉。 */
    @Synchronized
    fun leave(who: Any) {
        stores -= who
    }

    /** 是登录换来的。 */
    val isGrant: Boolean get() = grant != null

    /** 登录的是哪一家。人自己填的是空的。 */
    val serviceId: String? get() = grant?.serviceId

    /** 要存进密钥库的那一份。 */
    val secret: String @Synchronized get() = grant?.secret ?: typed

    override fun toString() = "密码"

    /** 不认了以后说什么。 */
    fun rejected(): Trouble = if (isGrant) Tokens.expired() else Trouble(Trouble.Code.BadCredentials, "账号或令牌不对")

    /** 这会儿能用的。快到期的先换好。 */
    suspend fun ready(): String {
        var spare: String? = null
        val turn = synchronized(this) {
            val inside = grant?.inside ?: return typed
            val now = signIn.now()
            if (renewing == null && !isUnsaved && (!Tokens.isDue(inside.until, now) || inside.refresh == null)) return inside.access
            if (!isUnsaved && inside.until != null && inside.until > now) spare = inside.access
            renew()
        }
        turn.start()
        return try {
            turn.await()
        } catch (trouble: Trouble) {
            // 没换成，旧的还有几分钟。
            spare?.takeIf { trouble.isAway || trouble.code == Trouble.Code.BadServer } ?: throw trouble
        }
    }

    /** 对面不认 `refused`：换一次，或者用别人刚换好的。没得换就是空的。 */
    suspend fun again(refused: String): String? {
        val turn = synchronized(this) {
            val inside = grant?.inside ?: return null
            if (renewing == null && !isUnsaved) {
                if (inside.access != refused) return inside.access
                if (inside.refresh == null) return null
            }
            renew()
        }
        turn.start()
        return turn.await()
    }

    /** 正在换的那一次有了结果、新的存好了。没有在换的马上就好。 */
    suspend fun settled() {
        synchronized(this) { renewing }?.join()
    }

    /** 开始换了就换到底，等的人走了也不停：对面一换，旧的两个都作废，回音不能丢。 */
    private fun renew(): Deferred<String> = renewing ?: scope.async(start = CoroutineStart.LAZY) {
        try {
            if (!isUnsaved) {
                val fresh = signIn.renew(grant!!)
                synchronized(this@Key) {
                    grant = fresh
                    isUnsaved = true
                }
            }
            synchronized(this@Key) { stores.values.toList() }.forEach { it(secret) }
            synchronized(this@Key) {
                isUnsaved = false
                grant!!.inside.access
            }
        } finally {
            synchronized(this@Key) { renewing = null }
        }
    }.also { renewing = it }
}
