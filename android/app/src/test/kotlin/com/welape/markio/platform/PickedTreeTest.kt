package com.welape.markio.platform

import android.content.pm.ProviderInfo
import android.provider.DocumentsContract
import com.welape.markio.library.Tree
import com.welape.markio.library.Trouble
import com.welape.markio.library.Trouble.Code
import kotlin.test.assertEquals
import kotlin.test.assertFailsWith
import kotlin.test.assertFalse
import kotlin.test.assertNotEquals
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue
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
        assertFailsWith<Trouble> { tree.list("") }
    }
}
