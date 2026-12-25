package com.welape.markio.library

import com.welape.markio.library.git.GitFormat
import com.welape.markio.library.git.GitRemote
import java.io.ByteArrayOutputStream
import java.io.RandomAccessFile
import java.lang.management.ManagementFactory
import java.lang.management.MemoryType
import java.nio.file.Files
import java.nio.file.attribute.PosixFilePermissions
import java.util.concurrent.atomic.AtomicInteger
import kotlin.test.Test
import kotlin.test.assertContains
import kotlin.test.assertEquals
import kotlin.test.assertIs
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue
import kotlin.time.Duration.Companion.minutes
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.cancelAndJoin
import kotlinx.coroutines.delay
import org.junit.jupiter.api.condition.EnabledIfEnvironmentVariable

/** 多、大、深：一次传多少、传不过去怎么办、别让几个坏文件拖住别的。 */
@EnabledIfEnvironmentVariable(named = FAKE, matches = ".+")
internal open class GitSizeTest : GitBench() {
    // 推

    /** 前面挡着的那一层最多收这么大。 */
    private fun narrow(server: FakeGit, most: Int) = server.fail { if (it.isPush && it.size > most) Fault.Status(413) else null }

    /** 有两个文件不管怎么传都太大：记住它们，别的照推，也别每一趟都重传一遍。 */
    @Test
    fun 有两个太大的也不能连累别的() = test {
        for (width in listOf(1, 4)) {
            val server = git()
            val device = rig(server, gap = 15_000, width = width)
            for (at in 0 until 2) device.disk.put(noise(40_000, at), "图/$at.bin")
            for (at in 0 until 20) device.put("$at.md" to "第 $at 篇，水温八十五度")
            narrow(server, 20_000)
            var report = device.sync()
            assertNull(report.stopped)
            assertEquals(setOf("图/0.bin", "图/1.bin"), report.troubles.keys)
            assertEquals(20, server.all.size)
            assertTrue(server.count() <= 3 && device.rests.size <= 2, "${server.count()} 个提交，歇了 ${device.rests.size} 次")
            assertTrue(server.pushes <= 7, "推了 ${server.pushes} 次")
            // 没变过的不再传，还是说得出来。
            server.forgetRequests()
            report = device.sync()
            assertEquals(0, server.pushes)
            assertEquals(setOf("图/0.bin", "图/1.bin"), report.troubles.keys)
            for (why in report.troubles.values) assertContains(why, "太大")
            // 写别的也不把它们带上。
            device.put("0.md" to "改过了")
            device.sync()
            assertEquals(1 to "改过了", server.pushes to server.all["0.md"])
            // 改小了的，当成新的再试。
            device.disk.put(noise(9_000), "图/0.bin")
            assertEquals(setOf("图/1.bin"), device.sync().troubles.keys)
            assertTrue("图/0.bin" in server.tree())
            // 人点了再试，服务器也肯收了。
            server.fail(null)
            device.books(Engine::forgive)
            fine(device)
            assertEquals(22, server.tree().size)
        }
    }

    /** 收不了大的，减到传得过去就行；后面的不能一直一个字节一个字节地传。 */
    @Test
    fun 分小了以后还会变回来() = test {
        val server = git()
        val device = rig(server, gap = 15_000)
        device.disk.put(noise(40_000), "图/大.bin")
        for (at in 0 until 60) device.disk.put(noise(1_000, at + 1), "图/$at.bin")
        narrow(server, 20_000)
        assertEquals(setOf("图/大.bin"), device.sync().troubles.keys)
        assertEquals(60, server.all.size)
        assertTrue(server.count() <= 12, "${server.count()} 个提交")
    }

