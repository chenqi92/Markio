package com.welape.markio.platform

import android.content.ContentResolver
import android.content.Intent
import android.net.Uri
import android.provider.DocumentsContract
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.runtime.Composable
import androidx.compose.ui.platform.LocalContext

/** 用系统的文件选择器挑一个文件夹，重启以后还能读写。 */
@Composable
fun rememberFolderPicker(picked: (tree: String, name: String) -> Unit): () -> Unit {
    val resolver = LocalContext.current.contentResolver
    val launcher = rememberLauncherForActivityResult(ActivityResultContracts.OpenDocumentTree()) { tree ->
        if (tree != null) {
            resolver.takePersistableUriPermission(tree, Intent.FLAG_GRANT_READ_URI_PERMISSION or Intent.FLAG_GRANT_WRITE_URI_PERMISSION)
            val name = DocumentsContract.getTreeDocumentId(tree).substringAfterLast('/').substringAfterLast(':')
            picked(tree.toString(), name.ifEmpty { "文件夹" })
        }
    }
    return { launcher.launch(null) }
}

/** 不用了的文件夹，权限还给系统。能留着的有数，占满了就挑不了新的。 */
fun ContentResolver.giveUp(tree: String) {
    try {
        releasePersistableUriPermission(Uri.parse(tree), Intent.FLAG_GRANT_READ_URI_PERMISSION or Intent.FLAG_GRANT_WRITE_URI_PERMISSION)
    } catch (_: SecurityException) {
        // 本来就没有了。
    }
}
