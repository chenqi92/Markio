package com.welape.markio.library

import com.welape.markio.library.signin.Key
import com.welape.markio.text.canon
import java.util.Locale
import java.util.UUID
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.withContext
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
        checkApart(tree)
        val origin = Place.Origin.Folder(tree)
        val old = sites.left.firstOrNull { it.place.origin == origin }
        val entry = Roster.Entry(Place(old?.place?.id ?: UUID.randomUUID(), label(name), origin))
        // 看得到才加进来。
        sites.probe(entry).run { it.peek() }
        return sites.join(entry)
    }

    /** 和别的来源不能是同一个文件夹，也不能套着。`own` 是正要换地方的那一处，不和自己比。 */
    fun checkApart(tree: String, own: PlaceID? = null) {
        for (place in sites.places) {
            val there = (place.origin as? Place.Origin.Folder)?.tree
            if (there == null || place.id == own) continue
            if (there == tree) throw Trouble(Trouble.Code.Exists, "已经加过了，就是“${place.name}”")
            if (isInside(there, tree) || isInside(tree, there)) throw Trouble(Trouble.Code.Exists, "和“${place.name}”是套在一起的两个文件夹，同一篇会出现两次")
        }
    }

    /** 换到这个文件夹的话，原来的文档里有几篇在那里找得到。 */
    suspend fun overlap(place: PlaceID, tree: String): Overlap {
        val known = sites.records.catalog.rows(place).values.map { it.path }
        val found = sites.probe(Roster.Entry(sites.place(place).copy(origin = Place.Origin.Folder(tree)))).run {
            it.peek()
            it.taken(known).size
        }
        return Overlap(found, known.size)
    }

    /** 文件夹挪了地方、权限没了，重新指给它。还是原来那一处，以前的版本都还在。 */
    suspend fun relocate(place: PlaceID, tree: String) {
        val origin = Place.Origin.Folder(tree)
        if (sites.place(place).origin !is Place.Origin.Folder) throw Trouble(Trouble.Code.Other, "“${sites.place(place).name}”不是选来的文件夹")
        checkApart(tree, own = place)
        // 看得到才换过去。
        sites.probe(Roster.Entry(sites.place(place).copy(origin = origin))).run { it.peek() }
        swap(place) { sites.change(sites.place(place).copy(origin = origin)) }
    }

    /** 手上的停稳了再换。换的时候别的都不许开始，不然新旧两边会同时动同一批文件。 */
    suspend fun swap(place: PlaceID, work: () -> Unit) = withContext(NonCancellable) {
        val site = sites.site(place)
        if (site.isSwapping) throw Trouble(Trouble.Code.Other, "“${sites.place(place).name}”正在换，稍等一下")
        site.isSwapping = true
        try {
            site.rest()
            // 停的这会儿也可能被断开了。
            if (sites.find(place) !== site) throw Sites.unknown()
            work()
            sites.update(place) { PlaceStatus(lastSynced = site.ledger?.let(Keeper::synced)) }
        } finally {
            site.folder = null
            site.engine = null
            site.journal = null
            site.isOverfull = false
            site.isSurveyed = false
            site.isSwapping = false
            // 换的这会儿可能又叫醒过，别留下两个在看。
            site.doze()
            if (sites.find(place) === site) sites.keeper.mind(place)
        }
        sites.hub.docsChanged(place)
    }

    /** 先连上试一遍（能列、能写、认得版本），不行就说清楚哪里不行。 */
    private suspend fun probed(origin: Place.Origin, key: Key, isWriting: Boolean): Pair<Remote, RemoteTraits> {
        val address = ((origin as? Place.Origin.WebDAV)?.address ?: (origin as? Place.Origin.S3)?.endpoint)?.trim()?.toHttpUrlOrNull()
        // 地址会记在名单里，密码不能跟着进去。
        if (address != null && address.username + address.password != "") throw Trouble(Trouble.Code.BadServer, "账号和密码不要写在地址里，请单独填")
        return sites.briefly(origin, key) { remote ->
            remote to withContext(Dispatchers.Default) { remote.probe(isWriting) }
        }
    }

    private fun isAt(place: Place, remote: Remote) = sites.identity(place.origin) == remote.identity

    private fun checkFree(remote: Remote, own: PlaceID? = null) {
        sites.places.firstOrNull { it.id != own && isAt(it, remote) }?.let { throw Trouble(Trouble.Code.Exists, "已经连着了，就是“${it.name}”") }
    }

    /** 连得上才加进来。以前连过的接着用。 */
    suspend fun remote(name: String, origin: Place.Origin, secret: String): Place {
        val label = label(name)
        val key = sites.keyFor(secret)
        sites.share(key, secret)
        val alwaysRo = origin.isAlwaysReadOnly
        val (remote, traits) = probed(origin, key, isWriting = !alwaysRo)
        // 试的这会儿也可能又点了一次。
        checkFree(remote)
        val id = sites.left.firstOrNull { isAt(it.place, remote) }?.place?.id ?: UUID.randomUUID()
        val saved = key.secret
        if (saved.isNotEmpty() || origin !is Place.Origin.Peer) {
            sites.setSecret(saved, id)
        }
        sites.openLedger(id).use {
            it.belong(remote.identity)
            if (!alwaysRo) it.setTraits(traits) else it.setTraits(null)
            Engine.forgive(it)
        }
        val initialHabits = if (alwaysRo) Habits(direction = Direction.Receive) else Habits()
        return sites.join(Roster.Entry(Place(id, label, remote.settled ?: origin, isReadOnly = alwaysRo, habits = initialHabits)))
            .also { sites.adopt(key, id, saved) }
    }

    /** 改地址、换密码。`secret` 空着就用原来的。`isSamePlace` 为真时保留原账本基线，不从头全量重对齐。 */
    suspend fun reconnect(place: PlaceID, origin: Place.Origin, secret: String, isSamePlace: Boolean = false) {
        val about = sites.place(place)
        if (!sites.isRemote(place)) throw Trouble(Trouble.Code.Other, "“${about.name}”不是连着服务器的")
        val key = (if (secret.isEmpty()) (sites.key(place) ?: if (origin is Place.Origin.Peer) sites.keyFor("") else null) else sites.keyFor(secret).also { sites.share(it, secret) })
            ?: throw Trouble(Trouble.Code.BadCredentials, "要填密码")
        val alwaysRo = origin.isAlwaysReadOnly
        val isWriting = !alwaysRo && !about.isReadOnly && about.habits.direction != Direction.Receive
        val (remote, traits) = probed(origin, key, isWriting = isWriting)
        checkFree(remote, own = place)
        val oldIdentity = sites.identity(about.origin)
        swap(place) {
            sites.wires.drop(place)
            val saved = key.secret
            if (saved.isNotEmpty() || origin !is Place.Origin.Peer) {
                sites.setSecret(saved, place)
            }
            sites.adopt(key, place, saved)
            val current = sites.place(place)
            val updated = current.copy(
                origin = remote.settled ?: origin,
                isReadOnly = if (alwaysRo) true else current.isReadOnly,
                habits = if (alwaysRo && current.habits.direction != Direction.Receive) current.habits.copy(direction = Direction.Receive) else current.habits,
            )
            sites.change(updated)
            sites.ledger(place)?.let { ledger ->
                if (isSamePlace && oldIdentity != null && ledger.fact("identity") == oldIdentity) {
                    ledger.setFact("identity", remote.identity)
                } else {
                    ledger.belong(remote.identity)
                }
                if (isWriting) ledger.setTraits(traits) else ledger.setTraits(null)
                Engine.forgive(ledger)
            }
            sites.site(place).written += 1
        }
    }

    /** 换了地址以后，先看一眼新地址是不是还是原来那一处（90% 以上文件版本都对得上就算同一处）。 */
    suspend fun likeness(place: PlaceID, origin: Place.Origin, secret: String): Likeness {
        val about = sites.place(place)
        if (!sites.isRemote(place)) throw Trouble(Trouble.Code.Other, "“${about.name}”不是连着服务器的")
        val key = (if (secret.isEmpty()) (sites.key(place) ?: if (origin is Place.Origin.Peer) sites.keyFor("") else null) else sites.keyFor(secret))
            ?: throw Trouble(Trouble.Code.BadCredentials, "要填密码")
        val bases = sites.ledger(place)?.bases().orEmpty()
        return sites.briefly(origin, key) { remote ->
            if (remote.identity == sites.identity(about.origin)) {
                return@briefly Likeness(isSame = true, found = bases.size, known = bases.size, equal = bases.size)
            }
            val listing = withContext(Dispatchers.Default) { remote.list() }
            if (bases.isEmpty()) {
                return@briefly Likeness(isSame = false, found = 0, known = 0, equal = 0)
            }
            val remoteMap = listing.files.associateBy { it.path.canon() }
            var found = 0
            var equal = 0
            for ((path, base) in bases) {
                val rf = remoteMap[path] ?: continue
                found += 1
                val sameVer = base.version.isSame(rf.version) || (base.version.size >= 0 && base.version.size == rf.version.size)
                if (sameVer) equal += 1
            }
            Likeness(isSame = equal * 10 >= bases.size * 9, found = found, known = bases.size, equal = equal)
        }
    }

    suspend fun setHabits(place: PlaceID, habits: Habits) {
        val about = sites.place(place)
        if (about.origin.isAlwaysReadOnly && habits.direction != Direction.Receive) {
            throw Trouble(Trouble.Code.ReadOnly, "“${about.name}”只支持只收同步")
        }
        if (about.habits == habits) return
        val site = sites.site(place)
        sites.change(about.copy(habits = habits))
        site.engine?.setHabits(habits)
        site.doze()
        sites.keeper.mind(place, isEager = false)
        if (sites.isRemote(place) && habits.rhythm == SyncRhythm.Steady) {
            sites.keeper.triggerHabitsSync(place)
        }
        sites.hub.docsChanged(place)
    }

    suspend fun knownFolders(place: PlaceID): List<FolderChoice> {
        val about = sites.place(place)
        val folder = sites.folder(place)
        val localFolders = folder.run { it.list().folders }
        val ledger = sites.ledger(place)
        val fromBases = ledger?.bases()?.keys.orEmpty().map { Paths.folder(it) }
        val fromLaters = ledger?.laters().orEmpty().map { Paths.folder(it.path) }
        val fromLines = ledger?.lines().orEmpty()
        return FolderChoices.of(localFolders + fromBases + fromLaters + fromLines, about.habits, isBlind = folder.isCaseBlind)
    }

    fun trust(certificate: ServerCertificate, host: String, port: Int) {
        val cleanHost = host.trim('[', ']').lowercase(Locale.ROOT)
        sites.vouched.trust(certificate, cleanHost, port)
        for (p in sites.places) {
            val door = Vouched.door(p.origin)
            if (door != null && door.first == cleanHost && door.second == port) {
                sites.wires.drop(p.id)
                val site = sites.find(p.id) ?: continue
                site.engine = null
                if (site.status.kind == Trouble.Code.Untrusted) {
                    sites.update(p.id) { it.copy(trouble = null, kind = null, certificate = null) }
                }
                sites.keeper.triggerHabitsSync(p.id)
            }
        }
    }

    fun trustedCertificate(place: PlaceID): ServerCertificate? {
        val door = Vouched.door(sites.place(place).origin) ?: return null
        return sites.vouched.trusted(door.first, door.second)
    }

    fun untrustCertificate(place: PlaceID) {
        val door = Vouched.door(sites.place(place).origin) ?: return
        sites.vouched.forget(door.first, door.second)
        sites.wires.drop(place)
        sites.find(place)?.engine = null
    }

    /** 对面说过不让写、改成只收了的，再试一次。 */
    suspend fun retry(place: PlaceID) {
        Engine.forgive(sites.ledger(place) ?: return)
        sites.keeper.refresh(place)
    }

    fun rename(place: PlaceID, name: String) {
        val clean = label(name)
        sites.change(sites.place(place).copy(name = clean))
        sites.peerServers[place]?.updatePlaceName(clean)
        sites.hub.docsChanged(place)
    }

    fun setReadOnly(place: PlaceID, isReadOnly: Boolean) {
        val about = sites.place(place)
        if (!isReadOnly && about.origin.isAlwaysReadOnly) {
            throw Trouble(Trouble.Code.ReadOnly, "“${about.name}”只支持只读同步")
        }
        sites.change(about.copy(isReadOnly = isReadOnly))
        // 能不能写是连接时定下的，换了要重新连。
        sites.site(place).engine = null
        sites.hub.docsChanged(place)
        if (!isReadOnly) sites.keeper.syncSoon(place)
    }

    /** 只断开，原件和本地文件都不删。 */
    suspend fun remove(place: PlaceID) {
        sites.peerServers.remove(place)?.stop()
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

    companion object {
        /** 系统给的地址里，斜杠写成 `%2F`。整张卡的地址以冒号结尾。 */
        fun isInside(inner: String, outer: String): Boolean =
            inner.startsWith(outer) && (inner.startsWith("%2F", outer.length, ignoreCase = true) || inner.startsWith("/", outer.length) || outer.endsWith("%3A", ignoreCase = true))
    }
}
