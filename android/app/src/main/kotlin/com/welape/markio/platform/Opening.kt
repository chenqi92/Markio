package com.welape.markio.platform

import android.content.ContentResolver
import android.content.Context
import android.content.Intent
import android.net.Uri
import android.provider.DocumentsContract
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContract
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.snapshotFlow
import androidx.compose.ui.platform.LocalContext
import com.welape.markio.docs.exportBookEpubToUri
import com.welape.markio.docs.exportDocx
import com.welape.markio.docs.exportSingleEpub
import com.welape.markio.editor.Editor
import com.welape.markio.editor.Exporter
import com.welape.markio.editor.PdfExporter
import com.welape.markio.editor.export
import com.welape.markio.editor.exportDirectPdf
import com.welape.markio.library.Trouble
import com.welape.markio.model.AppModel
import com.welape.markio.model.AppModel.Remedy
import com.welape.markio.text.TextCodec
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.withContext

private const val BOTH = Intent.FLAG_GRANT_READ_URI_PERMISSION or Intent.FLAG_GRANT_WRITE_URI_PERMISSION

/** 别的应用让打开的那一个。从最近任务里翻出来的旧请求不算，那时的权限早没了。 */
fun Intent.toOpen(): Uri? = data?.takeIf {
    (action == Intent.ACTION_VIEW || action == Intent.ACTION_EDIT) && it.scheme == ContentResolver.SCHEME_CONTENT && flags and Intent.FLAG_ACTIVITY_LAUNCHED_FROM_HISTORY == 0
}

/** 给的权限能长久留着的先收下，重启以后还打得开。不给写的只收读的，都不给就只有这一次。 */
fun ContentResolver.keep(uri: Uri) {
    for (flags in intArrayOf(BOTH, Intent.FLAG_GRANT_READ_URI_PERMISSION)) try {
        return takePersistableUriPermission(uri, flags)
    } catch (_: SecurityException) {
        // 换一种再要。
    }
}

/** 最近打开里已经没有的，权限还给系统。能留着的有数。 */
fun ContentResolver.tidy(model: AppModel) {
    val kept = model.files.recents.mapNotNullTo(HashSet()) { one -> one.path.takeIf { one.place == null } }
    for (one in persistedUriPermissions.toList()) if (!DocumentsContract.isTreeUri(one.uri) && "${one.uri}" !in kept) giveUp("${one.uri}")
}

/** 打开系统给的一个文件。它在哪个来源里，就是那里的那一篇。`isVisit` 是别的应用交过来的，退出去还回到那边。 */
fun AppModel.open(uri: Uri, resolver: ContentResolver, isVisit: Boolean = false) = finish {
    resolver.keep(uri)
    snapshotFlow { isLoaded }.first { it }
    val opened = try {
        library.openFile("$uri")
    } catch (trouble: Trouble) {
        if (trouble.code == Trouble.Code.NoPermission) return@finish askAgain(trouble, "$uri") else throw trouble
    }
    note(opened.card)
    show(opened.card.id)
    visitor = if (isVisit) opened.card.id else null
    files.loadRecents()
}

/** 权限没了的：过期了、那边收回去了。再挑一次就好。 */
fun AppModel.askAgain(trouble: Trouble, address: String) = complain(trouble.message, Remedy("重新选一次") { picking = address })

