package com.welape.markio.platform

import android.content.pm.ProviderInfo
import android.provider.DocumentsContract
import com.welape.markio.library.FileLibrary
import com.welape.markio.library.SecretStore
import com.welape.markio.library.Tree
import com.welape.markio.library.Trouble
import com.welape.markio.library.Trouble.Code
import com.welape.markio.text.Query
import kotlin.test.assertEquals
import kotlin.test.assertFailsWith
import kotlin.test.assertFalse
import kotlin.test.assertNotEquals
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue
import kotlinx.coroutines.flow.toList
import kotlinx.coroutines.runBlocking
import org.junit.Before
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import org.junit.runner.RunWith
import org.robolectric.Robolectric
import org.robolectric.RobolectricTestRunner
import org.robolectric.RuntimeEnvironment

@RunWith(RobolectricTestRunner::class)
class PickedTreeTest {
    @get:Rule val folder = TemporaryFolder()
    private lateinit var tree: Tree
    private val notes get() = folder.root.resolve("笔记")

    @Before fun open() {
        FakeDocuments.root = folder.root
        FakeDocuments.canMove = true
        FakeDocuments.loading = 0
        FakeDocuments.isRefused = false
        val authority = "com.android.externalstorage.documents"
        Robolectric.buildContentProvider(FakeDocuments::class.java).create(ProviderInfo().apply {
            this.authority = authority
            exported = true
            grantUriPermissions = true
            readPermission = android.Manifest.permission.MANAGE_DOCUMENTS
            writePermission = android.Manifest.permission.MANAGE_DOCUMENTS
        })
        notes.mkdir()
        tree = TreeOpener(RuntimeEnvironment.getApplication()).open(DocumentsContract.buildTreeDocumentUri(authority, "primary:笔记").toString())
    }

    private fun code(work: () -> Unit) = assertFailsWith<Trouble> { work() }.code
    private fun text(path: String) = String(tree.read(path))

    @Test fun writesReadsAndLists() {
        tree.create("茶/龙井/一.md", "甲".toByteArray())
        assertEquals("甲", notes.resolve("茶/龙井/一.md").readText())
        assertEquals(listOf("茶"), tree.list("").map { it.name })
        assertTrue(tree.list("").single().isFolder)
        assertEquals("甲", text("茶/龙井/一.md"))
        assertNull(tree.look("茶/没有.md"))
        assertNull(tree.look("没有/没有.md"))
        assertEquals(Code.NotFound, code { tree.read("没有/没有.md") })
        assertEquals(Code.NotFound, code { tree.list("没有") })
    }

    /** 新的比旧的短，后面不能剩一截旧的。 */
    @Test fun replaceLeavesNoTail() {
        tree.create("一.md", "很长很长很长的一段".toByteArray())
        val old = assertNotNull(tree.look("一.md"))
        tree.replace("一.md", "短".toByteArray())
        assertEquals("短", notes.resolve("一.md").readText())
        assertNotEquals(old.stamp, tree.look("一.md")!!.stamp)
        assertEquals(Code.NotFound, code { tree.replace("没有.md", ByteArray(0)) })
        assertFalse(notes.resolve("没有.md").exists())
    }

    @Test fun createNeverOverwrites() {
        tree.create("一.md", "甲".toByteArray())
        assertEquals(Code.Exists, code { tree.create("一.md", "乙".toByteArray()) })
        // 存储不分大小写，系统会另起一个名字，那样的不要。
        assertNotEquals(null, runCatching { tree.create("A.md", "丙".toByteArray()); tree.create("a.md", "丁".toByteArray()) }.exceptionOrNull())
        assertEquals(setOf("一.md", "A.md"), notes.list()!!.toSet())
        assertEquals("甲", text("一.md"))
        assertEquals("丙", text("A.md"))
    }

