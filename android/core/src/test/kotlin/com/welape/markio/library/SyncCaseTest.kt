package com.welape.markio.library

import com.welape.markio.library.git.GitAddress
import com.welape.markio.library.git.GitCommit
import com.welape.markio.library.git.GitEntry
import com.welape.markio.library.git.GitFormat
import com.welape.markio.library.git.GitItem
import com.welape.markio.library.git.GitMessage
import com.welape.markio.library.git.GitPack
import com.welape.markio.library.git.GitPointer
import com.welape.markio.library.git.GitSight
import com.welape.markio.library.git.GitTree
import com.welape.markio.library.git.GitVerdict
import com.welape.markio.library.git.GitWire
import com.welape.markio.library.git.PacketReader
import com.welape.markio.library.git.Packing
import com.welape.markio.library.git.Spool
import com.welape.markio.library.signin.Grant
import com.welape.markio.library.signin.Service
import com.welape.markio.library.signin.Services
import com.welape.markio.library.signin.Tokens
import com.welape.markio.text.fieldsOf
import com.welape.markio.text.plain
import com.welape.markio.text.sync
import com.welape.markio.text.texts
import java.io.ByteArrayOutputStream
import java.io.File
import java.time.Instant
import java.time.ZoneOffset
import java.util.Base64
import kotlin.test.Test
import kotlin.test.assertContentEquals
import kotlin.test.assertEquals
import kotlin.test.assertFailsWith
import kotlin.test.assertFalse
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue
import okhttp3.HttpUrl.Companion.toHttpUrl
import org.json.JSONObject
import org.junit.jupiter.api.Disabled

/** `sync/` 里几端共用的名单和用例，每一个文件、每一条都跑。 */
class SyncCaseTest {
    /** 哪个文件归谁跑。 */
    private val runs = mapOf<String, () -> Unit>(
        "dropbox.json" to { DriveCases.run(read("cases/dropbox.json"), isOne = false) },
        "git.json" to ::git,
        "ignore.json" to ::ignoring,
        "login.json" to ::login,
        "names.json" to { DriveCases.names(read("cases/names.json")) },
        "onedrive.json" to { DriveCases.run(read("cases/onedrive.json"), isOne = true) },
        "pair.json" to { PairAndReadOnlyCases.pair(read("cases/pair.json")) },
        "pause.json" to { DriveCases.pause(read("cases/pause.json")) },
        "push.json" to ::push,
        "readonly.json" to { PairAndReadOnlyCases.readonly(read("cases/readonly.json")) },
        "scenes.json" to { DriveCases.checkScenes(read("cases/scenes.json")) },
        "sharepoint.json" to { DriveCases.run(read("cases/sharepoint.json"), isOne = true) },
    )

    /** 磁盘上多出来一个没有人跑的，这一条就不过。 */
    @Test fun 没有哪一份用例漏了() = assertEquals(File(sync, "cases").list()!!.sorted(), runs.keys.sorted())
    @Test fun 自己说git的协议() = git()
    @Test fun 不同步哪些() = ignoring()
    @Test fun 登录和换令牌() = login()
    @Test fun 推不过去和转到别处() = push()
    @Test fun OneDrive的用例() = runs.getValue("onedrive.json")()
    @Test fun Dropbox的用例() = runs.getValue("dropbox.json")()
    @Test fun 单位SharePoint的用例() = runs.getValue("sharepoint.json")()
    @Test fun 让歇一会儿的用例() = runs.getValue("pause.json")()
    @Test fun 网盘名字的用例() = runs.getValue("names.json")()
    @Test fun 场景清单的检查() = runs.getValue("scenes.json")()
    @Test fun 设备配对与二维码用例() = runs.getValue("pair.json")()
    @Test fun 只读网盘与隐式登录用例() = runs.getValue("readonly.json")()