    /** 对面收得下多大，应用重开过（这里每一趟都是新的引擎）也记得：不再从最大的试起，人点了再试才重来。 */
    @Test
    fun 收得下多大重开过也记得() = test {
        val server = git()
        val device = rig(server)
        var refused = 0
        server.fail { if (it.isPush && it.size > 20_000) Fault.Status(413).also { refused += 1 } else null }
        for (at in 0 until 8) device.disk.put(noise(12_000, at), "图/$at.png")
        repeat(3) { device.sync() }
        assertEquals(8, server.tree().size)
        val first = refused
        assertTrue(first in 1..3, "$first")
        for (at in 8 until 16) device.disk.put(noise(12_000, at), "图/$at.png")
        repeat(3) { device.sync() }
        assertEquals(16 to first, server.tree().size to refused)
        // 换了别的地方、重新连过，从头试。
        device.books(Engine::forgive)
        for (at in 16 until 24) device.disk.put(noise(12_000, at), "图/$at.png")
        repeat(3) { device.sync() }
        assertTrue(refused > first)
        assertEquals(24, server.tree().size)
    }

    /** 仓库里写明不要的，再大也和它没有关系，不用天天说它太大。别处的照说。 */
    @Test
    fun 不要的文件夹里太大的不用说() = test {
        val server = git()
        server.commit(".gitignore" to "录像/\n", "一.md" to "春茶")
        val device = rig(server)
        fine(device)
        for (folder in listOf("录像", "别处")) {
            device.disk.file(folder).mkdirs()
            RandomAccessFile(device.disk.file("$folder/一.mp4"), "rw").use { it.setLength(Web.roomy() + 1) }
        }
        repeat(2) { assertEquals(setOf("别处/一.mp4"), device.sync().troubles.keys) }
    }

    /** 钟往回拨了两个小时，不能真等两个小时。 */
    @Test
    fun 钟拨回去了也不会等个没完() = test {
        val server = git()
        val (disk, books, clock) = Triple(scratch(), scratch(), Clock())
        val rests = ArrayList<Long>()
        Ledger(books.file("同步.sqlite")).use { ledger ->
            val engine = Engine(Folder(DiskTree(disk.root.toPath())), server.remote(), ledger, "书房", now = { clock.now }, gap = 15_000, rest = { rests += it })
            for (turn in 0 until 3) {
                disk.put("第 $turn 遍", "一.md")
                fine(engine.run())
                clock.skip(if (turn == 0) -7_200 else 7_200)
            }
        }
        assertEquals(3, server.count())
        for (rest in rests) assertTrue(rest in 0..15_000, "$rest")
    }

    // 取

    /** 回应一大就断的那种网：文字先到，图慢慢来，断了一批不用全部重来，已经到了的也不再要。 */
    @Test
    fun 图太多老是断也一趟比一趟多() = test {
        val server = git()
        val (writer, reader) = rig(server) to rig(server, "手机")
        for (at in 0 until 3) writer.put("$at.md" to "第 $at 篇 ![](图/$at.png)")
        for (at in 0 until 6) writer.disk.put(noise(600 shl 10, at), "图/$at.png")
        fine(writer)
        val landed = HashSet<String>()
        val twice = ArrayList<String>()
        val over = Meddler(server, { ask -> if (!ask.isTrees) twice += landed.filter { "want $it" in ask.words } }) { _, reply -> if (reply.body.size > 1 shl 20) throw FakeServer.broken() else reply }
        // 应用一直开着，同一个连接一趟一趟地来。
        val remote = server.remote(over)
        var turns = 0
        while (turns++ < 6 && reader.disk.all().size < 9) {
            reader.sync(remote)
            if (turns == 1) for (at in 0 until 3) assertEquals("第 $at 篇 ![](图/$at.png)", reader.disk.text("$at.md"))
            server.tree().filter { reader.disk.file(it.key).exists() }.mapTo(landed) { it.value.id }
        }
        assertEquals(writer.disk.all(), reader.disk.all())
        assertEquals(emptyList(), twice)
    }

