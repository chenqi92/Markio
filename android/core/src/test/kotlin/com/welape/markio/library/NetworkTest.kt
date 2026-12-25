package com.welape.markio.library

import com.welape.markio.library.git.GitLine
import com.welape.markio.library.git.GitWire
import java.io.OutputStream
import java.net.InetAddress
import java.net.ServerSocket
import java.net.Socket
import java.net.SocketTimeoutException
import java.time.Instant
import java.util.Collections
import kotlin.random.Random
import kotlin.test.Test
import kotlin.test.assertContentEquals
import kotlin.test.assertEquals
import kotlin.test.assertNull
import kotlin.test.assertTrue
import kotlin.time.Duration.Companion.seconds
import kotlin.time.measureTime
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.cancelAndJoin
import kotlinx.coroutines.delay
import kotlinx.coroutines.launch
import kotlinx.coroutines.withTimeout
import kotlinx.coroutines.yield
import okhttp3.HttpUrl.Companion.toHttpUrl

/** 真的经过网络库那一层，走本机端口。 */
class NetworkTest : Bench() {
    private val web = Web(timeout = 1).also { closeLater { it.close() } }

    private fun door(server: Transport) = Doorway(server).also { closeLater { it.close() } }
    private fun home(door: Doorway) = "http://127.0.0.1:${door.port}/dav/笔记"
    private fun remote(door: Doorway) = WebDAV(home(door).toHttpUrl(), "小陈", "密码", web)

    /** 真的开一处资料库，网络也是真的。 */
    private fun real() = scratch().let { FileLibrary(it.root, it.file("看得见的"), "书房", Secrets(), disks) }.also { closeLater { it.close() } }

    @Test
    fun 从头到尾走一遍() = test {
        val s3 = FakeS3(FakeS3.Manner(page = 3), prefix = "笔记/甲+乙 &")
        for ((server, secret) in listOf(FakeDAV() to "密码", s3 to "钥匙")) {
            val door = door(server)
            val origin = if (server === s3) Place.Origin.S3("http://127.0.0.1:${door.port}", "cn-north-1", FakeS3.BUCKET, s3.prefix, "AKIDEXAMPLE") else Place.Origin.WebDAV(home(door), "小陈")
            val (first, second) = real() to real()
            val one = first.addRemote("家里", origin, secret).id
            for ((path, text) in files) first.write(text.toByteArray(), path, one)
            first.refresh(one)
            assertNull(first.status(one).trouble)
            assertEquals(files, server.all)

            val two = second.addRemote("家里", origin, secret).id
            second.refresh(two)
            for ((path, text) in files) assertContentEquals(text.toByteArray(), second.read(path, two), path)

            // 改一篇、改一个名、删一篇，另一台都跟上。
            val cards = second.docs().associateBy { it.path }
            assertEquals(files.keys, cards.keys)
            val edited = cards.getValue("a & b.md").id
            second.save(edited, "改过", second.open(edited).version)
            second.move(cards.getValue("c#d.md").id, "空 格/换了 名#字.md")
            second.trash(cards.getValue("空 格/中 文.md").id)
            second.refresh(two)
            first.refresh(one)
            assertEquals(files - "c#d.md" - "空 格/中 文.md" + mapOf("a & b.md" to "改过", "空 格/换了 名#字.md" to "2"), server.all)
            assertEquals(server.all.keys, first.docs().map { it.path }.toSet())
        }
    }

    @Test
    fun 说好的长度没收全就是没收到() = test {
        val dav = FakeDAV()
        dav.put("一句话。\n".repeat(9_000), "一.md")
        val door = door(dav)
        assertEquals(117_000, remote(door).read("一.md", null).data.size)
        door.trick = { if (it.method == "GET") Doorway.Trick.HangUp else Doorway.Trick.None }
        throws<Trouble> { remote(door).read("一.md", null) }
    }

    @Test
    fun 太大的不收() = test {
        val dav = FakeDAV()
        dav.put("一".repeat(1_000), "一.md")
        val small = Web(timeout = 1, most = 2_000).also { closeLater { it.close() } }
        val remote = WebDAV(home(door(dav)).toHttpUrl(), "小陈", "密码", small)
        assertEquals(Trouble.Code.TooLarge, throws<Trouble> { remote.read("一.md", null) }.code)
    }

