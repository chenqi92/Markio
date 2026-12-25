package com.welape.markio.editor

import android.content.Context
import android.graphics.Bitmap
import android.net.Uri
import android.provider.DocumentsContract
import com.welape.markio.design.Look
import com.welape.markio.design.Skin
import com.welape.markio.design.Use
import com.welape.markio.drawing.DiagramDrawing
import com.welape.markio.library.Trouble
import com.welape.markio.math.WebMath
import com.welape.markio.model.AppModel
import com.welape.markio.model.editor
import com.welape.markio.text.WebPage
import com.welape.markio.text.webSafe
import java.io.ByteArrayOutputStream
import java.io.IOException
import java.util.Base64
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext

/** 写成自成一份的一个网页：样式、图片、公式的字体都装在里面，没有脚本，也不带账号块。 */
object Exporter {
    /** 系统新建文件时的名字，不能用的字换成空格。 */
    fun name(editor: Editor) = editor.card.name.map { if (it in "/\\:*?\"<>|\n") ' ' else it }.joinToString("").trim().take(80).ifEmpty { editor.card.stem } + ".html"

    /** `style` 是和服务端发布时同一份的样式。 */
    suspend fun page(editor: Editor, style: String): String {
        val (text, skin) = editor.draft.text to editor.page.skin
        val needs = withContext(Dispatchers.Default) { WebPage.needs(text) }
        val pictures = needs.pictures.associateWith { picture(editor, it) }
        val diagrams = HashMap<String, DiagramDrawing?>()
        for (source in needs.diagrams) diagrams[source] = editor.model.diagrams.drawing(source, skin, skin.type.size)
        return withContext(Dispatchers.Default) {
            val body = WebPage(text, pictures::get, { diagrams[it]?.run { "<div class=\"day\">$svg</div><div class=\"night\">$svgDark</div>" } }).body()
            val slots = skin.slots.run { listOf("title" to title, "quote" to quote, "link" to link, "table" to table, "digits" to digits) }.joinToString(" ") { (name, value) -> "data-$name=\"$value\"" }
            """
<!doctype html>
<html lang="zh-CN" $slots>
<head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1">
<meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'; img-src data: https: http:; font-src data:; base-uri 'none'; form-action 'none'">
<title>${editor.card.name.webSafe}</title>
<style>
${variables(skin)}
${if ("<math" in body) WebMath.sheet() else ""}
$style
$SCREEN
</style>
</head>
<body><main class="doc">
$body</main></body>
</html>
""".trimStart()
        }
    }

    /** 放进网页里的样子。太大的照片缩一缩。站外的留着地址，取不到的只剩说明。 */
    private suspend fun picture(editor: Editor, target: String): WebPage.Sight? {
        if ("://" in target) return null
        val library = editor.model.library
        return try {
            val path = library.locate(target, editor.doc) ?: return null
            val bytes = library.read(path, editor.card.place)
            withContext(Dispatchers.Default) {
                val kind = KINDS[path.substringAfterLast('.', "").lowercase()]
                if (kind != null && bytes.size < 3_000_000) return@withContext address(kind, bytes)
                val photo = Pictures.read(path, bytes) as? Pictures.Sight.Photo ?: return@withContext null
                address("jpeg", ByteArrayOutputStream().also { photo.image.compress(Bitmap.CompressFormat.JPEG, 86, it) }.toByteArray())
            }
        } catch (stop: CancellationException) {
            throw stop
        } catch (_: Exception) {
            null
        }
    }

    private fun address(kind: String, bytes: ByteArray) = WebPage.Sight.Address("data:image/$kind;base64,${Base64.getEncoder().encodeToString(bytes)}")

