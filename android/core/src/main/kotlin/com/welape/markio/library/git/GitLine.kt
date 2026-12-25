package com.welape.markio.library.git

import com.welape.markio.library.HttpReply
import com.welape.markio.library.HttpRequest
import com.welape.markio.library.Json
import com.welape.markio.library.Refused
import com.welape.markio.library.Transport
import com.welape.markio.library.Trouble
import com.welape.markio.library.Web
import com.welape.markio.library.pour
import com.welape.markio.library.signin.Key
import com.welape.markio.library.signin.Services
import java.io.ByteArrayOutputStream
import okhttp3.HttpUrl
import okhttp3.HttpUrl.Companion.toHttpUrl
import okhttp3.HttpUrl.Companion.toHttpUrlOrNull
import okio.ByteString.Companion.encodeUtf8

/** 和一台 Git 服务器说话：打招呼、带凭据、跟着跳转。密码往哪里送，只在这里定。 */
internal class GitLine(
    address: String,
    /** 哪个账号，没填的照各家的写法来。 */
    val user: String, private val key: Key, private val transport: Transport,
) {
    /** 打过招呼以后知道的：真正用的地址，和对面会什么。 */
    data class Home(
        val address: String, val format: String, val canFilter: Boolean, val tellsUnborn: Boolean,
        /** 不加密的地址，要过密码。记下来，下次不用先碰一次壁。 */
        val asksKey: Boolean = false,
    ) {
        val talents: GitTalents get() = GitTalents(GitFormat.named(format)!!, canFilter, tellsUnborn)

        fun written(): String = Json.write(mapOf("address" to address, "format" to format, "canFilter" to canFilter, "tellsUnborn" to tellsUnborn, "asksKey" to asksKey))

        companion object {
            fun read(text: String): Home? {
                val all = Json.read(text) as? Map<*, *> ?: return null
                return Home(
                    all["address"] as? String ?: return null, (all["format"] as? String)?.takeIf { GitFormat.named(it) != null } ?: return null,
                    all["canFilter"] == true, all["tellsUnborn"] == true, all["asksKey"] == true,
                ).takeIf { it.address.toHttpUrlOrNull() != null }
            }
        }
    }

    // 这几家都有加密的门，写成不加密的多半是随手抄来的。
    /** 说好的地址，名单里记的也是它。 */
    var address: String = if (Services.forRepo(address) != null) safe(address) else address
        private set
    val host: String get() = address.toHttpUrl().host

    var home: Home? = null
        private set

    /** 知道了新的就告诉它，记进账本。还没连上的时候没有。 */
    private var remember: ((Home) -> Unit)? = null

    /** 去过加密的那一边了，以后只走那边。 */
    private var isSafe = false

    /** 不加密的那一边要过密码。没要过的不给。 */
    private var asksKey = false

    /** 接着上次的来。 */
    fun recall(home: Home?, remember: (Home) -> Unit) {
        this.remember = remember
        this.home = home
        if (home != null && isSafe(home.address)) isSafe = true
        if (home?.asksKey == true && !isSafe) asksKey = true
    }

    fun forgetHome() {
        home = null
    }

    private fun settle(found: Home): Home {
        home = found
        remember?.invoke(found)
        return found
    }

    /** 是不是说好的那一处。端口不同的可能是别人的；从不加密的升到加密的，还算是它。 */
    private fun isOwn(url: HttpUrl): Boolean = GitAddress.hop(address.toHttpUrl(), url).second

    /** 说好的那一处有加密的门。搬到别处去了的不算。 */
    private fun isSafe(address: String): Boolean = address.toHttpUrl().let { it.isHttps && isOwn(it) }

    /** 带上凭据送出去。不认就换一次令牌再问一次。跳转不跟，由叫的人看。`take` 是成了以后一边收一边交给谁。 */
    private suspend fun speak(request: HttpRequest, take: ((ByteArray, Int) -> Unit)? = null): HttpReply {
        suspend fun send(secret: String): HttpReply {
            val headers = HashMap(request.headers)
            headers["Accept-Encoding"] = "identity"
            if (secret.isNotEmpty() && (request.url.isHttps || asksKey)) headers["Authorization"] = "Basic " + "${GitAddress.userFor(host, user, key.isGrant)}:$secret".encodeUtf8().base64()
            val signed = request.with(headers = headers)
            return if (take == null) transport.send(signed) else transport.pour(signed, take)
        }
        if (!isOwn(request.url)) {
            // 搬到别处去了：公开的照样看得到，密码一次都不带。
            val there = send("")
            if (there.status in setOf(401, 403, 404)) throw Trouble(Trouble.Code.BadCredentials, "这个仓库搬到了 ${request.url.door}，密码没有带过去。请直接填那个地址")
            return there
        }
        // 登录换来的只给它自己那一家，也只走加密的门。
        val service = key.serviceId
        if (service != null && (!request.url.isHttps || Services.forRepo(address)?.id != service)) throw Trouble(Trouble.Code.BadCredentials, "换了地方，要重新登录")
        val secret = key.ready()
        var reply = send(secret)
        if (reply.status != 401) return reply
        if (!request.url.isHttps && !asksKey && secret.isNotEmpty() && reply.headers["www-authenticate"]?.contains("basic", ignoreCase = true) == true) {
            asksKey = true
            home?.let { settle(it.copy(asksKey = true)) }
            reply = send(secret)
        }
        if (reply.status == 401) key.again(secret)?.let { reply = send(it) }
        return if (reply.status == 401) throw key.rejected() else reply
    }

    /** 只是说几句话的，再长也就这么多，不照内存有多大算：拆成一行一行的要占好几倍。 */
    private suspend fun talk(request: HttpRequest): HttpReply {
        val body = ByteArrayOutputStream()
        val reply = speak(request) { bytes, count ->
            if (body.size() + count > MOST_WORDS) throw Web.tooLarge("对面的回应")
            body.write(bytes, 0, count)
        }
        return if (reply.isDone) HttpReply(reply.status, reply.headers, body.toByteArray()) else reply
    }

    private fun failed(reply: HttpReply, doing: String): Trouble = when (reply.status) {
        403 -> Trouble(Trouble.Code.NoPermission, said(reply).let { if (it.isEmpty()) "服务器不许，看看令牌有没有这个仓库的权限" else "服务器不许：$it" })
        404, 410 -> Trouble(Trouble.Code.NotFound, "找不到这个仓库，也可能是没有权限看")
        else -> reply.refusal(doing).let { (it as? Refused)?.trouble ?: it as Trouble }
    }

    /** 回的是一两句话的，拿来给人看。网页不要。 */
    private fun said(reply: HttpReply): String =
        if (reply.headers["content-type"]?.startsWith("text/plain", ignoreCase = true) == true && reply.body.size < 2_000) GitWire.plain(String(reply.body)) else ""

    /** 打招呼。只在这一步跟着跳转，离开了说好的那一处就不带密码。返回真正用的地址和回应。 */
    private suspend fun greet(service: String, address: String): Pair<String, ByteArray> {
        var url = "$address${GitAddress.TAIL}?service=$service".toHttpUrl()
        repeat(5) {
            val reply = talk(HttpRequest("GET", url, mapOf("Git-Protocol" to "version=2")))
            if (reply.isDone) return "$url".substringBefore(GitAddress.TAIL) to reply.body
            val next = reply.headers["location"]?.let(url::resolve)
            if (reply.status !in setOf(301, 302, 303, 307, 308) || next == null) throw failed(reply, "连接仓库")
            if (!GitAddress.hop(url, next).first) {
                // 没登录就被带去登录页的。
                throw if (next.encodedPath.endsWith(GitAddress.TAIL)) Trouble(Trouble.Code.BadServer, "这个仓库搬到了 ${next.door}，没有跟过去。请直接填那个地址")
                else Trouble(Trouble.Code.NotFound, "找不到这个仓库，也可能是没有权限看")
            }
            url = next
        }
        throw Trouble(Trouble.Code.BadServer, "服务器让来回转个不停")
    }

    private suspend fun discover(): Home {
        // 去过加密的那边，就不再从不加密的门进：密码会明着送出去。
        val start = if (isSafe) safe(address) else address
        val (found, body) = try {
            greet(PULL, start)
        } catch (trouble: Trouble) {
            if (trouble.code != Trouble.Code.NotFound || !start.endsWith(".git", ignoreCase = true)) throw trouble
            try {
                // 有的地方不认这个尾巴。只记在“真正用的地址”里：来源的地址一变，就成了另一个仓库，以前的记录都不能用了。
                greet(PULL, start.dropLast(4))
            } catch (_: Trouble) {
                throw trouble
            }
        }
        if (isSafe(found)) isSafe = true
        // 还没连上的，名单里直接记加密的那个。
        if (isSafe && remember == null) address = safe(address)
        val talents = GitWire.greeting(body)
        return settle(Home(found, talents.format.label, talents.canFilter, talents.tellsUnborn, asksKey && !isSafe))
    }

    /** 有哪些分支。记着的地址不好使了，重新打一次招呼。`branch` 空的是全部。 */
    suspend fun refs(branch: String?): GitRefs {
        suspend fun ask(at: Home) = GitWire.readRefs(post(GitWire.askRefs(at.talents, branch)), at.talents.format)
        home?.let {
            try {
                return ask(it)
            } catch (trouble: Trouble) {
                if (trouble.code != Trouble.Code.BadServer && trouble.code != Trouble.Code.NotFound) throw trouble
            }
        }
        return ask(discover())
    }

    private fun pull(body: ByteArray) = HttpRequest(
        "POST", "${home!!.address}/$PULL".toHttpUrl(),
        mapOf("Content-Type" to "application/x-$PULL-request", "Accept" to "application/x-$PULL-result", "Git-Protocol" to "version=2"), body,
    )

    private suspend fun post(body: ByteArray): ByteArray = talk(pull(body)).let { if (it.isDone) it.body else throw failed(it, "取仓库里的东西") }

    /** 取一包东西，最多收 `most` 个字节。放在 [Spool] 里，看过一遍、核对过散列才算数。用完要关。 */
    suspend fun fetch(ask: ByteArray, most: Long = Spool.MOST, elsewhere: (String) -> GitItem? = { null }): GitPack {
        val spool = Spool(most = most)
        try {
            val unwrapping = GitWire.Unwrapping(spool)
            val reply = speak(pull(ask), unwrapping::feed)
            if (!reply.isDone) throw failed(reply, "取仓库里的东西")
            unwrapping.finish()
            return GitPack.open(spool, home!!.talents.format, elsewhere)
        } catch (error: Throwable) {
            spool.close()
            throw error
        }
    }

    // 推

    /** 让不让写，现在各条分支在哪里，它会什么。 */
    suspend fun greetForPush(): Pair<Map<String, String>, Set<String>> = GitWire.readPushing(greet(SEND, home!!.address).second)

    /** 推过去。说不清成没成的，结论是空的那一种；对面明说整个不收的抛 [Refused]。 */
    suspend fun push(cargo: Packing, branch: String): GitVerdict {
        val request = HttpRequest(
            "POST", "${home!!.address}/$SEND".toHttpUrl(), mapOf("Content-Type" to "application/x-$SEND-request", "Accept" to "application/x-$SEND-result"), cargo = cargo,
        )
        val reply = try {
            talk(request)
        } catch (trouble: Trouble) {
            if (trouble.isAway) return GitVerdict(null, why = trouble)
            throw trouble
        }
        if (reply.isDone) return GitWire.readPushed(reply.body, branch)
        // 对面明说不收，肯定没写进去。
        if (reply.status in 300..499 && reply.status != 408) throw Refused.No(failed(reply, "推送"))
        return GitVerdict(null, why = failed(reply, "推送"))
    }

    companion object {
        private const val PULL = "git-upload-pack"
        private const val SEND = "git-receive-pack"

        /** 二十万条分支也说得完。 */
        private const val MOST_WORDS = 16 shl 20

        /** 同一个仓库，从加密的门进去。 */
        private fun safe(address: String): String {
            val url = address.toHttpUrlOrNull() ?: return address
            return if (url.isHttps) address else "https://${url.name}${url.encodedPath}"
        }
    }
}
