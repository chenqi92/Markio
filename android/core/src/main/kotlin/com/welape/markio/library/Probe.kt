package com.welape.markio.library

import java.util.UUID
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.delay
import kotlinx.coroutines.withContext

/** 实测服务器会什么。光看它拒绝不拒绝不够：有的见了条件就一律拒绝，对的也要放行才算会。 */
internal class DavProbe private constructor(private val dav: WebDAV, name: String) {
    private val a = "$name-a"
    private val b = "$name-b"
    private val c = "$name-c"

    private suspend fun run(): RemoteTraits {
        val first = ask("PUT", a, body = ONE)
        if (!first.isDone) throw first.refusal("试着写一个文件").let { (it as? Refused)?.trouble ?: it }
        val seen = if (holds(a, ONE)) dav.look(a) else null
        if (seen == null) throw Answer.unreadable()
        var out = RemoteTraits()
        val tag = seen.condition
        if (tag != null) out = out.copy(tellsTag = first.headers["etag"] == tag, guardsWrites = guardsWrites(tag), guardsRemoval = guardsRemoval())
        out = out.copy(canMove = canMove())
        if (out.canMove) out = out.copy(guardsNewMove = guardsNewMove())
        if (out.guardsNewMove) out = out.copy(guardsMove = guardsMove())
        return out.copy(mayTear = !out.canMove || out.guardsWrites && !(out.guardsMove && out.guardsNewMove))
    }

    /** 一时忙不过来的，再试两次。试错了会一直记着，以后都用没有保护的写法。 */
    private suspend fun ask(method: String, name: String, headers: Map<String, String> = emptyMap(), body: ByteArray? = null): HttpReply =
        Answer.settled { dav.send(method, dav.url(name), headers, body) }

    private suspend fun clean() = withContext(NonCancellable) {
        for (left in listOf(a, b, c)) {
            try {
                dav.send("DELETE", dav.url(left))
            } catch (_: Trouble) {
                // 收拾不掉的，名字点开头，不会当成文档。
            }
        }
    }

    private suspend fun holds(name: String, data: ByteArray): Boolean = Answer.holds(ask("GET", name), data, listOf(ONE, TWO))

    private suspend fun write(data: ByteArray, name: String, vararg condition: Pair<String, String>): Answer = Answer.of(ask("PUT", name, mapOf(*condition), data))

    private suspend fun move(from: String, to: String, tag: String? = null): Answer {
        val reply = Answer.settled { dav.moving(dav.url(from), to, isOver = tag != null, tag) }
        return if (reply.status == 207) Answer.UNCLEAR else Answer.of(reply)
    }

    private suspend fun guardsWrites(tag: String): Boolean =
        write(TWO, a, "If-Match" to WRONG) == Answer.REFUSED && write(TWO, a, "If-None-Match" to "*") == Answer.REFUSED && holds(a, ONE) &&
            write(TWO, a, "If-Match" to tag) == Answer.DONE && holds(a, TWO)

    private suspend fun guardsRemoval(): Boolean {
        if (write(ONE, c) != Answer.DONE) return false
        val tag = dav.look(c)?.condition ?: return false
        return Answer.of(ask("DELETE", c, mapOf("If-Match" to WRONG))) == Answer.REFUSED && holds(c, ONE) &&
            Answer.of(ask("DELETE", c, mapOf("If-Match" to tag))) == Answer.DONE
    }

    private suspend fun canMove(): Boolean = write(ONE, a) == Answer.DONE && move(a, b) == Answer.DONE && holds(b, ONE)

    private suspend fun guardsNewMove(): Boolean = write(TWO, c) == Answer.DONE && move(c, b) == Answer.REFUSED && holds(b, ONE) && holds(c, TWO)

    private suspend fun guardsMove(): Boolean {
        val tag = dav.look(b)?.condition ?: return false
        return move(c, b, WRONG) == Answer.REFUSED && holds(b, ONE) && move(c, b, tag) == Answer.DONE && holds(b, TWO)
    }

    companion object {
        private val ONE = "1".toByteArray()
        private val TWO = "22".toByteArray()
        private const val WRONG = "\"markio-0\""

        suspend fun run(dav: WebDAV): RemoteTraits = Answer.agreed({ it.guardsWrites && it.guardsRemoval && it.guardsMove && it.tellsTag }) {
            val trial = DavProbe(dav, Tree.DRAFT + UUID.randomUUID())
            try {
                trial.run()
            } finally {
                trial.clean()
            }
        }
    }
}

/** 试本领时的一个回答。 */
internal enum class Answer {
    DONE, REFUSED,

    /** 出了别的毛病，说明不了它会不会。 */
    UNCLEAR;

    companion object {
        fun of(reply: HttpReply): Answer = if (reply.isDone) DONE else if (reply.status in 400..499 && !isBusy(reply)) REFUSED else UNCLEAR

        fun unreadable() = Trouble(Trouble.Code.BadServer, "写进去的文件读不回来，这个地址没法用来同步")

        /** 那里现在是不是 `data`。读回来的不是试着写的任何一份，多半是登录页，这一次试的都不算数。 */
        fun holds(reply: HttpReply, data: ByteArray, all: List<ByteArray>): Boolean {
            if (reply.status == 404 || reply.status == 410) return false
            if (reply.status != 200 || all.none { it.contentEquals(reply.body) }) throw unreadable()
            return reply.body.contentEquals(data)
        }

        /** 样样都会的一次就算数。有不会的，要两次试出来一样才信：碰上一回登录页，也会显得它不会。 */
        suspend fun agreed(isWhole: (RemoteTraits) -> Boolean, trial: suspend () -> RemoteTraits): RemoteTraits {
            var last = trial()
            repeat(4) {
                if (isWhole(last)) return last
                val next = trial()
                if (next == last) return next
                last = next
            }
            return last
        }

        /** 一时忙不过来的，歇一下再试两次。 */
        suspend fun settled(ask: suspend () -> HttpReply): HttpReply {
            for (pause in listOf(100L, 400L)) {
                val reply = ask()
                if (!isBusy(reply)) return reply
                delay(pause)
            }
            return ask()
        }

        private fun isBusy(reply: HttpReply): Boolean = reply.status >= 500 && reply.status != 501 || reply.status in setOf(408, 423, 425, 429)
    }
}
