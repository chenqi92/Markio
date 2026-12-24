package com.welape.markio.library

import com.welape.markio.text.Handoff
import com.welape.markio.text.TextCodec
import java.io.IOException
import java.io.OutputStream
import java.util.UUID
import java.util.zip.ZipEntry
import java.util.zip.ZipOutputStream
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.withContext

/** 要带走的几篇和它们用到的文件。先给人看，再抄出去。 */
class Outgoing internal constructor(
    val place: PlaceID,
    val files: List<File>,
    /** 没带上的，写在哪一篇里、原文、为什么。 */
    val left: List<Handoff.Left>,
    /** 还没下载到这台设备上的附件，带不了。 */
    val away: List<String>,
    /** 去掉了几块账号。 */
    val secrets: Int,
    internal val job: Handoff,
    internal val codings: Map<String, TextCodec.Encoding>,
) {
    /** [path] 是在来源里的位置，[goal] 是抄出去放在哪里。 */
    data class File(val path: String, val goal: String, val isDoc: Boolean, val size: Long)
}

/** 抄出去的放到哪里：一个文件夹，或者一个压缩包。都会等磁盘。 */
internal interface Parcel {
    fun put(path: String, data: ByteArray)

    /** 全抄好了，换成正式的名字。返回真正用的名字。 */
    fun finish(): String

    /** 停下来或者出了错，只收掉自己刚建的。 */
    fun abandon()
}

/** 放进一个新的文件夹。先抄在旁边，全抄好了才换成正式的名字；名字有人用了就往后编号，绝不并进别人的文件夹。 */
internal class FolderParcel(private val tree: Tree, private val name: String) : Parcel {
    private val draft = ".$name-${UUID.randomUUID().toString().take(8)}"

    override fun put(path: String, data: ByteArray) = tree.create(Paths.join(draft, path), data)

    override fun finish(): String = generateSequence(1) { it + 1 }.map { if (it == 1) name else "$name $it" }.first { goal ->
        if (tree.look(goal) != null) return@first false
        try {
            tree.move(draft, goal)
            true
        } catch (trouble: Trouble) {
            // 刚看过没有，转眼又有了。
            if (trouble.code != Trouble.Code.Exists) throw trouble
            false
        }
    }

    override fun abandon() {
        if (tree.look(draft) != null) tree.remove(draft)
    }
}

/** 放进一个压缩包，都在一个叫 `name` 的文件夹里。停下来时没写完的那个文件由叫的人去删。 */
internal class ZipParcel(out: OutputStream, private val name: String) : Parcel {
    private val zip = ZipOutputStream(out)

    private fun <T> guard(work: () -> T): T = try {
        work()
    } catch (error: IOException) {
        throw Trouble(Trouble.Code.Other, "压缩包没写成：${error.message}", error)
    }

    override fun put(path: String, data: ByteArray) = guard {
        zip.putNextEntry(ZipEntry("$name/$path"))
        zip.write(data)
        zip.closeEntry()
    }

    override fun finish(): String = guard {
        zip.finish()
        zip.flush()
        name
    }

    override fun abandon() = Unit
}

/** 带走几篇：抄成一个普通的文件夹，离开这个资料库也看得到图、点得开链接。原来的一个字节都不动。 */
internal class Handing(private val sites: Sites, private val docs: Docs, private val trees: Trees) {
    private val catalog get() = sites.records.catalog

    /** 都有哪些要抄，什么都不写。`withLinked` 是它们链接到的文档也带一层。 */
    suspend fun plan(ids: List<DocID>, withLinked: Boolean): Outgoing {
        val known = ids.mapNotNull(catalog::known).filter { !it.isGone }
        val place = known.firstOrNull()?.place ?: throw Docs.gone()
        if (known.any { it.place != place }) throw Trouble(Trouble.Code.Other, "一次只能带同一个来源里的")
        sites.keeper.surveyed(place)
        val names = catalog.links(place)
        val hints = HashMap(docs.codings)
        val chosen = known.mapTo(HashSet()) { it.path }
        val context = currentCoroutineContext()
        return sites.folder(place).run { folder ->
            val codings = HashMap<String, TextCodec.Encoding>()
            val job = Handoff(known.map { it.path }, withLinked, names) { path ->
                context.ensureActive()
                val item = folder.item(path)
                // 选中的读不出来要说，顺带的读不出来就当没带上。
                if (path !in chosen && item?.isAway != false) return@Handoff null
                try {
                    Docs.checkSize(item?.size ?: 0)
                    val read = Coding.readHinted(catalog.id(path, place)?.let { hints[it] }, folder.read(path), path)
                    codings[path] = read.coding.encoding
                    read.text
                } catch (trouble: Trouble) {
                    if (path in chosen) throw trouble else null
                }
            }
            val away = ArrayList<String>()
            val files = job.copies.mapNotNull { copy ->
                val item = folder.item(copy.from)
                if (!copy.isDoc && item?.isAway != false) return@mapNotNull null.also { away.add(copy.from) }
                Outgoing.File(copy.from, copy.to, copy.isDoc, item?.size ?: 0)
            }
            Outgoing(place, files, job.left, away, job.secrets, job, codings)
        }
    }

    /** 抄进 `tree` 这个文件夹里面一个新的文件夹，返回它叫什么。 */
    suspend fun run(plan: Outgoing, tree: String, name: String, leaving: Set<String>, progress: (Int, Int) -> Unit): String {
        for (place in sites.places) {
            val isInside = when (val origin = place.origin) {
                is Place.Origin.Folder -> tree == origin.tree || Joining.isInside(tree, origin.tree)
                else -> sites.isOwn(tree)
            }
            if (isInside) throw Trouble(Trouble.Code.Other, "放到“${place.name}”外面去，不然会当成新的文档")
        }
        return run(plan, FolderParcel(trees.open(tree), name(name)), leaving, progress)
    }

    suspend fun run(plan: Outgoing, out: OutputStream, name: String, leaving: Set<String>, progress: (Int, Int) -> Unit): String =
        run(plan, ZipParcel(out, name(name)), leaving, progress)

    private fun name(name: String): String = Paths.clean(name).ifEmpty { "文档" }

    private suspend fun run(plan: Outgoing, parcel: Parcel, leaving: Set<String>, progress: (Int, Int) -> Unit): String {
        val files = plan.files.filter { it.path !in leaving }
        val without = leaving + plan.away
        try {
            files.forEachIndexed { at, file ->
                currentCoroutineContext().ensureActive()
                sites.folder(plan.place).run { source ->
                    val data = if (file.isDoc) Coding(plan.codings[file.path] ?: TextCodec.Encoding.UTF8, TextCodec.Newline.MIXED).data(plan.job.text(file.path, without)) else source.read(file.path)
                    parcel.put(file.goal, data)
                }
                progress(at + 1, files.size)
            }
            currentCoroutineContext().ensureActive()
            return away(parcel::finish)
        } catch (error: Exception) {
            withContext(NonCancellable) {
                try {
                    away(parcel::abandon)
                } catch (_: Trouble) {
                    // 收不掉的叫的人看得见名字，原因还是说头一个。
                }
            }
            throw error
        }
    }
}
