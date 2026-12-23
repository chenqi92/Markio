package com.welape.markio.library

import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertTrue
import okhttp3.HttpUrl.Companion.toHttpUrl

/** 账号密码怎么递过去：明文的连接上，对面会摘要认证的就不把密码发出去。 */
class LoginTest : Bench() {
    private fun answer(user: String, realm: String, password: String, method: String, uri: String, nonce: String, nc: String, own: String, isLong: Boolean, isSession: Boolean): String {
        val hash = { text: String -> if (isLong) Digest.version(text.toByteArray()) else Digest.md5(text) }
        val first = hash("$user:$realm:$password")
        return hash("${if (isSession) hash("$first:$nonce:$own") else first}:$nonce:$nc:$own:auth:${hash("$method:$uri")}")
    }

    /** 只认摘要的服务器，每个号用几次就作废。 */
    private inner class Strict(private val dav: FakeDAV, private val algorithm: String) : Transport {
        val seen = ArrayList<String>()
        private var turn = 0
        private var left = 0

        override suspend fun send(request: HttpRequest): HttpReply {
            val said = request.header("Authorization").orEmpty()
            seen.add(said)
            val got = Regex("(\\w+)=\"?([^\",]*)\"?").findAll(said.removePrefix("Digest ")).associate { it.groupValues[1] to it.groupValues[2] }
            val nonce = "号$turn"
            val right = answer("小陈", "家,里", "密码", request.method, request.url.encodedPath, nonce, got["nc"].orEmpty(), got["cnonce"].orEmpty(), "256" in algorithm, "sess" in algorithm)
            left -= 1
            if (left >= 0 && got["nonce"] == nonce && got["response"] == right) return dav.send(request.with(headers = request.headers + ("Authorization" to FakeDAV.basic("小陈", "密码"))))
            turn += 1
            left = 3
            return HttpReply(401, mapOf("www-authenticate" to "Basic realm=\"x\", Digest realm=\"家,里\", nonce=\"号$turn\", qop=\"auth,auth-int\", algorithm=$algorithm, opaque=\"甲\""))
        }
    }

    @Test
    fun 算法和标准里的例子一样() {
        val nonce = "dcd98b7102dd2f0e8b11d0f600bfb0c093"
        assertEquals(
            "6629fae49393a05397450978507c4ef1",
            answer("Mufasa", "testrealm@host.com", "Circle Of Life", "GET", "/dir/index.html", nonce, "00000001", "0a4f113b", isLong = false, isSession = false),
        )
    }

    @Test
    fun 摘要认证走得通号作废了换新的() = test {
        for (algorithm in listOf("MD5", "SHA-256", "MD5-sess", "SHA-256-sess")) {
            val strict = Strict(FakeDAV(), algorithm)
            val remote = WebDAV("http://nas.example/dav/笔记/".toHttpUrl(), "小陈", "密码", strict)
            val version = remote.write("春茶".toByteArray(), "喝的/茶.md", null, remote.probe(true))
            assertEquals("春茶", String(remote.read("喝的/茶.md", version).data), algorithm)
            assertEquals(listOf("喝的/茶.md"), remote.list().files.map { it.path })
            assertEquals("", strict.seen.first(), "先问对面要哪一种")
            assertFalse(strict.seen.any { it.startsWith("Basic") || "密码" in it }, algorithm)
        }
    }

    @Test
    fun 密码不对只试一次() = test {
        val strict = Strict(FakeDAV(), "MD5")
        val remote = WebDAV("http://nas.example/dav/笔记/".toHttpUrl(), "小陈", "错的", strict)
        assertEquals(Trouble.Code.BadCredentials, reason { remote.probe(true) }.code)
        assertTrue(strict.seen.size <= 3, "${strict.seen.size}")
    }

    @Test
    fun 只要明文的给明文() = test {
        val dav = FakeDAV()
        val remote = WebDAV("http://nas.example/dav/笔记/".toHttpUrl(), "小陈", "密码", dav)
        assertTrue(remote.list().files.isEmpty())
        assertEquals(listOf(null, FakeDAV.basic("小陈", "密码")), dav.requests.map { it.header("Authorization") })
    }
}
