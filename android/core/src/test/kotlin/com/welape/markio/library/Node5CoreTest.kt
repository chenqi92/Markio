package com.welape.markio.library

import com.welape.markio.text.Analysis
import com.welape.markio.text.Link
import com.welape.markio.text.PublishTreeWriter
import com.welape.markio.text.Span
import com.welape.markio.text.WeChatTheme
import java.io.ByteArrayOutputStream
import java.io.File
import java.nio.charset.Charset
import java.nio.charset.StandardCharsets
import java.nio.file.Files
import java.time.Instant
import java.util.Locale
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFailsWith
import kotlin.test.assertFalse
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue
import kotlinx.coroutines.runBlocking

class Node5CoreTest : Bench() {
    private val repoRoot: File by lazy {
        generateSequence(File(System.getProperty("user.dir") ?: ".").canonicalFile) { it.parentFile }
            .firstOrNull { File(it, "intake/imports.json").isFile }
            ?: error("找不到仓库根目录 intake/imports.json")
    }

    private fun decodeHex(hex: String): ByteArray {
        val clean = hex.trim()
        val out = ByteArrayOutputStream(clean.length / 2)
        var i = 0
        while (i + 1 < clean.length) {
            out.write(clean.substring(i, i + 2).toInt(16))
            i += 2
        }
        return out.toByteArray()
    }

    private fun parseEntryValue(v: Any?): ByteArray = when (v) {
        is String -> v.toByteArray(StandardCharsets.UTF_8)
        is Map<*, *> -> (v["hex"] as? String)?.let(::decodeHex) ?: ByteArray(0)
        else -> ByteArray(0)
    }

    @Suppress("UNCHECKED_CAST")
    @Test
    fun 共用导入用例全集逐一核对() {
        val root = Json.read(File(repoRoot, "intake/imports.json").readText(StandardCharsets.UTF_8)) as Map<String, Any?>
        val cases = root["cases"] as List<Map<String, Any?>>
        assertEquals(16, cases.size)

        for (item in cases) {
            val name = item["name"] as? String ?: "未命名用例"
            val kind = assertNotNull(ImportSourceKind.fromWire(item["kind"] as String))
            val container = item["container"] as String

            val plan: ImportPlan = when (container) {
                "folder" -> {
                    val rawEntries = item["entries"] as Map<String, Any?>
                    val entries = rawEntries.keys.sorted().map { k -> ArchiveEntry(k, parseEntryValue(rawEntries[k])) }
                    NoteImporter.preview(NoteImporter.Input(kind = kind, fileName = name, entries = entries))
                }
                "zip" -> {
                    val archiveName = item["archiveName"] as? String ?: "sample.zip"
                    val rawEntries = item["entries"] as Map<String, Any?>
                    val zipItems = rawEntries.keys.sorted().map { k -> SafeZip.WriteItem(k, parseEntryValue(rawEntries[k]), compress = true) }
                    NoteImporter.preview(NoteImporter.Input(kind = kind, fileName = archiveName, rawData = SafeZip.write(zipItems)))
                }
                "tar.gz" -> {
                    val archiveName = item["archiveName"] as? String ?: "sample.tar.gz"
                    val rawEntries = item["entries"] as Map<String, Any?>
                    val tarItems = rawEntries.keys.sorted().map { k -> k to parseEntryValue(rawEntries[k]) }
                    NoteImporter.preview(NoteImporter.Input(kind = kind, fileName = archiveName, rawData = SafeTar.writeTarGz(tarItems)))
                }
                "nested_zip" -> {
                    val archiveName = item["archiveName"] as? String ?: "outer.zip"
                    val parts = item["parts"] as Map<String, Map<String, Any?>>
                    val outerItems = parts.keys.sorted().map { partName ->
                        val innerMap = parts[partName].orEmpty()
                        val innerZip = SafeZip.write(innerMap.keys.sorted().map { k -> SafeZip.WriteItem(k, parseEntryValue(innerMap[k]), compress = true) })
                        SafeZip.WriteItem(partName, innerZip, compress = false)
                    }
                    NoteImporter.preview(NoteImporter.Input(kind = kind, fileName = archiveName, rawData = SafeZip.write(outerItems)))
                }
                "file" -> {
                    val fileName = item["fileName"] as String
                    val bytes = when {
                        item["text"] is String -> (item["text"] as String).toByteArray(StandardCharsets.UTF_8)
                        item["bytesHex"] is String -> decodeHex(item["bytesHex"] as String)
                        else -> ByteArray(0)
                    }
                    NoteImporter.preview(NoteImporter.Input(kind = kind, fileName = fileName, rawData = bytes))
                }
                else -> error("未知容器类型：$container")
            }

            val expectRej = item["expectRejected"] as? String
            if (expectRej != null) {
                val reason = assertNotNull(plan.rejectedReason, "用例[$name]应当拒绝并给出导出指引")
                assertTrue(reason.contains(expectRej), "用例[$name]拒绝文案[$reason]未包含[$expectRej]")
                assertTrue(plan.docs.isEmpty())
                continue
            }

            assertNull(plan.rejectedReason, "用例[$name]不应被拒绝：${plan.rejectedReason}")
            val sink = MemoryImportSink()
            val outcome = NoteImporter.execute(plan, sink, ImportLedger())
            assertEquals(plan.docs.size, outcome.writtenCount, "用例[$name]写出篇数不符")

            val expectDocs = item["expectDocs"] as? Map<String, Map<String, Any?>>
            if (expectDocs != null) {
                for ((docPath, spec) in expectDocs) {
                    val rawDoc = assertNotNull(sink.files[docPath], "用例[$name]缺少期望文档[$docPath]，实际产出：${sink.files.keys.sorted()}")
                    val content = String(rawDoc, StandardCharsets.UTF_8)
                    val mustHave = (spec["has"] as? List<String>).orEmpty()
                    for (needle in mustHave) {
                        assertTrue(content.contains(needle), "用例[$name]文档[$docPath]缺少[$needle]，实际内容：\n$content")
                    }
                }
            }

            for (f in (item["forbidDocs"] as? List<String>).orEmpty()) {
                assertNull(sink.files[f], "用例[$name]不该写出[$f]")
            }
            for (att in (item["expectAttachments"] as? List<String>).orEmpty()) {
                assertNotNull(sink.files[att], "用例[$name]缺少附件[$att]，实际文件：${sink.files.keys.sorted()}")
            }
            val expectWarns = item["expectWarnings"] as? List<String>
            if (expectWarns != null) {
                val reportPath = assertNotNull(outcome.reportPath, "用例[$name]有告警时必须生成导入记录")
                val reportMd = String(assertNotNull(sink.files[reportPath]), StandardCharsets.UTF_8)
                for (w in expectWarns) {
                    assertTrue(reportMd.contains(w), "用例[$name]导入记录未写明[$w]：\n$reportMd")
                }
            }
        }
    }

