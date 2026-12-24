package com.welape.markio.text

import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertSame
import kotlin.test.assertTrue

/** 要给出去的那一份里没有账号块。 */
class SecretsTest {
    @Test fun 只去掉账号块() {
        assertEquals("前\n\n后\n", Secrets.strip("前\n\n```credential 生产\nroot / hunter2\n```\n\n后\n"))
        assertEquals("前\r\n\r\n后", Secrets.strip("前\r\n\r\n```server\r\npassword: hunter2\r\n```\r\n\r\n\r\n后"))
        for (text in listOf("> 引\n>\n> ```credential\n> hunter2\n> ```\n", "- 甲\n\n  ```credential\n  hunter2\n  ```\n", "```credential\nhunter2", "a\n\n```credential\nhunter2\n```\n\nb\n\n```server\nhunter2\n```")) {
            Secrets.strip(text).let { assertTrue("hunter2" !in it, it) }
        }
    }

    @Test fun 没有的一个字不动() {
        val text = "# 题\r\n\r\n```kotlin\nval credential = 1\n```\n  \n"
        assertSame(text, Secrets.strip(text))
    }

    @Test fun 文件的引用() {
        assertEquals("[账 目\\[旧\\].csv](../附件/账%20目[旧].csv)", Links.file("附件/账 目[旧].csv", "日记/茶.md").replace("%5B", "[").replace("%5D", "]"))
    }

    @Test fun 放进去的一块光标停在里面() {
        for ((block, inside, want) in listOf(Triple("```\n\n```", 3, "上\n\n```\n\n```\n\n"), Triple("$$\n\n$$", 3, "上\n\n$$\n\n$$\n\n"))) {
            val draft = Draft("上")
            val change = draft.press(TextKey.Open(block, inside), Span.at(1))!!
            assertEquals(want, draft.text)
            assertEquals(Span.at(3 + inside), change.select)
        }
    }
}
