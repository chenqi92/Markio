package com.welape.markio.editor

import android.content.Context
import android.graphics.Canvas
import android.graphics.Paint
import android.graphics.pdf.PdfDocument
import android.os.Bundle
import android.os.CancellationSignal
import android.os.ParcelFileDescriptor
import android.print.PageRange
import android.print.PrintAttributes
import android.print.PrintDocumentAdapter
import android.print.PrintDocumentInfo
import android.print.PrintManager
import android.text.Layout
import android.text.StaticLayout
import android.text.TextPaint
import com.welape.markio.design.Look
import com.welape.markio.design.Use
import com.welape.markio.drawing.DiagramState
import com.welape.markio.text.Draft
import com.welape.markio.text.PaintKind
import com.welape.markio.text.Span
import java.io.FileOutputStream
import java.io.IOException
import kotlin.math.max
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

/** 照着主题排到纸上。系统的打印里可以选“存为 PDF”。 */
class PagePrinter(private val editor: Editor) : PrintDocumentAdapter() {
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
    private var sheets: Sheets? = null
    private var laying: Job? = null

    fun print(context: Context) {
        val name = editor.card.name
        context.getSystemService(PrintManager::class.java)?.print(name, this, PrintAttributes.Builder().setMediaSize(PrintAttributes.MediaSize.ISO_A4).build())
    }

    override fun onLayout(old: PrintAttributes?, new: PrintAttributes, cancel: CancellationSignal, back: LayoutResultCallback, extras: Bundle?) {
        val size = new.mediaSize ?: PrintAttributes.MediaSize.ISO_A4
        laying = scope.launch {
            // 一英寸七十二点，系统给的是千分之一英寸。
            val sheets = lay(editor, size.widthMils * 72 / 1000f, size.heightMils * 72 / 1000f)
            this@PagePrinter.sheets = sheets
            val info = PrintDocumentInfo.Builder(editor.card.name + ".pdf").setContentType(PrintDocumentInfo.CONTENT_TYPE_DOCUMENT).setPageCount(sheets.count)
            back.onLayoutFinished(info.build(), true)
        }
        cancel.setOnCancelListener { laying?.cancel(); back.onLayoutCancelled() }
    }

    override fun onWrite(ranges: Array<PageRange>, to: ParcelFileDescriptor, cancel: CancellationSignal, back: WriteResultCallback) {
        val sheets = sheets ?: return back.onWriteFailed(null)
        scope.launch {
            val pdf = PdfDocument()
            for (at in 0 until sheets.count) if (ranges.any { at in it.start..it.end }) {
                val page = pdf.startPage(PdfDocument.PageInfo.Builder(sheets.width.toInt(), sheets.height.toInt(), at + 1).create())
                sheets.draw(page.canvas, at)
                pdf.finishPage(page)
            }
            try {
                withContext(Dispatchers.IO) { FileOutputStream(to.fileDescriptor).use(pdf::writeTo) }
                back.onWriteFinished(ranges)
            } catch (error: IOException) {
                back.onWriteFailed(error.message)
            } finally {
                pdf.close()
            }
        }
    }

    override fun onFinish() = scope.cancel()

    /** 分好页的一整篇。宽高是点。 */
    class Sheets internal constructor(val width: Float, val height: Float, private val page: PageStyle, private val layout: Layout, private val art: LineArt) {
        private val starts = cut()
        val count get() = starts.size

        /** 这一页上有哪些字。 */
        internal fun lines(at: Int) = (0 until layout.lineCount).filter { layout.getLineTop(it) in starts[at] until (starts.getOrNull(at + 1) ?: Int.MAX_VALUE) }
            .joinToString("") { layout.text.substring(layout.getLineStart(it), layout.getLineEnd(it)) }

