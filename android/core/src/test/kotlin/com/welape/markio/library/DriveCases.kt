package com.welape.markio.library

import com.welape.markio.library.drives.Atlas
import com.welape.markio.library.drives.Breather
import com.welape.markio.library.drives.CloudJson
import com.welape.markio.library.drives.Dropbox
import com.welape.markio.library.drives.Listening
import com.welape.markio.library.drives.OneDrive
import com.welape.markio.library.drives.Thing
import com.welape.markio.library.signin.Grant
import com.welape.markio.library.signin.Key
import com.welape.markio.library.signin.Services
import com.welape.markio.library.signin.SignIn
import com.welape.markio.text.fieldsOf
import com.welape.markio.text.plain
import com.welape.markio.text.sync
import com.welape.markio.text.texts
import java.io.File
import java.util.Locale
import kotlin.test.assertEquals
import kotlin.test.assertFailsWith
import kotlin.test.assertNotNull
import kotlin.test.assertTrue
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.runBlocking
import org.json.JSONArray
import org.json.JSONObject

/** 照 `onedrive.json`、`dropbox.json`、`sharepoint.json`、`pause.json`、`names.json`、`scenes.json` 里写的一来一回，一个请求都不多、不少。 */
internal object DriveCases {
    private val apis = setOf(
        "https://graph.microsoft.com",
        "https://microsoftgraph.chinacloudapi.cn",
        "https://api.dropboxapi.com",
        "https://content.dropboxapi.com",
    )

    private val sure = RemoteTraits(
        guardsWrites = true,
        guardsRemoval = true,
        canMove = true,
        guardsNewMove = true,
        tellsTag = true,
    )

    private val secretTokenRegex = Regex("""\b[TSR]\d+\b""")

    fun containsSecretToken(text: String): Boolean = secretTokenRegex.containsMatchIn(text)

    fun readFile(file: String): Map<String, Any?> = fieldsOf(plain(JSONObject(File(sync, file).readText())))

    fun known(value: Any?, vararg names: String): Map<String, Any?> = fieldsOf(assertNotNull(value)).also { one ->
        val extra = one.keys - names.toSet()
        check(extra.isEmpty()) { "不认识的字段 $extra：$one" }
    }

    fun each(value: Any?, vararg names: String): List<Map<String, Any?>> =
        (value as List<*>).map { known(it, *names) }.also { check(it.isNotEmpty()) }

    private fun Map<String, Any?>.text(name: String): String = checkNotNull(this[name] as? String) { "少了 $name：$this" }
    private fun Map<String, Any?>.maybe(name: String): String? = this[name] as? String
    private fun Map<String, Any?>.number(name: String): Int = (checkNotNull(this[name]) { "少了 $name：$this" } as Number).toInt()
    private fun Map<String, Any?>.real(name: String): Double = (checkNotNull(this[name]) { "少了 $name：$this" } as Number).toDouble()
    private fun Map<String, Any?>.flag(name: String): Boolean = checkNotNull(this[name] as? Boolean) { "少了 $name：$this" }

    class Script : Transport, SecretStore {
        private val gate = Any()
        private var exchanges: List<List<Map<String, Any?>>> = emptyList()
        private var at = 0
        private var due: String? = null
        var data: ByteArray = ByteArray(0)
        lateinit var stored: Grant.Shape
        private var rawSecret: String? = null
        private val faults = ArrayList<String>()

        override fun secret(name: String): String? = synchronized(gate) { rawSecret }

        override fun set(secret: String?, name: String) = synchronized(gate) {
            rawSecret = secret
            if (secret != null) Grant.of(secret)?.let { stored = it.inside }
        }

        private fun fail(msg: String): Nothing {
            synchronized(gate) { faults.add(msg) }
            throw IllegalStateException(msg)
        }

        fun begin(list: List<*>) {
            val parsed = list.map { item ->
                val pair = item as? List<*> ?: throw IllegalStateException("exchanges 格式不对")
                check(pair.size == 2) { "exchanges 长度不对" }
                listOf(fieldsOf(pair[0]), fieldsOf(pair[1]))
            }
            synchronized(gate) {
                exchanges = parsed
                at = 0
            }
        }

