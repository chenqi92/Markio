package com.welape.markio.docs

import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
import android.content.Intent
import android.net.Uri
import android.provider.DocumentsContract
import android.webkit.WebView
import android.webkit.WebViewClient
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.gestures.detectDragGestures
import androidx.compose.foundation.gestures.detectTapGestures
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.CircleShape
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Button
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.DropdownMenu
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.SegmentedButton
import androidx.compose.material3.SegmentedButtonDefaults
import androidx.compose.material3.SingleChoiceSegmentedButtonRow
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.unit.dp
import androidx.compose.ui.viewinterop.AndroidView
import com.welape.markio.design.Glyph
import com.welape.markio.design.Hairline
import com.welape.markio.design.Icon
import com.welape.markio.design.Motion
import com.welape.markio.design.SectionTitle
import com.welape.markio.design.Use
import com.welape.markio.design.Voice
import com.welape.markio.design.Words
import com.welape.markio.design.digits
import com.welape.markio.design.look
import com.welape.markio.design.style
import com.welape.markio.editor.Editor
import com.welape.markio.library.ArchiveEntry
import com.welape.markio.library.ArchiveLimits
import com.welape.markio.library.BookSortMode
import com.welape.markio.library.ChapterOrder
import com.welape.markio.library.ClipExtraction
import com.welape.markio.library.DocID
import com.welape.markio.library.DocxExporter
import com.welape.markio.library.DuplicateClipDecision
import com.welape.markio.library.EpubChapterInput
import com.welape.markio.library.EpubExporter
import com.welape.markio.library.FeedEngine
import com.welape.markio.library.FeedItem
import com.welape.markio.library.FeedStore
import com.welape.markio.library.FeedSubscription
import com.welape.markio.library.GraphBookColor
import com.welape.markio.library.GraphNode
import com.welape.markio.library.GraphSnapshot
import com.welape.markio.library.ImageBedPicGoConfig
import com.welape.markio.library.ImageBedS3Config
import com.welape.markio.library.ImageBedVerifyDiagnostic
import com.welape.markio.library.ImportCrypto
import com.welape.markio.library.ImportLedger
import com.welape.markio.library.ImportNames
import com.welape.markio.library.ImportOutcome
import com.welape.markio.library.ImportPlan
import com.welape.markio.library.ImportSourceKind
import com.welape.markio.library.NoteGraph
import com.welape.markio.library.NoteImporter
import com.welape.markio.library.NotePublisher
import com.welape.markio.library.Place
import com.welape.markio.library.PlaceID
import com.welape.markio.library.StaticSiteExporter
import com.welape.markio.library.StaticSitePreflight
import com.welape.markio.library.Trouble
import com.welape.markio.library.WebCharset
import com.welape.markio.library.WebClipper
import com.welape.markio.model.AppModel
import com.welape.markio.model.Book
import com.welape.markio.model.Where
import com.welape.markio.model.editor
import com.welape.markio.platform.lend
import com.welape.markio.platform.pour
import com.welape.markio.platform.toSend
import com.welape.markio.shell.Choice
import com.welape.markio.text.CopyFormat
import com.welape.markio.text.PublishTreeWriter
import com.welape.markio.text.Secrets
import com.welape.markio.text.WeChatRenderedArticle
import com.welape.markio.text.WeChatTheme
import com.welape.markio.text.analyze
import java.io.File
import java.nio.charset.StandardCharsets
import java.security.MessageDigest
import java.time.Instant
import java.time.LocalDate
import java.util.concurrent.atomic.AtomicBoolean
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

// MARK: - 共享范围与撤销票据

sealed interface SiteExportScope {
    data class OfPlace(val place: PlaceID) : SiteExportScope
    data class OfBook(val book: Book) : SiteExportScope
}

sealed interface GraphScope {
    data class Neighborhood(val docId: DocID) : GraphScope
    data object Full : GraphScope
}

data class ImportUndoTicket(
    val place: PlaceID,
    val createdPaths: List<String>,
    val summary: String,
    val reportPath: String?,
)

// MARK: - 1. 导入向导与底部撤销条

val ImportSourceKind.displayTitle: String
    get() = when (this) {
        ImportSourceKind.AUTO -> "自动识别"
        ImportSourceKind.FOLDER -> "文件夹 / 单文件"
        ImportSourceKind.BEAR -> "Bear / TextBundle"
        ImportSourceKind.OBSIDIAN -> "Obsidian"
        ImportSourceKind.DOCX -> "Word (.docx / 飞书 / 腾讯 / WPS)"
        ImportSourceKind.LAKEBOOK -> "语雀 (.lakebook)"
        ImportSourceKind.NOTION -> "Notion"
        ImportSourceKind.ENEX -> "Evernote (.enex)"
        ImportSourceKind.SIYUAN -> "思源笔记 (.sy.zip)"
        ImportSourceKind.FLOMO -> "flomo"
        ImportSourceKind.WEREAD -> "微信读书"
        ImportSourceKind.LOGSEQ -> "Logseq"
        ImportSourceKind.ROAM -> "Roam Research"
    }

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun ImportWizardSheet(model: AppModel, close: () -> Unit) {
    val context = LocalContext.current
    var selectedPlace by remember { mutableStateOf(model.room?.place ?: model.writable.firstOrNull()?.id) }
    var targetFolder by remember { mutableStateOf("导入") }
    var pickedName by remember { mutableStateOf("") }
    var pickedBytes by remember { mutableStateOf<ByteArray?>(null) }
    var pickedEntries by remember { mutableStateOf<List<ArchiveEntry>?>(null) }
    var enexPassphrase by remember { mutableStateOf("") }
    var includeBearTrashed by remember { mutableStateOf(false) }
    var plan by remember { mutableStateOf<ImportPlan?>(null) }
    var previewError by remember { mutableStateOf<String?>(null) }
    var isRunning by remember { mutableStateOf(false) }
    val cancelFlag = remember { AtomicBoolean(false) }
    var outcome by remember { mutableStateOf<ImportOutcome?>(null) }

    fun rebuildPreview(name: String, raw: ByteArray?, entries: List<ArchiveEntry>?) {
        model.scope.launch {
            previewError = null
            outcome = null
            try {
                val built = withContext(Dispatchers.Default) {
                    NoteImporter.preview(
                        NoteImporter.Input(
                            kind = ImportSourceKind.AUTO,
                            targetFolder = targetFolder.trim().trim('/'),
                            fileName = name,
                            rawData = raw,
                            entries = entries,
                            enexPassphrase = enexPassphrase.ifEmpty { null },
                            includeBearTrashed = includeBearTrashed,
                        ),
                    )
                }
                plan = built
            } catch (e: Throwable) {
                plan = null
                previewError = e.message ?: "无法读取导入包"
            }
        }
    }

    val fileLauncher = rememberLauncherForActivityResult(ActivityResultContracts.OpenDocument()) { uri ->
        if (uri == null) return@rememberLauncherForActivityResult
        model.scope.launch {
            val loaded = withContext(Dispatchers.IO) {
                val fileName = queryDisplayName(context, uri) ?: "import.zip"
                val bytes = context.contentResolver.openInputStream(uri)?.use { it.readBytes() } ?: ByteArray(0)
                fileName to bytes
            }
            pickedName = loaded.first
            pickedBytes = loaded.second
            pickedEntries = null
            rebuildPreview(loaded.first, loaded.second, null)
        }
    }

    val treeLauncher = rememberLauncherForActivityResult(ActivityResultContracts.OpenDocumentTree()) { treeUri ->
        if (treeUri == null) return@rememberLauncherForActivityResult
        model.scope.launch {
            try {
                val entries = withContext(Dispatchers.IO) { readSafDirectoryEntries(context, treeUri) }
                pickedName = treeUri.lastPathSegment?.substringAfterLast(':') ?: "文件夹"
                pickedBytes = null
                pickedEntries = entries
                rebuildPreview(pickedName, null, entries)
            } catch (e: Throwable) {
                previewError = e.message ?: "无法读取所选文件夹"
            }
        }
    }

    ModalBottomSheet(close, sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true), containerColor = look[Use.Page]) {
        Column(Modifier.verticalScroll(rememberScrollState()).padding(horizontal = 20.dp).padding(bottom = 24.dp), verticalArrangement = Arrangement.spacedBy(12.dp)) {
            SectionTitle("导入笔记")

            if (model.writable.size > 1) {
                var placeMenuOpen by remember { mutableStateOf(false) }
                Box {
                    Row(
                        Modifier.fillMaxWidth().clip(RoundedCornerShape(8.dp)).border(1.dp, look[Use.Line], RoundedCornerShape(8.dp))
                            .clickable { placeMenuOpen = true }.padding(12.dp),
                        Arrangement.SpaceBetween, Alignment.CenterVertically,
                    ) {
                        Words("放到来源", style(Voice.Ui, 14f, use = Use.Ink2))
                        Words(model.writable.firstOrNull { it.id == selectedPlace }?.name.orEmpty(), style(Voice.Ui, 14.5f, 600))
                    }
                    DropdownMenu(placeMenuOpen, { placeMenuOpen = false }) {
                        for (p in model.writable) Choice(p.name) { selectedPlace = p.id; placeMenuOpen = false }
                    }
                }
            }

            OutlinedTextField(
                value = targetFolder,
                onValueChange = { targetFolder = it },
                modifier = Modifier.fillMaxWidth(),
                singleLine = true,
                label = { Text("目标文件夹（留空放根目录）") },
            )

            Row(Modifier.fillMaxWidth(), Arrangement.spacedBy(10.dp)) {
                Button({ fileLauncher.launch(arrayOf("*/*")) }, Modifier.weight(1f), enabled = !isRunning) { Text("选文件 / 压缩包") }
                Button({ treeLauncher.launch(null) }, Modifier.weight(1f), enabled = !isRunning) { Text("选文件夹") }
            }

            if (pickedName.isNotEmpty()) {
                Words("已选：$pickedName", style(Voice.Ui, 13.5f, use = Use.Ink2))
            }

            if (pickedName.lowercase().endsWith(".enex")) {
                OutlinedTextField(
                    value = enexPassphrase,
                    onValueChange = {
                        enexPassphrase = it
                        rebuildPreview(pickedName, pickedBytes, pickedEntries)
                    },
                    modifier = Modifier.fillMaxWidth(),
                    singleLine = true,
                    visualTransformation = PasswordVisualTransformation(),
                    label = { Text("加密片段口令（选填）") },
                )
            }

            if (pickedName.lowercase().endsWith(".bear2bk") || pickedName.lowercase().endsWith(".zip")) {
                Row(Modifier.fillMaxWidth(), Arrangement.SpaceBetween, Alignment.CenterVertically) {
                    Words("包含废纸篓条目", style(Voice.Ui, 14.5f))
                    Switch(includeBearTrashed, {
                        includeBearTrashed = it
                        rebuildPreview(pickedName, pickedBytes, pickedEntries)
                    })
                }
            }

            previewError?.let { Words(it, style(Voice.Ui, 13.5f, use = Use.Bad)) }

            plan?.let { p ->
                val rejected = p.rejectedReason
                if (rejected != null) {
                    Words(rejected, style(Voice.Ui, 14f, use = Use.Need))
                } else {
                    Column(
                        Modifier.fillMaxWidth().clip(RoundedCornerShape(10.dp)).background(look[Use.Sunk]).padding(14.dp),
                        verticalArrangement = Arrangement.spacedBy(6.dp),
                    ) {
                        Words("识别格式：${p.kind.displayTitle}", style(Voice.Ui, 14f, 600))
                        Words("笔记 ${p.docsCount} 篇 · 附件 ${p.attachmentsCount} 个", digits(13.5f, Use.Ink2))
                        p.detectedOpml?.let { opml ->
                            TextButton({
                                val subs = runCatching { FeedEngine.parseOpml(opml) }.getOrDefault(emptyList())
                                if (subs.isNotEmpty()) {
                                    subs.forEach(model.feedStore::addSubscription)
                                    model.syncFeedState()
                                    model.refreshDueFeeds(force = true)
                                    close()
                                    if (model.isDesk) model.side.showFeeds() else model.showFeedsSheet = true
                                }
                            }) {
                                Text("这是订阅清单（OPML），加进订阅")
                            }
                        }
                        if (p.warnings.isNotEmpty()) {
                            Hairline(Modifier.padding(vertical = 4.dp))
                            Words("带不过来 ${p.warnings.size} 处（将记入《导入记录.md》）：", style(Voice.Ui, 13f, 600, Use.Need))
                            for (w in p.warnings.take(12)) {
                                Words("· ${w.docTitle}：${w.detail}", style(Voice.Ui, 12.5f, use = Use.Ink2), lines = 2)
                            }
                        }
                    }
                }
            }

            outcome?.let { res ->
                Column(
                    Modifier.fillMaxWidth().clip(RoundedCornerShape(10.dp)).background(look[Use.Sunk]).padding(14.dp),
                    verticalArrangement = Arrangement.spacedBy(4.dp),
                ) {
                    Words("新写 ${res.writtenCount} 篇 · 更新 ${res.updatedCount} 篇 · 未变跳过 ${res.skippedUnchangedCount} 篇", digits(13.5f))
                    if (res.conflictBesideCount > 0) Words("两边都改过、另存 ${res.conflictBesideCount} 篇", digits(13f, Use.Need))
                    res.stoppedError?.let { Words(it, style(Voice.Ui, 13f, use = Use.Bad)) }
                    val rep = res.reportPath
                    val pid = selectedPlace
                    if (rep != null && pid != null) {
                        TextButton({
                            model.act {
                                val id = model.library.id(rep, pid)
                                model.show(id)
                                close()
                            }
                        }) { Text("打开《导入记录》") }
                    }
                }
            }

            Row(Modifier.fillMaxWidth(), Arrangement.End, Alignment.CenterVertically) {
                if (isRunning) {
                    CircularProgressIndicator(Modifier.size(20.dp), look[Use.Accent], 2.dp)
                    Spacer(Modifier.width(12.dp))
                    TextButton({ cancelFlag.set(true) }) { Text("停下") }
                } else if (outcome != null) {
                    Button(close) { Text("完成") }
                } else {
                    TextButton(close) { Text("取消") }
                    Spacer(Modifier.width(8.dp))
                    val readyPlan = plan
                    val pid = selectedPlace
                    Button(
                        onClick = {
                            if (readyPlan == null || pid == null) return@Button
                            isRunning = true
                            cancelFlag.set(false)
                            model.scope.launch {
                                val ledgerFile = model.library.homeDirectory?.resolve("import-ledger.json")
                                val ledger = ImportLedger(ledgerFile)
                                val res = model.attempt {
                                    model.library.executeImport(readyPlan, pid, ledger) { cancelFlag.get() }
                                }
                                if (res != null) {
                                    outcome = res
                                    model.attempt { model.refresh() }
                                    if (res.batchCreatedPaths.isNotEmpty()) {
                                        val summary = if (res.wasCancelled) "已导入 ${res.writtenCount} 篇（中途停下）" else "已导入 ${res.writtenCount} 篇"
                                        model.lastImportUndo = ImportUndoTicket(pid, res.batchCreatedPaths, summary, res.reportPath)
                                    }
                                }
                                isRunning = false
                            }
                        },
                        enabled = readyPlan != null && readyPlan.rejectedReason == null && pid != null && (readyPlan.docsCount > 0 || readyPlan.attachmentsCount > 0),
                    ) { Text("开始导入") }
                }
            }
        }
    }
}