        fun draw(canvas: Canvas, at: Int) {
            val from = starts[at]
            val to = starts.getOrNull(at + 1) ?: layout.height
            canvas.save()
            canvas.scale(1 / FINE, 1 / FINE)
            canvas.clipRect(0f, 0f, width * FINE, height * FINE)
            canvas.translate(page.margin, EDGE * FINE - from)
            canvas.clipRect(-page.margin, from.toFloat(), page.width + page.margin, to.toFloat())
            art.under(canvas, layout, from.toFloat(), to - 1f)
            layout.draw(canvas)
            art.over(canvas, layout, from.toFloat(), to - 1f)
            canvas.restore()
            if (count > 1) {
                val paint = Paint(Paint.ANTI_ALIAS_FLAG).apply { textSize = 9f; textAlign = Paint.Align.CENTER; color = page.color(Use.Ink3); typeface = page.ui() }
                canvas.drawText("${at + 1}", width / 2, height - EDGE / 2, paint)
            }
        }

        /** 每一页从哪里开始。只在两行之间断；标题不单独留在页尾。 */
        private fun cut(): List<Int> {
            val room = ((height - 2 * EDGE) * FINE).toInt()
            val starts = arrayListOf(0)
            var line = 0
            while (true) {
                val from = starts.last()
                var next = line
                while (next < layout.lineCount && layout.getLineBottom(next) - from <= room) next++
                if (next == layout.lineCount) return starts
                // 标题和正文中间还隔着空行，一起挪。
                var keep = next
                var last = next - 1
                while (last > line && isBlank(last)) last--
                while (last > line && isHeading(last)) keep = last--
                when {
                    keep > line -> { starts += layout.getLineTop(keep); line = keep }
                    next > line -> { starts += layout.getLineTop(next); line = next }
                    // 一张图比一页还长，只好从中间断开。
                    else -> starts += from + room
                }
            }
        }

        private fun isBlank(line: Int) = layout.text.substring(layout.getLineStart(line), layout.getLineEnd(line)).isBlank()
        private fun isHeading(line: Int) = (layout.text as android.text.Spanned).row(layout.getLineStart(line))?.look?.kind is PaintKind.Heading
    }

    companion object {
        /** 四边留多少点。 */
        private const val EDGE = 54f

        /** 排的时候放大几倍，字距行高才不会因为取整走样。 */
        private const val FINE = 4f

        suspend fun lay(editor: Editor, width: Float, height: Float): Sheets {
            // 纸是白的，夜里打印也用白天的颜色。
            val page = PageStyle(Look(editor.page.skin, false), width * FINE, false, 0.72f * FINE, 0.92f)
            val scope = CoroutineScope(SupervisorJob() + Dispatchers.Main.immediate)
            try {
                val pictures = Pictures(editor.model.library, editor.card, scope) { page.density }
                val draft = Draft(editor.draft.text)
                val lines = draft.paint(0, null).lines
                // 图表也先画好，画不出来的印原文。
                val diagrams = lines.mapNotNull { line -> (line.kind as? PaintKind.Drawing)?.takeIf { it.isDiagram }?.source }.distinct().associateWith { editor.model.diagrams.drawing(it, page.skin, page.size / page.density) }
                fun paint() = Styler(page, { source, _ -> diagrams[source]?.let(DiagramState::Ready) ?: DiagramState.Broken }) { pictures.picture(it, page.width) }.lay(lines, draft.text, Span.at(0))
                paint()
                // 图要取来了才知道多高。
                pictures.settle()
                val text = PageText(paint())
                val ink = TextPaint(Paint.ANTI_ALIAS_FLAG or Paint.SUBPIXEL_TEXT_FLAG or Paint.LINEAR_TEXT_FLAG).apply { typeface = page.text(); textSize = page.size; color = page.color(Use.Ink) }
                val layout = StaticLayout.Builder.obtain(text, 0, text.length, ink, max(1, page.width.toInt())).setIncludePad(false).strict().build()
                return Sheets(width, height, page, layout, LineArt(page, pictures::sight))
            } finally {
                scope.cancel()
            }
        }
    }
}
