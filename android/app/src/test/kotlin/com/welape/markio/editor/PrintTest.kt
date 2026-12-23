package com.welape.markio.editor

import android.graphics.Bitmap
import android.graphics.Canvas
import android.graphics.Color
import com.welape.markio.Bench
import com.welape.markio.OnScreen
import java.io.File
import kotlin.test.assertEquals
import kotlin.test.assertNotNull
import kotlin.test.assertTrue
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner

@RunWith(RobolectricTestRunner::class)
class PrintTest : OnScreen() {
    private fun lay(text: String, skin: String = "native"): PagePrinter.Sheets {
        val bench = Bench(text, skin, isDark = true)
        var sheets: PagePrinter.Sheets? = null
        CoroutineScope(Dispatchers.Main).launch { sheets = PagePrinter.lay(bench.editor, 595f, 842f) }
        bench.pass(300)
        return assertNotNull(sheets)
    }

    private fun draw(sheets: PagePrinter.Sheets, at: Int): Bitmap {
        val bitmap = Bitmap.createBitmap(1190, 1684, Bitmap.Config.ARGB_8888)
        bitmap.eraseColor(Color.WHITE)
        sheets.draw(Canvas(bitmap).apply { scale(2f, 2f) }, at)
        System.getProperty("shots.out")?.let { out -> File(out, "print-${at + 1}.png").outputStream().use { bitmap.compress(Bitmap.CompressFormat.PNG, 100, it) } }
        return bitmap
    }

    /** 有字的行：从上到下，每一行像素里有没有深色。 */
    private fun rows(bitmap: Bitmap) = (0 until bitmap.height).map { y ->
        val row = IntArray(bitmap.width).also { bitmap.getPixels(it, 0, bitmap.width, 0, y, bitmap.width, 1) }
        row.any { Color.red(it) < 140 }
    }

    @Test fun longPageBreaksBetweenLines() {
        val text = "# 长文\n\n" + (1..60).joinToString("\n\n") { "第 $it 段。" + "山水上，江水中，井水下。".repeat(6) } + "\n"
        val sheets = lay(text)
        assertTrue(sheets.count in 4..12, "${sheets.count} 页")
        for (at in 0 until sheets.count) {
            val rows = rows(draw(sheets, at))
            // 四边都空着，没有切断的半行。
            assertTrue(rows.take(100).none { it }, "第 ${at + 1} 页顶上有东西")
            assertTrue(rows.subList(1580, 1610).none { it }, "第 ${at + 1} 页底下有东西")
        }
    }

    @Test fun headingStaysWithItsText() {
        // 换不同的长度，总有一次标题刚好落在页尾，得挪到下一页。
        var moved = 0
        for (count in 96..138 step 3) {
            val sheets = lay("山水上，江水中，井水下。".repeat(count) + "\n\n## 小节\n\n正文。\n")
            val last = sheets.lines(sheets.count - 1)
            assertTrue(last.contains("正文") && last.contains("小节") || !last.contains("正文"), "标题单独留在了上一页：$count")
            if (sheets.count > 1 && last.startsWith("## 小节")) moved++
        }
        assertTrue(moved > 0, "一次都没碰上")
    }

    /** 各种写法都印一遍，图留着看。 */
    @Test fun everyKindPrints() {
        val sheets = lay(File("../../dialect/README.md").readText())
        repeat(sheets.count) { draw(sheets, it) }
        assertTrue(sheets.count > 0)
    }

    @Test fun shortPageIsOneSheetInLightColors() {
        val sheets = lay("一行字。\n")
        assertEquals(1, sheets.count)
        // 夜里打印也是白纸黑字。
        assertTrue(rows(draw(sheets, 0)).any { it })
    }

    @Test fun emptyDocStillPrints() = assertEquals(1, lay("").count)
}
