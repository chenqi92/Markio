package com.welape.markio.ai

import com.welape.markio.library.HttpDate
import com.welape.markio.library.Json
import java.time.Duration
import java.time.Instant
import kotlin.math.ceil

/** 没成：怎么说给人听，要不要自己再试一次、等几秒。 */
data class Failure(val say: String, /** 对面的原话，人看了有用才有。 */ val more: String? = null, /** 空的就是不再自己试。 */ val wait: Int? = null) {
    /** 是账户的事，再问多少遍都一样。 */
    val isPoor: Boolean get() = say == EMPTY

    /** 连着对面的原话说成一句。 */
    val whole: String get() = listOfNotNull(say, more).joinToString("：")

    companion object {
        private const val EMPTY = "账户里的余额不够了"
        const val PAGE = "这个地址回的是网页，不是接口"
        const val SLOW = "等了很久，它没有回应"

        /** 填错了地址、要先登录的，回来的是一页网页。 */
        fun isPage(body: CharSequence): Boolean = body.trimStart('\uFEFF', ' ', '\t', '\r', '\n').startsWith("<")

        /** `status` 是 HTTP 状态，0 是连不上。`tries` 是已经自己试过几次。 */
        fun of(status: Int, body: String, after: String? = null, tries: Int = 0): Failure {
            val error = map(Json.read(body)).let { all -> all["error"].let { if (it is String) mapOf("message" to it) else map(it) }.ifEmpty { all } }
            val message = error.words("message")
            val about = "${error["code"]} ${error["type"]} $message".lowercase()
            val isPoor = POOR.any { it in about }
            val isLong = "context_length" in about || "maximum context" in about || "prompt is too long" in about || "context window" in about
            fun again(say: String): Failure = Failure(say, wait = wait(after, tries))
            return when {
                status == 0 -> again("连不上，看看网络和地址")
                status == 401 -> Failure("密钥不对，或者没有权限")
                status == 403 -> Failure("密钥不对，或者没有权限", shown(message))
                status == 402 || status in 400..499 && isPoor -> Failure(EMPTY)
                // 让去别处的不跟过去，密钥不能带到那里。
                status == 404 || status in 300..399 -> Failure("没有这个模型，或者地址不对")
                status == 408 -> Failure("对面太忙了，等一会儿再试")
                status == 413 || status in 400..499 && status != 429 && isLong -> Failure("太长了，它装不下")
                status == 429 -> again("问得太快了，等一会儿再试")
                status in 502..504 || status == 529 -> again("对面太忙了，等一会儿再试")
                status == 500 -> again("对面出错了，等一会儿再试")
                status >= 500 -> Failure("对面出错了，等一会儿再试")
                else -> Failure("它不认这个请求", shown(message))
            }
        }

        /** 流到一半说的错，折成差不多的 HTTP 状态，说法就都一样了。只有一句话、没说是哪一种的，把那句话给人看。 */
        fun of(code: String, message: String): Failure {
            if (code.isEmpty()) return Failure("对面出错了，等一会儿再试", shown(message))
            val status = code.toDoubleOrNull()?.toInt() ?: when {
                "overloaded" in code -> 529
                "rate_limit" in code -> 429
                "auth" in code || "api_key" in code -> 401
                "permission" in code -> 403
                "not_found" in code -> 404
                "billing" in code -> 402
                "too_large" in code -> 413
                "invalid" in code || "context" in code -> 400
                else -> 500
            }
            return of(status, Json.write(mapOf("error" to mapOf("code" to code, "message" to message)))).copy(wait = null)
        }

        private fun wait(after: String?, tries: Int): Int? {
            if (tries >= MOST_TRIES) return null
            val asked = after?.trim()?.let { text -> text.toDoubleOrNull()?.let { ceil(it).toInt() } ?: HttpDate.read(text)?.let { Duration.between(Instant.now(), it).seconds.toInt() } }
            return (asked?.coerceAtLeast(0) ?: if (tries == 0) 1 else 3).takeIf { it <= MOST_WAIT }
        }

        private fun shown(message: String) = message.trim().ifEmpty { null }?.let { if (it.length > 300) it.take(299) + "…" else it }

        /** 是账户的事，不是这个请求写得不对。 */
        private val POOR = listOf("insufficient_quota", "insufficient balance", "insufficient_balance", "credit balance", "arrearage", "欠费", "余额")
        private const val MOST_TRIES = 2
        private const val MOST_WAIT = 20
    }
}