        fun end() {
            val problem = synchronized(gate) {
                skipLocked(null)
                when {
                    at != exchanges.size -> "少问了第 ${at + 1} 条：${exchanges[at][0]}"
                    faults.isNotEmpty() -> faults.joinToString("；")
                    else -> null
                }
            }
            if (problem != null) throw IllegalStateException(problem)
        }

        private fun skipLocked(ask: HttpRequest?) {
            while (at < exchanges.size && exchanges[at][0].containsKey("optional")) {
                if (ask != null && exchanges[at][0]["url"] == ask.url.toString()) break
                at += 1
            }
        }

        override suspend fun send(request: HttpRequest): HttpReply {
            val pair = synchronized(gate) {
                skipLocked(request)
                if (at >= exchanges.size) {
                    val msg = "多问了一次：${request.method} ${request.url}"
                    faults.add(msg)
                    throw IllegalStateException(msg)
                }
                exchanges[at++]
            }
            val want = known(pair[0], "method", "url", "headers", "body", "part", "optional")
            val wantMethod = want.text("method")
            val wantUrl = want.text("url")
            if (request.method != wantMethod || request.url.toString() != wantUrl) {
                fail("请求不对：要 $wantMethod $wantUrl，是 ${request.method} ${request.url}")
            }
            guardSecrets(request)

            val reqHeaders = request.headers.entries.associate { it.key.lowercase(Locale.ROOT) to it.value }
            val expectedHeaders = LinkedHashMap<String, String?>()
            if ("headers" in want) {
                val rawHeaders = want["headers"] as? Map<*, *> ?: emptyMap<Any?, Any?>()
                for ((k, v) in rawHeaders) expectedHeaders["$k".lowercase(Locale.ROOT)] = v as? String
            }
            if ("authorization" !in expectedHeaders) {
                expectedHeaders["authorization"] = if (request.url.encodedPath.endsWith("/token")) null else "Bearer T1"
            }
            for ((name, wanted) in expectedHeaders) {
                val actual = reqHeaders[name]
                if (name == "dropbox-api-arg") {
                    if (actual == null || wanted == null) fail("缺少头 $name")
                    if (!actual.all { it.code < 0x7f }) fail("头里只能是 ASCII：$actual")
                    assertSameJsonOrText(wanted, actual)
                } else if (actual != wanted) {
                    fail("头 $name 不对：要 $wanted，是 $actual")
                }
            }
            if ("body" in want) {
                assertSameJsonOrText(want.text("body"), String(request.bytes, Charsets.UTF_8))
            }
            if ("part" in want) {
                val bounds = want["part"] as List<*>
                val start = (bounds[0] as Number).toInt()
                val end = (bounds[1] as Number).toInt()
                val slice = data.copyOfRange(start, end)
                if (!request.bytes.contentEquals(slice)) fail("正文不是 [$start, $end) 那一段")
            }

            val say = pair[1]
            if ("lost" in say) {
                known(say, "lost")
                throw Trouble(Trouble.Code.Offline, "断了")
            }
            known(say, "status", "headers", "body")
            val status = say.number("status")
            val replyHeaders = LinkedHashMap<String, String>()
            if ("headers" in say) {
                for ((k, v) in fieldsOf(say["headers"])) replyHeaders[k.lowercase(Locale.ROOT)] = v as String
            }
            val answer = say.maybe("body").orEmpty()
            val answerData = answer.toByteArray(Charsets.UTF_8)
            if (request.url.encodedPath.endsWith("/token") && status == 200) {
                val refreshed = CloudJson.maybe(answerData)?.text("refresh_token")
                if (refreshed != null) synchronized(gate) { due = refreshed }
            }
            return HttpReply(status, replyHeaders, answerData)
        }

