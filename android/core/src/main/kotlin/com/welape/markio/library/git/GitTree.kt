package com.welape.markio.library.git

import com.welape.markio.library.Digest
import com.welape.markio.library.Refused
import com.welape.markio.library.Trouble
import com.welape.markio.text.TextCodec
import java.io.ByteArrayOutputStream
import java.time.ZonedDateTime
import java.time.format.DateTimeFormatter
import java.util.Locale

/** 树上的一项。名字留着原样的字节：看不懂的也要一字不差地带回去。 */
internal class GitEntry(val mode: String, val name: ByteArray, val id: String) {
    val isFolder: Boolean get() = mode.trimStart('0') == FOLDER
    val isFile: Boolean get() = mode.startsWith("100")

    /** 不是 UTF-8 写的，就是空的。 */
    val text: String? = TextCodec.strictly(name, Charsets.UTF_8)

    fun with(mode: String, id: String) = GitEntry(mode, name, id)

    companion object {
        const val PLAIN = "100644"
        const val FOLDER = "40000"
        const val LINK = "120000"
        const val MODULE = "160000"

        /** git 排文件夹的时候，当它名字末尾有一道斜杠。 */
        val order = Comparator<GitEntry> { one, other ->
            val size = minOf(one.name.size, other.name.size)
            for (at in 0 until size) {
                val by = (one.name[at].toInt() and 0xff) - (other.name[at].toInt() and 0xff)
                if (by != 0) return@Comparator by
            }
            fun next(entry: GitEntry) = if (entry.name.size > size) entry.name[size].toInt() and 0xff else if (entry.isFolder) '/'.code else 0
            next(one) - next(other)
        }
    }
}

/** 一个文件夹在仓库里的样子。 */
internal object GitTree {
    /** 一层、一个仓库里最多看这么多项。 */
    const val MOST = 200_000

    fun tooMany() = Trouble(Trouble.Code.TooLarge, "这个仓库里的文件太多")

    /** 一项一项看过去：从哪里开始、模式到哪里、名字到哪里（后面就是编号）。不拆开来，几百 KB 就说得出几百万项。 */
    private inline fun each(data: ByteArray, format: GitFormat, take: (start: Int, space: Int, end: Int) -> Unit) {
        var at = 0
        while (at < data.size) {
            val space = data.find(' '.code, at)
            val end = data.find(0, at)
            if (space <= at || end <= space + 1 || end + 1 + format.size > data.size) throw Trouble(Trouble.Code.BadServer, "服务器给的目录读不通")
            take(at, space, end)
            at = end + 1 + format.size
        }
    }

    private fun id(data: ByteArray, end: Int, format: GitFormat) = Digest.hex(data.copyOfRange(end + 1, end + 1 + format.size))

    fun read(data: ByteArray, format: GitFormat): List<GitEntry> {
        var count = 0
        each(data, format) { _, _, _ -> if (++count > MOST) throw tooMany() }
        val all = ArrayList<GitEntry>(count)
        each(data, format) { start, space, end -> all += GitEntry(String(data, start, space - start, Charsets.ISO_8859_1), data.copyOfRange(space + 1, end), id(data, end, format)) }
        return all
    }

    /** 里面文件夹的编号，或者文件的编号。不管有多少项都看得完。 */
    fun ids(data: ByteArray, format: GitFormat, ofFolders: Boolean, take: (String) -> Unit) = each(data, format) { start, space, end ->
        val mode = String(data, start, space - start, Charsets.ISO_8859_1)
        if (if (ofFolders) mode.trimStart('0') == GitEntry.FOLDER else mode.startsWith("100")) take(id(data, end, format))
    }

    private fun ByteArray.find(unit: Int, from: Int): Int {
        for (at in from until size) if (this[at].toInt() == unit) return at
        return -1
    }

    /** 排好先后再写，排错了有的服务器不收。 */
    fun write(entries: List<GitEntry>): ByteArray {
        val out = ByteArrayOutputStream()
        for (entry in entries.sortedWith(GitEntry.order)) {
            out.write("${entry.mode} ".toByteArray())
            out.write(entry.name)
            out.write(0)
            out.write(unhex(entry.id))
        }
        return out.toByteArray()
    }
}

/** 一个提交：哪一棵树、接着哪一个、谁写的、说了什么。头一个提交没有 `parent`。 */
internal class GitCommit(private val tree: String, private val parent: String?, private val name: String, private val mail: String, private val at: ZonedDateTime, private val message: String) {
    fun bytes(): ByteArray {
        val about = "${clean(name, "Markio")} <${clean(mail, "markio@localhost")}> ${at.toEpochSecond()} ${zone.format(at)}"
        return "tree $tree\n${if (parent == null) "" else "parent $parent\n"}author $about\ncommitter $about\n\n${message.trimEnd('\n')}\n".toByteArray()
    }

    companion object {
        private val zone = DateTimeFormatter.ofPattern("xx", Locale.ROOT)

        /** 名字里有尖括号、换行，写进去就读不回来了。 */
        private fun clean(text: String, spare: String): String =
            text.filter { it != '<' && it != '>' && !it.isISOControl() }.trim(' ', '.', ',', ':', ';', '"', '\'', '\\').ifEmpty { spare }

        /** 提交里写着的那棵树。 */
        fun treeOf(commit: ByteArray): String = String(commit, 0, minOf(commit.size, 80), Charsets.ISO_8859_1).substringBefore('\n').takeIf { it.startsWith("tree ") }?.substring(5)
            ?: throw Trouble(Trouble.Code.BadServer, "服务器给的提交读不通")
    }
}