    /** 一批太大要拆的，用到哪一半才取哪一半，不一下子都堆在内存里。 */
    @Test
    fun 拆开的用到才取() = test {
        val server = git()
        val device = rig(server)
        for (at in 0 until 8) device.put("$at.md" to "第 $at 篇")
        fine(device)
        val brought = AtomicInteger()
        val over = Meddler(server) { ask, reply ->
            val count = if (ask.isFetch && !ask.isTrees) ask.words.split("want ").size - 1 else 0
            if (count > 2) throw Trouble(Trouble.Code.TooLarge, "太大")
            if (count > 0) brought.incrementAndGet()
            reply
        }
        val remote = assertIs<Batching>(server.remote(over))
        remote.probe(isWriting = false)
        val files = remote.list().files.sortedBy { it.path }
        remote.expect(files)
        for ((at, file) in files.withIndex()) {
            assertEquals("第 $at 篇", String(remote.read(file.path, file.version).data))
            assertTrue(brought.get() <= at / 2 + 1, "才用到第 ${at + 1} 篇，已经取了 ${brought.get()} 次")
        }
    }

    /** 取来的一整包放在磁盘上：几十兆的附件，内存里从来没有整包拿着过。 */
    @Test
    fun 大包不整个拿在内存里() = test {
        val server = git()
        val writer = rig(server)
        for (at in 0 until 10) writer.disk.put(noise(4 shl 20, at), "图/$at.png")
        fine(writer)
        val reader = rig(server, "手机")
        val memory = ManagementFactory.getMemoryMXBean()
        fun used(): Long {
            repeat(2) { System.gc() }
            return memory.heapMemoryUsage.used
        }
        // 一收一整包的，这里就会叫出来；收下来又堆在内存里的，收到十几兆的时候看得出来。
        val over = object : Streaming {
            var most = 0
            var largest = 0L
            var grown = 0L
            override suspend fun send(request: HttpRequest) = server.send(request).also { most = maxOf(most, it.body.size) }
            override suspend fun stream(request: HttpRequest, begin: () -> Unit, most: Long?, take: (ByteArray, Int) -> Boolean): HttpReply {
                var all = 0L
                var before = -1L
                var isSeen = false
                return server.stream(request, begin, most) { bytes, count ->
                    if (before < 0) before = used()
                    all += count
                    largest = maxOf(largest, all)
                    this.most = maxOf(this.most, count)
                    take(bytes, count).also {
                        if (all > (12L shl 20) && !isSeen) {
                            isSeen = true
                            grown = maxOf(grown, used() - before)
                        }
                    }
                }
            }
        }
        fine(reader.sync(over = over))
        assertEquals(writer.disk.all(), reader.disk.all())
        assertTrue(over.most <= 65_536, "一口气收了 ${over.most} 个字节")
        assertTrue(over.largest > (12L shl 20), "最大的一次回应才 ${over.largest shr 20} MB，没测到")
        assertTrue(over.grown < (4L shl 20), "收到 12 MB 的时候内存里多了 ${over.grown shr 10} KB")
    }

    /** 附件一个一个地拿：几个几十兆的一起解开放在手上，手机的内存就满了。 */
    @Test
    fun 几个附件不同时拿在手上() = test {
        val server = git()
        val writer = rig(server)
        for (at in 0 until 6) writer.disk.put(noise(100_000, at), "图/$at.png")
        fine(writer)
        val (disk, books) = scratch() to scratch()
        val real = assertIs<Batching>(server.remote())
        val (begun, done, most) = Triple(AtomicInteger(), AtomicInteger(), AtomicInteger())
        val counting = object : Batching by real {
            override suspend fun read(path: String, listed: RemoteVersion?): Remote.Read {
                begun.incrementAndGet()
                return real.read(path, listed).also {
                    // 给别的几个一点时间，要一起来的这时候都来了。
                    delay(30)
                    most.accumulateAndGet(begun.get() - done.get(), ::maxOf)
                }
            }
        }
        Ledger(books.file("同步.sqlite")).use { ledger ->
            fine(Engine(Folder(DiskTree(disk.root.toPath())), counting, ledger, "手机", width = 4, progress = { at, _ -> done.set(at) }).run())
        }
        assertEquals(writer.disk.all(), disk.all())
        assertEquals(1, most.get(), "同时拿着 ${most.get()} 个")
    }

