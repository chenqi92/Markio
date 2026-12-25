package com.welape.markio.places

import android.content.ClipData
import android.content.ClipboardManager
import android.net.Uri
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.ExperimentalLayoutApi
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.widthIn
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.AlertDialog
import androidx.compose.material3.Button
import androidx.compose.material3.Checkbox
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.FilterChip
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.rememberModalBottomSheetState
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
import androidx.compose.ui.text.input.KeyboardCapitalization
import androidx.compose.ui.text.input.KeyboardType
import androidx.compose.ui.text.input.PasswordVisualTransformation
import androidx.compose.ui.text.input.VisualTransformation
import androidx.compose.ui.unit.dp
import com.welape.markio.design.Glyph
import com.welape.markio.design.Icon
import com.welape.markio.design.Use
import com.welape.markio.design.Voice
import com.welape.markio.design.Words
import com.welape.markio.design.look
import com.welape.markio.design.style
import com.welape.markio.library.CertificateQuestion
import com.welape.markio.library.CloudFolder
import com.welape.markio.library.ConnectLink
import com.welape.markio.library.DavKind
import com.welape.markio.library.GitHost
import com.welape.markio.library.Likeness
import com.welape.markio.library.LocalNetwork
import com.welape.markio.library.PeerPairingSession
import com.welape.markio.library.PeerSAS
import com.welape.markio.library.Place
import com.welape.markio.library.PlaceID
import com.welape.markio.library.Trouble
import com.welape.markio.library.git.GitRepo
import com.welape.markio.library.signin.DeviceCode
import com.welape.markio.library.signin.Grant
import com.welape.markio.library.signin.Service
import com.welape.markio.library.signin.Services
import com.welape.markio.model.AppModel
import com.welape.markio.platform.browse
import com.welape.markio.platform.openAppSettings
import com.welape.markio.platform.rememberLocalAccess
import com.welape.markio.platform.signIn
import java.net.URI
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Job
import kotlinx.coroutines.launch