    @Test
    fun 增量重导与双向冲突另存及中断和磁盘满保护() {
        val sink = MemoryImportSink()
        val ledger = ImportLedger()

        val entries1 = listOf(
            ArchiveEntry("春茶.md", "# 春茶\n\n第一版。\n".toByteArray(StandardCharsets.UTF_8)),
            ArchiveEntry("秋茶.md", "# 秋茶\n\n乌龙。\n".toByteArray(StandardCharsets.UTF_8)),
        )
        val plan1 = NoteImporter.preview(NoteImporter.Input(kind = ImportSourceKind.FOLDER, fileName = "batch1", entries = entries1))
        val out1 = NoteImporter.execute(plan1, sink, ledger)
        assertEquals(2, out1.writtenCount)

        // 1) 原样再导一次：全部跳过
        val out2 = NoteImporter.execute(plan1, sink, ledger)
        assertEquals(2, out2.skippedUnchangedCount)
        assertEquals(0, out2.writtenCount)
        assertEquals(0, out2.updatedCount)

        // 2) 来源变了、本地没动过：就地更新且把旧版留进历史
        val entries3 = listOf(
            ArchiveEntry("春茶.md", "# 春茶\n\n来源更新第二版。\n".toByteArray(StandardCharsets.UTF_8)),
            ArchiveEntry("秋茶.md", "# 秋茶\n\n乌龙。\n".toByteArray(StandardCharsets.UTF_8)),
        )
        val plan3 = NoteImporter.preview(NoteImporter.Input(kind = ImportSourceKind.FOLDER, fileName = "batch3", entries = entries3))
        val out3 = NoteImporter.execute(plan3, sink, ledger)
        assertEquals(1, out3.updatedCount)
        assertEquals(1, out3.skippedUnchangedCount)
        assertTrue(String(assertNotNull(sink.files["春茶.md"]), StandardCharsets.UTF_8).contains("来源更新第二版"))
        assertTrue(String(assertNotNull(sink.historySnapshots["春茶.md"]?.firstOrNull()), StandardCharsets.UTF_8).contains("第一版"))

        // 3) 两边都改了，且来源删掉了秋茶：绝不覆盖本地修改，旁放一篇（重新导入）并记进导入记录，且不删本地秋茶
        sink.files["春茶.md"] = "# 春茶\n\n用户亲手加的批注。\n".toByteArray(StandardCharsets.UTF_8)
        val entries4 = listOf(
            ArchiveEntry("春茶.md", "# 春茶\n\n来源第三版。\n".toByteArray(StandardCharsets.UTF_8)),
        )
        val plan4 = NoteImporter.preview(NoteImporter.Input(kind = ImportSourceKind.FOLDER, fileName = "batch4", entries = entries4))
        val out4 = NoteImporter.execute(plan4, sink, ledger)
        assertEquals(1, out4.conflictBesideCount)
        assertTrue(String(assertNotNull(sink.files["春茶.md"]), StandardCharsets.UTF_8).contains("用户亲手加的批注"))
        val besideKey = assertNotNull(sink.files.keys.firstOrNull { it.startsWith("春茶") && it != "春茶.md" })
        assertTrue(String(assertNotNull(sink.files[besideKey]), StandardCharsets.UTF_8).contains("来源第三版"))
        assertNotNull(sink.files["秋茶.md"])
        assertNotNull(out4.reportPath)

        // 4) 断在中间：已写好的保留，没有半篇残稿
        val cancelSink = MemoryImportSink()
        val cancelPlan = NoteImporter.preview(
            NoteImporter.Input(
                kind = ImportSourceKind.FOLDER,
                fileName = "cancel",
                entries = listOf(
                    ArchiveEntry("甲.md", "# 甲\n".toByteArray(StandardCharsets.UTF_8)),
                    ArchiveEntry("乙.md", "# 乙\n".toByteArray(StandardCharsets.UTF_8)),
                    ArchiveEntry("丙.md", "# 丙\n".toByteArray(StandardCharsets.UTF_8)),
                ),
            ),
        )
        var calls = 0
        val cancelOut = NoteImporter.execute(cancelPlan, cancelSink, ImportLedger()) {
            calls++
            calls >= 4
        }
        assertTrue(cancelOut.wasCancelled)
        assertNotNull(cancelSink.files["甲.md"])
        assertNull(cancelSink.files["乙.md"])
        assertNull(cancelSink.files["丙.md"])

        // 5) 磁盘满：第一篇保留，停下并给出磁盘提示
        val fullSink = MemoryImportSink(failAfterWrites = 1)
        val fullOut = NoteImporter.execute(cancelPlan, fullSink, ImportLedger())
        assertTrue(fullOut.stoppedError?.contains("磁盘") == true)
        assertNotNull(fullSink.files["甲.md"])
        assertNull(fullSink.files["乙.md"])
    }

