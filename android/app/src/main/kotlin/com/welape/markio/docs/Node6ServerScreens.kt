package com.welape.markio.docs

import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
import android.content.Intent
import android.net.Uri
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyRow
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Checkbox
import androidx.compose.material3.FilterChip
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Switch
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.unit.dp
import com.welape.markio.design.Hairline
import com.welape.markio.design.Use
import com.welape.markio.design.Voice
import com.welape.markio.design.Words
import com.welape.markio.design.look
import com.welape.markio.design.style
import com.welape.markio.library.DocID
import com.welape.markio.library.ImportNames
import com.welape.markio.library.PlaceID
import com.welape.markio.library.ServerApiError
import com.welape.markio.library.ServerBookDetail
import com.welape.markio.library.ServerBookSummary
import com.welape.markio.library.ServerGapItem
import com.welape.markio.library.ServerNoteDetail
import com.welape.markio.library.ServerQuestionItem
import com.welape.markio.library.ServerQuestionRef
import com.welape.markio.library.ServerQuestionThread
import com.welape.markio.model.AppModel
import kotlinx.coroutines.delay
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch

data class ServerBookPublishTarget(
    val place: PlaceID,
    val localFolder: String? = null,
)

private fun copyPlainText(context: Context, label: String, value: String) {
    val cm = context.getSystemService(Context.CLIPBOARD_SERVICE) as? ClipboardManager ?: return
    cm.setPrimaryClip(ClipData.newPlainText(label, value))
}

private fun openExternalUrl(context: Context, url: String) {
    runCatching {
        context.startActivity(Intent(Intent.ACTION_VIEW, Uri.parse(url)).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK))
    }
}

// MARK: - 1. 单篇“公开到网站”弹窗（先存盘并 flush 同步再发 PUT /note，60 秒前台轮询，412 重取）

