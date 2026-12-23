package com.welape.markio.places

import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.imePadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Button
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.OutlinedTextField
import androidx.compose.material3.Text
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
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
import com.welape.markio.library.Place
import com.welape.markio.model.AppModel
import java.net.URI
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Job
import kotlinx.coroutines.launch

/** 连一个 WebDAV 或者 S3。连得上才加进来，连不上就说清楚差在哪里。 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun RemoteSheet(model: AppModel, isS3: Boolean, close: () -> Unit) =
    ModalBottomSheet(close, sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true)) { RemoteForm(model, isS3, close) }

@Composable
fun RemoteForm(model: AppModel, isS3: Boolean, close: () -> Unit) {
    var name by remember { mutableStateOf("") }
    var address by remember { mutableStateOf("") }
    var user by remember { mutableStateOf("") }
    var secret by remember { mutableStateOf("") }
    var region by remember { mutableStateOf("us-east-1") }
    var bucket by remember { mutableStateOf("") }
    var prefix by remember { mutableStateOf("") }
    var trouble by remember { mutableStateOf<String?>(null) }
    var trying by remember { mutableStateOf<Job?>(null) }
    val scope = rememberCoroutineScope()

    val url = remember(address) { link(address) }
    val isReady = url != null && user.isNotBlank() && secret.isNotEmpty() && (!isS3 || bucket.isNotBlank())
    val isFree = trying == null
    Column(Modifier.imePadding().verticalScroll(rememberScrollState()).padding(horizontal = 24.dp).padding(bottom = 28.dp), Arrangement.spacedBy(10.dp)) {
        Words(if (isS3) "S3" else "WebDAV", style(Voice.Heading, 20f, look.skin.type.headingWeight, Use.Heading), Modifier.padding(bottom = 4.dp))
        Entry("名字", name, isFree, KeyboardType.Text) { name = it }
        Entry(if (isS3) "服务地址" else "地址，如 https://nas.local/dav/笔记", address, isFree, KeyboardType.Uri) { address = it }
        if (isS3) {
            Entry("桶", bucket, isFree) { bucket = it }
            Entry("文件夹（可不填）", prefix, isFree) { prefix = it }
            Entry("区域", region, isFree) { region = it }
        }
        Entry(if (isS3) "Access Key" else "用户名", user, isFree) { user = it }
        Entry(if (isS3) "Secret Key" else "密码", secret, isFree, KeyboardType.Password) { secret = it }
        if (url?.scheme == "http") Notice(Glyph.Unlocked, "这个地址没有加密，密码会被同一网络里的人看到", Use.Need)
        trouble?.let { Notice(Glyph.Trouble, it, Use.Bad) }
        Row(Modifier.fillMaxWidth().padding(top = 6.dp), Arrangement.End) {
            Button(
                {
                    trouble = null
                    trying = scope.launch {
                        try {
                            val origin = if (isS3) Place.Origin.S3("$url", region.trim(), bucket.trim(), prefix.trim(), user.trim()) else Place.Origin.WebDAV("$url", user.trim())
                            model.library.addRemote(name.ifBlank { if (isS3) bucket else url?.host ?: "WebDAV" }, origin, secret)
                            model.attempt { model.refresh() }
                            close()
                        } catch (stop: CancellationException) {
                            throw stop
                        } catch (error: Exception) {
                            trouble = error.message ?: "连不上"
                        } finally {
                            trying = null
                        }
                    }
                },
                enabled = isReady && isFree,
            ) {
                if (!isFree) {
                    CircularProgressIndicator(Modifier.size(16.dp), strokeWidth = 2.dp)
                    Spacer(Modifier.size(10.dp))
                }
                Text("连接")
            }
        }
    }
}

@Composable
private fun Entry(name: String, value: String, isEnabled: Boolean, type: KeyboardType = KeyboardType.Ascii, change: (String) -> Unit) = OutlinedTextField(
    value, change, Modifier.fillMaxWidth(), enabled = isEnabled, singleLine = true, label = { Text(name) },
    visualTransformation = if (type == KeyboardType.Password) PasswordVisualTransformation() else VisualTransformation.None,
    // 填地址、用户名这些，别自作主张改大小写。
    keyboardOptions = KeyboardOptions(KeyboardCapitalization.None, autoCorrectEnabled = type == KeyboardType.Text, keyboardType = type),
)

@Composable
private fun Notice(glyph: Glyph, text: String, use: Use) = Row(Modifier.padding(vertical = 4.dp), Arrangement.spacedBy(10.dp), Alignment.CenterVertically) {
    Icon(glyph, use = use, size = 20.dp)
    Words(text, style(Voice.Ui, 14f, use = use), lines = 4)
}

/** 没写协议就当 https。中文路径先转好。 */
internal fun link(text: String): URI? {
    val clean = text.trim().ifEmpty { return null }
    return runCatching { URI(URI(if ("://" in clean) clean else "https://$clean").toASCIIString()) }.getOrNull()?.takeIf { it.host != null && it.scheme in listOf("http", "https") }
}
