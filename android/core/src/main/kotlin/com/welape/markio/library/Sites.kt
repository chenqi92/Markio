package com.welape.markio.library

import com.welape.markio.library.signin.Entrance
import com.welape.markio.library.signin.Grant
import com.welape.markio.library.signin.Key
import com.welape.markio.library.signin.SignIn
import java.io.File
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.launch
import kotlinx.coroutines.withTimeoutOrNull

/** 隔多久看一眼，都是毫秒。 */
internal class Pace(
    /** 系统不会说文件夹变了，全靠自己看。 */
    val look: Long = 3_000,
    val sync: Long = 60_000,
    /** 写完以后歇一会儿再同步，接着写就接着等。 */
    val settle: Long = 2_000,
    /** 挡不住同时写的服务器，写完隔这么久回头核实一次。 */
    val recheck: Long = (Engine.CROSSING + 1) * 1_000,
    /** 刚叫醒过，这么久之内不再从头来。 */
    val doze: Long = 10_000,
    /** 攒着推的，停笔这么久才推。 */
    val pause: Long = 30_000,
    /** 两次推送至少隔这么久。 */
    val gap: Long = 15_000,
    /** 挂着等的，挂了这么久才说变了，是真的有人在改。 */
    val steady: Long = 10_000,
    /** 对面会说哪里变了的，隔这么久还是要全看一遍。 */
    val whole: Long = 300_000,
)

/** 一处来源正在用的东西。 */
internal class Site(scope: CoroutineScope) {
    var folder: Folder? = null
    var ledger: Ledger? = null
    var journal: Journal? = null
    var engine: Engine? = null
    var status = PlaceStatus()
    val bringing = HashMap<String, Bringing>()

    /** 打开应用以后看过一遍了，名单是全的。 */
    var isSurveyed = false

    /** 应用里写过几次，传成的那一趟算到了第几次。 */
    var written = 0
    var sent = 0
    val isDirty: Boolean get() = written > sent

    /** 应用里上次写是什么时候，单调的钟，毫秒。 */
    var lastWrite: Long? = null

    /** 不等停笔了，下一趟就推：离开了那一篇、切到了后台、点了“现在同步”。 */
    var isUrgent = false

    /** 人点了同步：放不下、没收的那些，下一趟再试一次。 */
    var isRetrying = false

    /** 递给对面的凭据。令牌会换，全应用只能有这一个在换。 */
    var key: Key? = null
    val surveys = Turns(scope)
    val syncs = Turns(scope)
    val minding = ArrayList<Job>()
    var waiting: Job? = null
    var recheck: Job? = null
    var resume: Job? = null
    var listening: Job? = null
    var ticking: Job? = null
    var isHearing = false
    var listenAgain: Long? = null

    /** 正换到别的地方去，这会儿不看也不同步。 */
    var isSwapping = false

    /** 正往用户选的文件夹里搬。照样能写。 */
    var isMoving = false

    /** 密码不对或证书没认，在等人来管。 */
    val isLockedOut: Boolean get() = status.kind == Trouble.Code.BadCredentials || status.kind == Trouble.Code.Untrusted

    /** 大得放不下，等多久都一样，人点了才再试。 */
    var isOverfull = false

    /** 要人来管，自己再试也没用。 */
    val isStuck: Boolean get() = isLockedOut || isOverfull

    /** 不再隔一会儿看一眼。正看着、传着的不打断。 */
    fun doze() {
        minding.forEach { it.cancel() }
        minding.clear()
        listening?.cancel()
        listening = null
        isHearing = false
        ticking?.cancel()
        ticking = null
        resume?.cancel()
        resume = null
    }

    /** 全停下来，等手上的收好尾。 */
    suspend fun rest() {
        val jobs = minding + listOfNotNull(waiting, recheck, resume, listening, ticking)
        val activeBringing = bringing.values.toList()
        bringing.clear()
        minding.clear()
        waiting = null
        recheck = null
        resume = null
        listening = null
        ticking = null
        isHearing = false
        jobs.forEach { it.cancel() }
        activeBringing.forEach { it.stop() }
        syncs.stop()
        surveys.stop()
        jobs.forEach { it.join() }
        // 正换着令牌的，等新的存好：旧的已经作废，丢了就要重新登录。没有回音的不一直等。
        withTimeoutOrNull(5_000) { key?.settled() }
    }
}