    /** 这台设备上写不进去（满了、没有权限）：试几个就停，说出来，等久一点再来，不把同样的东西一遍一遍取下来。 */
    @Test
    fun 这边写不进去的不一直取() = test {
        val server = git()
        val writer = rig(server)
        writer.put("一.md" to "一")
        for (at in 0 until 12) writer.disk.put(noise(1 shl 20, at), "图/$at.png")
        fine(writer)
        val reader = rig(server, "手机")
        val root = reader.disk.root.toPath()
        val mode = Files.getPosixFilePermissions(root)
        Files.setPosixFilePermissions(root, PosixFilePermissions.fromString("r-x------"))
        try {
            server.forgetRequests()
            val report = reader.sync()
            assertNotNull(report.stopped)
            assertTrue(server.blobs <= 2, "取了 ${server.blobs} 批")
        } finally {
            Files.setPosixFilePermissions(root, mode)
        }
        fine(reader)
        assertEquals(13, reader.disk.all().size)
    }

    /** 手机给一个应用的内存就那么多。真的 git 一边压一边给，忙的时候要很久才有动静，叫它别压。 */
    private fun plain(server: FakeGit) {
        server.git("config", "core.bigFileThreshold", "1m")
        server.git("config", "pack.compression", "0")
    }

    private suspend fun turn(what: String, server: FakeGit, device: Rig) {
        val pools = ManagementFactory.getMemoryPoolMXBeans().filter { it.type == MemoryType.HEAP }
        pools.forEach { it.resetPeakUsage() }
        val began = System.nanoTime()
        fine(device)
        println("## $what：${(System.nanoTime() - began) / 1_000_000} 毫秒，${server.count()} 个提交，内存最多 ${pools.sumOf { it.peakUsage.used } shr 20} MB，一共给了 ${Runtime.getRuntime().maxMemory() shr 20} MB")
    }

    /**
     * 两百多兆的附件推上去再取下来。这一条和下一条平常跳过，`MEASURE=1` 才跑，要把测试的内存也调小才量得出来：
     *
     * 写一个只有 `allprojects { afterEvaluate { tasks.withType<Test>().configureEach { maxHeapSize = "256m" } } }` 的 `small.init.gradle.kts`，用 `-I` 带上。
     */
    @Test
    @EnabledIfEnvironmentVariable(named = "MEASURE", matches = ".+")
    fun 手机那么大的内存也够() = test(10.minutes) {
        val server = git().also(::plain)
        val (writer, reader) = rig(server, width = 4) to rig(server, "手机", width = 4)
        val sizes = List(12) { 18 shl 20 } + (44 shl 20) + List(40) { 100 shl 10 }
        // 一个一个放，测试自己也不能都拿着。
        for ((at, size) in sizes.withIndex()) writer.disk.put(noise(size, at), "图/$at.png")
        for (at in 0 until 300) writer.put("$at.md" to lines(at, at + 30))
        turn("推 ${sizes.sum() shr 20} MB", server, writer)
        turn("取 ${sizes.sum() shr 20} MB", server, reader)
        val format = GitFormat.entries.first { it.label == this@GitSizeTest.format }
        for ((path, entry) in server.tree()) assertEquals(entry.id, format.id("blob", reader.disk.file(path).readBytes()), path)
        assertEquals(sizes.size + 300, server.tree().size)
    }

    /** 别人用别的软件放进来四个，一个就有一份内存的四分之一那么大：一起解开放在手上就满了。 */
    @Test
    @EnabledIfEnvironmentVariable(named = "MEASURE", matches = ".+")
    fun 四个几十兆的也够() = test(10.minutes) {
        val server = git().also(::plain)
        val reader = rig(server, "手机", width = 4)
        val size = Runtime.getRuntime().maxMemory() / 4 - (2L shl 20)
        val lines = (0 until 4).map { at ->
            val file = scratch().file("大.bin")
            RandomAccessFile(file, "rw").use { out -> repeat((size shr 20).toInt()) { out.write(noise(1 shl 20, at * 1_000 + it)) } }
            "100644 blob ${server.git("hash-object", "-w", file.path)}\t大 $at.bin\n".also { file.delete() }
        }
        server.point(server.plant(lines.joinToString("").toByteArray()))
        turn("取四个 ${size shr 20} MB 的", server, reader)
        for (at in 0 until 4) assertEquals(size shr 20, reader.disk.file("大 $at.bin").length() shr 20)
    }

