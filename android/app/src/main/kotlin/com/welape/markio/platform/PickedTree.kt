package com.welape.markio.platform

import android.content.ContentResolver
import android.net.Uri
import android.provider.DocumentsContract
import android.provider.DocumentsContract.Document
import android.webkit.MimeTypeMap
import com.welape.markio.library.Tree
import com.welape.markio.library.Trouble
import com.welape.markio.library.Trouble.Code
import com.welape.markio.library.readSome
import java.io.FileNotFoundException
import java.io.IOException
import java.time.Instant
import java.util.UUID
import java.util.concurrent.ConcurrentHashMap

/**
 * 用系统选择器挑的文件夹：手机里的、存储卡上的、别家网盘的，都走这一套。
 *
 * 系统不认路径，只认每个文件的编号，编号要一层层问。问过的记着，用的时候不对了再问一遍。
 */
class PickedTree(private val resolver: ContentResolver, private val tree: Uri) : Tree {
    private val ids = ConcurrentHashMap<String, String>()

    /** 手机自己的存储：编号就是路径，记着的编号查得到就一定还在原来的地方。 */
    private val isLocal = tree.authority == "com.android.externalstorage.documents"

    /** 只能打开来覆盖，断在半路就只剩一截。 */
    override val isSteady get() = false

    // region 看

    private class Row(val id: String, val flags: Int, val entry: Tree.Entry)

    override fun list(folder: String): List<Tree.Entry> = guard(folder) { rows(folder).map { it.entry } }

    override fun look(path: String): Tree.Entry? = guard(path) { find(path)?.entry }

    override fun read(path: String): ByteArray = guard(path) {
        val row = find(path) ?: throw missing(path)
        resolver.openInputStream(uri(row.id))?.use { it.readBytes() } ?: throw IOException("打不开")
    }

    override fun glance(path: String, most: Int): ByteArray = guard(path) {
        val row = find(path) ?: throw missing(path)
        resolver.openInputStream(uri(row.id))?.use { it.readSome(most) } ?: throw IOException("打不开")
    }

    private fun find(path: String): Row? {
        if (path.isEmpty()) return Row(DocumentsContract.getTreeDocumentId(tree), 0, Tree.Entry("", true, 0, Instant.EPOCH, ""))
        val name = path.substringAfterLast('/')
        if (isLocal) ids[path]?.let { id -> known(id)?.takeIf { it.entry.name == name }?.let { return it } }
        val folder = path.substringBeforeLast('/', "")
        return try {
            rows(folder).firstOrNull { it.entry.name == name }
        } catch (error: Trouble) {
            // 上面那一层就没有，里面自然也没有。
            if (error.code == Code.NotFound) null else throw error
        }
    }

    /** 挑的那个文件夹自己没了：删了、改了名、存储卡拔了。别家网盘答不上来多半是网断了，不能这么说。 */
    private fun isGone() = isLocal && try {
        resolver.query(uri(DocumentsContract.getTreeDocumentId(tree)), COLUMNS, null, null)?.use { !it.moveToFirst() } ?: true
    } catch (_: RuntimeException) {
        false
    }

    private fun known(id: String): Row? = try {
        resolver.query(uri(id), COLUMNS, null, null)?.use { if (it.moveToFirst()) row(it) else null }
    } catch (_: RuntimeException) {
        // 问不着就当不知道，下面从头再问。
        null
    }

    private fun rows(folder: String): List<Row> {
        val id = folderId(folder) ?: throw missing(folder)
        val rows = try {
            ask(id)
        } catch (error: IOException) {
            if (folder.isEmpty()) throw if (isGone()) missing(folder) else error
            // 记着的编号旧了，从最外面重新找一遍。
            ids.remove(folder)
            ask(folderId(folder) ?: throw missing(folder))
        }
        for (row in rows) ids[join(folder, row.entry.name)] = row.id
        return rows
    }

    private fun folderId(folder: String): String? {
        if (folder.isEmpty()) return DocumentsContract.getTreeDocumentId(tree)
        ids[folder]?.let { return it }
        val row = find(folder) ?: return null
        if (!row.entry.isFolder) throw Trouble(Code.NotFound, "“${row.entry.name}”不是文件夹")
        return row.id
    }