/** 仓库在某一个提交上的样子。 */
internal class GitSight(
    val format: GitFormat,
    /** 空的是一个提交都还没有。 */
    val commit: String?, val root: String?,
    /** 手上有的几棵树，照编号放。 */
    val objects: Map<String, ByteArray>,
) {
    private val read = HashMap<String, List<GitEntry>>()
    private val named = HashMap<String, Map<String, GitEntry>>()

    /** 一级里有什么。手上没有这棵树就是空的。 */
    @Synchronized
    fun entries(id: String): List<GitEntry>? = read[id] ?: objects[id]?.let { data -> GitTree.read(data, format).also { read[id] = it } }

    /** 从最上面走到所有用得着的树，返回手上有没有缺的。`reached` 里放走到过的编号。 */
    fun isWhole(reached: MutableSet<String> = HashSet()): Boolean {
        val waiting = ArrayDeque(listOfNotNull(root))
        reached += waiting
        while (waiting.isNotEmpty()) {
            // 一层里可能把同一个文件夹说上几百万遍，看过的不再排队。
            var isMissing = false
            GitTree.ids(objects[waiting.removeLast()] ?: return false, format, ofFolders = true) { if (it !in objects) isMissing = true else if (reached.add(it)) waiting += it }
            if (isMissing) return false
        }
        return true
    }

    /** 用不着的树不留。有缺的是空的。 */
    fun trimmed(): GitSight? {
        val reached = HashSet<String>()
        return if (isWhole(reached)) GitSight(format, commit, root, objects.filterKeys { it in reached }) else null
    }

    private val files by lazy {
        HashSet<String>().also { all -> for (data in objects.values) if (all.size < GitTree.MOST) GitTree.ids(data, format, ofFolders = false) { if (all.size < GitTree.MOST) all += it } }
    }

    /** 仓库里哪个位置上都行，有没有这样一份内容。太多的记不全，不认得的最多是再传一遍。 */
    fun hasFile(id: String): Boolean = id in files

    /** 一级里叫这个名字的。一个文件夹里可能有几万个，一个一个比太慢。 */
    @Synchronized
    private fun named(id: String, name: String): GitEntry? {
        val table = named[id] ?: HashMap<String, GitEntry>().also { table ->
            for (entry in entries(id) ?: return null) entry.text?.let { table.putIfAbsent(it, entry) }
            named[id] = table
        }
        return table[name]
    }

    /** 这个位置上的一项。 */
    fun find(path: String): GitEntry? {
        var at = root ?: return null
        val parts = path.split('/')
        for ((level, part) in parts.withIndex()) {
            val entry = named(at, part) ?: return null
            if (level == parts.lastIndex) return entry
            at = if (entry.isFolder) entry.id else return null
        }
        return null
    }

    /** 一处要改的：放上这一份，或者拿掉。`id` 空的是拿掉。 */
    data class Change(val id: String?, val mode: String = GitEntry.PLAIN)

    private class Level {
        val folders = LinkedHashMap<String, Level>()
        val files = LinkedHashMap<String, Change>()
    }

    /**
     * 照这几处改完，最上面那棵树是哪一个。新做出来的树放进 `made`；别的一个字节都不动：子模块、链接、可执行的那一位、看不懂的名字都照旧。
     */
    fun with(changes: Map<String, Change>, made: MutableMap<String, ByteArray>): String {
        val top = Level()
        for ((path, change) in changes) {
            val parts = path.split('/')
            parts.dropLast(1).fold(top) { at, part -> at.folders.getOrPut(part, ::Level) }.files[parts.last()] = change
        }
        return rebuilt(root, top, made) ?: keep(emptyList(), made)
    }

    private fun keep(entries: List<GitEntry>, made: MutableMap<String, ByteArray>): String {
        val data = GitTree.write(entries)
        return format.id("tree", data).also { if (it !in objects) made[it] = data }
    }

    /** 空了的文件夹不留，返回空的。 */
    private fun rebuilt(id: String?, level: Level, made: MutableMap<String, ByteArray>): String? {
        val entries = (if (id == null) emptyList() else entries(id) ?: throw Trouble(Trouble.Code.BadServer, "手上的目录不全，下次再来")).toMutableList()
        fun taken(name: String) = Refused.No(Trouble(Trouble.Code.Exists, "对面的“$name”已经是别的东西了，放不进去"))
        // 先拿掉，文件换成同名的文件夹才放得下。
        for ((name, change) in level.files) if (change.id == null) entries.removeAll { it.text == name && !it.isFolder }
        for ((name, inside) in level.folders) {
            val at = entries.indexOfFirst { it.text == name }
            if (at >= 0 && !entries[at].isFolder) throw taken(name)
            val now = rebuilt(entries.getOrNull(at)?.id, inside, made)
            if (at >= 0) entries.removeAt(at)
            if (now != null) entries += GitEntry(GitEntry.FOLDER, name.toByteArray(), now)
        }
        for ((name, change) in level.files) {
            val fresh = change.id ?: continue
            val at = entries.indexOfFirst { it.text == name }
            if (at >= 0 && !entries[at].isFile) throw taken(name)
            if (at >= 0) entries[at] = entries[at].with(change.mode, fresh) else entries += GitEntry(change.mode, name.toByteArray(), fresh)
        }
        return if (entries.isEmpty()) null else keep(entries, made)
    }
}