/** 统一连接页与改地址/重新登录页：支持设备直连、Git、OneDrive、Dropbox、百度网盘、阿里云盘、WebDAV、S3。 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun RemoteSheet(model: AppModel, initialKind: PlaceKind, old: Place? = null, close: () -> Unit) =
    ModalBottomSheet(close, sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true)) {
        RemoteForm(model, initialKind, old, null, close)
    }

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun RemoteSheet(
    model: AppModel,
    initialKind: PlaceKind,
    old: Place? = null,
    initialLink: ConnectLink,
    close: () -> Unit,
) = ModalBottomSheet(close, sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true)) {
    RemoteForm(model, initialKind, old, initialLink, close)
}

@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun RemoteSheet(model: AppModel, isS3: Boolean, old: Place? = null, close: () -> Unit) =
    RemoteSheet(model, if (isS3) PlaceKind.S3 else PlaceKind.WebDAV, old, close)

@Composable
fun RemoteForm(model: AppModel, isS3: Boolean, old: Place? = null, close: () -> Unit) =
    RemoteForm(model, if (isS3) PlaceKind.S3 else PlaceKind.WebDAV, old, null, close)

@OptIn(ExperimentalLayoutApi::class)
@Composable
fun RemoteForm(
    model: AppModel,
    initialKind: PlaceKind,
    old: Place? = null,
    initialLink: ConnectLink? = null,
    close: () -> Unit,
) {
    val dav = old?.origin as? Place.Origin.WebDAV
    val s3 = old?.origin as? Place.Origin.S3
    val git = old?.origin as? Place.Origin.Git
    val one = old?.origin as? Place.Origin.OneDrive
    val box = old?.origin as? Place.Origin.Dropbox
    val baidu = old?.origin as? Place.Origin.Baidu
    val alipan = old?.origin as? Place.Origin.Alipan
    val peer = old?.origin as? Place.Origin.Peer

    var kind by remember { mutableStateOf(old?.let { PlaceKind.of(it.origin) } ?: initialKind) }
    var name by remember { mutableStateOf("") }

    // 设备直连（双向 TLS + 六位码）
    val oldPeerHost = remember(peer) {
        peer?.address?.let { runCatching { URI(it) }.getOrNull() }?.let { u ->
            if (u.host != null && u.port > 0) "${u.host}:${u.port}" else ""
        }.orEmpty()
    }
    var peerHost by remember { mutableStateOf(oldPeerHost) }
    var peerExpectedSpki by remember { mutableStateOf(peer?.spki.orEmpty()) }
    var peerTicket by remember { mutableStateOf("") }
    var pairingSession by remember { mutableStateOf<PeerPairingSession?>(null) }
    var pairedOrigin by remember { mutableStateOf<Place.Origin.Peer?>(peer) }

    // Git
    var gitAddress by remember { mutableStateOf(git?.address.orEmpty()) }
    var gitBranch by remember { mutableStateOf(git?.branch.orEmpty()) }
    var gitFolder by remember { mutableStateOf(git?.path.orEmpty()) }
    var gitAuthor by remember { mutableStateOf(git?.author.orEmpty()) }
    var gitMail by remember { mutableStateOf(git?.mail.orEmpty()) }
    var usesGitToken by remember { mutableStateOf(git != null && GitHost.of(git.address)?.login == null) }
    var surveyedRepo by remember { mutableStateOf<GitRepo?>(null) }

    // 网盘 OAuth
    var isChina by remember { mutableStateOf(one?.isChina == true) }
    var customApp by remember { mutableStateOf("") }
    var grantSecret by remember { mutableStateOf("") }
    var deviceCode by remember { mutableStateOf<DeviceCode?>(null) }
    var cloudOrigin by remember { mutableStateOf<Place.Origin?>(one ?: box ?: baidu ?: alipan) }
    var cloudFolderLabel by remember { mutableStateOf(one?.path ?: box?.path ?: baidu?.path ?: alipan?.path.orEmpty()) }

    // WebDAV / S3
    var davKind by remember { mutableStateOf(DavKind.all.last()) }
    var address by remember { mutableStateOf(plain(dav?.address ?: s3?.endpoint.orEmpty())) }
    var user by remember { mutableStateOf(dav?.user ?: s3?.keyID ?: git?.user.orEmpty()) }
    var secret by remember { mutableStateOf("") }
    var region by remember { mutableStateOf(s3?.region ?: "us-east-1") }
    var bucket by remember { mutableStateOf(s3?.bucket.orEmpty()) }
    var prefix by remember { mutableStateOf(s3?.prefix.orEmpty()) }

    // 挑文件夹、证书、换地址对比
    var browsingRoot by remember { mutableStateOf<Place.Origin?>(null) }
    var certificate by remember { mutableStateOf<CertificateQuestion?>(null) }
    var retryAfterTrust by remember { mutableStateOf<(() -> Unit)?>(null) }
    var doubtful by remember { mutableStateOf<Triple<Place.Origin, String, Likeness>?>(null) }

    var trouble by remember { mutableStateOf<String?>(null) }
    val keepsSecret = old != null && PlaceKind.of(old.origin) == kind && model.status[old.id]?.kind != Trouble.Code.BadCredentials
    val context = LocalContext.current
    val access = rememberLocalAccess()
    var isBarred by remember { mutableStateOf(false) }
    var trying by remember { mutableStateOf<Job?>(null) }
    val scope = rememberCoroutineScope()

    fun applyConnectLink(link: ConnectLink) {
        trouble = null
        when (link) {
            is ConnectLink.Peer -> {
                kind = PlaceKind.Peer
                peerHost = link.host
                peerExpectedSpki = link.spki
                peerTicket = link.ticket
                pairingSession = null
                pairedOrigin = null
            }
            is ConnectLink.WebDAV -> {
                kind = PlaceKind.WebDAV
                davKind = DavKind.all.last()
                address = plain(link.address)
                if (link.user.isNotEmpty()) user = link.user
            }
        }
    }

    LaunchedEffect(initialLink) {
        if (initialLink != null) applyConnectLink(initialLink)
    }

    fun acceptGrant(grant: Grant) {
        grantSecret = grant.secret
        when (grant.serviceId) {
            "onedrive" -> { kind = PlaceKind.OneDrive; isChina = false }
            "onedrive-cn" -> { kind = PlaceKind.OneDrive; isChina = true }
            "dropbox" -> kind = PlaceKind.Dropbox
            "baidu" -> kind = PlaceKind.Baidu
            "alipan" -> kind = PlaceKind.Alipan
            "github", "gitlab" -> kind = PlaceKind.Git
        }
    }

    LaunchedEffect(Unit) {
        val pendingGrant = model.grant ?: model.library.freshGrant()
        if (pendingGrant != null) {
            model.grant = null
            acceptGrant(pendingGrant)
        } else {
            val waiting = model.library.waitingCode()
            if (waiting != null) {
                deviceCode = waiting
                trying = scope.launch {
                    try {
                        val got = model.library.signIn(waiting)
                        acceptGrant(got)
                    } catch (_: CancellationException) {
                    } catch (err: Exception) {
                        trouble = err.message
                    } finally {
                        deviceCode = null
                        trying = null
                    }
                }
            }
        }
    }

    LaunchedEffect(model.grant) {
        val arrived = model.grant ?: return@LaunchedEffect
        model.grant = null
        acceptGrant(arrived)
    }

    val detectedGitHost = remember(gitAddress) { GitHost.of(gitAddress) }
    val gitService = if (!usesGitToken) detectedGitHost?.login else null
    val driveService = when (kind) {
        PlaceKind.OneDrive -> if (isChina) Services.china else Services.find("onedrive")
        PlaceKind.Dropbox -> Services.find("dropbox")
        PlaceKind.Baidu -> Services.find("baidu")
        PlaceKind.Alipan -> Services.find("alipan")
        else -> null
    }

    val activeSecret: String = when (kind) {
        PlaceKind.Peer -> ""
        PlaceKind.OneDrive, PlaceKind.Dropbox, PlaceKind.Baidu, PlaceKind.Alipan -> grantSecret
        PlaceKind.Git -> if (gitService != null) grantSecret else secret
        else -> secret
    }

    val resolvedWebDavString: String? = remember(davKind, address, user) {
        if (davKind.id == "other") link(address)?.toString()
        else runCatching { davKind.address(address, user) }.getOrNull()
    }
    val s3Uri: URI? = remember(address) { link(address) }

    val currentOrigin: Place.Origin? = when (kind) {
        PlaceKind.Peer -> {
            val existing = pairedOrigin
            val trimmedHost = peerHost.trim()
            if (existing != null && ConnectLink.isValidHostPort(trimmedHost)) {
                val oldBase = "https://$oldPeerHost/dav/"
                if (peer != null && existing.address.startsWith(oldBase) && trimmedHost != oldPeerHost) {
                    val suffix = existing.address.removePrefix(oldBase)
                    existing.copy(address = "https://$trimmedHost/dav/$suffix")
                } else existing
            } else existing
        }
        PlaceKind.Git -> if (detectedGitHost == null) null else Place.Origin.Git(
            address = surveyedRepo?.origin?.address ?: gitAddress.trim(),
            branch = gitBranch.trim(),
            path = gitFolder.trim().trim('/'),
            user = user.trim(),
            author = gitAuthor.trim(),
            mail = gitMail.trim(),
        )
        PlaceKind.OneDrive -> (cloudOrigin as? Place.Origin.OneDrive) ?: Place.Origin.OneDrive(isChina = isChina)
        PlaceKind.Dropbox -> (cloudOrigin as? Place.Origin.Dropbox) ?: Place.Origin.Dropbox()
        PlaceKind.Baidu -> (cloudOrigin as? Place.Origin.Baidu) ?: Place.Origin.Baidu()
        PlaceKind.Alipan -> (cloudOrigin as? Place.Origin.Alipan) ?: Place.Origin.Alipan()
        PlaceKind.WebDAV -> if (resolvedWebDavString != null && user.isNotBlank()) Place.Origin.WebDAV(resolvedWebDavString, user.trim()) else null
        PlaceKind.S3 -> if (s3Uri != null && user.isNotBlank() && bucket.isNotBlank()) Place.Origin.S3("$s3Uri", region.trim(), bucket.trim(), prefix.trim(), user.trim()) else null
        PlaceKind.Folder -> null
    }

    val isReady = currentOrigin != null &&
        (kind == PlaceKind.Peer || keepsSecret || activeSecret.isNotEmpty()) &&
        !(kind == PlaceKind.Git && gitService == null && detectedGitHost?.needsUser == true && user.isBlank())
    val isFree = trying == null && deviceCode == null

    val isPlainHttp = when (kind) {
        PlaceKind.WebDAV -> resolvedWebDavString?.startsWith("http://", ignoreCase = true) == true
        PlaceKind.S3 -> s3Uri?.scheme == "http"
        PlaceKind.Git -> gitAddress.trim().startsWith("http://", ignoreCase = true)
        else -> false
    }

    fun pasteConnectLink() {
        val clip = context.getSystemService(ClipboardManager::class.java)
            ?.primaryClip?.getItemAt(0)?.coerceToText(context)?.toString()?.trim().orEmpty()
        val parsed = ConnectLink.parse(clip)
        if (parsed != null) {
            applyConnectLink(parsed)
        } else if (ConnectLink.isValidHostPort(clip)) {
            kind = PlaceKind.Peer
            peerHost = clip
            trouble = null
        } else {
            trouble = "剪贴板里没有识别到 Markio 连接码"
        }
    }

    fun startPeerPairing() {
        val cleanHost = peerHost.trim()
        if (!ConnectLink.isValidHostPort(cleanHost)) {
            trouble = "要填对面的地址和端口，如 192.168.1.18:48721"
            return
        }
        trouble = null
        trying = scope.launch {
            try {
                isBarred = !access("https://$cleanHost/dav/")
                if (isBarred) {
                    trouble = LocalNetwork.BARRED
                    return@launch
                }
                pairingSession = model.library.beginPeerPairing(
                    host = cleanHost,
                    expectedSpki = peerExpectedSpki.ifBlank { null },
                    ticket = peerTicket,
                )
            } catch (stop: CancellationException) {
                throw stop
            } catch (err: Exception) {
                trouble = err.message ?: "发起配对失败"
            } finally {
                trying = null
            }
        }
    }

    fun confirmPairing(session: PeerPairingSession, matched: Boolean) {
        trouble = null
        trying = scope.launch {
            try {
                val got = model.library.confirmPeerPairing(session, matched)
                pairingSession = null
                peerTicket = ""
                if (got != null) {
                    pairedOrigin = got
                    peerExpectedSpki = got.spki
                    if (name.isBlank() && session.remotePlace.isNotBlank()) {
                        name = session.remotePlace
                    }
                }
            } catch (stop: CancellationException) {
                throw stop
            } catch (err: Exception) {
                pairingSession = null
                trouble = err.message ?: "配对未完成"
            } finally {
                trying = null
            }
        }
    }

    fun startOAuth(service: Service) {
        trouble = null
        val appArg = if (service.app.isEmpty()) customApp.trim() else service.app
        trying = scope.launch {
            try {
                if (service.authorize == null && service.device != null) {
                    val code = model.library.askCode(service, appArg)
                    deviceCode = code
                    val got = model.library.signIn(code)
                    deviceCode = null
                    acceptGrant(got)
                } else {
                    model.signIn(service, appArg, context)
                }
            } catch (stop: CancellationException) {
                throw stop
            } catch (err: Exception) {
                deviceCode = null
                trouble = err.message ?: "登录没成"
            } finally {
                trying = null
            }
        }
    }

    fun surveyGit() {
        if (activeSecret.isEmpty()) {
            trouble = "请先登录或填令牌"
            return
        }
        trouble = null
        val repoOrigin = Place.Origin.Git(gitAddress.trim(), gitBranch.trim(), gitFolder.trim(), user.trim(), gitAuthor.trim(), gitMail.trim())
        trying = scope.launch {
            try {
                val got = model.library.survey(repoOrigin, activeSecret)
                surveyedRepo = got
                if (gitBranch.isEmpty()) gitBranch = got.origin.branch
            } catch (stop: CancellationException) {
                throw stop
            } catch (t: Trouble) {
                if (t.code == Trouble.Code.Untrusted && t.certificate != null) {
                    retryAfterTrust = ::surveyGit
                    certificate = t.certificate
                } else {
                    trouble = t.message
                }
            } catch (err: Exception) {
                trouble = err.message ?: "没能读取仓库"
            } finally {
                trying = null
            }
        }
    }

    fun runConnect(confirmedSame: Boolean? = null) {
        if (kind == PlaceKind.WebDAV && davKind.id != "other") {
            try {
                davKind.address(address, user)
            } catch (err: Exception) {
                trouble = err.message
                return
            }
        }
        val origin = currentOrigin ?: return
        trouble = null
        trying = scope.launch {
            try {
                val checkTarget = when (origin) {
                    is Place.Origin.Peer -> origin.address
                    is Place.Origin.WebDAV -> origin.address
                    is Place.Origin.S3 -> origin.endpoint
                    is Place.Origin.Git -> origin.address
                    else -> null
                }
                if (checkTarget != null) {
                    isBarred = !access(checkTarget)
                    if (isBarred) {
                        trouble = LocalNetwork.BARRED
                        return@launch
                    }
                }
                if (old != null) {
                    val isSame = if (confirmedSame != null) {
                        confirmedSame
                    } else {
                        val like = model.library.likeness(old.id, origin, activeSecret)
                        if (like.isDoubtful) {
                            doubtful = Triple(origin, activeSecret, like)
                            return@launch
                        }
                        like.isSame
                    }
                    model.library.reconnect(old.id, origin, activeSecret, isSamePlace = isSame)
                } else {
                    val defaultLabel = name.ifBlank {
                        when (kind) {
                            PlaceKind.Peer -> pairedOrigin?.device?.ifBlank { "另一台设备" } ?: "另一台设备"
                            PlaceKind.Git -> gitFolder.substringAfterLast('/').ifBlank {
                                gitAddress.trim().removeSuffix(".git").substringAfterLast('/').substringAfterLast(':').ifBlank { "Git" }
                            }
                            PlaceKind.OneDrive -> cloudFolderLabel.substringAfterLast('/').ifBlank { if (isChina) "OneDrive（世纪互联）" else "OneDrive" }
                            PlaceKind.Dropbox -> cloudFolderLabel.substringAfterLast('/').ifBlank { "Dropbox" }
                            PlaceKind.Baidu -> cloudFolderLabel.substringAfterLast('/').ifBlank { "百度网盘" }
                            PlaceKind.Alipan -> cloudFolderLabel.substringAfterLast('/').ifBlank { "阿里云盘" }
                            PlaceKind.S3 -> bucket.trim()
                            else -> if (davKind.id != "other") davKind.name else link(resolvedWebDavString.orEmpty())?.host ?: "WebDAV"
                        }
                    }
                    model.library.addRemote(defaultLabel, origin, activeSecret)
                }
                model.attempt { model.refresh() }
                close()
            } catch (stop: CancellationException) {
                throw stop
            } catch (t: Trouble) {
                if (t.code == Trouble.Code.Untrusted && t.certificate != null) {
                    retryAfterTrust = { runConnect(confirmedSame) }
                    certificate = t.certificate
                } else {
                    trouble = t.message
                }
            } catch (error: Exception) {
                trouble = error.message ?: "连不上"
            } finally {
                trying = null
            }
        }
    }

    Column(
        Modifier.imePadding().verticalScroll(rememberScrollState()).padding(horizontal = 24.dp).padding(bottom = 28.dp),
        Arrangement.spacedBy(10.dp),
    ) {
        Row(Modifier.fillMaxWidth(), Arrangement.SpaceBetween, Alignment.CenterVertically) {
            Words(old?.name ?: kind.title, style(Voice.Heading, 20f, look.skin.type.headingWeight, Use.Heading), Modifier.weight(1f))
            if (old == null) {
                TextButton({ pasteConnectLink() }, enabled = isFree) { Text("粘贴连接码") }
            }
        }

        if (old == null) {
            ProviderRow(selected = kind) { next ->
                if (kind != next) {
                    kind = next
                    trouble = null
                    deviceCode = null
                    cloudOrigin = null
                    cloudFolderLabel = ""
                }
            }
            Entry("名字", name, isFree, KeyboardType.Text) { name = it }
        }

        when (kind) {
            PlaceKind.Peer -> {
                Entry("对面地址和端口，如 192.168.1.18:48721", peerHost, isFree && pairingSession == null, KeyboardType.Uri) {
                    peerHost = it
                    if (old == null) pairedOrigin = null
                }
                val session = pairingSession
                if (session != null) {
                    Column(
                        Modifier
                            .fillMaxWidth()
                            .background(look[Use.Sunk], RoundedCornerShape(look.skin.shape.radius))
                            .border(1.5.dp, look[Use.Accent], RoundedCornerShape(look.skin.shape.radius))
                            .padding(16.dp),
                        Arrangement.spacedBy(10.dp),
                        Alignment.CenterHorizontally,
                    ) {
                        Words(session.remoteDevice, style(Voice.Ui, 14f, 600))
                        Words(PeerSAS.grouped(session.code), style(Voice.Mono, 28f, 700, Use.Accent))
                        Row(Arrangement.spacedBy(12.dp)) {
                            Button({ confirmPairing(session, matched = true) }, enabled = isFree) {
                                Text("两边数字一样")
                            }
                            TextButton({ confirmPairing(session, matched = false) }, enabled = isFree) {
                                Text("不一样", color = look[Use.Bad])
                            }
                        }
                    }
                } else if (pairedOrigin == null) {
                    Row(Modifier.fillMaxWidth(), Arrangement.SpaceBetween, Alignment.CenterVertically) {
                        Button(
                            { startPeerPairing() },
                            enabled = isFree && peerHost.isNotBlank(),
                        ) {
                            Text("发起配对")
                        }
                    }
                } else {
                    Row(Modifier.fillMaxWidth(), Arrangement.SpaceBetween, Alignment.CenterVertically) {
                        Row(Arrangement.spacedBy(8.dp), Alignment.CenterVertically) {
                            Icon(Glyph.Check, use = Use.Ok, size = 18.dp)
                            Words(pairedOrigin?.device?.ifBlank { "已核对六位短码" } ?: "已核对六位短码", style(Voice.Ui, 14f, use = Use.Ok))
                        }
                        Row(Arrangement.spacedBy(6.dp)) {
                            TextButton({ browsingRoot = currentOrigin }, enabled = isFree) { Text("挑文件夹…") }
                            if (old != null) {
                                TextButton({ pairedOrigin = null }, enabled = isFree) { Text("重新配对") }
                            }
                        }
                    }
                }
            }

            PlaceKind.Git -> {
                Entry("仓库地址", gitAddress, isFree, KeyboardType.Uri) {
                    gitAddress = it
                    surveyedRepo = null
                }
                if (detectedGitHost?.login != null) {
                    Row(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        FilterChip(selected = !usesGitToken, onClick = { usesGitToken = false }, label = { Text("登录") })
                        FilterChip(selected = usesGitToken, onClick = { usesGitToken = true }, label = { Text("令牌") })
                    }
                }
                if (gitService != null) {
                    OAuthBlock(
                        service = gitService,
                        customApp = customApp,
                        onAppChange = { customApp = it },
                        hasGrant = grantSecret.isNotEmpty(),
                        deviceCode = deviceCode,
                        isFree = trying == null,
                        onOpenPage = { runCatching { context.browse(it) }.onFailure { err -> trouble = err.message } },
                        onCopyCode = { codeText ->
                            context.getSystemService(ClipboardManager::class.java)
                                ?.setPrimaryClip(ClipData.newPlainText("code", codeText))
                        },
                        onCancelCode = { trying?.cancel(); trying = null; deviceCode = null },
                        onSignIn = { startOAuth(gitService) },
                    )
                } else {
                    if (detectedGitHost?.needsUser == true || detectedGitHost?.id == "own") {
                        Entry("用户名", user, isFree) { user = it }
                    }
                    Row(Modifier.fillMaxWidth(), Arrangement.spacedBy(8.dp), Alignment.CenterVertically) {
                        BoxField(Modifier.weight(1f)) {
                            Entry("令牌" + if (keepsSecret) "（空着就不改）" else "", secret, isFree, KeyboardType.Password) { secret = it }
                        }
                        detectedGitHost?.tokenPage?.let { page ->
                            TextButton({ runCatching { context.browse(page) }.onFailure { err -> trouble = err.message } }) {
                                Text("新建令牌")
                            }
                        }
                    }
                }

                val repo = surveyedRepo
                if (repo != null && repo.branches.isNotEmpty()) {
                    Words("分支", style(Voice.Ui, 13f, use = Use.Ink2))
                    FlowRow(horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                        repo.branches.forEach { b ->
                            FilterChip(selected = gitBranch == b, onClick = { gitBranch = b }, label = { Text(b) })
                        }
                    }
                } else {
                    Row(Modifier.fillMaxWidth(), Arrangement.SpaceBetween, Alignment.CenterVertically) {
                        BoxField(Modifier.weight(1f)) {
                            Entry("分支（空着用默认）", gitBranch, isFree) { gitBranch = it }
                        }
                        if (detectedGitHost != null && (activeSecret.isNotEmpty() || keepsSecret)) {
                            TextButton({ surveyGit() }, enabled = isFree) { Text("查看分支") }
                        }
                    }
                }
                Row(Modifier.fillMaxWidth(), Arrangement.spacedBy(8.dp), Alignment.CenterVertically) {
                    BoxField(Modifier.weight(1f)) {
                        Entry("文件夹（可不填）", gitFolder, isFree) { gitFolder = it }
                    }
                    if (currentOrigin != null && (activeSecret.isNotEmpty() || keepsSecret)) {
                        TextButton({
                            browsingRoot = Place.Origin.Git(gitAddress.trim(), gitBranch.trim(), "", user.trim(), gitAuthor.trim(), gitMail.trim())
                        }, enabled = isFree) { Text("挑…") }
                    }
                }
                Entry("提交名字（可不填）", gitAuthor, isFree, KeyboardType.Text) { gitAuthor = it }
                Entry("提交邮箱（可不填）", gitMail, isFree, KeyboardType.Email) { gitMail = it }
            }

            PlaceKind.OneDrive, PlaceKind.Dropbox, PlaceKind.Baidu, PlaceKind.Alipan -> {
                if (kind == PlaceKind.Baidu || kind == PlaceKind.Alipan) {
                    Notice(Glyph.Look, "只收不发，本地不直接改写网盘原件", Use.Ink2)
                }
                if (kind == PlaceKind.OneDrive) {
                    Row(
                        Modifier.clickable(enabled = isFree) {
                            isChina = !isChina
                            grantSecret = ""
                            cloudOrigin = null
                            cloudFolderLabel = ""
                        },
                        verticalAlignment = Alignment.CenterVertically,
                    ) {
                        Checkbox(
                            checked = isChina,
                            onCheckedChange = {
                                isChina = it
                                grantSecret = ""
                                cloudOrigin = null
                                cloudFolderLabel = ""
                            },
                            enabled = isFree,
                        )
                        Words("世纪互联", style(Voice.Ui, 14.5f))
                    }
                }
                if (driveService != null) {
                    OAuthBlock(
                        service = driveService,
                        customApp = customApp,
                        onAppChange = { customApp = it },
                        hasGrant = grantSecret.isNotEmpty(),
                        deviceCode = deviceCode,
                        isFree = trying == null,
                        onOpenPage = { runCatching { context.browse(it) }.onFailure { err -> trouble = err.message } },
                        onCopyCode = {},
                        onCancelCode = {},
                        onSignIn = { startOAuth(driveService) },
                    )
                }
                if (grantSecret.isNotEmpty() || keepsSecret) {
                    Row(Modifier.fillMaxWidth(), Arrangement.SpaceBetween, Alignment.CenterVertically) {
                        Words("文件夹：${cloudFolderLabel.ifBlank { "整个网盘" }}", style(Voice.Ui, 14f, use = Use.Ink2), Modifier.weight(1f))
                        TextButton({
                            browsingRoot = when (kind) {
                                PlaceKind.OneDrive -> Place.Origin.OneDrive(isChina = isChina)
                                PlaceKind.Dropbox -> Place.Origin.Dropbox()
                                PlaceKind.Baidu -> Place.Origin.Baidu()
                                else -> Place.Origin.Alipan()
                            }
                        }, enabled = isFree) { Text("挑文件夹…") }
                    }
                }
            }

            PlaceKind.WebDAV -> {
                FlowRow(horizontalArrangement = Arrangement.spacedBy(6.dp)) {
                    DavKind.all.forEach { preset ->
                        FilterChip(
                            selected = davKind.id == preset.id,
                            onClick = { davKind = preset; trouble = null },
                            label = { Text(preset.name) },
                        )
                    }
                }
                if (davKind.fixed == null) {
                    val addrLabel = if (davKind.id == "other") "地址，如 https://nas.local/dav/笔记" else "主机或地址"
                    Entry(addrLabel, address, isFree, KeyboardType.Uri) { address = it }
                }
                Entry("用户名", user, isFree) { user = it }
                Row(Modifier.fillMaxWidth(), Arrangement.spacedBy(8.dp), Alignment.CenterVertically) {
                    BoxField(Modifier.weight(1f)) {
                        Entry("密码" + if (keepsSecret) "（空着就不改）" else "", secret, isFree, KeyboardType.Password) { secret = it }
                    }
                    davKind.passwordPage?.let { page ->
                        TextButton({ runCatching { context.browse(page) }.onFailure { err -> trouble = err.message } }) {
                            Text("应用密码")
                        }
                    }
                }
                if (currentOrigin != null && (secret.isNotEmpty() || keepsSecret)) {
                    Row(Modifier.fillMaxWidth(), Arrangement.End) {
                        TextButton({ browsingRoot = currentOrigin }, enabled = isFree) { Text("挑文件夹…") }
                    }
                }
            }

            PlaceKind.S3 -> {
                Entry("服务地址", address, isFree, KeyboardType.Uri) { address = it }
                Entry("桶", bucket, isFree) { bucket = it }
                Row(Modifier.fillMaxWidth(), Arrangement.spacedBy(8.dp), Alignment.CenterVertically) {
                    BoxField(Modifier.weight(1f)) {
                        Entry("文件夹（可不填）", prefix, isFree) { prefix = it }
                    }
                    if (s3Uri != null && bucket.isNotBlank() && user.isNotBlank() && (secret.isNotEmpty() || keepsSecret)) {
                        TextButton({
                            browsingRoot = Place.Origin.S3("$s3Uri", region.trim(), bucket.trim(), "", user.trim())
                        }, enabled = isFree) { Text("挑…") }
                    }
                }
                Entry("区域", region, isFree) { region = it }
                Entry("Access Key", user, isFree) { user = it }
                Entry("Secret Key" + if (keepsSecret) "（空着就不改）" else "", secret, isFree, KeyboardType.Password) { secret = it }
            }

            PlaceKind.Folder -> Unit
        }

        if (isPlainHttp) Notice(Glyph.Unlocked, "这个地址没有加密，密码会被同一网络里的人看到", Use.Need)
        trouble?.let { Notice(Glyph.Trouble, it, Use.Bad) }

        Row(Modifier.fillMaxWidth().padding(top = 6.dp), Arrangement.spacedBy(10.dp, Alignment.End)) {
            if (isBarred) TextButton({ context.openAppSettings() }) { Text("去设置") }
            Button(
                { runConnect() },
                enabled = isReady && isFree,
            ) {
                if (trying != null && deviceCode == null) {
                    CircularProgressIndicator(Modifier.size(16.dp), strokeWidth = 2.dp)
                    Spacer(Modifier.size(10.dp))
                }
                Text("连接")
            }
        }
    }

    browsingRoot?.let { root ->
        CloudFolderDialog(
            model = model,
            root = root,
            place = if ((keepsSecret && activeSecret.isEmpty()) || root is Place.Origin.Peer) old?.id else null,
            secret = activeSecret,
            onClose = { browsingRoot = null },
            onUntrusted = { cert ->
                val resumeRoot = root
                browsingRoot = null
                retryAfterTrust = { browsingRoot = resumeRoot }
                certificate = cert
            },
            onPick = { picked ->
                browsingRoot = null
                when (picked) {
                    is Place.Origin.Peer -> pairedOrigin = picked
                    is Place.Origin.WebDAV -> {
                        davKind = DavKind.all.last()
                        address = plain(picked.address)
                    }
                    is Place.Origin.S3 -> prefix = picked.prefix
                    is Place.Origin.Git -> gitFolder = picked.path
                    is Place.Origin.OneDrive -> {
                        cloudOrigin = picked
                        cloudFolderLabel = picked.path
                    }
                    is Place.Origin.Dropbox -> {
                        cloudOrigin = picked
                        cloudFolderLabel = picked.path
                    }
                    is Place.Origin.Baidu -> {
                        cloudOrigin = picked
                        cloudFolderLabel = picked.path
                    }
                    is Place.Origin.Alipan -> {
                        cloudOrigin = picked
                        cloudFolderLabel = picked.path
                    }
                    else -> Unit
                }
            },
        )
    }

    certificate?.let { cert ->
        CertificateSheet(model, cert, old?.id, { certificate = null }) {
            val resume = retryAfterTrust
            retryAfterTrust = null
            resume?.invoke()
        }
    }

    doubtful?.let { (_, _, like) ->
        AlertDialog(
            onDismissRequest = { doubtful = null },
            confirmButton = {
                TextButton({
                    doubtful = null
                    runConnect(confirmedSame = false)
                }) { Text("换过去") }
            },
            dismissButton = { TextButton({ doubtful = null }) { Text("取消") } },
            title = { Text("确定换到这里吗？") },
            text = { Text("这里只找得到 ${like.known} 篇里的 ${like.found} 篇，换过去后会把两边合在一起。") },
        )
    }
}

@Composable
private fun BoxField(modifier: Modifier, content: @Composable () -> Unit) {
    Column(modifier) { content() }
}

/** 一排图标加名字，不写副标题。 */
@OptIn(ExperimentalLayoutApi::class)
@Composable
private fun ProviderRow(selected: PlaceKind, onSelect: (PlaceKind) -> Unit) {
    val providers = listOf(
        PlaceKind.Peer,
        PlaceKind.Git,
        PlaceKind.OneDrive,
        PlaceKind.Dropbox,
        PlaceKind.Baidu,
        PlaceKind.Alipan,
        PlaceKind.WebDAV,
        PlaceKind.S3,
    )
    FlowRow(
        Modifier.fillMaxWidth().padding(vertical = 2.dp),
        horizontalArrangement = Arrangement.spacedBy(6.dp),
        verticalArrangement = Arrangement.spacedBy(6.dp),
    ) {
        providers.forEach { item ->
            val isOn = selected == item
            val shape = RoundedCornerShape(look.skin.shape.radius)
            Column(
                Modifier
                    .widthIn(min = 72.dp)
                    .background(look[if (isOn) Use.Wash else Use.Page], shape)
                    .border(if (isOn) 1.5.dp else 1.dp, look[if (isOn) Use.Accent else Use.Line], shape)
                    .clickable { onSelect(item) }
                    .padding(horizontal = 10.dp, vertical = 8.dp),
                Arrangement.spacedBy(4.dp),
                Alignment.CenterHorizontally,
            ) {
                Icon(item.glyph, use = if (isOn) Use.Accent else Use.Ink2, size = 20.dp)
                Words(item.title, style(Voice.Ui, 11.5f, if (isOn) 600 else 450, if (isOn) Use.Accent else Use.Ink2))
            }
        }
    }
}

