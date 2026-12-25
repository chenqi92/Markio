package com.welape.markio.places

import androidx.activity.compose.LocalActivity
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.runtime.snapshotFlow
import androidx.compose.ui.platform.LocalContext
import com.welape.markio.design.Use
import com.welape.markio.design.look
import com.welape.markio.library.LocalNetwork
import com.welape.markio.library.Place
import com.welape.markio.library.PlaceID
import com.welape.markio.library.Trouble
import com.welape.markio.model.AppModel
import com.welape.markio.model.PlaceTask
import com.welape.markio.model.disconnect
import com.welape.markio.platform.LocalAccess
import com.welape.markio.platform.giveUp
import com.welape.markio.platform.openAppSettings
import com.welape.markio.platform.rememberFolderPicker
import com.welape.markio.platform.rememberLocalAccess
import com.welape.markio.shell.NameDialog
import kotlinx.coroutines.flow.first

/** 来源的那几个弹窗。菜单一收，挂在上面的也跟着没了，所以都挂在最外面。 */
@Composable
fun Placing(model: AppModel) {
    val files = LocalContext.current.contentResolver
    /** 正给哪一处选文件夹，搬过去还是只换位置。选的时候应用在后面，可能被系统收走，要记着。 */
    var choosing by rememberSaveable { mutableStateOf<String?>(null) }
    /** 没有哪一处还用着它，权限就还回去。 */
    fun drop(tree: String) { if (model.places.none { (it.origin as? Place.Origin.Folder)?.tree == tree }) files.giveUp(tree) }

    /** 换到 [tree] 去。没换成的，权限也还回去；换没换成，要重新取一遍才知道。 */
    fun turn(tree: String, work: suspend () -> Unit) = model.run {
        try {
            work()
        } finally {
            model.refresh()
            drop(tree)
        }
    }
    fun move(place: Place, tree: String) = turn(tree) { model.library.relocate(place.id, tree) }

    /** 应用自己建的那一处，整个搬进用户选的文件夹。可能要很久，做到哪里在来源那一行看得到。 */
    fun rehome(place: Place, tree: String) = turn(tree) {
        model.moving += place.id
        try {
            model.library.rehome(place.id, tree)
        } finally {
            model.moving -= place.id
        }
    }

    // 断开了的、换了地方的，原来那个文件夹的权限也还回去。
    val trees = remember { HashSet<String>() }
    LaunchedEffect(model.places) {
        trees.forEach(::drop)
        trees.clear()
        model.places.mapNotNullTo(trees) { (it.origin as? Place.Origin.Folder)?.tree }
    }

    val folder = rememberFolderPicker { tree, _ ->
        val (what, id) = choosing?.split(' ') ?: return@rememberFolderPicker
        choosing = null
        // 应用刚被系统叫起来的时候，来源还没读出来。
        model.finish {
            snapshotFlow { model.isLoaded }.first { it }
            val place = model.placeOf(PlaceID.fromString(id))
            if (place == null) drop(tree) else if (what == HOME) rehome(place, tree) else model.run {
                // 多半是指错了地方的，先问一句。
                val overlap = try { model.library.overlap(place.id, tree) } catch (trouble: Trouble) { drop(tree); throw trouble }
                if (overlap.isDoubtful) model.placing = PlaceTask.Doubt(place, tree, overlap) else move(place, tree)
            }
        }
    }
    fun choose(what: String, place: Place) {
        choosing = "$what ${place.id}"
        model.placing = null
        folder()
    }

    val close = { model.placing = null }
    when (val task = model.placing) {
        null -> Unit
        is PlaceTask.Mend -> {
            val place = task.place
            when (place.origin) {
                Place.Origin.Own -> LaunchedEffect(task) { close(); model.run { model.library.refresh(place.id) } }
                is Place.Origin.Folder -> LaunchedEffect(task) { choose(MEND, place) }
                else -> {
                    // 点了头也还是这个窗口，不半路换成表单。
                    val isBarred = isBarred(model, place).let { remember(task) { it } }
                    val status = model.status[place.id]
                    when {
                        isBarred -> Barred(model, place, close)
                        status?.certificate != null -> CertificateSheet(model, status.certificate!!, place.id, close)
                        status?.refused != null -> LaunchedEffect(task) { close(); model.run { model.library.retry(place.id) } }
                        else -> RemoteSheet(model, PlaceKind.of(place.origin), place, close)
                    }
                }
            }
        }
        is PlaceTask.Settings -> PlaceSettingsSheet(model, task.place, close)
        is PlaceTask.Host -> PeerHostSheet(model, task.place, close)
        is PlaceTask.Rehome -> LaunchedEffect(task) { choose(HOME, task.place) }
        is PlaceTask.Rename -> NameDialog("改名", task.place.name, close) { name -> model.run { model.library.rename(task.place.id, name) } }
        is PlaceTask.Leave -> Ask("断开“${task.place.name}”？", "有 ${task.unsent} 个文件还没传上去，断开后只留在这台设备里。", "断开", Use.Bad, close) { close(); model.disconnect(task.place, isSure = true) }
        is PlaceTask.Doubt -> Ask(
            "“${task.place.name}”", "这里只找得到 ${task.overlap.known} 篇里的 ${task.overlap.found} 篇，还用这个文件夹吗？", "就用这个", Use.Accent, { close(); drop(task.tree) },
        ) { close(); move(task.place, task.tree) }
    }
    AskFirst(model)
    model.incomingConnect?.let { link ->
        if (model.placing == null) {
            val targetKind = when (link) {
                is com.welape.markio.library.ConnectLink.Peer -> PlaceKind.Peer
                is com.welape.markio.library.ConnectLink.WebDAV -> PlaceKind.WebDAV
            }
            RemoteSheet(model, targetKind, initialLink = link) { model.incomingConnect = null }
        }
    }
}