    @Test
    fun 恶意压缩包拦截与编码识别及GPS剥离() {
        val traversalZip = SafeZip.write(listOf(SafeZip.WriteItem("../escape.md", "bad".toByteArray(), compress = false)))
        assertFailsWith<ImportTrouble.MaliciousArchive> { SafeZip.readEntries(traversalZip) }

        val absZip = SafeZip.write(listOf(SafeZip.WriteItem("/etc/passwd", "bad".toByteArray(), compress = false)))
        assertFailsWith<ImportTrouble.MaliciousArchive> { SafeZip.readEntries(absZip) }

        val bombData = ByteArray(2 * 1024 * 1024) { 0x41 }
        val bombZip = SafeZip.write(listOf(SafeZip.WriteItem("bomb.md", bombData, compress = true)))
        assertFailsWith<ImportTrouble.MaliciousArchive> { SafeZip.readEntries(bombZip) }

        val traditional = "今天天氣很好，我們一起去公園散步，順便品嚐台灣高山烏龍茶。"
        val big5Bytes = traditional.toByteArray(Charset.forName("Big5"))
        val (decodedText, encName) = WebCharset.decode(big5Bytes)
        assertEquals(traditional, decodedText)
        assertEquals("big5", encName)

        val fakeJpegWithExif = byteArrayOf(
            0xFF.toByte(), 0xD8.toByte(),
            0xFF.toByte(), 0xE1.toByte(), 0x00, 0x1E,
            0x45, 0x78, 0x69, 0x66, 0x00, 0x00,
            0x4D, 0x4D, 0x00, 0x2A, 0x00, 0x00, 0x00, 0x08,
            0x00, 0x01,
            0x88.toByte(), 0x25, 0x00, 0x04, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x1A,
            0x00, 0x00, 0x00, 0x00,
            0xFF.toByte(), 0xD9.toByte(),
        )
        val stripped = ImportCrypto.stripJpegGpsExif(fakeJpegWithExif)
        val hasGpsTag = (0 until stripped.size - 1).any {
            (stripped[it].toInt() and 0xFF) == 0x88 && (stripped[it + 1].toInt() and 0xFF) == 0x25
        }
        assertFalse(hasGpsTag)
    }

    @Test
    fun 两万篇导入包与五千点两万线关系图速度与内存基准() {
        val rt = Runtime.getRuntime()
        val memBefore = (rt.totalMemory() - rt.freeMemory()) / (1024.0 * 1024.0)
        val t0 = System.nanoTime()

        val zipItems = ArrayList<SafeZip.WriteItem>(20_000)
        for (i in 0 until 20_000) {
            val folder = "卷${i / 500}"
            val body = "# 笔记 $i\n\n第 $i 篇春茶冲泡记录，水温 85 度。\n"
            zipItems.add(SafeZip.WriteItem("$folder/笔记-$i.md", body.toByteArray(StandardCharsets.UTF_8), compress = false))
        }
        val archiveData = SafeZip.write(zipItems)
        val plan = NoteImporter.preview(NoteImporter.Input(kind = ImportSourceKind.FOLDER, fileName = "massive-20k.zip", rawData = archiveData))
        assertEquals(20_000, plan.docs.size)
        val sink = MemoryImportSink()
        val outcome = NoteImporter.execute(plan, sink, ImportLedger())
        val importMs = (System.nanoTime() - t0) / 1_000_000L
        val memAfterImport = (rt.totalMemory() - rt.freeMemory()) / (1024.0 * 1024.0)

        assertEquals(20_000, outcome.writtenCount)
        assertEquals(20_000, sink.files.size)

        val g0 = System.nanoTime()
        val analyzedDocs = HashMap<String, Analysis>(5_000)
        for (i in 0 until 5_000) {
            val path = "册${i / 250}/篇$i.md"
            val links = listOf(1, 7, 31, 127).map { step ->
                val targetIdx = (i + step) % 5_000
                val targetPath = "册${targetIdx / 250}/篇$targetIdx.md"
                Link(Link.Kind.WIKI, targetPath, null, null, Span(0, 1), Span(0, 1), isExternal = false)
            }
            analyzedDocs[path] = Analysis(title = "篇$i", links = links)
        }
        val graph = NoteGraph(analyzedDocuments = analyzedDocs)
        val full = graph.fullGraph()
        assertEquals(5_000, full.nodes.size)
        assertEquals(20_000, full.edges.size)
        val laidOut = graph.computeLayout(full, iterations = 16)
        val graphMs = (System.nanoTime() - g0) / 1_000_000L
        val memAfterGraph = (rt.totalMemory() - rt.freeMemory()) / (1024.0 * 1024.0)

        assertEquals(5_000, laidOut.size)
        assertTrue(graphMs < 5_000L, "5000 点 20000 线布局耗时过高：${graphMs}ms")
        println(
            String.format(
                Locale.ROOT,
                "[BENCHMARK-KT] 20000-doc import: %d ms (heap %.1f -> %.1f MB); 5000-node/20000-edge graph layout: %d ms (heap %.1f MB)",
                importMs, memBefore, memAfterImport, graphMs, memAfterGraph,
            ),
        )
    }