/**
 * 全部来源的家底。原件永远是文件夹里的 Markdown，这里的目录和索引都能从文件重新算出来。
 *
 * 除了 [records] 和 [hub]，别的只在 [lane] 上动，一次一个，不用锁。
 */
internal class Sites(
    internal val home: File,
    private val files: File,
    val device: String,
    private val secrets: SecretStore,
    trees: Trees,
    transport: Transport?,
    val pace: Pace,
    val network: NetworkMeter = PlainNetwork,
    mayReachLocal: () -> Boolean = { true },
) {
    val lane = Dispatchers.Default.limitedParallelism(1)
    val scope = CoroutineScope(SupervisorJob() + lane)
    val vouched = Vouched(home)
    val wires = Wires(home, transport, vouched, mayReachLocal)
    val peerServers = HashMap<PlaceID, PeerServer>()
    val hub = Hub(scope)
    val keeper = Keeper(this)
    val rescues = Rescues(File(home, "drafts"))
    val marks by lazy { Marks(home, scope) }
    val lones = Lones(this, home, trees)
    val seats = Seats(this, home)
    private val signIn = SignIn(wires.plain)
    val entrance = Entrance(secrets, signIn)

    /** 登录换来的，照拿来时的样子找正用着的那一个。 */
    private val keys = HashMap<String, Key>()

    /** 这次打开以后扔进回收站的。编辑器收尾时可能还有几个字要存。 */
    val binned = HashSet<DocID>()

    // 第一次用到才打开，建资料库的那一下多半在画界面的线程上。
    private val rosterHolder = lazy { Roster(home, files, trees) }
    private val recordsHolder = lazy { Records(Catalog(File(home, "catalog.sqlite")), Index(File(home, "index.sqlite")), History(File(home, "history.sqlite"))) }
    private val roster by rosterHolder
    val records by recordsHolder
    private val all by lazy { roster.entries.associateTo(HashMap()) { it.place.id to Site(scope) } }

    fun close() {
        peerServers.values.forEach { it.stop() }
        peerServers.clear()
        all.values.forEach { it.ledger?.close() }
        if (rosterHolder.isInitialized()) roster.close()
        if (recordsHolder.isInitialized()) records.close()
        wires.close()
    }

    // 来源

    val places: List<Place> get() = roster.entries.map { it.place }

    /** 断开了的，文件还在原处。 */
    val left: List<Roster.Entry> get() = roster.left

    fun find(place: PlaceID): Site? = all[place]
    fun site(place: PlaceID): Site = all[place] ?: throw unknown()
    fun place(place: PlaceID): Place = entry(place).place
    private fun entry(place: PlaceID): Roster.Entry = roster.entries.firstOrNull { it.place.id == place } ?: throw unknown()

    fun join(entry: Roster.Entry): Place {
        roster.add(entry)
        all[entry.place.id] = Site(scope)
        folder(entry.place.id)
        keeper.mind(entry.place.id)
        return entry.place
    }

    fun change(place: Place) = roster.change(entry(place.id).copy(place = place))

    /** 搬到了用户选的文件夹里，`files` 下面的就不算数了。 */
    fun settle(place: Place) = roster.change(Roster.Entry(place))

    fun leftover(place: PlaceID): File? = roster.leftover(place)

    fun drop(place: PlaceID): Site? {
        roster.drop(place)
        wires.drop(place)
        return all.remove(place)?.also { it.key?.leave(it) }
    }

    suspend fun rest() {
        peerServers.values.forEach { it.stop() }
        peerServers.clear()
        all.values.toList().forEach { it.rest() }
    }

    fun folder(place: PlaceID): Folder = site(place).let { site ->
        site.folder ?: roster.folder(entry(place)) { candidate ->
            val l = all[place]?.ledger
            l != null && (l.laterAt(candidate) != null || l.latersIn(candidate).isNotEmpty())
        }.also { site.folder = it }
    }

    /** 加进来之前先看看。 */
    fun probe(entry: Roster.Entry): Folder = roster.folder(entry)

    /** 要往里写的时候用。 */
    fun writable(place: PlaceID): Folder {
        val about = place(place)
        if (about.isReadOnly) throw Trouble(Trouble.Code.ReadOnly, "“${about.name}”设成了只看不改")
        return folder(place)
    }

    fun update(place: PlaceID, work: (PlaceStatus) -> PlaceStatus) {
        val site = all[place] ?: return
        val status = work(site.status)
        if (status == site.status) return
        site.status = status
        hub.tell(LibraryEvent.Status(place))
    }

    /** 应用自己放文件的地方，和它里面。 */
    fun isOwn(address: String): Boolean = File(address).toPath().normalize().let { it.startsWith(files.toPath().normalize()) || it.startsWith(home.toPath().normalize()) }

    // 同步要用的

    fun isRemote(place: PlaceID): Boolean = place(place).origin.isRemote

    /** 写的先攒着，停笔一会儿再一起推的。 */
    fun isBatched(place: PlaceID): Boolean = place(place).origin is Place.Origin.Git

    /** 不同步的来源没有。 */
    fun ledger(place: PlaceID): Ledger? {
        val site = site(place)
        if (!isRemote(place)) return null
        site.ledger?.let { return it }
        val ledger = openLedger(place)
        site.ledger = ledger
        Keeper.synced(ledger)?.let { last -> update(place) { it.copy(lastSynced = last) } }
        return ledger
    }

    fun openLedger(place: PlaceID) = Ledger(File(home, "sync/$place.sqlite"))

    // 搬家的账本，搬完就不要了

    private val trips = File(home, "搬家")
    private fun tripFile(place: PlaceID) = File(trips, "$place.sqlite")
    fun trip(place: PlaceID) = Ledger(tripFile(place))
    fun trips(): List<PlaceID> = trips.list().orEmpty().filter { it.endsWith(".sqlite") }.mapNotNull { uuid(it.removeSuffix(".sqlite")) }
    fun endTrip(place: PlaceID) = Database.delete(tripFile(place))

    /** 应用里删的、改的名，不见了不用再问。 */
    fun allow(path: String, place: PlaceID) = allow(listOf(path), place)

    fun allow(paths: List<String>, place: PlaceID) {
        ledger(place)?.allow(paths)
    }

    /** 应用里挪了什么要记在这里：挪的时候改过链接也认得出是同一篇。 */
    fun moves(place: PlaceID): Ledger? = ledger(place)

    /** 这几个扔掉了。以前是从哪里挪来的，不再算数。 */
    fun dropped(paths: List<String>, place: PlaceID) = passing { moves(place)?.unmove(paths) }

    fun remote(origin: Place.Origin, key: Key, over: Transport? = null): Remote? {
        if (key.isGrant && !origin.takesGrant) throw com.welape.markio.library.signin.Tokens.elsewhere()
        return origin.remote(key, over ?: wires.plain)
    }

    suspend fun <T> briefly(origin: Place.Origin, key: Key, work: suspend (Remote) -> T): T {
        if (key.isGrant && !origin.takesGrant) throw com.welape.markio.library.signin.Tokens.elsewhere()
        val wire = wires.make(origin)
        return try {
            val remote = origin.remote(key, wire) ?: throw Trouble(Trouble.Code.BadServer, "服务器的地址不对")
            work(remote)
        } catch (refused: Refused) {
            throw refused.trouble
        } finally {
            wires.closeOne(wire)
        }
    }

    /** 只拿来认是不是同一处，不会真的去连。 */
    fun identity(origin: Place.Origin): String? = try {
        remote(origin, Key("", signIn, scope), wires.plain)?.identity
    } catch (_: Trouble) {
        null
    }

    fun journal(place: PlaceID): Journal {
        val site = site(place)
        site.journal?.let { return it }
        val about = place(place)
        val ledger = ledger(place) ?: throw unknown()
        val key = key(place)
        val origin = about.origin
        return Journal(ledger) {
            val secrets = ArrayList<String>()
            when (origin) {
                is Place.Origin.WebDAV -> if (origin.user.isNotEmpty()) secrets += origin.user
                is Place.Origin.S3 -> if (origin.keyID.isNotEmpty()) secrets += origin.keyID
                is Place.Origin.Git -> if (origin.user.isNotEmpty()) secrets += origin.user
                else -> Unit
            }
            val raw = key?.secret.orEmpty()
            if (raw.isNotEmpty()) {
                secrets += raw
                Grant.of(raw)?.inside?.let { shape ->
                    secrets += shape.access
                    shape.refresh?.let(secrets::add)
                    shape.site?.access?.let(secrets::add)
                }
            }
            secrets
        }.also { site.journal = it }
    }

    fun engine(place: PlaceID): Engine {
        val site = site(place)
        site.engine?.let { return it }
        val about = place(place)
        val ledger = ledger(place) ?: throw unknown()
        val key = key(place)
            ?: if (about.origin is Place.Origin.Peer) Key("", signIn, scope)
            else throw Trouble(Trouble.Code.BadCredentials, "这台设备上没有“${about.name}”的密码")
        val wire = wires.wire(place, about.origin)
        val remote = remote(about.origin, key, wire) ?: throw Trouble(Trouble.Code.BadServer, "“${about.name}”的地址不对")
        remote.setListenTransport(wires.listenWire(place, about.origin))
        val journal = journal(place)
        return Engine(
            folder(place), remote, ledger, device, writes = !about.isReadOnly,
            keep = { path, old -> records.keep(old, path, place) },
            progress = { done, all -> scope.launch { keeper.told(done, all, place) } },
            gap = pace.gap, patience = pace.sync,
            habits = about.habits,
            rechoose = { next ->
                kotlinx.coroutines.withContext(lane) {
                    if (find(place) != null) change(place(place).copy(habits = next))
                }
            },
            isMetered = { network.isMetered },
            journal = journal,
        ).also { site.engine = it }
    }

    private fun secret(place: PlaceID): String? = secrets.secret(secretName(place))

    /** 这一处正用着的凭据。没有存着密码就是空的。 */
    fun key(place: PlaceID): Key? {
        val site = site(place)
        if (site.key == null) secret(place)?.let { saved ->
            val k = keyFor(saved)
            adopt(k, place, saved)
            share(k, saved)
        }
        return site.key
    }

    /** 同一次登录还连着别处的，现在就一起登记。 */
    fun share(key: Key, saved: String) {
        if (!key.isGrant) return
        for (place in places) {
            if (!place.origin.takesGrant) continue
            val other = all[place.id] ?: continue
            if (other.key == null && secret(place.id) == saved) {
                adopt(key, place.id, saved)
            }
        }
    }

    /**
     * 同一次登录只有一个在用：看仓库、连上、两处来源用同一份的，都是它。令牌换一次旧的就作废，各换各的，先换的那一份就丢了。
     */
    fun keyFor(secret: String): Key {
        if (Grant.of(secret) == null) return Key(secret, signIn, scope)
        // 看仓库的时候换过的，拿新的那一份来也是它。登录好了还没连上的，换过了也要跟着存。
        return keys[secret] ?: keys.values.firstOrNull { it.secret == secret } ?: Key(secret, signIn, scope).also {
            it.store(entrance, entrance::renewed)
            keys[secret] = it
        }
    }

    /** 从现在起这一处就用它，换了新的令牌也由它存回密钥库。`saved` 是密钥库里现在存着的。 */
    fun adopt(key: Key, place: PlaceID, saved: String) {
        val site = site(place)
        if (site.key !== key) {
            site.key?.leave(site)
            site.key = key
            key.store(site) { setSecret(it, place) }
        }
        // 定下来之前就换过的，补存一次。
        val now = key.secret
        if (now != saved) setSecret(now, place)
        key.leave(entrance)
        entrance.used(now)
    }

    fun setSecret(secret: String?, place: PlaceID) = secrets.set(secret, secretName(place))

    private fun secretName(place: PlaceID) = "place-$place"

    companion object {
        fun unknown() = Trouble(Trouble.Code.NotFound, "这个来源已经断开了")
    }
}