        private fun guardSecrets(request: HttpRequest) {
            val auth = request.header("authorization").orEmpty()
            val portPart = if (request.url.port == okhttp3.HttpUrl.defaultPort(request.url.scheme)) "" else ":${request.url.port}"
            val authority = "${request.url.scheme}://${request.url.host}$portPart"
            val (currentStored, currentDue) = synchronized(gate) { stored to due }
            if (auth.startsWith("Bearer T") && authority !in apis) {
                fail("接口的令牌送到了 $authority")
            }
            if (auth.startsWith("Bearer S") && authority != "https://${currentStored.site?.host.orEmpty()}") {
                fail("SharePoint 令牌送到了 $authority，该是 https://${currentStored.site?.host.orEmpty()}")
            }
            val query = request.url.encodedQuery
            if (query != null && containsSecretToken(query)) {
                fail("地址查询串里带了令牌：$query")
            }
            if (auth.isNotEmpty() && currentDue != null && currentStored.refresh != currentDue) {
                fail("新的续期令牌 $currentDue 还没存进密钥库（现在是 ${currentStored.refresh}）就发请求了")
            }
        }
    }

    private fun assertSameJsonOrText(want: String, got: String) {
        val trimmed = want.trim()
        if (trimmed.isNotEmpty() && trimmed.first() in "{[") {
            val a = if (trimmed.first() == '{') plain(JSONObject(want)) else plain(JSONArray(want))
            val b = if (trimmed.first() == '{') plain(JSONObject(got)) else plain(JSONArray(got))
            check(a == b) { "JSON 不一样：要 $want，是 $got" }
            return
        }
        check(want == got) { "正文不一样：要 $want，是 $got" }
    }

    fun run(file: Map<String, Any?>, isOne: Boolean) {
        known(file, "about", "cases")
        val cases = each(
            file["cases"],
            "name", "known", "china", "now", "do", "exchanges", "out", "refused", "error", "gone", "wait", "say", "stored", "then",
        )
        val wrong = ArrayList<String>()
        for (one in cases) {
            try {
                runBlocking { play(one, isOne) }
            } catch (error: Throwable) {
                wrong.add("${one["name"]}：${error.message ?: error}")
            }
        }
        assertTrue(wrong.isEmpty(), wrong.joinToString("\n\n"))
    }

    private suspend fun play(one: Map<String, Any?>, isOne: Boolean) {
        Scratch().use { scratch ->
            Ledger(scratch.file("同步.sqlite")).use { ledger ->
                val isChina = "china" in one
                val knownPart = one["known"]?.let { known(it, "files", "folders", "site") }
                val script = Script()
                val serviceId = if (isChina) Services.china.id else if (isOne) "onedrive" else "dropbox"
                val initialSite = knownPart?.get("site")?.let(::siteOf)
                val secret = Grant(Grant.Shape(serviceId, "APP", "T1", refresh = "R1", site = initialSite)).secret
                script.stored = Grant.of(secret)!!.inside
                val nowSeconds = if ("now" in one) one.number("now").toLong() else 1_800_000_000L
                val scope = CoroutineScope(Dispatchers.Default)
                val key = Key(secret, SignIn(script, now = { nowSeconds }), scope)
                key.store("place") { script.set(it, "place") }
                script.set(secret, "place")

                val origin = if (isOne) Place.Origin.OneDrive("F", "笔记", isChina) else Place.Origin.Dropbox("/笔记")
                val remote = origin.remote(key, script)!!
                var clockSeconds = 1.0
                pace(remote) { clockSeconds }

                recall(ledger, knownPart, fieldsOf(one["do"]), isOne)
                remote.use(ledger, isWriting = true)

                step(one, remote, ledger, script, isOne)
                if ("then" in one) {
                    for (next in each(one["then"], "after", "do", "exchanges", "out", "refused", "error", "gone", "wait", "say", "stored")) {
                        clockSeconds += next.real("after")
                        step(next, remote, ledger, script, isOne)
                    }
                }
            }
        }
    }

