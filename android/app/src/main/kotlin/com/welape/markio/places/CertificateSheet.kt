package com.welape.markio.places

import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.Spacer
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.foundation.text.selection.SelectionContainer
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.Button
import androidx.compose.material3.CircularProgressIndicator
import androidx.compose.material3.ExperimentalMaterial3Api
import androidx.compose.material3.ModalBottomSheet
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.material3.rememberModalBottomSheetState
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.unit.dp
import com.welape.markio.design.Glyph
import com.welape.markio.design.Icon
import com.welape.markio.design.Use
import com.welape.markio.design.Voice
import com.welape.markio.design.Words
import com.welape.markio.design.look
import com.welape.markio.design.style
import com.welape.markio.library.CertificateQuestion
import com.welape.markio.library.PlaceID
import com.welape.markio.library.ServerCertificate
import com.welape.markio.model.AppModel
import java.time.Instant
import java.time.ZoneId
import java.time.format.DateTimeFormatter
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.launch

private val DAY_FORMAT: DateTimeFormatter = DateTimeFormatter.ofPattern("yyyy-MM-dd")

/** 系统不信对面的证书时弹出的核对页：连接已在握手阶段断开，密码未发出。新旧公钥不一致时并排展示两张指纹。 */
@OptIn(ExperimentalMaterial3Api::class)
@Composable
fun CertificateSheet(
    model: AppModel,
    question: CertificateQuestion,
    place: PlaceID? = null,
    close: () -> Unit,
    onTrusted: (() -> Unit)? = null,
) = ModalBottomSheet(close, sheetState = rememberModalBottomSheetState(skipPartiallyExpanded = true)) {
    val scope = rememberCoroutineScope()
    var isTrusting by remember { mutableStateOf(false) }
    var trouble by remember { mutableStateOf<String?>(null) }
    val address = if (question.port == 443) question.host else "${question.host}:${question.port}"
    val isChanged = question.previous != null

    Column(
        Modifier.verticalScroll(rememberScrollState()).padding(horizontal = 24.dp).padding(bottom = 28.dp),
        Arrangement.spacedBy(12.dp),
    ) {
        Words(
            if (isChanged) "证书变了" else "核对证书",
            style(Voice.Heading, 20f, look.skin.type.headingWeight, Use.Heading),
        )
        SelectionContainer {
            Words(address, style(Voice.Mono, 15f, 600), lines = 2)
        }
        if (question.reasons.isNotEmpty()) {
            Words(
                question.reasons.joinToString("、"),
                style(Voice.Ui, 13.5f, use = if (isChanged) Use.Bad else Use.Need),
                lines = 3,
            )
        }

        val previous = question.previous
        if (previous != null) {
            BoxWithConstraints(Modifier.fillMaxWidth()) {
                if (maxWidth >= 560.dp) {
                    Row(Modifier.fillMaxWidth(), Arrangement.spacedBy(12.dp)) {
                        CertificateCard("现在这张", question.certificate, Use.Bad, Modifier.weight(1f))
                        CertificateCard("以前认的", previous, Use.Ink2, Modifier.weight(1f))
                    }
                } else {
                    Column(Arrangement.spacedBy(12.dp)) {
                        CertificateCard("现在这张", question.certificate, Use.Bad, Modifier.fillMaxWidth())
                        CertificateCard("以前认的", previous, Use.Ink2, Modifier.fillMaxWidth())
                    }
                }
            }
        } else {
            CertificateCard(null, question.certificate, Use.Ink, Modifier.fillMaxWidth())
        }

        trouble?.let { msg ->
            Row(Arrangement.spacedBy(8.dp), Alignment.CenterVertically) {
                Icon(Glyph.Trouble, use = Use.Bad, size = 18.dp)
                Words(msg, style(Voice.Ui, 13.5f, use = Use.Bad), lines = 4)
            }
        }

        Row(Modifier.fillMaxWidth().padding(top = 6.dp), Arrangement.spacedBy(10.dp, Alignment.End)) {
            TextButton(close, enabled = !isTrusting) { Text("断开") }
            Button(
                {
                    if (isChanged && place == null) {
                        trouble = "$address 换了证书，请到连着它的那一处来源里重新认"
                        return@Button
                    }
                    trouble = null
                    isTrusting = true
                    scope.launch {
                        try {
                            model.library.trust(question.certificate, question.host, question.port)
                            model.attempt { model.refresh() }
                            close()
                            onTrusted?.invoke()
                        } catch (stop: CancellationException) {
                            throw stop
                        } catch (err: Exception) {
                            trouble = err.message ?: "没认下来"
                        } finally {
                            isTrusting = false
                        }
                    }
                },
                enabled = !isTrusting,
            ) {
                if (isTrusting) {
                    CircularProgressIndicator(Modifier.size(16.dp), strokeWidth = 2.dp)
                    Spacer(Modifier.size(8.dp))
                }
                Text("就认这一张")
            }
        }
    }
}

@Composable
private fun CertificateCard(title: String?, cert: ServerCertificate, tint: Use, modifier: Modifier = Modifier) {
    val shape = RoundedCornerShape(look.skin.shape.radiusLarge)
    Column(
        modifier
            .background(look[Use.Page], shape)
            .border(1.dp, look[Use.Line], shape)
            .padding(14.dp),
        Arrangement.spacedBy(8.dp),
    ) {
        if (title != null) {
            Words(title, style(Voice.Ui, 13f, 600, tint))
        }
        if (cert.name.isNotEmpty()) {
            CertField("名称", cert.name, isMono = false)
        }
        if (cert.hosts.isNotEmpty()) {
            CertField("主机", cert.hosts.joinToString(", "), isMono = true)
        }
        Column(Arrangement.spacedBy(3.dp)) {
            Words("SHA-256 指纹", style(Voice.Ui, 12f, use = Use.Ink3))
            SelectionContainer {
                Words(cert.fingerprint, style(Voice.Mono, 12.5f, 500, tint), lines = 4)
            }
        }
        CertField("有效期", "${formatDay(cert.from)} 至 ${formatDay(cert.until)}", isMono = true)
    }
}

@Composable
private fun CertField(label: String, value: String, isMono: Boolean) {
    Column(Arrangement.spacedBy(2.dp)) {
        Words(label, style(Voice.Ui, 12f, use = Use.Ink3))
        SelectionContainer {
            Words(value, style(if (isMono) Voice.Mono else Voice.Ui, 13f), lines = 3)
        }
    }
}

private fun formatDay(instant: Instant): String =
    DAY_FORMAT.format(instant.atZone(ZoneId.systemDefault()))