    @Suppress("UNCHECKED_CAST")
    @Test
    fun 共用网页剪藏用例与本机端口配对安全核验() {
        val root = Json.read(File(repoRoot, "intake/clipper.json").readText(StandardCharsets.UTF_8)) as Map<String, Any?>
        val cases = root["cases"] as List<Map<String, Any?>>

        for (c in cases) {
            val name = c["name"] as? String ?: ""
            val url = c["url"] as String
            val status = (c["status"] as? Number)?.toInt() ?: 200
            val html = c["html"] as String
            val expectBlocked = c["expectBlocked"] as Boolean

            val res = WebClipper.extract(url = url, status = status, html = html)
            assertEquals(expectBlocked, res.isBlocked, "剪藏用例[$name]拦截状态不符")
            if (expectBlocked) {
                (c["expectMessageHas"] as? String)?.let { needle ->
                    assertTrue(res.blockMessage?.contains(needle) == true)
                }
                continue
            }
            (c["expectNormalizedUrl"] as? String)?.let { assertEquals(it, res.normalizedUrl, "剪藏用例[$name]归一网址不符") }
            (c["expectTitle"] as? String)?.let { assertEquals(it, res.title) }
            (c["expectAuthor"] as? String)?.let { assertEquals(it, res.author) }
            (c["expectSite"] as? String)?.let { assertEquals(it, res.site) }
            (c["expectPublished"] as? String)?.let { assertEquals(it, res.published) }
            for (needle in (c["expectMarkdownHas"] as? List<String>).orEmpty()) {
                assertTrue(res.markdownBody.contains(needle), "剪藏用例[$name]缺少[$needle]，实际：\n${res.markdownBody}")
            }
            for (forbid in (c["expectMarkdownLacks"] as? List<String>).orEmpty()) {
                assertFalse(res.markdownBody.contains(forbid), "剪藏用例[$name]不该含[$forbid]，实际：\n${res.markdownBody}")
            }
        }

        assertTrue(WebClipper.isPrivateOrLoopbackHost("127.0.0.1"))
        assertTrue(WebClipper.isPrivateOrLoopbackHost("192.168.1.10"))
        assertTrue(WebClipper.isPrivateOrLoopbackHost("10.0.0.8"))
        assertTrue(WebClipper.isPrivateOrLoopbackHost("172.20.0.1"))
        assertTrue(WebClipper.isPrivateOrLoopbackHost("169.254.169.254"))
        assertTrue(WebClipper.isPrivateOrLoopbackHost("localhost"))
        assertTrue(WebClipper.isPrivateOrLoopbackHost("[::1]"))
        assertFalse(WebClipper.isPrivateOrLoopbackHost("tea.example.org"))

        val sampleClip = ClipExtraction(normalizedUrl = "https://tea.example.org/1", title = "茶记", markdownBody = "原始正文。")
        val md = WebClipper.formatClippedMarkdown(sampleClip, clippedDateIso = "2026-12-24T10:00:00+08:00")
        val origHash = Digest.version("原始正文。".toByteArray(StandardCharsets.UTF_8))
        assertEquals(
            DuplicateClipDecision.CanReplace("剪藏/茶记.md"),
            WebClipper.checkDuplicate("https://tea.example.org/1", listOf("剪藏/茶记.md" to md), mapOf("剪藏/茶记.md" to origHash)),
        )
        val editedMd = md.replace("原始正文。", "原始正文。加上我的笔记。")
        assertEquals(
            DuplicateClipDecision.EditedLocallyMustSaveBeside("剪藏/茶记.md"),
            WebClipper.checkDuplicate("https://tea.example.org/1", listOf("剪藏/茶记.md" to editedMd), mapOf("剪藏/茶记.md" to origHash)),
        )

        val savedItems = ArrayList<ClipInboxItem>()
        val server = ClipLoopbackServer { item ->
            synchronized(savedItems) { savedItems.add(item) }
            "剪藏/测试.md"
        }
        val port = server.start(preferredPorts = listOf(0))
        try {
            assertTrue(port > 0)
            val evilHost = server.handleHttpRequest("GET", "/clip/health", mapOf("host" to "evil.com:$port"), ByteArray(0), port)
            assertEquals(403, evilHost.first)

            val webOrigin = server.handleHttpRequest(
                "POST", "/clip/pair/start",
                mapOf("host" to "127.0.0.1:$port", "origin" to "https://attacker.example", "content-type" to "application/json"),
                "{}".toByteArray(), port,
            )
            assertEquals(403, webOrigin.first)
            assertNull(webOrigin.second["Access-Control-Allow-Origin"])

            val extHeaders = mapOf("host" to "127.0.0.1:$port", "origin" to "chrome-extension://abcdefghijklmnop", "content-type" to "application/json")
            val startRes = server.handleHttpRequest("POST", "/clip/pair/start", extHeaders, """{"extension":"Chrome"}""".toByteArray(), port)
            assertEquals(200, startRes.first)
            val startJson = Json.read(String(startRes.third, StandardCharsets.UTF_8)) as Map<String, Any?>
            val pairId = startJson["pairId"] as String
            assertEquals(6, (startJson["code"] as String).length)

            val pendingRes = server.handleHttpRequest("POST", "/clip/pair/confirm", extHeaders, """{"pairId":"$pairId"}""".toByteArray(), port)
            assertEquals(202, pendingRes.first)

            server.approvePairing(pairId)
            val confirmRes = server.handleHttpRequest("POST", "/clip/pair/confirm", extHeaders, """{"pairId":"$pairId"}""".toByteArray(), port)
            assertEquals(200, confirmRes.first)
            val token = (Json.read(String(confirmRes.third, StandardCharsets.UTF_8)) as Map<String, Any?>)["token"] as String

            val authedHeaders = extHeaders + ("authorization" to "Bearer $token")
            val saveRes = server.handleHttpRequest(
                "POST", "/clip/save", authedHeaders,
                """{"url":"https://tea.example.org/p","title":"春茶","html":"<p>好茶</p>"}""".toByteArray(), port,
            )
            assertEquals(200, saveRes.first)
            assertEquals(1, synchronized(savedItems) { savedItems.size })

            val pairedId = assertNotNull(server.pairedList.firstOrNull()?.id)
            server.revokePairedExtension(pairedId)
            val revokedRes = server.handleHttpRequest("POST", "/clip/save", authedHeaders, """{"url":"https://tea.example.org/p"}""".toByteArray(), port)
            assertEquals(401, revokedRes.first)
        } finally {
            server.stop()
        }
    }

