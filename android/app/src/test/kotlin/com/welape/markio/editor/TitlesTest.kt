package com.welape.markio.editor

import android.content.Intent
import android.os.Bundle
import android.provider.DocumentsContract
import android.view.inputmethod.BaseInputConnection
import android.view.inputmethod.EditorInfo
import com.welape.markio.OnScreen
import com.welape.markio.Shed
import com.welape.markio.Stagehand
import com.welape.markio.library.DocID
import com.welape.markio.library.Library
import com.welape.markio.library.Retitling
import com.welape.markio.model.Where
import com.welape.markio.model.editor
import com.welape.markio.platform.FakeDocuments
import com.welape.markio.platform.TreeOpener
import com.welape.markio.platform.open
import com.welape.markio.model.setReadOnly
import com.welape.markio.text.CaretAction
import com.welape.markio.text.Heading
import com.welape.markio.text.Span
import kotlin.test.AfterTest
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNull
import kotlin.test.assertTrue
import kotlinx.coroutines.runBlocking
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.RuntimeEnvironment
import org.robolectric.annotation.Config

/** 在正文里直接改标题：存好了、光标离开了才问一句，点了才写。 */
@RunWith(RobolectricTestRunner::class)
@Config(qualifiers = "w390dp-h844dp-xhdpi")
class TitlesTest : OnScreen() {
    @get:Rule val folder = TemporaryFolder()
    private val app = RuntimeEnvironment.getApplication()
    private val shed = Shed(TreeOpener(app))
    @AfterTest fun clean() = shed.close()

    private val names = listOf("茶/龙井.md", "茶/水温.md", "酒.md")
    private fun text(path: String) = shed.room.resolve(path).readText()
    private fun all() = names.associateWith(::text)

    /** 问过资料库几回。 */
    private var asked = 0
    private fun counted(own: Library) = object : Library by own {
        override suspend fun retitling(id: DocID, was: List<Heading>): Retitling { asked++; return own.retitling(id, was) }
    }

    private fun put() {
        shed.put("茶/龙井.md", "# 龙井\n\n上面说过，见 [[#冲泡]]。\n\n## 冲泡\n\n三分钟。\n\n## 存放\n\n放冰箱。\n")
        shed.put("茶/水温.md", "先看 [[龙井#冲泡]]，再看 [冲泡](龙井.md#冲泡)。\n")
        shed.put("酒.md", "和 [[龙井#冲泡]] 差不多，[[龙井#存放]] 也是。\n")
    }
    private fun stage(isDark: Boolean = false): Stagehand {
        put()
        shed.look()
        return Stagehand(isDark = isDark, shelf = counted(shed.library)).also { it.wait("都读到") { it.model.docs.size == 3 }; it.show() }
    }
    private fun Stagehand.show() {
        model.files.open(Where(shed.place, "茶/龙井.md"))
        wait("打开") { model.editor?.headings?.size == 3 && model.editor?.surface != null }
        page.requestFocus(); pass(200)
    }
    private val Stagehand.now get() = model.editor!!

    /** 把标题 [old] 打成 [new]，光标停在它后面。 */
    private fun Stagehand.type(old: String, new: String) {
        val at = page.text.toString().indexOf("# $old\n") + 2
        page.requestFocus(); page.setSelection(at, at + old.length)
        page.editableText.replace(at, at + old.length, new); page.setSelection(at + new.length)
        pass(100)
    }
    private fun Stagehand.go(words: String) { page.setSelection(page.text.toString().indexOf(words)); pass(200) }

    /** 存好了，大纲也重新数过了，问的那一趟也该回来了。 */
    private fun Stagehand.settle() { wait("存好") { !now.isWaiting }; pass(1_200) }
    private val Stagehand.question get() = said().firstOrNull { "处链接还指着" in it }
    private val before by lazy { all() }

