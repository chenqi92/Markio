package com.welape.markio.library

import java.io.ByteArrayOutputStream
import java.io.File
import java.net.URI
import java.net.http.HttpClient
import java.net.http.HttpRequest.BodyPublishers
import java.net.http.HttpResponse.BodyHandlers
import java.util.UUID
import org.json.JSONObject

/** 本机没有那个假服务的，要它的测试整个跳过，写明缺什么。 */
internal const val FAKE = "MARKIO_FAKE"

/** 几端共用的假服务（`sync/fake`），里面是真的 `git http-backend`。只听 127.0.0.1，这次测试自己开、自己关。 */
internal object FakeHost {
    /** 仓库放在哪里。`MARKIO_SCRATCH` 可以换到真的磁盘上量时间。 */
    val root: File = File(scratches, "markio-fake-${UUID.randomUUID()}").also { it.mkdirs() }
    val at: String
    private val web = HttpClient.newHttpClient()

    init {
        // 跑测试的一没，输入就断了，它跟着停，自己的东西也收走。
        val going = ProcessBuilder(
            "/bin/sh", "-c", "\"$0\" -at 127.0.0.1:0 -root \"$1\" </dev/null 2>/dev/null & p=$!; cat >/dev/null; kill \$p; wait \$p; rm -rf \"$1\"", System.getenv(FAKE), root.path,
        ).redirectError(ProcessBuilder.Redirect.DISCARD).start()
        at = JSONObject(checkNotNull(going.inputStream.bufferedReader().readLine()) { "假服务没有起来" }).getString("at")
        Runtime.getRuntime().addShutdownHook(Thread { going.outputStream.close() })
    }

    fun post(address: String, body: String = ""): String {
        val reply = web.send(java.net.http.HttpRequest.newBuilder(URI(address)).POST(BodyPublishers.ofString(body)).build(), BodyHandlers.ofString())
        check(reply.statusCode() in 200..299) { "假服务说 ${reply.statusCode()}：${reply.body()}" }
        return reply.body()
    }
}

/** 请求的正文，不管是整个拿着的还是一段一段送的。 */
internal val HttpRequest.bytes: ByteArray get() = cargo?.let { ByteArrayOutputStream().also(it::pour).toByteArray() } ?: body ?: ByteArray(0)
internal val HttpRequest.words: String get() = String(bytes)
internal val HttpRequest.isPush: Boolean get() = method == "POST" && url.encodedPath.endsWith("/git-receive-pack")

/** 推之前打的那一次招呼。 */
internal val HttpRequest.isGreeting: Boolean get() = method == "GET" && "git-receive-pack" in url.query.orEmpty()
internal val HttpRequest.isRefs: Boolean get() = body != null && "command=ls-refs" in words
internal val HttpRequest.isFetch: Boolean get() = body != null && "command=fetch" in words

/** 要目录的，不是单独要几个文件的。 */
internal val HttpRequest.isTrees: Boolean get() = isFetch && "deepen 1" in words

/** 一个新的仓库，对面是真的 git。里面有什么，直接去它的文件夹里用 git 看。`by` 是换一个文件夹、换一条分支。 */
internal class FakeGit(format: String = "sha1", private val by: (Place.Origin.Git) -> Place.Origin.Git = { it }) : FakeServer(), Streaming {
    private val web = Web(timeout = 60)
    private val home: String
    val repo: File
    private var last: Pair<String, Map<String, String>>? = null

    init {
        val made = JSONObject(FakeHost.post("${FakeHost.at}/new?kind=git&format=$format"))
        home = made.getString("at")
        repo = File(FakeHost.root, "${made.getString("name")}/notes.git")
        git("config", "core.precomposeUnicode", "false")
    }

    val address: String = "$home/notes.git"
    val origin: Place.Origin.Git get() = by(Place.Origin.Git(address, "main", user = "chen"))

    /** 不用了。资料库关上的时候不能跟着没，还要再打开。 */
    fun shut() {
        web.close()
        repo.parentFile.deleteRecursively()
    }

    override fun remote(over: Transport): Remote = origin.remote(typed(TOKEN, over), over)!!

    override fun isList(request: HttpRequest) = request.isRefs || request.isTrees

    override suspend fun send(request: HttpRequest): HttpReply = note(request)?.let { wrong(it, request) } ?: web.send(request)

    /** 和真的一样，一边来一边给。 */
    override suspend fun stream(request: HttpRequest, begin: () -> Unit, most: Long?, take: (ByteArray, Int) -> Boolean): HttpReply {
        val reply = wrong(note(request) ?: return web.stream(request, begin, most, take), request)
        if (!reply.isDone) return reply
        begin()
        take(reply.body, reply.body.size)
        return HttpReply(reply.status, reply.headers)
    }

