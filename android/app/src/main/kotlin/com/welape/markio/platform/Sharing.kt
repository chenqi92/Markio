package com.welape.markio.platform

import android.content.ClipData
import android.content.Context
import android.content.Intent
import android.net.Uri
import android.webkit.MimeTypeMap
import androidx.core.content.FileProvider
import java.io.File
import java.util.UUID
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

/** 要给别的应用看的，抄一份放在缓存里借出去。一天前借的顺手清掉。 */
internal fun Context.shareRoom(): File {
    val all = cacheDir.resolve("share")
    val old = System.currentTimeMillis() - 86_400_000
    all.listFiles()?.forEach { if (it.lastModified() < old) it.deleteRecursively() }
    return all.resolve(UUID.randomUUID().toString()).apply { mkdirs() }
}

internal suspend fun Context.lend(name: String, data: ByteArray): Uri = withContext(Dispatchers.IO) { lent(shareRoom().resolve(name).apply { writeBytes(data) }) }
internal fun Context.lent(file: File): Uri = FileProvider.getUriForFile(this, "$packageName.share", file)

/** 名字看不出是什么的，说成什么都行，让人自己挑应用。 */
internal fun mimeOf(name: String) = MimeTypeMap.getSingleton().getMimeTypeFromExtension(name.substringAfterLast('.', "").lowercase()) ?: "*/*"

internal fun toView(uri: Uri, name: String): Intent =
    Intent.createChooser(Intent(Intent.ACTION_VIEW).setDataAndType(uri, mimeOf(name)).addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION), null)

internal fun toSend(uri: Uri, name: String): Intent = Intent.createChooser(
    Intent(Intent.ACTION_SEND).setType(mimeOf(name)).putExtra(Intent.EXTRA_STREAM, uri).putExtra(Intent.EXTRA_SUBJECT, name)
        // 选应用的那一页也要看得到是什么。
        .apply { clipData = ClipData.newRawUri(null, uri) }.addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION), null,
).addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
