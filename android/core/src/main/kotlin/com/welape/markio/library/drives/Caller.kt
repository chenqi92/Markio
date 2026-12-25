package com.welape.markio.library.drives

import com.welape.markio.library.CloudFolder
import com.welape.markio.library.HttpDate
import com.welape.markio.library.HttpReply
import com.welape.markio.library.HttpRequest
import com.welape.markio.library.Refused
import com.welape.markio.library.Server
import com.welape.markio.library.Transport
import com.welape.markio.library.Trouble
import com.welape.markio.library.signin.Key
import com.welape.markio.library.signin.Tokens
import java.time.Duration
import java.util.Locale
import kotlin.math.ceil
import kotlin.math.pow
import kotlinx.coroutines.delay
import okhttp3.HttpUrl
import okhttp3.HttpUrl.Companion.toHttpUrl

/** 连上之前能一层一层点着挑文件夹的。 */
internal interface Browsing {
    /** 这一层里有哪些文件夹。 */
    suspend fun folders(): List<CloudFolder>
    suspend fun makeFolder(name: String): CloudFolder
}

/** 能挂着等它说变了的。 */
internal interface Listening {
    /** 列过一遍，有得等了。 */
    val isReady: Boolean

    /** 等到变了、等久了都会回来。返回变了没有，和下次再问之前要歇多少秒。 */
    suspend fun listen(): Pair<Boolean, Double>
}

/** 对面让歇一会儿的时候，整处来源都不再问：接着问的也算次数，只会歇得更久。 */
internal class Breather(
    private val name: String,
    var clock: () -> Double = { 1.0 + (System.nanoTime() - EPOCH) / 1_000_000_000.0 },
) {
    private val gate = Any()
    private var until = 0.0
    private var times = 0

    /** 还在歇着的，一个字节都不往外送。 */
    fun check() = synchronized(gate) {
        val left = until - clock()
        if (left > 0) throw busy(left)
    }

    /** 对面说太快了。`told` 是它说歇几秒。 */
    fun take(told: Double?): Trouble = synchronized(gate) {
        val now = clock()
        val isResting = until > now
        if (!isResting) {
            times = if (until > 0 && (now - until) <= LONGEST) times + 1 else 1
        }
        if (told != null || !isResting) {
            val raw = told ?: minOf(FIRST * 2.0.pow((minOf(times, 10) - 1).toDouble()), LONGEST)
            val wait = raw.coerceIn(1.0, LIMIT)
            until = maxOf(until, now + wait)
        }
        busy(maxOf(0.0, until - now))
    }

    private fun busy(wait: Double): Trouble =
        Trouble(Trouble.Code.Busy, "$name 让歇一会儿，过 ${ceil(wait).toLong()} 秒再试", wait = wait)

    private companion object {
        const val FIRST = 5.0
        const val LONGEST = 300.0
        const val LIMIT = 6 * 3_600.0
        val EPOCH = System.nanoTime()
    }
}