    @Test fun movesRenamesAndRecases() {
        for (canMove in listOf(true, false)) {
            FakeDocuments.canMove = canMove
            val at = "$canMove"
            tree.create("$at/a.md", "甲".toByteArray())
            tree.move("$at/a.md", "$at/A.md")
            assertEquals(listOf("A.md"), tree.list(at).map { it.name })
            tree.move("$at/A.md", "$at/里/A.md")
            assertEquals("甲", text("$at/里/A.md"))
            tree.move("$at/里/A.md", "$at/外/乙.md")
            assertEquals("甲", text("$at/外/乙.md"))
            assertNull(tree.look("$at/里/A.md"))
            tree.create("$at/外/丙.md", "丙".toByteArray())
            assertEquals(Code.Exists, code { tree.move("$at/外/丙.md", "$at/外/乙.md") })
            assertEquals(Code.NotFound, code { tree.move("$at/外/没有.md", "$at/外/丁.md") })
            assertEquals("甲丙", text("$at/外/乙.md") + text("$at/外/丙.md"))
        }
    }

    /** 整个文件夹：改名、换地方、两样一起，系统会挪不会挪都要成。 */
    @Test fun movesWholeFolders() {
        for (canMove in listOf(true, false)) {
            FakeDocuments.canMove = canMove
            val at = "$canMove"
            tree.create("$at/茶/云南/普洱.md", "熟".toByteArray())
            tree.create("$at/茶/绿茶.md", "嫩".toByteArray())
            tree.makeFolder("$at/茶/空")
            assertEquals(Code.Exists, code { tree.makeFolder("$at/茶/空") })
            // 只换名字，还有只改大小写的。
            tree.move("$at/茶", "$at/tea")
            tree.move("$at/tea", "$at/Tea")
            assertEquals(listOf("Tea"), tree.list(at).map { it.name })
            assertEquals("熟", text("$at/Tea/云南/普洱.md"))
            // 只换地方。
            tree.move("$at/Tea", "$at/喝的/Tea")
            assertEquals("嫩", text("$at/喝的/Tea/绿茶.md"))
            // 又换地方又换名字。
            tree.move("$at/喝的/Tea", "$at/好茶")
            assertEquals(setOf("云南", "绿茶.md", "空"), tree.list("$at/好茶").map { it.name }.toSet())
            assertEquals("熟", text("$at/好茶/云南/普洱.md"))
            assertEquals(emptyList(), tree.list("$at/喝的"))
            assertEquals(Code.Exists, code { tree.move("$at/好茶", "$at/喝的") })
        }
    }

    @Test fun glancesOnlyAtTheHead() {
        tree.create("一.log", ByteArray(100_000) { 65 })
        assertEquals("AAAA", String(tree.glance("一.log", 4)))
        assertEquals(100_000, tree.glance("一.log", 1 shl 20).size)
    }

    /** 单独打开的一个文件：看得见是什么，读写都在原处。 */
    @Test fun opensOneFileAlone() {
        notes.resolve("外.md").writeText("很长的一段")
        val opener = TreeOpener(RuntimeEnvironment.getApplication())
        fun file(id: String) = opener.file(DocumentsContract.buildDocumentUri("com.android.externalstorage.documents", id).toString())
        val one = file("primary:笔记/外.md")
        assertEquals("外.md" to 15L, one.look()?.let { it.name to it.size })
        one.replace("短".toByteArray())
        assertEquals("短", notes.resolve("外.md").readText())
        assertEquals("短", String(one.read()))
        assertTrue(one.isWritable())
        assertTrue(notes.resolve("外.md").setWritable(false))
        assertFalse(one.isWritable())
        assertNull(file("primary:笔记/没有.md").look())
        assertNull(file("primary:笔记").look(), "文件夹不能当文件打开")
        assertEquals(Code.Other, code { file("primary:笔记/没有.md").read() })
    }

