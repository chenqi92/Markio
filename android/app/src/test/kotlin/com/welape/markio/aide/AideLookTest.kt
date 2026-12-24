package com.welape.markio.aide

import com.welape.markio.OnScreen
import com.welape.markio.Shed
import com.welape.markio.Stagehand
import com.welape.markio.ai.About
import com.welape.markio.ai.Shared
import com.welape.markio.editor.Editor
import com.welape.markio.model.AppModel.Section
import com.welape.markio.model.look
import com.welape.markio.library.Session
import kotlin.test.Test
import kotlin.test.assertTrue
import org.junit.After
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.RuntimeEnvironment
import org.robolectric.annotation.Config
import org.robolectric.annotation.GraphicsMode

/** 摆出来给人看的几屏：手机和平板，白天和夜里，字调大了，键盘上来了。顺便看该露着的露没露着。 */
@RunWith(RobolectricTestRunner::class)
@GraphicsMode(GraphicsMode.Mode.NATIVE)
@Config(sdk = [37])
class AideLookTest : OnScreen() {
    private val shed = Shed()
    private val fake = FakeModel()
    @After fun close() { fake.close(); shed.close() }

    private val trip = "# 京都\n\n## 行程\n\n第一天去清水寺，门票四百日元，早上六点开门。\n\n第二天的时候我们打算是要去岚山那边看一看竹林的。\n\n## 住处\n\n住在五条附近的小旅馆，走路去车站十分钟。\n"
    private val answer = "**清水寺**早上六点开门，门票四百日元 [1]；住处走到车站要十分钟 [2]。\n\n## 可以这样排\n\n1. 六点进清水寺，人少\n2. 上午去岚山看竹林\n\n| 地方 | 门票 | 开门 |\n| --- | --- | --- |\n| 清水寺 | 400 日元 | 06:00 |\n| 岚山 | 不要钱 | 全天 |\n\n```kotlin\nval cost = 400 * 2 // 两个人\n```\n\n- [ ] 查一下末班车\n\n> 雨天竹林路滑。"

    /** 露着，也没被键盘和屏幕边盖住。 */
    private fun Stagehand.shows(words: String, keys: Int = 0) {
        assertTrue(isShowing(words), "没有“$words”：${said()}")
        val (box, density) = spot(words) to activity.resources.displayMetrics.density
        assertTrue(box.width > 0 && box.height > 0 && box.right <= activity.window.decorView.width + 1 && box.bottom <= activity.window.decorView.height - keys * density + 1, "“$words”被盖住了：$box")
    }