@Composable
private fun OAuthBlock(
    service: Service,
    customApp: String,
    onAppChange: (String) -> Unit,
    hasGrant: Boolean,
    deviceCode: DeviceCode?,
    isFree: Boolean,
    onOpenPage: (String) -> Unit,
    onCopyCode: (String) -> Unit,
    onCancelCode: () -> Unit,
    onSignIn: () -> Unit,
) {
    if (service.app.isEmpty()) {
        Row(Modifier.fillMaxWidth(), Arrangement.spacedBy(8.dp), Alignment.CenterVertically) {
            BoxField(Modifier.weight(1f)) {
                Entry("应用编号", customApp, isFree) { onAppChange(it) }
            }
            TextButton({ onOpenPage(service.register) }) { Text("去登记") }
        }
    }
    if (deviceCode != null) {
        Column(
            Modifier
                .fillMaxWidth()
                .background(look[Use.Sunk], RoundedCornerShape(look.skin.shape.radius))
                .padding(12.dp),
            Arrangement.spacedBy(8.dp),
        ) {
            Words(deviceCode.words, style(Voice.Mono, 20f, 700, Use.Accent))
            Row(Modifier.fillMaxWidth(), Arrangement.SpaceBetween, Alignment.CenterVertically) {
                Button({
                    onCopyCode(deviceCode.words)
                    onOpenPage(deviceCode.page)
                }) { Text("复制并打开网页") }
                TextButton(onCancelCode) { Text("取消") }
            }
        }
    } else {
        Row(Modifier.fillMaxWidth(), Arrangement.SpaceBetween, Alignment.CenterVertically) {
            Button(
                onSignIn,
                enabled = isFree && (service.app.isNotEmpty() || customApp.isNotBlank()),
            ) {
                Text(if (hasGrant) "重新登录" else "登录 ${service.name}")
            }
            if (hasGrant) {
                Icon(Glyph.Check, use = Use.Ok, size = 20.dp)
            }
        }
    }
}

