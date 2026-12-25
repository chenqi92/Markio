package com.welape.markio.places

import android.content.ClipData
import android.content.ClipboardManager
import androidx.compose.foundation.Canvas
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Button
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.ModalBottomSheet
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
import androidx.compose.ui.draw.clip
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Size
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.Dp
import androidx.compose.ui.unit.dp
import com.welape.markio.design.Glyph
import com.welape.markio.design.Hairline
import com.welape.markio.design.Icon
import com.welape.markio.design.Use
import com.welape.markio.design.Voice
import com.welape.markio.design.Words
import com.welape.markio.design.digits
import com.welape.markio.design.look
import com.welape.markio.design.style
import com.welape.markio.library.PeerHostSnapshot
import com.welape.markio.library.PeerSAS
import com.welape.markio.library.Place
import com.welape.markio.library.QrCode
import com.welape.markio.model.AppModel
import com.welape.markio.model.short
import kotlin.math.ceil
import kotlinx.coroutines.delay
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch

/** 纯矢量绘制的二维码，带 4 格静区。 */
@Composable
fun QrCodeView(code: QrCode, side: Dp = 188.dp) {
    Canvas(
        Modifier
            .size(side)
            .clip(RoundedCornerShape(10.dp))
            .semantics { contentDescription = "连接二维码" },
    ) {
        val quiet = 4
        val total = (code.size + quiet * 2).toFloat()
        val cell = size.width / total
        drawRect(Color.White, Offset.Zero, size)
        val block = Size(ceil(cell), ceil(cell))
        for (y in 0 until code.size) {
            val row = code.modules[y]
            for (x in 0 until code.size) {
                if (row[x]) {
                    drawRect(
                        color = Color.Black,
                        topLeft = Offset((x + quiet) * cell, (y + quiet) * cell),
                        size = block,
                    )
                }
            }
        }
    }
}

