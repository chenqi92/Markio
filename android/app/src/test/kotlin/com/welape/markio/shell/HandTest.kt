package com.welape.markio.shell

import android.content.ClipData
import android.content.ClipDescription
import android.graphics.Bitmap
import android.net.Uri
import android.os.Looper
import android.os.SystemClock
import android.view.DragEvent
import android.view.InputDevice
import android.view.KeyEvent
import android.view.MotionEvent
import android.view.View
import com.welape.markio.OnScreen
import com.welape.markio.Shed
import com.welape.markio.Stagehand
import com.welape.markio.model.editor
import com.welape.markio.model.name
import java.io.ByteArrayOutputStream
import kotlin.test.AfterTest
import kotlin.test.assertEquals
import kotlin.test.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.RuntimeEnvironment
import org.robolectric.Shadows.shadowOf
import org.robolectric.annotation.Config

/** 平板接着鼠标：多选、右键、中键；从别的应用拖文件进来。 */
@RunWith(RobolectricTestRunner::class)
@Config(qualifiers = "w1280dp-h800dp-land-hdpi")
class HandTest : OnScreen() {
    private val shed = Shed()
    @AfterTest fun clean() = shed.close()

    private fun stage(): Stagehand {
        for (name in listOf("甲", "乙", "丙", "丁")) shed.put("$name.md", "# $name\n\n一段\n")
        shed.put("夹/里.md", "里\n")
        return shed.stage().also { stage -> stage.wait("树摆出来") { stage.isShowing("甲") && stage.isShowing("夹") } }
    }

    private fun Stagehand.mouse(words: String, button: Int = MotionEvent.BUTTON_PRIMARY, meta: Int = 0, isLeft: Boolean = true) {
        val box = spot(words, isLeft)
        val down = SystemClock.uptimeMillis()
        fun send(action: Int, buttons: Int) {
            val who = MotionEvent.PointerProperties().apply { id = 0; toolType = MotionEvent.TOOL_TYPE_MOUSE }
            val at = MotionEvent.PointerCoords().apply { x = box.left + 40; y = box.center.y; pressure = 1f; size = 1f }
            val event = MotionEvent.obtain(down, SystemClock.uptimeMillis(), action, 1, arrayOf(who), arrayOf(at), meta, buttons, 1f, 1f, 0, 0, InputDevice.SOURCE_MOUSE, 0)
            activity.window.decorView.dispatchTouchEvent(event)
            shadowOf(Looper.getMainLooper()).idle()
        }
        send(MotionEvent.ACTION_DOWN, button)
        send(MotionEvent.ACTION_UP, 0)
        pass(600)
    }

    private val Stagehand.picked get() = model.side.tree.chosen.map { it.name }.sorted()

    @Test fun ctrlAndShiftPickSeveral() {
        val stage = stage()
        stage.mouse("丙")
        assertEquals(listOf("丙.md"), stage.picked)
        stage.mouse("甲", meta = KeyEvent.META_CTRL_ON or KeyEvent.META_CTRL_LEFT_ON)
        assertEquals(setOf("丙.md", "甲.md"), stage.picked.toSet())
        assertEquals("丙", stage.model.editor?.card?.stem, "多选不打开")
        stage.mouse("甲", meta = KeyEvent.META_CTRL_ON or KeyEvent.META_CTRL_LEFT_ON)
        assertEquals(listOf("丙.md"), stage.picked, "再点一下去掉")
        val order = listOf("甲", "乙", "丙", "丁").sortedBy { stage.spot(it, isLeft = true).top }
        stage.mouse(order.first()); stage.mouse(order.last(), meta = KeyEvent.META_SHIFT_ON or KeyEvent.META_SHIFT_LEFT_ON)
        assertEquals(4, stage.picked.size, "${stage.picked}")
    }

    @Test fun rightClickKeepsThePickedAndShowsTheMenu() {
        val stage = stage()
        stage.mouse("甲"); stage.mouse("乙", meta = KeyEvent.META_CTRL_ON or KeyEvent.META_CTRL_LEFT_ON)
        stage.mouse("乙", MotionEvent.BUTTON_SECONDARY)
        assertTrue(stage.canTap("删除"), "${stage.said()}")
        assertEquals(2, stage.picked.size)
        stage.back()
        stage.mouse("丁", MotionEvent.BUTTON_SECONDARY)
        assertEquals(listOf("丁.md"), stage.picked, "点在没选中的上面，换成它")
        assertTrue(stage.canTap("改名"))
    }

    @Test fun middleClickClosesATab() {
        val stage = stage()
        stage.mouse("甲"); stage.model.tabs.keep(stage.model.doc!!)
        stage.mouse("乙"); stage.wait("两个标签") { stage.model.tabs.list.size == 2 }
        stage.mouse("标签 甲", MotionEvent.BUTTON_TERTIARY, isLeft = false)
        assertEquals(listOf("乙"), stage.model.tabs.list.map { it.name })
        stage.mouse("标签 乙", MotionEvent.BUTTON_SECONDARY, isLeft = false)
        assertTrue(stage.canTap("关掉别的") || stage.canTap("关掉"), "${stage.said()}")
        assertEquals(1, stage.model.tabs.list.size)
    }

