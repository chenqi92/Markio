package com.welape.markio

import android.app.Activity
import android.os.Looper
import java.time.Duration
import org.junit.After
import org.robolectric.Shadows.shadowOf
import org.robolectric.android.controller.ActivityController

/**
 * 要开窗口的测试。做完一条，窗口全关掉，还没跑完的界面消息也跑完。
 *
 * 不然它们会跟着这条测试一起被清掉，Compose 却还在等，下一条测试的界面就再也不动了。
 */
abstract class OnScreen {
    @After fun closeWindows() {
        opened.forEach { it.close() }
        opened.clear()
        shadowOf(Looper.getMainLooper()).idleFor(Duration.ofMillis(200))
    }

    companion object {
        private val opened = ArrayList<ActivityController<out Activity>>()
        fun <T : Activity> noted(window: ActivityController<T>) = window.also(opened::add)
    }
}