    @Test
    fun 名单和共用的那一份一字不差() {
        val all = (read("services.json")["services"] as List<*>).map(::fieldsOf)
        assertEquals(all.map { it["id"] }, Services.all.map { it.id })
        for ((mine, want) in Services.all.zip(all)) {
            val redirect = want["redirects"]?.let { fieldsOf(it)["android"] }
            assertEquals(
                listOf(want["name"], want["app"], want["token"], want["scope"], want["register"], want["authorize"], want["device"], redirect, fieldsOf(want["extra"])),
                listOf(mine.name, mine.app, mine.token, mine.scope, mine.register, mine.authorize, mine.device, mine.redirect, mine.extra),
            )
            // 总有一种办法能登录，都走加密的。
            assertTrue(mine.authorize != null || mine.device != null)
            for (url in listOfNotNull(mine.authorize, mine.device, mine.token)) assertTrue(url.startsWith("https://"), url)
        }
        // 不认识的字段、少了的字段要报错，不能悄悄漏掉。
        for (more in listOf("\"token\":\"\",\"新的\":1", "")) {
            assertFailsWith<IllegalArgumentException> { Services.read("""{"about":"","services":[{"id":"a","name":"","app":"","scope":"","register":""${if (more.isEmpty()) "" else ",$more"}}]}""") }
        }
        assertEquals("github", Services.forRepo("https://github.com/chen/notes.git")?.id)
        assertNull(Services.forRepo("https://git.example.com/chen/notes.git"))
    }

    // 读

    private fun read(file: String): Map<String, Any?> = fieldsOf(plain(JSONObject(File(sync, file).readText())))

    /** 多出来的多半是名字写错了，其实没检查，所以要报错。 */
    private fun known(value: Any?, vararg known: String): Map<String, Any?> = fieldsOf(assertNotNull(value)).also { one -> (one.keys - known.toSet()).let { assertTrue(it.isEmpty(), "不认识的字段 $it：$one") } }

    private fun each(value: Any?, vararg known: String): List<Map<String, Any?>> = (value as List<*>).map { known(it, *known) }.also { assertTrue(it.isNotEmpty()) }

    private fun Map<String, Any?>.text(name: String): String = assertNotNull(this[name] as? String, "少了 $name：$this")
    private fun Map<String, Any?>.maybe(name: String): String? = this[name] as String?
    private fun Map<String, Any?>.number(name: String): Long = (assertNotNull(this[name], "少了 $name：$this") as Double).toLong()
    private fun Map<String, Any?>.bytes(name: String): ByteArray = Base64.getDecoder().decode(text(name))

    @Suppress("UNCHECKED_CAST")
    private fun table(value: Any?): Map<String, String> = fieldsOf(value) as Map<String, String>

    private fun fault(work: () -> Unit): String = when (val code = throws<Trouble> { work() }.code) {
        Trouble.Code.BadCredentials -> "login"
        Trouble.Code.BadServer -> "badServer"
        Trouble.Code.Cancelled -> "cancelled"
        Trouble.Code.Slow -> "expired"
        else -> "$code"
    }

    // 不同步的

    private fun ignoring() {
        val file = known(read("cases/ignore.json"), "about", "paths", "cases")
        val paths = texts(file["paths"])!!
        for (one in each(file["cases"], "name", "rules", "out")) {
            val rules = Ignoring(one.text("rules"))
            assertEquals(texts(one["out"])!!.sorted(), paths.filter(rules::holds).sorted(), one.text("name"))
        }
    }

    // 登录

    private fun form(text: String): Map<String, String> = text.split('&').associate { part -> decodedPlace(part.substringBefore('='))!! to decodedPlace(part.substringAfter('='))!! }

    private fun shape(value: Any?): Grant.Shape = known(value, "access", "refresh", "until").let { Grant.Shape("a", "APP", it.text("access"), it.maybe("refresh"), (it["until"] as Double?)?.toLong()) }

