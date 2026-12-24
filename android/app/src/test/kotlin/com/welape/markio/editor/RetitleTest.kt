package com.welape.markio.editor

import com.welape.markio.OnScreen
import com.welape.markio.Shed
import com.welape.markio.Stagehand
import com.welape.markio.model.Where
import com.welape.markio.model.editor
import com.welape.markio.text.Span
import kotlin.test.AfterTest
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNull
import kotlin.test.assertTrue
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config

/** 改标题，指着它的链接一起改：先看，能去掉几处，一步撤销。 */
@RunWith(RobolectricTestRunner::class)
class RetitleTest : OnScreen() {
    private val shed = Shed()

    @AfterTest fun clean() = shed.close()

    private fun text(path: String) = shed.room.resolve(path).readText()
    private fun stage(): Stagehand {
        shed.put("茶/龙井.md", "# 龙井\n\n上面说过，见 [[#冲泡]]。\n\n## 冲泡\n\n三分钟。\n")
        shed.put("茶/水温.md", "先看 [[龙井#冲泡]]，再看 [冲泡](龙井.md#冲泡)。\n")
        shed.put("酒.md", "和 [[龙井#冲泡]] 差不多。\n")
        return shed.stage().also { stage ->
            stage.wait("都读到") { stage.model.docs.count { it.file in setOf("龙井.md", "水温.md", "酒.md") } == 3 }
            stage.model.files.open(Where(shed.place, "茶/龙井.md"))
            stage.wait("打开") { stage.model.editor?.headings?.size == 2 }
        }
    }

    @Test fun fromTheOutlineWithOneLinkLeftAlone() {
        val stage = stage()
        val before = listOf("茶/龙井.md", "茶/水温.md", "酒.md").associateWith(::text)
        stage.tap("大纲和链接"); stage.hold("冲泡")
        assertEquals("冲泡", stage.filled("新的标题"))
        stage.fill("新的标题", "怎么泡")
        stage.wait("看得到改哪几处") { stage.isShowing("4 处链接跟着改") }
        stage.shoot("手机-改标题")
        // 不改这一处。
        stage.tap("第 1 行：和 [[龙井#冲泡]] 差不多。")
        assertTrue(stage.isShowing("3 处链接跟着改"))
        assertEquals(before["茶/水温.md"], text("茶/水温.md"), "只是看，什么都没写")
        stage.tap("改")
        stage.wait("改好") { stage.model.done != null }
        assertEquals("# 龙井\n\n上面说过，见 [[#怎么泡]]。\n\n## 怎么泡\n\n三分钟。\n", text("茶/龙井.md"))
        assertEquals("先看 [[龙井#怎么泡]]，再看 [冲泡](龙井.md#怎么泡)。\n", text("茶/水温.md"))
        assertEquals(before["酒.md"], text("酒.md"))
        stage.wait("开着的跟着变") { stage.model.editor!!.draft.text == text("茶/龙井.md") }
        stage.shoot("手机-改标题-完")
        stage.tap("撤销")
        stage.wait("一步都回去") { before.all { (path, words) -> text(path) == words } }
        stage.wait("屏幕上也回去") { stage.model.editor!!.draft.text == before["茶/龙井.md"] }
    }

    @Test fun fromTheHeadingItself() {
        val stage = stage()
        val editor = stage.model.editor!!
        stage.tap("更多"); assertTrue(stage.isShowing("改标题，链接跟着改…"), "光标就停在标题上"); stage.back()
        editor.reveal(Span.at(editor.draft.text.indexOf("三分钟"))); stage.pass(300)
        stage.tap("更多"); assertFalse(stage.isShowing("改标题，链接跟着改…"), "不在标题里没有这一项"); stage.back()
        editor.reveal(Span.at(editor.draft.text.indexOf("## 冲泡") + 4)); stage.pass(300)
        stage.tap("更多"); stage.tap("改标题，链接跟着改…")
        assertEquals("冲泡", stage.filled("新的标题"))
        // 名字没变，改不了；空的也改不了。
        assertFalse(stage.canTap("改"))
        stage.fill("新的标题", ""); assertFalse(stage.canTap("改"))
        stage.back()
        assertNull(stage.model.done)
    }

    /** 手上还有没存的字，先存好再看，改完字都在。 */
    @Test @Config(qualifiers = "w1280dp-h800dp-land-hdpi") fun wordsInHandAreSavedFirst() {
        val stage = stage()
        stage.page.requestFocus(); stage.page.editableText.append("刚写的\n")
        stage.tap("大纲和链接"); stage.hold("冲泡")
        stage.fill("新的标题", "怎么泡"); stage.wait("看得到") { stage.canTap("改") }
        stage.shoot("平板-改标题")
        stage.tap("改"); stage.wait("改好") { stage.model.done != null }
        assertTrue(text("茶/龙井.md").endsWith("## 怎么泡\n\n三分钟。\n刚写的\n"))
        stage.wait("屏幕上一样") { stage.page.text.toString() == text("茶/龙井.md") }
    }
}
