package com.welape.markio.library.signin

import com.welape.markio.library.Trouble
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.Deferred
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.async

/** 递给对面的凭据：人填的密码，或者会过期的令牌。一处来源只有这一个，所以同时只有一个人在换。 */
internal class Key(private val typed: String, private val signIn: SignIn, scope: CoroutineScope) {
    private class Turn(val host: String?, val job: Deferred<Boolean>)

    private val workScope = CoroutineScope(scope.coroutineContext + SupervisorJob(scope.coroutineContext[Job]))

    private var grant = Grant.of(typed)
    private var renewing: Turn? = null

    /** 换到了新的，还没存进密钥库。旧的已经作废，丢了就要重新登录，所以先留着，存好才用。 */
    private var isUnsaved = false
    private var unsavedHost: String? = null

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
    val isGrant: Boolean @Synchronized get() = grant != null

    /** 登录的是哪一家。人自己填的是空的。 */
    val serviceId: String? @Synchronized get() = grant?.serviceId

    /** 登录的是谁，对面给的编号。 */
    val account: String? @Synchronized get() = grant?.inside?.account

    /** 说过不带令牌不行的那台 SharePoint。没有就是空的。 */
    val host: String? @Synchronized get() = grant?.inside?.site?.host

    /** 要存进密钥库的那一份。 */
    val secret: String @Synchronized get() = grant?.secret ?: typed

    override fun toString() = "密码"

    /** 不认了以后说什么。 */
    fun rejected(): Trouble = if (isGrant) Tokens.expired() else Trouble(Trouble.Code.BadCredentials, "账号或令牌不对")

    /** 这会儿能用的。快到期的先换好。 */
    suspend fun ready(): String = take(host = null, refused = null) ?: typed

    /** 对面不认 `refused`：换一次，或者用别人刚换好的。没得换就是空的。 */
    suspend fun again(refused: String): String? = take(host = null, refused = refused)

    /** 只给那一台 SharePoint 用的。没得换就是空的。`host` 要先查过就是这个账号的盘在的那一台。 */
    suspend fun forHost(host: String, refused: String?): String? = take(host = host, refused = refused)

    private suspend fun take(host: String?, refused: String?): String? {
        var isDone = false
        while (true) {
            var found = false
            var immediate: String? = null
            var spare: String? = null
            val turn: Turn? = synchronized(this) {
                val inside = grant?.inside ?: run {
                    found = true
                    return@synchronized null
                }
                val time = signIn.now()
                val (access, until) = if (host != null) {
                    val site = inside.site
                    if (site != null && site.host == host) site.access to site.until else null to null
                } else {
                    inside.access to inside.until
                }
                if (renewing == null && !isUnsaved) {
                    if (access != null && (isDone || (access != refused && !Tokens.isDue(until, time)))) {
                        found = true
                        immediate = access
                        return@synchronized null
                    }
                    if (inside.refresh == null) {
                        found = true
                        immediate = if (refused == null) access else null
                        return@synchronized null
                    }
                }
                if (refused == null && !isUnsaved && until != null && until > time) spare = access
                joinLocked(host)
            }
            if (found) return immediate
            val active = turn ?: return null
            active.job.start()
            try {
                isDone = active.job.await() && active.host == host
            } catch (cancel: CancellationException) {
                throw cancel
            } catch (trouble: Trouble) {
                if (spare != null && (trouble.isAway || trouble.code == Trouble.Code.BadServer)) return spare
                if (active.host != host) {
                    isDone = false
                } else {
                    throw trouble
                }
            } catch (other: Throwable) {
                if (active.host != host) {
                    isDone = false
                } else {
                    throw other
                }
            }
        }
    }

    /** 正在换的那一次有了结果、新的存好了。没有在换的马上就好。 */
    suspend fun settled() {
        synchronized(this) { renewing?.job }?.join()
    }

    /** 锁着的时候叫。 */
    private fun joinLocked(host: String?): Turn {
        renewing?.let { return it }
        val target = if (isUnsaved) unsavedHost else host
        val job = workScope.async(start = CoroutineStart.LAZY) {
            try {
                var isFresh = false
                val old = synchronized(this@Key) { if (isUnsaved) null else grant }
                if (old != null) {
                    isFresh = true
                    val fresh = signIn.renew(old, target)
                    synchronized(this@Key) {
                        grant = fresh
                        isUnsaved = true
                        unsavedHost = target
                    }
                }
                val (currentSecret, listeners) = synchronized(this@Key) { secret to stores.values.toList() }
                listeners.forEach { it(currentSecret) }
                synchronized(this@Key) {
                    val flushed = unsavedHost
                    isUnsaved = false
                    unsavedHost = null
                    renewing = null
                    isFresh || flushed == target
                }
            } catch (error: Throwable) {
                synchronized(this@Key) { renewing = null }
                throw error
            }
        }
        return Turn(target, job).also { renewing = it }
    }
}