    private fun shoot(name: String, isDark: Boolean, isWide: Boolean) {
        shed.put("旅行/京都.md", trip)
        shed.put("茶.md", "# 茶\n\n春天喝绿茶，水温八十度。\n")
        shed.look()
        val stage = Stagehand(shelf = shed.library, assistant = fake.assistant(), isDark = isDark)
        stage.wait("载入") { stage.model.isLoaded && stage.model.docs.size == 2 }
        val aide = stage.model.aide
        val card = stage.model.docs.first { it.name == "京都" }
        stage.model.show(card.id)
        stage.wait("打开") { stage.model.keeping.find(card.id) != null }
        stage.pass(800)
        val editor = stage.page.editor

        aide.put(true)
        aide.carry(About.All)
        fake.next().think("先看行程那一节，再看住处。").say(answer).end(read = 1_840, wrote = 312)
        aide.ask("第一天怎么安排，门票多少钱")
        stage.wait("答完") { aide.rows.size == 1 }
        stage.pass(600)
        for (words in listOf("要问的话", "发", "带上别的", "拷贝", "重来")) stage.shows(words)
        stage.shoot("问-$name-01-回答")
        val line = fake.next().think("想一想")
        stage.fill("要问的话", "第二天呢")
        if (!isWide) stage.keyboard(300)
        stage.tap("发", 200)
        line.say("第二天去**岚山**，先看竹林，再坐小火车")
        stage.wait("出字") { stage.parts().any { "小火车" in "${it.text}" } }
        for (words in listOf("要问的话", "停")) stage.shows(words, if (isWide) 0 else 300)
        stage.shoot("问-$name-02-正在说")
        if (!isWide) stage.keyboard(0)
        line.end()
        stage.wait("说完") { aide.rows.size == 2 }
        aide.put(false)
        stage.pass(600)

        val passage = "第二天的时候我们打算是要去岚山那边看一看竹林的。"
        val from = trip.indexOf(passage)
        stage.page.requestFocus()
        stage.page.setSelection(from, from + passage.length)
        if (!isWide) stage.keyboard(300)
        fake.says("第二天去岚山看竹林。")
        aide.start(Shared.task("polish")!!, editor)
        stage.wait("写好") { editor.doing?.made != null }
        stage.pass(400)
        for (words in listOf("换上", "放在后面", "重来", "不要")) stage.shows(words, if (isWide) 0 else 300)
        stage.shoot("问-$name-03-改写")
        if (!isWide) stage.keyboard(0)
        stage.tap("不要")
        aide.picking = Aide.Picking(editor as Editor, editor.selection)
        stage.pass(800)
        stage.shoot("问-$name-04-更多改法")
        aide.picking = null
        stage.pass(400)

        aide.isChoosing = true
        stage.pass(800)
        fake.says("好")
        stage.tap("试一下")
        stage.wait("通了") { stage.isShowing("通了") }
        stage.shoot("问-$name-05-模型")
        stage.tap("fake-large")
        stage.wait("名单") { stage.isShowing("fake-small") }
        stage.shoot("问-$name-06-挑模型")
        stage.back()
        aide.isChoosing = false
        stage.pass(400)

        if (isWide) { stage.model.look(Session.Side.View.SEARCH); stage.pass(400); stage.fill("在文件里查找", "清水寺几点开门？") }
        else { stage.model.back(); stage.model.section = Section.Search; stage.pass(400); stage.model.words = "清水寺几点开门？" }
        stage.wait("摆出来") { stage.isShowing("京都 · 行程") }
        stage.shows("问整个库")
        stage.shoot("问-$name-07-搜索")

        aide.fresh()
        aide.isRoaming = true
        aide.put(true)
        fake.next().call("edit_note", "path" to "旅行/京都.md", "old" to "门票四百日元，早上六点开门", "new" to "门票五百日元，早上六点半开门").call("create_note", "path" to "旅行/预算.md", "text" to "# 预算\n\n- 门票五百日元\n- 车票一千二\n", at = 1).end("tool_calls")
        fake.says("改好了两处。")
        aide.ask("门票涨到五百，开门改到六点半，再开一篇预算")
        stage.wait("答完") { aide.rows.size == 1 }
        stage.pass(600)
        stage.shoot("问-$name-08-要改的")
        stage.shows("2 处都写进去")
        aide.isListing = true
        stage.wait("列出来") { stage.isShowing("第一天怎么安排，门票多少钱") }
        stage.shoot("问-$name-09-以前的")
    }

    private companion object { const val PHONE = "w390dp-h844dp-xhdpi"; const val TABLET = "w1280dp-h800dp-land-hdpi" }

    @Test @Config(qualifiers = PHONE) fun phoneByDay() = shoot("手机-白天", isDark = false, isWide = false)
    @Test @Config(qualifiers = PHONE) fun phoneByNight() = shoot("手机-夜里", isDark = true, isWide = false)
    @Test @Config(qualifiers = PHONE) fun phoneInLargeType() { RuntimeEnvironment.setFontScale(1.6f); shoot("手机-大字", isDark = false, isWide = false) }
    @Test @Config(qualifiers = TABLET) fun tabletByDay() = shoot("平板-白天", isDark = false, isWide = true)
    @Test @Config(qualifiers = TABLET) fun tabletByNight() = shoot("平板-夜里", isDark = true, isWide = true)
    @Test @Config(qualifiers = TABLET) fun tabletInLargeType() { RuntimeEnvironment.setFontScale(1.6f); shoot("平板-大字", isDark = false, isWide = true) }
}
