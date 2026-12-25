package com.welape.markio.library.signin

import com.welape.markio.library.Json
import okhttp3.HttpUrl.Companion.toHttpUrl
import okhttp3.HttpUrl.Companion.toHttpUrlOrNull

/** 要登录的一家。 */
data class Service(
    val id: String, val name: String,
    /** 应用编号，不是秘密。空的由人填自己登记的。 */
    val app: String,
    val token: String, val scope: String,
    /** 去哪里登记。 */
    val register: String,
    /** 在网页上登录的地址。 */
    val authorize: String? = null,
    /** 显示几位字、到网页上去填的那种登录。 */
    val device: String? = null,
    /** 要多带的几样。 */
    val extra: Map<String, String> = emptyMap(),
    /** 登记时写的回来的地址。里面的 `APP` 要换成应用编号。 */
    val redirect: String? = null,
)

/** 几端共用的那份名单，编译的时候放进来的。 */
object Services {
    val all: List<Service> by lazy {
        read(Services::class.java.getResourceAsStream("/markio/sync/services.json")!!.use { String(it.readBytes()) })
    }

    /** 世纪互联的 OneDrive：登录、接口的地址都是另外的，应用也要在那边另外登记，两边的令牌不通用。 */
    val china: Service by lazy {
        val base = all.first { it.id == "onedrive" }
        Service(
            id = "onedrive-cn",
            name = "OneDrive（世纪互联）",
            app = "",
            token = "https://login.chinacloudapi.cn/common/oauth2/v2.0/token",
            scope = "https://microsoftgraph.chinacloudapi.cn/Files.ReadWrite offline_access",
            register = "https://portal.azure.cn",
            authorize = "https://login.chinacloudapi.cn/common/oauth2/v2.0/authorize",
            device = base.device,
            extra = base.extra,
            redirect = base.redirect,
        )
    }

    fun find(id: String?): Service? = if (id == china.id) china else all.firstOrNull { it.id == id }

    /** 这个仓库所在的那一家能不能直接登录。不能的让人填令牌。 */
    fun forRepo(address: String): Service? {
        val host = address.toHttpUrlOrNull()?.host ?: return null
        return all.firstOrNull { (it.id == "github" || it.id == "gitlab") && it.token.toHttpUrl().host == host }
    }

    /** 不认识的字段、少了的字段都算错：多半是名字写错了，不能装作没事。 */
    internal fun read(text: String): List<Service> {
        val page = Fields(Json.read(text), "about", "services")
        page.text("about")
        return page.list("services").map { one ->
            val all = Fields(one, "id", "name", "app", "token", "scope", "register", "authorize", "device", "extra", "redirects")
            val redirects = all.maybe("redirects")?.let { Fields(it, "apple", "android", "windows") }
            redirects?.let { listOf("apple", "windows").forEach(it::text) }
            val extra = all.maybe("extra")?.let { extra -> (extra as Map<*, *>).entries.associate { "${it.key}" to it.value as String } }.orEmpty()
            Service(
                all.text("id"), all.text("name"), all.text("app"), all.text("token"), all.text("scope"), all.text("register"), all.maybe("authorize") as String?, all.maybe("device") as String?,
                extra, redirects?.text("android"),
            )
        }
    }

    private class Fields(value: Any?, vararg known: String) {
        private val all = requireNotNull(value as? Map<*, *>) { "不是对象" }

        init {
            for (name in all.keys) require(name in known) { "不认识的字段 $name" }
        }

        fun maybe(name: String): Any? = all[name]
        fun text(name: String): String = requireNotNull(all[name] as? String) { "少了 $name" }
        fun list(name: String): List<*> = requireNotNull(all[name] as? List<*>) { "少了 $name" }
    }
}
