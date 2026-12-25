package com.welape.markio.editor

import android.graphics.Bitmap
import android.graphics.Canvas
import android.graphics.Paint
import android.graphics.RectF
import androidx.activity.compose.BackHandler
import androidx.compose.foundation.background
import androidx.compose.foundation.focusable
import androidx.compose.foundation.gestures.awaitEachGesture
import androidx.compose.foundation.gestures.awaitFirstDown
import androidx.compose.foundation.gestures.calculateCentroid
import androidx.compose.foundation.gestures.calculatePan
import androidx.compose.foundation.gestures.calculateZoom
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.asPaddingValues
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.ime
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawing
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.Stable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableFloatStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.runtime.snapshotFlow
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.drawBehind
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Rect
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.drawscope.drawIntoCanvas
import androidx.compose.ui.graphics.nativeCanvas
import androidx.compose.ui.input.key.Key
import androidx.compose.ui.input.key.KeyEventType
import androidx.compose.ui.input.key.key
import androidx.compose.ui.input.key.onKeyEvent
import androidx.compose.ui.input.key.type
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.input.pointer.positionChanged
import androidx.compose.ui.layout.onSizeChanged
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalLayoutDirection
import androidx.compose.ui.platform.LocalSoftwareKeyboardController
import androidx.compose.ui.semantics.CustomAccessibilityAction
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.customActions
import androidx.compose.ui.semantics.paneTitle
import androidx.compose.ui.semantics.role
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.IntSize
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.toSize
import androidx.core.graphics.withSave
import com.welape.markio.design.Glyph
import com.welape.markio.design.Look
import com.welape.markio.design.Motion
import com.welape.markio.design.Use
import com.welape.markio.design.behindGlass
import com.welape.markio.design.look
import com.welape.markio.design.rememberBackdrop
import com.welape.markio.drawing.DiagramDrawing
import com.welape.markio.drawing.Diagrams
import com.welape.markio.drawing.MathDrawing
import com.welape.markio.shell.Action
import com.welape.markio.shell.GlassButtons
import kotlin.math.max
import kotlin.math.min
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.collectLatest
import kotlinx.coroutines.launch

/** 放大看的一样东西。长度是 dp，左上角是原点。 */
internal interface Exhibit {
    /** 读屏念的。 */
    val label: String
    val width: Float
    val height: Float

    /** [draw] 画出来的，一 dp 有几个像素，再放大就糊了。照笔画画的，多大都清楚。 */
    fun detail(look: Look): Float = Float.MAX_VALUE
    fun draw(canvas: Canvas, look: Look)

    /** 另画一份清楚的，只画 [part] 这一块，一 dp [scale] 个像素。画不了的是空的。 */
    suspend fun piece(part: RectF, scale: Float, look: Look): Piece? = null

    class Piece(val image: Bitmap, val part: RectF)
}

/** `fine` 是一 dp 几个像素，公式是照像素排的。 */
internal class FormulaExhibit(private val drawing: MathDrawing, private val fine: Float) : Exhibit {
    override val label get() = "公式"
    override val width = drawing.width / fine
    override val height = drawing.height / fine
    override fun draw(canvas: Canvas, look: Look) = drawing.draw(canvas, 0f, drawing.ascent / fine, 1 / fine, look.argb(Use.Ink))
}

internal class DiagramExhibit(private val drawing: DiagramDrawing, private val diagrams: Diagrams) : Exhibit {
    override val label get() = "图表"
    override val width get() = drawing.width
    override val height get() = drawing.height
    override fun detail(look: Look) = (drawing.image(look.isDark)?.width ?: 0) / width
    override fun draw(canvas: Canvas, look: Look) { drawing.image(look.isDark)?.let { canvas.drawBitmap(it, null, RectF(0f, 0f, width, height), SMOOTH) } }
    override suspend fun piece(part: RectF, scale: Float, look: Look) = diagrams.piece(drawing, look.isDark, part, scale)?.let { Exhibit.Piece(it, part) }
}

/** `read` 去取原来的文件，图太大、平常缩着解开的才用得着。 */
internal class PictureExhibit(private val sight: Pictures.Sight, name: String, private val read: suspend () -> ByteArray?) : Exhibit {
    private val sample = (sight as? Pictures.Sight.Photo)?.sample ?: 1
    override val label = "图片 $name".trim()
    override val width get() = sight.width * sample
    override val height get() = sight.height * sample
    override fun detail(look: Look) = if (sample > 1) (sight as Pictures.Sight.Photo).image.width / width else Float.MAX_VALUE
    private var bytes: ByteArray? = null

    override fun draw(canvas: Canvas, look: Look) = when (sight) {
        is Pictures.Sight.Photo -> canvas.drawBitmap(sight.image, null, RectF(0f, 0f, width, height), SMOOTH)
        is Pictures.Sight.Ink -> canvas.withSave { sight.drawing.draw(this, look) }
    }

