package com.welape.markio.ai

import com.welape.markio.library.HttpRequest
import com.welape.markio.library.LocalNetwork
import com.welape.markio.library.Streaming
import com.welape.markio.library.Trouble
import com.welape.markio.library.Json
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.channels.ProducerScope
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.buffer
import kotlinx.coroutines.flow.channelFlow
import okhttp3.HttpUrl
import okhttp3.HttpUrl.Companion.toHttpUrlOrNull

/** 发到哪里：哪一家，什么地址，哪个模型。 */
class Route internal constructor(val provider: Provider, val base: String, val model: Model, internal val key: String?) {
    private val url = base.toHttpUrlOrNull()

    /** 给人看的主机名。 */
    val host: String get() = url?.host ?: base

    /** 问过一次就不再问的那个地址，端口不同算两处。 */
    val address: String get() = address(base)
    val source: Source get() = Source(provider.id, model.id)

    companion object {
        fun address(base: String): String = base.toHttpUrlOrNull()?.let { "${it.scheme}://${it.host}:${it.port}" } ?: base
    }
}

/** 发出去的只有这一个口子，它只收 [Cleaned]。`rest` 是再试之前歇几秒。 */
internal class Sender(private val web: Streaming, private val rest: suspend (Int) -> Unit = { delay(it * 1_000L) }) {
    /** 边来边给。不想要了就取消，连接当场断开。最后一件总是 [Heard.End]。 */
    fun send(route: Route, ask: Ask): Flow<Heard> = channelFlow { run(route, ask) }.buffer(Channel.UNLIMITED)

    private suspend fun ProducerScope<Heard>.run(route: Route, ask: Ask) {
        val letter = Letter.of(route.provider, route.base, route.key, ask)
        fun failed(failure: Failure) = trySend(Heard.End(How.FAILED, Turn.Said(route.source, ""), failure))
        val request = HttpRequest("POST", letter.url.toHttpUrlOrNull() ?: return Unit.also { failed(Failure.of(404, "")) }, letter.headers, Json.write(letter.body).toByteArray())
        var tries = 0
        while (true) {
            var end: Heard.End? = null
            val reader = Reader(route.provider.wire, route.source) { if (it is Heard.End) end = it else trySend(it) }
            var isAnswered = false
            val failure = try {
                val reply = web.stream(request, { isAnswered = true }) { bytes, count -> reader.feed(bytes, count); !reader.isOver }
                if (reply.isDone) reader.finish()
                if (reply.isDone) null else Failure.of(reply.status, reply.body.decodeToString(), reply.headers["retry-after"], tries)
            } catch (trouble: Trouble) {
                // 对面已经接下了，断了、等太久都不自己再发一遍：那是又一次花钱，笔记也又出去一回。
                if (isAnswered) null.also { reader.cut(if (trouble.code == Trouble.Code.Offline) null else failure(trouble)) } else failure(trouble, tries)
            }
            if (failure == null) return Unit.also { trySend(end!!) }
            rest(failure.wait ?: return Unit.also { failed(failure) })
            tries++
        }
    }

    /** 名单，一页页要完。没要到的抛出来，话能直接给人看。 */
    suspend fun models(provider: Provider, base: String, key: String?, isTalking: Boolean = true): List<Model> {
        val out = ArrayList<Model>()
        var url: String? = Models.first(provider.wire, base)
        repeat(20) {
            val now = url ?: return out
            val reply = web.send(HttpRequest("GET", address(now), Letter.headers(provider, key) - "content-type"))
            if (!reply.isDone) throw Failure.of(reply.status, reply.body.decodeToString()).let { Trouble(Trouble.Code.Other, it.whole) }
            val body = reply.body.decodeToString()
            val page = Models.read(provider.wire, now, body, isTalking) ?: throw Trouble(Trouble.Code.BadServer, if (Failure.isPage(body)) Failure.PAGE else "它给的名单看不懂，自己填一个")
            out += page.models.filter { new -> out.none { it.id == new.id } }
            url = page.next?.takeIf { it != now }
        }
        return out
    }

    /** 一次给得太多，或者这一段它不收。话是对面说的。 */
    class TooMany(message: String) : Exception(message)

    /** 每一段换算成一串数，一段对一串。`isPatient` 是在后台慢慢算的，名额用完了多等几回。 */
    suspend fun vectors(route: Route, texts: List<Cleaned>, isPatient: Boolean = true): List<FloatArray> {
        if (!route.provider.canMeasure) throw Trouble(Trouble.Code.Other, "这一家没有这个功能")
        val body = mapOf("model" to route.model.id, "input" to texts.map { it.text }, "encoding_format" to "float")
        val request = HttpRequest("POST", address(route.base.trimEnd('/') + "/embeddings"), Letter.headers(route.provider, route.key), Json.write(body).toByteArray())
        var tries = 0
        while (true) {
            var status = 0
            // 断网、太忙的过一会儿自己会好，和密钥、余额这些要人来管的分开说。
            var code = Trouble.Code.Other
            val failure = try {
                val reply = web.send(request)
                if (reply.isDone) return read(reply.body.decodeToString(), texts.size)
                status = reply.status
                Failure.of(status, reply.body.decodeToString(), reply.headers["retry-after"], tries).also {
                    if (status in REFUSED && !it.isPoor) throw TooMany(it.whole)
                    if (!it.isPoor && (status == 408 || status == 429 || status >= 500)) code = Trouble.Code.Slow
                }
            } catch (trouble: Trouble) {
                if (trouble.code == Trouble.Code.BadServer) throw trouble
                if (trouble.isAway) code = trouble.code
                failure(trouble, tries)
            }
            val wait = if (!isPatient) null else failure.wait ?: LONG_WAIT.takeIf { status in BUSY && tries < MOST_WAITS }
            if (wait == null) throw Trouble(code, failure.whole)
            rest(wait)
            tries++
        }
    }

    private fun read(body: String, count: Int): List<FloatArray> {
        val out = arrayOfNulls<FloatArray>(count)
        list(map(Json.read(body))["data"]).map(::map).forEachIndexed { at, row ->
            val own = (row["index"] as? Double)?.toInt() ?: at
            if (own in 0 until count) out[own] = list(row["embedding"]).let { all -> FloatArray(all.size) { (all[it] as? Double)?.toFloat() ?: Float.NaN } }
        }
        val size = out.firstOrNull()?.size ?: 0
        if (Failure.isPage(body)) throw Trouble(Trouble.Code.BadServer, Failure.PAGE)
        if (size == 0 || out.any { it?.size != size || it.any(Float::isNaN) }) throw Trouble(Trouble.Code.BadServer, "它回的不是一串数，换一个模型")
        return out.map { it!! }
    }

    private fun address(url: String): HttpUrl = url.toHttpUrlOrNull() ?: throw Trouble(Trouble.Code.BadServer, "地址不对")

    companion object {
        /** 名额是一分钟一分钟给的，几千段要等上好几回。 */
        private val BUSY = setOf(429, 503, 529)
        private val REFUSED = setOf(400, 413, 422)
        private const val LONG_WAIT = 20
        private const val MOST_WAITS = 10

        internal fun failure(trouble: Trouble, tries: Int = 0): Failure = when (trouble.code) {
            Trouble.Code.Offline -> Failure.of(0, "", tries = tries)
            Trouble.Code.Slow -> Failure(Failure.SLOW)
            Trouble.Code.NoPermission -> Failure(LocalNetwork.BARRED)
            else -> Failure(trouble.message)
        }
    }
}
