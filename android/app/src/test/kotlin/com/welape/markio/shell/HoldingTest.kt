package com.welape.markio.shell

import android.view.KeyEvent
import android.view.View
import com.welape.markio.OnScreen
import com.welape.markio.Stagehand
import com.welape.markio.aide.FakeModel
import kotlin.test.Test
import kotlin.test.assertFalse
import kotlin.test.assertTrue
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config

/** 按住不放的键：开关不会一直闪，换了地方以后的回车不会落进新地方。 */
@RunWith(RobolectricTestRunner::class)
@Config(sdk = [37], qualifiers = "w1280dp-h800dp-xhdpi")
class HoldingTest : OnScreen() {
    private fun down(code: Int, count: Int = 0, meta: Int = 0) = KeyEvent(0, 0, KeyEvent.ACTION_DOWN, code, count, meta)

    @Test fun dropsEnterThatWasHeldForAnotherPlace() {
        val stage = Stagehand()
        val (here, there) = View(stage.activity) to View(stage.activity)
        val holding = Holding()
        val enter = KeyEvent.KEYCODE_ENTER
        assertFalse(holding.isStray(down(enter), here))
        assertFalse(holding.isStray(down(enter, 1), here), "没换地方的，按住就是多敲几下")
        assertTrue(holding.isStray(down(enter, 2), there))
        assertFalse(holding.isStray(KeyEvent(KeyEvent.ACTION_UP, enter), there))
        assertFalse(holding.isStray(down(enter), there))
        assertFalse(holding.isStray(KeyEvent(KeyEvent.ACTION_UP, enter), there))
        // 对话框里按下去的，这边没见过头一下。
        assertTrue(holding.isStray(down(enter, 3), there))
        assertFalse(holding.isStray(down(KeyEvent.KEYCODE_DPAD_DOWN, 3), there))
    }

    @Test fun togglesOnceHoweverLongItIsHeld() {
        FakeModel().use { fake ->
            val stage = Stagehand(assistant = fake.assistant())
            for (count in 0..3) assertTrue(Act.press(stage.model, stage.activity, down(KeyEvent.KEYCODE_J, count, KeyEvent.META_CTRL_ON)))
            assertTrue(stage.model.aide.isOpen)
        }
    }
}
