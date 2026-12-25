package com.welape.markio.library

import java.time.Instant

/** 一次请求要出什么岔子。 */
sealed class Fault {
    /** 没到对面。 */
    data object Lost : Fault()

    /** 连上了，等很久也不回话。 */
    data object Silent : Fault()

    /** 对面做完了，回应丢了。 */
    data object ReplyLost : Fault()

    /** 只收到前半截就断了。 */
    data object Cut : Fault()

    /** 给一份登录页，状态还是 200。 */
    data object Login : Fault()

    /** 列目录列到一半断了，可是样子像完整的回应。 */
    data object HalfList : Fault()

    /** 声称一切正常，却说里面什么都没有。 */
    data object EmptyList : Fault()
    data class Status(val code: Int) : Fault()
    data class Slow(val seconds: Int, val code: Int) : Fault()
}

/** 对面的服务器，测试只需要知道这些。 */
internal abstract class FakeServer : Transport {
    private var plan: ((HttpRequest) -> Fault?)? = null
    private val seen = ArrayList<HttpRequest>()

    /** 看得见的文件。 */
    abstract val all: Map<String, String>
    abstract fun remote(over: Transport = this): Remote

    /** 这一个是不是在列目录。 */
    abstract fun isList(request: HttpRequest): Boolean

    /** 别的程序直接在服务器上改。 */
    abstract fun put(text: String, path: String)
    abstract fun delete(path: String)

    /** 接下来的请求照这个出岔子。 */
    fun fail(plan: ((HttpRequest) -> Fault?)?) = synchronized(this) { this.plan = plan }

    /** 收到过的请求。 */
    val requests: List<HttpRequest> get() = synchronized(this) { seen.toList() }

    fun forgetRequests() = synchronized(this) { seen.clear() }

    protected fun note(request: HttpRequest): Fault? = synchronized(this) {
        seen.add(request)
        plan?.invoke(request)
    }

    companion object {
        val login = HttpReply(200, mapOf("content-type" to "text/html"), "<html><body>请登录</body></html>".toByteArray())

        fun broken() = Trouble(Trouble.Code.Offline, "断了")
        fun silent() = Trouble(Trouble.Code.Slow, "等了很久")
    }
}

internal fun HttpRequest.header(name: String): String? = headers.entries.firstOrNull { it.key.equals(name, ignoreCase = true) }?.value

/** 请求去的是哪儿，写成人看得懂的样子。 */
internal val HttpRequest.place: String get() = decodedPlace(url.encodedPath) ?: url.encodedPath

/** 测试里自己拨的钟。 */
class Clock(var now: Instant = Instant.ofEpochSecond(Instant.now().epochSecond + 100)) {
    fun skip(seconds: Number) {
        now = now.plusMillis((seconds.toDouble() * 1_000).toLong())
    }
}
