package com.welape.markio.library

import java.io.IOException
import java.io.InterruptedIOException
import java.net.ConnectException
import java.net.NoRouteToHostException
import java.net.UnknownHostException
import java.net.UnknownServiceException
import java.security.cert.CertificateException
import java.util.concurrent.TimeUnit
import javax.net.ssl.HostnameVerifier
import javax.net.ssl.SSLHandshakeException
import javax.net.ssl.SSLPeerUnverifiedException
import javax.net.ssl.SSLSocketFactory
import javax.net.ssl.X509TrustManager
import kotlin.coroutines.resume
import kotlin.coroutines.resumeWithException
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.suspendCancellableCoroutine
import okhttp3.Call
import okhttp3.Callback
import okhttp3.Connection
import okhttp3.Dispatcher
import okhttp3.Dns
import okhttp3.EventListener
import okhttp3.Headers
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.RequestBody
import okhttp3.Response
import okio.Buffer
import okio.BufferedSink

/** 真的走网络。`patience` 是连上以后最多等多久没有动静，`mayReachLocal` 是系统让不让连本地网络里的机器。 */
internal class Web(
    timeout: Long = 30,
    private val most: Long = roomy(),
    names: Dns = Dns.SYSTEM,
    patience: Long = timeout,
    private val mayReachLocal: () -> Boolean = { true },
    vouched: Triple<SSLSocketFactory, X509TrustManager, HostnameVerifier>? = null,
) : Streaming, AutoCloseable {
    private val client = OkHttpClient.Builder()
        .dns { host -> names.lookup(host).also { if (LocalNetwork.isBarred(it) && !mayReachLocal()) throw Barred() } }
        .connectTimeout(timeout, TimeUnit.SECONDS).readTimeout(patience, TimeUnit.SECONDS).writeTimeout(timeout, TimeUnit.SECONDS)
        // 整个要多久不限：大文件慢慢来，半天没有动静才算断了。
        .followRedirects(false).followSslRedirects(false)
        .dispatcher(Dispatcher().apply { maxRequestsPerHost = 16 })
        .apply {
            if (vouched != null) {
                sslSocketFactory(vouched.first, vouched.second)
                hostnameVerifier(vouched.third)
            }
        }
        .build()

    override fun close() {
        client.dispatcher.executorService.shutdown()
        client.connectionPool.evictAll()
    }

    override suspend fun send(request: HttpRequest): HttpReply {
        val arriving = currentCoroutineContext()[ArrivingContext]?.tell
        return call(request) { take(it, arriving) }
    }

    override suspend fun stream(request: HttpRequest, begin: () -> Unit, most: Long?, take: (ByteArray, Int) -> Boolean): HttpReply {
        val arriving = currentCoroutineContext()[ArrivingContext]?.tell
        return call(request.with(headers = request.headers + ("Accept-Encoding" to "identity"))) { response ->
            if (!response.isSuccessful) take(response, null) else {
                begin()
                val expected = response.body.contentLength().takeIf { it >= 0 }
                val source = response.body.source()
                val bytes = ByteArray(16_384)
                var all = 0L
                while (true) {
                    val count = source.read(bytes)
                    if (count < 0 || !take(bytes, count)) break
                    all += count
                    arriving?.invoke(all, expected)
                    if (all > (most ?: this.most)) throw tooLarge("对面的回应")
                }
                HttpReply(response.code, headers(response))
            }
        }
    }

    private suspend fun call(request: HttpRequest, take: (Response) -> HttpReply): HttpReply {
        // 不先看一眼的话，系统只是不让包出去，要等很久才说连不上。
        if (LocalNetwork.isLocal(request.url.host) && !mayReachLocal()) throw explain(Barred(), false)
        val headers = Headers.Builder().add("User-Agent", "Markio")
        request.headers.forEach { (name, value) -> headers.addUnsafeNonAscii(name, value) }
        val call = client.newCall(Request.Builder().url(request.url).headers(headers.build()).method(request.method, body(request)).build())
        val contact = Contact()
        call.addEventListener(contact)
        return suspendCancellableCoroutine { done ->
            done.invokeOnCancellation { call.cancel() }
            call.enqueue(object : Callback {
                override fun onFailure(call: Call, e: IOException) = done.resumeWithException(explain(e, contact.isMade))

                override fun onResponse(call: Call, response: Response) {
                    val reply = try {
                        response.use(take)
                    } catch (error: IOException) {
                        return done.resumeWithException(explain(error, contact.isMade))
                    } catch (error: Throwable) {
                        // 收的那边出的错，不管是哪一种，都交给等着的人。漏在这个线程上，手机上整个应用就没了。
                        return done.resumeWithException(error)
                    }
                    done.resume(reply)
                }
            })
        }
    }

    /** 系统没让连本地网络。 */
    private class Barred : IOException("本地网络")

    /** 连上过没有。敲不开门，和进了门等不到回应，是两回事。 */
    private class Contact : EventListener() {
        @Volatile var isMade = false
            private set

        override fun connectionAcquired(call: Call, connection: Connection) {
            isMade = true
        }
    }

    private fun take(response: Response, arriving: ((Long, Long?) -> Unit)? = null): HttpReply {
        val expected = response.body.contentLength().takeIf { it >= 0 }
        // 一开头就说了太大的，一个字节都不用收。
        if (expected != null && expected > most) throw tooLarge("对面的文件")
        val source = response.body.source()
        val body = Buffer()
        while (source.read(body, 65_536) >= 0) {
            arriving?.invoke(body.size, expected)
            if (body.size > most) throw tooLarge("对面的文件")
        }
        return HttpReply(response.code, headers(response), body.readByteArray())
    }

    private fun headers(response: Response) = response.headers.names().associate { it.lowercase(java.util.Locale.ROOT) to response.headers.values(it).joinToString(", ") }

    private fun body(request: HttpRequest): RequestBody? =
        if (request.method == "GET" || request.method == "HEAD") null else request.cargo?.let(::Poured) ?: Once(request.body ?: ByteArray(0), isOneShot = request.method != "PROPFIND")

    /** 不整个放在内存里的，也只送一次。 */
    private class Poured(private val cargo: Cargo) : RequestBody() {
        override fun contentType() = null
        override fun contentLength() = cargo.size
        override fun isOneShot() = true
        override fun writeTo(sink: BufferedSink) = try {
            cargo.pour(sink.outputStream())
        } catch (error: IOException) {
            throw error
        } catch (error: Exception) {
            // 这一段在它的线程上，别的错误会把整个应用带倒。
            throw IOException(error.message, error)
        }
    }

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

        private fun explain(error: IOException, isMade: Boolean): Trouble {
            fun offline(text: String) = Trouble(Trouble.Code.Offline, text, error)
            val untrusted = generateSequence<Throwable>(error) { it.cause }
                .filterIsInstance<UntrustedCertificateException>()
                .firstOrNull()
            if (untrusted != null) {
                return Trouble(Trouble.Code.Untrusted, "系统不信“${untrusted.question.host}”的证书", error, certificate = untrusted.question)
            }
            return when {
                error is Barred -> Trouble(Trouble.Code.NoPermission, LocalNetwork.BARRED, error)
                error is UnknownHostException -> offline("找不到这台服务器，看看地址对不对")
                error is InterruptedIOException && isMade -> Trouble(Trouble.Code.Slow, "等了很久，服务器没有回应", error)
                error is ConnectException || error is NoRouteToHostException || error is InterruptedIOException -> offline("连不上这台服务器")
                error is SSLHandshakeException || error is SSLPeerUnverifiedException || error.cause is CertificateException ->
                    Trouble(Trouble.Code.BadServer, "服务器的证书有问题，不敢连", error)
                error is UnknownServiceException -> Trouble(Trouble.Code.BadServer, "连不上：系统不让用这种连接", error)
                else -> offline("网络断了")
            }
        }
    }
}
