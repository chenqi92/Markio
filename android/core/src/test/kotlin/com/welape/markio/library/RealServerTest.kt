package com.welape.markio.library

import java.io.File
import java.net.URI
import java.util.UUID
import kotlin.test.Test
import kotlin.test.assertContentEquals
import kotlin.test.assertEquals
import kotlin.test.assertNull
import kotlinx.coroutines.delay
import kotlinx.coroutines.runBlocking
import okhttp3.HttpUrl.Companion.toHttpUrl
import org.junit.jupiter.api.condition.EnabledIfEnvironmentVariable

/**
 * 对着真的服务器跑。平时跳过，给了地址才跑，比如先 `rclone serve webdav 文件夹 --addr 127.0.0.1:18080 --user 用户 --pass 密码`，再：
 *
 * `MARKIO_SERVER=http://用户:密码@127.0.0.1:18080/ MARKIO_SERVED=文件夹 gradle :core:test --tests '*RealServerTest'`
 *
 * S3 的地址写成 `s3+http://钥匙号:钥匙@127.0.0.1:18081/桶`。
 */
@EnabledIfEnvironmentVariable(named = "MARKIO_SERVER", matches = ".+")
class RealServerTest : Bench() {
    private fun server() = RealServer().also { closeLater { it.close() } }

    private fun real(device: String) =
        scratch().let { FileLibrary(it.root, it.file("看得见的"), device, Secrets(), disks) }.also { closeLater { it.close() } }

    @Test
    fun 会些什么() = test {
        val server = server()
        println("它会：${server.remote().probe(true)}")
        assertEquals(emptyMap(), server.all, "试完要收拾干净")
        assertEquals(emptyList(), server.folder.list()?.toList().orEmpty())
    }

    @Test
    fun 两台设备从头到尾走一遍() = test {
        val server = server()
        val files = NetworkTest.files
        val (first, second) = real("书房") to real("手机")
        val one = first.addRemote("家里", server.origin, server.secret).id
        for ((path, text) in files) first.write(text.toByteArray(), path, one)
        first.refresh(one)
        assertNull(first.status(one).trouble)
        assertEquals(files, server.all)

        val two = second.addRemote("家里", server.origin, server.secret).id
        second.refresh(two)
        for ((path, text) in files) assertContentEquals(text.toByteArray(), second.read(path, two), path)

        // 不设防的服务器上，刚写的要等核实过，别处删了才算数。
        val traits = server.remote().probe(true)
        if (!traits.guardsWrites || !traits.guardsRemoval) delay(Engine.CROSSING * 1_000)
        first.refresh(one)

        // 两台同时改同一篇的不同地方，再改名、删除。
        val here = first.docs().associate { it.path to it.id }
        val there = second.docs().associate { it.path to it.id }
        val long = files.getValue("长的.md")
        first.save(here.getValue("长的.md"), "开头加的。\n$long", first.open(here.getValue("长的.md")).version)
        second.save(there.getValue("长的.md"), "${long}结尾加的。\n", second.open(there.getValue("长的.md")).version)
        second.move(there.getValue("c#d.md"), "空 格/换了 名#字.md")
        second.trash(there.getValue("空 格/中 文.md"))
        repeat(2) {
            first.refresh(one)
            second.refresh(two)
        }
        first.refresh(one)
        assertEquals(files - "c#d.md" - "空 格/中 文.md" + mapOf("长的.md" to "开头加的。\n${long}结尾加的。\n", "空 格/换了 名#字.md" to "2"), server.all)
        assertEquals(server.all.keys, first.docs().map { it.path }.toSet())
        assertNull(second.status(two).trouble)
    }

    @Test
    fun 随机模拟() {
        val failures = SimulationTest.seeds.mapNotNull { seed ->
            val bench = object : Bench() {}
            RealServer().use { server ->
                val world = World(bench, seed, losesBooks = false) { server }
                try {
                    runBlocking { world.play() }
                    null
                } catch (error: Exception) {
                    if (System.getenv("MARKIO_LOG") != null) println(world.log.joinToString("\n"))
                    "种子 $seed：${error.message ?: error}"
                } finally {
                    bench.tidy()
                }
            }
        }
        assertEquals(emptyList(), failures)
    }
}

/** 一个真的服务器上单独的一处地方。对面有什么，直接去它的文件夹里看。 */
internal class RealServer : FakeServer(), AutoCloseable {
    private val web = Web(timeout = 10)
    val origin: Place.Origin
    val secret: String
    val folder: File

    init {
        val whole = System.getenv("MARKIO_SERVER")
        val address = URI(whole.removePrefix("s3+"))
        val served = File(System.getenv("MARKIO_SERVED"))
        val name = "试 ${UUID.randomUUID()}"
        val (user, secret) = address.userInfo.split(':', limit = 2)
        this.secret = secret
        val head = "${address.scheme}://${address.authority.substringAfter('@')}"
        if (whole.startsWith("s3+")) {
            val bucket = address.path.trim('/')
            origin = Place.Origin.S3(head, "us-east-1", bucket, name, user)
            folder = File(served, "$bucket/$name")
        } else {
            val home = "$head${address.path.trimEnd('/')}/$name"
            origin = Place.Origin.WebDAV(home, user)
            folder = File(served, name)
            // 地址指着的文件夹，用的人应该早就建好了。
            val made = runBlocking { web.send(HttpRequest("MKCOL", home.toHttpUrl(), mapOf("Authorization" to FakeDAV.basic(user, secret)))) }
            check(made.isDone) { "建不了试用的文件夹：${made.status}" }
        }
    }

    override fun close() = web.close()

    override val all: Map<String, String>
        get() = if (!folder.exists()) emptyMap() else Folder(DiskTree(folder.toPath())).list().items.associate { it.path to File(folder, it.path).readText() }

    /** 模拟里几台设备轮着走，每台一次只能有一个请求。 */
    override fun remote(over: Transport): Remote = when (origin) {
        is Place.Origin.WebDAV -> WebDAV(origin.address.toHttpUrl(), origin.user, secret, over, width = 1)
        else -> origin.remote(typed(secret, over), over)!!
    }

    override fun isList(request: HttpRequest) = request.method == "PROPFIND" || "list-type" in request.url.encodedQuery.orEmpty()

    override fun put(text: String, path: String) = File(folder, path).writeText(text)

    override fun delete(path: String) {
        File(folder, path).delete()
    }

    override suspend fun send(request: HttpRequest): HttpReply = when (val fault = note(request)) {
        null -> web.send(request)
        is Fault.Status -> HttpReply(fault.code)
        Fault.Login -> login
        Fault.ReplyLost -> {
            web.send(request)
            throw broken()
        }
        else -> throw broken()
    }
}