    /** 一层里的全部。网盘先给一部分、说还在取的，等它取完；等不到就算没看成，不能当成别的都删了。 */
    private fun ask(id: String): List<Row> {
        val children = DocumentsContract.buildChildDocumentsUriUsingTree(tree, id)
        repeat(20) { round ->
            if (round > 0) Thread.sleep(300)
            val cursor = resolver.query(children, COLUMNS, null, null) ?: throw IOException("系统没有回答")
            cursor.use {
                it.extras.getString(DocumentsContract.EXTRA_ERROR)?.let { said -> throw IOException(said) }
                if (it.extras.getBoolean(DocumentsContract.EXTRA_LOADING)) return@use
                val rows = ArrayList<Row>()
                while (it.moveToNext()) row(it)?.let(rows::add)
                // 有的网盘里同一层可以有两个同名的，认编号在前的那个，每次都认同一个。
                return rows.sortedBy(Row::id).distinctBy { row -> row.entry.name }
            }
        }
        throw Trouble(Code.Offline, "这个文件夹还没取完，等一会儿再试")
    }

    private fun row(cursor: android.database.Cursor): Row? {
        val id = cursor.getString(0) ?: return null
        val name = cursor.getString(1) ?: return null
        val flags = cursor.getInt(5)
        // 网盘里的在线文档没有文件可读；名字里带斜杠的写不成路径。
        if (flags and Document.FLAG_VIRTUAL_DOCUMENT != 0 || '/' in name || name.isEmpty()) return null
        val isFolder = cursor.getString(2) == Document.MIME_TYPE_DIR
        val size = if (cursor.isNull(3)) 0 else cursor.getLong(3)
        val modified = if (cursor.isNull(4)) 0 else cursor.getLong(4)
        return Row(id, flags, Tree.Entry(name, isFolder, size, Instant.ofEpochMilli(modified), if (modified > 0) "$size-$modified" else "", flags and Document.FLAG_PARTIAL != 0))
    }

    // endregion

    // region 写

    override fun create(path: String, data: ByteArray) = guard(path) {
        val id = make(path, mime(path))
        try {
            resolver.pour(uri(id), data)
        } catch (error: Exception) {
            // 只写了一截的不留着，免得被当成一篇真的文档。
            runCatching { DocumentsContract.deleteDocument(resolver, uri(id)) }
            ids.remove(path)
            throw error
        }
    }

    override fun replace(path: String, data: ByteArray) = guard(path) { resolver.pour(uri((find(path) ?: throw missing(path)).id), data) }

    override fun makeFolder(folder: String) = guard(folder) { make(folder, Document.MIME_TYPE_DIR); Unit }

    override fun remove(path: String) = guard(path) {
        val row = find(path) ?: throw missing(path)
        if (!DocumentsContract.deleteDocument(resolver, uri(row.id))) throw IOException("系统不让删")
        forget(path)
    }

    override fun move(from: String, to: String) = guard(from) {
        val row = find(from) ?: throw missing(from)
        val (oldFolder, newFolder) = from.substringBeforeLast('/', "") to to.substringBeforeLast('/', "")
        val (oldName, newName) = row.entry.name to to.substringAfterLast('/')
        if (from == to || find(to) != null) throw Trouble(Code.Exists, "“$newName”已经有了")
        val folder = ensure(newFolder)
        when {
            oldFolder == newFolder -> rename(row, oldName, newName, join(newFolder, newName))
            oldName == newName && carry(row, oldFolder, folder, to) -> Unit
            row.entry.isFolder -> relay(row, from, to)
            else -> copy(from, to)
        }
        forget(from)
    }

    /** 只改大小写时系统会觉得名字已经有了，先绕到一个没人用的名字。 */
    private fun rename(row: Row, old: String, new: String, path: String) {
        var id = row.id
        if (old.equals(new, ignoreCase = true)) id = rename(id, "$new~${UUID.randomUUID().toString().take(8)}")
        id = rename(id, new)
        val now = known(id)?.entry?.name
        if (now != null && now != new) {
            // 被占了，系统自作主张加了编号，放回去。
            runCatching { rename(id, old) }
            throw Trouble(Code.Exists, "“$new”已经有了")
        }
        ids[path] = id
    }

    private fun rename(id: String, name: String): String =
        DocumentsContract.renameDocument(resolver, uri(id), name)?.let(DocumentsContract::getDocumentId) ?: id

    /** 系统会挪就让它挪。不会的返回假。 */
    private fun carry(row: Row, from: String, folder: String, to: String): Boolean {
        if (row.flags and Document.FLAG_SUPPORTS_MOVE == 0) return false
        val moved = try {
            DocumentsContract.moveDocument(resolver, uri(row.id), uri(folderId(from) ?: return false), uri(folder))
        } catch (_: FileNotFoundException) {
            null
        } catch (_: RuntimeException) {
            null
        } ?: return false
        ids[to] = DocumentsContract.getDocumentId(moved)
        return true
    }

