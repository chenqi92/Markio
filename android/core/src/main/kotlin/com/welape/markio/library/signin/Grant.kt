package com.welape.markio.library.signin

import com.welape.markio.library.Json

/** 登录换来的。把 [secret] 当密码交给 `addRemote`、`reconnect` 就行，不要显示、不要记下来。 */
class Grant internal constructor(internal val inside: Shape) {
    /** 存进密钥库的样子。 */
    internal data class Shape(
        val service: String, val app: String, val access: String, val refresh: String? = null,
        /** 到什么时候，1970 年以来的秒数。没说的是空的。 */
        val until: Long? = null,
    ) {
        /** 打印出来也看不见里面。 */
        override fun toString() = "令牌"
    }

    val serviceId: String get() = inside.service

    /** 交给库的那一份。 */
    val secret: String
        get() = Json.write(linkedMapOf("service" to inside.service, "app" to inside.app, "access" to inside.access, "refresh" to inside.refresh, "until" to inside.until).filterValues { it != null })

    override fun toString() = "令牌"

    internal companion object {
        private const val MARK = "{\"service\":"

        /** 不是登录换来的，是人自己填的密码、令牌，就是空的。 */
        fun of(secret: String): Grant? {
            if (!secret.startsWith(MARK)) return null
            val all = Json.read(secret) as? Map<*, *> ?: return null
            return Grant(
                Shape(
                    all["service"] as? String ?: return null, all["app"] as? String ?: return null, all["access"] as? String ?: return null, all["refresh"] as? String,
                    (all["until"] as? Number)?.toLong(),
                ),
            )
        }
    }
}
