package com.welape.markio.library

import com.welape.markio.text.Ranker.Match
import com.welape.markio.text.Terms
import kotlin.test.Test
import kotlin.test.assertContains
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertTrue
import kotlin.time.measureTime

/** 不要模型也能从笔记里找出回答得了的那几段。 */
class AnswersTest : Bench() {
    private val notes = arrayOf(
        "同步.md" to "# 用坚果云同步\n\n## 检查的次数\n\n免费版每 30 分钟最多请求 600 次，所以隔 15 分钟才检查一次。\n\n想马上看到改动，点一下同步。\n\n## 填哪个密码\n\n不是登录密码。到坚果云网页版的安全选项里新建一个应用密码。\n",
        "喝的/茶.md" to "# 茶\n\n## 水温\n\n龙井八十度。\n\n```server\npassword: 坚果云\n```\n", "会议/十二月.md" to "# 十二月复盘会议\n\n## 结论\n\n先把部署手册写完。小林负责。\n",
    )

    @Test fun 找得到那一段也跳得过去() = test {
        val desk = desk(*notes)
        val found = desk.library.answers("坚果云多久检查一次")
        assertEquals(Match.CLEAR, found.match)
        val best = found.found[0]
        assertEquals("用坚果云同步" to "检查的次数", best.card.name to best.section)
        assertContains(desk.library.open(best.card.id).text.substring(best.range.start, best.range.end), "隔 15 分钟才检查一次")
        assertEquals("检查的次数\n免费版每 30 分钟最多请求 600 次，所以隔 15 分钟才检查一次。\n想马上看到改动，点一下同步。", best.text)
        assertTrue(best.quote("坚果云多久检查一次").any { it.isHit && "检查" in it.text })
        assertTrue(found.found.none { "password" in it.text })
        assertEquals("十二月复盘会议", desk.library.answers("会议上谁负责").found[0].card.name)
        assertEquals(Match.NOTHING, desk.library.answers("支持指纹解锁吗").match)
        for (words in listOf("", "怎么", "？？")) assertEquals(Answers.none, desk.library.answers(words))
    }

    @Test fun 只在说好的地方找() = test {
        val desk = desk(*notes)
        suspend fun names(scope: Scope) = desk.library.answers("坚果云的水温结论", scope).found.map { it.card.path }.toSet()
        assertEquals(3, names(Scope.All).size)
        assertEquals(setOf("喝的/茶.md"), names(Scope.OfFolder("喝的", desk.place)))
        assertEquals(setOf("会议/十二月.md"), names(Scope.OfDocs(listOf(desk.card("会议/十二月.md").id))))
        assertEquals(3, names(Scope.OfPlace(desk.place)).size)
        assertEquals(emptySet(), names(Scope.OfFolder("没有", desk.place)))
    }

    @Test fun 几千篇里也快() = test {
        val files = (1..3_000).map { "夹${it % 40}/篇$it.md" to "# 第 $it 篇\n\n" + (1..12).joinToString("\n\n") { at -> "这是第 $it 篇的第 $at 段，说的是会议、预算和上线时间，数字是 ${it * at}。" } } + ("找它.md" to "# 备份\n\n数据库每天凌晨三点备份到冷存储。\n")
        val desk = desk(*files.toTypedArray())
        desk.library.answers("预算")
        val times = listOf("数据库多久备份一次", "会议上说的预算是多少").map { words -> measureTime { desk.library.answers(words).let { assertTrue(it.found.isNotEmpty()) } } }
        println("## 三千篇里问一句：$times")
        assertEquals("备份", desk.library.answers("数据库多久备份一次").found[0].card.name)
        assertTrue(times.all { it.inWholeMilliseconds < 3_000 }, "$times")
    }

    @Test fun 分得出是不是在问() {
        for (words in listOf("坚果云多久检查一次", "谁负责？", "how to export", "上线了吗", "怎么导出 PDF")) assertTrue(Terms.isAsking(words), words)
        for (words in listOf("坚果云", "", "？", "会议 预算", "whatsapp", "export pdf")) assertFalse(Terms.isAsking(words), words)
    }
}