    @Test fun asksThenUpdatesTheLinksAndUndoes() {
        val stage = stage(); before
        stage.type("冲泡", "怎么泡"); stage.settle()
        assertNull(stage.question, "光标还在标题里")
        assertEquals(0, asked)
        stage.go("三分钟"); stage.wait("问一句") { stage.question != null }
        assertEquals("4 处链接还指着“冲泡”", stage.question)
        stage.pass(2_000)
        val typed = before.getValue(names[0]).replace("## 冲泡", "## 怎么泡")
        assertEquals(before + (names[0] to typed), all(), "没点之前，只有人自己打的字")

        stage.tap("跟着改…"); stage.wait("看得到改哪几处") { stage.isShowing("4 处链接跟着改") }
        assertFalse(stage.isShowing("新的标题"), "标题已经改好了，不再问叫什么")
        assertEquals(before + (names[0] to typed), all(), "只是看")
        stage.tap("第 1 行：和 [[龙井#冲泡]] 差不多，[[龙井#存放]] 也是。"); assertTrue(stage.isShowing("3 处链接跟着改"))
        stage.tap("改"); stage.wait("改好") { stage.model.done != null }; stage.pass(1_500)
        assertEquals(typed.replace("[[#冲泡]]", "[[#怎么泡]]"), text(names[0]))
        assertEquals("先看 [[龙井#怎么泡]]，再看 [冲泡](龙井.md#怎么泡)。\n", text(names[1]))
        assertEquals(before[names[2]], text(names[2]), "去掉的那一处不动")
        assertNull(stage.question, "改过了就不再问")
        stage.wait("开着的跟上") { stage.now.draft.text == text(names[0]) }

        // 一步撤回来，打的标题还在，也不再问。
        val count = asked
        stage.tap("撤销"); stage.wait("链接都回去") { all() == before + (names[0] to typed) }
        stage.wait("屏幕上也回去") { stage.now.draft.text == typed }; stage.pass(1_500)
        stage.go("放冰箱"); stage.page.editableText.append("再写一句。\n"); stage.settle()
        assertNull(stage.question); assertEquals(count, asked)
    }

    @Test fun closingTheLineMeansNo() {
        val stage = stage()
        stage.type("冲泡", "怎么泡"); stage.go("三分钟"); stage.wait("问一句") { stage.question != null }
        val now = all()
        stage.tap("跟着改…"); stage.back(); assertTrue(stage.question != null, "收起来看的那一页，还没回答")
        stage.tap("不改"); assertNull(stage.question)
        val count = asked
        stage.go("放冰箱"); stage.page.editableText.append("再写一句。\n"); stage.settle()
        assertNull(stage.question); assertEquals(count, asked)
        assertEquals(now - names[0], all() - names[0])
        // 另一节再改，照样问。
        stage.type("存放", "怎么放"); stage.go("再写"); stage.wait("又问") { stage.question == "1 处链接还指着“存放”" }
        // 指着它的只在别的篇里，这一篇自己不用动。
        stage.tap("跟着改…"); stage.wait("看得到") { stage.canTap("改") }; stage.tap("改"); stage.wait("改好") { "[[龙井#怎么放]]" in text(names[2]) }
        val done = asked
        stage.page.editableText.append("又一句。\n"); stage.settle()
        assertNull(stage.question); assertEquals(done, asked)
    }

    @Test fun waitsForTheSaveWhenSavingIsByHand() {
        val stage = stage()
        stage.model.sight.savesItself = false
        stage.type("冲泡", "怎么泡"); stage.go("三分钟"); stage.pass(3_000)
        assertNull(stage.question); assertEquals(0, asked, "还没存，文件里还是旧的")
        runBlocking { stage.now.save() }; stage.wait("存了才问") { stage.question != null }
        // 又写了几个字没存：和从大纲改标题一样，点了先存好，这一篇自己的链接才改得了。
        stage.page.editableText.append("没存的\n"); stage.pass(400)
        assertFalse("没存的" in text(names[0]))
        stage.tap("跟着改…"); stage.wait("看得到") { stage.isShowing("4 处链接跟着改") }
        assertTrue("[[#冲泡]]" in text(names[0]) && "[[龙井#冲泡]]" in text(names[1]), "链接还没动")
        stage.tap("改"); stage.wait("改好") { stage.model.done != null }; stage.pass(1_500)
        assertTrue("[[龙井#怎么泡]]" in text(names[1]) && "[[#怎么泡]]" in text(names[0]) && text(names[0]).endsWith("没存的\n"))
        assertEquals(text(names[0]), stage.now.draft.text)
    }

