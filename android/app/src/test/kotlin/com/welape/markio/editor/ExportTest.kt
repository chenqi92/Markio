package com.welape.markio.editor

import android.graphics.Bitmap
import com.welape.markio.Bench
import com.welape.markio.MemoryLibrary
import com.welape.markio.OnScreen
import com.welape.markio.Stagehand
import com.welape.markio.drawing.PaperArtist
import com.welape.markio.model.editor
import java.io.ByteArrayOutputStream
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
import org.robolectric.Shadows.shadowOf
import org.robolectric.annotation.Config
import org.robolectric.annotation.GraphicsMode

/** 导出的那一个网页：东西都装在里面，没有脚本。 */
@RunWith(RobolectricTestRunner::class)
@GraphicsMode(GraphicsMode.Mode.NATIVE)
class ExportTest : OnScreen() {
    private val style = File("../../server/internal/web/static/doc.css").readText()
    private fun png() = ByteArrayOutputStream().also { Bitmap.createBitmap(40, 20, Bitmap.Config.ARGB_8888).apply { eraseColor(0xFF2E7D5B.toInt()) }.compress(Bitmap.CompressFormat.PNG, 100, it) }.toByteArray()

    private val text = "# 单摆 <一>\n\n周期 \$T = 2\\pi\\sqrt{\\frac{l}{g}}$，**粗** ==亮== `码`。\n\n![壶](附件/壶.png)\n\n$$\n\\sum_{i=1}^n x_i\n$$\n\n```mermaid\ngraph TD\n```\n\n| 量 | 数 |\n|---|--:|\n| 水 | 80 |\n\n- [x] 一\n- [ ] 二\n\n> [!tip] 提示\n> 里面\n\n```kotlin\nval a = 1\n```\n\n<script>alert(1)</script>\n\n[网](https://example.com) [[别的一篇]]\n"

    private fun page(bench: Bench): String {
        var page: String? = null
        CoroutineScope(Dispatchers.Main).launch { page = Exporter.page(bench.editor, style) }
        repeat(100) { if (page == null) bench.pass(60) }
        return assertNotNull(page)
    }

    @Test fun carriesEverythingInside() {
        for (skin in Bench.skins) {
            val library = MemoryLibrary().also { it.bytes["附件/壶.png"] = png() }
            val html = page(Bench(text, skin.id, library = library, artist = PaperArtist()))
            assertTrue("src=\"data:image/png;base64," in html && "附件/壶.png" !in html)
            assertTrue("<svg id=\"day\"/>" in html && "<svg id=\"night\"/>" in html && "font/woff2;base64," in html && "<math display=\"block\">" in html)
            assertTrue("<script" !in html && "default-src 'none'" in html && "javascript:" !in html)
            assertTrue("<title>${library.files.values.first().card.name}</title>" in html && "别的一篇" in html)
            // 样式里用到的变量，主题都给得出。
            val named = Regex("--([\\w]+)[\\w-]*:").findAll(html).map { it.value.removeSuffix(":") }.toSet()
            val wanted = Regex("var\\((--[\\w-]+)\\)").findAll(html).map { it.groupValues[1] }.toSet()
            val missing = wanted.filter { it !in named }
            assertTrue(missing.all { "$it," in style || it in setOf("--g", "--lh", "--fit", "--k") }, "${skin.id} 缺 $missing")
            System.getProperty("shots.out")?.let { File(it, "导出-${skin.id}.html").writeText(html) }
        }
    }

    @Test fun plainPageIsSmall() {
        val html = page(Bench("# 一\n\n二\n"))
        assertTrue("font/woff2" !in html && html.length < 60_000, "${html.length}")
    }

    @Test @Config(qualifiers = "w400dp-h850dp-xhdpi") fun goesWhereItIsAskedTo() {
        val stage = Stagehand()
        val card = stage.put("笔记.md", text)
        stage.model.show(card.id); stage.pass(600)
        stage.tap("更多"); stage.tap("导出网页…"); stage.pass(400)
        val asked = shadowOf(stage.activity).nextStartedActivityForResult ?: error("没有去挑放在哪里")
        assertEquals("笔记.html", asked.intent.getStringExtra(android.content.Intent.EXTRA_TITLE))
        assertNotNull(stage.model.editor)
    }
}
