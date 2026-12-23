package com.welape.markio.editor

import android.annotation.SuppressLint
import android.content.Context
import android.graphics.Rect
import android.graphics.drawable.GradientDrawable
import android.os.Build
import android.widget.ScrollView
import com.welape.markio.design.Look
import com.welape.markio.design.Use

/** 放纸的地方：铺满整屏，字从上面的栏和下面的格式条底下滑过去。 */
@SuppressLint("ViewConstructor")
class PageScroller(context: Context, private val editor: Editor) : ScrollView(context) {
    val page = PageView(context, editor)
    private var covered = Rect()
    private var look = editor.page.look

    init {
        isFillViewport = true
        // 一打开不要自己跳出键盘。
        isFocusableInTouchMode = true
        descendantFocusability = FOCUS_BEFORE_DESCENDANTS
        isVerticalScrollBarEnabled = true
        scrollBarStyle = SCROLLBARS_INSIDE_OVERLAY
        scrollBarSize = editor.page.dp(3f).toInt()
        addView(page, LayoutParams(LayoutParams.MATCH_PARENT, LayoutParams.WRAP_CONTENT))
        page.window = { scrollY..scrollY + height }
    }

    fun use(look: Look, top: Int, bottom: Int) {
        if (look != this.look) {
            this.look = look
            fit(width)
        }
        covered.set(0, top, 0, bottom)
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) verticalScrollbarThumbDrawable = GradientDrawable().apply {
            setColor(look.argb(Use.Ink3) and 0xFFFFFF or (0x80 shl 24))
            cornerRadius = editor.page.dp(1.5f)
        }
        page.cover(top, bottom)
    }

    override fun onMeasure(width: Int, height: Int) {
        fit(MeasureSpec.getSize(width))
        super.onMeasure(width, height)
    }

    private fun fit(width: Int) {
        if (width <= 0) return
        val metrics = resources.displayMetrics
        editor.use(PageStyle(look, width.toFloat(), width < 600 * metrics.density, metrics.density, resources.configuration.fontScale))
    }

    override fun onScrollChanged(x: Int, y: Int, oldX: Int, oldY: Int) {
        super.onScrollChanged(x, y, oldX, oldY)
        page.scrolled()
    }

    /** 光标不能藏在栏和键盘底下，所以要露出来的比它自己大一圈。 */
    override fun computeScrollDeltaToGetChildRectOnScreen(rect: Rect): Int {
        val spare = editor.page.lineHeight.toInt() / 2
        return super.computeScrollDeltaToGetChildRectOnScreen(Rect(rect.left, rect.top - covered.top - spare, rect.right, rect.bottom + covered.bottom + spare))
    }

    /** 翻到这一段。已经看得见就不动。 */
    fun show(top: Int, bottom: Int) {
        val (from, to) = scrollY + covered.top to scrollY + height - covered.bottom
        if (top < from || bottom > to) smoothScrollTo(0, top - covered.top - (height - covered.top - covered.bottom) / 4)
    }
}
