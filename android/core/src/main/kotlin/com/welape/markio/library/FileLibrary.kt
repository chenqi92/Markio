package com.welape.markio.library

import java.io.File
import java.util.UUID
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

/**
 * 资料库。`home` 放目录、索引、历史、同步记录和远端来源在本机的那一份；`files` 是用户看得见的地方，应用自己建的来源各占一个文件夹。
 *
 * 两处都可以整个挪走再打开：里面只记相对的位置。
 */
class FileLibrary internal constructor(home: File, files: File, device: String, secrets: SecretStore, trees: Trees, transport: Transport, pace: Pace) : Library {
    constructor(home: File, files: File, device: String, secrets: SecretStore, trees: Trees) : this(home, files, device, secrets, trees, Web(), Pace())

    internal val sites = Sites(home, files, device, secrets, trees, transport, pace)
    private val docs = Docs(sites)
    private val lookup = Lookup(sites)
    private val joining = Joining(sites)

    override val events get() = sites.hub.events

    /** 看的，不想看了可以随时丢下。 */
    private suspend fun <T> seeing(work: suspend () -> T): T = withContext(sites.lane) { plainly(work) }

    /** 要写的，开了头就做完：界面关掉了也不能写到一半，字不能丢。 */
    private suspend fun <T> writing(work: suspend () -> T): T = withContext(NonCancellable) { withContext(sites.lane) { plainly(work) } }

    /** 不让里面的错误直接漏到界面上。 */
    private suspend fun <T> plainly(work: suspend () -> T): T = try {
        work()
    } catch (failure: Database.Failure) {
        throw Trouble(Trouble.Code.Other, "资料库打不开：${failure.message}", failure)
    }

    // 来源

    override suspend fun places() = seeing { sites.places }
    override suspend fun status(place: PlaceID) = seeing { sites.find(place)?.status ?: PlaceStatus() }
    override suspend fun addOwn(name: String) = writing { joining.own(name) }
    override suspend fun addFolder(tree: String, name: String) = writing { joining.folder(tree, name) }
    override suspend fun addRemote(name: String, origin: Place.Origin, secret: String) = seeing { joining.remote(name, origin, secret) }
    override suspend fun rename(place: PlaceID, name: String) = writing { joining.rename(place, name) }
    override suspend fun setReadOnly(place: PlaceID, isReadOnly: Boolean) = writing { joining.setReadOnly(place, isReadOnly) }
    override suspend fun remove(place: PlaceID) = writing { joining.remove(place) }
    override suspend fun refresh(place: PlaceID) = seeing { sites.keeper.refresh(place) }
    override suspend fun answerHeld(place: PlaceID, isGone: Boolean) = writing { sites.keeper.answerHeld(place, isGone) }

    // 文档

    override suspend fun docs() = seeing { sites.records.catalog.cards() }
    override suspend fun create(place: PlaceID, folder: String, name: String, text: String) = writing { docs.create(place, folder, name, text) }
    override suspend fun open(id: DocID) = seeing { docs.open(id) }
    override suspend fun save(id: DocID, text: String, version: String) = writing { docs.save(id, text, version) }
    override suspend fun setAside(id: DocID, text: String) = writing { docs.setAside(id, text) }
    override suspend fun move(id: DocID, path: String) = writing { Moving(sites, id).run(path) }
    override suspend fun trash(id: DocID) = writing { docs.trash(id) }
    override suspend fun tidy(id: DocID) = writing { docs.tidy(id) }
    override suspend fun binned() = seeing { docs.binned() }
    override suspend fun restore(one: Binned) = writing { docs.restore(one.path, one.place, one.date) }
    override suspend fun emptyBin() = writing { docs.emptyBin() }
    override suspend fun history(id: DocID) = seeing { docs.history(id) }
    override suspend fun settle(copy: DocID, keepCopy: Boolean) = writing { docs.settle(copy, keepCopy) }
    override suspend fun attach(data: ByteArray, name: String, folder: String, place: PlaceID) = writing { docs.attach(data, name, folder, place) }
    override suspend fun write(data: ByteArray, path: String, place: PlaceID) = writing { docs.write(data, path, place) }
    override suspend fun read(path: String, place: PlaceID) = seeing { docs.read(path, place) }

    internal suspend fun trashed(place: PlaceID) = seeing { docs.trashed(place) }
    internal suspend fun restore(path: String, place: PlaceID) = writing { docs.restore(path, place) }

    // 查

    override suspend fun locate(target: String, from: DocID) = seeing { lookup.locate(target, from) }
    override suspend fun follow(target: String, from: DocID) = seeing { lookup.follow(target, from) }
    override suspend fun search(query: String, limit: Int) = seeing { lookup.search(query, limit) }
    override suspend fun backlinks(id: DocID) = seeing { lookup.backlinks(id) }
    override suspend fun tags() = seeing { lookup.tags() }
    override suspend fun docs(tag: String) = seeing { lookup.docs(tag) }
    override suspend fun todos(limit: Int) = seeing { lookup.todos(limit) }

    // 跟上外面的变化

    override fun start() {
        sites.scope.launch {
            try {
                plainly { sites.keeper.start() }
            } catch (_: Trouble) {
                // 打不开的，界面取列表时会说原因。
            }
        }
    }

    override suspend fun stop() = writing { sites.keeper.stop() }

    /** 不再用了。应用里它跟着进程活着，只有测试要关。 */
    internal suspend fun close() {
        stop()
        withContext(sites.lane) { sites.close() }
    }
}