/** 把这一处本机文件夹当成正本，让另一台设备经双向 TLS + 六位短码直连同步。 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun PeerHostSheet(model: AppModel, initialPlace: Place, close: () -> Unit) =
    ModalBottomSheet(close, sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true)) {
        val placeId = initialPlace.id
        val place = model.placeOf(placeId) ?: initialPlace
        val scope = rememberCoroutineScope()
        val context = LocalContext.current

        var snap by remember { mutableStateOf(PeerHostSnapshot()) }
        var trouble by remember { mutableStateOf<String?>(null) }
        var copied by remember { mutableStateOf(false) }

        LaunchedEffect(placeId) {
            try {
                val cur = model.library.peerHostStatus(placeId)
                snap = if (cur.isRunning) cur else model.library.openPeerPairing(placeId)
            } catch (err: Exception) {
                trouble = err.message ?: "打不开直连服务"
            }
            while (isActive) {
                delay(500)
                runCatching { model.library.peerHostStatus(placeId) }.onSuccess { snap = it }
            }
        }

        Column(
            Modifier.imePadding().verticalScroll(rememberScrollState()).padding(horizontal = 24.dp).padding(bottom = 28.dp),
            Arrangement.spacedBy(14.dp),
        ) {
            Row(Modifier.fillMaxWidth(), Arrangement.SpaceBetween, Alignment.CenterVertically) {
                Words("让别的设备连“${place.name}”", style(Voice.Heading, 19f, look.skin.type.headingWeight, Use.Heading), Modifier.weight(1f))
                if (snap.isRunning) {
                    TextButton({
                        scope.launch {
                            runCatching { model.library.stopPeerHost(placeId) }.onSuccess { snap = it }
                        }
                    }) {
                        Text("停用", color = look[Use.Bad])
                    }
                } else {
                    Button({
                        trouble = null
                        scope.launch {
                            try {
                                snap = model.library.openPeerPairing(placeId)
                            } catch (err: Exception) {
                                trouble = err.message
                            }
                        }
                    }) {
                        Text("开启")
                    }
                }
            }

            if (snap.cooldownSeconds > 0) {
                Row(
                    Modifier
                        .fillMaxWidth()
                        .background(look[Use.Sunk], RoundedCornerShape(look.skin.shape.radius))
                        .padding(12.dp),
                    Arrangement.spacedBy(10.dp),
                    Alignment.CenterVertically,
                ) {
                    Icon(Glyph.Trouble, use = Use.Need, size = 20.dp)
                    Words("配对核对失败次数太多，${snap.cooldownSeconds} 秒后再试", digits(14f, Use.Need))
                }
            }

            val pendingCode = snap.pendingCode
            val pendingSession = snap.pendingSession
            if (pendingCode != null && pendingSession != null) {
                Column(
                    Modifier
                        .fillMaxWidth()
                        .background(look[Use.Sunk], RoundedCornerShape(look.skin.shape.radius))
                        .border(1.5.dp, look[Use.Accent], RoundedCornerShape(look.skin.shape.radius))
                        .padding(16.dp),
                    Arrangement.spacedBy(10.dp),
                    Alignment.CenterHorizontally,
                ) {
                    Words(snap.pendingPeerName?.ifBlank { "另一台设备" } ?: "另一台设备", style(Voice.Ui, 14f, 600))
                    Words(PeerSAS.grouped(pendingCode), style(Voice.Mono, 28f, 700, Use.Accent))
                    if (snap.hostApproved) {
                        Words("已确认，等对面点“两边数字一样”…", style(Voice.Ui, 13.5f, use = Use.Ink2))
                    } else {
                        Row(Arrangement.spacedBy(12.dp)) {
                            Button({
                                scope.launch {
                                    try {
                                        snap = model.library.approvePeerPairing(placeId, pendingSession, matched = true)
                                    } catch (err: Exception) {
                                        trouble = err.message
                                    }
                                }
                            }) {
                                Text("两边数字一样")
                            }
                            TextButton({
                                scope.launch {
                                    runCatching { model.library.approvePeerPairing(placeId, pendingSession, matched = false) }
                                        .onSuccess { snap = it }
                                }
                            }) {
                                Text("不一样", color = look[Use.Bad])
                            }
                        }
                    }
                }
            } else if (snap.isRunning) {
                if (snap.isAcceptingPairing) {
                    val qrLink = snap.qrLink
                    val qrCode = remember(qrLink) { qrLink?.let { runCatching { QrCode.encode(it) }.getOrNull() } }
                    Column(
                        Modifier
                            .fillMaxWidth()
                            .background(look[Use.Sunk], RoundedCornerShape(look.skin.shape.radius))
                            .padding(16.dp),
                        Arrangement.spacedBy(10.dp),
                        Alignment.CenterHorizontally,
                    ) {
                        if (qrCode != null) {
                            QrCodeView(qrCode)
                        }
                        snap.addresses.forEach { ip ->
                            Words("$ip:${snap.port}", style(Voice.Mono, 13.5f, use = Use.Ink2))
                        }
                        Row(Arrangement.spacedBy(10.dp)) {
                            if (qrLink != null) {
                                TextButton({
                                    context.getSystemService(ClipboardManager::class.java)
                                        ?.setPrimaryClip(ClipData.newPlainText("markio-connect", qrLink))
                                    copied = true
                                }) {
                                    Text(if (copied) "已复制连接码" else "复制连接码")
                                }
                            }
                            TextButton({
                                scope.launch {
                                    runCatching { model.library.closePeerPairing(placeId) }.onSuccess { snap = it }
                                }
                            }) {
                                Text("收起配对码")
                            }
                        }
                    }
                } else {
                    Row(
                        Modifier
                            .fillMaxWidth()
                            .background(look[Use.Sunk], RoundedCornerShape(look.skin.shape.radius))
                            .padding(horizontal = 14.dp, vertical = 10.dp),
                        Arrangement.SpaceBetween,
                        Alignment.CenterVertically,
                    ) {
                        Column(Arrangement.spacedBy(2.dp)) {
                            snap.addresses.forEach { ip ->
                                Words("$ip:${snap.port}", style(Voice.Mono, 13.5f))
                            }
                        }
                        TextButton({
                            copied = false
                            scope.launch {
                                try {
                                    snap = model.library.openPeerPairing(placeId)
                                } catch (err: Exception) {
                                    trouble = err.message
                                }
                            }
                        }) {
                            Text("配对新设备")
                        }
                    }
                }
            }

            trouble?.let {
                Row(Arrangement.spacedBy(8.dp), Alignment.CenterVertically) {
                    Icon(Glyph.Trouble, use = Use.Bad, size = 18.dp)
                    Words(it, style(Voice.Ui, 13.5f, use = Use.Bad), lines = 3)
                }
            }

            if (snap.peers.isNotEmpty()) {
                Hairline()
                Words("已配对设备", style(Voice.Ui, 13.5f, 550, Use.Ink2))
                snap.peers.forEach { peer ->
                    Row(
                        Modifier.fillMaxWidth().padding(vertical = 4.dp),
                        Arrangement.SpaceBetween,
                        Alignment.CenterVertically,
                    ) {
                        Column(Modifier.weight(1f), Arrangement.spacedBy(2.dp)) {
                            Words(peer.name, style(Voice.Ui, 15f, 550))
                            Words("${peer.spki.take(12)} · ${peer.added.short()}", style(Voice.Mono, 12f, use = Use.Ink3))
                        }
                        TextButton({
                            scope.launch {
                                runCatching { model.library.removePairedPeer(peer.spki, placeId) }.onSuccess { snap = it }
                            }
                        }) {
                            Text("移除", color = look[Use.Bad])
                        }
                    }
                }
            }
        }
    }