@Composable
fun ServerNotePublishSheet(model: AppModel, docId: DocID, close: () -> Unit) {
    val card = model.find(docId) ?: run { close(); return }
    val context = LocalContext.current
    val scope = rememberCoroutineScope()

    var detail by remember { mutableStateOf<ServerNoteDetail?>(null) }
    var desiredFew by remember { mutableStateOf(false) }
    var hasEditedFew by remember { mutableStateOf(false) }
    var isWorking by remember { mutableStateOf(false) }
    var notice by remember { mutableStateOf<String?>(null) }

    suspend fun reload(syncFirst: Boolean) {
        if (syncFirst) {
            model.keeping.saveAll()
            runCatching { model.library.flush() }
        }
        try {
            val loaded = model.library.serverGetNote(card.place, card.path)
            detail = loaded
            if (!hasEditedFew) desiredFew = loaded.few
        } catch (err: ServerApiError) {
            if (err.status == 404 && !syncFirst) {
                reload(syncFirst = true)
            } else {
                notice = err.message
            }
        } catch (e: Exception) {
            notice = e.message
        }
    }

    LaunchedEffect(docId) {
        reload(syncFirst = false)
        while (isActive) {
            delay(60_000L)
            reload(syncFirst = false)
        }
    }

    val effectiveFew = if (hasEditedFew) desiredFew else (detail?.few == true)
    AlertDialog(
        onDismissRequest = close,
        title = { Text("公开到网站") },
        text = {
            Column(verticalArrangement = Arrangement.spacedBy(10.dp)) {
                Words(card.name, style(Voice.Ui, 15f, 600))
                val cur = detail
                if (cur == null) {
                    Words(notice ?: "正在查询服务端状态…", style(Voice.Ui, 13.5f, use = Use.Ink2))
                } else {
                    val stateWords = when (cur.state) {
                        "same" -> if (cur.isPublic) "已公开（与库里一致）" else "未公开"
                        "changed" -> "公开后又改过，点更新即可生效"
                        "fresh" -> "尚未公开"
                        "held" -> "已设为不公开"
                        "draft" -> "草稿（开头含 draft: true，服务端不公开）"
                        else -> cur.state
                    }
                    Words("状态：$stateWords", style(Voice.Ui, 13.5f, use = Use.Ink2))
                    Words(
                        if (effectiveFew) "可见范围：只给请来的人和站主看" else "可见范围：所有人都能打开",
                        style(Voice.Ui, 13.5f, 500, Use.Ink),
                    )
                    if (!cur.isPublic && cur.state != "held") {
                        Row(Modifier.fillMaxWidth(), Arrangement.SpaceBetween, Alignment.CenterVertically) {
                            Text("只给请来的人看")
                            Switch(
                                checked = effectiveFew,
                                onCheckedChange = { desiredFew = it; hasEditedFew = true },
                            )
                        }
                    }
                    cur.url?.let { publicUrl ->
                        Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                            OutlinedButton({
                                copyPlainText(context, "公开网址", publicUrl)
                                notice = "已复制公开网址"
                            }) { Text("复制网址") }
                            OutlinedButton({ openExternalUrl(context, publicUrl) }) { Text("打开网页") }
                        }
                    }
                    if (cur.isPublic) {
                        TextButton(
                            enabled = !isWorking,
                            onClick = {
                                isWorking = true
                                scope.launch {
                                    try {
                                        detail = model.library.serverDeleteNote(card.place, card.path, cur.etag)
                                        notice = "已从网站收回"
                                    } catch (err: ServerApiError) {
                                        notice = err.message
                                        if (err.isChanged) reload(syncFirst = false)
                                    } catch (e: Exception) {
                                        notice = e.message
                                    } finally {
                                        isWorking = false
                                    }
                                }
                            },
                        ) { Text("收回公开", color = look[Use.Bad]) }
                    }
                    notice?.let { Words(it, style(Voice.Ui, 12.5f, use = Use.Ink2), lines = 3) }
                }
            }
        },
        confirmButton = {
            val cur = detail
            if (cur != null && cur.state != "draft") {
                TextButton(
                    enabled = !isWorking,
                    onClick = {
                        isWorking = true
                        notice = "正在同步到服务端…"
                        scope.launch {
                            model.keeping.saveAll()
                            runCatching { model.library.flush() }
                            try {
                                val updated = model.library.serverPutNote(
                                    place = card.place,
                                    localPath = card.path,
                                    few = if (hasEditedFew) desiredFew else null,
                                    ifMatch = cur.etag,
                                )
                                detail = updated
                                hasEditedFew = false
                                desiredFew = updated.few
                                notice = "已公开到网站"
                                model.probeServerSites(only = card.place)
                            } catch (err: ServerApiError) {
                                notice = err.message
                                if (err.isChanged || err.code == "few_differs") {
                                    hasEditedFew = false
                                    reload(syncFirst = false)
                                }
                            } catch (e: Exception) {
                                notice = e.message
                            } finally {
                                isWorking = false
                            }
                        }
                    },
                ) {
                    Text(if (cur.isPublic) "同步并更新" else "同步并公开")
                }
            }
        },
        dismissButton = { TextButton(close) { Text("关闭") } },
    )
}

// MARK: - 2. 整本文集 / 站点公开管理弹窗（篇目勾选、auto/few、断链提醒、60 秒轮询与 412 重取）