/** 挑一个文件打开。界面上要用系统选择器的几件事都挂在最外面。 */
@Composable
fun Picking(model: AppModel) {
    val context = LocalContext.current
    val opener = rememberLauncherForActivityResult(OpenNear) { uri -> uri?.let { model.open(it, context.contentResolver) } }
    LaunchedEffect(model.picking) {
        val near = model.picking ?: return@LaunchedEffect
        model.picking = null
        opener.launch(near.takeIf { it.isNotEmpty() }?.let(Uri::parse))
    }
    val folder = rememberFolderPicker { tree, name -> model.run { model.library.addFolder(tree, name) } }
    LaunchedEffect(model.isPickingFolder) { if (model.isPickingFolder) { model.isPickingFolder = false; folder() } }
    val saver = rememberLauncherForActivityResult(SaveNear) { uri -> uri?.let { model.saveAs(it, context) } }
    LaunchedEffect(model.savingAs) {
        val name = model.savingAs ?: return@LaunchedEffect
        model.savingAs = null
        saver.launch(name)
    }
    val pages = rememberLauncherForActivityResult(SaveNear) { uri -> uri?.let { model.export(it, context) } }
    LaunchedEffect(model.exporting) {
        val editor = model.exporting?.let(model.keeping::find) as? Editor
        model.exporting = null
        if (editor != null) pages.launch(Exporter.name(editor))
    }
    val pdfs = rememberLauncherForActivityResult(SaveNear) { uri -> uri?.let { model.exportDirectPdf(it, context) } }
    LaunchedEffect(model.exportingPdf) {
        val editor = model.exportingPdf?.let(model.keeping::find) as? Editor
        model.exportingPdf = null
        if (editor != null) pdfs.launch(PdfExporter.name(editor))
    }
    val docxs = rememberLauncherForActivityResult(SaveNear) { uri -> uri?.let { model.exportDocx(it, context) } }
    LaunchedEffect(model.exportingDocx) {
        val editor = model.exportingDocx?.let(model.keeping::find) as? Editor
        model.exportingDocx = null
        if (editor != null) docxs.launch(PdfExporter.name(editor).removeSuffix(".pdf") + ".docx")
    }
    val epubs = rememberLauncherForActivityResult(SaveNear) { uri -> uri?.let { model.exportSingleEpub(it, context) } }
    LaunchedEffect(model.exportingEpub) {
        val editor = model.exportingEpub?.let(model.keeping::find) as? Editor
        model.exportingEpub = null
        if (editor != null) epubs.launch(PdfExporter.name(editor).removeSuffix(".pdf") + ".epub")
    }
    var pendingBookForEpub by androidx.compose.runtime.remember { androidx.compose.runtime.mutableStateOf<com.welape.markio.model.Book?>(null) }
    val bookEpubs = rememberLauncherForActivityResult(SaveNear) { uri ->
        val b = pendingBookForEpub
        pendingBookForEpub = null
        if (uri != null && b != null) model.exportBookEpubToUri(b, uri, context)
    }
    LaunchedEffect(model.exportingBookEpub) {
        val b = model.exportingBookEpub ?: return@LaunchedEffect
        model.exportingBookEpub = null
        pendingBookForEpub = b
        bookEpubs.launch("${b.name}.epub")
    }
    // 上次留着、现在用不上的权限还回去。
    LaunchedEffect(model.isLoaded) { if (model.isLoaded) { model.files.loadRecents(); context.contentResolver.tidy(model) } }
}

/** 从原来那个文件的旁边挑起。 */
private object OpenNear : ActivityResultContract<Uri?, Uri?>() {
    override fun createIntent(context: Context, input: Uri?): Intent = Intent(Intent.ACTION_OPEN_DOCUMENT).addCategory(Intent.CATEGORY_OPENABLE).setType("*/*")
        .addFlags(BOTH or Intent.FLAG_GRANT_PERSISTABLE_URI_PERMISSION).apply { if (input != null) putExtra(DocumentsContract.EXTRA_INITIAL_URI, input) }

    override fun parseResult(resultCode: Int, intent: Intent?): Uri? = intent?.data
}

/** 名字和类型对得上，系统才不会在后面再加一个扩展名。 */
private object SaveNear : ActivityResultContract<String, Uri?>() {
    override fun createIntent(context: Context, input: String): Intent =
        ActivityResultContracts.CreateDocument(mimeOf(input).takeIf { it != "*/*" } ?: "application/octet-stream").createIntent(context, input)

    override fun parseResult(resultCode: Int, intent: Intent?): Uri? = intent?.data
}

/** 照现在的样子写到人挑的新地方，再打开它。原来的那一个不动。 */
fun AppModel.saveAs(uri: Uri, context: Context) = finish {
    val editor = doc?.let(keeping::find) as? Editor ?: return@finish
    val data = editor.written()
    val resolver = context.contentResolver
    withContext(Dispatchers.IO) { plainly("这个文件", "，要重新挑一次") { resolver.pour(uri, data) } }
    // 挑的也许就是正开着的哪一个，让它跟上。
    library.lookAgain()
    open(uri, resolver)
}

/** 现在的字，照原来的编码和换行。原来的编码存不下的，用 UTF-8。 */
private fun Editor.written(): ByteArray = try {
    TextCodec.encode(coding.unify(draft.text), coding.encoding)
} catch (_: TextCodec.Failure) {
    TextCodec.encode(draft.text, TextCodec.Encoding.UTF8)
}