@Composable
private fun CloudFolderDialog(
    model: AppModel,
    root: Place.Origin,
    place: PlaceID?,
    secret: String,
    onClose: () -> Unit,
    onUntrusted: (CertificateQuestion) -> Unit,
    onPick: (Place.Origin) -> Unit,
) {
    val scope = rememberCoroutineScope()
    var stack by remember { mutableStateOf<List<Pair<String, Place.Origin>>>(emptyList()) }
    var children by remember { mutableStateOf<List<CloudFolder>>(emptyList()) }
    var isLoading by remember { mutableStateOf(true) }
    var trouble by remember { mutableStateOf<String?>(null) }
    var newName by remember { mutableStateOf("") }
    var isCreating by remember { mutableStateOf(false) }

    val currentOrigin = stack.lastOrNull()?.second ?: root
    val currentTitle = stack.lastOrNull()?.first ?: "挑文件夹"

    fun load(target: Place.Origin) {
        isLoading = true
        trouble = null
        scope.launch {
            try {
                children = if (place != null) model.library.folders(target, place) else model.library.folders(target, secret)
            } catch (_: CancellationException) {
            } catch (t: Trouble) {
                if (t.code == Trouble.Code.Untrusted && t.certificate != null) onUntrusted(t.certificate)
                else trouble = t.message
            } catch (err: Exception) {
                trouble = err.message
            } finally {
                isLoading = false
            }
        }
    }

    LaunchedEffect(currentOrigin) { load(currentOrigin) }

    AlertDialog(
        onDismissRequest = onClose,
        confirmButton = {
            Button({ onPick(currentOrigin) }) {
                Text(if (stack.isEmpty()) "用整个目录" else "就用“$currentTitle”")
            }
        },
        dismissButton = {
            if (stack.isEmpty()) {
                TextButton(onClose) { Text("取消") }
            } else {
                TextButton({ stack = stack.dropLast(1) }) { Text("上一层") }
            }
        },
        title = { Text(currentTitle) },
        text = {
            Column(Modifier.verticalScroll(rememberScrollState()), Arrangement.spacedBy(8.dp)) {
                trouble?.let { Words(it, style(Voice.Ui, 13f, use = Use.Bad), lines = 3) }
                if (!currentOrigin.isAlwaysReadOnly) {
                    if (isCreating) {
                        Row(Modifier.fillMaxWidth(), Arrangement.spacedBy(8.dp), Alignment.CenterVertically) {
                            BoxField(Modifier.weight(1f)) {
                                Entry("新文件夹名字", newName, !isLoading, KeyboardType.Text) { newName = it }
                            }
                            TextButton({
                                val trimmed = newName.trim()
                                if (trimmed.isEmpty()) return@TextButton
                                isLoading = true
                                scope.launch {
                                    try {
                                        val made = if (place != null) model.library.makeFolder(trimmed, currentOrigin, place)
                                        else model.library.makeFolder(trimmed, currentOrigin, secret)
                                        isCreating = false
                                        newName = ""
                                        stack = stack + (made.name to made.origin)
                                    } catch (err: Exception) {
                                        trouble = err.message
                                        isLoading = false
                                    }
                                }
                            }, enabled = newName.isNotBlank() && !isLoading) { Text("建") }
                        }
                    } else {
                        TextButton({ isCreating = true }, enabled = !isLoading) { Text("新建文件夹") }
                    }
                }

                if (isLoading) {
                    CircularProgressIndicator(Modifier.size(22.dp).align(Alignment.CenterHorizontally), strokeWidth = 2.dp)
                } else if (children.isEmpty()) {
                    Words("这一层没有子文件夹", style(Voice.Ui, 13.5f, use = Use.Ink3))
                } else {
                    children.forEach { folder ->
                        Row(
                            Modifier
                                .fillMaxWidth()
                                .clickable { stack = stack + (folder.name to folder.origin) }
                                .padding(vertical = 8.dp),
                            Arrangement.spacedBy(10.dp),
                            Alignment.CenterVertically,
                        ) {
                            Icon(Glyph.Folder, use = Use.Accent, size = 20.dp)
                            Words(folder.name, style(Voice.Ui, 15f), Modifier.weight(1f))
                            Icon(Glyph.Next, use = Use.Ink3, size = 18.dp)
                        }
                    }
                }
            }
        },
    )
}

