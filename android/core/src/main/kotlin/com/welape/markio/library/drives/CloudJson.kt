package com.welape.markio.library.drives

import com.welape.markio.library.Json
import com.welape.markio.library.Trouble
import com.welape.markio.text.TextCodec
import java.net.URI
import java.net.URISyntaxException
import java.time.Instant
import java.time.OffsetDateTime
import java.time.format.DateTimeParseException
import java.util.Locale
import kotlin.math.truncate
import okhttp3.HttpUrl
import okhttp3.HttpUrl.Companion.toHttpUrlOrNull

/** 对面回的、要给对面写的 JSON。看不懂的一律当成服务器回坏了，绝不当成里面没有东西。 */
internal class CloudJson(val raw: Any) {
    val map: Map<*, *>? get() = raw as? Map<*, *>

    /** 没有、是 `null`、自己不是对象的，都是空的。 */
    fun get(name: String): CloudJson? {
        val dict = map ?: return null
        val value = dict[name] ?: return null
        return CloudJson(value)
    }

    fun text(name: String): String? = get(name)?.raw as? String

    fun long(name: String): Long? {
        val num = get(name)?.raw as? Number ?: return null
        val value = num.toDouble()
        if (!value.isFinite() || value < Long.MIN_VALUE.toDouble() || value > Long.MAX_VALUE.toDouble() || truncate(value) != value) return null
        return value.toLong()
    }

    fun int(name: String): Int? = long(name)?.takeIf { it in Int.MIN_VALUE..Int.MAX_VALUE }?.toInt()

    fun double(name: String): Double? {
        val num = get(name)?.raw as? Number ?: return null
        return num.toDouble().takeIf { it.isFinite() }
    }

    fun flag(name: String): Boolean? = get(name)?.raw as? Boolean

    /** 一串元素。不是一串就报错：少了这一项和里面是空的，是两回事。 */
    fun array(name: String): List<*> = get(name)?.raw as? List<*> ?: throw broken()

    fun list(name: String): List<CloudJson> = array(name).map { CloudJson(it ?: throw broken()) }

    fun date(name: String): Instant? = text(name)?.let(Iso8601::read)

    companion object {
        fun broken() = Trouble(Trouble.Code.BadServer, "服务器的回应不完整")

        /** 整个是一个对象，不是就报错。 */
        fun read(body: ByteArray): CloudJson = maybe(body) ?: throw broken()

        /** 不是对象就是空的。报错的原因常常不是 JSON，用这个看。 */
        fun maybe(body: ByteArray): CloudJson? {
            if (body.isEmpty()) return null
            val text = TextCodec.strictly(body, Charsets.UTF_8) ?: return null
            val obj = Json.read(text) as? Map<*, *> ?: return null
            return CloudJson(obj)
        }

        /** 写成带引号的一段。`isPlain` 只用 ASCII，放在头里的才要：别的字写成 `\u` 加四位，四个字节的写成两截。 */
        fun quote(text: String, isPlain: Boolean = false): String {
            val out = StringBuilder(text.length + 2)
            out.append('"')
            for (unit in text) {
                val code = unit.code
                when {
                    unit == '"' -> out.append("\\\"")
                    unit == '\\' -> out.append("\\\\")
                    code < 0x20 || unit.isSurrogate() || (isPlain && code >= 0x7f) -> out.append("\\u").append("%04x".format(code))
                    else -> out.append(unit)
                }
            }
            out.append('"')
            return out.toString()
        }
    }
}

internal object Iso8601 {
    fun read(text: String): Instant? = try {
        Instant.parse(text)
    } catch (_: DateTimeParseException) {
        try {
            OffsetDateTime.parse(text).toInstant()
        } catch (_: DateTimeParseException) {
            null
        }
    }
}

/** 已经编好码的网址，一个字都不许系统再改：签过名的，改了对面就不认；名字也可能变成另一个。看不懂就是空的。 */
internal fun percentExact(text: String): HttpUrl? {
    if (text.isEmpty()) return null
    val uri = try {
        URI(text)
    } catch (_: URISyntaxException) {
        return null
    }
    val scheme = uri.scheme?.lowercase(Locale.ROOT)
    if ((scheme != "http" && scheme != "https") || uri.host.isNullOrEmpty()) return null
    return text.toHttpUrlOrNull()
}

/** 连斜杠也编码，百分号十六进制用大写。 */
internal fun percentEncodeAll(text: String): String {
    val digits = "0123456789ABCDEF"
    val bytes = text.toByteArray(Charsets.UTF_8)
    val out = StringBuilder(bytes.size * 3)
    for (b in bytes) {
        val code = b.toInt() and 0xff
        val ch = code.toChar()
        if (ch in '0'..'9' || ch in 'A'..'Z' || ch in 'a'..'z' || ch == '-' || ch == '.' || ch == '_' || ch == '~') {
            out.append(ch)
        } else {
            out.append('%').append(digits[code ushr 4]).append(digits[code and 0x0f])
        }
    }
    return out.toString()
}