    /** 从资料库那一层走一遍：选来的文件夹里，树、改名、查找替换都用得了。 */
    @Test fun libraryWorksOnAPickedFolder() = runBlocking {
        val address = DocumentsContract.buildTreeDocumentUri("com.android.externalstorage.documents", "primary:笔记").toString()
        tree.create("茶/云南/普洱.md", "见 [水](../../水.md)\n".toByteArray())
        tree.create("水.md", "[普](茶/云南/普洱.md) 春茶\n".toByteArray())
        tree.create("茶/a.txt", "春茶\r\n".toByteArray())
        val library = FileLibrary(folder.newFolder("自己的"), folder.newFolder("里面的"), "手机", object : SecretStore {
            override fun secret(name: String): String? = null
            override fun set(secret: String?, name: String) = Unit
        }, TreeOpener(RuntimeEnvironment.getApplication()))
        val place = library.addFolder(address, "笔记").id
        library.refresh(place)
        assertEquals(listOf("茶", "水"), library.tree(place).children().map { it.name })
        assertEquals("茶/滇", library.moveFolder("茶/云南", "茶/滇", place))
        assertEquals("[普](茶/滇/普洱.md) 春茶\n", notes.resolve("水.md").readText())
        assertEquals("见 [水](../../水.md)\n", notes.resolve("茶/滇/普洱.md").readText())
        val found = library.grep(Query("春茶")).toList()
        assertEquals(setOf("水.md", "茶/a.txt"), found.map { it.path }.toSet())
        val report = library.replace(found, Query("春茶"), "绿茶")
        assertEquals(2, report.count)
        assertEquals("绿茶\r\n", notes.resolve("茶/a.txt").readText())
        assertEquals(2, library.undo(report).count)
        assertEquals("春茶\r\n", notes.resolve("茶/a.txt").readText())
        // 从系统点开同一个文件，还是库里的那一个。
        val opened = library.openFile(DocumentsContract.buildDocumentUri("com.android.externalstorage.documents", "primary:笔记/茶/a.txt").toString())
        assertEquals(library.id("茶/a.txt", place), opened.card.id)
        // 带走一篇，放进另一个选来的文件夹。放不进自己里面，停下来的不留半个。
        val one = library.id("茶/滇/普洱.md", place)
        fun picked(id: String) = DocumentsContract.buildTreeDocumentUri("com.android.externalstorage.documents", id).toString()
        folder.root.resolve("带走/普洱").mkdirs()
        val plan = library.outgoing(listOf(one), withLinked = true)
        assertEquals("普洱 2", library.handOff(plan, picked("primary:带走"), "普洱"))
        assertEquals("[普](茶/滇/普洱.md) 春茶\n", folder.root.resolve("带走/普洱 2/水.md").readText())
        assertEquals("见 [水](../../水.md)\n", folder.root.resolve("带走/普洱 2/茶/滇/普洱.md").readText())
        assertFailsWith<Trouble> { library.handOff(plan, address, "普洱") }
        assertFailsWith<IllegalStateException> { library.handOff(plan, picked("primary:带走"), "停下来的") { _, _ -> error("停") } }
        assertEquals(setOf("普洱", "普洱 2"), folder.root.resolve("带走").list()!!.toSet())
        library.trashFolder("茶", place)
        assertEquals(setOf("水.md", ".markio"), notes.list()!!.toSet())
        library.stop()
    }

    @Test fun removes() {
        tree.create("一.md", "甲".toByteArray())
        tree.remove("一.md")
        assertNull(tree.look("一.md"))
        assertEquals(Code.NotFound, code { tree.remove("一.md") })
    }

    /** 别的软件挪过文件夹，记着的编号就旧了。 */
    @Test fun forgetsStaleIds() {
        tree.create("茶/一.md", "甲".toByteArray())
        assertTrue(notes.resolve("茶").renameTo(notes.resolve("水")))
        assertEquals("甲", text("水/一.md"))
        assertNull(tree.look("茶/一.md"))
        assertTrue(notes.resolve("水").renameTo(notes.resolve("茶")))
        assertEquals("甲", text("茶/一.md"))
    }

    /** 没看全的不能当成全部，不然没列出来的会被当成删了。 */
    @Test fun waitsForSlowProvider() {
        repeat(6) { tree.create("$it.md", ByteArray(1)) }
        FakeDocuments.loading = 2
        assertEquals(6, tree.list("").size)
        FakeDocuments.loading = 1000
        assertEquals(Code.Offline, code { tree.list("") })
    }

    @Test fun saysWhenPermissionIsGone() {
        FakeDocuments.isRefused = true
        assertEquals(Code.NoPermission, code { tree.list("") })
        assertEquals(Code.NoPermission, code { tree.look("一.md") })
    }

    @Test fun missingRootIsAnErrorNotEmpty() {
        assertTrue(notes.deleteRecursively())
        // 要说是没了，好让人重新选一个，不是“没弄成”。
        assertEquals(Trouble.Code.NotFound, assertFailsWith<Trouble> { tree.list("") }.code)
    }
}
