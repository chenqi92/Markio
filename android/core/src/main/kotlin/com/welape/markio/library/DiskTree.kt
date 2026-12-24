package com.welape.markio.library

import java.io.IOException
import java.io.InputStream
import java.nio.ByteBuffer
import java.nio.channels.FileChannel
import java.nio.file.AccessDeniedException
import java.nio.file.DirectoryIteratorException
import java.nio.file.DirectoryNotEmptyException
import java.nio.file.FileAlreadyExistsException
import java.nio.file.FileSystemException
import java.nio.file.Files
import java.nio.file.InvalidPathException
import java.nio.file.LinkOption.NOFOLLOW_LINKS
import java.nio.file.NoSuchFileException
import java.nio.file.NotDirectoryException
import java.nio.file.Path
import java.nio.file.StandardCopyOption.ATOMIC_MOVE
import java.nio.file.StandardOpenOption.CREATE_NEW
import java.nio.file.StandardOpenOption.WRITE
import java.nio.file.attribute.BasicFileAttributes
import java.nio.file.attribute.FileTime
import java.time.Instant
import java.util.UUID

/** 读到这么多为止，不够就读完。`readNBytes` 要新一点的安卓才有。 */
fun InputStream.readSome(most: Int): ByteArray {
    val out = ByteArray(most)
    var size = 0
    while (size < most) size += read(out, size, most - size).also { if (it < 0) return out.copyOf(size) }
    return out
}

/** 普通文件夹。先写到旁边再换上去，写到一半断了也不会坏掉原来的。 */
class DiskTree(private val root: Path) : Tree {
    override val isSteady get() = true

    override fun list(folder: String): List<Tree.Entry> = guard(folder) { at ->
        Files.newDirectoryStream(at).use { stream ->
            stream.mapNotNull { file ->
                val name = file.fileName.toString()
                // 名字不是正经文字的，转一圈就找不回来了，不碰。
                if (at.resolve(name) == file) facts(file)?.entry(name) else null
            }
        }
    }

    override fun look(path: String): Tree.Entry? = guard(path) { facts(it)?.entry(it.fileName.toString()) }

    override fun read(path: String): ByteArray = guard(path) { Files.readAllBytes(it) }

    override fun glance(path: String, most: Int): ByteArray = guard(path) { file -> Files.newInputStream(file).use { it.readSome(most) } }

    override fun makeFolder(folder: String): Unit = guard(folder) { at ->
        Files.createDirectories(at.parent)
        Files.createDirectory(at)
    }

    override fun create(path: String, data: ByteArray) = drafting(path, data) { draft, goal -> place(draft, goal) }

    override fun replace(path: String, data: ByteArray) = drafting(path, data) { draft, goal -> Files.move(draft, goal, ATOMIC_MOVE) }

    override fun move(from: String, to: String) = guard(from) { old ->
        guard(to) { new ->
            val source = facts(old) ?: throw NoSuchFileException(from)
            val taken = facts(new)
            Files.createDirectories(new.parent)
            when {
                taken == null -> place(old, new)
                source.key == null || source.key != taken.key || old == new -> throw FileAlreadyExistsException(to)
                else -> recase(old, new)
            }
        }
    }

    override fun remove(path: String) = guard(path) { delete(it) }

    override fun prune(folder: String): Boolean = guard(folder) { at ->
        try {
            // 里面还有东西，系统自己就不让删。
            Files.isDirectory(at, NOFOLLOW_LINKS) && Files.deleteIfExists(at)
        } catch (_: DirectoryNotEmptyException) {
            false
        }
    }

    private fun delete(file: Path) {
        if (Files.isDirectory(file, NOFOLLOW_LINKS)) Files.newDirectoryStream(file).use { it.forEach(::delete) }
        Files.delete(file)
    }

    /** 只改大小写。不分大小写的盘上直接改会什么都不发生，要绕一下；中间断了也只是名字怪一点，不会当成草稿清掉。 */
    private fun recase(old: Path, new: Path) {
        val halfway = new.resolveSibling("${new.fileName}~${UUID.randomUUID().toString().take(8)}")
        place(old, halfway)
        try {
            place(halfway, new)
        } catch (error: IOException) {
            place(halfway, old)
            throw error
        }
    }