    /** 换了地方又换了名字的文件夹，或者系统不会整个挪的。 */
    private fun relay(row: Row, from: String, to: String) {
        val (oldFolder, newFolder) = from.substringBeforeLast('/', "") to to.substringBeforeLast('/', "")
        val halfway = join(newFolder, row.entry.name)
        if (halfway != to && find(halfway) == null && carry(row, oldFolder, ensure(newFolder), halfway)) {
            val moved = find(halfway) ?: throw missing(halfway)
            return rename(moved, row.entry.name, to.substringAfterLast('/'), to).also { forget(halfway) }
        }
        // 里面的一个个挪过去。断在半路，两边加起来还是全的。
        make(to, Document.MIME_TYPE_DIR)
        for (inner in rows(from)) move(join(from, inner.entry.name), join(to, inner.entry.name))
        // 有的东西不列出来，看着空的不一定真空，那样的留着。
        if (isBare(row.id)) remove(from)
    }

    private fun isBare(id: String) = resolver.query(DocumentsContract.buildChildDocumentsUriUsingTree(tree, id), COLUMNS, null, null)
        ?.use { it.count == 0 && !it.extras.getBoolean(DocumentsContract.EXTRA_LOADING) } == true

    /** 只收手机自己存储里的：那里有什么当场就说得准。别家网盘给的可能是旧的，别处刚放进去的会跟着没了。 */
    override fun prune(folder: String): Boolean = isLocal && folder.isNotEmpty() && guard(folder) {
        val row = find(folder)
        if (row?.entry?.isFolder == true && isBare(row.id)) true.also { remove(folder) } else false
    }

    /** 抄过去，读回来一字不差，才删原来的。 */
    private fun copy(from: String, to: String) {
        val data = read(from)
        create(to, data)
        if (!read(to).contentEquals(data)) throw Trouble(Code.Other, "“${to.substringAfterLast('/')}”没抄全，原来的还在")
        remove(from)
    }

    /** 建一个空的，名字必须就是要的那个。 */
    private fun make(path: String, mime: String): String {
        val name = path.substringAfterLast('/')
        val folder = ensure(path.substringBeforeLast('/', ""))
        if (find(path) != null) throw Trouble(Code.Exists, "“$name”已经有了")
        val made = DocumentsContract.createDocument(resolver, uri(folder), mime, name) ?: throw IOException("系统没建成")
        val id = DocumentsContract.getDocumentId(made)
        val now = known(id)?.entry?.name
        if (now != null && now != name) {
            // 刚好被别人占了，或者这块盘放不下这样的名字。
            runCatching { DocumentsContract.deleteDocument(resolver, made) }
            if (find(path) != null) throw Trouble(Code.Exists, "“$name”已经有了")
            throw Trouble(Code.InvalidName, "这里不能用“$name”这个名字")
        }
        ids[path] = id
        return id
    }

    private fun ensure(folder: String): String {
        if (folder.isEmpty()) return DocumentsContract.getTreeDocumentId(tree)
        val row = find(folder) ?: return make(folder, Document.MIME_TYPE_DIR)
        if (!row.entry.isFolder) throw Trouble(Code.Exists, "“${row.entry.name}”是个文件，不是文件夹")
        return row.id
    }

    /** 名字和类型对得上，系统才不会在后面再加一个扩展名。 */
    private fun mime(path: String) = MimeTypeMap.getSingleton().getMimeTypeFromExtension(path.substringAfterLast('.', "").lowercase()) ?: "application/octet-stream"

    // endregion

    private fun uri(id: String): Uri = DocumentsContract.buildDocumentUriUsingTree(tree, id)
    private fun join(folder: String, name: String) = if (folder.isEmpty()) name else "$folder/$name"
    private fun missing(path: String) = Trouble(Code.NotFound, if (path.isEmpty()) "这个文件夹不在了" else "“${path.substringAfterLast('/')}”不在了")

    private fun forget(path: String) {
        ids.remove(path)
        ids.keys.removeAll { it.startsWith("$path/") }
    }

    private fun <T> guard(path: String, work: () -> T): T = plainly(if (path.isEmpty()) "这个文件夹" else "“${path.substringAfterLast('/')}”", "，要重新挑一次文件夹", work)

    private companion object {
        val COLUMNS = arrayOf(
            Document.COLUMN_DOCUMENT_ID, Document.COLUMN_DISPLAY_NAME, Document.COLUMN_MIME_TYPE, Document.COLUMN_SIZE, Document.COLUMN_LAST_MODIFIED, Document.COLUMN_FLAGS,
        )
    }
}