    private suspend fun wrong(fault: Fault, request: HttpRequest): HttpReply = when (fault) {
        Fault.Lost -> throw broken()
        Fault.Silent -> throw silent()
        Fault.ReplyLost -> {
            web.send(request)
            throw broken()
        }
        Fault.Login -> login
        Fault.Cut -> {
            val body = request.bytes
            web.send(HttpRequest(request.method, request.url, request.headers, body.copyOf(body.size / 2)))
            throw broken()
        }
        Fault.HalfList -> web.send(request).let { HttpReply(it.status, it.headers, it.body.copyOf(it.body.size / 2)) }
        Fault.EmptyList -> HttpReply(200, body = "0000".toByteArray())
        is Fault.Status -> HttpReply(fault.code)
        is Fault.Slow -> HttpReply(fault.code, mapOf("retry-after" to "${fault.seconds}"))
    }

    /** 让真的服务出一次岔子，写法见 `sync/fake/README.md`。 */
    fun breakOnce(vararg fault: Pair<String, Any>) {
        FakeHost.post("$home/fault", JSONObject(fault.toMap()).toString())
    }

    // 用真的 git 看、改

    /** 在仓库里跑一句 git，拿它的输出。`index` 是索引写在哪里。 */
    fun raw(vararg words: String, input: ByteArray = ByteArray(0), index: File? = null): ByteArray {
        val about = ProcessBuilder("git", "-C", repo.path, "-c", "core.quotePath=false", *words)
        about.environment() += mapOf(
            "GIT_AUTHOR_NAME" to "别人", "GIT_AUTHOR_EMAIL" to "other@example.com", "GIT_COMMITTER_NAME" to "别人", "GIT_COMMITTER_EMAIL" to "other@example.com",
            "GIT_CONFIG_NOSYSTEM" to "1", "GIT_CONFIG_GLOBAL" to "/dev/null",
        )
        if (index != null) about.environment()["GIT_INDEX_FILE"] = index.path
        val going = about.start()
        val errors = StringBuilder()
        val listening = Thread { errors.append(going.errorStream.bufferedReader().readText()) }.also(Thread::start)
        val writing = Thread { going.outputStream.use { runCatching { it.write(input) } } }.also(Thread::start)
        val out = going.inputStream.readBytes()
        writing.join()
        listening.join()
        check(going.waitFor() == 0) { "git ${words.joinToString(" ")}：$errors" }
        return out
    }

    fun git(vararg words: String): String = String(raw(*words)).trim()

    fun head(branch: String = "main"): String? = git("for-each-ref", "--format=%(objectname)", "refs/heads/$branch").ifEmpty { null }

    /** 这条分支上一共几个提交。 */
    fun count(branch: String = "main"): Int = if (head(branch) == null) 0 else git("rev-list", "--count", branch).toInt()

    /** 一项的模式和编号。 */
    data class Entry(val mode: String, val id: String)

    fun tree(branch: String = "main"): Map<String, Entry> = if (head(branch) == null) emptyMap() else String(raw("ls-tree", "-r", "-z", branch)).split('\u0000').filter { it.isNotEmpty() }.associate { line ->
        val (about, path) = line.split('\t', limit = 2)
        path to about.split(' ').let { Entry(it[0], it[2]) }
    }

    override val all: Map<String, String>
        get() {
            val at = origin
            val head = head(at.branch) ?: return emptyMap()
            last?.let { if (it.first == head) return it.second }
            val files = tree(at.branch).filter { it.value.mode.startsWith("100") && (at.path.isEmpty() || it.key.startsWith("${at.path}/")) }.toList()
            val out = raw("cat-file", "--batch", input = files.joinToString("") { "${it.second.id}\n" }.toByteArray())
            val all = HashMap<String, String>()
            var from = 0
            for ((path, _) in files) {
                val end = (from until out.size).first { out[it] == '\n'.code.toByte() }
                val size = String(out, from, end - from).split(' ')[2].toInt()
                val name = if (at.path.isEmpty()) path else path.removePrefix("${at.path}/")
                if (!Skipped.hidesPath(name)) all[name] = String(out, end + 1, size)
                from = end + 1 + size + 1
            }
            last = head to all
            return all
        }

    override fun put(text: String, path: String) {
        commit(path to text)
    }

    override fun delete(path: String) {
        commit(path to null)
    }

    /** 别人在别处推了一个提交：放上几个、拿掉几个。空的是拿掉。 */
    fun commit(vararg files: Pair<String, String?>, branch: String = "main"): String = commit(files.map { Item(it.first, it.second) }, branch)

    /** `mode` 是链接、子模块、可执行的那种。子模块的 `text` 是它的编号。 */
    class Item(val path: String, val text: String?, val mode: String = "100644")

