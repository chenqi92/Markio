package com.welape.markio.library

import kotlinx.coroutines.flow.SharedFlow

/** 所有来源合成的一个库。文件是原件，目录和索引丢了可以重建。 */
interface Library {
    val events: SharedFlow<LibraryEvent>
    suspend fun places(): List<Place>
    suspend fun status(place: PlaceID): PlaceStatus

    /** 在应用自己的地方开一处来源。 */
    suspend fun addOwn(name: String): Place
    suspend fun addFolder(tree: String, name: String): Place

    /** 连得上才加进来，密码不对、地址不通都会抛 [Trouble]。 */
    suspend fun addRemote(name: String, origin: Place.Origin, secret: String): Place
    suspend fun rename(place: PlaceID, name: String)
    suspend fun setReadOnly(place: PlaceID, isReadOnly: Boolean)

    /** 断开。原来的文件都不动。 */
    suspend fun remove(place: PlaceID)
    suspend fun refresh(place: PlaceID)

    /** 对面少了一大批，是不是真删了由人来答。 */
    suspend fun answerHeld(place: PlaceID, isGone: Boolean)

    suspend fun docs(): List<DocCard>
    suspend fun create(place: PlaceID, folder: String, name: String, text: String): DocCard
    suspend fun open(id: DocID): OpenedDoc

    /** `version` 是打开或上次存完时的那一版，磁盘上已经不是它就不写。 */
    suspend fun save(id: DocID, text: String, version: String): SaveResult

    /** 和正写着的合不到一起，别处的那份放在旁边，名字里写明是冲突的。 */
    suspend fun setAside(id: DocID, text: String): DocCard

    /** 改名、挪地方，连着的链接一起改。返回改了几篇。 */
    suspend fun move(id: DocID, path: String): Int
    suspend fun trash(id: DocID)

    /** 写完离开时收拾一下还叫“未命名”的：一个字都没写过就不留，写了的拿开头那句当名字。 */
    suspend fun tidy(id: DocID)

    /** 各处的回收站里有什么，最近扔的在前。设成只看不改的来源放不回去，不列。 */
    suspend fun binned(): List<Binned>
    suspend fun restore(one: Binned)

    /** 真的删掉，找不回来了。 */
    suspend fun emptyBin()
    suspend fun history(id: DocID): List<OldVersion>
    suspend fun settle(copy: DocID, keepCopy: Boolean)
    suspend fun attach(data: ByteArray, name: String, folder: String, place: PlaceID): String
    suspend fun write(data: ByteArray, path: String, place: PlaceID)
    suspend fun read(path: String, place: PlaceID): ByteArray

    suspend fun locate(target: String, from: DocID): String?
    suspend fun follow(target: String, from: DocID): List<DocCard>
    suspend fun search(query: String, limit: Int = 50): List<Found>
    suspend fun backlinks(id: DocID): List<Found>
    suspend fun tags(): List<TagCount>
    suspend fun docs(tag: String): List<DocCard>
    suspend fun todos(limit: Int = 200): List<Todo>

    fun start()
    suspend fun stop()
}
