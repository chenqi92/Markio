package com.welape.markio.editor

import android.content.ClipboardManager
import android.view.KeyEvent
import android.view.inputmethod.EditorInfo
import com.welape.markio.Bench
import com.welape.markio.MemoryLibrary
import com.welape.markio.OnScreen
import com.welape.markio.library.Coding
import com.welape.markio.library.DocID
import com.welape.markio.library.PlaceID
import com.welape.markio.library.Rescue
import com.welape.markio.library.Trouble
import com.welape.markio.model.setReadOnly
import com.welape.markio.text.TextKey
import java.util.UUID
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner

/** 写下的字什么时候存，存不进去怎么办，锁着的时候哪些不能动。 */
@RunWith(RobolectricTestRunner::class)
class SavingTest : OnScreen() {
    private val Bench.saves get() = library.calls.filter { it.startsWith("存 ") }

    /** 来源的样子要先读进来，锁没锁才知道。 */
    private fun bench(text: String, library: MemoryLibrary = MemoryLibrary()) = Bench(text, library = library).also { it.refresh() }
    private fun Bench.refresh() { CoroutineScope(Dispatchers.Main).launch { model.refresh() }; idle() }

    @Test fun typingWithoutRestIsSavedWithinFiveSeconds() {
        val bench = bench("茶")
        bench.focus()
        repeat(12) { bench.type("水"); bench.pass(300) }
        assertEquals(emptyList(), bench.saves, "还没停笔，也没到五秒")
        repeat(8) { bench.type("水"); bench.pass(300) }
        assertEquals(1, bench.saves.size)
        assertTrue(bench.file.text.startsWith("茶水水水水水水水水"))
    }

    @Test fun refusedWordsAreKeptAsideAndTriedAgain() {
        val bench = bench("茶")
        bench.library.refusal = "没有空间了"
        bench.focus(); bench.type("水"); bench.pass(1_000)
        assertEquals("茶水", bench.library.asides[bench.file.card.id]?.text)
        assertEquals("茶", bench.library.asides[bench.file.card.id]?.base)
        assertEquals("没有空间了", bench.editor.trouble)
        assertEquals("没有空间了", bench.model.trouble)

        // 同一件事只弹一次，接着写也照样留底。
        bench.model.trouble = null
        bench.type("酒"); bench.pass(1_000)
        assertNull(bench.model.trouble)
        assertEquals("茶水酒", bench.library.asides[bench.file.card.id]?.text)

        // 好了以后自己存进去，底稿就不要了。
        bench.library.refusal = null
        bench.pass(31_000)
        assertEquals("茶水酒", bench.file.text)
        assertNull(bench.editor.trouble)
        assertTrue(bench.library.asides.isEmpty())
    }

    @Test fun openingAgainGoesOnWithTheKeptWords() {
        val library = MemoryLibrary()
        library.refusal = "没有空间了"
        val card = library.put("占位.md", "").card
        // 开着的那一篇是下一个编号。
        val id = UUID(1, 1)
        library.asides[id] = Rescue(card.copy(id = id, path = "运维/数据库备份.md", name = "数据库备份"), "茶水", "茶", "1")
        val bench = Bench("茶", library = library)
        bench.pass(300)
        assertEquals("茶水", bench.text)
        assertNotNull(bench.editor.trouble)
        assertNull(bench.model.trouble, "书架上已经说过了，不再弹")

        library.refusal = null
        bench.pass(31_000)
        assertEquals("茶水", bench.file.text)
        assertTrue(library.asides.isEmpty())
    }

    @Test fun editorStaysWhenNothingCouldBeKept() {
        val bench = bench("茶")
        bench.library.refusal = "没有空间了"; bench.library.hasNoRoom = true
        bench.focus(); bench.type("水")
        CoroutineScope(Dispatchers.Main).launch { bench.editor.close() }
        bench.pass(300)
        assertTrue(bench.editor in bench.model.keeping.open)
        assertTrue("先别关掉这一篇" in bench.editor.trouble.orEmpty())

        // 能存了就自己存好、自己收掉。
        bench.library.refusal = null
        bench.pass(31_000)
        assertFalse(bench.editor in bench.model.keeping.open)
        assertEquals("茶水", bench.file.text)
    }

    @Test fun copyTakesTheWordsAndLeavesTheOldAsItWas() {
        val bench = bench("茶")
        bench.library.refusal = "没有空间了"
        bench.focus(); bench.type("水"); bench.pass(1_000)
        var copy: String? = null
        CoroutineScope(Dispatchers.Main).launch { copy = bench.library.files.getValue(bench.editor.copy(bench.library.place.id).id).text }
        bench.pass(300)
        assertEquals("茶水", copy)
        assertEquals("茶" to "茶", bench.text to bench.file.text)
        assertNull(bench.editor.trouble)
    }