    override suspend fun piece(part: RectF, scale: Float, look: Look): Exhibit.Piece? {
        val data = bytes ?: read()?.also { bytes = it } ?: return null
        val own = Pictures.PIXELS
        val (image, area) = Pictures.piece(data, RectF(part.left * own, part.top * own, part.right * own, part.bottom * own), own / scale) ?: return null
        return Exhibit.Piece(image, RectF(area.left / own, area.top / own, area.right / own, area.bottom / own))
    }
}

private val SMOOTH = Paint(Paint.FILTER_BITMAP_FLAG)

/** 这一行上画着的，放大看的是哪一样。没什么可放大的是空的：没缩小过的公式已经够大了，点一下是要改它，`isAsked` 是从菜单里明说要看。 */
internal fun Editor.exhibit(look: LineLook, isAsked: Boolean = false): Exhibit? {
    look.picture?.let { picture ->
        val sight = pictures.sight(picture.target) ?: return null
        return PictureExhibit(sight, picture.label) { model.library.locate(picture.target, doc)?.let { model.library.read(it, card.place) } }
    }
    val figure = look.figure ?: return null
    return when (val sight = figure.sight) {
        is Figure.Sight.Diagram -> DiagramExhibit(sight.drawing, model.diagrams)
        is Figure.Sight.Formula -> if (figure.scale < 1 || isAsked) FormulaExhibit(sight.drawing, page.density) else null
        Figure.Sight.Waiting -> null
    }
}

/** 放大到几倍、挪到了哪里。[width]、[height] 是照原样摆有多大，长度都是像素。 */
@Stable
private class Stand(private val width: Float, private val height: Float) {
    private var whole by mutableStateOf(Rect.Zero)

    /** 整张看的时候摆在哪里：让开上下的栏。 */
    private var room = Rect.Zero
    var zoom by mutableFloatStateOf(0f); private set
    var corner by mutableStateOf(Offset.Zero); private set

    /** 正好整张看得见是几倍，小的不放大。 */
    private val fit get() = min(1f, min(room.width / width, room.height / height))
    val isWhole get() = zoom <= fit * 1.01f

    /** 点两下放到多大：放不下的照原样，至少大两倍半。 */
    val large get() = max(1f, fit * 2.5f)

    /** 露着的是图上的哪一块。 */
    val seen: Rect get() = if (zoom == 0f) Rect.Zero else Rect((whole.topLeft - corner) / zoom, whole.size / zoom).intersect(Rect(0f, 0f, width, height))

    /** 屏幕转了、分屏拖宽了，正中间的还在正中间。 */
    fun place(whole: Size, room: Rect) {
        val (wasWhole, middle) = (zoom == 0f || isWhole) to (this.room.center - corner) / max(zoom, 0.001f)
        this.whole = Rect(Offset.Zero, whole)
        this.room = room
        if (room.width <= 0 || room.height <= 0) return
        zoom = if (wasWhole) fit else zoom.coerceIn(fit, most)
        corner = settled(room.center - middle * zoom)
    }

    /** 放到 [to] 倍，[at] 底下的那一点不动，再挪 [shift]。 */
    fun turn(to: Float, at: Offset, shift: Offset = Offset.Zero) {
        if (zoom == 0f) return
        val point = (at - corner) / zoom
        zoom = to.coerceIn(fit, most)
        corner = settled(at + shift - point * zoom)
    }

    fun step(by: Float) = turn(zoom * by, room.center)
    private val most get() = max(4f, fit * 8)

    /** 放得下的摆在正中，放不下的不许拖出边去。 */
    private fun settled(corner: Offset): Offset {
        fun along(size: Float, from: Float, to: Float, at: Float) = if (size <= to - from) (from + to - size) / 2 else at.coerceIn(to - size, from)
        return Offset(along(width * zoom, room.left, room.right, corner.x), along(height * zoom, room.top, room.bottom, corner.y))
    }
}

