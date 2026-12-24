package com.welape.markio.aide

import com.welape.markio.PlainSecrets
import com.welape.markio.ai.Assistant
import com.welape.markio.ai.Model
import com.welape.markio.ai.Shared
import java.io.BufferedInputStream
import java.io.ByteArrayOutputStream
import java.io.File
import java.io.IOException
import java.net.InetAddress
import java.net.ServerSocket
import java.net.Socket
import java.util.Collections
import java.util.concurrent.ConcurrentLinkedQueue
import java.util.concurrent.LinkedBlockingQueue
import kotlin.concurrent.thread
import kotlin.io.path.createTempDirectory
import kotlinx.coroutines.runBlocking
import org.json.JSONArray
import org.json.JSONObject

/** 本机端口上假装的一家，说什么、什么时候说都由测试定。绝不连真的。 */
class FakeModel : AutoCloseable {
    class Heard(val path: String, val key: String?, val words: String) {
        val body by lazy { JSONObject(words) }

        /** 最后一句问的是什么。 */
        val asked: String get() = body.getJSONArray("messages").let { it.getJSONObject(it.length() - 1).getString("content") }
        val hasTools get() = body.has("tools")
    }

    /** 一条正在说的回答。先排好说什么也行，边看边说也行。 */
    class Line(internal val status: Int = 200) {
        internal val parts = LinkedBlockingQueue<ByteArray>()
        fun raw(text: String) = apply { parts += text.toByteArray() }
        private fun event(value: JSONObject) = raw("data: $value\n\n")
        private fun delta(delta: JSONObject, why: String? = null) = event(JSONObject().put("choices", JSONArray().put(JSONObject().put("index", 0).put("delta", delta).put("finish_reason", why ?: JSONObject.NULL))))
        fun say(words: String) = delta(JSONObject().put("content", words))
        fun think(words: String) = delta(JSONObject().put("reasoning_content", words))
        fun call(name: String, vararg input: Pair<String, Any>, at: Int = 0) =
            delta(JSONObject().put("tool_calls", JSONArray().put(JSONObject().put("index", at).put("id", "c$at").put("type", "function").put("function", JSONObject().put("name", name).put("arguments", JSONObject(input.toMap()).toString())))))

        fun end(why: String = "stop", read: Int = 120, wrote: Int = 34) = apply {
            delta(JSONObject(), why)
            event(JSONObject().put("choices", JSONArray()).put("usage", JSONObject().put("prompt_tokens", read).put("completion_tokens", wrote)))
            raw("data: [DONE]\n\n").hang()
        }

        /** 不说完就断。 */
        fun hang() = apply { parts += ByteArray(0) }
    }

    private val socket = ServerSocket(0, 64, InetAddress.getByName("127.0.0.1"))
    val base = "http://127.0.0.1:${socket.localPort}/v1"
    val seen: MutableList<Heard> = Collections.synchronizedList(ArrayList())
    private val lines = ConcurrentLinkedQueue<Line>()
    var models = listOf("fake-large", "fake-small")

    /** 说的是同一件事的几个词，换算出来就靠在一起。 */
    var topics = emptyList<List<String>>()

    /** 换算到第几回就不回了，等着。 */
    @Volatile var stuck = Int.MAX_VALUE

    /** 换算的时候网断着；不断的话，回什么状态。 */
    @Volatile var isDown = false
    @Volatile var status = 200

    /** 写着这几个字的一段，换算的时候不收。 */
    @Volatile var refused: String? = null

    init {
        thread(isDaemon = true) {
            while (!socket.isClosed) {
                val client = try { socket.accept() } catch (_: IOException) { break }
                thread(isDaemon = true) { try { client.use(::serve) } catch (_: IOException) { } }
            }
        }
    }

    override fun close() = socket.close()
    fun next(line: Line = Line()) = line.also(lines::add)
    fun says(words: String) = next().say(words).end()
    fun fails(status: Int, message: String) = next(Line(status)).raw(JSONObject().put("error", JSONObject().put("message", message)).toString()).hang()

    private fun serve(client: Socket) {
        val input = BufferedInputStream(client.getInputStream())
        fun line(): String {
            val out = ByteArrayOutputStream()
            while (true) when (val byte = input.read()) { -1 -> throw IOException("断了"); '\n'.code -> return out.toByteArray().decodeToString().trimEnd('\r'); else -> out.write(byte) }
        }
        val path = line().split(' ')[1]
        val headers = generateSequence { line().ifEmpty { null } }.associate { it.substringBefore(':').lowercase() to it.substringAfter(':').trim() }
        val heard = Heard(path, headers["authorization"], input.readNBytes(headers["content-length"]?.toInt() ?: 0).decodeToString())
        seen += heard
        val isMeasuring = path.endsWith("/embeddings")
        if (isMeasuring && isDown) return
        val out = client.getOutputStream()
        if (isMeasuring) while (seen.count { it.path.endsWith("/embeddings") } >= stuck) Thread.sleep(20)
        val state = if (refused.let { it != null && it in heard.words }) 400 else status
        val reply = when {
            isMeasuring && state != 200 -> Line(state).raw("{}").hang()
            isMeasuring -> Line().raw(measured(heard.body.getJSONArray("input"))).hang()
            path.endsWith("/models") -> Line().raw(JSONObject().put("data", JSONArray(models.map { JSONObject().put("id", it) })).toString()).hang()
            else -> lines.poll() ?: Line(500).raw("没有排好的回应").hang()
        }
        out.write("HTTP/1.1 ${reply.status} X\r\ncontent-type: text/event-stream\r\nconnection: close\r\n\r\n".toByteArray())
        out.flush()
        while (true) {
            val part = reply.parts.take()
            if (part.isEmpty()) break
            out.write(part)
            out.flush()
        }
    }

    private fun measured(input: JSONArray) = JSONObject().put("data", JSONArray((0 until input.length()).map { at ->
        JSONObject().put("index", at).put("embedding", JSONArray(topics.map { words -> if (words.any { it in input.getString(at) }) 1.0 else 0.0 } + 0.2))
    })).toString()

    /** 选好了它的一份家底。`isAllowed` 是头一次发的那一句已经点过了。 */
    fun assistant(isAllowed: Boolean = true, home: File = createTempDirectory("aide").toFile()) = spare(home).also { one ->
        runBlocking {
            val own = Shared.providers.last { it.isLocal }
            one.choose(own)
            one.setBase(own, base)
            one.setKey(own, "sk-test")
            one.setModel(own, Model("fake-large", "fake-large", 60_000))
            if (isAllowed) one.allow(one.route()!!)
        }
    }
}

/** 什么都没选过的一份家底，放在临时文件夹里。 */
fun spare(home: File = createTempDirectory("aide").toFile()) = Assistant(home, PlainSecrets())