    @Suppress("UNCHECKED_CAST")
    @Test
    fun 共用订阅解析与OPML进出及条件轮询30天清理() {
        val root = Json.read(File(repoRoot, "intake/feeds.json").readText(StandardCharsets.UTF_8)) as Map<String, Any?>
        val feeds = root["feeds"] as List<Map<String, Any?>>

        for (f in feeds) {
            val baseUrl = f["baseUrl"] as String
            val raw = f["raw"] as String
            val parsed = FeedEngine.parseFeed(raw, baseUrl)
            assertEquals(f["expectTitle"] as String, parsed.title)
            assertEquals(f["expectSiteUrl"] as String, parsed.siteUrl)
            val expectItems = f["expectItems"] as List<Map<String, Any?>>
            assertEquals(expectItems.size, parsed.items.size)
            for ((idx, exp) in expectItems.withIndex()) {
                val actual = parsed.items[idx]
                assertEquals(exp["id"] as String, actual.id)
                assertEquals(exp["title"] as String, actual.title)
                assertEquals(exp["url"] as String, actual.url)
                (exp["author"] as? String)?.let { assertEquals(it, actual.author) }
                (exp["contentHas"] as? String)?.let { assertTrue(actual.markdown.contains(it)) }
                (exp["contentLacks"] as? String)?.let {
                    assertFalse(actual.contentHtml.contains(it))
                    assertFalse(actual.markdown.contains(it))
                }
            }
        }

        val opmlObj = root["opml"] as Map<String, Any?>
        val subs = FeedEngine.parseOpml(opmlObj["raw"] as String)
        val expectSubs = opmlObj["expectSubscriptions"] as List<Map<String, String>>
        assertEquals(expectSubs.size, subs.size)
        for ((i, exp) in expectSubs.withIndex()) {
            assertEquals(exp["title"], subs[i].title)
            assertEquals(exp["feedUrl"], subs[i].feedUrl)
            assertEquals(exp["siteUrl"], subs[i].siteUrl)
            assertEquals(exp["group"], subs[i].group)
        }
        val roundTrip = FeedEngine.parseOpml(FeedEngine.exportOpml(subscriptions = subs))
        assertEquals(subs.map { it.feedUrl }, roundTrip.map { it.feedUrl })
        assertEquals(subs.map { it.group }, roundTrip.map { it.group })

        val disc = root["discovery"] as Map<String, String>
        val found = FeedEngine.discoverFeedUrls(disc.getValue("html"), disc.getValue("pageUrl"))
        assertEquals(disc["expectFeedUrl"], found.firstOrNull()?.url)

        val dir = Files.createTempDirectory("markio-feed-n5-").toFile()
        try {
            val store = FeedStore(dir)
            assertFalse(store.hasSubscriptions)
            val feedUrl = "https://tea.example.org/feed.xml"
            store.addSubscription(FeedSubscription(title = "茶刊", feedUrl = feedUrl))
            assertTrue(store.hasSubscriptions)

            val rssBytes = (feeds[0]["raw"] as String).toByteArray(StandardCharsets.UTF_8)
            val tNow = Instant.ofEpochSecond(1_766_534_400L)
            val added1 = store.applyFetchResponse(feedUrl, 200, mapOf("ETag" to "W/\"abc\"", "Cache-Control" to "max-age=7200"), rssBytes, tNow)
            assertEquals(1, added1)
            assertEquals("W/\"abc\"", store.conditionalHeaders(feedUrl)["If-None-Match"])

            val addedDup = store.applyFetchResponse(feedUrl, 200, mapOf("ETag" to "W/\"abc-gzip\""), rssBytes, tNow)
            assertEquals(0, addedDup)

            val item = assertNotNull(store.items(feedUrl).firstOrNull())
            store.markRead(feedUrl, item.id, isRead = true, now = tNow)
            val (suggestedName, noteMd) = store.renderNoteMarkdownForKeeping(item, "2026-12-24T12:00:00+08:00")
            assertEquals("明前茶采摘.md", suggestedName)
            assertTrue(noteMd.contains("source: https://tea.example.org/p/1"))

            store.pruneOldItems(tNow.plusSeconds(31L * 86_400L))
            assertTrue(store.items(feedUrl).isEmpty())

            store.applyFetchResponse(feedUrl, 410, emptyMap(), ByteArray(0), tNow)
            assertEquals(true, store.allSubscriptions.firstOrNull()?.isGone)
        } finally {
            dir.deleteRecursively()
        }
    }

