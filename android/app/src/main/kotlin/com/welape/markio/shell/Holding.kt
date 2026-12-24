package com.welape.markio.shell

import android.view.KeyEvent
import android.view.View

/** 按住回车的时候焦点换了地方，后面跟着的那几下不是打给新地方的。对话框里按下去、对话框收了的也一样。 */
class Holding {
    private var code = 0
    private var place: View? = null

    /** 是不是要丢掉的一下。`focus` 是现在键盘在谁手里。 */
    fun isStray(event: KeyEvent, focus: View?): Boolean {
        if (event.keyCode !in WATCHED) return false
        if (event.action == KeyEvent.ACTION_DOWN && event.repeatCount > 0) return code != event.keyCode || place !== focus
        code = if (event.action == KeyEvent.ACTION_DOWN) event.keyCode else 0
        place = focus.takeIf { code != 0 }
        return false
    }

    private companion object { val WATCHED = setOf(KeyEvent.KEYCODE_ENTER, KeyEvent.KEYCODE_NUMPAD_ENTER, KeyEvent.KEYCODE_SPACE) }
}
