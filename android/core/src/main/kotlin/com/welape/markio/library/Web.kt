package com.welape.markio.library

import java.io.IOException
import java.io.InterruptedIOException
import java.net.ConnectException
import java.net.NoRouteToHostException
import java.net.UnknownHostException
import java.net.UnknownServiceException
import java.security.cert.CertificateException
import java.util.concurrent.TimeUnit
import javax.net.ssl.SSLHandshakeException
import javax.net.ssl.SSLPeerUnverifiedException
import kotlin.coroutines.resume
import kotlin.coroutines.resumeWithException
import kotlinx.coroutines.suspendCancellableCoroutine
import okhttp3.Call
import okhttp3.Callback
import okhttp3.Dispatcher
import okhttp3.Headers
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.RequestBody
import okhttp3.Response
import okio.Buffer
import okio.BufferedSink

/** 真的走网络。 */
internal class Web(timeout: Long = 30, private val most: Long = roomy()) : Transport, AutoCloseable {
    private val client = OkHttpClient.Builder()
        .connectTimeout(timeout, TimeUnit.SECONDS).readTimeout(timeout, TimeUnit.SECONDS).writeTimeout(timeout, TimeUnit.SECONDS)
        .callTimeout(600, TimeUnit.SECONDS)
        .followRedirects(false).followSslRedirects(false)
        .dispatcher(Dispatcher().apply { maxRequestsPerHost = 16 })
        .build()

    override fun close() {
        client.dispatcher.executorService.shutdown()
        client.connectionPool.evictAll()
    }

    override suspend fun send(request: HttpRequest): HttpReply {
        val headers = Headers.Builder().add("User-Agent", "Markio")
        request.headers.forEach { (name, value) -> headers.addUnsafeNonAscii(name, value) }
        val call = client.newCall(Request.Builder().url(request.url).headers(headers.build()).method(request.method, body(request)).build())
        return suspendCancellableCoroutine { done ->
            done.invokeOnCancellation { call.cancel() }
            call.enqueue(object : Callback {
                override fun onFailure(call: Call, e: IOException) = done.resumeWithException(explain(e))

                override fun onResponse(call: Call, response: Response) {
                    val reply = try {
                        response.use(::take)
                    } catch (error: IOException) {
                        return done.resumeWithException(explain(error))
                    } catch (trouble: Trouble) {
                        return done.resumeWithException(trouble)
                    }
                    done.resume(reply)
                }
            })
        }
    }

    private fun take(response: Response): HttpReply {
        // 一开头就说了太大的，一个字节都不用收。
        if (response.body.contentLength() > most) throw tooLarge("对面的文件")
        val source = response.body.source()
        val body = Buffer()
        while (source.read(body, 65_536) >= 0) if (body.size > most) throw tooLarge("对面的文件")
        val headers = response.headers.names().associate { it.lowercase(java.util.Locale.ROOT) to response.headers.values(it).joinToString(", ") }
        return HttpReply(response.code, headers, body.readByteArray())
    }

    private fun body(request: HttpRequest): RequestBody? =
        if (request.method == "GET" || request.method == "HEAD") null else Once(request.body ?: ByteArray(0), isOneShot = request.method != "PROPFIND")

    /** 写的、删的只送一次：断在半路时对面可能已经收了，自己悄悄再送一遍就说不清成没成了。 */
    private class Once(private val data: ByteArray, private val isOneShot: Boolean) : RequestBody() {
        override fun contentType() = null
        override fun contentLength() = data.size.toLong()
        override fun isOneShot() = isOneShot
        override fun writeTo(sink: BufferedSink) {
            sink.write(data)
        }
    }

    companion object {
        /** 再大的不收，免得把内存撑满。手机给一个应用的内存不多。 */
        fun roomy(): Long = minOf(512L shl 20, Runtime.getRuntime().maxMemory() / 4)

        fun tooLarge(what: String) = Trouble(Trouble.Code.TooLarge, "${what}太大，这台设备放不下")

        private fun explain(error: IOException): Trouble {
            fun offline(text: String) = Trouble(Trouble.Code.Offline, text, error)
            return when {
                error is UnknownHostException -> offline("找不到这台服务器，看看地址对不对")
                error is ConnectException || error is NoRouteToHostException -> offline("连不上这台服务器")
                error is InterruptedIOException -> offline("等了很久，服务器没有回应")
                error is SSLHandshakeException || error is SSLPeerUnverifiedException || error.cause is CertificateException ->
                    Trouble(Trouble.Code.BadServer, "服务器的证书有问题，不敢连", error)
                error is UnknownServiceException -> Trouble(Trouble.Code.BadServer, "连不上：系统不让用这种连接", error)
                else -> offline("网络断了")
            }
        }
    }
}