    // 目录

    /** 同一个文件夹套着放很多遍，几棵小树就能说出一百万个文件。 */
    private fun bomb(server: FakeGit, levels: Int, width: Int) {
        var tree = server.plant("100644 blob ${server.blob("一")}\ta.md\n".toByteArray())
        repeat(levels) { tree = server.plant((0 until width).joinToString("") { "040000 tree $tree\t$it\n" }.toByteArray()) }
        server.point(tree)
    }

    @Test
    fun 多得放不下的说出来不去硬列() = test {
        val server = git()
        bomb(server, 6, 10)
        val remote = assertIs<GitRemote>(server.remote())
        val began = System.nanoTime()
        // 挑文件夹的时候只是不列，还连得上，好挑里面的一个文件夹。
        val seen = remote.survey()
        assertNull(seen.folders)
        assertEquals(listOf("main"), seen.branches)
        remote.probe(isWriting = false)
        val trouble = throws<Trouble> { remote.list() }
        assertEquals(Trouble.Code.TooLarge to "这个仓库里的文件太多", trouble.code to trouble.message)
        assertTrue(System.nanoTime() - began < 10_000_000_000, "${(System.nanoTime() - began) / 1_000_000} 毫秒")
    }

    /** 一个文件夹里几百万个名字，几百 KB 就说得出来：不等一样一样拆开，先数。拆开了内存就满了，打开应用就没，下次打开还是没。 */
    @Test
    fun 一层里几百万个名字的说出来() = test {
        val over = Handmade.flat(5_000_000)
        val remote = assertIs<GitRemote>(Place.Origin.Git("http://127.0.0.1/a.git", "main", user = "chen").remote(typed("令牌", over), over))
        assertNull(remote.survey().folders)
        remote.probe(isWriting = false)
        val trouble = throws<Trouble> { remote.list() }
        assertEquals(Trouble.Code.TooLarge to "这个仓库里的文件太多", trouble.code to trouble.message)
    }

    /** 太多的那一夹不是要同步的：只同步旁边的一小夹，照常。 */
    @Test
    fun 旁边有一夹太多的不耽误这一夹() = test {
        val server = git { it.copy(path = "笔记") }
        val id = server.blob("一")
        val huge = server.plant((0..200_000).joinToString("") { "100644 blob $id\t$it.md\n" }.toByteArray())
        server.point(server.plant("040000 tree ${server.plant("100644 blob $id\t一.md\n".toByteArray())}\t笔记\n040000 tree $huge\t别的\n".toByteArray()))
        val device = rig(server)
        fine(device)
        assertEquals(mapOf("一.md" to "一"), device.disk.all())
        device.put("二.md" to "二")
        fine(device)
        assertEquals("二", server.git("show", "main:笔记/二.md"))
        assertEquals(200_001, server.git("ls-tree", "main:别的").lines().size)
    }

    /** 分支多得离谱的回应，到一个限度就不收了，不照内存有多大算：一行一行拆开要占好几倍。 */
    @Test
    fun 分支多得离谱的不往下收() = test {
        val id = "a".repeat(40)
        val refs = ByteArrayOutputStream().also { out ->
            var at = 0
            while (out.size() < 17 shl 20) out.write(Handmade.packet("$id refs/heads/b${at++}"))
            out.write(Handmade.end)
        }.toByteArray()
        val over = Transport { ask -> HttpReply(200, body = if (ask.method == "GET") Handmade.greeting else refs) }
        val remote = assertIs<GitRemote>(Place.Origin.Git("http://127.0.0.1/a.git", "main", user = "chen").remote(typed("令牌", over), over))
        assertEquals(Trouble.Code.TooLarge, throws<Trouble> { remote.survey() }.code)
    }