    @Suppress("UNCHECKED_CAST")
    @Test
    fun 共用发布格式与图床上传核验() = runBlocking {
        val root = Json.read(File(repoRoot, "intake/publish.json").readText(StandardCharsets.UTF_8)) as Map<String, Any?>
        val sampleMd = root["sampleMarkdown"] as String

        val wcSpec = root["wechat"] as Map<String, Any?>
        val themeNames = wcSpec["themes"] as List<String>
        val mustHave = wcSpec["mustHave"] as List<String>
        val mustLack = wcSpec["mustLack"] as List<String>

        val renderedByTheme = HashSet<String>()
        for (tName in themeNames) {
            val theme = assertNotNull(WeChatTheme.fromWire(tName))
            val res = NotePublisher.prepareWeChat(sampleMd, theme = theme)
            assertEquals(wcSpec["expectTitle"] as String, res.title)
            renderedByTheme.add(res.html)
            for (h in mustHave) assertTrue(res.html.contains(h), "公众号主题[$tName]缺少[$h]：\n${res.html}")
            for (l in mustLack) assertFalse(res.html.contains(l), "公众号主题[$tName]违反规范含[$l]：\n${res.html}")
            assertFalse(res.html.contains("<defs"))
            assertFalse(res.html.contains("<use"))
            assertFalse(res.html.contains("<text"))
        }
        assertEquals(4, renderedByTheme.size)

        val zhSpec = root["zhihu"] as Map<String, Any?>
        val zhHtml = PublishTreeWriter.renderZhihuHtml(sampleMd)
        for (h in (zhSpec["mustHave"] as? List<String>).orEmpty()) assertTrue(zhHtml.contains(h), "知乎 HTML 缺少[$h]：\n$zhHtml")
        for (l in (zhSpec["mustLack"] as? List<String>).orEmpty()) assertFalse(zhHtml.contains(l), "知乎 HTML 不该含[$l]：\n$zhHtml")

        val xhsSpec = root["xiaohongshu"] as Map<String, Any?>
        val xhs = PublishTreeWriter.renderXiaohongshu(sampleMd)
        assertEquals(xhsSpec["expectTitle"] as String, xhs.title)
        assertTrue(xhs.wordCount > 10)
        for (h in (xhsSpec["mustHave"] as? List<String>).orEmpty()) assertTrue(xhs.text.contains(h))
        for (l in (xhsSpec["mustLack"] as? List<String>).orEmpty()) assertFalse(xhs.text.contains(l))

        val juejinMd = PublishTreeWriter.renderStandardMarkdown(sampleMd)
        assertFalse(juejinMd.contains("secret_should_never_leak"))
        assertFalse(juejinMd.contains("[[盖碗挑选]]"))
        assertTrue(juejinMd.contains("盖碗挑选"))

        val png1x1 = decodeHex("89504e470d0a1a0a0000000d49484452000000010000000108060000001f15c4890000000a49444154789c63000100000500010d0a2db40000000049454e44ae426082")
        val remotePicGo = ImageBedPicGoConfig(host = "192.168.1.5", port = 36677)
        assertFailsWith<Trouble> {
            ImageBedClient.probePicGo(remotePicGo, Transport { HttpReply(200) })
        }

        val s3Transport = Transport { req ->
            if (req.method == "PUT") {
                assertEquals("image/png", req.headers["content-type"])
                assertEquals("public, max-age=31536000, immutable", req.headers["cache-control"])
                HttpReply(200)
            } else {
                HttpReply(200, mapOf("content-type" to "image/png", "content-disposition" to "attachment"))
            }
        }
        val s3Cfg = ImageBedS3Config(
            endpoint = "https://s3.oss-cn-hangzhou.aliyuncs.com",
            region = "cn-hangzhou",
            bucket = "tea-img",
            prefix = "2026",
            accessKeyId = "AKID",
            secretAccessKey = "SECRET",
            publicBaseUrl = "https://img.tea.example.org",
        )
        val (publicUrl, diag) = ImageBedClient.uploadToS3(png1x1, s3Cfg, transport = s3Transport)
        assertTrue(publicUrl.startsWith("https://img.tea.example.org/2026/"))
        assertEquals(ImageBedVerifyDiagnostic.ForcesAttachmentDownload, diag)
    }

