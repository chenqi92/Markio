package com.welape.markio.editor

import android.content.ClipData
import android.content.ClipDescription
import android.content.ClipboardManager
import android.net.Uri
import android.os.Build
import android.view.inputmethod.EditorInfo
import android.view.inputmethod.InputContentInfo
import com.welape.markio.Bench
import com.welape.markio.OnScreen
import kotlin.test.AfterTest
import kotlin.test.assertEquals
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.util.ReflectionHelpers

/** 粘贴的图、键盘发来的图都收得下。安卓 12 以前系统不会替着转交。 */
@RunWith(RobolectricTestRunner::class)
class PasteTest : OnScreen() {
    private val now = Build.VERSION.SDK_INT
    private val uri = Uri.parse("content://pics/1")
    private val got = ArrayList<Uri>()

    /**
     * 开一张纸，让它从一开始就以为自己在这一版安卓上。
     *
     * 这台机器上只有一个版本的安卓。以为是 11 的时候，收图的那个登记不到系统里，系统就不会替着转交，和真的 11 一样。
     */
    private fun on(sdk: Int, act: Bench.() -> Unit) {
        ReflectionHelpers.setStaticField(Build.VERSION::class.java, "SDK_INT", sdk)
        got.clear()
        Bench("茶").apply { page.takeImage = got::add; focus(); act() }
    }
    @AfterTest fun back() = ReflectionHelpers.setStaticField(Build.VERSION::class.java, "SDK_INT", now)

    private fun Bench.copy(clip: ClipData) = page.context.getSystemService(ClipboardManager::class.java).setPrimaryClip(clip)
    private val image get() = ClipData("图", arrayOf("image/png"), ClipData.Item(uri))

    private fun Bench.paste() { page.onTextContextMenuItem(android.R.id.paste); idle() }
    private fun Bench.send() {
        val info = EditorInfo()
        val keys = page.onCreateInputConnection(info)!!
        assertEquals(listOf("image/*"), info.contentMimeTypes?.toList(), "要先说自己收图，键盘才肯发")
        keys.commitContent(InputContentInfo(uri, ClipDescription("图", arrayOf("image/png"))), 0, null)
        idle()
    }

    @Test fun pastedPictureComesIn() = on(now) { copy(image); paste(); assertEquals(listOf(uri) to "茶", got to text) }
    @Test fun pastedPictureComesInOnEleven() = on(30) { copy(image); paste(); assertEquals(listOf(uri) to "茶", got to text) }
    @Test fun keyboardPictureComesIn() = on(now) { send(); assertEquals(listOf(uri) to "茶", got to text) }
    @Test fun keyboardPictureComesInOnEleven() = on(30) { send(); assertEquals(listOf(uri) to "茶", got to text) }

    @Test fun pastedWordsStayWords() = on(now) {
        copy(ClipData.newPlainText("字", "水")); paste()
        assertEquals(emptyList<Uri>() to "茶水", got to text)
    }
}
