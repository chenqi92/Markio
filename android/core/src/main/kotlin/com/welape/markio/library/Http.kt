package com.welape.markio.library

import java.io.OutputStream
import java.time.DateTimeException
import java.time.Instant
import java.time.LocalDate
import java.time.ZoneOffset
import java.time.format.DateTimeFormatter
import java.util.Locale
import okhttp3.HttpUrl

internal class HttpRequest(
    val method: String, val url: HttpUrl, val headers: Map<String, String> = emptyMap(), val body: ByteArray? = null,
    /** 太大、不整个放在内存里的，给了它就不看 `body`。 */
    val cargo: Cargo? = null,
) {
    /** 要送出去多少字节。 */
    val size: Long get() = cargo?.size ?: body?.size?.toLong() ?: 0

    fun with(url: HttpUrl = this.url, headers: Map<String, String> = this.headers) = HttpRequest(method, url, headers, body, cargo)
}

/** 送的时候才一段一段读出来的正文。 */
internal interface Cargo {
    val size: Long
    fun pour(out: OutputStream)
}

internal class HttpReply(
    val status: Int,
    /** 名字都是小写。 */
    val headers: Map<String, String> = emptyMap(),
    val body: ByteArray = ByteArray(0),
) {
    val isDone: Boolean get() = status in 200..299

    /** 对面的钟。拿它和文件的时间比，两边的钟差多少都不要紧。 */
    val date: Instant get() = headers["date"]?.let(HttpDate::read) ?: Instant.now()

    /** 没做成的原因，一句能给人看的话。4xx 是对面明说不收，其余的说不清成没成。 */
    fun refusal(doing: String): Exception {
        if (status == 412) return Refused.Changed()
        val trouble = when (status) {
            401 -> Trouble(Trouble.Code.BadCredentials, "账号或密码不对")
            403 -> Trouble(Trouble.Code.NoPermission, "$doing：服务器不许（403）")
            404, 410 -> Trouble(Trouble.Code.NotFound, "$doing：找不到")
            413 -> Trouble(Trouble.Code.TooLarge, "$doing：文件太大，服务器不收")
            423 -> Trouble(Trouble.Code.Other, "$doing：正被别的程序占着，过一会儿再试")
            429 -> Trouble(Trouble.Code.Offline, "$doing：问得太勤，服务器让歇一会儿")
            507 -> Trouble(Trouble.Code.Other, "$doing：服务器上没有空间了")
            in 500..999 -> Trouble(Trouble.Code.BadServer, "$doing：服务器出错了（$status）")
            else -> Trouble(Trouble.Code.BadServer, "$doing：服务器的回应看不懂（$status）")
        }
        return if (status in 400..499 && status != 408 || status == 507) Refused.No(trouble) else trouble
    }
}

/** 把请求送出去，拿回应。测试时换成进程里的假服务器。 */
internal fun interface Transport {
    /** 不跟着跳转，不自己加账号。 */
    suspend fun send(request: HttpRequest): HttpReply
}

/** 写、删没成的原因里，引擎要分别对待的两种。其余的都是 [Trouble]。 */
internal sealed class Refused(message: String) : Exception(message) {
    abstract val trouble: Trouble

    /** 那里已经不是说好的那一版了。 */
    class Changed : Refused("刚刚在别处被改过") {
        override val trouble get() = Trouble(Trouble.Code.Other, "刚刚在别处被改过")
    }

    /** 对面说清楚了不收，东西肯定没写进去。 */
    class No(override val trouble: Trouble) : Refused(trouble.message)
}

/** 一边来一边给的。 */
internal interface Streaming : Transport {
    /**
     * 成了的先叫一声 `begin`，再一收到就交给 `take`，它说假就不收了；没成的整个收下来放在回应里。都在网络的线程上叫。
     *
     * `most` 是最多收多少，不给就照内存算。收下来不放在内存里的才给。
     */
    suspend fun stream(request: HttpRequest, begin: () -> Unit = {}, most: Long? = null, take: (ByteArray, Int) -> Boolean): HttpReply
}

/** 收到一点给一点。不会这样的（测试里的）整个收下来再给。 */
internal suspend fun Transport.pour(request: HttpRequest, take: (ByteArray, Int) -> Unit): HttpReply {
    if (this is Streaming) return stream(request, most = Long.MAX_VALUE) { bytes, count -> take(bytes, count).let { true } }
    return send(request).also { if (it.isDone) take(it.body, it.body.size) }
}

