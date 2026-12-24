package com.welape.markio.editor

import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.graphics.BitmapRegionDecoder
import android.graphics.Matrix
import android.graphics.Rect
import android.graphics.RectF
import com.welape.markio.ink.InkDrawing
import com.welape.markio.ink.InkFile
import com.welape.markio.library.DocCard
import com.welape.markio.library.Library
import java.io.ByteArrayInputStream
import java.io.IOException
import kotlin.coroutines.cancellation.CancellationException
import kotlin.math.max
import kotlin.math.min
import kotlin.math.round
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.joinAll
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

/** 一篇文档里用到的图。先占好地方，取来了再画上去。只在主线程上用。 */
class Pictures(private val library: Library, private val card: DocCard, private val scope: CoroutineScope, private val density: () -> Float) {
    /** 取来了是什么样子。大小是 dp：折叠屏内外两块屏的像素密度可以不一样。 */
    sealed interface Sight {
        val width: Float
        val height: Float

        /** `sample` 是解开时几个像素并成了一个。 */
        class Photo(val image: Bitmap, val sample: Int = 1) : Sight {
            // 照片按两倍屏算，和别处看到的一样大。
            override val width = image.width / PIXELS
            override val height = image.height / PIXELS
        }

        class Ink(file: InkFile) : Sight {
            override val width = file.width
            override val height = file.height - file.top
            val drawing = InkDrawing(file)
        }
    }

    private sealed interface Slot {
        data object Loading : Slot
        data object Missing : Slot
        class Ready(val sight: Sight) : Slot
    }

    private val slots = HashMap<String, Slot>()
    private val jobs = ArrayList<Job>()

    /** 要了的图都取来了，或者知道取不到。 */
    suspend fun settle() = jobs.toList().joinAll()

    /** 图来了，用到它的几行要重新排。 */
    var onArrive: (String) -> Unit = {}

    fun sight(target: String): Sight? = (slots[target] as? Slot.Ready)?.sight

    /** 一行里放得下多大就多大。原图比一行窄的不放大。 */
    fun picture(target: String, width: Float): LineLook.Picture = when (val slot = slots[target]) {
        is Slot.Ready -> {
            val scale = min(density(), width / max(1f, slot.sight.width))
            LineLook.Picture(target, width = round(slot.sight.width * scale), height = round(slot.sight.height * scale), isInk = slot.sight is Sight.Ink)
        }
        Slot.Missing -> LineLook.Picture(target)
        Slot.Loading, null -> {
            if (slot == null) load(target)
            LineLook.Picture(target, width = width, height = round(width / 2))
        }
    }

    /** 文件在别处换过了，下次用到时重新取。 */
    fun forget() {
        slots.values.removeAll { it != Slot.Loading }
    }

    private fun load(target: String) {
        slots[target] = Slot.Loading
        jobs.removeAll { it.isCompleted }
        // 正在排版时来要的，就算当场取得到，也等这一遍排完再说。
        jobs += scope.launch(Dispatchers.Main) {
            slots[target] = find(target)?.let(Slot::Ready) ?: Slot.Missing
            onArrive(target)
        }
    }

    private suspend fun find(target: String): Sight? {
        // 站外的图不去取：打开一篇文档不该让别人的网站知道。
        if ("://" in target) return null
        return try {
            val path = library.locate(target, card.id) ?: return null
            val bytes = library.read(path, card.place)
            read(path, bytes)
        } catch (stop: CancellationException) {
            throw stop
        } catch (_: Exception) {
            null
        }
    }

    companion object {
        private const val MOST = 2400

        /** 照片一 dp 占原图几个像素。 */
        const val PIXELS = 2f

        /** 认不出来的是空的。 */
        suspend fun read(path: String, bytes: ByteArray): Sight? = withContext(Dispatchers.Default) {
            if (path.endsWith(".svg", ignoreCase = true)) InkFile.parse(bytes)?.let(Sight::Ink) else decode(bytes)
        }

        /** 大图只解开 [part] 这一块，和真正解开的是哪一块。都照摆正以后的原图算，`most` 是最多几个像素并成一个。这种格式不能只解一块的是空的。 */
        suspend fun piece(bytes: ByteArray, part: RectF, most: Float): Pair<Bitmap, RectF>? = withContext(Dispatchers.Default) {
            val whole = try {
                @Suppress("DEPRECATION") BitmapRegionDecoder.newInstance(bytes, 0, bytes.size, false)
            } catch (_: IOException) {
                null
            } ?: return@withContext null
            try {
                val turn = turn(bytes)
                val box = RectF(0f, 0f, whole.width.toFloat(), whole.height.toFloat()).also(turn::mapRect)
                // 从原来躺着的，到摆正以后的。
                val upright = Matrix(turn).apply { postTranslate(-box.left, -box.top) }
                val own = RectF(part).also { Matrix().apply { upright.invert(this) }.mapRect(it) }
                val area = Rect().also(own::roundOut)
                if (!area.intersect(0, 0, whole.width, whole.height)) return@withContext null
                val options = BitmapFactory.Options().apply { inSampleSize = sample(most) }
                val image = whole.decodeRegion(area, options) ?: return@withContext null
                turned(image, turn) to RectF(area).also(upright::mapRect)
            } finally {
                whole.recycle()
            }
        }

        private fun sample(most: Float): Int {
            var sample = 1
            while (sample * 2 <= most) sample *= 2
            return sample
        }

        /** 照片缩到屏幕用得上的大小再解码，几千万像素的原图不整张放进内存。 */
        private fun decode(bytes: ByteArray): Sight.Photo? {
            val options = BitmapFactory.Options().apply { inJustDecodeBounds = true }
            BitmapFactory.decodeByteArray(bytes, 0, bytes.size, options)
            var sample = 1
            while (max(options.outWidth, options.outHeight) / (sample * 2) >= MOST) sample *= 2
            options.inJustDecodeBounds = false
            options.inSampleSize = sample
            val image = BitmapFactory.decodeByteArray(bytes, 0, bytes.size, options) ?: return null
            return Sight.Photo(turned(image, turn(bytes)), sample)
        }

        private fun turned(image: Bitmap, turn: Matrix) = if (turn.isIdentity) image else Bitmap.createBitmap(image, 0, 0, image.width, image.height, turn, true)

        /** 手机竖着拍的照片，横竖记在文件里，不在像素里。 */
        private fun turn(bytes: ByteArray): Matrix {
            val how = android.media.ExifInterface(ByteArrayInputStream(bytes)).getAttributeInt(android.media.ExifInterface.TAG_ORIENTATION, 1)
            val turn = Matrix()
            if (how == 2 || how == 4 || how == 5 || how == 7) turn.postScale(-1f, 1f)
            when (how) {
                3, 4 -> turn.postRotate(180f)
                6, 7 -> turn.postRotate(90f)
                5, 8 -> turn.postRotate(270f)
            }
            return turn
        }
    }
}
