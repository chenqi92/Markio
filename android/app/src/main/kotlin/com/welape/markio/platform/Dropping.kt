package com.welape.markio.platform

import android.app.Activity
import android.content.ClipDescription
import android.content.ContentResolver
import android.net.Uri
import android.provider.OpenableColumns
import android.view.DragEvent
import androidx.activity.compose.LocalActivity
import androidx.compose.foundation.draganddrop.dragAndDropTarget
import androidx.compose.runtime.Composable
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.ui.Modifier
import androidx.compose.ui.draganddrop.DragAndDropEvent
import androidx.compose.ui.draganddrop.DragAndDropTarget
import androidx.compose.ui.draganddrop.toAndroidDragEvent
import androidx.compose.ui.geometry.Offset
import com.welape.markio.library.Trouble
import com.welape.markio.model.AppModel
import com.welape.markio.model.Where
import java.io.ByteArrayOutputStream
import java.io.IOException
import kotlin.math.min
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

/** 从别的应用拿来的一个文件。 */
internal class Dropped(val name: String, val data: ByteArray)

/** 拖着的也许是文件。只有字的分不出是一段话还是一个 `.txt`，放下来才知道，先都收。 */
internal fun ClipDescription.mayHoldFiles() = (0 until mimeTypeCount).any { getMimeType(it) != ClipDescription.MIMETYPE_TEXT_HTML && getMimeType(it) != ClipDescription.MIMETYPE_TEXT_INTENT }

internal val DragEvent.files: List<Uri> get() = clipData?.let { clip -> (0 until clip.itemCount).mapNotNull { clip.getItemAt(it).uri } }.orEmpty()

/** 放下来的那几个。权限只在放下的这一下给，读完就还回去。 */
internal suspend fun Activity.use(event: Grant, each: suspend (Dropped) -> Unit) = try {
    for (uri in event.files) each(contentResolver.receive(uri))
} finally {
    event.permissions?.release()
}

/** 要在系统叫放下的那一下当场拿。 */
internal class Grant(activity: Activity, event: DragEvent) {
    val permissions = activity.requestDragAndDropPermissions(event)
    val files = event.files
}

/** 读一个文件，太大的不收：整个都在内存里。 */
internal suspend fun ContentResolver.receive(uri: Uri): Dropped = withContext(Dispatchers.IO) {
    val name = try {
        query(uri, arrayOf(OpenableColumns.DISPLAY_NAME), null, null, null)?.use { if (it.moveToFirst()) it.getString(0) else null }
    } catch (_: RuntimeException) {
        // 有的应用给的地址问不出名字，还是能读。
        null
    } ?: uri.lastPathSegment?.substringAfterLast('/') ?: "文件"
    val most = min(100L shl 20, Runtime.getRuntime().maxMemory() / 4)
    try {
        val out = ByteArrayOutputStream()
        val part = ByteArray(1 shl 16)
        openInputStream(uri)?.use { from ->
            while (true) {
                val count = from.read(part)
                if (count < 0) break
                out.write(part, 0, count)
                if (out.size() > most) throw Trouble(Trouble.Code.TooLarge, "“$name”太大了")
            }
        } ?: throw IOException()
        Dropped(name, out.toByteArray())
    } catch (error: Exception) {
        if (error !is IOException && error !is SecurityException) throw error
        throw Trouble(Trouble.Code.Unreadable, "“$name”读不出来")
    }
}

/** 从别的应用拖文件进来，抄一份放进 [into] 说的那个文件夹。`over` 是正拖到哪里，空的是拖走了。 */
@Composable
internal fun Modifier.takesFiles(model: AppModel, over: (Offset?) -> Unit = {}, into: (Offset) -> Where?): Modifier {
    val activity = LocalActivity.current
    val (nowOver, nowInto) = rememberUpdatedState(over) to rememberUpdatedState(into)
    val target = remember(activity) {
        object : DragAndDropTarget {
            private val DragAndDropEvent.place get() = toAndroidDragEvent().let { Offset(it.x, it.y) }
            override fun onMoved(event: DragAndDropEvent) = nowOver.value(event.place)
            override fun onExited(event: DragAndDropEvent) = nowOver.value(null)
            override fun onEnded(event: DragAndDropEvent) = nowOver.value(null)
            override fun onDrop(event: DragAndDropEvent): Boolean {
                val own = nowInto.value(event.place)
                val drop = event.toAndroidDragEvent()
                if (own == null || activity == null || drop.files.isEmpty()) return false
                model.takeIn(activity, Grant(activity, drop), own)
                return true
            }
        }
    }
    return dragAndDropTarget({ it.toAndroidDragEvent().clipDescription?.mayHoldFiles() == true }, target)
}

/** 抄进这个文件夹，重名的往后编号，做完让人看得见。 */
internal fun AppModel.takeIn(activity: Activity, grant: Grant, folder: Where) = act {
    var last: Where? = null
    try {
        activity.use(grant) { last = Where(folder.place, library.attach(it.data, it.name, folder.path, folder.place)) }
    } finally {
        // 有一个没放成，前面放好的照样要看得见。
        refresh()
        last?.let(::reveal)
    }
}
