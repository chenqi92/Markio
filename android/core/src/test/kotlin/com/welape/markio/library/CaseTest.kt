package com.welape.markio.library

import java.io.File
import java.nio.file.Files
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertTrue

/** 手机的共享存储：名字不分大小写，但记得住大小写。 */
private class BlindTree(private val root: File, private val real: DiskTree = DiskTree(root.toPath())) : Tree by real {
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
}

class CaseTest : Bench() {
    @Test
    fun 列表里也只剩新名字还是原来那一篇() = test {
        val desk = desk("Tea.md" to "春茶", "Notes/酒.md" to "黄酒", trees = { BlindTree(File(it)) })
        val before = desk.library.docs().associate { it.name to it.id }
        Files.move(desk.folder.file("Tea.md").toPath(), desk.folder.file("tea.md").toPath())
        Files.move(desk.folder.file("Notes").toPath(), desk.folder.file("notes").toPath())
        desk.library.refresh(desk.place)
        assertEquals(listOf("notes/酒.md", "tea.md"), desk.paths())
        assertEquals(before.values.toSet(), desk.library.docs().map { it.id }.toSet())
    }

    @Test
    fun 分得出名字是不是真的一样() {
        val disk = scratch()
        disk.put("春茶", "喝的/Tea.md")
        val folder = Folder(BlindTree(disk.root))
        assertTrue(folder.item("喝的/tea.md") != null)
        assertFalse(folder.has("喝的/tea.md"))
        assertTrue(folder.has("喝的/Tea.md"))
    }
}
