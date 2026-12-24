package com.welape.markio.editor

import android.graphics.Bitmap
import android.net.Uri
import android.view.KeyEvent
import com.welape.markio.Bench
import com.welape.markio.OnScreen
import com.welape.markio.Shed
import com.welape.markio.Stagehand
import com.welape.markio.model.editor
import com.welape.markio.platform.FakeDocuments
import com.welape.markio.text.Span
import java.io.ByteArrayOutputStream
import java.io.File
import kotlin.math.abs
import kotlin.test.assertEquals
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.RuntimeEnvironment
import org.robolectric.Shadows.shadowOf
import org.robolectric.annotation.Config

/** 连续写作里容易出岔子的几样：列表、表格、代码的按键，来回换看法，记号边上的拼音，贴进来的图。 */
@RunWith(RobolectricTestRunner::class)
@Config(qualifiers = "w400dp-h850dp-xhdpi")
class WritingTest : OnScreen() {
    @get:Rule val folder = TemporaryFolder()
    private fun Bench.tab(isBack: Boolean = false) = press(KeyEvent.KEYCODE_TAB, if (isBack) KeyEvent.META_SHIFT_ON else 0)
    private fun bench(text: String, at: String? = null) = Bench(text).also { it.focus(if (at == null) text.length else text.indexOf(at)) }

    @Test fun listsGoOnIndentAndEnd() {
        val bench = bench("- 绿茶")
        bench.type("\n白茶"); assertEquals("- 绿茶\n- 白茶", bench.text)
        bench.tab(); assertEquals("- 绿茶\n  - 白茶", bench.text)
        bench.type("\n银针"); assertEquals("- 绿茶\n  - 白茶\n  - 银针", bench.text)
        bench.tab(isBack = true); assertEquals("- 绿茶\n  - 白茶\n- 银针", bench.text)
        // 空的一项再回车，先退一层，到最外面就不是列表了。
        bench.type("\n"); assertEquals("- 绿茶\n  - 白茶\n- 银针\n- ", bench.text)
        bench.type("\n"); assertTrue(bench.text.startsWith("- 绿茶\n  - 白茶\n- 银针\n") && !bench.text.endsWith("- "), bench.text)
        bench.type("正文"); assertTrue(bench.text.endsWith("\n\n正文") || bench.text.endsWith("\n正文"), bench.text)
        val tasks = bench("- [x] 烧水")
        tasks.type("\n"); assertEquals("- [x] 烧水\n- [ ] ", tasks.text)
        val numbers = bench("1. 烧水\n2. 投茶", "\n")
        numbers.type("\n"); assertEquals("1. 烧水\n2. \n3. 投茶", numbers.text)
    }

    @Test fun tableKeysWalkCellsAndAddARow() {
        val bench = bench("| 茶 | 水温 |\n| --- | --- |\n| 绿茶 | 80 |\n", "茶 |")
        fun cell() = bench.text.substring(bench.page.selectionStart, bench.page.selectionEnd)
        bench.tab(); assertEquals("水温", cell())
        bench.tab(); assertEquals("绿茶", cell(), "跳过分隔的那一行")
        bench.tab(); assertEquals("80", cell())
        bench.tab()
        assertEquals(4, bench.text.trimEnd().lines().size, bench.text)
        bench.type("白茶"); bench.tab(); bench.type("90")
        assertTrue(Regex("""\|\s*白茶\s*\|\s*90\s*\|""").containsMatchIn(bench.text.lines()[3]), bench.text)
        bench.tab(isBack = true); assertEquals("白茶", cell())
        // 加的那一行一步撤掉。
        while (bench.editor.canUndo) { bench.editor.undo(); bench.idle() }
        assertEquals("| 茶 | 水温 |\n| --- | --- |\n| 绿茶 | 80 |\n", bench.text)
    }

    @Test fun codeKeepsItsIndent() {
        val bench = bench("```kotlin\nfun a() {\n    val b = 1\n```\n", "1\n")
        bench.page.setSelection(bench.page.selectionStart + 1)
        bench.type("\n"); bench.type("c")
        assertEquals("    c", bench.text.lines()[3])
        bench.tab(); assertTrue(bench.text.lines()[3].startsWith("    c ") || bench.text.lines()[3].startsWith("        c"), bench.text)
        // 代码里的减号、井号不变成列表、标题。
        bench.type("\n- x"); bench.type("\n")
        assertTrue("- x\n" in bench.text && "- x\n- " !in bench.text && "- x\n    - " !in bench.text, bench.text)
    }