/** 和一家网盘说话：带上令牌，不认了换一次再问；让歇就歇。 */
internal class Caller(
    private val name: String,
    private val service: String,
    private val key: Key,
    private val transport: Transport,
    hosts: List<String>,
) {
    private val hosts = hosts.mapTo(HashSet()) { it.lowercase(Locale.ROOT) }
    private val gate = Any()
    var breather = Breather(name)

    /** 单位的盘在哪一台 SharePoint 上。问不出来的是空的。只有 OneDrive 有。 */
    var homeFinder: (suspend () -> String?)? = null

    /** 那一家的 SharePoint 都叫这个结尾。 */
    var family: String = ""

    /** 刚换来，头一次用就被退回来的那一张。 */
    private var spurned: String? = null

    /** 问到过的，不用再问。 */
    private var cachedHome: String? = null

    /** 带着令牌问。 */
    suspend fun ask(request: HttpRequest, isFollowing: Boolean = true): HttpReply {
        breather.check()
        if (key.serviceId != service) throw Tokens.elsewhere()
        if (!isOurs(request.url)) throw Trouble(Trouble.Code.BadServer, "$name 给的地址指到别处去了，没有跟过去")
        val secret = key.ready()
        var reply = go(request, secret, isFollowing)
        if (reply.status == 401) {
            key.again(secret)?.let { fresh -> reply = go(request, fresh, isFollowing) }
        }
        if (reply.status == 401) throw key.rejected()
        return heard(reply)
    }

    private suspend fun go(request: HttpRequest, secret: String, isFollowing: Boolean): HttpReply {
        if (!isFollowing) return transport.send(signed(request, secret))
        val authority = "${request.url.scheme}://${request.url.host}${if (request.url.port == HttpUrl.defaultPort(request.url.scheme)) "" else ":${request.url.port}"}".toHttpUrl()
        val server = Server(authority, transport) { mapOf("Authorization" to "Bearer $secret") }
        return server.send(request)
    }

    /** 取内容：有的直接给，有的转到接口自己的地址（照带令牌），有的转到自己就是凭据的地址，单位的转到那台 SharePoint。 */
    suspend fun fetch(initial: HttpRequest): HttpReply {
        var ask = initial.with(headers = initial.headers + ("Accept-Encoding" to "identity"))
        repeat(6) {
            val ours = isOurs(ask.url)
            val reply = if (ours) ask(ask, isFollowing = false) else bare(ask)
            if (reply.status == 401 && !ours) {
                throw Refused.No(Trouble(Trouble.Code.BadServer, "${ask.url.host} 不让取，下次再试"))
            }
            val to = reply.headers["location"]
            if (reply.status !in JUMPS || to == null) return reply
            val next = if ("://" in to) percentExact(to) else ask.url.resolve(to)?.let { percentExact(it.toString()) }
            ask = ask.with(url = next ?: throw CloudJson.broken())
        }
        throw Trouble(Trouble.Code.BadServer, "服务器让来回转个不停")
    }

    /** 不带令牌的：上传、下载的地址本身就是凭据，带了反而不认。单位的盘以后不给这种地址，要带那台 SharePoint 自己的令牌。 */
    suspend fun bare(request: HttpRequest): HttpReply {
        breather.check()
        if (!request.url.isHttps) throw Trouble(Trouble.Code.BadServer, "$name 给的地址不加密，没有跟过去")
        val hostLower = request.url.host.lowercase(Locale.ROOT)
        val query = request.url.encodedQuery.orEmpty()
        val knownHost = key.host
        val isKnown = isSite(request.url) && knownHost?.lowercase(Locale.ROOT) == hostLower && !query.contains("tempauth=", ignoreCase = true)
        val secret = if (isKnown) key.forHost(knownHost!!, refused = null) else null
        var reply = transport.send(signed(request, secret))
        if (reply.status == 401 && isHome(request.url)) {
            if (secret != null && synchronized(gate) { spurned == secret }) throw Tokens.barred()
            val fresh = key.forHost(hostLower, refused = secret) ?: return heard(reply)
            reply = transport.send(signed(request, fresh))
            synchronized(gate) { spurned = if (reply.status == 401) fresh else null }
        } else if (secret != null && reply.status != 401) {
            synchronized(gate) { spurned = null }
        }
        return heard(reply)
    }

    /** 样子像那一家的 SharePoint。 */
    private fun isSite(url: HttpUrl): Boolean {
        if (family.isEmpty() || !url.isHttps || url.port != 443 || url.encodedUsername.isNotEmpty() || url.encodedPassword.isNotEmpty()) return false
        val host = url.host.lowercase(Locale.ROOT)
        return host.length > family.length && host.endsWith(family.lowercase(Locale.ROOT))
    }

    /** 就是这个账号的盘在的那一台。光看名字像不行：别的单位的也是这个结尾。 */
    private suspend fun isHome(url: HttpUrl): Boolean {
        val finder = homeFinder
        if (!isSite(url) || finder == null) return false
        val known = synchronized(gate) { cachedHome }
        val target = known ?: finder()?.also { fetched -> synchronized(gate) { cachedHome = fetched } } ?: return false
        return url.host.equals(target, ignoreCase = true)
    }

    fun isOurs(url: HttpUrl): Boolean =
        url.isHttps && url.port == 443 && url.encodedUsername.isEmpty() && url.encodedPassword.isEmpty() && url.host.lowercase(Locale.ROOT) in hosts

    private fun heard(reply: HttpReply): HttpReply {
        if (reply.status == 429 || reply.status == 503) throw breather.take(told(reply))
        return reply
    }

    /** 对面换了一种说法让歇一会儿。 */
    fun rest(): Trouble = breather.take(null)

    companion object {
        private val JUMPS = setOf(301, 302, 303, 307, 308)

        private fun signed(request: HttpRequest, secret: String?): HttpRequest {
            if (secret == null) return request
            val filtered = request.headers.filterKeys { !it.equals("authorization", ignoreCase = true) }
            return request.with(headers = filtered + ("Authorization" to "Bearer $secret"))
        }

        /** 断了、对面出了岔子，隔一会儿再试同一片，一次比一次久。 */
        suspend fun pause(times: Int) {
            delay(100L shl minOf(times, 6))
        }

        /** 让歇多久，没说的是空的。有的写秒数，有的写时刻，有的写在正文里。 */
        private fun told(reply: HttpReply): Double? {
            reply.headers["retry-after"]?.trim()?.let { text ->
                if (text.isNotEmpty() && text.all { it in '0'..'9' || it == '.' }) {
                    text.toDoubleOrNull()?.takeIf { it.isFinite() }?.let { return minOf(it, 1_000_000.0) }
                }
                HttpDate.read(text)?.let { date ->
                    return Duration.between(reply.date, date).toMillis() / 1_000.0
                }
            }
            CloudJson.maybe(reply.body)?.get("error")?.double("retry_after")?.let { said ->
                return said.coerceIn(0.0, 1_000_000.0)
            }
            return null
        }
    }
}
