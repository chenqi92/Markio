package com.welape.markio

import kotlin.test.assertEquals
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner

/** 切走之前手上的先存好、马上传出去，回来马上收别处写的。 */
@RunWith(RobolectricTestRunner::class)
class KeepingTest : OnScreen() {
    @Test fun leavingSavesThenSends() {
        val stage = Stagehand()
        val card = stage.put("茶.md", "茶")
        stage.model.show(card.id); stage.pass(600)
        val page = stage.page
        page.requestFocus(); page.editableText.append("水")
        stage.library.calls.clear()
        stage.leave()
        assertEquals(listOf("存 茶水", "停", "传"), stage.library.calls)

        stage.library.calls.clear()
        stage.comeBack()
        assertEquals(listOf("醒", "看"), stage.library.calls)
    }

    /** 退出这一篇就算离开：先存好最后几个字，再说一声，攒着推的来源这时候去推。 */
    @Test fun leavingANoteSavesThenSaysSo() {
        val stage = Stagehand()
        val card = stage.put("茶.md", "茶")
        stage.model.show(card.id); stage.pass(600)
        val page = stage.page
        page.requestFocus(); page.editableText.append("水")
        stage.library.calls.clear()
        stage.back(); stage.pass(600)
        assertEquals(listOf("存 茶水", "离开 茶.md"), stage.library.calls)
    }

    @Test fun networkComingBackWaitsForTheLibrary() {
        val stage = Stagehand()
        stage.leave(); stage.comeBack()
        stage.library.calls.clear()
        // 刚叫醒过，再叫它不理。
        stage.model.keeping.online(); stage.model.keeping.online()
        stage.pass(2_000)
        assertEquals(emptyList(), stage.library.calls)
        stage.pass(10_000)
        assertEquals(listOf("醒"), stage.library.calls)

        stage.leave()
        stage.library.calls.clear()
        stage.model.keeping.online()
        stage.pass(400)
        assertEquals(listOf("传"), stage.library.calls)
    }
}