    @Test
    fun 套得太深的不碰别的照常() = test {
        val server = git()
        server.commit("茶.md" to "春茶")
        val deep = server.git("rev-parse", "main:茶.md")
        var tree = server.plant("100644 blob $deep\ta.md\n".toByteArray())
        repeat(150) { tree = server.plant("040000 tree $tree\td\n".toByteArray()) }
        server.point(server.plant("100644 blob $deep\t茶.md\n040000 tree $tree\t深\n".toByteArray()))
        val device = rig(server)
        assertContains(fine(device).untouched.single().why, "太深")
        assertEquals(mapOf("茶.md" to "春茶"), device.disk.all())
        device.put("茶.md" to "秋茶")
        fine(device)
        assertEquals(deep to "秋茶", server.git("rev-parse", "main:深/${"d/".repeat(150)}a.md") to server.git("show", "main:茶.md"))
    }

    // 落盘

    /** 挪一大夹的时候资料库里别的都在等：不能篇数多一倍，时间多三倍。 */
    @Test
    fun 挪一万篇记得很快() {
        Ledger(scratch().file("账.sqlite")).use { ledger ->
            fun all(folder: String) = (0 until 10_000).map { "$folder/$it.md" }
            ledger.together { for (path in all("旧")) ledger.agree(Ledger.Base(path, path, path, RemoteVersion(path, isSettled = true)), null) }
            val began = System.nanoTime()
            ledger.move(all("旧").zip(all("新")))
            val took = (System.nanoTime() - began) / 1_000_000
            assertTrue(took < 3_000, "$took 毫秒")
            // 接着挪，还从最早的那里算起；挪回来的不算挪过。
            ledger.move(all("新").zip(all("再")))
            assertEquals(all("旧").zip(all("再")).toMap(), ledger.moves())
            ledger.move(all("再").zip(all("旧")))
            assertEquals(emptyMap(), ledger.moves())
        }
    }

    /** 真的磁盘上落一次盘要好几毫秒，几百篇不能一篇落一次。 */
    @Test
    fun 取几百篇只落几次盘() = test {
        val server = git()
        val writer = rig(server, width = 4)
        for (at in 0 until 400) writer.put("第 ${at % 8} 夹/$at.md" to "第 $at 篇")
        fine(writer)
        val (disk, books) = scratch() to scratch()
        Ledger(books.file("同步.sqlite")).use { ledger ->
            fine(Engine(Folder(DiskTree(disk.root.toPath())), server.remote(), ledger, "手机").run())
            assertTrue(ledger.commits < 20, "落了 ${ledger.commits} 次")
            assertEquals(400, ledger.bases().size)
        }
        assertEquals(writer.disk.all(), disk.all())
    }

    /** 中间停了，到了的也算数。 */
    @Test
    fun 取到一半停下的都记下了() = test {
        val server = git()
        val writer = rig(server, width = 4)
        for (at in 0 until 400) writer.put("$at.md" to "第 $at 篇")
        fine(writer)
        val (disk, books) = scratch() to scratch()
        Ledger(books.file("同步.sqlite")).use { ledger ->
            val done = CompletableDeferred<Unit>()
            val engine = Engine(Folder(DiskTree(disk.root.toPath())), server.remote(), ledger, "手机", progress = { at, _ -> if (at == 300) done.complete(Unit) })
            val going = async(Dispatchers.Default) { engine.run() }
            done.await()
            going.cancelAndJoin()
        }
        val here = disk.all()
        assertTrue(here.size in 300..400, "${here.size}")
        Ledger(books.file("同步.sqlite")).use { assertEquals(here.keys, it.bases().keys) }
    }
}

/** 编号是 SHA-256 的仓库，多、大、深、传不过去的那几种再来一遍。 */
@EnabledIfEnvironmentVariable(named = FAKE, matches = ".+")
internal class GitSizeSha256Test : GitSizeTest() {
    override val format = "sha256"
}
