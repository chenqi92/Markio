package com.welape.markio.editor

import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.graphics.Matrix
import com.welape.markio.ink.InkDrawing
import com.welape.markio.ink.InkFile
import com.welape.markio.library.DocCard
import com.welape.markio.library.Library
import java.io.ByteArrayInputStream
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
class Pictures(private val library: Library, private val card: DocCard, private val scope: CoroutineScope, private val density: Float) {
    /** 取来了是什么样子。大小是像素。 */
    sealed interface Sight {
        val width: Float
        val height: Float

        class Photo(val image: Bitmap, density: Float) : Sight {
            // 照片按两倍屏算，和别处看到的一样大。
            override val width = image.width / 2f * density
            override val height = image.height / 2f * density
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
            val own = slot.sight.width * if (slot.sight is Sight.Ink) density else 1f
            val scale = min(1f, width / max(1f, own)) * own / slot.sight.width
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
            withContext(Dispatchers.Default) {
                if (path.endsWith(".svg", ignoreCase = true)) InkFile.parse(bytes)?.let(Sight::Ink) else decode(bytes)?.let { Sight.Photo(it, density) }
            }
        } catch (stop: CancellationException) {
            throw stop
        } catch (_: Exception) {
            null
        }
    }

    companion object {
        private const val MOST = 2400

        /** 照片缩到屏幕用得上的大小再解码，几千万像素的原图不整张放进内存。 */
        private fun decode(bytes: ByteArray): Bitmap? {
            val options = BitmapFactory.Options().apply { inJustDecodeBounds = true }
            BitmapFactory.decodeByteArray(bytes, 0, bytes.size, options)
            var sample = 1
            while (max(options.outWidth, options.outHeight) / (sample * 2) >= MOST) sample *= 2
            options.inJustDecodeBounds = false
            options.inSampleSize = sample
            val image = BitmapFactory.decodeByteArray(bytes, 0, bytes.size, options) ?: return null
            val turn = turn(bytes)
            if (turn.isIdentity) return image
            return Bitmap.createBitmap(image, 0, 0, image.width, image.height, turn, true)
        }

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