    /** 认不出改的是哪一个：从现在的样子重新看起，不问。 */
    @Test fun severalChangedOrGoneStartsOver() {
        val stage = stage()
        stage.type("冲泡", "怎么泡"); stage.type("存放", "怎么放"); stage.go("放冰箱"); stage.settle()
        assertNull(stage.question); assertEquals(0, asked, "一次改了两个")
        // 中间少了一个，后面的顶上来，别当成它改了名。
        val at = stage.page.text.toString().indexOf("## 怎么泡")
        stage.page.editableText.delete(at, at + 7); stage.go("三分钟"); stage.settle()
        assertNull(stage.question); assertEquals(0, asked, "少了一个标题")
        // 重新看起以后，单独改一个照样问；旧名字没有谁指着的，悄悄过去。
        stage.type("怎么放", "放法"); stage.go("三分钟"); stage.settle()
        assertEquals(1, asked); assertNull(stage.question)
        stage.type("龙井", "狮峰龙井"); stage.go("三分钟"); stage.settle()
        assertEquals(2, asked); assertNull(stage.question)
    }

    @Test fun oldWordsBackTakesTheLineAway() {
        val stage = stage()
        stage.type("冲泡", "怎么泡"); stage.go("三分钟"); stage.wait("问一句") { stage.question != null }
        stage.now.undo(); stage.wait("撤回去就收起来") { stage.question == null }
        assertTrue("## 冲泡\n" in stage.page.text); stage.settle(); assertNull(stage.question)
        // 自己打回原来的，也一样。
        stage.type("冲泡", "怎么泡"); stage.go("三分钟"); stage.wait("又问") { stage.question != null }
        stage.type("怎么泡", "冲泡"); stage.wait("收起来") { stage.question == null }
        stage.go("三分钟"); stage.settle(); assertNull(stage.question)
    }

    /** 别的设备、别的软件改的标题，那边的链接由那边管。 */
    @Test fun changesFromElsewhereNeverAsk() {
        val stage = stage()
        stage.go("三分钟")
        shed.put(names[0], text(names[0]).replace("## 冲泡", "## 怎么泡")); shed.look()
        stage.wait("并进来") { "## 怎么泡" in stage.now.draft.text }; stage.settle()
        assertNull(stage.question); assertEquals(0, asked)
        // 自己改了一个，还没问，别处又改了正文：也从头看起。
        stage.type("存放", "怎么放"); stage.pass(700)
        shed.put(names[0], stage.now.draft.text.replace("三分钟", "四分钟")); shed.look()
        stage.wait("并进来") { "四分钟" in stage.now.draft.text }
        stage.go("四分钟"); stage.settle()
        assertNull(stage.question)
        // 正问着的时候别处改了，收起来。
        stage.type("怎么放", "存放"); stage.go("四分钟"); stage.wait("问") { stage.question == "1 处链接还指着“怎么放”" || !stage.now.isWaiting && asked > 0 }; stage.pass(800)
        stage.type("存放", "放哪里"); stage.go("四分钟"); stage.wait("问一句") { stage.question == "1 处链接还指着“存放”" }
        shed.put(names[0], stage.now.draft.text.replace("四分钟", "五分钟")); shed.look()
        stage.wait("收起来") { "五分钟" in stage.now.draft.text && stage.question == null }
        stage.settle(); assertNull(stage.question)
    }

    /** 用原来那条路改的，链接已经跟着改了，不再问。 */
    @Test fun renamingInTheSheetNeverAsks() {
        val stage = stage()
        stage.go("冲泡\n\n三"); stage.tap("更多"); stage.tap("改标题，链接跟着改…"); stage.fill("新的标题", "怎么泡")
        stage.wait("看得到") { stage.canTap("改") }; stage.tap("改"); stage.wait("改好") { stage.model.done != null }
        stage.wait("并进来") { "## 怎么泡" in stage.now.draft.text }; stage.go("三分钟"); stage.settle()
        assertNull(stage.question); assertEquals(0, asked)
    }