@Composable
private fun Entry(name: String, value: String, isEnabled: Boolean, type: KeyboardType = KeyboardType.Ascii, change: (String) -> Unit) = OutlinedTextField(
    value, change, Modifier.fillMaxWidth(), enabled = isEnabled, singleLine = true, label = { Text(name) },
    visualTransformation = if (type == KeyboardType.Password) PasswordVisualTransformation() else VisualTransformation.None,
    keyboardOptions = KeyboardOptions(KeyboardCapitalization.None, autoCorrectEnabled = type == KeyboardType.Text, keyboardType = type),
)

@Composable
private fun Notice(glyph: Glyph, text: String, use: Use) = Row(Modifier.padding(vertical = 4.dp), Arrangement.spacedBy(10.dp), Alignment.CenterVertically) {
    Icon(glyph, use = use, size = 20.dp)
    Words(text, style(Voice.Ui, 14f, use = use), lines = 4)
}

/** 存着的地址里中文是转过的，摆出来给人看的时候转回去。转回去就填不回原样的，照原样摆。 */
private fun plain(address: String) = Uri.decode(address).takeIf { "${link(it)}" == address } ?: address

/** 没写协议就当 https。中文路径先转好。 */
internal fun link(text: String): URI? {
    val clean = text.trim().ifEmpty { return null }
    return runCatching { URI(URI(if ("://" in clean) clean else "https://$clean").toASCIIString()) }.getOrNull()?.takeIf { it.host != null && it.scheme in listOf("http", "https") }
}