    /** 主题变成样式里的变量，名字和服务端的一样。 */
    private fun variables(skin: Skin): String {
        fun fonts(names: List<String>) = names.joinToString(",") { if (' ' in it) "\"$it\"" else it }
        fun colors(isDark: Boolean) = Look(skin, isDark).let { look -> Use.entries.joinToString(";") { "--${it.key}:#%06x".format(look.argb(it) and 0xFFFFFF) } }
        // 一个字体都没装的机器上，代码也要等宽；中文的排在后面。
        val mono = skin.fonts.mono.filter { it !in skin.fonts.ui && it != "monospace" } + listOf("ui-monospace", "Menlo", "Consolas", "monospace")
        val type = skin.type
        val values = listOf(
            "f-text" to fonts(skin.fonts.text), "f-heading" to fonts(skin.fonts.heading), "f-ui" to fonts(skin.fonts.ui), "f-mono" to fonts(mono), "size" to "${type.size}px", "lead" to "${type.leading}", "measure" to "${type.measure}",
            "hw" to "${type.headingWeight}", "title" to "${type.titleSize}px", "track" to "${type.tracking}em", "ui2" to "13px", "lw" to "${skin.line.value}px", "r" to "${skin.shape.radius.value}px", "R" to "${skin.shape.radiusLarge.value}px",
        )
        return ":root{color-scheme:light;${values.joinToString(";") { (name, value) -> "--$name:$value" }};${colors(false)}}@media(prefers-color-scheme:dark){:root{color-scheme:dark;${colors(true)}}}"
    }

    private val KINDS = mapOf("png" to "png", "jpg" to "jpeg", "jpeg" to "jpeg", "gif" to "gif", "webp" to "webp", "avif" to "avif", "bmp" to "bmp", "svg" to "svg+xml")
    private const val SCREEN = "*{box-sizing:border-box;scrollbar-width:thin;scrollbar-color:var(--scrollbar-thumb) var(--scrollbar-track)}" +
        "html{--scrollbar-thumb:color-mix(in srgb,var(--ink2,currentColor) 38%,transparent);--scrollbar-track:transparent}@media(prefers-contrast:more){html{--scrollbar-thumb:var(--ink,currentColor)}}" +
        "@supports not (scrollbar-color:auto){*{scrollbar-width:auto}::-webkit-scrollbar{width:5px;height:5px}::-webkit-scrollbar-track,::-webkit-scrollbar-corner{background:var(--scrollbar-track)}::-webkit-scrollbar-thumb{background:var(--scrollbar-thumb);border-radius:999px}}" +
        "body{margin:0;background:var(--page);color:var(--ink);-webkit-font-smoothing:antialiased}" +
        ".doc mark{background:var(--mark);color:inherit}.doc .syn-k{color:var(--k1)}.doc .syn-f{color:var(--k3)}.doc .syn-c{color:var(--k5)}.doc .mk-diagram{margin:1.2em 0}.doc figure.mk-diagram{text-align:center}.doc .mk-diagram svg{max-width:100%;height:auto}" +
        ".doc{margin:0 auto;padding:clamp(28px,7vw,72px) 22px 96px;max-width:calc(var(--measure)*var(--size) + 44px)}.night{display:none}@media(prefers-color-scheme:dark){.day{display:none}.night{display:block}}"
}

/** 写到人挑的那个地方。写到一半不成的，不留半个文件。 */
fun AppModel.export(uri: Uri, context: Context) = finish {
    val editor = editor ?: return@finish
    val style = withContext(Dispatchers.IO) { context.assets.open("web/doc.css").bufferedReader().use { it.readText() } }
    val data = Exporter.page(editor, style).toByteArray()
    withContext(Dispatchers.IO) {
        try {
            context.contentResolver.openOutputStream(uri, "wt")?.use { it.write(data) } ?: throw IOException()
        } catch (error: Exception) {
            if (error !is IOException && error !is SecurityException) throw error
            runCatching { DocumentsContract.deleteDocument(context.contentResolver, uri) }
            throw Trouble(Trouble.Code.Other, "网页没写进去，换个地方再试一次")
        }
    }
    said = "网页写好了"
}