/** `Sun, 06 Nov 1994 08:49:37 GMT`，连同破折号隔开的老写法都自己拆：格式化器认得太死。 */
internal object HttpDate {
    private val months = listOf("Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec")
    private val writer = DateTimeFormatter.ofPattern("EEE, dd MMM uuuu HH:mm:ss 'GMT'", Locale.ENGLISH).withZone(ZoneOffset.UTC)

    fun read(text: String): Instant? {
        val parts = text.split(' ', ',', ':', '-').filter { it.isNotEmpty() }
        if (parts.size < 7) return null
        val month = months.indexOf(parts[2]) + 1
        val (day, year, hour, minute, second) = listOf(1, 3, 4, 5, 6).map { parts[it].toIntOrNull() ?: return null }
        // 老写法只有两位数的年份。
        val whole = if (year >= 100) year else if (year < 70) year + 2000 else year + 1900
        return try {
            LocalDate.of(whole, month, day).atStartOfDay(ZoneOffset.UTC).toInstant().plusSeconds(hour * 3_600L + minute * 60L + second)
        } catch (_: DateTimeException) {
            null
        }
    }

    fun write(date: Instant): String = writer.format(date)
}

/** 一台服务器：带上凭据，跟着跳转。`authorize` 给请求加上凭据，只对用户填的那台主机调用。 */
internal class Server(private val home: HttpUrl, private val transport: Transport, private val authorize: (HttpRequest) -> Map<String, String>) {
    suspend fun send(request: HttpRequest): HttpReply {
        var url = request.url
        repeat(6) {
            val plain = request.with(url, request.headers + ("Accept-Encoding" to "identity"))
            // 跳到别的主机就不带账号密码。
            val reply = transport.send(if (isHome(url)) plain.with(headers = plain.headers + authorize(plain)) else plain)
            if (reply.status !in jumps) return reply
            val next = reply.headers["location"]?.let(url::resolve) ?: return reply
            // 只有下载可以转到别处，很多网盘这么给下载地址。写的内容不能送到没说好的地方。
            if (!isHome(next) && request.method != "GET" || !next.isHttps && home.isHttps) {
                throw Trouble(Trouble.Code.BadServer, "服务器让转到 ${next.scheme}://${next.host}，没有跟过去。请直接填那个地址")
            }
            url = next
        }
        throw Trouble(Trouble.Code.BadServer, "服务器让来回转个不停")
    }

    private fun isHome(url: HttpUrl) = url.host == home.host && url.scheme == home.scheme && url.port == home.port

    private companion object {
        val jumps = setOf(301, 302, 303, 307, 308)
    }
}

/** 路径写进网址：不拿不准的一律编码，斜杠留着。 */
internal fun encoded(path: String): String {
    val out = StringBuilder(path.length * 2)
    for (byte in path.toByteArray()) {
        val code = byte.toInt() and 0xff
        val letter = code.toChar()
        if (letter in 'A'..'Z' || letter in 'a'..'z' || letter in '0'..'9' || letter in "-._~/") {
            out.append(letter)
        } else {
            out.append('%').append(HEX[code shr 4]).append(HEX[code and 15])
        }
    }
    return out.toString()
}

private const val HEX = "0123456789ABCDEF"

/** 把 `%E8%8C%B6` 换回字。写得不对、换出来不是文字的，是空的。 */
internal fun decodedPlace(text: String): String? {
    if ('%' !in text) return text
    val out = java.io.ByteArrayOutputStream(text.length)
    var at = 0
    while (at < text.length) {
        if (text[at] != '%') {
            val end = text.indexOf('%', at).let { if (it < 0) text.length else it }
            out.write(text.substring(at, end).toByteArray())
            at = end
            continue
        }
        val high = Character.digit(text.getOrElse(at + 1) { ' ' }, 16)
        val low = Character.digit(text.getOrElse(at + 2) { ' ' }, 16)
        if (high < 0 || low < 0) return null
        out.write(high * 16 + low)
        at += 3
    }
    return com.welape.markio.text.TextCodec.strictly(out.toByteArray(), Charsets.UTF_8)
}