    private fun login() {
        val file = known(read("cases/login.json"), "about", "challenge", "authorize", "returns", "exchange", "tokens", "renew", "device", "git", "addresses", "messages")
        for (one in each(file["challenge"], "verifier", "out")) assertEquals(one.text("out"), Tokens.challenge(one.text("verifier")))

        val asked = known(file["authorize"], "service", "redirect", "verifier", "state", "query")
        val about = known(asked["service"], "authorize", "scope", "extra")
        val service = Service("a", "A", "", "https://a.example/token", about.text("scope"), "", authorize = about.text("authorize"), extra = table(about["extra"]))
        val (back, verifier, state) = Triple(asked.text("redirect"), asked.text("verifier"), asked.text("state"))
        val page = Tokens.page(service, "APP", back, verifier, state).split('?')
        assertEquals(service.authorize, page[0])
        assertEquals(table(asked["query"]), form(page[1]))

        for (one in each(file["returns"], "name", "url", "out", "error")) {
            // 不是我们发起的，不认，接着等。
            if (one["error"] == null || one["error"] == "stranger") assertEquals(one.maybe("out"), Tokens.code(one.text("url"), back, state), "$one")
            else assertEquals(one.text("error"), fault { Tokens.code(one.text("url"), back, state) }, "$one")
        }

        assertEquals(table(known(file["exchange"], "form")["form"]), form(Tokens.exchange("APP", "C1", back, verifier)))

        for (one in each(file["tokens"], "name", "before", "body", "at", "out", "error")) {
            val before = one["before"]?.let { Grant(shape(it)) }
            fun got() = Tokens.read(one.text("body").toByteArray(), one.number("at"), "a", "APP", before)
            if (one["error"] != null) assertEquals(one.text("error"), fault { got() }, "$one") else assertEquals(shape(one["out"]), got().inside, "$one")
        }

        for (one in each(file["renew"], "name", "until", "at", "out")) assertEquals(one["out"], Tokens.isDue((one["until"] as Double?)?.toLong(), one.number("at")), "$one")

        for (one in each(file["device"], "body", "interval", "out", "next")) {
            fun got() = Tokens.pause(one.text("body").toByteArray(), one.number("interval").toInt())
            if (one["out"] == "wait" || one["out"] == "done") assertEquals((one["next"] as Double?)?.toInt(), got(), "$one") else assertEquals(one.text("out"), fault { got() }, "$one")
        }

        for (one in each(file["git"], "host", "user", "token", "oauth", "out")) {
            assertEquals(one.text("out"), "${GitAddress.userFor(one.text("host"), one.text("user"), one["oauth"] as Boolean)}:${one.text("token")}")
        }

        for (one in each(file["addresses"], "text", "out", "branch", "folder", "user", "token")) {
            val got = GitAddress.read(one.text("text"))
            assertEquals(one.maybe("out"), got?.address, "$one")
            assertEquals(listOf("branch", "folder", "user", "token").map { one.maybe(it).orEmpty() }, listOf(got?.branch, got?.folder, got?.user, got?.token).map { it.orEmpty() }, "$one")
        }

        for (one in each(file["messages"], "put", "new", "gone", "out")) assertEquals(one.text("out"), GitMessage.of(texts(one["put"])!!, texts(one["new"])!!, texts(one["gone"])!!))
    }

    // 推不过去、分支、转到别处

    private fun push() {
        val file = known(read("cases/push.json"), "about", "refusals", "refs", "hops")
        for (one in each(file["refusals"], "say", "aside", "out")) {
            val verdict = GitVerdict(false, one.text("say"), one.text("aside"))
            assertEquals(one["out"], if (verdict.isRace) "race" else if (verdict.isPolicy) "policy" else "later", "$one")
        }
        for (one in each(file["refs"], "name", "branch", "bytes", "out")) {
            val got: Any = try {
                val refs = GitWire.readRefs(one.bytes("bytes"), GitFormat.Sha1)
                val branch = one.text("branch").ifEmpty { refs.default }
                refs.tip(branch)?.let { mapOf("head" to it, "branch" to branch) } ?: "empty"
            } catch (trouble: Trouble) {
                if (trouble.code == Trouble.Code.NotFound) "missing" else if (trouble.code == Trouble.Code.BadServer) "cut" else trouble.message
            }
            assertEquals(one["out"], got, one.text("name"))
        }
        for (one in each(file["hops"], "from", "to", "out", "key")) {
            val (follows, keepsKey) = GitAddress.hop(one.text("from").toHttpUrl(), one.text("to").toHttpUrl())
            assertEquals(one["out"] to one["key"], (if (follows) "follow" else "stop") to (follows && keepsKey), "$one")
        }
    }

