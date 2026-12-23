package com.welape.markio

import com.welape.markio.library.*
import com.welape.markio.model.Memory
import com.welape.markio.model.Shade
import java.time.Instant
import java.util.UUID
import kotlinx.coroutines.flow.MutableSharedFlow

/** 放在内存里的资料库，只有一处来源。界面的测试用它，不碰磁盘。 */
open class MemoryLibrary : Library {
    class File(val card: DocCard, var text: String, var version: Int = 1)

    override val events = MutableSharedFlow<LibraryEvent>(extraBufferCapacity = 16)
    val place = Place(UUID(0, 1), "随手记", Place.Origin.Own)
    val files = LinkedHashMap<DocID, File>()
    val bytes = HashMap<String, ByteArray>()

    fun put(path: String, text: String): File {
        val name = path.substringAfterLast('/').removeSuffix(".md")
        val card = DocCard(UUID(1, files.size.toLong()), place.id, path, name, "", Instant.now())
        return File(card, text).also { files[card.id] = it }
    }

    /** 别的设备改了这一篇。 */
    fun change(id: DocID, text: String) {
        val file = files.getValue(id)
        file.text = text
        file.version++
        events.tryEmit(LibraryEvent.Incoming(id))
    }

    override suspend fun places() = listOf(place)
    override suspend fun status(place: PlaceID) = PlaceStatus()
    override suspend fun addOwn(name: String) = place
    override suspend fun addFolder(tree: String, name: String) = place
    override suspend fun addRemote(name: String, origin: Place.Origin, secret: String) = place
    override suspend fun rename(place: PlaceID, name: String) = Unit
    override suspend fun setReadOnly(place: PlaceID, isReadOnly: Boolean) = Unit
    override suspend fun remove(place: PlaceID) = Unit
    override suspend fun refresh(place: PlaceID) = Unit
    override suspend fun answerHeld(place: PlaceID, isGone: Boolean) = Unit
    override suspend fun docs() = files.values.map { it.card }
    override suspend fun create(place: PlaceID, folder: String, name: String, text: String) = put(if (folder.isEmpty()) "$name.md" else "$folder/$name.md", text).card
    override suspend fun open(id: DocID) = files.getValue(id).let { OpenedDoc(it.card, it.text, "${it.version}") }

    override suspend fun save(id: DocID, text: String, version: String): SaveResult {
        val file = files.getValue(id)
        if (version != "${file.version}") return SaveResult.ChangedOnDisk(file.text, "${file.version}")
        file.text = text
        file.version++
        return SaveResult.Written("${file.version}")
    }

    override suspend fun setAside(id: DocID, text: String) = put(files.getValue(id).card.path.removeSuffix(".md") + "（冲突）.md", text).card
    override suspend fun move(id: DocID, path: String) = 0
    override suspend fun trash(id: DocID) { files.remove(id) }
    override suspend fun tidy(id: DocID) = Unit
    override suspend fun binned() = emptyList<Binned>()
    override suspend fun restore(one: Binned) = Unit
    override suspend fun emptyBin() = Unit
    override suspend fun history(id: DocID) = emptyList<OldVersion>()
    override suspend fun settle(copy: DocID, keepCopy: Boolean) = Unit
    override suspend fun attach(data: ByteArray, name: String, folder: String, place: PlaceID) = "$folder/$name".also { bytes[it] = data }
    override suspend fun write(data: ByteArray, path: String, place: PlaceID) { bytes[path] = data }
    override suspend fun read(path: String, place: PlaceID) = bytes[path] ?: throw Trouble(Trouble.Code.NotFound, "找不到“$path”")
    override suspend fun locate(target: String, from: DocID) = target.takeIf { it in bytes }
    override suspend fun follow(target: String, from: DocID) = docs().filter { it.name == target }
    override suspend fun search(query: String, limit: Int) = emptyList<Found>()
    override suspend fun backlinks(id: DocID) = emptyList<Found>()
    override suspend fun tags() = emptyList<TagCount>()
    override suspend fun docs(tag: String) = emptyList<DocCard>()
    override suspend fun todos(limit: Int) = emptyList<Todo>()
    override fun start() = Unit
    override suspend fun stop() = Unit
}

class PlainMemory : Memory {
    override var skin = "native"
    override var shade = Shade.Light
    override var bookColors = emptyMap<String, Int>()
}