    // region 拖文件进来

    private fun file(name: String, type: String, data: ByteArray): Uri {
        val uri = Uri.parse("content://outside/$name")
        shadowOf(RuntimeEnvironment.getApplication().contentResolver).registerInputStreamSupplier(uri) { data.inputStream() }
        types[uri] = type
        return uri
    }
    private val types = HashMap<Uri, String>()
    private val png get() = ByteArrayOutputStream().also { Bitmap.createBitmap(30, 20, Bitmap.Config.ARGB_8888).compress(Bitmap.CompressFormat.PNG, 100, it) }.toByteArray()

    private fun event(action: Int, x: Float, y: Float, files: List<Uri>): DragEvent {
        val clip = ClipData(ClipDescription("文件", files.map(types::getValue).toTypedArray()), ClipData.Item(files[0])).also { clip -> files.drop(1).forEach { clip.addItem(ClipData.Item(it)) } }
        val make = DragEvent::class.java.declaredMethods.filter { it.name == "obtain" }.maxBy { it.parameterCount }.apply { isAccessible = true }
        var floats = 0
        val all = make.parameterTypes.mapIndexed { at, type ->
            when (type) {
                Int::class.javaPrimitiveType -> if (at == 0) action else 0
                Float::class.javaPrimitiveType -> when (floats++) { 0 -> x; 1 -> y; else -> 0f }
                Boolean::class.javaPrimitiveType -> false
                ClipDescription::class.java -> clip.description
                ClipData::class.java -> if (action == DragEvent.ACTION_DROP) clip else null
                else -> null
            }
        }
        return make.invoke(null, *all.toTypedArray()) as DragEvent
    }

    private fun Stagehand.drop(on: View, x: Float, y: Float, files: List<Uri>) {
        for (action in listOf(DragEvent.ACTION_DRAG_STARTED, DragEvent.ACTION_DRAG_ENTERED, DragEvent.ACTION_DRAG_LOCATION, DragEvent.ACTION_DROP, DragEvent.ACTION_DRAG_ENDED)) {
            on.dispatchDragEvent(event(action, x, y, files))
            pass(80)
        }
    }

    @Test fun filesDropIntoTheTree() {
        val stage = stage()
        val files = listOf(file("甲.md", "text/markdown", "外面的甲\n".toByteArray()), file("表.pdf", "application/pdf", byteArrayOf(1, 2, 3)))
        val row = stage.spot("夹", isLeft = true)
        val root = stage.composer
        stage.drop(root, row.left + 60, row.center.y, files)
        stage.wait("放好") { shed.room.resolve("夹/甲.md").isFile && shed.room.resolve("夹/表.pdf").isFile }
        assertEquals("外面的甲\n", shed.room.resolve("夹/甲.md").readText())
        assertEquals("# 甲\n\n一段\n", shed.room.resolve("甲.md").readText(), "原来的不动")
        // 重名的往后编号，不盖掉。
        val beside = stage.spot("乙", isLeft = true)
        stage.drop(root, beside.left + 60, beside.center.y, files.take(1))
        stage.wait("放在旁边") { shed.room.listFiles()!!.count { it.name.startsWith("甲") } == 2 }
        assertEquals("# 甲\n\n一段\n", shed.room.resolve("甲.md").readText())
    }

    @Test fun filesDropIntoThePageWhereTheHandLetsGo() {
        val stage = stage()
        shed.put("长.md", "第一段\n\n第二段\n\n第三段\n"); shed.look()
        stage.wait("名单") { stage.model.docs.any { it.stem == "长" } }
        stage.model.show(stage.model.docs.first { it.stem == "长" }.id); stage.wait("打开") { stage.model.editor?.surface != null }; stage.pass(400)
        val page = stage.page
        val line = page.layout.getLineForOffset(page.text.indexOf("第二段"))
        val y = (page.layout.getLineTop(line) + page.layout.getLineBottom(line)) / 2f + page.totalPaddingTop
        stage.drop(page, page.totalPaddingLeft + 20f, y, listOf(file("壶.png", "image/png", png), file("账 目.csv", "text/csv", "a,b\n".toByteArray())))
        stage.wait("放好") { "账" in stage.model.editor!!.draft.text }
        val text = stage.model.editor!!.draft.text
        val (picture, table) = text.indexOf("![](附件/") to text.indexOf("[账 目.csv](")
        assertTrue(text.indexOf("第二段") < picture && picture < table && table < text.indexOf("第三段"), text)
        assertTrue(shed.room.resolve("附件/账 目.csv").isFile)
    }

    // endregion
}