    fun pace(remote: Remote, clock: () -> Double) {
        when (remote) {
            is OneDrive -> remote.caller.breather = Breather("OneDrive", clock)
            is Dropbox -> remote.caller.breather = Breather("Dropbox", clock)
        }
    }

    private sealed interface Outcome {
        data object Done : Outcome
        data class Text(val text: String) : Outcome
        data class Listened(val changed: Boolean, val pause: Double) : Outcome
        data class Version(val version: RemoteVersion) : Outcome
        data class Listing(val listing: RemoteListing) : Outcome
        data object WasRefused : Outcome
        data class Failed(val trouble: Trouble, val isRefused: Boolean) : Outcome
    }

    private suspend fun step(step: Map<String, Any?>, remote: Remote, ledger: Ledger, script: Script, isOne: Boolean) {
        val work = known(
            step["do"],
            "list", "listen", "create", "replace", "remove", "move", "read", "in", "to", "text", "over", "size", "seed", "slice", "most",
        )
        val seed = if ("seed" in work) work.number("seed") else 0
        script.data = if ("size" in work) {
            val size = work.number("size")
            ByteArray(size) { ((seed + it) % 251).toByte() }
        } else {
            work.maybe("text").orEmpty().toByteArray(Charsets.UTF_8)
        }
        if ("slice" in work) {
            val slice = work.number("slice")
            when (remote) {
                is OneDrive -> remote.piece = slice
                is Dropbox -> remote.pieces = slice to slice
            }
        }
        if ("most" in work && remote is OneDrive) {
            remote.mostAsked = work.number("most")
        }
        script.begin(step["exchanges"] as List<*>)

        val got: Outcome = try {
            perform(remote, work, script.data, isOne)
        } catch (refused: Refused) {
            when (refused) {
                is Refused.Changed -> Outcome.WasRefused
                is Refused.No -> {
                    val trouble = refused.trouble
                    check(!containsSecretToken("${trouble.message}")) { "错误里泄露了令牌：${trouble.message}" }
                    Outcome.Failed(trouble, isRefused = true)
                }
            }
        } catch (trouble: Trouble) {
            check(!containsSecretToken(trouble.message)) { "错误里泄露了令牌：${trouble.message}" }
            Outcome.Failed(trouble, isRefused = false)
        }
        script.end()

        when {
            "error" in step -> {
                val wantKind = step.text("error")
                val failed = got as? Outcome.Failed ?: throw IllegalStateException("该报 $wantKind，结果是 $got")
                val wantWait = if ("wait" in step) step.real("wait") else null
                check(kindOf(failed.trouble) == wantKind && failed.trouble.wait == wantWait) {
                    "错误不对：要 ($wantKind, $wantWait)，是 (${kindOf(failed.trouble)}, ${failed.trouble.wait}) — ${failed.trouble.message}"
                }
                if ("gone" in step && failed.isRefused) {
                    throw IllegalStateException("原来那一份已经没了，不能说成对面什么都没动（Refused）")
                }
                if ("say" in step) {
                    check(failed.trouble.message == step.text("say")) { "提示语不对：要 ${step.text("say")}，是 ${failed.trouble.message}" }
                }
            }
            "refused" in step -> check(got === Outcome.WasRefused) { "该是 refused，结果是 $got" }
            else -> compare(step, got, work, remote, ledger, isOne)
        }

        if ("stored" in step) {
            val wantStored = known(step["stored"], "access", "refresh", "site")
            val wantSite = wantStored["site"]?.let(::siteOf)
            val actual = script.stored
            check(actual.access == wantStored.text("access") && actual.refresh == wantStored.text("refresh") && actual.site == wantSite) {
                "存着的凭据不对：$actual"
            }
        }
    }