    fun commit(files: List<Item>, branch: String = "main"): String {
        val parent = head(branch)
        val index = File(repo, "index-${UUID.randomUUID()}")
        try {
            fun go(vararg words: String, input: String = "") = String(raw(*words, input = input.toByteArray(), index = index)).trim()
            if (parent != null) go("read-tree", parent)
            for (file in files) {
                if (file.text == null) {
                    go("update-index", "--index-info", input = "0 ${"0".repeat(parent!!.length)}\t${file.path}\n")
                } else {
                    val id = if (file.mode == "160000") file.text else blob(file.text)
                    go("update-index", "--add", "--cacheinfo", "${file.mode},$id,${file.path}")
                }
            }
            val tree = go("write-tree")
            val commit = if (parent == null) go("commit-tree", tree, input = "别人改的") else go("commit-tree", tree, "-p", parent, input = "别人改的")
            git("update-ref", "refs/heads/$branch", commit)
            return commit
        } finally {
            index.delete()
        }
    }

    /** 放进去一份内容，返回它的编号。 */
    fun blob(text: String): String = String(raw("hash-object", "-w", "--stdin", input = text.toByteArray())).trim()

    /** 直接做一棵树。 */
    fun plant(lines: ByteArray, vararg words: String): String = String(raw("mktree", *words, input = lines)).trim()

    /** 分支指到这棵树上。 */
    fun point(tree: String, branch: String = "main") {
        val parent = head(branch)
        git("update-ref", "refs/heads/$branch", if (parent == null) git("commit-tree", tree, "-m", "别人改的") else git("commit-tree", tree, "-p", parent, "-m", "别人改的"))
    }

    /** 不让写的钩子，说这么一句。返回那个文件，删掉就又让写了。 */
    fun forbid(say: String, hook: String = "update"): File = File(repo, "hooks/$hook").also {
        it.parentFile.mkdirs()
        it.writeText("#!/bin/sh\necho '$say' >&2\nexit 1\n")
        it.setExecutable(true)
    }

    /** 仓库是不是完好的，真的 git 说了算。 */
    fun check() {
        git("fsck", "--strict", "--no-dangling")
    }

    companion object {
        const val TOKEN = "T1"
    }
}

/** 对着真的 git 的几组测试都要用的。 */
internal abstract class GitBench : Bench() {
    /** 两种编号都要试的。 */
    protected val formats = listOf("sha1", "sha256")

    /** 没说的用哪一种。整组换一种再跑一遍的，在下面的类里换掉它。 */
    protected open val format = "sha1"

    /** 随便一个编号，子模块用。 */
    protected val spare: String get() = "1".repeat(if (format == "sha1") 40 else 64)

    protected fun git(format: String = this.format, by: (Place.Origin.Git) -> Place.Origin.Git = { it }) = FakeGit(format, by).also { closeLater { it.shut() } }

    protected fun rig(server: FakeServer, name: String = "书房", width: Int = 1, gap: Long = 0, isBlind: Boolean = false) = Rig(this, server, name, width, gap, isBlind)

    /** 推的那一下在路上耽搁了，这边等不到；以后再把它送到。网从那时起一直断着。 */
    protected fun late(server: FakeGit): () -> HttpRequest {
        var caught: HttpRequest? = null
        server.fail { ask ->
            // 篮子一会儿就收走了，趁现在整个抄下来。
            if (ask.isPush && caught == null) caught = HttpRequest(ask.method, ask.url, ask.headers, ask.bytes)
            if (caught != null) Fault.Lost else null
        }
        return { checkNotNull(caught) { "没有推过" } }
    }

    /** 单独去要文件内容的有几次。 */
    protected val FakeGit.blobs: Int get() = requests.count { it.isFetch && !it.isTrees }
    protected val FakeGit.pushes: Int get() = requests.count { it.isPush }

    protected fun fine(report: Engine.Report): Engine.Report = report.also {
        check(it.stopped == null && it.refused == null && it.troubles.isEmpty() && it.held.isEmpty()) { "${it.stopped?.message}${it.refused}${it.troubles}${it.held}" }
    }

    protected suspend fun fine(device: Rig): Engine.Report = fine(device.sync())

    /** 两台都有同样的五篇，对面也是。 */
    protected suspend fun five(format: String = this.format): Triple<FakeGit, Rig, Rig> {
        val server = git(format)
        val one = rig(server)
        val two = rig(server, "手机")
        for (at in 0 until 5) one.put("$at.md" to lines(at * 10, at * 10 + 6))
        fine(one)
        fine(two)
        server.forgetRequests()
        return Triple(server, one, two)
    }

    protected fun same(server: FakeGit, vararg devices: Rig) {
        for (device in devices) kotlin.test.assertEquals(server.all.toSortedMap(), device.disk.all().toSortedMap())
        server.check()
    }

    /** 没有规律的一段，压不小。 */
    protected fun noise(size: Int, seed: Int = 1): ByteArray = ByteArray(size).also(kotlin.random.Random(seed)::nextBytes)

    /** 几段话，每段都不一样。 */
    protected fun lines(from: Int, to: Int): String = words(from until to)
}