    /** 链接改完回来报到的时候，新标题已经并进正文、大纲却还没重数：这时候答完，不能拿旧大纲当底。 */
    @Test fun answeredBeforeTheOutlineCatchesUp() {
        val stage = stage()
        stage.go("三分钟")
        shed.put(names[0], text(names[0]).replace("## 冲泡", "## 怎么泡")); shed.look()
        repeat(200) { if ("## 怎么泡" !in stage.now.draft.text) stage.pass(8) }
        assertTrue("## 怎么泡" in stage.now.draft.text && stage.now.headings[1].text == "冲泡", "大纲还没跟上")
        stage.now.titles.forget()
        stage.settle(); assertNull(stage.question); assertEquals(0, asked)
        // 底子是对的，再改照样问得出来。
        stage.type("存放", "怎么放"); stage.go("三分钟"); stage.wait("问") { stage.question == "1 处链接还指着“存放”" }
    }

    @Test fun lockedLooseAndPlainNeverAsk() {
        val stage = stage()
        stage.model.setReadOnly(stage.model.places.first(), true); stage.wait("锁上") { stage.now.isLocked }
        shed.put(names[0], text(names[0]).replace("## 冲泡", "## 怎么泡")); shed.look(); stage.wait("并进来") { "## 怎么泡" in stage.now.draft.text }; stage.pass(1_500)
        assertNull(stage.question)
        stage.model.back(); stage.pass(600); stage.model.setReadOnly(stage.model.places.first(), false); stage.wait("能写") { stage.model.writable.isNotEmpty() }
        // 单独打开的一个文件。
        FakeDocuments.install(folder.root); folder.root.resolve("散.md").writeText("# 一\n\n[[#一]]\n\n尾\n")
        val uri = DocumentsContract.buildDocumentUri(FakeDocuments.PHONE, "primary:散.md")
        app.grantUriPermission(app.packageName, uri, Intent.FLAG_GRANT_READ_URI_PERMISSION or Intent.FLAG_GRANT_WRITE_URI_PERMISSION)
        stage.model.open(uri, app.contentResolver); stage.wait("打开") { stage.model.editor?.run { surface != null && headings.size == 1 && !isLocked } == true }
        stage.type("一", "二"); stage.go("尾"); stage.settle()
        assertEquals("# 二\n\n[[#一]]\n\n尾\n", folder.root.resolve("散.md").readText()); assertNull(stage.question)
        // 不是文档的文字文件。
        stage.model.back(); stage.pass(600); shed.put("一.txt", "# 一\n尾\n"); shed.look()
        stage.model.files.open(Where(shed.place, "一.txt")); stage.wait("打开") { stage.model.editor?.code != null }
        stage.now.code!!.run { requestFocus(); pick(Span(2, 3)); act(CaretAction.Type("二")) }; stage.now.go(2); stage.settle()
        assertNull(stage.question); assertEquals(0, asked)
    }

    /** 被系统收走再回来，旧的那一句不会自己冒出来。 */
    @Test fun noStaleQuestionAfterBeingTakenAway() {
        val first = stage()
        first.type("冲泡", "怎么泡"); first.go("三分钟"); first.wait("问一句") { first.question != null }
        val saved = first.freeze()
        closeWindows(); shed.again(); asked = 0
        val second = Stagehand(shelf = counted(shed.library), saved = Bundle(saved))
        second.wait("还开着") { second.model.editor?.headings?.size == 3 && second.model.editor?.surface != null }; second.pass(1_500)
        assertNull(second.question); assertEquals(0, asked)
        second.page.requestFocus(); second.page.editableText.append("再写。\n"); second.settle()
        assertNull(second.question); assertEquals(0, asked)
    }

