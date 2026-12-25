package com.welape.markio.library

import java.io.File

/** 手机的共享存储：名字不分大小写，但记得住大小写。 */
internal class BlindTree(private val root: File, private val real: DiskTree = DiskTree(root.toPath())) : Tree by real {
    /** 一级一级往下找，有大小写不同的就用它。 */
    private fun find(path: String): String {
        var at = ""
        for (part in path.split('/')) {
            val names = File(root, at).list().orEmpty()
            at = Paths.join(at, if (part in names) part else names.firstOrNull { it.equals(part, ignoreCase = true) } ?: part)
        }
        return at
    }

    override fun look(path: String): Tree.Entry? = real.look(find(path))?.copy(name = Paths.name(path))
    override fun read(path: String): ByteArray = real.read(find(path))
    override fun glance(path: String, most: Int): ByteArray = real.glance(find(path), most)
    override fun list(folder: String): List<Tree.Entry> = real.list(find(folder))
    override fun create(path: String, data: ByteArray) = real.create(find(path), data)
    override fun replace(path: String, data: ByteArray) = real.replace(find(path), data)
    override fun remove(path: String) = real.remove(find(path))
    override fun prune(folder: String): Boolean = real.prune(find(folder))

    /** 只改大小写的，就是它自己。 */
    override fun move(from: String, to: String) {
        val (old, new) = find(from) to find(to)
        real.move(old, if (old == new) Paths.join(find(Paths.folder(to)), Paths.name(to)) else new)
    }
}