    @Test
    fun 跳到别处不带账号写的不跟过去() = test {
        val dav = FakeDAV()
        dav.put("原来的", "一.md")
        val (door, other) = door(dav) to door(FakeDAV())
        val goal = "http://127.0.0.1:${other.port}/dav/%E7%AC%94%E8%AE%B0/%E4%B8%80.md"
        door.trick = { if (it.method in setOf("GET", "PUT")) Doorway.Trick.Redirect(goal) else Doorway.Trick.None }
        // 端口不同就是别的服务器。取可以跟过去，但是不带账号，那边当然不给。
        assertEquals(Trouble.Code.BadCredentials, reason { remote(door).read("一.md", null) }.code)
        assertTrue(other.seen.isNotEmpty() && other.seen.all { it.header("Authorization") == null })
        assertEquals(Trouble.Code.BadServer, reason { remote(door).write("新的".toByteArray(), "二.md", null, RemoteTraits()) }.code)
        assertTrue(other.seen.none { it.method == "PUT" }, "写的内容没有送到别处")
    }

    @Test
    fun 连不上和不回话都说得清楚() = test {
        val door = door(FakeDAV())
        val remote = remote(door)
        door.trick = { Doorway.Trick.Silent }
        throws<Trouble> { remote.list() }.let { assertEquals(Trouble.Code.Slow to "等了很久，服务器没有回应", it.code to it.message) }
        door.trick = { Doorway.Trick.None }
        assertTrue(remote.list().files.isEmpty())
        // 正等着的时候取消，马上就停。
        door.trick = { Doorway.Trick.Silent }
        val waiting = async(Dispatchers.Default) { remote.list() }
        delay(100)
        assertTrue(measureTime { waiting.cancelAndJoin() } < 0.5.seconds)
        throws<CancellationException> { waiting.await() }
        door.close()
        assertEquals("连不上这台服务器", throws<Trouble> { remote.list() }.message)
    }

    @Test
    fun 敲不开门的是连不上不是回得慢() = test {
        // 门口排满了，后来的连门都进不去。
        val full = ServerSocket(0, 1, InetAddress.getByName("127.0.0.1"))
        val queue = List(4) { Socket() }
        try {
            for (one in queue) {
                try {
                    one.connect(full.localSocketAddress, 100)
                } catch (_: SocketTimeoutException) {
                    // 排满了。
                }
            }
            val remote = WebDAV("http://127.0.0.1:${full.localPort}/dav/笔记".toHttpUrl(), "小陈", "密码", web)
            assertEquals(Trouble.Code.Offline to "连不上这台服务器", throws<Trouble> { remote.list() }.let { it.code to it.message })
        } finally {
            queue.forEach { it.close() }
            full.close()
        }
    }

    @Test
    fun 什么时候取消都不会一直等() = test {
        val remote = remote(door(FakeDAV()))
        repeat(200) { at ->
            launch(Dispatchers.Default) {
                val asking = launch { remote.look("一.md") }
                if (at % 2 == 0) yield()
                asking.cancelAndJoin()
            }
        }
        assertNull(remote.look("一.md"))
    }

    /** 一边收一边交出去的，收的那边出了什么错都要交给等着的人：漏在网络的线程上，手机上整个应用就没了。 */
    @Test
    fun 收到一半收的人出了错也交得回来() = test {
        val door = Handmade.Door { out ->
            out.write("HTTP/1.1 200 OK\r\nConnection: close\r\n\r\n".toByteArray())
            repeat(50) { out.write(ByteArray(10_000)) }
        }.also { closeLater { it.close() } }
        val loose = Collections.synchronizedList(ArrayList<Throwable>())
        val before = Thread.getDefaultUncaughtExceptionHandler()
        Thread.setDefaultUncaughtExceptionHandler { _, error -> loose += error }
        try {
            val trouble = throws<IllegalStateException> { withTimeout(5_000) { web.stream(HttpRequest("GET", door.at.toHttpUrl())) { _, _ -> error("收不下了") } } }
            assertEquals("收不下了", trouble.message)
            val cargo = object : Cargo {
                override val size = 10L
                override fun pour(out: OutputStream) = error("送不出去了")
            }
            throws<Trouble> { withTimeout(5_000) { web.send(HttpRequest("POST", door.at.toHttpUrl(), cargo = cargo)) } }
            delay(100)
        } finally {
            Thread.setDefaultUncaughtExceptionHandler(before)
        }
        assertEquals(emptyList(), loose.toList())
    }