/** 放大看：两指放大，拖着看，点两下放大、再点两下回来。停下来以后，露着的那一块重画一份清楚的。 */
@Composable
internal fun Closeup(exhibit: Exhibit, room: PaddingValues) {
    val now = look
    val density = LocalDensity.current
    val way = LocalLayoutDirection.current
    val scope = rememberCoroutineScope()
    val stand = remember(exhibit, density.density) { Stand(exhibit.width * density.density, exhibit.height * density.density) }
    var size by remember { mutableStateOf(IntSize.Zero) }
    var piece by remember(exhibit, now) { mutableStateOf<Exhibit.Piece?>(null) }
    var turning by remember { mutableStateOf<Job?>(null) }
    LaunchedEffect(stand, size, room) {
        with(density) {
            stand.place(size.toSize(), Rect(room.calculateLeftPadding(way).toPx(), room.calculateTopPadding().toPx(), size.width - room.calculateRightPadding(way).toPx(), size.height - room.calculateBottomPadding().toPx()).deflate(16.dp.toPx()))
        }
    }
    LaunchedEffect(stand, now) {
        snapshotFlow { stand.seen to stand.zoom }.collectLatest { (seen, zoom) ->
            val scale = zoom * density.density
            if (seen.isEmpty || scale <= exhibit.detail(now) * 1.05f) return@collectLatest Unit.also { piece = null }
            delay(150)
            piece = exhibit.piece(RectF(seen.left / density.density, seen.top / density.density, seen.right / density.density, seen.bottom / density.density), scale, now) ?: piece
        }
    }
    Box(
        Modifier.fillMaxSize().onSizeChanged { size = it }
            .semantics {
                contentDescription = exhibit.label
                role = Role.Image
                customActions = listOf(CustomAccessibilityAction("放大") { stand.step(2f); true }, CustomAccessibilityAction("缩小") { stand.step(0.5f); true })
            }
            .pointerInput(stand) {
                detectTapGestures(onDoubleTap = { at ->
                    turning = scope.launch { Motion.animateFloat(stand.zoom, if (stand.isWhole) stand.large else 0f, Motion.QUICK_MS) { zoom -> stand.turn(zoom, at) } }
                })
            }
            .pointerInput(stand) {
                awaitEachGesture {
                    awaitFirstDown(requireUnconsumed = false)
                    turning?.cancel()
                    do {
                        val event = awaitPointerEvent()
                        if (event.changes.size > 1 || !stand.isWhole) {
                            val at = event.calculateCentroid(useCurrent = false)
                            if (at != Offset.Unspecified) stand.turn(stand.zoom * event.calculateZoom(), at, event.calculatePan())
                            event.changes.forEach { if (it.positionChanged()) it.consume() }
                        }
                    } while (event.changes.any { it.pressed })
                }
            }
            .drawBehind {
                if (stand.zoom == 0f) return@drawBehind
                drawIntoCanvas {
                    it.nativeCanvas.withSave {
                        translate(stand.corner.x, stand.corner.y)
                        scale(stand.zoom * density.density, stand.zoom * density.density)
                        val fine = piece
                        // 底是透的，糊的那一份要让开，不然叠在一起有重影。
                        withSave { if (fine != null) clipOutRect(fine.part); exhibit.draw(this, now) }
                        if (fine != null) drawBitmap(fine.image, null, fine.part, SMOOTH)
                    }
                }
            },
    )
}

/** 在正文里点开的一张，盖住整个窗口；多张图支持左右方向键切换。收起来，光标、键盘和看到的地方都还是原来那样。 */
@Composable
internal fun CloseupPage(editor: Editor, initialExhibit: Exhibit, initialPlace: Int, close: () -> Unit) {
    val now = look
    val keys = LocalSoftwareKeyboardController.current
    val focus = remember { FocusRequester() }
    val isTyping = WindowInsets.ime.getBottom(LocalDensity.current) > 0
    // 键盘要让开，外接的键盘也不能还往底下的正文里打字。
    val back = remember { editor.stepAway(isTyping) }
    val items = remember(editor, initialExhibit, initialPlace) {
        val all = editor.pictureExhibits()
        if (all.any { it.second == initialPlace }) all else listOf(initialExhibit to initialPlace)
    }
    var index by remember(items) {
        mutableStateOf(items.indexOfFirst { it.second == initialPlace }.coerceAtLeast(0))
    }
    val (exhibit, place) = items.getOrElse(index) { initialExhibit to initialPlace }
    fun step(delta: Int): Boolean {
        val next = index + delta
        if (next !in items.indices) return false
        index = next
        return true
    }
    LaunchedEffect(Unit) { focus.requestFocus(); keys?.hide() }
    val leave = { close(); back() }
    BackHandler(onBack = leave)
    val safe = WindowInsets.safeDrawing.asPaddingValues()
    val way = LocalLayoutDirection.current
    val backdrop = rememberBackdrop()
    Box(
        Modifier.fillMaxSize()
            .background(now[Use.Page])
            .focusRequester(focus)
            .focusable()
            .onKeyEvent { ev ->
                if (ev.type != KeyEventType.KeyDown) false
                else when (ev.key) {
                    Key.DirectionLeft -> step(-1)
                    Key.DirectionRight -> step(1)
                    Key.Escape -> { leave(); true }
                    else -> false
                }
            }
            .semantics { paneTitle = exhibit.label },
    ) {
        Box(Modifier.fillMaxSize().behindGlass(backdrop).background(now[Use.Page])) {
            Closeup(exhibit, PaddingValues(safe.calculateLeftPadding(way), safe.calculateTopPadding() + BAR, safe.calculateRightPadding(way), safe.calculateBottomPadding()))
        }
        Row(Modifier.fillMaxWidth().padding(top = safe.calculateTopPadding()).height(BAR).padding(horizontal = 16.dp), Arrangement.SpaceBetween, Alignment.CenterVertically) {
            GlassButtons(backdrop, Modifier, Action(Glyph.Close, "关上", leave))
            Row(horizontalArrangement = Arrangement.spacedBy(10.dp)) {
                if (items.size > 1) {
                    GlassButtons(
                        backdrop,
                        Modifier,
                        Action(Glyph.Back, "上一张", index > 0) { step(-1) },
                        Action(Glyph.Next, "下一张", index < items.lastIndex) { step(1) },
                    )
                }
                if (!editor.isLocked) GlassButtons(backdrop, Modifier, Action(Glyph.Edit, "改原文") { close(); editor.enter(place) })
            }
        }
    }
}

private val BAR = 62.dp
