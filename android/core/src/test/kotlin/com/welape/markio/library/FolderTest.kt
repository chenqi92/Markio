package com.welape.markio.library

import java.nio.file.Files
import java.nio.file.attribute.FileTime
import java.time.Instant
import java.time.LocalDateTime
import java.time.ZoneId
import kotlin.test.Test
import kotlin.test.assertContentEquals
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNotEquals
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue

class FolderTest : Bench() {
    private val disk = scratch()
    private val folder = Folder(DiskTree(disk.root.toPath()))

    private fun write(text: String, path: String, version: String?) = folder.write(text.toByteArray(), path, version)

    @Test
    fun 跳过点开头的和软链接() {
        val outside = scratch()
        outside.put("别处的", "外面.md")
        for (path in listOf("茶.md", "读书/水经注.md", ".藏着.md", ".git/config", "读书/.DS_Store", "名字 & # % 空格.md")) disk.put("x", path)
        Files.createSymbolicLink(disk.file("链接").toPath(), outside.root.toPath())
        Files.createSymbolicLink(disk.file("链接.md").toPath(), outside.file("外面.md").toPath())
        assertEquals(setOf("茶.md", "读书/水经注.md", "名字 & # % 空格.md"), folder.list().items.map { it.path }.toSet())
        throws<Trouble> { folder.read("链接/外面.md") }
        throws<Trouble> { write("改", "链接/外面.md", version("别处的")) }
        throws<Trouble> { write("改", "链接.md", null) }
        assertEquals("别处的", outside.text("外面.md"))
    }

    @Test
    fun 写之前核对内容不看时间() {
        val path = "深/一点/茶.md"
        write("一", path, null)
        throws<Folder.Changed> { write("二", path, null) }
        val modified = Files.getLastModifiedTime(disk.file(path).toPath())
        // 别的程序改了内容，又把时间改了回去。
        disk.put("丨", path)
        Files.setLastModifiedTime(disk.file(path).toPath(), modified)
        throws<Folder.Changed> { write("二", path, version("一")) }
        assertEquals("丨", disk.text(path))
        assertContentEquals("丨".toByteArray(), write("二", path, version("丨")))
        assertEquals("二", disk.text(path))
        assertEquals(listOf("茶.md"), disk.file("深/一点").list()!!.toList(), "没有留下临时文件")
    }

    @Test
    fun 内容变了标记就变() {
        disk.put("一", "茶.md")
        val before = assertNotNull(folder.item("茶.md"))
        disk.put("丨", "茶.md")
        Files.setLastModifiedTime(disk.file("茶.md").toPath(), FileTime.from(before.modified))
        assertNotEquals(before.stamp, folder.item("茶.md")?.stamp)
    }

    @Test
    fun 名字撞了往后编号() {
        assertEquals(listOf("图/a.png", "图/a 2.png", "图/a 3.png"), (1..3).map { folder.add("$it".toByteArray(), "图/a.png") })
        assertEquals("1", disk.text("图/a.png"))
    }

    @Test
    fun 只差重音写法的算撞名() {
        disk.put("原来的", "Caf\u00e9.md")
        throws<Folder.Changed> { write("新的", "Cafe\u0301.md", null) }
        disk.put("茶", "茶.md")
        throws<Folder.Changed> { folder.move("茶.md", "Cafe\u0301.md") }
        // 自己换一种写法可以。
        folder.move("Caf\u00e9.md", "Cafe\u0301.md")
        assertEquals(mapOf("Cafe\u0301.md" to "原来的", "茶.md" to "茶"), disk.all())
    }

    @Test
    fun 挪动不会盖掉别的() {
        disk.put("茶", "茶.md")
        disk.put("水", "水.md")
        throws<Folder.Changed> { folder.move("茶.md", "水.md") }
        folder.move("茶.md", "喝/茶.md")
        assertEquals(mapOf("喝/茶.md" to "茶", "水.md" to "水"), disk.all())
        assertEquals(Trouble.Code.NotFound, throws<Trouble> { folder.move("没有.md", "有.md") }.code)
    }

    @Test
    fun 扔掉的能还原() {
        val date = Instant.ofEpochSecond(1_000)
        for (text in listOf("旧的", "新的")) {
            disk.put(text, "读书/茶.md")
            folder.trash("读书/茶.md", date = date)
        }
        assertEquals(emptyMap(), disk.all())
        assertTrue(disk.file(".markio/回收站/19700101-001640/读书/茶.md").isFile, "几端放的是同一个地方")
        assertEquals(listOf("读书/茶.md", "读书/茶.md"), folder.trashed().map { it.path })
        assertEquals("读书/茶.md", folder.restore("读书/茶.md"))
        assertEquals("新的", disk.text("读书/茶.md"), "先还最近扔的")
        assertEquals("读书/茶 2.md", folder.restore("读书/茶.md"))
        assertEquals("旧的", disk.text("读书/茶 2.md"))
        throws<Trouble> { folder.restore("读书/茶.md") }
    }

