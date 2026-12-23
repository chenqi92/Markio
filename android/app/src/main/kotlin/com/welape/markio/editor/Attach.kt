package com.welape.markio.editor

import android.content.ContentResolver
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.net.Uri
import com.welape.markio.library.Trouble
import java.io.ByteArrayOutputStream
import java.time.LocalDateTime
import java.time.format.DateTimeFormatter
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

private val KEPT = mapOf("image/jpeg" to "jpg", "image/png" to "png", "image/gif" to "gif", "image/webp" to "webp")

/** 挑来的、粘贴的、输入法发来的图，放在这一篇旁边的“附件”里。HEIC 别的软件不一定认，换成 JPEG。 */
internal suspend fun Editor.attach(image: Uri, files: ContentResolver) {
    val (bytes, kind) = withContext(Dispatchers.IO) {
        val raw = files.openInputStream(image)?.use { it.readBytes() } ?: throw Trouble(Trouble.Code.Unreadable, "这张图读不出来")
        KEPT[files.getType(image)]?.let { return@withContext raw to it }
        val picture = BitmapFactory.decodeByteArray(raw, 0, raw.size) ?: throw Trouble(Trouble.Code.Unreadable, "这种图片还不认识")
        ByteArrayOutputStream().also { picture.compress(Bitmap.CompressFormat.JPEG, 90, it) }.toByteArray() to "jpg"
    }
    attach(bytes, "图片 ${LocalDateTime.now().format(DateTimeFormatter.ofPattern("yyyy-MM-dd HHmmss"))}.$kind", "附件")
}
