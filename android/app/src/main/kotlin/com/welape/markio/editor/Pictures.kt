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
import com.welape.markio.library.Fetched
import com.welape.markio.library.Library
import com.welape.markio.library.Trouble
import java.io.ByteArrayInputStream
import java.io.IOException
import java.util.UUID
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
class Pictures(
    private val library: Library,
    private val card: DocCard,
    private val scope: CoroutineScope,
    private val allowedDomains: () -> Set<String> = { emptySet() },
    private val density: () -> Float,
) {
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
        data class Sized(val widthDp: Float, val heightDp: Float) : Slot
        data object Missing : Slot
        data class Later(val path: String) : Slot
        data class RemoteGate(val host: String) : Slot
        class Ready(val sight: Sight, val arrivedAtMs: Long) : Slot
    }

    private class Fetching(var got: Fetched, val id: UUID, val job: Job)

    private val slots = HashMap<String, Slot>()
    private val fetching = HashMap<String, Fetching>()
    private val fading = HashMap<String, Job>()
    private val approvedRemotes = HashSet<String>()
    private val jobs = ArrayList<Job>()

    /** 要了的图都取来了，或者知道取不到。 */
    suspend fun settle() = jobs.toList().joinAll()

    /** 图来了（或读出了头部尺寸），用到它的几行要重新排。 */
    var onArrive: (String) -> Unit = {}

    /** 0.18 秒淡入期间只刷新画布，不重排。 */
    var onFadeTick: () -> Unit = {}

    fun sight(target: String): Sight? = (slots[target] as? Slot.Ready)?.sight

    fun alpha(target: String, nowMs: Long = android.os.SystemClock.uptimeMillis()): Float {
        val ready = slots[target] as? Slot.Ready ?: return 0f
        val dur = if (com.welape.markio.design.Motion.isReduced) com.welape.markio.design.Motion.FADE_MS else com.welape.markio.design.Motion.IMAGE_MS
        if (dur <= 0) return 1f
        val elapsed = nowMs - ready.arrivedAtMs
        if (elapsed >= dur) return 1f
        return (elapsed.toFloat() / dur).coerceIn(0f, 1f)
    }

    fun later(target: String): String? = (slots[target] as? Slot.Later)?.path

    private fun percent(target: String): Int? {
        val got = fetching[target]?.got ?: return null
        val all = got.all?.takeIf { it > 0L } ?: return 0
        return ((got.done * 100L) / all).toInt().coerceIn(0, 99)
    }

    /** 别处取来了一个附件，用到它的重新看。 */
    fun came(path: String) {
        val matched = slots.entries.mapNotNull { (key, slot) ->
            if (slot is Slot.Later && slot.path == path && key !in fetching) key else null
        }
        for (target in matched) load(target)
    }

    /** 一行里放得下多大就多大（若写法里指定了 `|300` 宽度则按该上限缩放）。原图比上限窄的不放大。 */
    fun picture(target: String, width: Float, requestedWidthPx: Float? = null): LineLook.Picture {
        val cap = if (requestedWidthPx != null && requestedWidthPx > 0f) min(width, requestedWidthPx) else width
        return when (val slot = slots[target]) {
            is Slot.Ready -> {
                val scale = if (requestedWidthPx != null && requestedWidthPx > 0f) {
                    cap / max(1f, slot.sight.width)
                } else {
                    min(density(), cap / max(1f, slot.sight.width))
                }
                LineLook.Picture(target, width = round(slot.sight.width * scale), height = round(slot.sight.height * scale), isInk = slot.sight is Sight.Ink)
            }
            is Slot.Sized -> {
                val scale = if (requestedWidthPx != null && requestedWidthPx > 0f) {
                    cap / max(1f, slot.widthDp)
                } else {
                    min(density(), cap / max(1f, slot.widthDp))
                }
                LineLook.Picture(target, width = round(slot.widthDp * scale), height = round(slot.heightDp * scale))
            }
            is Slot.Later -> {
                val name = slot.path.substringAfterLast('/')
                LineLook.Picture(target, width = width, height = round(LOW * density()), isLater = true, laterName = name, percent = percent(target))
            }
            is Slot.RemoteGate -> {
                val label = if (target in fetching) "正在加载 ${slot.host}…" else "点一下加载外链图片（${slot.host}）"
                LineLook.Picture(target, width = width, height = round(LOW * density()), isLater = true, laterName = label, percent = percent(target))
            }
            Slot.Missing -> LineLook.Picture(target)
            Slot.Loading, null -> {
                if (slot == null) load(target)
                LineLook.Picture(target, width = cap, height = round(cap / 2))
            }
        }
    }

    fun allowAndReloadDomain(host: String) {
        val clean = host.lowercase()
        val matching = slots.entries.mapNotNull { (k, v) -> if (v is Slot.RemoteGate && v.host == clean) k else null }
        for (target in matching) load(target)
    }

    /** 文件在别处换过了，下次用到时重新取。 */
    fun forget() {
        for (job in fading.values) job.cancel()
        fading.clear()
        slots.entries.removeAll { (key, value) -> value != Slot.Loading && value !is Slot.Sized && key !in fetching }
    }

    /** 点开了才取的（未下载附件或外链图片门禁），现在就取，再点一次就不取了。 */
    fun toggleFetch(target: String, onTrouble: (String) -> Unit) {
        fetching[target]?.let { running ->
            running.job.cancel()
            return
        }
        if (slots[target] is Slot.RemoteGate) {
            approvedRemotes += target
            val id = UUID.randomUUID()
            val job = scope.launch(Dispatchers.Main) {
                val next = try {
                    fetchRemoteSlot(target)
                } catch (_: CancellationException) {
                    Slot.RemoteGate(remoteHost(target) ?: "外链")
                } catch (err: Exception) {
                    onTrouble(err.message ?: "外链图片没取下来")
                    Slot.RemoteGate(remoteHost(target) ?: "外链")
                }
                if (fetching[target]?.id == id) fetching.remove(target)
                install(next, target)
            }
            fetching[target] = Fetching(Fetched(0L, null), id, job)
            onArrive(target)
            return
        }
        val path = later(target) ?: return
        val id = UUID.randomUUID()
        val job = scope.launch(Dispatchers.Main) {
            try {
                library.fetch(path, card.place) { got ->
                    scope.launch(Dispatchers.Main) {
                        if (fetching[target]?.id == id) {
                            fetching[target]?.got = got
                            onArrive(target)
                        }
                    }
                }
            } catch (_: CancellationException) {
            } catch (trouble: Trouble) {
                if (trouble.code != Trouble.Code.Cancelled) onTrouble(trouble.message)
            } catch (err: Exception) {
                onTrouble(err.message ?: "没取下来")
            }
            if (fetching[target]?.id == id) {
                fetching.remove(target)
            }
            install(findSlot(target), target)
        }
        fetching[target] = Fetching(Fetched(0L, null), id, job)
        onArrive(target)
    }

    private fun load(target: String) {
        slots[target] = Slot.Loading
        jobs.removeAll { it.isCompleted }
        // 正在排版时来要的，就算当场取得到，也等这一遍排完再说。
        jobs += scope.launch(Dispatchers.Main) {
            install(findSlot(target), target)
        }
    }

    private fun install(slot: Slot, target: String) {
        slots[target] = slot
        onArrive(target)
        if (slot !is Slot.Ready) return
        fading.remove(target)?.cancel()
        val dur = if (com.welape.markio.design.Motion.isReduced) com.welape.markio.design.Motion.FADE_MS else com.welape.markio.design.Motion.IMAGE_MS
        fading[target] = scope.launch(Dispatchers.Main) {
            val end = android.os.SystemClock.uptimeMillis() + dur
            while (android.os.SystemClock.uptimeMillis() < end) {
                kotlinx.coroutines.delay(16)
                onFadeTick()
            }
            onFadeTick()
            fading.remove(target)
        }
    }

    private fun remoteHost(target: String): String? =
        runCatching { java.net.URI(target).host?.lowercase() }.getOrNull()?.takeIf { it.isNotEmpty() }

    private suspend fun fetchRemoteSlot(target: String): Slot {
        val bytes = withContext(Dispatchers.IO) {
            val conn = (java.net.URI(target).toURL().openConnection() as java.net.HttpURLConnection).apply {
                connectTimeout = 10_000
                readTimeout = 15_000
                instanceFollowRedirects = true
            }
            try {
                if (conn.responseCode !in 200..299) throw IOException("HTTP ${conn.responseCode}")
                conn.inputStream.use { it.readBytes() }
            } finally {
                conn.disconnect()
            }
        }
        val isSvg = target.substringBefore('?').endsWith(".svg", ignoreCase = true)
        com.welape.markio.library.ImageSize.of(bytes)?.let { (pxW, pxH) ->
            val (dpW, dpH) = naturalDpSize(pxW, pxH, isSvg)
            slots[target] = Slot.Sized(dpW, dpH)
            onArrive(target)
        }
        return read(target.substringBefore('?'), bytes)?.let { Slot.Ready(it, android.os.SystemClock.uptimeMillis()) } ?: Slot.Missing
    }

    private suspend fun findSlot(target: String): Slot {
        // 站外的图默认不去取（保护隐私）；点过一次或该域名已放行才去取。
        if ("://" in target) {
            if (!target.startsWith("https://", true) && !target.startsWith("http://", true)) return Slot.Missing
            val host = remoteHost(target) ?: return Slot.Missing
            if (target !in approvedRemotes && host !in allowedDomains()) {
                return Slot.RemoteGate(host)
            }
            return runCatching { fetchRemoteSlot(target) }.getOrElse { Slot.Missing }
        }
        val path = try {
            library.locate(target, card.id)
        } catch (stop: CancellationException) {
            throw stop
        } catch (_: Exception) {
            null
        } ?: return Slot.Missing
        return try {
            val bytes = library.read(path, card.place)
            val isSvg = path.endsWith(".svg", ignoreCase = true)
            // 先按图片头部占准最终高度，解码完成时文字零跳动。
            com.welape.markio.library.ImageSize.of(bytes)?.let { (pxW, pxH) ->
                val (dpW, dpH) = naturalDpSize(pxW, pxH, isSvg)
                slots[target] = Slot.Sized(dpW, dpH)
                onArrive(target)
            }
            read(path, bytes)?.let { Slot.Ready(it, android.os.SystemClock.uptimeMillis()) } ?: Slot.Missing
        } catch (stop: CancellationException) {
            throw stop
        } catch (trouble: Trouble) {
            if (trouble.code == Trouble.Code.Away) Slot.Later(path) else Slot.Missing
        } catch (_: Exception) {
            Slot.Missing
        }
    }

    private fun naturalDpSize(pxW: Int, pxH: Int, isSvg: Boolean): Pair<Float, Float> {
        if (isSvg) return pxW.toFloat() to pxH.toFloat()
        var sample = 1
        while (max(pxW, pxH) / (sample * 2) >= MOST) sample *= 2
        return ((pxW / sample) / PIXELS) to ((pxH / sample) / PIXELS)
    }

    companion object {
        private const val MOST = 2400
        private const val LOW = 64f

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
