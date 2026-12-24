package com.welape.markio.library

import java.io.IOException
import java.net.Inet6Address
import java.net.InetAddress
import java.util.Locale
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import okhttp3.Dns
import okhttp3.HttpUrl.Companion.toHttpUrlOrNull

/** 家里、公司里的网络。安卓 17 起，连里面的机器要用户点头。 */
object LocalNetwork {
    /** 用户没点头时说的那句。 */
    const val BARRED = "没有允许访问本地网络"

    /** 光看名字就知道的：内网的地址、`.local`、没有点的主机名。 */
    fun isLocal(host: String): Boolean {
        val name = host.removeSurrounding("[", "]").removeSuffix(".").lowercase(Locale.ROOT)
        if (isAddress(name)) return isLocal(InetAddress.getByName(name))
        return name.isNotEmpty() && name != "localhost" && ('.' !in name || name.endsWith(".local"))
    }

    /** 连 [address] 这台服务器，要不要经过本地网络。域名要查一下才知道。查不到的不算，连的时候自然会说。 */
    suspend fun leads(address: String): Boolean = leads(address, Dns.SYSTEM)

    internal suspend fun leads(address: String, names: Dns): Boolean {
        val host = address.trim().toHttpUrlOrNull()?.host ?: return false
        if (isLocal(host) || isAddress(host)) return isLocal(host)
        return withContext(Dispatchers.IO) {
            try {
                isBarred(names.lookup(host))
            } catch (_: IOException) {
                false
            }
        }
    }

    /** 有一个在外面的，就走得通。 */
    internal fun isBarred(addresses: List<InetAddress>) = addresses.isNotEmpty() && addresses.all(::isLocal)

    internal fun isLocal(address: InetAddress): Boolean =
        address.isLinkLocalAddress || address.isSiteLocalAddress || address is Inet6Address && address.address[0].toInt() and 0xFE == 0xFC

    /** 写的就是地址，不用去查。 */
    private fun isAddress(name: String) = ':' in name || name.split('.').let { all -> all.size == 4 && all.all { it.toIntOrNull() in 0..255 } }
}