    // Git

    private fun git() {
        val file = known(read("cases/git.json"), "about", "packets", "repos", "reports", "pointers")
        for (one in each(file["packets"], "name", "bytes", "out", "error")) {
            fun got() = PacketReader.read(one.bytes("bytes"))
            if (one["error"] != null) throws<Trouble> { got() } else assertEquals(one["out"], got().map { packet -> packet.mark?.ordinal?.toDouble() ?: String(packet.data) }, one.text("name"))
        }
        for (one in each(file["reports"], "name", "bytes", "out", "say")) {
            val got = GitWire.readPushed(one.bytes("bytes"), "refs/heads/main")
            assertEquals(one["out"], if (got.isTaken == true) "ok" else if (got.isTaken == false) "rejected" else "unknown", one.text("name"))
            assertEquals(one.maybe("say").orEmpty(), got.say, one.text("name"))
        }
        for (one in each(file["pointers"], "text", "size")) assertEquals((one["size"] as Double?)?.toLong(), GitPointer.size(one.text("text").toByteArray()), "$one")
        val repos = each(file["repos"], "format", "advert", "refs", "fetches", "error", "commit")
        assertEquals(listOf("sha1", "sha256"), repos.map { it.text("format") }.sorted())
        repos.forEach(::repo)
    }

    /** 回应里的包拿出来看一遍。 */
    private fun open(body: ByteArray, format: GitFormat, known: Map<String, GitItem>): GitPack = GitPack.open(unwrapped(body), format, known::get)

    private fun unwrapped(body: ByteArray): Spool {
        val spool = Spool()
        val unwrapping = GitWire.Unwrapping(spool)
        // 一个字节一个字节地来，也拆得对。
        for (byte in body) unwrapping.feed(byteArrayOf(byte))
        unwrapping.finish()
        return spool
    }