    private fun drafting(path: String, data: ByteArray, put: (Path, Path) -> Unit) = guard(path) { goal ->
        Files.createDirectories(goal.parent)
        val draft = goal.resolveSibling(Tree.DRAFT + UUID.randomUUID())
        try {
            FileChannel.open(draft, CREATE_NEW, WRITE).use { out ->
                val rest = ByteBuffer.wrap(data)
                while (rest.hasRemaining()) out.write(rest)
                // 落到盘上再换名字，断电也不会换上去一个空的。
                out.force(true)
            }
            put(draft, goal)
        } finally {
            Files.deleteIfExists(draft)
        }
    }

    /** 挪过去，那里已经有东西就不动。 */
    private fun place(from: Path, to: Path) {
        try {
            Files.createLink(to, from)
        } catch (error: FileAlreadyExistsException) {
            throw error
        } catch (_: UnsupportedOperationException) {
            return cautiously(from, to)
        } catch (_: FileSystemException) {
            // 安卓不让建硬链接，有的外接盘也不支持，只能先看一眼。
            return cautiously(from, to)
        }
        Files.delete(from)
    }

    private fun cautiously(from: Path, to: Path) {
        if (Files.exists(to, NOFOLLOW_LINKS)) throw FileAlreadyExistsException(to.toString())
        Files.move(from, to, ATOMIC_MOVE)
    }

    private class Facts(val size: Long, val modified: FileTime, val changed: FileTime?, val key: Any?, val isFolder: Boolean) {
        fun entry(name: String) = Tree.Entry(name, isFolder, size, modified.toInstant(), "$size-${mark(modified)}-${mark(changed)}-$key")

        private fun mark(time: FileTime?): String = time?.toInstant()?.let { "${it.epochSecond}.${it.nano}" } ?: ""
    }

    /** 没有的、软链接、管道这些都是空的。 */
    private fun facts(file: Path): Facts? = try {
        val basic = Files.readAttributes(file, BasicFileAttributes::class.java, NOFOLLOW_LINKS)
        if (basic.isRegularFile || basic.isDirectory) Facts(basic.size(), basic.lastModifiedTime(), changed(file), basic.fileKey(), basic.isDirectory) else null
    } catch (_: NoSuchFileException) {
        null
    } catch (error: FileSystemException) {
        // 路上有一级其实是文件，那下面就是没有。
        if (file.parent != null && Files.isRegularFile(file.parent)) null else throw error
    }

    /** 内容换了、时间却被改回去的，只有这个看得出来。 */
    private fun changed(file: Path): FileTime? = try {
        Files.getAttribute(file, "unix:ctime", NOFOLLOW_LINKS) as? FileTime
    } catch (_: UnsupportedOperationException) {
        null
    } catch (_: IllegalArgumentException) {
        null
    }

    private fun <T> guard(path: String, work: (Path) -> T): T {
        val what = if (path.isEmpty()) "这个文件夹" else "“${Paths.name(path)}”"
        try {
            var at = root
            // 中间哪一级是软链接，就会写到文件夹外面去。
            for (part in path.split('/')) {
                if (part.isEmpty()) continue
                at = at.resolve(part)
                if (Files.isSymbolicLink(at)) throw Trouble(Trouble.Code.NoPermission, "“${root.relativize(at)}”是个链接，指到别处去了，不跟过去")
            }
            return work(at)
        } catch (error: DirectoryIteratorException) {
            throw trouble(error.cause ?: error, what)
        } catch (error: IOException) {
            throw trouble(error, what)
        } catch (error: InvalidPathException) {
            throw trouble(error, what)
        }
    }

    /** 系统的错误换成能给人看的一句。 */
    private fun trouble(error: Exception, what: String): Trouble {
        val reason = (error as? FileSystemException)?.reason ?: error.message.orEmpty()
        fun says(vararg words: String) = words.any { reason.contains(it, ignoreCase = true) }
        val (code, text) = when {
            error is NoSuchFileException -> Trouble.Code.NotFound to "${what}不在了"
            error is NotDirectoryException -> Trouble.Code.NotFound to "${what}不是文件夹"
            error is FileAlreadyExistsException -> Trouble.Code.Exists to "${what}已经有了"
            error is AccessDeniedException || says("not permitted", "permission denied") -> Trouble.Code.NoPermission to "没有权限动$what"
            says("read-only") -> Trouble.Code.ReadOnly to "${what}所在的地方只能看，不能写"
            says("no space", "quota") -> Trouble.Code.Other to "没有空间了，${what}没存进去"
            error is InvalidPathException || says("name too long") -> Trouble.Code.InvalidName to "${what}的名字太长或者有不能用的字"
            else -> Trouble.Code.Other to "${what}没弄成：$reason"
        }
        return Trouble(code, text, error)
    }
}
