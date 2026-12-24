package com.welape.markio.platform

import android.content.ContentResolver
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Process
import android.provider.DocumentsContract
import android.provider.DocumentsContract.Document
import android.provider.OpenableColumns
import android.system.ErrnoException
import android.system.Os
import com.welape.markio.library.LoneFile
import com.welape.markio.library.Tree
import com.welape.markio.library.Trouble
import com.welape.markio.library.Trouble.Code
import java.io.FileNotFoundException
import java.io.FileOutputStream
import java.io.IOException
import java.time.Instant

/** 用户单独打开的一个文件：文件管理器里点的、别的应用交过来的、用系统选择器挑的。 */
class PickedFile(private val context: Context, private val uri: Uri) : LoneFile {
    private val resolver = context.contentResolver

    /** 交过来的人给没给写的权限，那边自己说不说能写。说不清的先当能写，写不进去会留底稿。 */
    override fun isWritable(): Boolean = guard {
        val isGiven = context.checkUriPermission(uri, Process.myPid(), Process.myUid(), Intent.FLAG_GRANT_WRITE_URI_PERMISSION) == PackageManager.PERMISSION_GRANTED
        isGiven && if (!isDocument) true else resolver.query(uri, arrayOf(Document.COLUMN_FLAGS), null, null)?.use { it.moveToFirst() && it.getInt(0) and Document.FLAG_SUPPORTS_WRITE != 0 } ?: false
    }

    private val isDocument get() = DocumentsContract.isTreeUri(uri) || uri.pathSegments.firstOrNull() == "document"

    override fun look(): Tree.Entry? = guard {
        // 别的应用交过来的，多半只说得出名字和大小。
        val isDocument = isDocument
        val columns = if (isDocument) arrayOf(OpenableColumns.DISPLAY_NAME, OpenableColumns.SIZE, Document.COLUMN_LAST_MODIFIED, Document.COLUMN_MIME_TYPE) else arrayOf(OpenableColumns.DISPLAY_NAME, OpenableColumns.SIZE)
        try {
            resolver.query(uri, columns, null, null)
        } catch (_: FileNotFoundException) {
            null
        }?.use { row ->
            if (!row.moveToFirst() || isDocument && row.getString(3) == Document.MIME_TYPE_DIR) return@guard null
            val name = row.getString(0)?.substringAfterLast('/') ?: uri.lastPathSegment?.substringAfterLast('/')
            val size = if (row.isNull(1)) 0 else row.getLong(1)
            val modified = if (!isDocument || row.isNull(2)) 0 else row.getLong(2)
            Tree.Entry(name.orEmpty().ifEmpty { "文件" }, false, size, Instant.ofEpochMilli(modified), if (modified > 0) "$size-$modified" else "")
        }
    }

    override fun read(): ByteArray = guard { resolver.openInputStream(uri)?.use { it.readBytes() } ?: throw IOException("打不开") }
    override fun replace(data: ByteArray) = guard { resolver.pour(uri, data) }

    private fun <T> guard(work: () -> T): T = plainly("这个文件", "，要重新打开一次", work)
}

/** 换掉整个文件的内容。 */
internal fun ContentResolver.pour(uri: Uri, data: ByteArray) {
    // 一定要先截断：只说“写”的话，新的比旧的短，后面会剩一截旧的。
    val file = try {
        openFileDescriptor(uri, "rwt")
    } catch (_: FileNotFoundException) {
        openFileDescriptor(uri, "wt")
    } catch (_: IllegalArgumentException) {
        openFileDescriptor(uri, "wt")
    } catch (_: UnsupportedOperationException) {
        openFileDescriptor(uri, "wt")
    } ?: throw IOException("打不开")
    file.use {
        val out = FileOutputStream(it.fileDescriptor)
        out.write(data)
        try {
            Os.fsync(it.fileDescriptor)
        } catch (_: ErrnoException) {
            // 网盘给的是一根管子，没有盘可落。
        }
        if (it.canDetectErrors()) it.checkError()
    }
}

/** 系统的错误换成能给人看的一句。`remedy` 是没有权限时该怎么办。 */
internal fun <T> plainly(what: String, remedy: String, work: () -> T): T {
    try {
        return work()
    } catch (error: Trouble) {
        throw error
    } catch (error: SecurityException) {
        throw Trouble(Code.NoPermission, "没有权限动$what$remedy", error)
    } catch (error: IOException) {
        val isFull = error.message.orEmpty().contains("ENOSPC")
        throw Trouble(Code.Other, if (isFull) "没有空间了，${what}没存进去" else "${what}没弄成", error)
    } catch (error: RuntimeException) {
        // 别家的程序出什么错都有可能，不能让它带倒自己。
        throw Trouble(Code.Other, "${what}没弄成", error)
    }
}
