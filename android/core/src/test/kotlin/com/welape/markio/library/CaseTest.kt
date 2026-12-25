package com.welape.markio.library

import java.io.File
import java.nio.file.Files
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertTrue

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
