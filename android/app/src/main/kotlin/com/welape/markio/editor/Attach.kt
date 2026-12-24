package com.welape.markio.editor

import android.content.ContentResolver
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.net.Uri
import com.welape.markio.platform.Dropped
import com.welape.markio.platform.mimeOf
import com.welape.markio.platform.receive
import java.io.ByteArrayOutputStream
import java.time.LocalDateTime
import java.time.format.DateTimeFormatter
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

private val KEPT = mapOf("image/jpeg" to "jpg", "image/png" to "png", "image/gif" to "gif", "image/webp" to "webp")

/** 挑来的、粘贴的、输入法发来的、拖进来的，放在这一篇旁边的“附件”里。HEIC 别的软件不一定认，换成 JPEG；不是图的写成一个链接。 */
internal suspend fun Editor.attach(uri: Uri, files: ContentResolver) {
    val got = files.receive(uri)
    val (bytes, kind) = keptPicture(got, files.getType(uri) ?: mimeOf(got.name)) ?: return Unit.also { attach(got.data, got.name, "附件", isPicture = false) }
    attach(bytes, pictureName(kind), "附件")
}

/** 收进来的图照什么时候来的起名字，`kind` 是扩展名。 */
internal fun pictureName(kind: String) = "图片 ${LocalDateTime.now().format(DateTimeFormatter.ofPattern("yyyy-MM-dd HHmmss"))}.$kind"

/** 是图就给出要存的样子和扩展名。不是图、这台设备认不出的是空的。 */
internal suspend fun keptPicture(got: Dropped, type: String): Pair<ByteArray, String>? = withContext(Dispatchers.IO) {
    KEPT[type]?.let { return@withContext got.data to it }
    if (!type.startsWith("image/") && type != "*/*") return@withContext null
    val picture = BitmapFactory.decodeByteArray(got.data, 0, got.data.size) ?: return@withContext null
    ByteArrayOutputStream().also { picture.compress(Bitmap.CompressFormat.JPEG, 90, it) }.toByteArray() to "jpg"
}