    /** 断开来源、关掉连接页的时候，网络那边常常还在往下收。取消多少次，都没有一个错漏在外面。 */
    @Test
    fun 取一大包的时候取消不会出乱子() = test {
        val noise = ByteArray(60_000).also(Random(1)::nextBytes)
        val door = Handmade.Door { out ->
            out.write("HTTP/1.1 200 OK\r\nConnection: close\r\n\r\n".toByteArray() + Handmade.packet("packfile"))
            while (true) out.write(Handmade.packet(byteArrayOf(1) + noise))
        }.also { closeLater { it.close() } }
        val loose = Collections.synchronizedList(ArrayList<Throwable>())
        val before = Thread.getDefaultUncaughtExceptionHandler()
        Thread.setDefaultUncaughtExceptionHandler { _, error -> loose += error }
        try {
            val address = "${door.at}/a.git"
            repeat(200) { turn ->
                val line = GitLine(address, "chen", typed("令牌", web), web)
                line.recall(GitLine.Home(address, "sha1", canFilter = true, tellsUnborn = true)) {}
                val going = launch(Dispatchers.Default) { line.fetch(GitWire.askFetch(line.home!!.talents, listOf("a".repeat(40)))) }
                delay(5L + turn % 40)
                going.cancelAndJoin()
            }
            delay(300)
        } finally {
            Thread.setDefaultUncaughtExceptionHandler(before)
        }
        assertEquals(emptyList(), loose.toList())
    }

    @Test
    fun 签名和官方的例子一样() {
        // 官方文档里的三个例子。
        val signer = S3Signer("https://s3.amazonaws.com".toHttpUrl(), "us-east-1", "examplebucket", "AKIAIOSFODNN7EXAMPLE", "wJalrXUtnFEMI/K7MDENG/bPxRfiCYEXAMPLEKEY")
        fun signature(method: String, key: String, query: List<Pair<String, String>>, headers: Map<String, String>, body: String?): String {
            val request = signer.sign(method, key, query, headers, body?.toByteArray(), true, Instant.ofEpochSecond(1_369_353_600))
            assertEquals("examplebucket.s3.amazonaws.com", request.url.host)
            return request.header("Authorization").orEmpty().substringAfterLast('=')
        }
        assertEquals("f0e8bdb87c964420e857bd35b5d6ed310bd44f0170aba48dd91039c6036bdb41", signature("GET", "test.txt", emptyList(), mapOf("Range" to "bytes=0-9"), null))
        assertEquals(
            "98ad721746da40c64f1a55b78f14c238d841ea1380cd77a1b5971af0ece108bd",
            signature("PUT", "test\$file.text", emptyList(), mapOf("date" to "Fri, 24 May 2013 00:00:00 GMT", "x-amz-storage-class" to "REDUCED_REDUNDANCY"), "Welcome to Amazon S3."),
        )
        assertEquals("34b48302e7b5fa45bde8084f4b7868a86f0a534bc59db6670ed5711ef69dc6f7", signature("GET", "", listOf("max-keys" to "2", "prefix" to "J"), emptyMap(), null))
    }

    @Test
    fun 只认主机名写法的S3重开以后还记得() = test {
        val home = scratch()
        val secrets = Secrets()
        val server = FakeS3(FakeS3.Manner(isHostOnly = true))
        fun origin(prefix: String) = Place.Origin.S3("https://s3.example", "cn-north-1", FakeS3.BUCKET, prefix, "AKIDEXAMPLE")
        val first = library(home.root, secrets = secrets, transport = server)
        val place = first.addRemote("桶", origin(server.prefix), "钥匙").id
        first.create(place, "", "一", "1")
        first.refresh(place)
        assertEquals(mapOf("一.md" to "1"), server.all)
        first.close()
        val second = library(home.root, secrets = secrets, transport = server)
        second.create(place, "", "二", "2")
        second.refresh(place)
        assertEquals(mapOf("一.md" to "1", "二.md" to "2"), server.all)
        assertEquals("访问密钥不对", throws<Trouble> { second.addRemote("又一个", origin("别处"), "错的") }.message)
    }

    @Test
    fun 桶不对说得清楚() = test {
        val server = FakeS3()
        val trouble = reason { server.remote(server, bucket = "bie-de-tong").list() }
        assertEquals(Trouble.Code.NotFound to "没有叫“bie-de-tong”的桶", trouble.code to trouble.message)
    }

    @Test
    fun 桶里别人的东西不碰() = test {
        val server = FakeS3()
        server.putOutside("别人的", "别处/一.md")
        server.putOutside("别人的", "笔记/a+b &c/一.md")
        val rig = Rig(this@NetworkTest, server)
        rig.put("一.md" to "1")
        rig.sync()
        assertEquals(mapOf("一.md" to "1"), rig.disk.all())
        assertEquals(rig.disk.all(), server.all)
    }

    companion object {
        val files = mapOf(
            "a & b.md" to "1", "c#d.md" to "2", "100%25.md" to "3", "空 格/中 文.md" to "4", "e+f?.md" to "5", "Caf\u00e9};=@,'()[]~.md" to "6", "空的.md" to "",
            "长的.md" to "长长的一段。\n".repeat(20_000),
        )
    }
}