    private fun repo(repo: Map<String, Any?>) {
        val talents = GitWire.greeting(repo.bytes("advert"))
        val format = talents.format
        assertEquals(repo.text("format"), format.label)
        assertTrue(talents.canFilter && talents.tellsUnborn)
        // 从推拉用的那个地址来的，前面会多一段。
        assertEquals(talents, GitWire.greeting("001e# service=git-upload-pack\n0000".toByteArray() + repo.bytes("advert")))

        val refs = known(repo["refs"], "bytes", "head", "out")
        val got = GitWire.readRefs(refs.bytes("bytes"), format)
        assertEquals(refs.text("head"), got.head)
        assertFalse(got.isUnborn)
        assertEquals(table(refs["out"]), got.branches)
        throws<Trouble> { GitWire.readRefs(refs.bytes("bytes").let { it.copyOf(it.size - 4) }, format) }

        val error = known(repo["error"], "bytes", "say")
        assertTrue(throws<Trouble> { unwrapped(error.bytes("bytes")) }.message.endsWith(error.text("say")))

        val known = HashMap<String, GitItem>()
        var last: GitSight? = null
        for (one in each(repo["fetches"], "name", "request", "want", "have", "noFiles", "bytes", "commit", "shallow", "tree", "files", "blob")) {
            val isWhole = one["blob"] == null
            val ask = GitWire.askFetch(talents, listOf(one.text("want")), one.maybe("have"), isWhole, onlyFolders = one["noFiles"] != null)
            // 样本里那一条说了 thin-pack，我们不说，别的一字不差。
            assertEquals(String(one.bytes("request")).replace("000ethin-pack\n", ""), String(ask))
            val body = one.bytes("bytes")
            if (one["have"] != null) throws<Trouble> { open(body, format, emptyMap()) }
            val found = open(body, format, known)
            val items = (found.commits.keys + found.trees.keys + found.blobs).associateWith { found.read(it)!! }
            assertEquals(found.size, items.size)
            for ((id, item) in items) assertEquals(id, format.id(item.kind, item.data))
            // 断在哪里、哪一个字节坏了，都不能当成好的。
            for (cut in listOf(4, body.size / 2, body.size - 5)) throws<Trouble> { open(body.copyOf(cut), format, known) }
            val pack = ByteArray(unwrapped(body).size.toInt()).also { unwrapped(body).read(0, it) }
            for (at in listOf(13, pack.size / 2, pack.size - 1)) {
                val broken = pack.copyOf().also { it[at] = (it[at].toInt() xor 0x10).toByte() }
                throws<Trouble> { GitPack.open(Spool().also { it.write(broken) }, format, known::get) }
            }
            if (!isWhole) {
                assertContentEquals(one.bytes("blob"), items.getValue(one.text("want")).data)
                assertEquals(1, items.size)
                continue
            }
            known += items
            val commit = one.text("commit")
            val trees = known.filterValues { it.kind == "tree" }.mapValues { it.value.data }
            last = GitSight(format, commit, GitCommit.treeOf(known.getValue(commit).data), trees)
            assertTrue(last.isWhole())
            assertEquals(tree(one["tree"]), flat(last))
            for ((path, data) in table(one["files"])) assertContentEquals(Base64.getDecoder().decode(data), known.getValue(last.find(path)!!.id).data, path)
            assertEquals(one["noFiles"] != null, items.values.none { it.kind == "blob" })
            // 原样再装一遍，读回来还是那些。
            val cargo = Packing(format).also { items.values.forEach(it::add) }
            val out = ByteArrayOutputStream().also(cargo::pour).toByteArray()
            assertEquals(cargo.size, out.size.toLong())
            val again = GitPack.open(Spool().also { it.write(out) }, format)
            for ((id, item) in items) assertContentEquals(item.data, again.read(id)!!.data)
            for ((id, data) in trees) assertEquals(id, format.id("tree", GitTree.write(GitTree.read(data, format))))
        }

        val made = known(repo["commit"], "on", "put", "gone", "author", "when", "zone", "message", "tree", "root", "id")
        val before = last!!
        val changes = table(made["put"]).mapValues { (path, data) -> GitSight.Change(format.id("blob", Base64.getDecoder().decode(data)), before.find(path)?.mode ?: GitEntry.PLAIN) } +
            texts(made["gone"])!!.associateWith { GitSight.Change(null) }
        assertEquals(made.text("on"), before.commit)
        val fresh = HashMap<String, ByteArray>()
        val root = before.with(changes, fresh)
        assertEquals(made.text("root"), root)
        assertEquals(tree(made["tree"]), flat(GitSight(format, null, root, before.objects + fresh)))
        val (name, mail) = made.text("author").removeSuffix(">").split(" <")
        val at = Instant.ofEpochSecond(made.number("when")).atZone(ZoneOffset.of(made.text("zone")))
        assertEquals(made.text("id"), format.id("commit", GitCommit(root, before.commit, name, mail, at, made.text("message")).bytes()))
    }

    private fun tree(value: Any?): Map<String, String> = fieldsOf(value).mapValues { texts(it.value)!!.joinToString(" ") }

    private fun flat(sight: GitSight): Map<String, String> {
        val all = HashMap<String, String>()
        fun walk(id: String, folder: String) {
            for (entry in sight.entries(id)!!) if (entry.isFolder) walk(entry.id, "$folder${entry.text}/") else all[folder + entry.text] = "${entry.mode} ${entry.id}"
        }
        walk(sight.root!!, "")
        return all
    }
}
