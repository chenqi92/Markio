package com.welape.markio.library

import java.util.UUID
import okhttp3.HttpUrl.Companion.toHttpUrlOrNull

/** 连上、断开一处来源。 */
internal class Joining(private val sites: Sites) {
    private fun label(name: String): String = name.trim().ifEmpty { throw Trouble(Trouble.Code.InvalidName, "要有个名字") }

    /** 应用自己管的文件夹，建在 `files` 下面，就叫这个名字，撞了加编号。 */
    fun own(name: String): Place {
        val label = label(name)
        val old = sites.left.firstOrNull { it.place.name == label && it.place.origin == Place.Origin.Own }
        return sites.join(old ?: Roster.Entry(Place(UUID.randomUUID(), label, Place.Origin.Own), Paths.clean(label).ifEmpty { "资料" }))
    }

    /** 用户选的文件夹。 */
    suspend fun folder(tree: String, name: String): Place {
        for (place in sites.places) {
            val there = (place.origin as? Place.Origin.Folder)?.tree ?: continue
            if (there == tree) throw Trouble(Trouble.Code.Exists, "已经加过了，就是“${place.name}”")
            if (isInside(there, tree) || isInside(tree, there)) throw Trouble(Trouble.Code.Exists, "和“${place.name}”是套在一起的两个文件夹，同一篇会出现两次")
        }
        val origin = Place.Origin.Folder(tree)
        val old = sites.left.firstOrNull { it.place.origin == origin }
        val entry = Roster.Entry(Place(old?.place?.id ?: UUID.randomUUID(), label(name), origin))
        // 看得到才加进来。
        sites.probe(entry).run { it.peek() }
        return sites.join(entry)
    }

    /** 系统给的地址里，斜杠写成 `%2F`。整张卡的地址以冒号结尾。 */
    private fun isInside(inner: String, outer: String): Boolean =
        inner.startsWith(outer) && (inner.startsWith("%2F", outer.length, ignoreCase = true) || inner.startsWith("/", outer.length) || outer.endsWith("%3A", ignoreCase = true))

    /** 先连上试一遍（能列、能写、认得版本），不行就说清楚哪里不行。 */
    suspend fun remote(name: String, origin: Place.Origin, secret: String): Place {
        val address = ((origin as? Place.Origin.WebDAV)?.address ?: (origin as? Place.Origin.S3)?.endpoint)?.trim()?.toHttpUrlOrNull()
        // 地址会记在名单里，密码不能跟着进去。
        if (address != null && address.username + address.password != "") throw Trouble(Trouble.Code.BadServer, "账号和密码不要写在地址里，请单独填")
        val remote = sites.remote(origin, secret) ?: throw Trouble(Trouble.Code.BadServer, "服务器的地址不对")
        val label = label(name)
        val traits = try {
            remote.probe(isWriting = true)
        } catch (refused: Refused) {
            throw refused.trouble
        }
        // 试的这会儿也可能又点了一次。
        fun isSame(place: Place) = sites.remote(place.origin, "")?.identity == remote.identity
        sites.places.firstOrNull(::isSame)?.let { throw Trouble(Trouble.Code.Exists, "已经连着了，就是“${it.name}”") }
        val id = sites.left.firstOrNull { isSame(it.place) }?.place?.id ?: UUID.randomUUID()
        sites.setSecret(secret, id)
        sites.openLedger(id).use {
            it.belong(remote.identity)
            it.setTraits(traits)
        }
        return sites.join(Roster.Entry(Place(id, label, origin)))
    }

    fun rename(place: PlaceID, name: String) {
        sites.change(sites.place(place).copy(name = label(name)))
        sites.hub.docsChanged(place)
    }

    fun setReadOnly(place: PlaceID, isReadOnly: Boolean) {
        sites.change(sites.place(place).copy(isReadOnly = isReadOnly))
        // 能不能写是连接时定下的，换了要重新连。
        sites.site(place).engine = null
        sites.hub.docsChanged(place)
        if (!isReadOnly) sites.keeper.syncSoon(place)
    }

    /** 只断开，原件和本地文件都不删。 */
    suspend fun remove(place: PlaceID) {
        val site = sites.drop(place) ?: return
        site.rest()
        // 停的这会儿又连回来了，就别把它的东西清掉。
        if (sites.find(place) != null) return
        try {
            sites.setSecret(null, place)
        } catch (_: Trouble) {
            // 清不掉的留在密钥库里，别的应用也拿不到。
        }
        site.ledger?.close()
        sites.records.catalog.close(place)
        passing { sites.records.index.remove(place) }
        sites.hub.tell(LibraryEvent.Docs(place))
    }
}