private const val MEND = "换"
private const val HOME = "搬"

@Composable
private fun Ask(title: String, text: String, name: String, use: Use, close: () -> Unit, act: () -> Unit) = AlertDialog(
    close, { TextButton(act) { Text(name, color = look[use]) } },
    dismissButton = { TextButton(close) { Text("取消") } }, title = { Text(title) }, text = { Text(text) },
)

private val Place.address get() = when (val origin = origin) {
    Place.Origin.Own, is Place.Origin.Folder, is Place.Origin.OneDrive, is Place.Origin.Dropbox,
    is Place.Origin.Baidu, is Place.Origin.Alipan -> null
    is Place.Origin.Peer -> origin.address
    is Place.Origin.WebDAV -> origin.address
    is Place.Origin.S3 -> origin.endpoint
    is Place.Origin.Git -> origin.address
}

/** 不是地址密码的事，是系统没让连本地网络。 */
@Composable
private fun isBarred(model: AppModel, place: Place) = LocalNetwork.BARRED in model.status[place.id]?.trouble.orEmpty() && !LocalAccess.isAllowed(LocalContext.current)

/** 再问一次。系统已经不肯替着问了，就带去设置里开。 */
@Composable
private fun Barred(model: AppModel, place: Place, close: () -> Unit) {
    val context = LocalContext.current
    val access = rememberLocalAccess()
    var isRefused by remember { mutableStateOf(false) }
    LaunchedEffect(place.id) {
        if (!access(place.address.orEmpty())) isRefused = true else {
            close()
            model.run { model.library.refresh(place.id) }
        }
    }
    if (isRefused) AlertDialog(
        close, { TextButton({ close(); context.openAppSettings() }) { Text("去设置") } },
        dismissButton = { TextButton(close) { Text("取消") } }, title = { Text(LocalNetwork.BARRED) },
    )
}

/** 早就连着的，系统升级以后第一次同步不成，替它问一次。明说过不让的不再问，等人自己来点。 */
@Composable
private fun AskFirst(model: AppModel) {
    val activity = LocalActivity.current ?: return
    val access = rememberLocalAccess()
    var isAsked by rememberSaveable { mutableStateOf(false) }
    val place = model.places.firstOrNull { it.address != null && isBarred(model, it) } ?: return
    LaunchedEffect(place.id) {
        if (isAsked || LocalAccess.isRefused(activity)) return@LaunchedEffect
        isAsked = true
        if (access(place.address.orEmpty())) model.run { model.library.refresh(place.id) }
    }
}
