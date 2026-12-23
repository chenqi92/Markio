package com.welape.markio.platform

import android.database.Cursor
import android.database.MatrixCursor
import android.os.Bundle
import android.os.CancellationSignal
import android.os.ParcelFileDescriptor
import android.provider.DocumentsContract
import android.provider.DocumentsContract.Document
import android.provider.DocumentsProvider
import java.io.File
import java.io.FileNotFoundException

/** 假的系统文件服务，脾气照手机自己的那个学：重名就加编号，编号就是路径。 */
class FakeDocuments : DocumentsProvider() {
    companion object {
        lateinit var root: File
        var canMove = true
        /** 前几次只给一半，说还在取。 */
        var loading = 0
        var isRefused = false
    }

    override fun onCreate() = true
    override fun queryRoots(projection: Array<String>?): Cursor = MatrixCursor(arrayOf("root_id"))
    private fun file(id: String) = root.resolve(id.substringAfter(':'))
    private fun id(file: File) = "primary:" + file.relativeTo(root).path

    private fun MatrixCursor.add(file: File) {
        val mime = if (file.isDirectory) Document.MIME_TYPE_DIR else "text/plain"
        addRow(arrayOf(id(file), file.name, mime, file.length(), file.lastModified(), if (canMove) Document.FLAG_SUPPORTS_MOVE else 0))
    }

    override fun queryDocument(id: String, projection: Array<String>): Cursor {
        val file = file(id)
        if (!file.exists()) throw FileNotFoundException(id)
        return MatrixCursor(projection).apply { add(file) }
    }

    override fun queryChildDocuments(id: String, projection: Array<String>, order: String?): Cursor {
        if (isRefused) throw SecurityException("收回了")
        val files = file(id).listFiles() ?: throw FileNotFoundException(id)
        val isPartial = loading-- > 0
        return object : MatrixCursor(projection) {
            override fun getExtras() = Bundle().apply { putBoolean(DocumentsContract.EXTRA_LOADING, isPartial) }
        }.apply { files.take(if (isPartial) files.size / 2 else files.size).forEach { add(it) } }
    }

    override fun openDocument(id: String, mode: String, signal: CancellationSignal?): ParcelFileDescriptor = ParcelFileDescriptor.open(file(id), ParcelFileDescriptor.parseMode(mode))
    override fun isChildDocument(parent: String, child: String) = child.startsWith(parent)

    private fun free(folder: File, name: String): File {
        val taken = folder.list()!!.map { it.lowercase() }
        if (name.lowercase() !in taken) return folder.resolve(name)
        return generateSequence(1) { it + 1 }.map { folder.resolve("${name.substringBeforeLast('.')} ($it).${name.substringAfterLast('.')}") }.first { !it.exists() }
    }

    override fun createDocument(parent: String, mime: String, name: String): String {
        val file = free(file(parent), name)
        if (mime == Document.MIME_TYPE_DIR) file.mkdir() else file.createNewFile()
        return id(file)
    }

    override fun renameDocument(id: String, name: String): String {
        val to = free(file(id).parentFile!!, name)
        if (!file(id).renameTo(to)) throw FileNotFoundException(id)
        return id(to)
    }

    override fun moveDocument(id: String, from: String, to: String): String {
        val goal = file(to).resolve(file(id).name)
        if (goal.exists() || !file(id).renameTo(goal)) throw IllegalStateException("挪不了")
        return id(goal)
    }

    override fun deleteDocument(id: String) { if (!file(id).deleteRecursively()) throw FileNotFoundException(id) }
}