    @Suppress("UNCHECKED_CAST")
    @Test
    fun 共用导出与关系图用例全集及正反结构校验() {
        val dir = Files.createTempDirectory("markio-export-n5-").toFile()
        try {
            val root = Json.read(File(repoRoot, "intake/exports.json").readText(StandardCharsets.UTF_8)) as Map<String, Any?>

            // 1) Word (.docx)
            val docxSpec = root["docx"] as Map<String, Any?>
            val (docxBytes, _) = DocxExporter.export(docxSpec["markdown"] as String, docxSpec["title"] as String)
            DocxExporter.validateStructure(docxBytes)

            val docxEntries = SafeZip.readEntries(docxBytes).associate { it.path to it.data }
            for (reqPart in (docxSpec["requiredParts"] as? List<String>).orEmpty()) {
                assertNotNull(docxEntries[reqPart], "DOCX 缺少部件：$reqPart")
            }
            val docXml = String(assertNotNull(docxEntries["word/document.xml"]), StandardCharsets.UTF_8)
            for (h in (docxSpec["documentMustHave"] as? List<String>).orEmpty()) {
                assertTrue(docXml.contains(h), "word/document.xml 缺少[$h]：\n$docXml")
            }
            for (l in (docxSpec["documentMustLack"] as? List<String>).orEmpty()) {
                assertFalse(docXml.contains(l), "word/document.xml 泄露[$l]")
            }

            // 反例：pPr 子元素顺序倒置必须拦截
            val brokenDocxParts = LinkedHashMap(docxEntries)
            brokenDocxParts["word/document.xml"] =
                """<?xml version="1.0" encoding="UTF-8"?><w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body><w:p><w:pPr><w:jc w:val="center"/><w:pStyle w:val="Normal"/></w:pPr></w:p></w:body></w:document>"""
                    .toByteArray(StandardCharsets.UTF_8)
            val brokenDocxZip = SafeZip.write(brokenDocxParts.keys.sorted().map { SafeZip.WriteItem(it, brokenDocxParts.getValue(it), compress = true) })
            assertFailsWith<ImportTrouble.Corrupted> { DocxExporter.validateStructure(brokenDocxZip) }

            // 2) EPUB 3.3
            val epubSpec = root["epub"] as Map<String, Any?>
            val rawChapters = epubSpec["chapters"] as List<Map<String, String>>
            val epubInputs = rawChapters.map { EpubChapterInput(it["title"].orEmpty(), it["markdown"].orEmpty()) }
            val epubBytes = EpubExporter.export(
                title = epubSpec["title"] as? String ?: "",
                author = epubSpec["author"] as? String ?: "",
                chapters = epubInputs,
            )
            EpubValidator.validate(epubBytes)

            val epubEntries = SafeZip.readEntries(epubBytes).associate { it.path to it.data }
            for (reqPart in (epubSpec["requiredParts"] as? List<String>).orEmpty()) {
                assertNotNull(epubEntries[reqPart], "EPUB 缺少部件：$reqPart")
            }
            (epubSpec["forbidText"] as? String)?.let { forbid ->
                for ((p, d) in epubEntries) {
                    assertFalse(String(d, StandardCharsets.UTF_8).contains(forbid), "EPUB [$p] 泄露账号块")
                }
            }

            // 反例：mimetype 被压缩存储必须触发 PKG_007
            val badEpub = SafeZip.write(listOf(SafeZip.WriteItem("mimetype", "application/epub+zip".toByteArray(StandardCharsets.UTF_8), compress = true)))
            assertFailsWith<ImportTrouble.Corrupted> { EpubValidator.validate(badEpub) }

            // 3) PDF 末尾增量补丁
            val samplePdf = buildMinimalClassicPdfWithRadicalCMap()
            val patchedPdf = PdfTailPatcher.patch(
                pdfData = samplePdf,
                title = "茶学讲义",
                headings = listOf(
                    PdfOutlineHeading(level = 1, title = "一之源", pageIndex = 1, yPoints = 760.0),
                    PdfOutlineHeading(level = 2, title = "五之煮", pageIndex = 1, yPoints = 520.0),
                ),
            )
            val patchedLatin = String(patchedPdf, StandardCharsets.ISO_8859_1)
            assertTrue(patchedLatin.contains("/Outlines"))
            assertTrue(patchedLatin.contains("/Lang (zh-CN)"))
            assertTrue(patchedLatin.contains("/Prev "))

            val (fixedCMap, cmapChanged) = PdfTailPatcher.rewriteToUnicodeCMap(
                """
                /CIDInit /ProcSet findresource begin
                2 beginbfchar
                <0001> <2F47>
                <0002> <2EDB>
                endbfchar
                1 beginbfrange
                <0010> <0011> <2F08>
                endbfrange
                """.trimIndent(),
            )
            assertTrue(cmapChanged)
            assertTrue(fixedCMap.contains("<0001> <65E5>"))
            assertTrue(fixedCMap.contains("<0002> <98CE>"))
            assertTrue(fixedCMap.contains("[<4EBA> <513F>]"))

            // 4) 文件夹转静态网站
            val siteSpec = root["staticSite"] as Map<String, Any?>
            val siteFiles = siteSpec["files"] as Map<String, String>
            val preflight = StaticSiteExporter.preflight(siteFiles)
            assertEquals(2, preflight.skippedPrivateOrDraft.size)
            assertEquals(1, preflight.collisionRenames.size)

            val outSiteDir = File(dir, "site-out")
            StaticSiteExporter.exportToDirectory(
                files = siteFiles,
                siteTitle = siteSpec["siteTitle"] as? String ?: "",
                siteUrl = siteSpec["siteUrl"] as? String ?: "",
                destinationDir = outSiteDir,
            )
            for (existPath in (siteSpec["mustExist"] as? List<String>).orEmpty()) {
                assertTrue(File(outSiteDir, existPath).exists(), "静态网站缺少：$existPath")
            }
            for (notExist in (siteSpec["mustNotExist"] as? List<String>).orEmpty()) {
                assertFalse(File(outSiteDir, notExist).exists(), "静态网站不应公开：$notExist")
            }
            val indexHtml = File(outSiteDir, "index.html").readText(StandardCharsets.UTF_8)
            for (needle in (siteSpec["indexHtmlMustHave"] as? List<String>).orEmpty()) {
                assertTrue(indexHtml.contains(needle), "index.html 缺少编码链接[$needle]：\n$indexHtml")
            }
            (siteSpec["forbidText"] as? String)?.let { forbidSite ->
                assertFalse(File(outSiteDir, "茶/绿茶.html").readText(StandardCharsets.UTF_8).contains(forbidSite))
                assertFalse(File(outSiteDir, "search-data.js").readText(StandardCharsets.UTF_8).contains(forbidSite))
            }

            // 5) 关系图
            val graphSpec = root["graph"] as Map<String, Any?>
            val graphDocs = graphSpec["docs"] as Map<String, String>
            val center = graphSpec["center"] as String
            val posFile = File(dir, "graph-pos.json")

            val graph = NoteGraph.fromMarkdown(documents = graphDocs, storageFile = posFile)
            val hop1 = graph.neighborhood(center = center, maxHops = 1)
            assertEquals((graphSpec["expectHop1Nodes"] as List<String>).sorted(), hop1.nodes.map { it.path })

            val hop2 = graph.neighborhood(center = center, maxHops = 2)
            assertEquals((graphSpec["expectHop2Nodes"] as List<String>).sorted(), hop2.nodes.map { it.path })

            val full = graph.fullGraph()
            assertEquals((graphSpec["expectIsolatedCount"] as Number).toInt(), full.isolatedCount)
            assertEquals(full.nodes.size, full.accessibleRows.size)

            val pos1 = graph.computeLayout(full, reduceMotion = true)
            val reopened = NoteGraph.fromMarkdown(documents = graphDocs, storageFile = posFile)
            val pos2 = reopened.computeLayout(reopened.fullGraph())
            assertEquals(pos1.map { it.x }, pos2.map { it.x })
            assertEquals(pos1.map { it.y }, pos2.map { it.y })
        } finally {
            dir.deleteRecursively()
        }
    }