    /** 拼音拼到一半冒出这一句，拼着的字不断；接着打，不再一遍遍去问。 */
    @Test fun typingGoesOnUndisturbed() {
        val stage = stage()
        stage.type("冲泡", "怎么泡"); stage.settle(); stage.go("放冰箱")
        val keys = stage.page.onCreateInputConnection(EditorInfo())!!
        stage.wait("问一句") { stage.question != null }
        assertEquals(1, asked)
        keys.setComposingText("bai", 1); stage.pass(200); keys.setComposingText("bai c", 1); stage.pass(1_000)
        assertTrue(BaseInputConnection.getComposingSpanStart(stage.page.editableText) >= 0, "还拼着")
        keys.commitText("白茶", 1); stage.pass(100)
        repeat(20) { keys.commitText("字", 1); stage.pass(60) }
        stage.settle()
        assertTrue("白茶${"字".repeat(20)}放冰箱" in stage.now.draft.text)
        assertEquals(1, asked, "名字没再变，不用再问资料库")
        assertEquals("4 处链接还指着“冲泡”", stage.question)

        // 拼着字的时候它才冒出来，也一样。
        stage.tap("不改")
        stage.type("存放", "怎么放"); stage.settle(); stage.go("三分钟")
        stage.page.onCreateInputConnection(EditorInfo())!!.setComposingText("lv", 1)
        stage.pass(2_500)
        assertTrue(BaseInputConnection.getComposingSpanStart(stage.page.editableText) >= 0)
        assertTrue("lv三分钟" in stage.page.text)
    }

    /** 源码那一面改的也一样。 */
    @Test fun sourceViewAsksToo() {
        val stage = stage()
        stage.now.turn(ViewMode.Code); stage.pass(600)
        val code = stage.now.code!!
        val at = stage.now.draft.text.indexOf("## 冲泡") + 3
        code.requestFocus(); code.pick(Span(at, at + 2)); code.act(CaretAction.Type("怎么泡")); stage.settle()
        assertNull(stage.question)
        stage.now.go(1); stage.wait("问一句") { stage.question == "4 处链接还指着“冲泡”" }
        stage.keyboard(300); stage.shoot("标题-手机-源码"); stage.keyboard(0)
    }

    /** 冒出来的时候，正写着的那一行让到它上面；翻到别处看着的，不把人拽回来。 */
    @Test fun lineNeverHidesTheCaretNorStealsThePlace() {
        val stage = stage()
        stage.page.editableText.append((1..60).joinToString("\n\n", "\n") { "第 $it 段。" } + "\n"); stage.settle()
        stage.keyboard(300)
        stage.type("冲泡", "怎么泡"); stage.settle()
        val scroller = stage.page.parent as PageScroller
        // 光标停在键盘上面最后露着的那一行。
        val low = stage.now.stance.let { stage.page.run { layout.getLineForVertical(scroller.scrollY + scroller.height - totalPaddingTop - ((300 + 68 + 30) * resources.displayMetrics.density).toInt()) } }
        stage.page.setSelection(stage.page.layout.getLineStart(low)); stage.pass(200)
        stage.wait("问一句") { stage.question != null }; stage.pass(600)
        stage.shoot("标题-手机-让开")
        val top = stage.spot(stage.question!!).top
        assertTrue(stage.page.caretBox!!.bottom <= top, "光标在 ${stage.page.caretBox!!.bottom}，那一条从 $top 起")

        stage.tap("不改"); stage.type("存放", "怎么放"); stage.settle(); stage.go("三分钟")
        scroller.scrollTo(0, 1_500); stage.pass(60)
        stage.wait("又问") { stage.question != null }; stage.pass(600)
        assertEquals(1_500, scroller.scrollY)
    }

    private fun look(name: String, isDark: Boolean) {
        val stage = stage(isDark)
        stage.type("冲泡", "怎么泡"); stage.go("三分钟"); stage.wait("问一句") { stage.question != null }
        stage.keyboard(300); stage.shoot("标题-$name-键盘")
        stage.keyboard(0); stage.shoot("标题-$name")
        stage.tap("跟着改…"); stage.wait("看得到") { stage.isShowing("4 处链接跟着改") }; stage.shoot("标题-$name-看")
        stage.back()
    }
    @Test fun phoneByDay() = look("手机", false)
    @Test fun phoneByNight() = look("手机-夜", true)
    @Test fun phoneInLargeType() { RuntimeEnvironment.setFontScale(1.6f); look("手机-大字", false) }
    @Test @Config(qualifiers = "w1280dp-h800dp-land-hdpi") fun tabletByDay() = look("平板", false)
    @Test @Config(qualifiers = "w1280dp-h800dp-land-hdpi") fun tabletByNight() = look("平板-夜", true)
}