@Composable
fun ImportUndoBanner(model: AppModel, ticket: ImportUndoTicket, modifier: Modifier = Modifier) {
    Row(
        modifier
            .clip(CircleShape)
            .background(look[Use.Raised])
            .border(1.dp, look[Use.Line], CircleShape)
            .padding(horizontal = 16.dp, vertical = 8.dp),
        Arrangement.spacedBy(12.dp),
        Alignment.CenterVertically,
    ) {
        Words(ticket.summary, style(Voice.Ui, 13.5f, 500))
        if (ticket.reportPath != null) {
            TextButton({
                model.act {
                    val id = model.library.id(ticket.reportPath, ticket.place)
                    model.show(id)
                }
            }) { Text("导入记录") }
        }
        TextButton({
            model.lastImportUndo = null
            model.run { model.library.undoImportBatch(ticket.createdPaths, ticket.place) }
        }) { Text("撤销") }
        Box(Modifier.size(24.dp).clickable(role = Role.Button) { model.lastImportUndo = null }, Alignment.Center) {
            Icon(Glyph.Close, use = Use.Ink3, size = 16.dp)
        }
    }
}

// MARK: - 2. 网页剪藏（含系统 WebView“看见了再剪”与重复网址询问）

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun WebClipSheet(model: AppModel, initialUrl: String, close: () -> Unit) {
    var urlText by remember(initialUrl) { mutableStateOf(initialUrl) }
    var selectedPlace by remember { mutableStateOf(model.room?.place ?: model.writable.firstOrNull()?.id) }
    var targetFolder by remember { mutableStateOf("剪藏") }
    var isFetching by remember { mutableStateOf(false) }
    var showLiveWeb by remember { mutableStateOf(false) }
    var blockHint by remember { mutableStateOf<String?>(null) }
    var extracted by remember { mutableStateOf<ClipExtraction?>(null) }
    var duplicateDecision by remember { mutableStateOf<DuplicateClipDecision>(DuplicateClipDecision.None) }

    val cleanUrl = remember(urlText) {
        val t = urlText.trim()
        when {
            t.isEmpty() -> ""
            t.startsWith("http://", ignoreCase = true) || t.startsWith("https://", ignoreCase = true) -> t
            else -> "https://$t"
        }
    }

    suspend fun applyExtraction(raw: ClipExtraction, fallbackTitle: String? = null) {
        val clip = if (raw.title.isEmpty() && !fallbackTitle.isNullOrBlank()) raw.copy(title = fallbackTitle) else raw
        if (clip.isBlocked) {
            blockHint = clip.blockMessage ?: WebClipper.BROWSER_OPEN_MESSAGE
            extracted = clip
            return
        }
        blockHint = null
        extracted = clip
        val pid = selectedPlace
        if (pid != null) {
            duplicateDecision = model.checkDuplicateClip(clip.normalizedUrl, pid)
        }
    }

    ModalBottomSheet(close, sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true), containerColor = look[Use.Page]) {
        if (showLiveWeb && cleanUrl.isNotEmpty()) {
            LiveAndroidWebClipper(
                initialUrl = cleanUrl,
                onCancel = { showLiveWeb = false },
                onCaptured = { pageUrl, pageTitle, outerHtml ->
                    showLiveWeb = false
                    model.scope.launch {
                        applyExtraction(WebClipper.extract(url = pageUrl, providedHtml = outerHtml, baseUrl = pageUrl), pageTitle)
                    }
                },
            )
            return@ModalBottomSheet
        }

        Column(Modifier.verticalScroll(rememberScrollState()).padding(horizontal = 20.dp).padding(bottom = 24.dp), verticalArrangement = Arrangement.spacedBy(12.dp)) {
            SectionTitle("剪藏网页")

            OutlinedTextField(
                value = urlText,
                onValueChange = { urlText = it },
                modifier = Modifier.fillMaxWidth(),
                singleLine = true,
                label = { Text("网页地址 https://...") },
            )

            OutlinedTextField(
                value = targetFolder,
                onValueChange = { targetFolder = it },
                modifier = Modifier.fillMaxWidth(),
                singleLine = true,
                label = { Text("存进文件夹") },
            )

            Row(Modifier.fillMaxWidth(), Arrangement.spacedBy(10.dp)) {
                Button(
                    onClick = {
                        if (cleanUrl.isEmpty()) return@Button
                        isFetching = true
                        blockHint = null
                        extracted = null
                        model.scope.launch {
                            val reply = model.attempt { model.library.fetchPublicWebData(cleanUrl) }
                            if (reply != null) {
                                val (status, headers, body) = reply
                                val clip = withContext(Dispatchers.Default) {
                                    WebClipper.extract(
                                        url = cleanUrl,
                                        status = status,
                                        rawBytes = body,
                                        contentType = headers["content-type"] ?: headers["Content-Type"],
                                        baseUrl = cleanUrl,
                                    )
                                }
                                applyExtraction(clip)
                            }
                            isFetching = false
                        }
                    },
                    enabled = !isFetching && cleanUrl.isNotEmpty(),
                ) { Text("抓取正文") }

                TextButton({ showLiveWeb = true }, enabled = cleanUrl.isNotEmpty()) {
                    Text("打开网页，看见了再剪")
                }
            }

            blockHint?.let { hint ->
                Column(Modifier.fillMaxWidth().clip(RoundedCornerShape(10.dp)).background(look[Use.Sunk]).padding(12.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
                    Words(hint, style(Voice.Ui, 13.5f, use = Use.Need))
                    TextButton({ showLiveWeb = true }) { Text("在应用里打开网页，看见了再剪") }
                }
            }

            val clip = extracted
            if (clip != null && !clip.isBlocked) {
                Column(Modifier.fillMaxWidth().clip(RoundedCornerShape(10.dp)).background(look[Use.Sunk]).padding(14.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
                    Words(clip.title.ifEmpty { "网页剪藏" }, style(Voice.Ui, 15f, 600))
                    if (clip.site.isNotEmpty() || clip.author.isNotEmpty()) {
                        Words(listOf(clip.site, clip.author).filter { it.isNotEmpty() }.joinToString(" · "), style(Voice.Ui, 12.5f, use = Use.Ink2))
                    }
                    Words("图片 ${clip.imageUrls.size} 张", digits(12.5f, Use.Ink3))
                    Words(clip.markdownBody.take(300), style(Voice.Text, 13.5f, use = Use.Ink2), lines = 6)
                }

                val pid = selectedPlace
                if (pid != null) {
                    when (val dup = duplicateDecision) {
                        is DuplicateClipDecision.None -> {
                            Row(Modifier.fillMaxWidth(), Arrangement.End) {
                                Button(
                                    onClick = {
                                        isFetching = true
                                        model.scope.launch {
                                            val docId = model.saveExtractedClip(clip, pid, targetFolder.trim().trim('/'), null)
                                            isFetching = false
                                            if (docId != null) {
                                                model.show(docId)
                                                close()
                                            }
                                        }
                                    },
                                    enabled = !isFetching,
                                ) { Text("收进资料库") }
                            }
                        }
                        is DuplicateClipDecision.CanReplace -> {
                            Words("已经剪过同一网址（${dup.existingPath}）", style(Voice.Ui, 13.5f, 600, Use.Need))
                            Row(Modifier.fillMaxWidth(), Arrangement.spacedBy(10.dp)) {
                                Button({
                                    model.scope.launch {
                                        val docId = model.saveExtractedClip(clip, pid, targetFolder.trim().trim('/'), dup.existingPath)
                                        if (docId != null) { model.show(docId); close() }
                                    }
                                }) { Text("换掉原来那篇") }
                                TextButton({
                                    model.scope.launch {
                                        val docId = model.saveExtractedClip(clip, pid, targetFolder.trim().trim('/'), null)
                                        if (docId != null) { model.show(docId); close() }
                                    }
                                }) { Text("另存一篇") }
                            }
                        }
                        is DuplicateClipDecision.EditedLocallyMustSaveBeside -> {
                            Words("原来那篇（${dup.existingPath}）已改过，不覆盖", style(Voice.Ui, 13.5f, 600, Use.Need))
                            Button({
                                model.scope.launch {
                                    val docId = model.saveExtractedClip(clip, pid, targetFolder.trim().trim('/'), null)
                                    if (docId != null) { model.show(docId); close() }
                                }
                            }) { Text("另存一篇") }
                        }
                    }
                }
            }
        }
    }
}

@Composable
private fun LiveAndroidWebClipper(
    initialUrl: String,
    onCancel: () -> Unit,
    onCaptured: (url: String, title: String, outerHtml: String) -> Unit,
) {
    var webRef by remember { mutableStateOf<WebView?>(null) }
    Column(Modifier.fillMaxWidth().height(540.dp)) {
        Row(Modifier.fillMaxWidth().padding(horizontal = 16.dp, vertical = 8.dp), Arrangement.SpaceBetween, Alignment.CenterVertically) {
            TextButton(onCancel) { Text("返回") }
            Words("看见了再剪", style(Voice.Ui, 15f, 600))
            Button({
                val w = webRef ?: return@Button
                val curUrl = w.url ?: initialUrl
                val curTitle = w.title.orEmpty()
                w.evaluateJavascript("(function(){return document.documentElement?document.documentElement.outerHTML:'';})()") { rawJson ->
                    val html = unquoteJsString(rawJson)
                    if (html.isNotEmpty()) onCaptured(curUrl, curTitle, html)
                }
            }) { Text("剪下这一页") }
        }
        Hairline()
        AndroidView(
            factory = { ctx ->
                WebView(ctx).apply {
                    settings.javaScriptEnabled = true
                    settings.domStorageEnabled = true
                    webViewClient = WebViewClient()
                    loadUrl(initialUrl)
                    webRef = this
                }
            },
            modifier = Modifier.fillMaxSize(),
        )
    }
}

private fun unquoteJsString(raw: String?): String {
    if (raw == null || raw == "null" || raw.length < 2) return ""
    val body = if (raw.startsWith("\"") && raw.endsWith("\"")) raw.substring(1, raw.length - 1) else raw
    val sb = StringBuilder(body.length)
    var i = 0
    while (i < body.length) {
        val c = body[i]
        if (c == '\\' && i + 1 < body.length) {
            when (val n = body[i + 1]) {
                'n' -> { sb.append('\n'); i += 2 }
                'r' -> { sb.append('\r'); i += 2 }
                't' -> { sb.append('\t'); i += 2 }
                '"' -> { sb.append('"'); i += 2 }
                '\\' -> { sb.append('\\'); i += 2 }
                'u' -> {
                    if (i + 5 < body.length) {
                        val code = body.substring(i + 2, i + 6).toIntOrNull(16)
                        if (code != null) { sb.append(code.toChar()); i += 6; continue }
                    }
                    sb.append(c); i++
                }
                else -> { sb.append(n); i += 2 }
            }
        } else {
            sb.append(c)
            i++
        }
    }
    return sb.toString()
}

// MARK: - 3. 订阅（侧栏按需显隐、OPML 进出、点“留下”存成笔记）

@Composable
fun FeedsPane(model: AppModel, modifier: Modifier = Modifier) {
    val context = LocalContext.current
    val _turn = model.feedTurn
    val subs = remember(_turn) { model.feedStore.allSubscriptions }
    var selectedFeedUrl by remember { mutableStateOf<String?>(null) }
    val items = remember(_turn, selectedFeedUrl) { model.feedStore.items(selectedFeedUrl) }
    var readingItem by remember { mutableStateOf<FeedItem?>(null) }
    var showAddDialog by remember { mutableStateOf(false) }
    var feedMenuOpen by remember { mutableStateOf(false) }
    var plusMenuOpen by remember { mutableStateOf(false) }

    val importOpmlLauncher = rememberLauncherForActivityResult(ActivityResultContracts.OpenDocument()) { uri ->
        if (uri == null) return@rememberLauncherForActivityResult
        model.scope.launch {
            val raw = withContext(Dispatchers.IO) { context.contentResolver.openInputStream(uri)?.use { it.readBytes() } } ?: return@launch
            val decoded = WebCharset.decode(raw).first
            val parsed = runCatching { FeedEngine.parseOpml(decoded) }.getOrDefault(emptyList())
            parsed.forEach(model.feedStore::addSubscription)
            model.syncFeedState()
            model.refreshDueFeeds(force = true)
        }
    }

    val exportOpmlLauncher = rememberLauncherForActivityResult(ActivityResultContracts.CreateDocument("text/x-opml")) { uri ->
        if (uri == null) return@rememberLauncherForActivityResult
        val xml = FeedEngine.exportOpml(subscriptions = model.feedStore.allSubscriptions)
        model.scope.launch(Dispatchers.IO) {
            runCatching { context.contentResolver.pour(uri, xml.toByteArray(StandardCharsets.UTF_8)) }
        }
    }

    Column(modifier.fillMaxSize()) {
        Row(Modifier.fillMaxWidth().padding(horizontal = 12.dp, vertical = 6.dp), Arrangement.SpaceBetween, Alignment.CenterVertically) {
            Box {
                Row(Modifier.clickable { feedMenuOpen = true }.padding(4.dp), Arrangement.spacedBy(4.dp), Alignment.CenterVertically) {
                    Words(subs.firstOrNull { it.feedUrl == selectedFeedUrl }?.title ?: "全部订阅", style(Voice.Ui, 14f, 600))
                    Icon(Glyph.Down, use = Use.Ink2, size = 16.dp)
                }
                DropdownMenu(feedMenuOpen, { feedMenuOpen = false }) {
                    Choice("全部订阅") { selectedFeedUrl = null; feedMenuOpen = false }
                    for (s in subs) Choice(if (s.isGone) "${s.title}（已停更）" else s.title) { selectedFeedUrl = s.feedUrl; feedMenuOpen = false }
                    val cur = selectedFeedUrl
                    if (cur != null) {
                        Choice("退订当前源", Glyph.Bin, Use.Bad) {
                            model.feedStore.removeSubscription(cur)
                            selectedFeedUrl = null
                            model.syncFeedState()
                            feedMenuOpen = false
                        }
                    }
                }
            }

            Row(horizontalArrangement = Arrangement.spacedBy(6.dp), verticalAlignment = Alignment.CenterVertically) {
                Box(Modifier.size(32.dp).clickable(role = Role.Button) { model.refreshDueFeeds(force = true) }, Alignment.Center) {
                    Icon(Glyph.Sync, use = Use.Ink2, size = 18.dp)
                }
                Box {
                    Box(Modifier.size(32.dp).clickable(role = Role.Button) { plusMenuOpen = true }, Alignment.Center) {
                        Icon(Glyph.Add, use = Use.Ink2, size = 19.dp)
                    }
                    DropdownMenu(plusMenuOpen, { plusMenuOpen = false }) {
                        Choice("添加订阅…", Glyph.Add) { plusMenuOpen = false; showAddDialog = true }
                        Choice("导入 OPML…", Glyph.OpenFile) { plusMenuOpen = false; importOpmlLauncher.launch(arrayOf("*/*")) }
                        if (subs.isNotEmpty()) {
                            Choice("导出 OPML…", Glyph.Out) { plusMenuOpen = false; exportOpmlLauncher.launch("Markio-订阅.opml") }
                        }
                    }
                }
            }
        }

        Hairline()

        if (items.isEmpty()) {
            Empty(Glyph.Globe, "还没有订阅条目")
        } else {
            LazyColumn(Modifier.fillMaxSize()) {
                items(items, { it.id }) { item ->
                    Column(
                        Modifier.fillMaxWidth()
                            .clickable {
                                model.feedStore.markRead(item.feedUrl, item.id)
                                model.syncFeedState()
                                readingItem = item
                            }
                            .padding(horizontal = 14.dp, vertical = 10.dp),
                        verticalArrangement = Arrangement.spacedBy(4.dp),
                    ) {
                        Row(horizontalArrangement = Arrangement.spacedBy(6.dp), verticalAlignment = Alignment.CenterVertically) {
                            if (!item.isRead) Box(Modifier.size(6.dp).clip(CircleShape).background(look[Use.Accent]))
                            Words(item.title, style(Voice.Ui, 14.5f, if (item.isRead) 420 else 600), lines = 2)
                        }
                        Words(item.publishedAt.toString().take(10), digits(11.5f, Use.Ink3))
                    }
                    Hairline(Modifier.padding(horizontal = 14.dp))
                }
            }
        }
    }

    if (showAddDialog) AddFeedDialog(model) { showAddDialog = false }
    readingItem?.let { item -> FeedReaderSheet(model, item) { readingItem = null } }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun FeedsSheet(model: AppModel, close: () -> Unit) {
    ModalBottomSheet(close, sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true), containerColor = look[Use.Page]) {
        Box(Modifier.fillMaxWidth().height(540.dp)) {
            FeedsPane(model)
        }
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun AddFeedDialog(model: AppModel, close: () -> Unit) {
    var urlInput by remember { mutableStateOf("") }
    var groupInput by remember { mutableStateOf("") }
    var isBusy by remember { mutableStateOf(false) }

    ModalBottomSheet(close, containerColor = look[Use.Page]) {
        Column(Modifier.padding(horizontal = 20.dp).padding(bottom = 24.dp), verticalArrangement = Arrangement.spacedBy(12.dp)) {
            SectionTitle("添加订阅")
            OutlinedTextField(urlInput, { urlInput = it }, Modifier.fillMaxWidth(), singleLine = true, label = { Text("订阅地址或网站首页") })
            OutlinedTextField(groupInput, { groupInput = it }, Modifier.fillMaxWidth(), singleLine = true, label = { Text("分组（选填）") })
            Row(Modifier.fillMaxWidth(), Arrangement.End) {
                TextButton(close) { Text("取消") }
                Spacer(Modifier.width(8.dp))
                Button(
                    onClick = {
                        val raw = urlInput.trim().let { if (it.startsWith("http://") || it.startsWith("https://")) it else "https://$it" }
                        isBusy = true
                        model.scope.launch {
                            val ok = model.subscribeFeedUrl(raw, groupInput.trim())
                            isBusy = false
                            if (ok) close()
                        }
                    },
                    enabled = !isBusy && urlInput.isNotBlank(),
                ) { Text("订阅") }
            }
        }
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun FeedReaderSheet(model: AppModel, item: FeedItem, close: () -> Unit) {
    val context = LocalContext.current
    ModalBottomSheet(close, sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true), containerColor = look[Use.Page]) {
        Column(Modifier.verticalScroll(rememberScrollState()).padding(horizontal = 20.dp).padding(bottom = 24.dp), verticalArrangement = Arrangement.spacedBy(12.dp)) {
            Row(Modifier.fillMaxWidth(), Arrangement.SpaceBetween, Alignment.CenterVertically) {
                if (item.url.isNotEmpty()) {
                    TextButton({
                        runCatching { context.startActivity(Intent(Intent.ACTION_VIEW, Uri.parse(item.url))) }
                    }) { Text("原网页") }
                } else Spacer(Modifier.width(1.dp))

                Button(
                    onClick = {
                        val pid = model.room?.place ?: model.writable.firstOrNull()?.id ?: return@Button
                        val kept = model.feedStore.renderNoteMarkdownForKeeping(item, LocalDate.now().toString())
                        val stem = kept.first.removeSuffix(".md")
                        model.act {
                            val card = model.library.create(pid, "剪藏", stem, kept.second)
                            model.refresh()
                            model.show(card.id)
                            close()
                        }
                    },
                    enabled = model.writable.isNotEmpty(),
                ) { Text("留下") }
            }
            Words(item.title, style(Voice.Heading, 20f, 650, Use.Heading), lines = 4)
            Hairline()
            Words(item.markdown, style(Voice.Text, 15.5f, leading = 1.65f), lines = 400)
        }
    }
}

// MARK: - 4. 发布预览（公众号四套浅色样式、超 300 KB 自动防 Binder 溢出、服务端草稿箱、多平台与图床）

private enum class AndroidPublishChannel(val label: String) {
    WeChat("公众号"),
    Zhihu("知乎"),
    Juejin("掘金/CSDN"),
    Xiaohongshu("小红书"),
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun PublishSheet(model: AppModel, docId: DocID, close: () -> Unit) {
    val context = LocalContext.current
    var channel by remember { mutableStateOf(AndroidPublishChannel.WeChat) }
    var theme by remember { mutableStateOf(WeChatTheme.WARM_MAGAZINE) }
    var title by remember { mutableStateOf("") }
    var markdown by remember { mutableStateOf("") }
    var localImages by remember { mutableStateOf<Map<String, ByteArray>>(emptyMap()) }
    var uploadedUrls by remember { mutableStateOf<Map<String, String>>(emptyMap()) }
    var serverPlace by remember { mutableStateOf<PlaceID?>(null) }
    var savedMediaId by remember { mutableStateOf<String?>(null) }
    var feedback by remember { mutableStateOf<String?>(null) }
    var showBedConfig by remember { mutableStateOf(false) }

    val prefs = remember { context.getSharedPreferences("markio_imagebed", Context.MODE_PRIVATE) }
    var bedKind by remember { mutableStateOf(prefs.getString("kind", "none") ?: "none") }

    LaunchedEffect(docId) {
        val opened = model.attempt { model.library.open(docId, isQuiet = true) } ?: return@LaunchedEffect
        title = opened.card.name
        val clean = Secrets.strip(opened.text)
        markdown = clean
        val imgs = HashMap<String, ByteArray>()
        for (link in analyze(clean).links) {
            if (link.kind == com.welape.markio.text.Link.Kind.IMAGE && !link.isExternal && link.target !in imgs) {
                val loc = runCatching { model.library.locate(link.target, docId) }.getOrNull() ?: continue
                val bytes = runCatching { model.library.read(loc, opened.card.place) }.getOrNull() ?: continue
                imgs[link.target] = bytes
            }
        }
        localImages = imgs
        for (p in model.places) {
            if (model.library.checkServerWeChatEnabled(p.id)) {
                serverPlace = p.id
                break
            }
        }
    }

    val effectiveMd = remember(markdown, uploadedUrls) {
        var out = markdown
        for ((k, v) in uploadedUrls) out = out.replace("]($k)", "]($v)")
        out
    }

    val notice = remember(markdown) { NotePublisher.precheckPublicNotice(markdown) }
    val wechatArticle = remember(effectiveMd, title, theme, localImages) {
        NotePublisher.prepareWeChat(effectiveMd, title, theme) { localImages[it] }
    }
    val xhsPost = remember(effectiveMd, title) { PublishTreeWriter.renderXiaohongshu(effectiveMd, title) }

    ModalBottomSheet(close, sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true), containerColor = look[Use.Page]) {
        Column(Modifier.fillMaxWidth().padding(horizontal = 18.dp).padding(bottom = 22.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
            SectionTitle("发布预览")

            notice.copyrightReminder?.let { rem ->
                Words(rem, style(Voice.Ui, 13f, use = Use.Need), Modifier.fillMaxWidth().clip(RoundedCornerShape(8.dp)).background(look[Use.Sunk]).padding(10.dp))
            }

            SingleChoiceSegmentedButtonRow(Modifier.fillMaxWidth()) {
                AndroidPublishChannel.entries.forEachIndexed { idx, ch ->
                    SegmentedButton(channel == ch, { channel = ch }, SegmentedButtonDefaults.itemShape(idx, AndroidPublishChannel.entries.size)) {
                        Text(ch.label)
                    }
                }
            }

            if (channel == AndroidPublishChannel.WeChat) {
                SingleChoiceSegmentedButtonRow(Modifier.fillMaxWidth()) {
                    WeChatTheme.entries.forEachIndexed { idx, t ->
                        SegmentedButton(theme == t, { theme = t }, SegmentedButtonDefaults.itemShape(idx, WeChatTheme.entries.size)) {
                            Text(t.displayName)
                        }
                    }
                }
            }

            Box(Modifier.fillMaxWidth().height(300.dp).clip(RoundedCornerShape(10.dp)).border(1.dp, look[Use.Line], RoundedCornerShape(10.dp))) {
                when (channel) {
                    AndroidPublishChannel.WeChat -> {
                        AndroidView(
                            factory = { ctx -> WebView(ctx).apply { settings.javaScriptEnabled = false } },
                            update = { web ->
                                val doc = "<!doctype html><html><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"></head><body style=\"margin:0;padding:14px;background:#fff;color:#1f2329;\">${wechatArticle.html}</body></html>"
                                web.loadDataWithBaseURL(null, doc, "text/html", "utf-8", null)
                            },
                            modifier = Modifier.fillMaxSize(),
                        )
                    }
                    AndroidPublishChannel.Zhihu -> {
                        val html = remember(effectiveMd) { PublishTreeWriter.renderZhihuHtml(effectiveMd) }
                        Column(Modifier.verticalScroll(rememberScrollState()).padding(12.dp)) {
                            Words(html, style(Voice.Code, 12.5f), lines = 200)
                        }
                    }
                    AndroidPublishChannel.Juejin -> {
                        val md = remember(effectiveMd) { PublishTreeWriter.renderStandardMarkdown(effectiveMd) }
                        Column(Modifier.verticalScroll(rememberScrollState()).padding(12.dp)) {
                            Words(md, style(Voice.Code, 13f), lines = 200)
                        }
                    }
                    AndroidPublishChannel.Xiaohongshu -> {
                        Column(Modifier.verticalScroll(rememberScrollState()).padding(12.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                            Words(xhsPost.title, style(Voice.Heading, 17f, 600))
                            Words(xhsPost.text, style(Voice.Text, 14f), lines = 200)
                            Words("共 ${xhsPost.wordCount} 字", digits(12f, Use.Ink3))
                        }
                    }
                }
            }

            feedback?.let { msg ->
                Row(Modifier.fillMaxWidth(), Arrangement.SpaceBetween, Alignment.CenterVertically) {
                    Words(msg, style(Voice.Ui, 12.5f, use = Use.Ink2), Modifier.weight(1f))
                    if (savedMediaId != null) {
                        TextButton({
                            runCatching { context.startActivity(Intent(Intent.ACTION_VIEW, Uri.parse("https://mp.weixin.qq.com"))) }
                        }) { Text("打开公众号后台") }
                    }
                }
            }

            Row(Modifier.fillMaxWidth(), Arrangement.SpaceBetween, Alignment.CenterVertically) {
                Row(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                    TextButton({ showBedConfig = true }) { Text("图床…") }
                    if (bedKind != "none" && localImages.isNotEmpty()) {
                        TextButton({
                            model.scope.launch {
                                val res = uploadLocalImagesToConfiguredBed(context, model, localImages)
                                uploadedUrls = uploadedUrls + res.first
                                feedback = res.second
                            }
                        }) { Text("传图床(${localImages.size})") }
                    }
                }

                Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    val sp = serverPlace
                    if (channel == AndroidPublishChannel.WeChat && sp != null) {
                        TextButton({
                            model.scope.launch {
                                val mid = model.attempt {
                                    model.library.saveToServerWeChatDraft(sp, wechatArticle, existingMediaId = savedMediaId)
                                }
                                if (mid != null) {
                                    savedMediaId = mid
                                    feedback = "已存入公众号草稿箱"
                                }
                            }
                        }) { Text("存草稿箱") }
                    }

                    Button({
                        model.scope.launch {
                            feedback = copyPublishedToAndroidClipboard(context, channel, wechatArticle, effectiveMd, xhsPost.title, xhsPost.text, xhsPost.wordCount)
                        }
                    }) {
                        Text(
                            when (channel) {
                                AndroidPublishChannel.WeChat -> "拷到公众号"
                                AndroidPublishChannel.Zhihu -> "拷到知乎"
                                AndroidPublishChannel.Juejin -> "拷 Markdown"
                                AndroidPublishChannel.Xiaohongshu -> "拷标题正文"
                            },
                        )
                    }
                }
            }
        }
    }

    if (showBedConfig) {
        AndroidImageBedDialog(context, model) {
            bedKind = prefs.getString("kind", "none") ?: "none"
            showBedConfig = false
        }
    }
}

/** 安卓剪贴板安全写入：当带内嵌图片的 HTML >= 300 KB 时改走 FileProvider URI 分享，严防 Binder `TransactionTooLargeException` 崩溃。 */
internal suspend fun copyWeChatHtmlSafely(context: Context, article: WeChatRenderedArticle): String {
    val board = context.getSystemService(ClipboardManager::class.java) ?: return "无法访问剪贴板"
    if (article.html.length >= 300_000) {
        val fullDoc = "<!doctype html><html><head><meta charset=\"utf-8\"></head><body>${article.html}</body></html>"
        val uri = context.lend("${article.title.ifEmpty { "公众号排版" }}.html", fullDoc.toByteArray(StandardCharsets.UTF_8))
        board.setPrimaryClip(ClipData.newUri(context.contentResolver, "Markio HTML", uri))
        runCatching { context.startActivity(toSend(uri, "${article.title.ifEmpty { "公众号排版" }}.html")) }
        return "图文超过安卓剪贴板容量上限，已转为文件分享（或先点“图床”上传图片再拷贝）"
    }
    board.setPrimaryClip(ClipData.newHtmlText("Markio", article.plainText, article.html))
    return if (article.missingImages.isEmpty()) "已拷贝公众号带样式内容" else "已拷贝（${article.missingImages.size} 张大图需手动补传）"
}

private suspend fun copyPublishedToAndroidClipboard(
    context: Context,
    channel: AndroidPublishChannel,
    wechat: WeChatRenderedArticle,
    markdown: String,
    xhsTitle: String,
    xhsText: String,
    xhsWords: Int,
): String {
    val board = context.getSystemService(ClipboardManager::class.java) ?: return "无法访问剪贴板"
    return when (channel) {
        AndroidPublishChannel.WeChat -> copyWeChatHtmlSafely(context, wechat)
        AndroidPublishChannel.Zhihu -> {
            val html = PublishTreeWriter.renderZhihuHtml(markdown)
            val plain = CopyFormat.render(CopyFormat.PlainText, markdown)
            board.setPrimaryClip(ClipData.newHtmlText("Markio", plain, html))
            "已拷贝知乎纯净 HTML"
        }
        AndroidPublishChannel.Juejin -> {
            val md = PublishTreeWriter.renderStandardMarkdown(markdown)
            board.setPrimaryClip(ClipData.newPlainText("Markio", md))
            "已拷贝掘金 / CSDN Markdown"
        }
        AndroidPublishChannel.Xiaohongshu -> {
            val combined = if (xhsTitle.isEmpty()) xhsText else "$xhsTitle\n\n$xhsText"
            board.setPrimaryClip(ClipData.newPlainText("Markio", combined))
            "已拷贝小红书纯文字（$xhsWords 字）"
        }
    }
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
private fun AndroidImageBedDialog(context: Context, model: AppModel, close: () -> Unit) {
    val prefs = remember { context.getSharedPreferences("markio_imagebed", Context.MODE_PRIVATE) }
    var kind by remember { mutableStateOf(prefs.getString("kind", "none") ?: "none") }
    var picgoHost by remember { mutableStateOf(prefs.getString("picgoHost", "127.0.0.1") ?: "127.0.0.1") }
    var picgoPort by remember { mutableStateOf(prefs.getInt("picgoPort", 36677).toString()) }
    var picgoKey by remember { mutableStateOf(prefs.getString("picgoKey", "") ?: "") }
    var s3Endpoint by remember { mutableStateOf(prefs.getString("s3Endpoint", "") ?: "") }
    var s3Region by remember { mutableStateOf(prefs.getString("s3Region", "auto") ?: "auto") }
    var s3Bucket by remember { mutableStateOf(prefs.getString("s3Bucket", "") ?: "") }
    var s3Prefix by remember { mutableStateOf(prefs.getString("s3Prefix", "markio") ?: "markio") }
    var s3KeyId by remember { mutableStateOf(prefs.getString("s3KeyId", "") ?: "") }
    var s3Secret by remember { mutableStateOf(prefs.getString("s3Secret", "") ?: "") }
    var s3PublicUrl by remember { mutableStateOf(prefs.getString("s3PublicUrl", "") ?: "") }
    var probeMsg by remember { mutableStateOf<String?>(null) }

    ModalBottomSheet(close, containerColor = look[Use.Page]) {
        Column(Modifier.verticalScroll(rememberScrollState()).padding(horizontal = 20.dp).padding(bottom = 24.dp), verticalArrangement = Arrangement.spacedBy(10.dp)) {
            SectionTitle("图床")
            val kinds = listOf("none" to "不用", "picgo" to "PicGo", "s3" to "S3 直传")
            SingleChoiceSegmentedButtonRow(Modifier.fillMaxWidth()) {
                kinds.forEachIndexed { idx, (k, label) ->
                    SegmentedButton(kind == k, { kind = k }, SegmentedButtonDefaults.itemShape(idx, kinds.size)) { Text(label) }
                }
            }
            if (kind == "picgo") {
                OutlinedTextField(picgoHost, { picgoHost = it }, Modifier.fillMaxWidth(), singleLine = true, label = { Text("地址（默认本机 127.0.0.1）") })
                OutlinedTextField(picgoPort, { picgoPort = it }, Modifier.fillMaxWidth(), singleLine = true, label = { Text("端口") })
                OutlinedTextField(picgoKey, { picgoKey = it }, Modifier.fillMaxWidth(), singleLine = true, visualTransformation = PasswordVisualTransformation(), label = { Text("口令（选填）") })
                TextButton({
                    model.scope.launch {
                        val cfg = ImageBedPicGoConfig(picgoHost.trim(), picgoPort.toIntOrNull() ?: 36677, picgoKey)
                        val ok = model.attempt { model.library.probePicGo(cfg) } == true
                        probeMsg = if (ok) "PicGo 在线" else "未检测到响应"
                    }
                }) { Text("检测连接") }
            } else if (kind == "s3") {
                OutlinedTextField(s3Endpoint, { s3Endpoint = it }, Modifier.fillMaxWidth(), singleLine = true, label = { Text("S3 上传端点 https://...") })
                OutlinedTextField(s3Region, { s3Region = it }, Modifier.fillMaxWidth(), singleLine = true, label = { Text("区域（如 auto）") })
                OutlinedTextField(s3Bucket, { s3Bucket = it }, Modifier.fillMaxWidth(), singleLine = true, label = { Text("存储桶") })
                OutlinedTextField(s3Prefix, { s3Prefix = it }, Modifier.fillMaxWidth(), singleLine = true, label = { Text("前缀") })
                OutlinedTextField(s3KeyId, { s3KeyId = it }, Modifier.fillMaxWidth(), singleLine = true, label = { Text("Access Key") })
                OutlinedTextField(s3Secret, { s3Secret = it }, Modifier.fillMaxWidth(), singleLine = true, visualTransformation = PasswordVisualTransformation(), label = { Text("Secret Key") })
                OutlinedTextField(s3PublicUrl, { s3PublicUrl = it }, Modifier.fillMaxWidth(), singleLine = true, label = { Text("公开访问域名（必填）") })
            }
            probeMsg?.let { Words(it, style(Voice.Ui, 13f, use = Use.Ink2)) }
            Row(Modifier.fillMaxWidth(), Arrangement.End) {
                Button({
                    prefs.edit()
                        .putString("kind", kind)
                        .putString("picgoHost", picgoHost.trim())
                        .putInt("picgoPort", picgoPort.toIntOrNull() ?: 36677)
                        .putString("picgoKey", picgoKey)
                        .putString("s3Endpoint", s3Endpoint.trim())
                        .putString("s3Region", s3Region.trim())
                        .putString("s3Bucket", s3Bucket.trim())
                        .putString("s3Prefix", s3Prefix.trim())
                        .putString("s3KeyId", s3KeyId.trim())
                        .putString("s3Secret", s3Secret)
                        .putString("s3PublicUrl", s3PublicUrl.trim())
                        .apply()
                    close()
                }) { Text("保存") }
            }
        }
    }
}

private suspend fun uploadLocalImagesToConfiguredBed(
    context: Context,
    model: AppModel,
    images: Map<String, ByteArray>,
): Pair<Map<String, String>, String> {
    val prefs = context.getSharedPreferences("markio_imagebed", Context.MODE_PRIVATE)
    val kind = prefs.getString("kind", "none") ?: "none"
    val out = LinkedHashMap<String, String>()
    for ((target, raw) in images) {
        if (kind == "picgo") {
            val cfg = ImageBedPicGoConfig(
                host = prefs.getString("picgoHost", "127.0.0.1") ?: "127.0.0.1",
                port = prefs.getInt("picgoPort", 36677),
                key = prefs.getString("picgoKey", "") ?: "",
            )
            val url = model.attempt { model.library.uploadToPicGo(raw, cfg) } ?: return out to "PicGo 上传失败"
            out[target] = url
        } else if (kind == "s3") {
            val cfg = ImageBedS3Config(
                endpoint = prefs.getString("s3Endpoint", "") ?: "",
                region = prefs.getString("s3Region", "auto") ?: "auto",
                bucket = prefs.getString("s3Bucket", "") ?: "",
                prefix = prefs.getString("s3Prefix", "markio") ?: "markio",
                accessKeyId = prefs.getString("s3KeyId", "") ?: "",
                secretAccessKey = prefs.getString("s3Secret", "") ?: "",
                publicBaseUrl = prefs.getString("s3PublicUrl", "") ?: "",
            )
            val res = model.attempt { model.library.uploadToS3ImageBed(raw, cfg) } ?: return out to "S3 图床上传失败"
            when (val diag = res.second) {
                is ImageBedVerifyDiagnostic.Ok -> out[target] = res.first
                is ImageBedVerifyDiagnostic.ForbiddenNotPublic -> return out to "公开地址返回 403（存储桶未开公开读）"
                is ImageBedVerifyDiagnostic.ForcesAttachmentDownload -> return out to "存储桶强制附件下载，网页无法显示"
                is ImageBedVerifyDiagnostic.WrongContentType -> return out to "公开地址返回非图片类型（${diag.contentType}）"
                is ImageBedVerifyDiagnostic.NotFoundOrUnreachable -> return out to "公开地址核验失败（HTTP ${diag.status}）"
            }
        }
    }
    return out to "已替换 ${out.size} 张图片链接（原笔记未改动）"
}

// MARK: - 5. 静态网站导出（导出前披露清单）与 Word / EPUB 导出

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun StaticSiteExportSheet(model: AppModel, scope: SiteExportScope, close: () -> Unit) {
    val context = LocalContext.current
    var siteTitle by remember { mutableStateOf("我的文集") }
    var siteUrl by remember { mutableStateOf("") }
    var loadedFiles by remember { mutableStateOf<Map<String, String>>(emptyMap()) }
    var loadedAssets by remember { mutableStateOf<Map<String, ByteArray>>(emptyMap()) }
    var preflight by remember { mutableStateOf<StaticSitePreflight?>(null) }
    var isBusy by remember { mutableStateOf(true) }

    LaunchedEffect(scope) {
        isBusy = true
        val (pid, prefix, defaultName) = when (scope) {
            is SiteExportScope.OfPlace -> Triple(scope.place, "", model.placeOf(scope.place)?.name ?: "我的文集")
            is SiteExportScope.OfBook -> Triple(scope.book.place, scope.book.folder, scope.book.name)
        }
        siteTitle = defaultName
        val mdMap = LinkedHashMap<String, String>()
        val assetMap = LinkedHashMap<String, ByteArray>()
        val cards = model.docs.filter { c ->
            c.place == pid && (prefix.isEmpty() || c.folder == prefix || c.path.startsWith("$prefix/"))
        }
        for (card in cards) {
            val opened = runCatching { model.library.open(card.id, isQuiet = true) }.getOrNull() ?: continue
            val rel = if (prefix.isEmpty()) card.path else card.path.removePrefix("$prefix/")
            mdMap[rel] = opened.text
            for (link in analyze(opened.text).links) {
                if (!link.isExternal) {
                    val assetPath = runCatching { model.library.locate(link.target, card.id) }.getOrNull() ?: continue
                    val bytes = runCatching { model.library.read(assetPath, pid) }.getOrNull() ?: continue
                    val relAsset = if (prefix.isEmpty() || !assetPath.startsWith("$prefix/")) assetPath else assetPath.removePrefix("$prefix/")
                    assetMap[relAsset] = bytes
                }
            }
        }
        loadedFiles = mdMap
        loadedAssets = assetMap
        preflight = withContext(Dispatchers.Default) { StaticSiteExporter.preflight(mdMap, assetMap) }
        isBusy = false
    }

    val folderPicker = rememberLauncherForActivityResult(ActivityResultContracts.OpenDocumentTree()) { treeUri ->
        if (treeUri == null) return@rememberLauncherForActivityResult
        isBusy = true
        model.scope.launch {
            val built = withContext(Dispatchers.Default) {
                StaticSiteExporter.buildFiles(
                    files = loadedFiles,
                    attachments = loadedAssets,
                    siteTitle = siteTitle,
                    siteUrl = siteUrl,
                )
            }
            val ok = model.attempt {
                withContext(Dispatchers.IO) { writeSiteFilesToSafTree(context, treeUri, siteTitle, built) }
            }
            isBusy = false
            if (ok != null) {
                model.said = "网站已导出（共 ${built.size} 个文件）"
                close()
            }
        }
    }

    ModalBottomSheet(close, sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true), containerColor = look[Use.Page]) {
        Column(Modifier.verticalScroll(rememberScrollState()).padding(horizontal = 20.dp).padding(bottom = 24.dp), verticalArrangement = Arrangement.spacedBy(12.dp)) {
            SectionTitle("导出成网站")
            OutlinedTextField(siteTitle, { siteTitle = it }, Modifier.fillMaxWidth(), singleLine = true, label = { Text("站点标题") })
            OutlinedTextField(siteUrl, { siteUrl = it }, Modifier.fillMaxWidth(), singleLine = true, label = { Text("公开网址（选填，填了生成 feed.xml 与 sitemap.xml）") })

            val pf = preflight
            if (pf != null) {
                Column(Modifier.fillMaxWidth().clip(RoundedCornerShape(10.dp)).background(look[Use.Sunk]).padding(14.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
                    Words("将公开 ${pf.exportedPaths.size} 篇笔记 · 引用附件 ${pf.referencedAttachments.size} 个", style(Voice.Ui, 14f, 600))
                    Words("预计大小 ${pf.totalBytes / 1024} KB", digits(12.5f, Use.Ink2))
                    if (pf.skippedPrivateOrDraft.isNotEmpty()) {
                        Words("已自动跳过私密 / 草稿 / 模板 ${pf.skippedPrivateOrDraft.size} 篇", style(Voice.Ui, 13f, use = Use.Ink2))
                    }
                    if (pf.clippedCopyrightPaths.isNotEmpty()) {
                        Words("含 ${pf.clippedCopyrightPaths.size} 篇剪藏来源，公开前请确认授权", style(Voice.Ui, 13f, use = Use.Need))
                    }
                    if (pf.collisionRenames.isNotEmpty()) {
                        for ((src, dst) in pf.collisionRenames) {
                            Words("同名分流：$src → $dst", style(Voice.Ui, 12.5f, use = Use.Ink2))
                        }
                    }
                }
            }

            Row(Modifier.fillMaxWidth(), Arrangement.End) {
                TextButton(close) { Text("取消") }
                Spacer(Modifier.width(8.dp))
                Button(
                    onClick = { folderPicker.launch(null) },
                    enabled = !isBusy && (preflight?.exportedPaths?.isNotEmpty() == true),
                ) { Text("选择导出文件夹…") }
            }
        }
    }
}

// MARK: - 6. 关系图（这一篇附近 1-3 层 + 全库按文集具名色上色无紫色 + 拖拽让位持久化 + 无障碍清单）

val GraphBookColor.composeColor: Color
    get() = when (this) {
        GraphBookColor.TEAL -> Color(0xFF21878C)
        GraphBookColor.AMBER -> Color(0xFFD18724)
        GraphBookColor.MOSS -> Color(0xFF459457)
        GraphBookColor.CORAL -> Color(0xFFD15745)
        GraphBookColor.COBALT -> Color(0xFF2E75C2)
        GraphBookColor.OCHRE -> Color(0xFFB88C38)
        GraphBookColor.SLATE -> Color(0xFF61788C)
        GraphBookColor.CEDAR -> Color(0xFF9E5E3D)
    }

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun NoteGraphSheet(model: AppModel, initialScope: GraphScope, close: () -> Unit) {
    var isFull by remember { mutableStateOf(initialScope is GraphScope.Full) }
    var hops by remember { mutableIntStateOf(1) }
    var showList by remember { mutableStateOf(false) }
    var engine by remember { mutableStateOf<NoteGraph?>(null) }
    var centerPath by remember { mutableStateOf<String?>(null) }
    var pathToId by remember { mutableStateOf<Map<String, DocID>>(emptyMap()) }
    var snapshot by remember { mutableStateOf(GraphSnapshot(emptyList(), emptyList(), 0, emptyList())) }
    var positions by remember { mutableStateOf<Map<String, Offset>>(emptyMap()) }
    var selectedNode by remember { mutableStateOf<GraphNode?>(null) }
    var pan by remember { mutableStateOf(Offset.Zero) }
    var isBuilding by remember { mutableStateOf(true) }

    fun recompute(g: NoteGraph, full: Boolean, h: Int) {
        val snap = if (!full && centerPath != null) g.neighborhood(centerPath!!, maxHops = h) else g.fullGraph()
        snapshot = snap
        val reduced = Motion.isReduced
        model.scope.launch {
            val laidOut = withContext(Dispatchers.Default) {
                g.computeLayout(snap, iterations = 48, reduceMotion = reduced)
            }
            positions = laidOut.associate { it.path to Offset(it.x.toFloat(), it.y.toFloat()) }
        }
    }

    LaunchedEffect(initialScope) {
        isBuilding = true
        val docsMap = LinkedHashMap<String, String>()
        val idMap = HashMap<String, DocID>()
        val targetPlace = (initialScope as? GraphScope.Neighborhood)?.let { model.card(it.docId)?.place }
        var resolvedCenter: String? = null
        for (card in model.docs) {
            if (targetPlace != null && card.place != targetPlace) continue
            val opened = runCatching { model.library.open(card.id, isQuiet = true) }.getOrNull() ?: continue
            val key = if (targetPlace == null) "${model.placeOf(card.place)?.name.orEmpty()}/${card.path}" else card.path
            docsMap[key] = opened.text
            idMap[key] = card.id
            if (initialScope is GraphScope.Neighborhood && card.id == initialScope.docId) resolvedCenter = key
        }
        val posFile = model.library.homeDirectory?.resolve("graph-positions.json")
        val built = withContext(Dispatchers.Default) { NoteGraph.fromMarkdown(docsMap, posFile) }
        pathToId = idMap
        centerPath = resolvedCenter
        engine = built
        isBuilding = false
        recompute(built, isFull, hops)
    }

    ModalBottomSheet(close, sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true), containerColor = look[Use.Page]) {
        Column(Modifier.fillMaxWidth().height(580.dp)) {
            Row(Modifier.fillMaxWidth().padding(horizontal = 16.dp, vertical = 8.dp), Arrangement.SpaceBetween, Alignment.CenterVertically) {
                Row(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalAlignment = Alignment.CenterVertically) {
                    if (centerPath != null) {
                        TextButton({
                            isFull = !isFull
                            engine?.let { recompute(it, isFull, hops) }
                        }) { Text(if (isFull) "切回附近" else "看全库") }
                    }
                    if (!isFull && centerPath != null) {
                        for (h in 1..3) {
                            TextButton({
                                hops = h
                                engine?.let { recompute(it, false, h) }
                            }) { Text("${h}层") }
                        }
                    }
                }
                Row(horizontalArrangement = Arrangement.spacedBy(8.dp), verticalAlignment = Alignment.CenterVertically) {
                    if (snapshot.isolatedCount > 0) {
                        Words("未连 ${snapshot.isolatedCount}", digits(12f, Use.Ink3))
                    }
                    TextButton({ showList = !showList }) { Text(if (showList) "看图" else "清单") }
                }
            }
            Hairline()

            if (isBuilding) {
                Box(Modifier.fillMaxSize(), Alignment.Center) { CircularProgressIndicator(color = look[Use.Accent]) }
            } else if (showList) {
                LazyColumn(Modifier.fillMaxSize()) {
                    items(snapshot.accessibleRows, { it.path }) { row ->
                        Column(
                            Modifier.fillMaxWidth()
                                .clickable {
                                    pathToId[row.path]?.let { id -> close(); model.show(id) }
                                }
                                .padding(horizontal = 18.dp, vertical = 10.dp),
                            verticalArrangement = Arrangement.spacedBy(4.dp),
                        ) {
                            Row(Modifier.fillMaxWidth(), Arrangement.SpaceBetween) {
                                Words(row.title, style(Voice.Ui, 14.5f, 600))
                                Words(row.book, style(Voice.Ui, 12f, use = Use.Ink3))
                            }
                            if (row.outgoingTitles.isNotEmpty()) {
                                Words("指向：${row.outgoingTitles.joinToString("、")}", style(Voice.Ui, 12.5f, use = Use.Ink2), lines = 2)
                            }
                            if (row.incomingTitles.isNotEmpty()) {
                                Words("被提及：${row.incomingTitles.joinToString("、")}", style(Voice.Ui, 12.5f, use = Use.Ink2), lines = 2)
                            }
                        }
                        Hairline(Modifier.padding(horizontal = 18.dp))
                    }
                }
            } else {
                val lineColor = look[Use.Line]
                val inkColor = look[Use.Ink]
                Box(Modifier.fillMaxSize()) {
                    Canvas(
                        Modifier.fillMaxSize()
                            .semantics { contentDescription = "笔记关系图，共 ${snapshot.nodes.size} 篇，可点右上角清单浏览" }
                            .pointerInput(snapshot, positions) {
                                var draggingPath: String? = null
                                detectDragGestures(
                                    onDragStart = { start ->
                                        val cx = size.width / 2f + pan.x
                                        val cy = size.height / 2f + pan.y
                                        draggingPath = snapshot.nodes.lastOrNull { n ->
                                            val p = positions[n.path] ?: return@lastOrNull false
                                            val dx = (cx + p.x) - start.x
                                            val dy = (cy + p.y) - start.y
                                            dx * dx + dy * dy <= 900f
                                        }?.path
                                    },
                                    onDragEnd = { draggingPath = null },
                                    onDragCancel = { draggingPath = null },
                                ) { change, dragAmount ->
                                    change.consume()
                                    val nodePath = draggingPath
                                    val g = engine
                                    if (nodePath != null && g != null) {
                                        val cx = size.width / 2f + pan.x
                                        val cy = size.height / 2f + pan.y
                                        val tx = (change.position.x - cx).toDouble()
                                        val ty = (change.position.y - cy).toDouble()
                                        val updated = g.dragNode(nodePath, tx, ty, snapshot)
                                        snapshot = snapshot.copy(nodes = updated)
                                        positions = updated.associate { it.path to Offset(it.x.toFloat(), it.y.toFloat()) }
                                    } else {
                                        pan += dragAmount
                                    }
                                }
                            }
                            .pointerInput(snapshot, positions) {
                                detectTapGestures(
                                    onDoubleTap = { tap ->
                                        val cx = size.width / 2f + pan.x
                                        val cy = size.height / 2f + pan.y
                                        val hit = snapshot.nodes.lastOrNull { n ->
                                            val p = positions[n.path] ?: return@lastOrNull false
                                            val dx = (cx + p.x) - tap.x
                                            val dy = (cy + p.y) - tap.y
                                            dx * dx + dy * dy <= 900f
                                        }
                                        hit?.let { pathToId[it.path] }?.let { id -> close(); model.show(id) }
                                    },
                                    onTap = { tap ->
                                        val cx = size.width / 2f + pan.x
                                        val cy = size.height / 2f + pan.y
                                        selectedNode = snapshot.nodes.lastOrNull { n ->
                                            val p = positions[n.path] ?: return@lastOrNull false
                                            val dx = (cx + p.x) - tap.x
                                            val dy = (cy + p.y) - tap.y
                                            dx * dx + dy * dy <= 900f
                                        }
                                    },
                                )
                            },
                    ) {
                        val cx = size.width / 2f + pan.x
                        val cy = size.height / 2f + pan.y
                        val focus = selectedNode?.path
                        val neighbors = if (focus == null) emptySet() else buildSet {
                            add(focus)
                            for (e in snapshot.edges) {
                                if (e.source == focus) add(e.target)
                                if (e.target == focus) add(e.source)
                            }
                        }

                        for (e in snapshot.edges) {
                            val p1 = positions[e.source] ?: continue
                            val p2 = positions[e.target] ?: continue
                            val lit = neighbors.isEmpty() || (e.source in neighbors && e.target in neighbors)
                            drawLine(
                                color = lineColor.copy(alpha = if (lit) 0.78f else 0.16f),
                                start = Offset(cx + p1.x, cy + p1.y),
                                end = Offset(cx + p2.x, cy + p2.y),
                                strokeWidth = if (lit) 2.4f else 1.4f,
                            )
                        }

                        for (node in snapshot.nodes) {
                            val p = positions[node.path] ?: continue
                            val lit = neighbors.isEmpty() || node.path in neighbors
                            val r = (14f + node.degree * 2.2f).coerceAtMost(32f)
                            drawCircle(
                                color = node.color.composeColor.copy(alpha = if (lit) 1f else 0.22f),
                                radius = r,
                                center = Offset(cx + p.x, cy + p.y),
                            )
                            if (node.path == centerPath || node.path == selectedNode?.path) {
                                drawCircle(
                                    color = inkColor,
                                    radius = r + 3f,
                                    center = Offset(cx + p.x, cy + p.y),
                                    style = androidx.compose.ui.graphics.drawscope.Stroke(width = 3f),
                                )
                            }
                        }
                    }

                    selectedNode?.let { node ->
                        Row(
                            Modifier.align(Alignment.BottomStart).padding(16.dp)
                                .clip(RoundedCornerShape(10.dp)).background(look[Use.Raised])
                                .border(1.dp, look[Use.Line], RoundedCornerShape(10.dp)).padding(12.dp),
                            Arrangement.spacedBy(12.dp), Alignment.CenterVertically,
                        ) {
                            Column(Modifier.weight(1f, fill = false), verticalArrangement = Arrangement.spacedBy(3.dp)) {
                                Words(node.title, style(Voice.Ui, 14.5f, 600))
                                if (node.excerpt.isNotEmpty()) Words(node.excerpt, style(Voice.Text, 12.5f, use = Use.Ink2), lines = 2)
                            }
                            pathToId[node.path]?.let { id ->
                                Button({ close(); model.show(id) }) { Text("打开") }
                            }
                        }
                    }
                }
            }
        }
    }
}

// MARK: - AppModel 辅助扩展（剪藏落盘、订阅抓取、Word / EPUB 文件输出、SAF 目录读写）

suspend fun AppModel.checkDuplicateClip(normalizedUrl: String, place: PlaceID): DuplicateClipDecision {
    val existing = ArrayList<Pair<String, String>>()
    for (card in docs) {
        if (card.place != place) continue
        val opened = runCatching { library.open(card.id, isQuiet = true) }.getOrNull() ?: continue
        existing += card.path to opened.text
    }
    return WebClipper.checkDuplicate(normalizedUrl, existing)
}

suspend fun AppModel.saveExtractedClip(
    clip: ClipExtraction,
    place: PlaceID,
    folder: String = "剪藏",
    replaceExistingPath: String? = null,
): DocID? {
    var bodyMd = clip.markdownBody
    val attachDir = if (folder.isEmpty()) "附件" else "$folder/附件"
    for (imgUrl in clip.imageUrls.take(WebClipper.MAX_IMAGES_PER_CLIP)) {
        val reply = runCatching { library.fetchPublicWebData(imgUrl) }.getOrNull() ?: continue
        val (status, _, bytes) = reply
        if (status != 200 || bytes.isEmpty() || bytes.size > WebClipper.MAX_SINGLE_IMAGE_BYTES) continue
        if (WebClipper.isWeChatAntiHotlinkPlaceholder(bytes)) continue
        val clean = ImportCrypto.stripJpegGpsExif(bytes)
        val ext = ImportCrypto.sniffImageType(clean)?.first ?: "jpg"
        val hash12 = sha256Hex12(clean)
        val savedPath = runCatching { library.attach(clean, "$hash12.$ext", attachDir, place) }.getOrNull() ?: continue
        val rel = if (folder.isEmpty()) savedPath else savedPath.removePrefix("$folder/")
        bodyMd = bodyMd.replace(imgUrl, rel)
    }

    val updated = clip.copy(markdownBody = bodyMd)
    val md = WebClipper.formatClippedMarkdown(updated, LocalDate.now().toString())

    if (replaceExistingPath != null) {
        val existingId = runCatching { library.id(replaceExistingPath, place) }.getOrNull()
        val opened = existingId?.let { runCatching { library.open(it, isQuiet = true) }.getOrNull() }
        if (existingId != null && opened != null) {
            library.save(existingId, md, opened.version)
            tell(existingId)
            refresh()
            return existingId
        }
    }

    val safeTitle = ImportNames.cleanSegment(updated.title.ifEmpty { "网页剪藏" })
    val created = attempt { library.create(place, folder, safeTitle, md) } ?: return null
    attempt { refresh() }
    return created.id
}

suspend fun AppModel.subscribeFeedUrl(url: String, group: String): Boolean {
    val reply = attempt { library.fetchPublicWebData(url) } ?: return false
    val (status, headers, body) = reply
    val ct = headers["content-type"] ?: headers["Content-Type"]
    val direct = runCatching { FeedEngine.parseFeed(body, url, ct) }.getOrNull()
    if (direct != null) {
        feedStore.addSubscription(FeedSubscription(direct.title.ifEmpty { url }, url, direct.siteUrl, group))
        runCatching { feedStore.applyFetchResponse(url, status, headers, body) }
        syncFeedState()
        return true
    }
    val html = WebCharset.decode(body, ct).first
    val discovered = FeedEngine.discoverFeedUrls(html, url).map { it.url }
    val baseRoot = url.trimEnd('/')
    val candidates = discovered + FeedEngine.COMMON_FEED_PATHS.map { "$baseRoot$it" }
    for (cand in candidates) {
        val cReply = runCatching { library.fetchPublicWebData(cand) }.getOrNull() ?: continue
        if (cReply.first != 200) continue
        val parsed = runCatching { FeedEngine.parseFeed(cReply.third, cand, cReply.second["content-type"]) }.getOrNull() ?: continue
        feedStore.addSubscription(FeedSubscription(parsed.title.ifEmpty { cand }, cand, parsed.siteUrl, group))
        runCatching { feedStore.applyFetchResponse(cand, cReply.first, cReply.second, cReply.third) }
        syncFeedState()
        return true
    }
    trouble = "没有在这一页找到 RSS / Atom / JSON Feed 订阅源"
    return false
}

fun AppModel.refreshDueFeeds(force: Boolean = false) {
    scope.launch {
        feedStore.pruneOldItems(Instant.now())
        val now = Instant.now()
        for (sub in feedStore.allSubscriptions) {
            if (sub.isGone) continue
            if (!force && sub.nextFetchAt.isAfter(now)) continue
            val cond = feedStore.conditionalHeaders(sub.feedUrl)
            val reply = runCatching { library.fetchPublicWebData(sub.feedUrl, cond) }.getOrNull()
            if (reply != null) {
                runCatching { feedStore.applyFetchResponse(sub.feedUrl, reply.first, reply.second, reply.third, Instant.now()) }
            } else {
                runCatching { feedStore.applyFetchResponse(sub.feedUrl, 503, emptyMap(), ByteArray(0), Instant.now()) }
            }
        }
        syncFeedState()
    }
}

fun AppModel.exportDocx(uri: Uri, context: Context) = finish {
    val ed = editor ?: return@finish
    val cleanMd = Secrets.strip(ed.draft.text)
    val imgs = preloadEditorImages(ed, cleanMd)
    val bytes = withContext(Dispatchers.Default) {
        DocxExporter.export(cleanMd, ed.card.name) { imgs[it] }.first
    }
    withContext(Dispatchers.IO) { context.contentResolver.pour(uri, bytes) }
    said = "Word 文档写好了"
}

fun AppModel.exportSingleEpub(uri: Uri, context: Context) = finish {
    val ed = editor ?: return@finish
    val cleanMd = Secrets.strip(ed.draft.text)
    val imgs = preloadEditorImages(ed, cleanMd)
    val bytes = withContext(Dispatchers.Default) {
        EpubExporter.export(
            title = ed.card.name,
            identifierSeed = ed.doc.toString(),
            modifiedIso = ed.card.modified.toString(),
            chapters = listOf(EpubChapterInput(ed.card.name, cleanMd, ed.card.path)),
            loadImageData = { imgs[it] },
        )
    }
    withContext(Dispatchers.IO) { context.contentResolver.pour(uri, bytes) }
    said = "电子书 (.epub) 写好了"
}

fun AppModel.exportBookEpubToUri(book: Book, uri: Uri, context: Context) = finish {
    val cards = ChapterOrder.sort(docs(AppModel.Section.OfBook(book.id)), BookSortMode.Custom)
    val chapters = ArrayList<EpubChapterInput>()
    val imgs = HashMap<String, ByteArray>()
    for (c in cards) {
        val opened = runCatching { library.open(c.id, isQuiet = true) }.getOrNull() ?: continue
        val clean = Secrets.strip(opened.text)
        chapters += EpubChapterInput(c.name, clean, c.path)
        for (l in analyze(clean).links) {
            if (l.kind == com.welape.markio.text.Link.Kind.IMAGE && !l.isExternal && l.target !in imgs) {
                val loc = runCatching { library.locate(l.target, c.id) }.getOrNull() ?: continue
                val raw = runCatching { library.read(loc, book.place) }.getOrNull() ?: continue
                imgs[l.target] = raw
            }
        }
    }
    val bytes = withContext(Dispatchers.Default) {
        EpubExporter.export(title = book.name, identifierSeed = book.id, chapters = chapters) { imgs[it] }
    }
    withContext(Dispatchers.IO) { context.contentResolver.pour(uri, bytes) }
    said = "文集电子书 (.epub) 写好了"
}

private suspend fun preloadEditorImages(ed: Editor, cleanMd: String): Map<String, ByteArray> {
    val map = HashMap<String, ByteArray>()
    for (link in analyze(cleanMd).links) {
        if (link.kind == com.welape.markio.text.Link.Kind.IMAGE && !link.isExternal && link.target !in map) {
            val loc = runCatching { ed.model.library.locate(link.target, ed.doc) }.getOrNull() ?: continue
            val raw = runCatching { ed.model.library.read(loc, ed.card.place) }.getOrNull() ?: continue
            map[link.target] = raw
        }
    }
    return map
}

private fun sha256Hex12(bytes: ByteArray): String {
    val digest = MessageDigest.getInstance("SHA-256").digest(bytes)
    return digest.take(6).joinToString("") { "%02x".format(it) }
}

private fun queryDisplayName(context: Context, uri: Uri): String? =
    context.contentResolver.query(uri, arrayOf(android.provider.OpenableColumns.DISPLAY_NAME), null, null, null)?.use { c ->
        if (c.moveToFirst()) c.getString(0) else null
    }

private fun readSafDirectoryEntries(context: Context, treeUri: Uri): List<ArchiveEntry> {
    val resolver = context.contentResolver
    val rootDocId = DocumentsContract.getTreeDocumentId(treeUri)
    val out = ArrayList<ArchiveEntry>()
    var totalBytes = 0L

    fun walk(parentDocId: String, prefix: String) {
        val childrenUri = DocumentsContract.buildChildDocumentsUriUsingTree(treeUri, parentDocId)
        resolver.query(
            childrenUri,
            arrayOf(DocumentsContract.Document.COLUMN_DOCUMENT_ID, DocumentsContract.Document.COLUMN_DISPLAY_NAME, DocumentsContract.Document.COLUMN_MIME_TYPE),
            null, null, null,
        )?.use { cursor ->
            while (cursor.moveToNext()) {
                val docId = cursor.getString(0) ?: continue
                val name = cursor.getString(1) ?: continue
                if (name.startsWith(".")) continue
                val mime = cursor.getString(2).orEmpty()
                val rel = if (prefix.isEmpty()) name else "$prefix/$name"
                if (mime == DocumentsContract.Document.MIME_TYPE_DIR) {
                    walk(docId, rel)
                } else {
                    val docUri = DocumentsContract.buildDocumentUriUsingTree(treeUri, docId)
                    val bytes = resolver.openInputStream(docUri)?.use { it.readBytes() } ?: continue
                    totalBytes += bytes.size
                    if (totalBytes > ArchiveLimits.MAX_TOTAL_BYTES) {
                        throw Trouble(Trouble.Code.TooLarge, "所选文件夹总大小超过 4 GB 上限")
                    }
                    out += ArchiveEntry(rel, bytes)
                }
            }
        }
    }

    walk(rootDocId, "")
    return out
}

private fun writeSiteFilesToSafTree(context: Context, treeUri: Uri, folderTitle: String, files: Map<String, ByteArray>) {
    val resolver = context.contentResolver
    val treeDocId = DocumentsContract.getTreeDocumentId(treeUri)
    val parentUri = DocumentsContract.buildDocumentUriUsingTree(treeUri, treeDocId)
    val cleanRootName = ImportNames.cleanSegment(folderTitle, "site") + "-网站"
    val siteRootUri = DocumentsContract.createDocument(resolver, parentUri, DocumentsContract.Document.MIME_TYPE_DIR, cleanRootName)
        ?: throw Trouble(Trouble.Code.Other, "无法在所选位置新建网站文件夹")
    val dirCache = HashMap<String, Uri>()
    dirCache[""] = siteRootUri

    fun ensureDir(relDir: String): Uri {
        dirCache[relDir]?.let { return it }
        val parentPath = relDir.substringBeforeLast('/', "")
        val seg = relDir.substringAfterLast('/')
        val pUri = ensureDir(parentPath)
        val created = DocumentsContract.createDocument(resolver, pUri, DocumentsContract.Document.MIME_TYPE_DIR, seg)
            ?: throw Trouble(Trouble.Code.Other, "无法建立子目录 $relDir")
        dirCache[relDir] = created
        return created
    }

    for ((relPath, data) in files) {
        val dir = relPath.substringBeforeLast('/', "")
        val name = relPath.substringAfterLast('/')
        val dirUri = ensureDir(dir)
        val mime = when {
            name.endsWith(".html") -> "text/html"
            name.endsWith(".css") -> "text/css"
            name.endsWith(".js") -> "application/javascript"
            name.endsWith(".xml") -> "application/xml"
            else -> "application/octet-stream"
        }
        val fileUri = DocumentsContract.createDocument(resolver, dirUri, mime, name)
            ?: throw Trouble(Trouble.Code.Other, "无法写入 $relPath")
        resolver.openOutputStream(fileUri, "wt")?.use { it.write(data) }
    }
}