    @Test
    fun 扔之前内容变了就不扔() {
        disk.put("刚写的", "茶.md")
        throws<Folder.Changed> { folder.trash("茶.md", version("以前的")) }
        throws<Folder.Changed> { folder.remove("茶.md", version("以前的")) }
        assertEquals("刚写的", disk.text("茶.md"))
        folder.remove("茶.md", version("刚写的"))
        assertNull(disk.text("茶.md"))
    }

    @Test
    fun 整个文件夹没了要报错不能当成空的() {
        assertEquals(Trouble.Code.NotFound, throws<Trouble> { Folder(DiskTree(disk.file("没有这里").toPath())).list() }.code)
    }

    @Test
    fun 看不了的子文件夹要说出来() {
        disk.put("x", "锁着/茶.md")
        val locked = disk.file("锁着")
        if (!locked.setExecutable(false, false) || !locked.setReadable(false, false) || locked.canRead()) return
        try {
            val listing = folder.list()
            assertTrue(listing.items.isEmpty() && listing.hides("锁着/茶.md") && !listing.hides("锁着的.md"))
        } finally {
            locked.setReadable(true)
            locked.setExecutable(true)
        }
    }

    @Test
    fun 太大的不往内存里读() = test {
        disk.put("春茶", "茶.md")
        java.io.RandomAccessFile(disk.file("录像.mov"), "rw").use { it.setLength(Web.roomy() + 1) }
        assertEquals(Trouble.Code.TooLarge, throws<Trouble> { folder.read("录像.mov") }.code)
        val rig = Rig(this@FolderTest, FakeDAV())
        rig.put("茶.md" to "春茶")
        java.io.RandomAccessFile(rig.disk.file("录像.mov"), "rw").use { it.setLength(Web.roomy() + 1) }
        assertEquals(setOf("录像.mov"), rig.sync().troubles.keys, "说清楚是哪一个，别的照常同步")
        assertEquals(mapOf("茶.md" to "春茶"), rig.server.all)
    }

    @Test
    fun 写到一半留下的放一天才清() {
        disk.put("半截", "读书/${Tree.DRAFT}旧")
        disk.put("半截", "读书/${Tree.DRAFT}新")
        Files.setLastModifiedTime(disk.file("读书/${Tree.DRAFT}旧").toPath(), FileTime.from(Instant.now().minusSeconds(90_000)))
        assertTrue(folder.list().items.isEmpty())
        assertEquals(listOf("${Tree.DRAFT}新"), disk.file("读书").list()!!.toList())
    }

    @Test
    fun 不正经的路径都不认() {
        for (path in listOf("", "/茶.md", "a//b.md", "../茶.md", "a/../b.md", ".markio/x", "a/.藏.md", "a\u0000b.md", "茶.md/", "#recycle/茶.md")) {
            assertEquals(Trouble.Code.InvalidName, throws<Trouble> { Paths.check(path) }.code, path)
        }
    }

    @Test
    fun 名字里不能用的字换掉() {
        assertEquals("a b c d e", Paths.clean(" ..a/b:c*?\n<d>  e "))
        assertTrue(Paths.bytes(Paths.clean("长".repeat(300))) <= Paths.LONGEST)
        assertEquals("v1.0", Paths.stem("读书/v1.0.md"))
        assertEquals("md", Paths.ext("v1.0.md"))
        assertEquals("", Paths.ext("读书.d/茶"))
        for (text in listOf("茶a😀é\u0301", "", "\u07ff\u0800")) assertEquals(text.toByteArray().size, Paths.bytes(text))
    }

    @Test
    fun 副本名字认得出设备又不会越来越长() {
        val date = LocalDateTime.of(2026, 12, 22, 14, 5).atZone(ZoneId.systemDefault()).toInstant()
        val name = Paths.clashName("读书/茶.md", "小陈的 Mac: Pro/14（新）", date)
        assertEquals("茶（冲突 小陈的 Mac Pro 14新 2026-12-22 1405）", name)
        val path = "读书/$name.md"
        assertEquals("读书/茶.md", Paths.clashOriginal(path))
        assertEquals("读书/茶.md", Paths.clashOriginal("读书/$name 2.md"))
        assertEquals("附件/账本", Paths.clashOriginal("附件/账本（冲突 书房 2026-12-22 1405）"))
        assertNull(Paths.clashOriginal("读书/茶.md"))
        assertNull(Paths.clashOriginal("（冲突 x）.md"))
        assertEquals("茶（冲突 另一台设备 2026-12-22 1405）", Paths.clashName(path, "///", date))
        // 名字本来就很长的，也放得下。
        val long = Paths.clashName("长".repeat(80) + ".md", "机".repeat(40), date)
        assertTrue(Paths.bytes(long) <= Paths.LONGEST && Paths.clashOriginal("$long.md") != null)
    }

    @Test
    fun 散列和标准一致() {
        assertEquals("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855", Digest.version(ByteArray(0)))
        assertEquals("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", version("abc"))
        assertEquals(
            "f7bc83f430538424b13298e6aa6fb143ef4d59a14946175997479dbc2d1a3cd8",
            Digest.hex(Digest.hmac("key".toByteArray(), "The quick brown fox jumps over the lazy dog")),
        )
        assertFalse(Digest.md5("a") == Digest.md5("b"))
    }
}
