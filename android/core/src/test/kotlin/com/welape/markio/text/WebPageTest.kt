package com.welape.markio.text

import com.welape.markio.math.Formula
import com.welape.markio.math.FormulaTest
import com.welape.markio.math.WebMath
import javax.xml.parsers.DocumentBuilderFactory
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertTrue

/** 导出的网页。写法和服务端的一样，拿同一份用例来对。 */
class WebPageTest {
    private val fields = setOf("text", "analysis", "aliases", "html", "public_html")

    /** 这一份是给人单独带走的，有几处本来就和服务端不同：账号块、别的文档、编号这些不写。 */
    private fun plain(html: String): String {
        var out = html.replace("<div class=\"mk-credential\"></div>", "").replace("=\"\"", "")
        for ((from, to) in listOf(
            """ data-task="\d+"""" to "", """ data-(diagram|source|lines)="[^"]*"""" to "", """ align="left"""" to "", """<a[^>]* class="mk-link[^>]*>(.*?)</a>""" to "$1",
            """<span class="mk-(missing|hidden)[^>]*>(.*?)</span>""" to "$2", """\s*\n\s*""" to "\n", """(?<=>)\n(?=<)""" to "",
        )) out = out.replace(Regex(from), to)
        return out.replace("<div class=\"mk-table\">", "").replace("</table></div>", "</table>").replace("&quot;", "\"").trimmed()
    }

    @Test fun 方言() {
        for (file in listOf("basics", "callouts", "cjk", "code", "credentials", "footnotes", "math", "properties", "tasks")) for (item in cases("markdown/$file.json", fields)) {
            val want = item["html"]?.let(::fieldsOf) ?: continue
            // 公式这里总是排好的，对原文就行。
            val html = plain(WebPage(item.text("text")).body())
                .replace(Regex("""<(span|div) class="(mk-math[^"]*)"><math.*?<annotation[^>]*>(.*?)</annotation></semantics></math></(span|div)>"""), "<$1 class=\"$2\" data-tex=\"$3\">$3</$1>")
                .replace(Regex("""<span class="syn[^>]*>(.*?)</span>"""), "$1")
            want["is"]?.let { assertEquals(plain(it as String), html, item.name) }
            for (part in texts(want["has"]).orEmpty()) if ("mk-credential" !in part && "data-diagram" !in part) assertTrue(plain(part) in html, "${item.name}：没有 $part：$html")
            for (part in texts(want["lacks"]).orEmpty()) assertTrue(part !in html, "${item.name}：$html")
        }
    }

    @Test fun 没有危险的东西() {
        for (item in cases("markdown/safety.json", fields)) {
            val html = WebPage(item.text("text")).body()
            for (word in listOf("<script", "onclick", "onerror=", "<iframe", "<form", "<object", "<embed", "javascript:", "vbscript:", "file:", "style=", "data-task")) {
                if ("&lt;" + word.drop(1) !in html) assertTrue(word !in html, "${item.name}：$html")
            }
        }
    }

    @Test fun 公式写得对() {
        val reader = DocumentBuilderFactory.newInstance().newDocumentBuilder()
        for (source in FormulaTest.SAMPLES) for (isDisplay in listOf(true, false)) reader.parse(WebMath.of(Formula.of(source)!!, source, isDisplay).byteInputStream())
    }

    @Test fun 用到了哪些图() {
        val needs = WebPage.needs("![a](x.png) ![[y.svg]] <img src=z.png>\n\n```mermaid\ngraph TD\n```\n\n```dot\na\n```")
        assertEquals(listOf("x.png", "y.svg"), needs.pictures)
        assertEquals(listOf("graph TD"), needs.diagrams)
    }

    @Test fun 图放进来() {
        val page = WebPage(
            "![茶|300](x.png) ![[y.svg]] ![](https://a.com/z.png) ![没有](w.png)\n\n```mermaid\ngraph TD\n```",
            { if (it == "x.png") WebPage.Sight.Address("data:x") else if (it == "y.svg") WebPage.Sight.Drawing("<svg></svg>") else null }, { "<svg id=\"d\"></svg>" },
        )
        assertEquals(
            "<p><img src=\"data:x\" alt=\"茶\" width=\"300\"> <span class=\"mk-ink\" role=\"img\" aria-label=\"\"><svg></svg></span> <img src=\"https://a.com/z.png\" alt=\"\"> 没有</p>\n" +
                "<figure class=\"mk-diagram\"><svg id=\"d\"></svg></figure>\n",
            page.body(),
        )
    }

    /** 账号块无论写在哪里，一个字都不带出去。 */
    @Test fun 账号块不带出去() {
        for (text in listOf("前\n\n```credential 生产\nroot / hunter2\n```\n\n后", "> ```credential\n> hunter2\n> ```", "- 甲\n\n  ```credential\n  hunter2\n  ```", "```credential\nhunter2")) {
            val html = WebPage(text).body()
            assertTrue("hunter2" !in html && "生产" !in html && "root" !in html, html)
        }
    }
}
