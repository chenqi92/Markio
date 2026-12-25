package com.welape.markio.library

import com.welape.markio.library.git.GitAddress
import com.welape.markio.library.signin.Service
import com.welape.markio.library.signin.Services
import java.net.URI
import java.util.Locale
import okhttp3.HttpUrl.Companion.toHttpUrlOrNull

/** 常见的几种 WebDAV，地址长什么样各有规矩。填个主机名就补全，连上以后再点着挑文件夹。 */
data class DavKind(
    val id: String,
    val name: String,
    /** 地址是固定的，不用填主机名。 */
    val fixed: String? = null,
    /** 密码不是登录密码，要到这一页另外建一个。 */
    val passwordPage: String? = null,
    /** 地址里要写账号名。 */
    val needsUser: Boolean = false,
) {
    /** 照填的主机名补全。填的已经是写全了的 WebDAV 地址，就照填的来。 */
    fun address(host: String, user: String = ""): String {
        if (fixed != null) return fixed
        val text = host.trim()
        if (text.isEmpty()) throw Trouble(Trouble.Code.BadServer, "要填服务器的地址")
        if (id == DSM && (('.' !in text && ':' !in text) || text.contains("quickconnect", ignoreCase = true))) {
            throw Trouble(Trouble.Code.BadServer, "QuickConnect 的地址只能给群晖自己的应用用，这里要填 NAS 的 IP 或者域名")
        }
        val raw = if ("://" in text) text else "https://$text"
        val url = raw.toHttpUrlOrNull() ?: throw Trouble(Trouble.Code.BadServer, "服务器的地址不对，像 nas.example.com 这样")
        if (url.scheme != "http" && url.scheme != "https" || url.host.isEmpty() || url.username.isNotEmpty() || url.password.isNotEmpty()) {
            throw Trouble(Trouble.Code.BadServer, "服务器的地址不对，像 nas.example.com 这样")
        }
        var scheme = url.scheme
        val name = if (':' in url.host && !url.host.startsWith("[")) "[${url.host}]" else url.host
        val path = url.encodedPath.trim('/')
        val explicitPort: Int? = runCatching { URI(raw).port.takeIf { it > 0 } }.getOrNull()
        val isDefault = explicitPort == null || (scheme == "http" && explicitPort == 80) || (scheme == "https" && explicitPort == 443)
        var port = if (isDefault) "" else ":${explicitPort!!}"

        return when (id) {
            DSM -> {
                if (isDefault || explicitPort == 5000 || explicitPort == 5001) {
                    port = if (scheme == "http" || explicitPort == 5000) ":5005" else ":5006"
                }
                if (port == ":5005") scheme = "http"
                "$scheme://$name$port/${if (path.isEmpty()) "" else "$path/"}"
            }
            CLOUD -> {
                val at = path.indexOf("remote.php", ignoreCase = true)
                if (at >= 0 && path.substring(at).contains("/files/", ignoreCase = true)) {
                    "$scheme://$name$port/$path/"
                } else {
                    val trimmedUser = user.trim()
                    if (trimmedUser.isEmpty()) throw Trouble(Trouble.Code.BadServer, "地址里要写账号名，先填账号")
                    val prefixPart = if (at >= 0) path.substring(0, at) else path.substringBefore("index.php").substringBefore("apps/")
                    val home = prefixPart.trim('/')
                    val encodedUser = encoded(trimmedUser).replace("/", "%2F")
                    "$scheme://$name$port/${if (home.isEmpty()) "" else "$home/"}remote.php/dav/files/$encodedUser/"
                }
            }
            MINE -> {
                val tail = if (path.isEmpty() || path == "desk") "dav" else path
                "$scheme://$name$port/$tail/"
            }
            else -> "$scheme://$name$port/${if (path.isEmpty()) "" else "$path/"}"
        }
    }

    companion object {
        private const val DSM = "synology"
        private const val NUT = "jianguoyun"
        private const val CLOUD = "nextcloud"
        private const val MINE = "markio"

        val all: List<DavKind> = listOf(
            DavKind(DSM, "群晖"),
            DavKind(NUT, "坚果云", fixed = "https://dav.jianguoyun.com/dav/", passwordPage = "https://www.jianguoyun.com/#/account/security"),
            DavKind(CLOUD, "Nextcloud", needsUser = true),
            DavKind(MINE, "Markio 服务端"),
            DavKind("other", "其他"),
        )

        /** 照地址认是哪一种，改地址的时候好先摆上。 */
        fun of(address: String): DavKind {
            val url = address.toHttpUrlOrNull()
            val id = when {
                url == null -> "other"
                url.host.endsWith("jianguoyun.com", ignoreCase = true) -> NUT
                url.port == 5005 || url.port == 5006 -> DSM
                url.encodedPath.contains("/remote.php/", ignoreCase = true) -> CLOUD
                else -> "other"
            }
            return all.first { it.id == id }
        }
    }
}

/** Git 仓库是在哪一家。粘贴地址就能认出来，连接页照它决定摆“登录”还是“令牌”。 */
data class GitHost(
    val id: String,
    val name: String,
    val tokenPage: String?,
    val login: Service?,
    val needsUser: Boolean,
) {
    companion object {
        private data class Known(val host: String, val id: String, val name: String)

        private val publicHosts = listOf(
            Known("github.com", "github", "GitHub"),
            Known("gitlab.com", "gitlab", "GitLab"),
            Known("gitee.com", "gitee", "Gitee"),
            Known("bitbucket.org", "bitbucket", "Bitbucket"),
            Known("codeberg.org", "codeberg", "Codeberg"),
            Known("dev.azure.com", "azure", "Azure DevOps"),
        )

        /** 几家大的，证书不对就是真的有问题，不让人点过去。 */
        internal fun isPublic(host: String): Boolean {
            val lower = host.lowercase(Locale.ROOT)
            return publicHosts.any { lower == it.host || lower.endsWith(".${it.host}") }
        }

        /** 认不出是个地址的是空的。 */
        fun of(address: String): GitHost? {
            val read = GitAddress.read(address) ?: return null
            val host = read.address.toHttpUrlOrNull()?.host?.lowercase(Locale.ROOT)?.takeIf { it.isNotEmpty() } ?: return null
            val login = Services.forRepo(read.address)
            val known = publicHosts.firstOrNull { it.host == host }
                ?: return GitHost("own", host, tokenPage = null, login = login, needsUser = false)
            val page = if (known.id == "azure") "https://dev.azure.com/_usersSettings/tokens" else read.tokenPage
            return GitHost(known.id, known.name, page, login, needsUser = known.id == "gitee" || known.id == "codeberg")
        }
    }
}