    /** 排版、源码来回换十次，字、选中的、停在哪里都不动。 */
    @Test fun tenSwitchesDoNotDrift() {
        val text = "---\ntitle: 长\n---\n" + (1..80).joinToString("\n\n") { "## 第 $it 节\n\n第 $it 段，**写着**几个字，长到要折一两行才放得下，再多写几个字看看折在哪里。\n\n- 一项\n- 二项 \$x_$it$\n\n| 甲 | 乙 |\n|---|---|\n| $it | 二 |" }
        val stage = Stagehand()
        stage.model.show(stage.put("长.md", text).id); stage.pass(800)
        val editor = stage.page.editor
        val picked = text.indexOf("第 40 段").let { Span(it, it + 6) }
        editor.reveal(picked, isPicked = true); stage.pass(600)
        stage.page.requestFocus(); stage.pass(200)
        val (place, seat) = editor.stance.top to stage.page.perch
        repeat(10) { time ->
            editor.turn(ViewMode.Code); stage.pass(400)
            val code = assertNotNull(editor.code)
            assertEquals(picked, code.select, "第 ${time + 1} 次到源码")
            assertEquals(place, code.perch.place, "第 ${time + 1} 次到源码")
            editor.turn(ViewMode.Page); stage.pass(400)
            assertEquals(picked, Span(stage.page.selectionStart, stage.page.selectionEnd), "第 ${time + 1} 次回排版")
            assertEquals(place, stage.page.perch.place, "第 ${time + 1} 次回排版")
        }
        assertTrue(abs(stage.page.perch.part - seat.part) < 0.15f, "${stage.page.perch.part} 原来 ${seat.part}")
        assertEquals(text, stage.page.editableText.toString())
        assertEquals(text, editor.draft.text)
        assertTrue(!editor.canUndo && !editor.isWaiting, "没写过字")
    }

    /** 粗体、链接、代码、公式的边上拼字：四个字节的字、叠着重音的字都不拆，记号不多不少。 */
    @Test fun composingAtTheEdgesOfMarks() {
        val odd = listOf("𠮷", "e\u0301", "👨‍👩‍👧", "ก็", "茶")
        for (mark in listOf("**粗**", "*斜*", "==亮==", "`码`", "\$x$", "[网](https://a.cn)", "[[甲]]", "~~删~~")) for (word in odd) for (at in listOf(0, 1, 2, mark.length - 2, mark.length - 1, mark.length)) {
            if (at < 0 || at > mark.length) continue
            val text = "前$mark$word"
            val bench = Bench(text)
            bench.focus(1 + at)
            // 拼、换候选、再拼、选定。
            bench.compose("j"); bench.compose("ji"); bench.compose("吉"); bench.compose("ji'ye"); bench.commit(word)
            val want = "前" + mark.substring(0, at) + word + mark.substring(at) + word
            assertEquals(want, bench.text, "在 $mark 第 $at 个字后面写 $word")
            assertEquals(want, bench.editor.draft.text)
            assertEquals(1 + at + word.length, bench.page.selectionStart)
            // 撤销一次，整个词一起走。
            bench.editor.undo(); bench.idle()
            assertEquals(text, bench.text, "撤销，在 $mark 第 $at 个字后面写 $word")
            // 拼到一半不要了，什么都不留。
            bench.focus(1 + at); bench.compose("ji"); bench.compose(""); bench.idle()
            assertEquals(text, bench.text, "取消，在 $mark 第 $at 个字后面")
            closeWindows()
        }
    }

    /** 一秒里贴两张、名字一样的两张，各放各的；存好重开，图还在。 */
    @Test fun picturesGetTheirOwnNamesAndSurvive() {
        val outside = folder.newFolder("外面")
        fun png(color: Int) = ByteArrayOutputStream().also { Bitmap.createBitmap(30, 20, Bitmap.Config.ARGB_8888).apply { eraseColor(color) }.compress(Bitmap.CompressFormat.PNG, 100, it) }.toByteArray()
        FakeDocuments.install(outside)
        val shed = Shed()
        try {
            shed.put("日记/茶 会.md", "上\n")
            val stage = shed.stage()
            stage.wait("名单") { stage.model.docs.size == 1 }
            stage.model.show(stage.model.docs[0].id); stage.wait("打开") { stage.model.editor?.surface != null }
            stage.page.run { requestFocus(); setSelection(length()) }
            val pictures = listOf(png(0xFFCC0000.toInt()), png(0xFF00AA00.toInt()))
            val files = shadowOf(RuntimeEnvironment.getApplication().contentResolver)
            pictures.forEachIndexed { at, data ->
                val uri = Uri.parse("content://pics/$at")
                files.registerInputStreamSupplier(uri) { data.inputStream() }
                stage.page.takeImage(uri)
            }
            stage.wait("放好") { Regex("""!\[]\(""").findAll(stage.model.editor!!.draft.text).count() == 2 }
            stage.wait("存好") { !stage.model.editor!!.isWaiting }
            val text = shed.room.resolve("日记/茶 会.md").readText()
            val names = Regex("""!\[]\((.+?)\)""").findAll(text).map { it.groupValues[1] }.toList()
            assertEquals(2, names.distinct().size, text)
            for ((name, data) in names.zip(pictures)) {
                assertTrue(!name.startsWith("/") && "://" !in name, name)
                val file = File(shed.room.resolve("日记"), Uri.decode(name))
                assertTrue(file.isFile, "$name 在哪里")
                assertEquals(data.size, file.length().toInt().let { if (name.endsWith("png")) it else data.size })
            }
            // 应用整个重来，图还找得到。
            closeWindows(); shed.again()
            val again = shed.stage()
            again.wait("名单") { again.model.docs.isNotEmpty() }
            again.model.show(again.model.docs.first { it.file == "茶 会.md" }.id); again.wait("打开") { again.model.editor?.surface != null }
            val editor = again.model.editor!!
            assertEquals(text, editor.draft.text)
            again.wait("图来了") { names.all { editor.pictures.sight(Uri.decode(it)) != null || editor.pictures.sight(it) != null } }
            assertNull(editor.trouble)
        } finally {
            shed.close()
        }
    }
}
