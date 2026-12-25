package com.welape.markio.library.git

import com.welape.markio.library.Paths
import com.welape.markio.library.decodedPlace
import java.util.Locale
import okhttp3.HttpUrl
import okhttp3.HttpUrl.Companion.toHttpUrlOrNull

/** 粘贴来的一个仓库：网页的地址、`git@` 开头的，都换成走 https 的那一种。 */
data class GitAddress(
    val address: String,
    /** 地址里写明了的分支、文件夹，没写是空的。 */
    val branch: String = "", val folder: String = "",
    val user: String = "",
    /** 写在地址里的密码。不能留在地址上，单独交给密钥库。 */
    val token: String = "",
) {
    /** 密码不能跟着印出来。 */
    override fun toString() = address

    /** 这个仓库在哪里新建令牌。认不出是哪一家就是空的。 */
    val tokenPage: String?
        get() = when (address.toHttpUrlOrNull()?.host) {
            "github.com" -> "https://github.com/settings/personal-access-tokens/new"
            "gitlab.com" -> "https://gitlab.com/-/user_settings/personal_access_tokens"
            "gitee.com" -> "https://gitee.com/profile/personal_access_tokens/new"
            "bitbucket.org" -> "https://id.atlassian.com/manage-profile/security/api-tokens"
            "codeberg.org" -> "https://codeberg.org/user/settings/applications"
            else -> null
        }

    companion object {
        /** 看不懂就是空的。 */
        fun read(written: String): GitAddress? {
            var text = written.trim()
            val scheme = text.substringBefore("://", "")
            if (scheme.isEmpty()) {
                // 没有协议的 git@主机:路径。
                val colon = text.indexOf(':')
                val slash = text.indexOf('/')
                val isShell = colon > 0 && (slash < 0 || slash > colon) && '@' in text.take(colon)
                text = if (isShell) "ssh://${text.take(colon)}/${text.substring(colon + 1).trimStart('/')}" else "https://$text"
            }
            val isWeb = text.startsWith("http://", ignoreCase = true) || text.startsWith("https://", ignoreCase = true)
            if (!isWeb && !text.startsWith("ssh://", ignoreCase = true) && !text.startsWith("git://", ignoreCase = true)) return null
            val url = (if (isWeb) text else "https://${text.substringAfter("://")}").toHttpUrlOrNull() ?: return null
            // 随便写的几个字也能当主机名，要像个地址才认。
            if ('.' !in url.host && ':' !in url.host && url.host != "localhost") return null
            val parts = url.encodedPathSegments.filterTo(ArrayList()) { it.isNotEmpty() }
            val (branch, folder) = if (isWeb) rest(parts) else "" to ""
            if (parts.isEmpty()) return null
            var path = parts.joinToString("/")
            // Azure 的仓库不带这个尾巴，加上反而找不到。
            if (!path.endsWith(".git", ignoreCase = true) && "_git" !in parts) path += ".git"
            return GitAddress("${if (isWeb) url.door else "https://${url.name}"}/$path", branch, folder, if (isWeb) url.username else "", if (isWeb) url.password else "")
        }

        /** 仓库后面写着哪条分支、哪个文件夹的，拿下来。各家写法不同。 */
        private fun rest(parts: ArrayList<String>): Pair<String, String> {
            val dash = parts.indexOf("-")
            val word = (2 until parts.size).firstOrNull { parts[it] in setOf("tree", "blob", "src") }
            val (mark, skip) = when {
                dash > 1 -> dash to 2
                word != null -> word to if (parts[word] == "src" && parts.getOrNull(word + 1) == "branch") 2 else 1
                else -> return "" to ""
            }
            val rest = parts.drop(mark + skip).mapTo(ArrayList()) { decodedPlace(it) ?: it }
            // 指着一个文件的，要的是它所在的文件夹。
            if ("blob" in parts.drop(mark).take(skip) && rest.size > 1) rest.removeAt(rest.lastIndex)
            while (parts.size > mark) parts.removeAt(parts.lastIndex)
            return if (rest.isEmpty()) "" to "" else rest[0] to rest.drop(1).joinToString("/")
        }

        /** 打招呼的地址末尾这一段。 */
        internal const val TAIL = "/info/refs"

        /**
         * 连 `from` 的时候让转到 `to`：跟不跟过去，跟过去以后密码能不能带。
         * 换了主机、换了端口的都不带，从不加密的升到加密的能带。
         */
        internal fun hop(from: HttpUrl, to: HttpUrl): Pair<Boolean, Boolean> {
            if (from.isHttps && !to.isHttps) return false to false
            val isSame = to.host == from.host && if (to.scheme == from.scheme) to.port == from.port else to.port == HttpUrl.defaultPort(to.scheme)
            // 去的不是一个仓库，多半是登录页。
            return to.encodedPath.endsWith(TAIL) to isSame
        }

        /** 账号名写什么。各家认的不一样，没填的照这个来。 */
        internal fun userFor(host: String, user: String, isGrant: Boolean): String = when (host.lowercase(Locale.ROOT)) {
            "github.com" -> if (isGrant || user.isEmpty()) "x-access-token" else user
            "gitlab.com" -> if (isGrant || user.isEmpty()) "oauth2" else user
            "bitbucket.org" -> user.ifEmpty { "x-bitbucket-api-token-auth" }
            else -> user.ifEmpty { "git" }
        }
    }
}

/** 写在地址里的主机名，IPv6 的要套方括号。 */
internal val HttpUrl.name: String get() = if (':' in host) "[$host]" else host

/** 从哪扇门进：协议、主机，写明了的端口。 */
internal val HttpUrl.door: String get() = "$scheme://$name${if (port == HttpUrl.defaultPort(scheme)) "" else ":$port"}"

/** 提交时说的那一句。 */
internal object GitMessage {
    fun of(put: Collection<String>, fresh: Collection<String>, gone: Collection<String>): String {
        val all = put.size + fresh.size + gone.size
        if (all != 1) return "更新 $all 个文件"
        val path = (put + fresh + gone).single()
        return "${if (put.size == 1) "更新" else if (fresh.size == 1) "新建" else "删除"} ${if (Paths.isDoc(path)) Paths.stem(path) else Paths.name(path)}"
    }
}
