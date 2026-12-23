package com.welape.markio.library

import java.io.File
import java.time.Instant
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob

/** 隔多久看一眼，都是毫秒。 */
internal class Pace(
    /** 系统不会说文件夹变了，全靠自己看。 */
    val look: Long = 3_000,
    val sync: Long = 60_000,
    /** 写完以后歇一会儿再同步，接着写就接着等。 */
    val settle: Long = 2_000,
    /** 挡不住同时写的服务器，写完隔这么久回头核实一次。 */
    val recheck: Long = (Engine.CROSSING + 1) * 1_000,
)

/** 一处来源正在用的东西。 */
internal class Site(scope: CoroutineScope) {
    var folder: Folder? = null
    var ledger: Ledger? = null
    var engine: Engine? = null
    var status = PlaceStatus()

    /** 打开应用以后看过一遍了，名单是全的。 */
    var isSurveyed = false
    val surveys = Turns(scope)
    val syncs = Turns(scope)
    val minding = ArrayList<Job>()
    var waiting: Job? = null
    var recheck: Job? = null

    /** 全停下来，等手上的收好尾。 */
    suspend fun rest() {
        val jobs = minding + listOfNotNull(waiting, recheck)
        minding.clear()
        waiting = null
        recheck = null
        jobs.forEach { it.cancel() }
        syncs.stop()
        surveys.stop()
        jobs.forEach { it.join() }
    }
}

/**
 * 全部来源的家底。原件永远是文件夹里的 Markdown，这里的目录和索引都能从文件重新算出来。
 *
 * 除了 [records] 和 [hub]，别的只在 [lane] 上动，一次一个，不用锁。
 */
internal class Sites(
    private val home: File, files: File, val device: String, private val secrets: SecretStore, trees: Trees, private val transport: Transport, val pace: Pace,
) {
    val lane = Dispatchers.Default.limitedParallelism(1)
    val scope = CoroutineScope(SupervisorJob() + lane)
    val hub = Hub(scope)
    val keeper = Keeper(this)

    // 第一次用到才打开，建资料库的那一下多半在画界面的线程上。
    private val rosterHolder = lazy { Roster(home, files, trees) }
    private val recordsHolder = lazy { Records(Catalog(File(home, "catalog.sqlite")), Index(File(home, "index.sqlite")), History(File(home, "history.sqlite"))) }
    private val roster by rosterHolder
    val records by recordsHolder
    private val all by lazy { roster.entries.associateTo(HashMap()) { it.place.id to Site(scope) } }

    fun close() {
        all.values.forEach { it.ledger?.close() }
        if (rosterHolder.isInitialized()) roster.close()
        if (recordsHolder.isInitialized()) records.close()
        (transport as? AutoCloseable)?.close()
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

    fun drop(place: PlaceID): Site? {
        roster.drop(place)
        return all.remove(place)
    }

    suspend fun rest() = all.values.toList().forEach { it.rest() }

    fun folder(place: PlaceID): Folder = site(place).let { site -> site.folder ?: roster.folder(entry(place)).also { site.folder = it } }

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

    // 同步要用的

    fun isRemote(place: PlaceID): Boolean = place(place).origin.let { it is Place.Origin.WebDAV || it is Place.Origin.S3 }

    /** 不同步的来源没有。 */
    fun ledger(place: PlaceID): Ledger? {
        val site = site(place)
        if (!isRemote(place)) return null
        site.ledger?.let { return it }
        val ledger = openLedger(place)
        site.ledger = ledger
        ledger.fact(Keeper.SYNCED)?.toLongOrNull()?.let { last -> update(place) { it.copy(lastSynced = Instant.ofEpochMilli(last)) } }
        return ledger
    }

    fun openLedger(place: PlaceID) = Ledger(File(home, "sync/$place.sqlite"))

    /** 应用里删的、改的名，不见了不用再问。 */
    fun allow(path: String, place: PlaceID) {
        ledger(place)?.allow(listOf(path))
    }

    fun remote(origin: Place.Origin, secret: String): Remote? = origin.remote(secret, transport)

    fun engine(place: PlaceID): Engine {
        val site = site(place)
        site.engine?.let { return it }
        val about = place(place)
        val ledger = ledger(place) ?: throw unknown()
        val secret = secrets.secret(secretName(place)) ?: throw Trouble(Trouble.Code.BadCredentials, "这台设备上没有“${about.name}”的密码，请断开以后重新连一次")
        val remote = remote(about.origin, secret) ?: throw Trouble(Trouble.Code.BadServer, "“${about.name}”的地址不对，请断开以后重新连一次")
        return Engine(folder(place), remote, ledger, device, writes = !about.isReadOnly, keep = { path, old -> records.keep(old, path, place) })
            .also { site.engine = it }
    }

    fun setSecret(secret: String?, place: PlaceID) = secrets.set(secret, secretName(place))

    private fun secretName(place: PlaceID) = "place-$place"

    companion object {
        fun unknown() = Trouble(Trouble.Code.NotFound, "这个来源已经断开了")
    }
}
