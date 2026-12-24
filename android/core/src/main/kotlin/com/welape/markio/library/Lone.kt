package com.welape.markio.library

import java.io.File
import java.net.URLDecoder
import java.nio.ByteBuffer
import java.time.Instant
import java.util.UUID

/**
 * 直接打开的一个文件：在文件管理器里点的、别的应用交过来的。
 *
 * 不算哪个来源里的，不去看它旁边有什么，也不在旁边留下东西。以前的版本照样留着。
 */
internal class Lone(val id: DocID, val name: String, val file: LoneFile, val folder: Folder) {
    /** 上次看的时候是哪一版。 */
    var version = ""

    fun card(text: String): DocCard {
        val modified = folder.item(name)?.modified ?: Instant.now()
        // 配置、日志里的井号不是标题。
        if (!Paths.isDoc(name)) return DocCard(id, id, name, FileNode(name).name, "", modified)
        val reading = Reading(text.toByteArray())
        return DocCard(id, id, name, reading.title ?: Paths.stem(name), reading.excerpt, modified, words = reading.words)
    }
}

/** 只有一个文件的树，读写照文件夹里的那一套来。 */
private class LoneTree(private val file: LoneFile) : Tree {
    override val isSteady get() = false
    override fun list(folder: String) = listOfNotNull(file.look())
    override fun look(path: String) = file.look()
    override fun read(path: String) = file.read()
    override fun replace(path: String, data: ByteArray) = file.replace(data)
    override fun create(path: String, data: ByteArray) = refuse()
    override fun makeFolder(folder: String) = refuse()
    override fun move(from: String, to: String) = refuse()
    override fun remove(path: String) = refuse()
    private fun refuse(): Nothing = throw Trouble(Trouble.Code.NoPermission, "这个文件是单独打开的，动不了它旁边的东西")
}

/** 单独打开的那几个。 */
internal class Lones(private val sites: Sites, private val home: File, private val trees: Trees) {
    private val all = HashMap<DocID, Lone>()

    /** 同一个地址每次都是同一个编号，以前的版本才接得上。 */
    fun id(address: String): DocID = ByteBuffer.wrap(Digest.sha256("单独打开 $address".toByteArray())).let { UUID(it.getLong(), it.getLong()) }

    /** 打开过的，上次打开应用时的也算。都不是就是空的。 */
    fun find(id: DocID): Lone? = all[id] ?: sites.marks.lone(id)?.let { open(it.path, it.name) }

    /** 不碰文件，只记下在哪里。`name` 带扩展名。 */
    private fun open(address: String, name: String): Lone {
        val id = id(address)
        val spare = Spare(DiskTree(File(home, "写到一半/单独的/$id").toPath()))
        val file = trees.file(address)
        return Lone(id, name, file, Folder(LoneTree(file), spare) { data, _ -> sites.records.keep(data, id, isAlways = true) }).also { all[id] = it }
    }

    suspend fun open(address: String): Lone {
        all[id(address)]?.let { return it }
        val file = away { trees.file(address).look() } ?: throw Trouble(Trouble.Code.NotFound, "这个文件不在了")
        return open(address, file.name)
    }

    /** 别的软件可能改过，回到这里时看一眼。返回变过的。 */
    suspend fun changed(): List<DocID> = all.values.filter { it.version.isNotEmpty() }.mapNotNull { lone ->
        val now = try {
            lone.folder.run { it.version(lone.name) }
        } catch (_: Trouble) {
            null
        }
        if (now == null || now == lone.version) return@mapNotNull null
        lone.version = now
        lone.id
    }

    companion object {
        /** `address` 这个文件在 `tree` 这个文件夹里的哪里，不在里面就是空的。编号里写着路径的才看得出来，手机自己的存储就是。 */
        fun inside(address: String, tree: String): String? {
            if (address.startsWith("$tree/") && !address.startsWith("content:")) return address.substring(tree.length + 1)
            val (source, root) = parts(tree, "/tree/") ?: return null
            val (other, file) = parts(address, "/document/") ?: return null
            // 从别的文件夹里挑出来的，地址里会带着那个文件夹。
            if (source != other.substringBefore("/tree/")) return null
            val lead = if (root.endsWith(":")) root else "$root/"
            return file.takeIf { it.startsWith(lead) && it.length > lead.length }?.substring(lead.length)
        }

        private fun parts(address: String, mark: String): Pair<String, String>? {
            val at = address.lastIndexOf(mark)
            if (!address.startsWith("content://") || at < 0) return null
            val id = address.substring(at + mark.length).substringBefore('?').substringBefore('/')
            // 加号就是加号，不是空格。
            return try {
                address.substring(0, at) to URLDecoder.decode(id.replace("+", "%2B"), "UTF-8")
            } catch (_: IllegalArgumentException) {
                null
            }
        }
    }
}