    private suspend fun perform(remote: Remote, work: Map<String, Any?>, data: ByteArray, isOne: Boolean): Outcome {
        val over = work["over"]?.let { RemoteVersion(tag = tagOf(fieldsOf(it), isOne), isSettled = true) }
        if ("in" in work) check(work.text("in") == "F") { "in 不是 F" }
        return when {
            "list" in work -> Outcome.Listing(remote.list())
            "listen" in work -> {
                val (changed, pause) = (remote as Listening).listen()
                Outcome.Listened(changed, pause)
            }
            "create" in work -> Outcome.Version(remote.write(data, work.text("create"), null, sure))
            "replace" in work -> Outcome.Version(remote.write(data, work.text("replace"), over, sure))
            "move" in work -> Outcome.Version(remote.move(work.text("move"), work.text("to"), over!!, sure))
            "read" in work -> Outcome.Text(String(remote.read(work.text("read"), over).data, Charsets.UTF_8))
            else -> {
                remote.remove(work.text("remove"), over!!, sure)
                Outcome.Done
            }
        }
    }

    private fun siteOf(raw: Any?): Grant.Site {
        val part = known(raw, "host", "access", "until")
        return Grant.Site(part.text("host"), part.text("access"), if ("until" in part) part.number("until").toLong() else null)
    }

    private fun kindOf(trouble: Trouble): String = when (trouble.code) {
        Trouble.Code.BadServer -> "badServer"
        Trouble.Code.NotFound -> "notFound"
        Trouble.Code.Busy -> "slow"
        Trouble.Code.BadCredentials -> "badCredentials"
        Trouble.Code.Full -> "full"
        Trouble.Code.NoPermission -> "noPermission"
        Trouble.Code.InvalidName -> "badName"
        Trouble.Code.TooLarge -> "tooLarge"
        Trouble.Code.Other -> "moved"
        else -> trouble.code.name
    }

    private fun tagOf(part: Map<String, Any?>, isOne: Boolean): String? =
        if (isOne) (part["cTag"] as? String ?: part["eTag"] as? String) else part["rev"] as? String

    private fun atlasOf(remote: Remote): Atlas = when (remote) {
        is OneDrive -> remote.currentAtlas
        is Dropbox -> remote.atlas
        else -> error("unexpected remote $remote")
    }

    private fun compare(step: Map<String, Any?>, got: Outcome, work: Map<String, Any?>, remote: Remote, ledger: Ledger, isOne: Boolean) {
        when (got) {
            Outcome.Done -> check(step.flag("out")) { "out 不是 true" }
            is Outcome.Text -> {
                val out = known(step["out"], "text")
                check(out.text("text") == got.text) { "读到的字不对：${got.text}" }
            }
            is Outcome.Listened -> {
                val out = known(step["out"], "changes", "backoff")
                check(out.flag("changes") == got.changed && out.real("backoff") == got.pause) {
                    "listen 结果不对：(${got.changed}, ${got.pause})"
                }
            }
            is Outcome.Version -> {
                val want = known(step["out"], "id", "eTag", "cTag", "rev", "hash", "name")
                val targetPath = work.maybe("to") ?: work.maybe("create") ?: work.maybe("replace") ?: ""
                val name = want.maybe("name") ?: Paths.name(targetPath)
                val matches = atlasOf(remote).things.values.filter { it.name == name }
                check(matches.size == 1) { "atlas 里叫 $name 的有 ${matches.size} 个" }
                val thing = matches.single()
                check(got.version.tag == tagOf(want, isOne) && thing.hash == want.maybe("hash") && thing.id == (want.maybe("id") ?: thing.id)) {
                    "写完版本不对：version=${got.version}, thing=$thing"
                }
                if ("eTag" in want) check(thing.eTag == want.maybe("eTag")) { "eTag 不对" }
            }
            is Outcome.Listing -> compareListing(fieldsOf(step["out"]), got.listing, atlasOf(remote), ledger, isOne)
            Outcome.WasRefused, is Outcome.Failed -> throw IllegalStateException("不该失败：$got")
        }
    }

