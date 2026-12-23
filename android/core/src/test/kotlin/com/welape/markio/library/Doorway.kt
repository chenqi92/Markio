package com.welape.markio.library

import java.io.BufferedInputStream
import java.net.InetAddress
import java.net.ServerSocket
import java.net.Socket
import java.util.Collections
import kotlin.concurrent.thread
import kotlinx.coroutines.runBlocking
import okhttp3.HttpUrl.Companion.toHttpUrl

/** 本机端口上一个真的 HTTP 服务器，收到的请求交给假服务器去答。用它来试真的走网络的那一段。 */
internal class Doorway(private val server: Transport) : AutoCloseable {
    /** 回应送出去之前动点手脚。 */
    sealed interface Trick {
        data object None : Trick

        /** 说好这么长，只给前一半就挂断。 */
        data object HangUp : Trick

        /** 收了请求，不回话。 */
        data object Silent : Trick
        data class Redirect(val goal: String) : Trick
    }

    private val socket = ServerSocket(0, 64, InetAddress.getByName("127.0.0.1"))
    val port: Int = socket.localPort

    @Volatile var trick: (HttpRequest) -> Trick = { Trick.None }
    val seen: MutableList<HttpRequest> = Collections.synchronizedList(ArrayList())

    init {
        thread(isDaemon = true) {
            while (!socket.isClosed) {
                val client = try {
                    socket.accept()
                } catch (_: java.io.IOException) {
                    break
                }
                thread(isDaemon = true) {
                    try {
                        client.use(::serve)
                    } catch (_: java.io.IOException) {
                        // 对面先挂断了。
                    }
                }
            }
        }
    }

    override fun close() = socket.close()

    private fun serve(client: Socket) {
        val request = read(client) ?: return
        seen.add(request)
        val trick = trick(request)
        var reply = runBlocking { server.send(request) }
        var body = if (request.method == "HEAD") ByteArray(0) else reply.body
        when (trick) {
            Trick.None -> {}
            Trick.HangUp -> body = body.copyOf(body.size / 2)
            Trick.Silent -> return Thread.sleep(3_000)
            is Trick.Redirect -> {
                reply = HttpReply(302, mapOf("location" to trick.goal, "content-length" to "0"))
                body = ByteArray(0)
            }
        }
        val headers = HashMap(reply.headers)
        headers.putIfAbsent("content-length", "${reply.body.size}")
        // 204 不该有长度，有的系统见了会等下去。
        if (reply.status == 204) headers.remove("content-length")
        val head = "HTTP/1.1 ${reply.status} X\r\n" + headers.entries.joinToString("") { "${it.key}: ${it.value}\r\n" } + "connection: close\r\n\r\n"
        client.getOutputStream().apply {
            write(head.toByteArray() + body)
            flush()
        }
    }

    private fun read(client: Socket): HttpRequest? {
        val input = BufferedInputStream(client.getInputStream())
        fun line(): String? {
            val out = java.io.ByteArrayOutputStream()
            while (true) when (val byte = input.read()) {
                -1 -> return null
                '\n'.code -> return String(out.toByteArray()).trimEnd('\r')
                else -> out.write(byte)
            }
        }
        val (method, path) = (line() ?: return null).split(' ')
        val headers = LinkedHashMap<String, String>()
        while (true) {
            val line = line() ?: return null
            if (line.isEmpty()) break
            // 假服务器按约定的大小写去取。
            val name = line.substringBefore(':').split('-').joinToString("-") { it.lowercase().replaceFirstChar(Char::uppercase) }
            headers[name] = line.substringAfter(':').trim()
        }
        val size = headers["Content-Length"]?.toInt() ?: 0
        val body = input.readNBytes(size)
        if (body.size < size) return null
        return HttpRequest(method, "http://127.0.0.1:$port$path".toHttpUrl(), headers, body.takeIf { size > 0 })
    }
}
