package com.welape.markio.aide

import android.annotation.SuppressLint
import android.content.Context
import android.graphics.Canvas
import android.os.Build
import android.view.MotionEvent
import android.view.SoundEffectConstants
import android.view.ViewConfiguration
import android.view.ViewGroup
import android.widget.TextView
import com.welape.markio.drawing.DiagramState
import com.welape.markio.drawing.Diagrams
import com.welape.markio.editor.Goal
import com.welape.markio.editor.Leads
import com.welape.markio.editor.LineArt
import com.welape.markio.editor.LineLook
import com.welape.markio.editor.PageStyle
import com.welape.markio.editor.PageText
import com.welape.markio.editor.Styler
import com.welape.markio.editor.dress
import com.welape.markio.editor.setType
import com.welape.markio.text.Draft
import com.welape.markio.text.Span
import kotlin.math.abs

/** 排好的一截回答。样子和正文是一套，只能看、选字、点链接。边出边排的时候只摆新来的几行。 */
@SuppressLint("ViewConstructor", "AppCompatCustomView")
class AnswerView(context: Context, private val diagrams: Diagrams) : TextView(context) {
    var follow: (Goal) -> Unit = {}
    private var page: PageStyle? = null
    private var art: LineArt? = null
    private var draft = Draft("")
    private var words = ""
    private var ticket = 0

    /** 还在长。图表先摆原文，写完了再画。 */
    private var isGrowing = false

    init {
        setEditableFactory(PageText.Maker)
        setType()
        setTextIsSelectable(true)
        background = null
        // 回答里常常整段抄着笔记，和正文一样不给系统的内容捕捉。
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) importantForContentCapture = IMPORTANT_FOR_CONTENT_CAPTURE_NO
        // 宽是给定的，字多了只会变高。不说的话，系统每添几个字都从头量一遍。
        layoutParams = ViewGroup.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT)
    }

    fun show(new: String, page: PageStyle, isGrowing: Boolean) {
        val isSame = page == this.page && isGrowing == this.isGrowing
        if (isSame && new == words) return
        this.isGrowing = isGrowing
        if (page != this.page) {
            this.page = page
            art = LineArt(page) { null }
            dress(page)
            val side = (page.margin - page.dp(SIDE)).toInt().coerceAtLeast(0)
            setPadding(side, 0, side, 0)
        }
        val isMore = isSame && words.isNotEmpty() && new.startsWith(words)
        val more = if (isMore) new.substring(words.length) else ""
        words = new
        if (isMore) append(more, page) else renew(page)
    }

    private fun styler(page: PageStyle) = Styler(page, { source, isOpen ->
        if (isGrowing) DiagramState.Broken else diagrams.state(source, page.skin, page.size / page.density, isOpen, ::drawn)
    }) { LineLook.Picture(it) }

    private fun renew(page: PageStyle) {
        draft = Draft(words)
        val paint = draft.paint(0, null)
        ticket = paint.ticket
        val text = PageText(styler(page).lay(paint.lines, words, Span.at(-1)))
        text.layOut { setText(text, BufferType.EDITABLE) }
    }

    private fun append(more: String, page: PageStyle) {
        val text = editableText as? PageText ?: return renew(page)
        draft.edit(Span.at(draft.units.count), more)
        text.append(more)
        val paint = draft.paint(ticket, null)
        ticket = paint.ticket
        val height = layout?.height
        text.restyle { styler(page).lay(paint.lines, it, Span.at(-1)) }
        if (layout?.height != height) requestLayout()
        invalidate()
    }

    /** 图表画好了。 */
    private fun drawn(source: String) { if (source in words) page?.let(::renew) }

    override fun onMeasure(width: Int, height: Int) = (editableText as? PageText)?.layOut { super.onMeasure(width, height) } ?: super.onMeasure(width, height)

    override fun onDraw(canvas: Canvas) {
        val layout = layout
        val art = art
        if (layout == null || art == null) return super.onDraw(canvas)
        canvas.save()
        canvas.translate(totalPaddingLeft.toFloat(), 0f)
        art.under(canvas, layout, 0f, layout.height - 1f)
        canvas.restore()
        super.onDraw(canvas)
        canvas.save()
        canvas.translate(totalPaddingLeft.toFloat(), 0f)
        art.over(canvas, layout, 0f, layout.height - 1f)
        canvas.restore()
    }

    // region 点链接

    private var pressed: Goal? = null
    private var down = 0f to 0f

    @SuppressLint("ClickableViewAccessibility")
    override fun onTouchEvent(event: MotionEvent): Boolean {
        when (event.actionMasked) {
            MotionEvent.ACTION_DOWN -> { down = event.x to event.y; pressed = if (hasSelection()) null else goal(event.x, event.y) }
            MotionEvent.ACTION_MOVE -> { val slop = ViewConfiguration.get(context).scaledTouchSlop; if (abs(event.x - down.first) > slop || abs(event.y - down.second) > slop) pressed = null }
            MotionEvent.ACTION_CANCEL -> pressed = null
            MotionEvent.ACTION_UP -> pressed?.let { goal ->
                pressed = null
                // 按住不放是要选字。
                if (event.eventTime - event.downTime < ViewConfiguration.getLongPressTimeout()) {
                    event.action = MotionEvent.ACTION_CANCEL
                    super.onTouchEvent(event)
                    playSoundEffect(SoundEffectConstants.CLICK)
                    follow(goal)
                    return true
                }
            }
        }
        return super.onTouchEvent(event)
    }

    private fun goal(x: Float, y: Float): Goal? {
        val layout = layout ?: return null
        val left = x - totalPaddingLeft
        if (y < 0 || y > layout.height) return null
        val line = layout.getLineForVertical(y.toInt())
        // 编号只有一两个字，手指点不了那么准，左右各放宽一点。
        val spare = page?.dp(10f) ?: 0f
        if (left < layout.getLineLeft(line) - spare || left > layout.getLineRight(line) + spare) return null
        val at = layout.getOffsetForHorizontal(line, left)
        val near = editableText.getSpans((at - 2).coerceAtLeast(layout.getLineStart(line)), (at + 2).coerceAtMost(layout.getLineEnd(line)), Leads::class.java)
        return near.minByOrNull { one ->
            val (from, to) = layout.getPrimaryHorizontal(editableText.getSpanStart(one)) to layout.getPrimaryHorizontal(editableText.getSpanEnd(one))
            if (left in from..to) 0f else minOf(abs(left - from), abs(left - to))
        }?.takeIf { one ->
            val (from, to) = layout.getPrimaryHorizontal(editableText.getSpanStart(one)) to layout.getPrimaryHorizontal(editableText.getSpanEnd(one))
            to < from || left in from - spare..to + spare
        }?.goal
    }

    // endregion

    internal companion object {
        /** 正文两边各留这么多，这里不用留。 */
        const val SIDE = 22f
    }
}
