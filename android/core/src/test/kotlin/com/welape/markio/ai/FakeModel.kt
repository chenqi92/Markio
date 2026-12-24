package com.welape.markio.ai

import com.welape.markio.text.fieldsOf
import com.welape.markio.text.plain
import java.io.BufferedInputStream
import java.io.IOException
import java.net.InetAddress
import java.net.ServerSocket
import java.net.Socket
import java.util.Collections
import java.util.concurrent.ConcurrentLinkedQueue
import java.util.concurrent.CountDownLatch
import kotlin.concurrent.thread
import org.json.JSONObject

/** 本机端口上假装的一家。照排好的先后一次给一个回应，收到过什么都记着。绝不连真的。 */
class FakeModel : AutoCloseable {
    class Heard(val method: String, val path: String, val headers: Map<String, String>, val words: String) {
        @Suppress("UNCHECKED_CAST") val body: Map<String, Any?> by lazy { plain(JSONObject(words)) as Map<String, Any?> }
        val messages: List<Map<String, Any?>> get() = (body["messages"] as List<*>).map(::fieldsOf)
    }

    /** 一次回应。`parts` 是分几次送的字节；`isHeld` 是送完了不挂断，等 [release]；`isBroken` 是送完就断，不说完。 */
    class Reply(val status: Int = 200, val headers: Map<String, String> = emptyMap(), val parts: List<ByteArray>, val isHeld: Boolean = false, val isBroken: Boolean = false)

    private val socket = ServerSocket(0, 64, InetAddress.getByName("127.0.0.1"))
    val base = "http://127.0.0.1:${socket.localPort}/v1"
    val seen: MutableList<Heard> = Collections.synchronizedList(ArrayList())
    private val replies = ConcurrentLinkedQueue<(Heard) -> Reply>()

    /** 排好的先后之外，看着请求随时回的。返回空的就照排好的来。 */
    @Volatile var always: ((Heard) -> Reply?)? = null

    /** 对面先挂断了几次。 */
    @Volatile var hangups = 0
    private var gate = CountDownLatch(1)

    init {
        thread(isDaemon = true) {
            while (!socket.isClosed) {
                val client = try { socket.accept() } catch (_: IOException) { break }
                thread(isDaemon = true) { try { client.use(::serve) } catch (_: IOException) { hangups++ } }
            }
        }
    }

    fun next(reply: (Heard) -> Reply) = apply { replies += reply }
    fun release() { gate.countDown(); gate = CountDownLatch(1) }
    override fun close() { gate.countDown(); socket.close() }

    /** 说这几截话，然后停。 */
    fun says(vararg words: String, why: String = "stop", usage: Pair<Int, Int>? = 12 to 9) = next { Reply(parts = words.map { event(mapOf("content" to it)) } + end(why, usage)) }
    fun calls(vararg calls: Pair<String, Map<String, Any?>>, words: String = "") = next {
        Reply(parts = listOfNotNull(words.ifEmpty { null }?.let { event(mapOf("content" to it)) }) + calls.mapIndexed { at, (name, input) ->
            event(mapOf("tool_calls" to listOf(mapOf("index" to at, "id" to "c$at", "type" to "function", "function" to mapOf("name" to name, "arguments" to JSONObject(input).toString())))))
        } + end("tool_calls", 20 to 5))
    }
    fun fails(status: Int, message: String = "", headers: Map<String, String> = emptyMap()) = next { Reply(status, headers, listOf(JSONObject(mapOf("error" to mapOf("message" to message))).toString().toByteArray())) }

    private fun serve(client: Socket) {
        val input = BufferedInputStream(client.getInputStream())
        fun line(): String {
            val out = java.io.ByteArrayOutputStream()
            while (true) when (val byte = input.read()) { -1 -> throw IOException("断了"); '\n'.code -> return out.toByteArray().decodeToString().trimEnd('\r'); else -> out.write(byte) }
        }
        val (method, path) = line().split(' ')
        val headers = generateSequence { line().ifEmpty { null } }.associate { it.substringBefore(':').lowercase() to it.substringAfter(':').trim() }
        val heard = Heard(method, path, headers, input.readNBytes(headers["content-length"]?.toInt() ?: 0).decodeToString())
        seen += heard
        val hold = gate
        val reply = always?.invoke(heard) ?: (replies.poll() ?: { Reply(500, parts = listOf("没有排好的回应".toByteArray())) })(heard)
        val out = client.getOutputStream()
        // 用分块的写法，断在半路对面才看得出来。
        out.write(("HTTP/1.1 ${reply.status} X\r\n" + reply.headers.entries.joinToString("") { "${it.key}: ${it.value}\r\n" } + "transfer-encoding: chunked\r\nconnection: close\r\n\r\n").toByteArray())
        for (part in reply.parts) if (part.isNotEmpty()) { out.write("${part.size.toString(16)}\r\n".toByteArray() + part + "\r\n".toByteArray()); out.flush() }
        if (reply.isHeld) {
            hold.await()
            // 对面要是已经挂断了，这里会写不进去。
            repeat(20) { out.write("4\r\n: \n\n\r\n".toByteArray()); out.flush(); Thread.sleep(5) }
        }
        if (!reply.isBroken) out.write("0\r\n\r\n".toByteArray())
        out.flush()
    }

    companion object {
        fun event(delta: Map<String, Any?>, why: String? = null) = ("data: " + JSONObject(mapOf("choices" to listOf(mapOf("index" to 0, "delta" to delta, "finish_reason" to (why ?: JSONObject.NULL))))) + "\n\n").toByteArray()
        fun end(why: String, usage: Pair<Int, Int>?) = listOfNotNull(
            event(emptyMap(), why), usage?.let { ("data: " + JSONObject(mapOf("choices" to emptyList<Any>(), "usage" to mapOf("prompt_tokens" to it.first, "completion_tokens" to it.second))) + "\n\n").toByteArray() }, "data: [DONE]\n\n".toByteArray(),
        )
    }
}
