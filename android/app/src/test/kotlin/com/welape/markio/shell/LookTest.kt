package com.welape.markio.shell

import com.welape.markio.OnScreen
import com.welape.markio.Shed
import com.welape.markio.Stagehand
import com.welape.markio.docs.FilesTest
import com.welape.markio.editor.ViewMode
import com.welape.markio.library.Session.Side.View
import com.welape.markio.model.Files
import com.welape.markio.model.Where
import com.welape.markio.model.editor
import com.welape.markio.text.Span
import kotlin.test.AfterTest
import kotlin.test.assertNotNull
import kotlin.test.assertTrue
import kotlinx.coroutines.runBlocking
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.RuntimeEnvironment
import org.robolectric.annotation.Config

/** 摆出来给人看的几屏：手机和平板，白天和夜里，字调大了，名字很长，键盘上来了。顺便看该露着的露没露着。 */
@RunWith(RobolectricTestRunner::class)
class LookTest : OnScreen() {
    private val shed = Shed()

    @AfterTest fun clean() = shed.close()

    private val long = "一份名字特别长的季度运维检查清单和交接说明（终稿，带附录，给新来的同事看）"
    private fun fill() {
        shed.put("茶/绿茶/龙井.md", "# 龙井\n\n先**温杯**，见 [[水温]]。\n\n## 冲泡\n\n三分钟，==不能久==。\n\n- [ ] 买茶\n- [x] 烧水\n\n| 茶 | 温度 |\n| --- | --- |\n| 龙井 | 80 |\n\n## 保存\n\n放冰箱。\n")
        shed.put("茶/水温.md", "# 水温\n\n八十度。#茶/温度\n")
        shed.put("茶/第2节.md", "二"); shed.put("茶/第10节.md", "十")
        shed.put("茶/配置.yaml", "# 泡茶\ntemp: 80\nlist:\n  - 龙井\n  - \"碧螺春\"\n")
        shed.put("茶/主.kt", "fun main() {\n    val tea = 80 // 度\n    if (tea > 60) {\n        println(\"可以了\")\n    }\n}\n")
        shed.put("茶/图.png", FilesTest.PNG)
        shed.put("运维/$long/$long.md", "# $long\n\n一段话。\n")
        for (at in 1..14) shed.put("运维/第${at}周.md", "# 第 $at 周\n\n都好。\n")
        shed.put("清单.md", "# 清单\n\n- [ ] 买茶\n")
    }
    private fun stage(isDark: Boolean) = run { fill(); shed.stage(isDark) }.also { stage ->
        stage.wait("都读到") { stage.model.docs.size >= 20 }
        runBlocking { shed.library.setStar("茶/绿茶/龙井.md", shed.place, true) }
        stage.model.files.star(Where(shed.place, "清单.md"), true); stage.pass(400)
    }
    private fun Stagehand.show(path: String) { model.files.open(Where(shed.place, path)); wait("打开 $path") { model.doc?.let(model::find)?.path == path && (model.editor?.surface != null || model.editor?.code != null) }; pass(500) }

    private fun phone(name: String, isDark: Boolean) {
        val stage = stage(isDark)
        stage.show("茶/绿茶/龙井.md"); stage.model.back(); stage.show("运维/$long/$long.md"); stage.model.back(); stage.pass(600)
        stage.tap("文件"); stage.pass(400); stage.shoot("看-手机-$name-01-文件")
        stage.tap("运维"); stage.shoot("看-手机-$name-02-文件夹")
        stage.tap(long); stage.model.files.naming = Files.Naming.Old(Where(shed.place, "运维/$long/$long.md")); stage.pass(300)
        stage.keyboard(300); assertTrue(stage.isShowing("名字")); stage.shoot("看-手机-$name-03-起名"); stage.keyboard(0); stage.model.files.naming = null
        stage.show("茶/主.kt")
        val code = assertNotNull(stage.model.editor?.code)
        code.requestFocus(); code.pick(Span.at(code.text.count)); stage.pass(200); stage.keyboard(300)
        assertNotNull(code.box(code.text.count), "键盘上来，正写着的那一行还看得见")
        stage.shoot("看-手机-$name-04-源码键盘")
        stage.model.editor!!.finding.open(isReplacing = true); stage.pass(300); stage.fill("查找内容", "tea"); stage.pass(300); stage.shoot("看-手机-$name-05-查找键盘"); stage.keyboard(0)
        stage.model.editor!!.finding.close(); stage.show("茶/绿茶/龙井.md"); stage.tap("更多"); stage.shoot("看-手机-$name-06-菜单"); stage.back()
        stage.tap("大纲和链接"); stage.shoot("看-手机-$name-07-大纲"); stage.back()
    }

    private fun tablet(name: String, isDark: Boolean) {
        val stage = stage(isDark)
        for (path in listOf("清单.md", "茶/配置.yaml", "运维/$long/$long.md", "运维/第1周.md", "运维/第2周.md", "茶/水温.md", "茶/绿茶/龙井.md")) stage.show(path)
        stage.shoot("看-平板-$name-01-排版")
        stage.model.editor!!.turn(ViewMode.Both); stage.model.editor!!.showsSide = false; stage.pass(600)
        stage.model.editor!!.code!!.run { requestFocus(); pick(Span(6, 10)) }; stage.pass(600); stage.shoot("看-平板-$name-02-对照")
        stage.model.editor!!.showsSide = true; stage.model.editor!!.turn(ViewMode.Page); stage.pass(600); stage.shoot("看-平板-$name-03-大纲")
        stage.show("运维/$long/$long.md"); stage.pass(400); stage.shoot("看-平板-$name-04-长名字")
        stage.model.side.show(View.SEARCH); stage.pass(300); stage.fill("在文件里查找", "都好"); stage.wait("找完") { stage.model.side.sweep.isDone }; stage.pass(300); stage.shoot("看-平板-$name-05-查找")
        stage.model.side.show(View.TODOS); stage.pass(600); stage.shoot("看-平板-$name-06-待办")
        stage.model.quick = ">"; stage.pass(600); stage.shoot("看-平板-$name-07-命令"); stage.model.quick = null
        stage.model.side.show(View.FILES); stage.pass(600); stage.hold("清单"); stage.shoot("看-平板-$name-08-菜单"); stage.back()
    }

    @Test @Config(qualifiers = "w390dp-h844dp-xhdpi") fun phoneByDay() = phone("白天", false)
    @Test @Config(qualifiers = "w390dp-h844dp-xhdpi") fun phoneByNight() = phone("夜里", true)
    @Test @Config(qualifiers = "w390dp-h844dp-xhdpi") fun phoneInLargeType() { RuntimeEnvironment.setFontScale(1.6f); phone("大字", false) }
    @Test @Config(qualifiers = "w1280dp-h800dp-land-hdpi") fun tabletByDay() = tablet("白天", false)
    @Test @Config(qualifiers = "w1280dp-h800dp-land-hdpi") fun tabletByNight() = tablet("夜里", true)
    @Test @Config(qualifiers = "w1280dp-h800dp-land-hdpi") fun tabletInLargeType() { RuntimeEnvironment.setFontScale(1.6f); tablet("大字", false) }
}
