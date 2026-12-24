package com.welape.markio.editor

import android.annotation.SuppressLint
import android.content.Context
import android.graphics.Rect
import android.graphics.drawable.GradientDrawable
import android.os.Build
import android.view.MotionEvent
import android.widget.ScrollView
import com.welape.markio.design.Look
import com.welape.markio.design.Use

/** 放纸的地方：铺满整屏，字从上面的栏和下面的格式条底下滑过去。 */
@SuppressLint("ViewConstructor")
class PageScroller(context: Context, private val editor: Editor) : ScrollView(context) {
    val page = PageView(context, editor)
    private var covered = Rect()
    private var look = editor.page.look
    private var zoom = 1f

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

    fun use(look: Look, top: Int, bottom: Int, zoom: Float = 1f) {
        if (look != this.look || zoom != this.zoom) {
            this.look = look
            this.zoom = zoom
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
        editor.use(PageStyle(look, width.toFloat(), width < 600 * metrics.density, metrics.density, resources.configuration.fontScale * zoom))
    }

    override fun onScrollChanged(x: Int, y: Int, oldX: Int, oldY: Int) {
        super.onScrollChanged(x, y, oldX, oldY)
        page.scrolled()
        editor.scrolled(Side.Page)
    }

    override fun onLayout(isChanged: Boolean, left: Int, top: Int, right: Int, bottom: Int) {
        super.onLayout(isChanged, left, top, right, bottom)
        page.settled()
    }

    override fun onInterceptTouchEvent(event: MotionEvent): Boolean {
        editor.lead(Side.Page)
        return super.onInterceptTouchEvent(event)
    }

    /** 光标不能藏在栏和键盘底下，所以要露出来的比它自己大一圈。 */
    override fun computeScrollDeltaToGetChildRectOnScreen(rect: Rect): Int {
        val spare = editor.page.lineHeight.toInt() / 2
        return super.computeScrollDeltaToGetChildRectOnScreen(Rect(rect.left, rect.top - covered.top - spare, rect.right, rect.bottom + covered.bottom + raised + spare))
    }

    private var raised = 0

    /** 键盘上面又多出来一条，盖住这么高。正写着的那一行压在底下了，往上让一点；翻到别处看着的不动。 */
    fun raise(height: Int) {
        if (height == raised) return
        raised = height
        val low = scrollY + this.height - covered.bottom
        val line = page.caretBottom
        if (page.isFocused && line > low - height && line <= low) smoothScrollBy(0, line - low + height + editor.page.lineHeight.toInt() / 2)
    }

    /** 一下子到那里。正慢慢翻着的就不翻了，不然它会接着翻走。 */
    fun jump(y: Int) {
        scrollTo(0, y)
        smoothScrollBy(0, 0)
    }

    /** 专注的时候，写着的那一行总停在露着的地方从上往下四成多一点。`middle` 是它的正中。 */
    fun hold(middle: Int) {
        val goal = (middle - covered.top - (height - covered.top - covered.bottom) * STEADY).toInt().coerceIn(0, maxOf(0, page.height - height))
        // 差一点点就不动，免得一个字晃一下。
        if (kotlin.math.abs(goal - scrollY) > editor.page.lineHeight / 3) smoothScrollTo(0, goal)
    }

    /** 翻到这一段。已经看得见就不动，`isTop` 是一定要停在最上面。 */
    fun show(top: Int, bottom: Int, isTop: Boolean) {
        if (isTop) return jump(top - covered.top)
        val (from, to) = scrollY + covered.top to scrollY + height - covered.bottom - raised
        if (top < from || bottom > to) smoothScrollTo(0, top - covered.top - (height - covered.top - covered.bottom) / 4)
    }

    private companion object { const val STEADY = 0.42f }
}