    private fun buildMinimalClassicPdfWithRadicalCMap(): ByteArray {
        val cmap = "/CIDInit /ProcSet findresource begin\n1 beginbfchar\n<0001> <2F47>\nendbfchar\nend\n"
        val compressed = PdfTailPatcher.zlibCompress(cmap.toByteArray(StandardCharsets.UTF_8))

        val pdf = ByteArrayOutputStream()
        pdf.write("%PDF-1.4\n".toByteArray(StandardCharsets.UTF_8))
        val off1 = pdf.size()
        pdf.write("1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n".toByteArray(StandardCharsets.UTF_8))
        val off2 = pdf.size()
        pdf.write("2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n".toByteArray(StandardCharsets.UTF_8))
        val off3 = pdf.size()
        pdf.write("3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] >>\nendobj\n".toByteArray(StandardCharsets.UTF_8))
        val off4 = pdf.size()
        pdf.write("4 0 obj\n<< /Filter /FlateDecode /Length ${compressed.size} >>\nstream\n".toByteArray(StandardCharsets.UTF_8))
        pdf.write(compressed)
        pdf.write("\nendstream\nendobj\n".toByteArray(StandardCharsets.UTF_8))

        val xrefOff = pdf.size()
        val xref = buildString {
            append("xref\n0 5\n0000000000 65535 f \n")
            for (off in listOf(off1, off2, off3, off4)) {
                append(String.format(Locale.ROOT, "%010d 00000 n \n", off))
            }
            append("trailer\n<< /Size 5 /Root 1 0 R >>\nstartxref\n$xrefOff\n%%EOF\n")
        }
        pdf.write(xref.toByteArray(StandardCharsets.UTF_8))
        return pdf.toByteArray()
    }
}
