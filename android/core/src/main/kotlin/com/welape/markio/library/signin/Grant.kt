package com.welape.markio.library.signin

import com.welape.markio.library.Json

/** 登录换来的。把 [secret] 当密码交给 `addRemote`、`reconnect` 就行，不要显示、不要记下来。 */
class Grant internal constructor(internal val inside: Shape) {
    /** 只给那一台 SharePoint 用的令牌。 */
    internal data class Site(
        val host: String,
        val access: String,
        val until: Long? = null,
    ) {
        override fun toString() = "令牌"
    }

    /** 存进密钥库的样子。 */
    internal data class Shape(
        val service: String,
        val app: String,
        val access: String,
        val refresh: String? = null,
        /** 到什么时候，1970 年以来的秒数。没说的是空的。 */
        val until: Long? = null,
        val account: String? = null,
        val site: Site? = null,
    ) {
        /** 打印出来也看不见里面。 */
        override fun toString() = "令牌"
    }

    val serviceId: String get() = inside.service

    /** 交给库的那一份。 */
    val secret: String
        get() {
            val siteMap = inside.site?.let {
                linkedMapOf<String, Any?>("host" to it.host, "access" to it.access, "until" to it.until).filterValues { v -> v != null }
            }
            return Json.write(
                linkedMapOf<String, Any?>(
                    "service" to inside.service,
                    "app" to inside.app,
                    "access" to inside.access,
                    "refresh" to inside.refresh,
                    "until" to inside.until,
                    "account" to inside.account,
                    "site" to siteMap,
                ).filterValues { it != null },
            )
        }

    override fun toString() = "令牌"

    override fun equals(other: Any?): Boolean = other is Grant && other.inside == inside
    override fun hashCode(): Int = inside.hashCode()

    internal companion object {
        private const val MARK = "{\"service\":"

        /** 不是登录换来的，是人自己填的密码、令牌，就是空的。 */
        fun of(secret: String): Grant? {
            if (!secret.startsWith("{")) return null
            val all = Json.read(secret) as? Map<*, *> ?: return null
            val service = all["service"] as? String ?: return null
            val app = all["app"] as? String ?: return null
            val access = all["access"] as? String ?: return null
            val site = (all["site"] as? Map<*, *>)?.let { rawSite ->
                val host = rawSite["host"] as? String ?: return null
                val siteAccess = rawSite["access"] as? String ?: return null
                Site(host, siteAccess, (rawSite["until"] as? Number)?.toLong())
            }
            return Grant(
                Shape(
                    service = service,
                    app = app,
                    access = access,
                    refresh = all["refresh"] as? String,
                    until = (all["until"] as? Number)?.toLong(),
                    account = all["account"] as? String,
                    site = site,
                ),
            )
        }
    }
}