    private fun compareListing(want: Map<String, Any?>, got: RemoteListing, atlas: Atlas, ledger: Ledger, isOne: Boolean) {
        known(want, "files", "unclear", "cursor", "folders")
        check(got.isWhole) { "isWhole 不是 true" }
        val rawFiles = fieldsOf(want["files"])
        check(rawFiles.keys.sorted() == got.files.map { it.path }.sorted()) {
            "文件列表不对：要 ${rawFiles.keys.sorted()}，是 ${got.files.map { it.path }.sorted()}"
        }
        for (file in got.files) {
            val about = known(rawFiles[file.path], "id", "eTag", "cTag", "rev", "hash")
            val thing = checkNotNull(atlas.find(file.path)) { "atlas 找不到 ${file.path}" }
            check(file.version.tag == tagOf(about, isOne) && thing.hash == about.maybe("hash")) { "${file.path} 版本或散列不对" }
            if (isOne) check(thing.id == about.maybe("id")) { "${file.path} id 不对" }
            if ("eTag" in about) check(thing.eTag == about.maybe("eTag")) { "${file.path} eTag 不对" }
        }
        val wantUnclear = if ("unclear" in want) texts(want["unclear"])!!.sorted() else emptyList()
        check(wantUnclear == got.unseen.keys.sorted()) { "unseen 不对：要 $wantUnclear，是 ${got.unseen.keys.sorted()}" }
        check(ledger.fact(Ledger.MARKER_FACT) == want.text("cursor")) { "cursor 不对" }
        if ("folders" in want) {
            val rawFolders = fieldsOf(want["folders"])
            val wantList = rawFolders.entries.map { (id, v) ->
                val pair = v as List<*>
                "$id|${pair[0]}|${pair[1] ?: "nil"}"
            }.sorted()
            val pathById = atlas.all.associate { it.second.id to it.first }
            val gotList = atlas.things.values.filter { it.isFolder }.map { thing ->
                "${thing.id}|${pathById[thing.id].orEmpty()}|${thing.up ?: "nil"}"
            }.sorted()
            check(wantList == gotList) { "folders 不对：要 $wantList，是 $gotList" }
        }
    }

    private fun recall(ledger: Ledger, knownPart: Map<String, Any?>?, work: Map<String, Any?>, isOne: Boolean) {
        val marker = (work["list"] as? String) ?: (work["listen"] as? String) ?: if ("list" in work) null else "上次的"
        if (marker == null) return
        val things = LinkedHashMap<String, Thing>()
        if (isOne) things["F"] = Thing(id = "F", up = null, name = "笔记", kind = Thing.Sort.Folder)

        val folders = LinkedHashMap<String, Pair<String, String?>>()
        if (knownPart != null && "folders" in knownPart) {
            for ((id, v) in fieldsOf(knownPart["folders"])) {
                val pair = v as List<*>
                val path = pair[0] as String
                val up = pair[1] as? String
                folders[id] = path to up
                if (up != null) things[id] = Thing(id = id, up = up, name = Paths.name(path), kind = Thing.Sort.Folder)
            }
        }

        val files = LinkedHashMap<String, Map<String, Any?>>()
        if (knownPart != null && "files" in knownPart) {
            for ((k, v) in fieldsOf(knownPart["files"])) files[k] = fieldsOf(v)
        }
        if ("over" in work) {
            val path = work.maybe("replace") ?: work.maybe("remove") ?: work.maybe("move") ?: work.maybe("read") ?: ""
            files[path] = fieldsOf(work["over"])
        }

        fun ensureDropboxFolder(path: String): String {
            val lower = path.lowercase(Locale.ROOT)
            if (path.isNotEmpty() && lower !in things) {
                val parent = ensureDropboxFolder(Paths.folder(path))
                things[lower] = Thing(id = lower, up = parent, name = Paths.name(path), kind = Thing.Sort.Folder)
            }
            return lower
        }

        for ((path, rawAbout) in files) {
            val about = known(rawAbout, "id", "eTag", "cTag", "rev", "hash", "size")
            val parentPath = Paths.folder(path)
            val up = if (!isOne) ensureDropboxFolder(parentPath) else folders.entries.firstOrNull { it.value.first == parentPath }?.key ?: "F"
            val id = if (isOne) about.text("id") else path.lowercase(Locale.ROOT)
            things[id] = Thing(
                id = id,
                up = up,
                name = Paths.name(path),
                kind = Thing.Sort.File,
                eTag = about.maybe("eTag"),
                cTag = about.maybe(if (isOne) "cTag" else "rev"),
                hash = about.maybe("hash"),
                size = if ("size" in about) about.number("size").toLong() else -1L,
            )
        }
        ledger.setThings(things.values.toList(), emptyList(), marker)
    }

