package com.welape.markio.drawing

import android.annotation.SuppressLint
import android.content.Context
import android.graphics.Color
import android.graphics.RectF
import android.os.Handler
import android.os.Looper
import android.view.View
import android.webkit.JavascriptInterface
import android.webkit.RenderProcessGoneDetail
import android.webkit.WebResourceRequest
import android.webkit.WebResourceResponse
import android.webkit.WebSettings
import android.webkit.WebView
import android.webkit.WebViewClient
import java.io.ByteArrayInputStream
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import org.json.JSONObject

/** 用一张不上屏的网页画图表。程序是应用里带着的那一份，不连网，也看不到这台设备上的文件。 */
class WebArtist(private val context: Context) : DiagramArtist {
    private var web: WebView? = null

    /** 网页打开了没有。 */
    private var opening = CompletableDeferred<Unit>()
    private val answers = HashMap<Int, CompletableDeferred<String>>()
    private var count = 0
    private val main = Handler(Looper.getMainLooper())

    // 照这块屏的粗细画，小字才不糊。
    override suspend fun draw(source: String, day: String, night: String): DiagramDrawing? =
        ask({ DiagramLook.call(it, source, day, night, context.resources.displayMetrics.density.coerceIn(2f, 3f)) }) { DiagramLook.read(it).second }

    override suspend fun piece(svg: String, part: RectF, scale: Float): ByteArray? = ask({ DiagramLook.piece(it, svg, part, scale) }, DiagramLook::readPiece)

    /** 叫页面做一件事，等它回话。[call] 拿到的是编号。 */
    private suspend fun <T> ask(call: (Int) -> String, read: (String) -> T): T = withContext(Dispatchers.Main) {
        val web = ready()
        val id = ++count
        val answer = CompletableDeferred<String>().also { answers[id] = it }
        try {
            web.evaluateJavascript(call(id), null)
            val said = answer.await()
            withContext(Dispatchers.Default) { read(said) }
        } finally {
            answers -= id
        }
    }

    private suspend fun ready(): WebView {
        web?.let { opening.await(); return it }
        val program = withContext(Dispatchers.IO) { context.assets.open("diagrams/mermaid.min.js").bufferedReader().use { it.readText() } }
        web?.let { opening.await(); return it }
        val made = try { make() } catch (_: RuntimeException) { throw DiagramArtist.Missing() }
        val opened = CompletableDeferred<Unit>()
        opening = opened
        web = made
        val page = CompletableDeferred<Unit>()
        made.webViewClient = Guard { page.complete(Unit) }
        made.loadDataWithBaseURL(null, DiagramLook.PAGE, "text/html", "utf-8", null)
        page.await()
        // 末尾的零是免得它把整个程序当结果交回来。
        for (words in listOf("$program\n;0", DiagramLook.SCRIPT + ";0")) CompletableDeferred<Unit>().let { done -> made.evaluateJavascript(words) { done.complete(Unit) }; done.await() }
        opened.complete(Unit)
        return made
    }

    @SuppressLint("SetJavaScriptEnabled", "JavascriptInterface")
    private fun make() = WebView(WebView.getCurrentWebViewPackage()?.let { context } ?: throw DiagramArtist.Missing()).apply {
        with(settings) {
            javaScriptEnabled = true
            blockNetworkLoads = true
            allowFileAccess = false
            allowContentAccess = false
            domStorageEnabled = false
            cacheMode = WebSettings.LOAD_NO_CACHE
            setGeolocationEnabled(false)
            setSupportMultipleWindows(false)
            // 系统里把字调大了，图里的字不跟着：排的时候已经算进去了。
            textZoom = 100
        }
        setBackgroundColor(Color.TRANSPARENT)
        addJavascriptInterface(Host(), DiagramLook.HOST)
        // 不上屏的网页没有大小，量不出字有多宽。
        measure(View.MeasureSpec.makeMeasureSpec(1200, View.MeasureSpec.EXACTLY), View.MeasureSpec.makeMeasureSpec(900, View.MeasureSpec.EXACTLY))
        layout(0, 0, 1200, 900)
    }

    /** 页面里唯一够得着的一样：画完了说一声。 */
    private inner class Host {
        @JavascriptInterface
        fun done(answer: String) {
            val id = runCatching { JSONObject(answer).getInt("id") }.getOrNull() ?: return
            // 不上屏的视图不会替人传话，直接交给主线程。
            main.post { answers[id]?.complete(answer) }
        }
    }

    /** 什么都不许取，哪里都不许去。 */
    private inner class Guard(private val opened: () -> Unit) : WebViewClient() {
        override fun onPageFinished(view: WebView, url: String?) = opened()
        override fun shouldOverrideUrlLoading(view: WebView, request: WebResourceRequest) = true
        override fun shouldInterceptRequest(view: WebView, request: WebResourceRequest): WebResourceResponse? =
            if (request.url.scheme.let { it == "data" || it == "about" }) null else WebResourceResponse("text/plain", "utf-8", 403, "Forbidden", emptyMap(), ByteArrayInputStream(ByteArray(0)))

        /** 系统收回了内存，或者它自己垮了。应用不跟着垮，下次用到再开。 */
        override fun onRenderProcessGone(view: WebView, detail: RenderProcessGoneDetail): Boolean {
            if (view === web) rest()
            return true
        }
    }

    override fun rest() {
        val old = web ?: return
        web = null
        val gone = IllegalStateException("画图的网页没了")
        opening.completeExceptionally(gone)
        answers.values.toList().forEach { it.completeExceptionally(gone) }
        old.destroy()
    }
}