@Composable
fun ServerBookPublishSheet(model: AppModel, target: ServerBookPublishTarget, close: () -> Unit) {
    val context = LocalContext.current
    val scope = rememberCoroutineScope()

    var books by remember { mutableStateOf<List<ServerBookSummary>>(emptyList()) }
    var selectedFolder by remember { mutableStateOf(target.localFolder ?: "") }
    var detail by remember { mutableStateOf<ServerBookDetail?>(null) }
    var chosenPaths by remember { mutableStateOf<Set<String>>(emptySet()) }
    var autoPublish by remember { mutableStateOf(false) }
    var fewOnly by remember { mutableStateOf(false) }
    var isWorking by remember { mutableStateOf(false) }
    var notice by remember { mutableStateOf<String?>(null) }

    fun adoptDetail(d: ServerBookDetail, resetChecks: Boolean) {
        detail = d
        selectedFolder = d.summary.folder
        if (resetChecks) {
            autoPublish = d.summary.auto
            fewOnly = d.summary.few
            chosenPaths = if (d.summary.isPublic) {
                d.notes.filter { it.isPublic || (it.state == "fresh" && d.summary.auto) }.mapTo(HashSet()) { it.path }
            } else {
                d.notes.filter { it.canSelectForPublish }.mapTo(HashSet()) { it.path }
            }
        }
    }

    suspend fun loadFolder(folder: String, resetChecks: Boolean) {
        try {
            val d = model.library.serverGetBook(target.place, folder)
            adoptDetail(d, resetChecks)
        } catch (e: Exception) {
            notice = e.message
        }
    }

    LaunchedEffect(target) {
        model.keeping.saveAll()
        runCatching { model.library.flush() }
        try {
            val all = model.library.serverListBooks(target.place)
            books = all
            val startFolder = target.localFolder ?: all.firstOrNull()?.folder
            if (startFolder != null) loadFolder(startFolder, resetChecks = true)
        } catch (e: Exception) {
            notice = e.message
        }
        while (isActive) {
            delay(60_000L)
            runCatching { books = model.library.serverListBooks(target.place) }
            if (detail != null) loadFolder(selectedFolder, resetChecks = false)
        }
    }

    AlertDialog(
        onDismissRequest = close,
        title = { Text("网站文集公开") },
        text = {
            Column(Modifier.fillMaxWidth().heightIn(max = 460.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                if (books.size > 1) {
                    LazyRow(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                        items(books, { it.folder }) { b ->
                            FilterChip(
                                selected = b.folder == selectedFolder,
                                onClick = { scope.launch { loadFolder(b.folder, resetChecks = true) } },
                                label = { Text(if (b.isPublic && b.changes > 0) "${b.name} (${b.changes})" else b.name) },
                            )
                        }
                    }
                }
                val cur = detail
                if (cur == null) {
                    Words(notice ?: "正在读取服务端文集…", style(Voice.Ui, 13.5f, use = Use.Ink2))
                } else {
                    Row(Modifier.fillMaxWidth(), Arrangement.SpaceBetween, Alignment.CenterVertically) {
                        Text("自动公开新改内容")
                        Switch(autoPublish, { autoPublish = it })
                    }
                    Row(Modifier.fillMaxWidth(), Arrangement.SpaceBetween, Alignment.CenterVertically) {
                        Text("只给请来的人看")
                        Switch(fewOnly, { fewOnly = it })
                    }
                    cur.summary.url?.let { pubUrl ->
                        Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                            OutlinedButton({
                                copyPlainText(context, "文集网址", pubUrl)
                                notice = "已复制文集网址"
                            }) { Text("复制网址") }
                            OutlinedButton({ openExternalUrl(context, pubUrl) }) { Text("打开") }
                        }
                    }
                    for (lost in cur.lost) {
                        Words("《${lost.title}》有 ${lost.count} 处链接指向未公开文章", style(Voice.Ui, 12.5f, use = Use.Need), lines = 2)
                    }
                    Hairline()
                    LazyColumn(Modifier.weight(1f, fill = false).heightIn(max = 200.dp)) {
                        items(cur.notes, { it.path }) { note ->
                            Row(
                                Modifier.fillMaxWidth()
                                    .clickable(enabled = note.canSelectForPublish) {
                                        chosenPaths = if (note.path in chosenPaths) chosenPaths - note.path else chosenPaths + note.path
                                    }
                                    .padding(vertical = 4.dp),
                                Arrangement.SpaceBetween,
                                Alignment.CenterVertically,
                            ) {
                                Row(Modifier.weight(1f), verticalAlignment = Alignment.CenterVertically) {
                                    Checkbox(
                                        checked = note.path in chosenPaths,
                                        onCheckedChange = { on ->
                                            if (note.canSelectForPublish) {
                                                chosenPaths = if (on) chosenPaths + note.path else chosenPaths - note.path
                                            }
                                        },
                                        enabled = note.canSelectForPublish,
                                    )
                                    Words(note.title, style(Voice.Ui, 13.5f))
                                }
                                Words(note.stateLabel, style(Voice.Ui, 12f, use = Use.Ink3))
                            }
                        }
                    }
                    if (cur.summary.isPublic) {
                        TextButton(
                            enabled = !isWorking,
                            onClick = {
                                isWorking = true
                                scope.launch {
                                    try {
                                        model.library.serverDeleteBook(target.place, selectedFolder, cur.etag)
                                        runCatching { books = model.library.serverListBooks(target.place) }
                                        loadFolder(selectedFolder, resetChecks = true)
                                        notice = "已取消公开"
                                    } catch (err: ServerApiError) {
                                        notice = err.message
                                        if (err.isChanged) loadFolder(selectedFolder, resetChecks = true)
                                    } catch (e: Exception) {
                                        notice = e.message
                                    } finally {
                                        isWorking = false
                                    }
                                }
                            },
                        ) { Text("取消公开整本", color = look[Use.Bad]) }
                    }
                    notice?.let { Words(it, style(Voice.Ui, 12.5f, use = Use.Ink2), lines = 3) }
                }
            }
        },
        confirmButton = {
            val cur = detail
            if (cur != null) {
                TextButton(
                    enabled = !isWorking && (cur.summary.isPublic || chosenPaths.isNotEmpty()),
                    onClick = {
                        isWorking = true
                        scope.launch {
                            try {
                                val docs = cur.notes.filter { it.path in chosenPaths && it.canSelectForPublish }.map { it.path }
                                val updated = model.library.serverPutBook(
                                    place = target.place,
                                    localFolder = selectedFolder,
                                    docs = docs,
                                    auto = autoPublish,
                                    few = fewOnly,
                                    ifMatch = cur.etag,
                                )
                                adoptDetail(updated, resetChecks = true)
                                runCatching { books = model.library.serverListBooks(target.place) }
                                notice = "已更新公开文集"
                            } catch (err: ServerApiError) {
                                notice = err.message
                                if (err.isChanged) loadFolder(selectedFolder, resetChecks = true)
                            } catch (e: Exception) {
                                notice = e.message
                            } finally {
                                isWorking = false
                            }
                        }
                    },
                ) {
                    Text(if (cur.summary.isPublic) "保存并更新" else "公开所选篇目")
                }
            }
        },
        dismissButton = { TextButton(close) { Text("关闭") } },
    )
}