    fun pause(file: Map<String, Any?>) {
        known(file, "about", "replies", "series")
        val scope = CoroutineScope(Dispatchers.Default)
        for (one in each(file["replies"], "name", "status", "headers", "body", "wait")) {
            val status = one.number("status")
            val headers = LinkedHashMap<String, String>()
            if ("headers" in one) {
                for ((k, v) in fieldsOf(one["headers"])) headers[k.lowercase(Locale.ROOT)] = v as String
            }
            val reply = HttpReply(status, headers, one.text("body").toByteArray(Charsets.UTF_8))
            val wantWait = one.real("wait")
            for (isOne in listOf(true, false)) {
                val origin = if (isOne) Place.Origin.OneDrive("F") else Place.Origin.Dropbox("/笔记")
                val secret = Grant(Grant.Shape(if (isOne) "onedrive" else "dropbox", "APP", "T1")).secret
                val transport = Transport { reply }
                val remote = origin.remote(Key(secret, SignIn(transport), scope), transport)!!
                pace(remote) { 1.0 }
                val caught = runBlocking { throws<Trouble> { runBlocking { remote.list() } } }
                assertEquals(Trouble.Code.Busy, caught.code, one.text("name"))
                assertEquals(wantWait, caught.wait, one.text("name"))
            }
        }
        for (one in each(file["series"], "name", "refused")) {
            var now = 0.0
            val breather = Breather("OneDrive") { now }
            for (refused in each(one["refused"], "at", "told", "wait")) {
                now = 1.0 + refused.real("at")
                val told = if ("told" in refused) refused.real("told") else null
                val trouble = breather.take(told)
                assertEquals(refused.real("wait"), trouble.wait, one.text("name"))
                assertFailsWith<Trouble> { breather.check() }
            }
        }
    }

    fun names(file: Map<String, Any?>) {
        known(file, "about", "onedrive", "dropbox")
        val scope = CoroutineScope(Dispatchers.Default)
        val dummy = Transport { HttpReply(500) }
        for (isOne in listOf(true, false)) {
            for (one in each(file[if (isOne) "onedrive" else "dropbox"], "path", "above", "ok", "why")) {
                val path = one.text("path")
                val origin = if (isOne) Place.Origin.OneDrive("F", one.maybe("above").orEmpty()) else Place.Origin.Dropbox("/笔记")
                val key = Key(Grant(Grant.Shape(if (isOne) "onedrive" else "dropbox", "APP", "T1")).secret, SignIn(dummy), scope)
                val remote = origin.remote(key, dummy)!!
                val why = remote.objection(path, 6)
                val ok = one.flag("ok")
                assertTrue((why == null) == ok && (why == null || why.code == Trouble.Code.InvalidName), "$path: $why")
            }
        }
    }

    private val sceneKinds = setOf("onedrive", "onedrive-work", "dropbox")

    fun checkScenes(file: Map<String, Any?>) {
        known(file, "about", "scenes")
        for (one in each(file["scenes"], "name", "on", "steps", "out")) {
            val targets = texts(one["on"])!!
            assertTrue(targets.isNotEmpty() && targets.all { it in sceneKinds })
            for (step in each(one["steps"], "write", "remove", "move", "there", "lag", "bump", "sync", "stuck", "reads", "here")) {
                assertEquals(1, step.size)
                if ("there" in step) {
                    val there = known(step["there"], "write", "remove", "move", "folder", "package", "here")
                    assertEquals(1, there.size)
                    if ("folder" in there) {
                        val folder = known(there["folder"], "remove", "move")
                        assertEquals(1, folder.size)
                    }
                }
            }
        }
    }
}