    @Test fun wordsTypedWhileCopyingStay() {
        val door = CompletableDeferred<Unit>()
        val bench = bench("茶", object : MemoryLibrary() {
            override suspend fun rebuild(one: Rescue, place: PlaceID?) = super.rebuild(one, place).also { door.await() }
        })
        bench.library.refusal = "没有空间了"
        bench.focus(); bench.type("水"); bench.pass(1_000)
        CoroutineScope(Dispatchers.Main).launch { bench.editor.copy(bench.library.place.id) }
        bench.idle()
        bench.type("酒")
        door.complete(Unit); bench.pass(1_000)
        assertEquals("茶水酒", bench.text)
        assertEquals("茶水酒", bench.library.asides[bench.file.card.id]?.text, "后来写的那个字，另存的那一份里没有")
    }

    @Test fun oldWordsAreForgottenEvenIfNotAtOnce() {
        var isStuck = true
        val bench = bench("茶", object : MemoryLibrary() {
            override suspend fun forgetRescue(id: DocID) = if (isStuck) throw Trouble(Trouble.Code.Other, "删不掉") else super.forgetRescue(id)
        })
        bench.library.refusal = "没有空间了"
        bench.focus(); bench.type("水"); bench.pass(1_000)
        bench.library.refusal = null
        bench.type("酒"); bench.pass(1_000)
        assertEquals("茶水酒", bench.file.text)
        assertNull(bench.editor.trouble)

        isStuck = false
        bench.type("花"); bench.pass(1_000)
        assertTrue(bench.library.asides.isEmpty(), "旧的留着，下次打开会拿它当没存进去的")
    }

    @Test fun openedAgainWhileClosingGoesOnSaving() {
        var door: CompletableDeferred<Unit>? = null
        val bench = bench("茶", object : MemoryLibrary() {
            override suspend fun save(id: DocID, text: String, version: String, coding: Coding?) = door?.await().let { super.save(id, text, version, coding) }
        })
        bench.library.refusal = "没有空间了"; bench.library.hasNoRoom = true
        bench.focus(); bench.type("水")
        CoroutineScope(Dispatchers.Main).launch { bench.editor.close() }
        bench.pass(300)

        // 隔一会儿自己又试一次，存到一半人又把它打开了。
        bench.library.refusal = null
        door = CompletableDeferred()
        bench.pass(31_000)
        bench.editor.surface = bench.page
        door?.complete(Unit); bench.pass(300)
        assertTrue(bench.editor in bench.model.keeping.open)
        bench.type("酒"); bench.pass(1_000)
        assertEquals("茶水酒", bench.file.text)
    }

    @Test fun lockedPageOnlyReads() {
        val bench = bench("茶\n\n- [ ] 买茶\n")
        bench.focus(1); bench.type("水"); bench.pass(1_000)
        bench.model.setReadOnly(bench.library.place, true)
        bench.pass(300)
        assertTrue(bench.editor.isLocked)
        bench.page.lock(true)
        val before = bench.text

        bench.focus(1)
        assertNull(bench.page.onCreateInputConnection(EditorInfo()), "输入法不该出来")
        bench.press(KeyEvent.KEYCODE_ENTER); bench.press(KeyEvent.KEYCODE_DEL); bench.press(KeyEvent.KEYCODE_A)
        bench.press(KeyEvent.KEYCODE_Z, KeyEvent.META_CTRL_ON)
        bench.editor.undo(); bench.editor.press(TextKey.Strong); bench.editor.replace("全换掉")
        // 别的应用从选字的菜单里换掉的。
        bench.page.editableText.insert(0, "坏")
        bench.pass(1_000)
        assertEquals(before, bench.text)
        assertEquals(before, bench.editor.draft.text)

        // 字还选得中、抄得走。
        bench.page.onTextContextMenuItem(android.R.id.selectAll)
        bench.page.onTextContextMenuItem(android.R.id.copy)
        assertEquals(before, bench.page.context.getSystemService(ClipboardManager::class.java).primaryClip?.getItemAt(0)?.text.toString())

        bench.model.setReadOnly(bench.library.places[0], false)
        bench.pass(300)
        bench.page.lock(false)
        assertNotNull(bench.page.onCreateInputConnection(EditorInfo()))
        bench.press(KeyEvent.KEYCODE_ENTER)
        assertTrue(bench.text != before)
    }

    @Test fun lockingKeepsWordsThatDidNotMakeIt() {
        val bench = bench("茶")
        bench.focus(); bench.type("水")
        bench.model.setReadOnly(bench.library.place, true)
        bench.pass(300)
        assertEquals("茶水", bench.file.text, "锁上之前先存好")
        assertNull(bench.editor.trouble)
    }
}
