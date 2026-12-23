package com.welape.markio.library

/**
 * 系统文件选择器挑来的文件夹没法一下子换掉整个文件，断在半路就只剩半篇。
 * 换之前在自己这里（`tree`）留一份，断了下次接着写完。
 */
internal class Spare(private val tree: Tree) {
    /** `version` 是要换掉的那一版，新放的是空的。 */
    class Half(val path: String, val version: String, val data: ByteArray)

    fun keep(half: Half) {
        val name = name(half.path)
        // 路径里不会有换行。
        val data = "${half.path}\n${half.version}\n".toByteArray() + half.data
        if (tree.look(name) == null) tree.create(name, data) else tree.replace(name, data)
    }

    fun drop(path: String) {
        if (tree.look(name(path)) != null) tree.remove(name(path))
    }

    fun find(path: String): Half? = if (tree.look(name(path)) == null) null else half(name(path))

    fun all(): List<Half> = if (tree.look("") == null) emptyList() else tree.list("").filter { !it.name.startsWith(Tree.DRAFT) }.mapNotNull { half(it.name) }

    private fun half(name: String): Half? {
        val bytes = tree.read(name)
        val first = bytes.indexOf(LINE)
        val second = (first + 1 until bytes.size).firstOrNull { bytes[it] == LINE } ?: return null
        return Half(String(bytes, 0, first), String(bytes, first + 1, second - first - 1), bytes.copyOfRange(second + 1, bytes.size))
    }

    private fun name(path: String): String = Digest.version(path.toByteArray())

    private companion object {
        const val LINE = '\n'.code.toByte()
    }
}