// MARK: - 3. 访客问题与未覆盖提问面板（一键插入 [[引用]]、状态切换、60 秒前台轮询）

@Composable
fun ServerQuestionsSheet(model: AppModel, initialPlace: PlaceID, close: () -> Unit) {
    val scope = rememberCoroutineScope()
    var activePlace by remember { mutableStateOf(initialPlace) }
    var tab by remember { mutableStateOf("waiting") }
    var questions by remember { mutableStateOf<List<ServerQuestionItem>>(emptyList()) }
    var gaps by remember { mutableStateOf<List<ServerGapItem>>(emptyList()) }
    var thread by remember { mutableStateOf<ServerQuestionThread?>(null) }
    var refs by remember { mutableStateOf<List<ServerQuestionRef>>(emptyList()) }
    var replyDraft by remember { mutableStateOf("") }
    var isSending by remember { mutableStateOf(false) }
    var notice by remember { mutableStateOf<String?>(null) }

    suspend fun loadThread(qid: String) {
        try {
            thread = model.library.serverGetQuestion(activePlace, qid)
            refs = runCatching { model.library.serverGetQuestionRefs(activePlace, qid) }.getOrDefault(emptyList())
        } catch (e: Exception) {
            notice = e.message
        }
    }

    suspend fun reloadList() {
        notice = null
        try {
            if (tab == "gaps") {
                gaps = model.library.serverListGaps(activePlace)
            } else {
                val filter = if (tab == "waiting") "waiting" else null
                val page = model.library.serverListQuestions(activePlace, filter)
                questions = page.questions
                val curId = thread?.id
                if (curId != null && questions.any { it.id == curId }) {
                    loadThread(curId)
                }
            }
            model.probeServerSites(only = activePlace)
        } catch (e: Exception) {
            notice = e.message
        }
    }

    LaunchedEffect(activePlace, tab) {
        reloadList()
        while (isActive) {
            delay(60_000L)
            reloadList()
        }
    }

    AlertDialog(
        onDismissRequest = close,
        title = {
            val siteName = model.serverSites[activePlace]?.name ?: "访客问题"
            Text(if (thread != null) "对话详情" else siteName)
        },
        text = {
            Column(Modifier.fillMaxWidth().heightIn(max = 480.dp), verticalArrangement = Arrangement.spacedBy(8.dp)) {
                val curThread = thread
                if (curThread != null) {
                    Row(Modifier.fillMaxWidth(), Arrangement.SpaceBetween, Alignment.CenterVertically) {
                        TextButton({ thread = null }) { Text("返回列表") }
                        Row(horizontalArrangement = Arrangement.spacedBy(4.dp)) {
                            TextButton({
                                scope.launch {
                                    runCatching {
                                        thread = model.library.serverSetQuestionState(activePlace, curThread.id, "solved", curThread.etag)
                                        reloadList()
                                    }.onFailure { notice = it.message }
                                }
                            }) { Text("已解决") }
                            TextButton({
                                scope.launch {
                                    runCatching {
                                        thread = model.library.serverSetQuestionState(activePlace, curThread.id, "spam", curThread.etag)
                                        reloadList()
                                    }.onFailure { notice = it.message }
                                }
                            }) { Text("垃圾", color = look[Use.Bad]) }
                        }
                    }
                    Words(curThread.question, style(Voice.Ui, 15f, 600), lines = 2)
                    LazyColumn(Modifier.weight(1f, fill = false).heightIn(max = 200.dp), verticalArrangement = Arrangement.spacedBy(6.dp)) {
                        items(curThread.messages.size) { idx ->
                            val msg = curThread.messages[idx]
                            Column(
                                Modifier.fillMaxWidth()
                                    .background(look[Use.Wash].copy(alpha = if (msg.mine) 0.7f else 0.35f), RoundedCornerShape(8.dp))
                                    .padding(10.dp),
                            ) {
                                Words(if (msg.mine) "站主" else "访客", style(Voice.Ui, 11.5f, 600, Use.Ink3))
                                Words(msg.text, style(Voice.Text, 13.5f), lines = 20)
                            }
                        }
                    }
                    if (refs.isNotEmpty()) {
                        LazyRow(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                            items(refs, { "${it.path}#${it.section.orEmpty()}" }) { ref ->
                                FilterChip(
                                    selected = false,
                                    onClick = {
                                        replyDraft = if (replyDraft.isEmpty() || replyDraft.endsWith(" ")) {
                                            replyDraft + ref.link
                                        } else {
                                            "$replyDraft ${ref.link}"
                                        }
                                    },
                                    label = { Text("插入 ${ref.link}") },
                                )
                            }
                        }
                    }
                    OutlinedTextField(
                        value = replyDraft,
                        onValueChange = { replyDraft = it },
                        modifier = Modifier.fillMaxWidth(),
                        label = { Text("Markdown 回复") },
                        maxLines = 4,
                    )
                } else {
                    Row(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                        FilterChip(tab == "waiting", { tab = "waiting" }, label = { Text("等着回") })
                        FilterChip(tab == "all", { tab = "all" }, label = { Text("全部") })
                        FilterChip(tab == "gaps", { tab = "gaps" }, label = { Text("没写到的") })
                    }
                    if (tab == "gaps") {
                        if (gaps.isEmpty()) {
                            Words("暂无访客搜不到的空白问题", style(Voice.Ui, 13.5f, use = Use.Ink2))
                        } else {
                            LazyColumn(Modifier.heightIn(max = 320.dp)) {
                                items(gaps, { it.question }) { gap ->
                                    Row(Modifier.fillMaxWidth().padding(vertical = 6.dp), Arrangement.SpaceBetween, Alignment.CenterVertically) {
                                        Column(Modifier.weight(1f)) {
                                            Words(gap.question, style(Voice.Ui, 14f, 550), lines = 2)
                                            Words("被搜过 ${gap.count} 次", style(Voice.Ui, 12f, use = Use.Ink3))
                                        }
                                        if (model.placeOf(activePlace)?.isReadOnly == false) {
                                            TextButton({
                                                scope.launch {
                                                    val clean = ImportNames.cleanSegment(gap.question, "访客提问")
                                                    val created = model.attempt {
                                                        model.library.create(activePlace, "", clean, "# ${gap.question}\n\n")
                                                    }
                                                    if (created != null) {
                                                        model.attempt { model.refresh() }
                                                        close()
                                                        model.show(created.id)
                                                    }
                                                }
                                            }) { Text("写一篇") }
                                        }
                                        TextButton({
                                            scope.launch {
                                                runCatching {
                                                    model.library.serverDeleteGap(activePlace, gap.question)
                                                    gaps = gaps.filterNot { it.question == gap.question }
                                                }.onFailure { notice = it.message }
                                            }
                                        }) { Text("忽略") }
                                    }
                                    Hairline()
                                }
                            }
                        }
                    } else {
                        if (questions.isEmpty()) {
                            Words("当前没有访客提问", style(Voice.Ui, 13.5f, use = Use.Ink2))
                        } else {
                            LazyColumn(Modifier.heightIn(max = 320.dp)) {
                                items(questions, { it.id }) { item ->
                                    Column(
                                        Modifier.fillMaxWidth()
                                            .clickable { scope.launch { loadThread(item.id) } }
                                            .padding(vertical = 8.dp),
                                        verticalArrangement = Arrangement.spacedBy(3.dp),
                                    ) {
                                        Row(Modifier.fillMaxWidth(), Arrangement.SpaceBetween) {
                                            Words(item.question, style(Voice.Ui, 14f, if (item.state == "waiting") 600 else 450), Modifier.weight(1f))
                                            Words(item.stateLabel, style(Voice.Ui, 12f, use = Use.Ink3))
                                        }
                                        Words(item.last.text, style(Voice.Ui, 12.5f, use = Use.Ink2), lines = 2)
                                    }
                                    Hairline()
                                }
                            }
                        }
                    }
                }
                Spacer(Modifier.height(2.dp))
                notice?.let { Words(it, style(Voice.Ui, 12.5f, use = Use.Ink2), lines = 3) }
            }
        },
        confirmButton = {
            val curThread = thread
            if (curThread != null) {
                TextButton(
                    enabled = !isSending && replyDraft.trim().isNotEmpty(),
                    onClick = {
                        val txt = replyDraft.trim()
                        isSending = true
                        scope.launch {
                            try {
                                thread = model.library.serverReplyQuestion(activePlace, curThread.id, txt, curThread.etag)
                                replyDraft = ""
                                reloadList()
                            } catch (err: ServerApiError) {
                                notice = err.message
                                if (err.isChanged) loadThread(curThread.id)
                            } catch (e: Exception) {
                                notice = e.message
                            } finally {
                                isSending = false
                            }
                        }
                    },
                ) { Text("发送回复") }
            }
        },
        dismissButton = { TextButton(close) { Text("关闭") } },
    )
}
