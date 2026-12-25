package com.welape.markio.library

import java.io.File
import java.net.URLDecoder
import java.nio.charset.StandardCharsets
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue
import kotlinx.coroutines.runBlocking

class Node6ServerApiTest : Bench() {
    private val repoRoot: File by lazy {
        generateSequence(File(System.getProperty("user.dir") ?: ".").canonicalFile) { it.parentFile }
            .firstOrNull { File(it, "server/internal/web/testdata/api.json").isFile }
            ?: error("找不到仓库根目录 server/internal/web/testdata/api.json")
    }

    private class StepTransport : Transport {
        var nextStatus: Int = 200
        var nextHeaders: Map<String, String> = emptyMap()
        var nextBody: ByteArray = ByteArray(0)
        var lastRequest: HttpRequest? = null

        override suspend fun send(request: HttpRequest): HttpReply {
            lastRequest = request
            return HttpReply(nextStatus, nextHeaders, nextBody)
        }
    }

    @Test
    fun 逐条回放服务端testdata_api_json全部契约步骤() = runBlocking {
        val raw = File(repoRoot, "server/internal/web/testdata/api.json").readText(StandardCharsets.UTF_8)
        val root = Json.read(raw) as Map<*, *>
        val baseAddress = root["address"] as String
        val fixedQuestionId = root["id"] as String
        @Suppress("UNCHECKED_CAST")
        val steps = root["steps"] as List<Map<String, Any?>>
        assertTrue(steps.isNotEmpty())

        val transport = StepTransport()
        val goodClient = ServerApiClient(
            baseAddress,
            auth = ServerApiClient.AuthStyle.Basic("device", "secret-key"),
            transport = transport,
        )
        val lastEtagByResource = HashMap<String, String>()

        steps.forEachIndexed { index, step ->
            val stepSeq = index + 1
            val stepName = (step["name"] as? String) ?: "step-$stepSeq"
            val method = step["method"] as String
            val resolvedPath = (step["path"] as String).replace("{id}", fixedQuestionId)
            val expectedStatus = (step["status"] as Number).toInt()
            val authKind = (step["auth"] as? String) ?: "basic"
            val contentTypeOverride = step["contentType"] as? String

            val client = when (authKind) {
                "none" -> ServerApiClient(baseAddress, auth = ServerApiClient.AuthStyle.None, transport = transport)
                "wrong" -> ServerApiClient(baseAddress, auth = ServerApiClient.AuthStyle.Bearer("wrong-token"), transport = transport)
                "bearer" -> ServerApiClient(baseAddress, auth = ServerApiClient.AuthStyle.Bearer("secret-key"), transport = transport)
                else -> goodClient
            }

            val replyObj = step["reply"]
            val replyBytes = if (replyObj != null) Json.write(replyObj).toByteArray(StandardCharsets.UTF_8) else ByteArray(0)
            val etag = if (expectedStatus == 200) "\"etag-$stepSeq\"" else null
            transport.nextStatus = expectedStatus
            transport.nextHeaders = if (etag != null) mapOf("etag" to etag, "content-type" to "application/json; charset=utf-8") else emptyMap()
            transport.nextBody = replyBytes

            val sub = resolvedPath.removePrefix("/api/v1")
            val resourceKey = if (sub.endsWith("/messages")) sub.removeSuffix("/messages") else sub
            val ifNoneMatchArg = when (step["ifNoneMatch"] as? String) {
                "last" -> lastEtagByResource[resourceKey]
                "old" -> "\"outdated-etag\""
                else -> null
            }
            val ifMatchArg = when (step["ifMatch"] as? String) {
                "last" -> lastEtagByResource[resourceKey]
                "old" -> "\"outdated-etag\""
                else -> null
            }

            val stepBody = step["body"] as? Map<*, *>
            if (contentTypeOverride != null || stepBody?.containsKey("docz") == true) {
                try {
                    client.putBook("茶", docs = emptyList(), ifMatch = ifMatchArg)
                    error("预期失败但通过：$stepName")
                } catch (err: ServerApiError) {
                    assertEquals(expectedStatus, err.status, stepName)
                }
                return@forEachIndexed
            }

            try {
                when {
                    sub == "/site" -> {
                        val info = assertNotNull(client.probeSite(ifNoneMatchArg), stepName)
                        assertEquals("茶馆", info.name)
                        assertEquals(1, info.waiting)
                    }
                    sub == "/books" -> {
                        val (books, _) = client.listBooks(ifNoneMatchArg)
                        assertEquals(2, books.size, stepName)
                    }
                    sub.startsWith("/book?folder=") -> {
                        val folder = URLDecoder.decode(sub.removePrefix("/book?folder="), StandardCharsets.UTF_8)
                        when (method) {
                            "GET" -> assertEquals(folder, client.getBook(folder, ifNoneMatchArg).summary.folder, stepName)
                            "PUT" -> {
                                @Suppress("UNCHECKED_CAST")
                                val docs = stepBody?.get("docs") as? List<String>
                                val auto = stepBody?.get("auto") as? Boolean
                                val few = stepBody?.get("few") as? Boolean
                                assertEquals(folder, client.putBook(folder, docs, auto, few, ifMatchArg).summary.folder, stepName)
                            }
                            "DELETE" -> client.deleteBook(folder, ifMatchArg)
                        }
                    }
                    sub.startsWith("/note?path=") -> {
                        val path = URLDecoder.decode(sub.removePrefix("/note?path="), StandardCharsets.UTF_8)
                        when (method) {
                            "GET" -> assertEquals(path, client.getNote(path, ifNoneMatchArg).path, stepName)
                            "PUT" -> {
                                val few = stepBody?.get("few") as? Boolean
                                assertEquals(path, client.putNote(path, few, ifMatchArg).path, stepName)
                            }
                            "DELETE" -> assertFalse(client.deleteNote(path, ifMatchArg).isPublic, stepName)
                        }
                    }
                    sub.startsWith("/questions?state=") -> {
                        val state = sub.removePrefix("/questions?state=")
                        val page = client.listQuestions(state, ifNoneMatchArg)
                        assertEquals(1, page.waiting, stepName)
                        assertEquals(fixedQuestionId, page.questions.first().id)
                    }
                    sub.startsWith("/questions/") && sub.endsWith("/refs") -> {
                        val qid = sub.removePrefix("/questions/").removeSuffix("/refs")
                        val refs = client.getQuestionRefs(qid, ifNoneMatchArg)
                        assertEquals("[[泡茶的水]]", refs.first().link, stepName)
                    }
                    sub.startsWith("/questions/") && sub.endsWith("/messages") -> {
                        val qid = sub.removePrefix("/questions/").removeSuffix("/messages")
                        val text = (stepBody?.get("text") as? String).orEmpty()
                        val thread = client.replyQuestion(qid, text, ifMatchArg)
                        assertEquals(2, thread.messages.size, stepName)
                    }
                    sub.startsWith("/questions/") -> {
                        val qid = sub.removePrefix("/questions/")
                        when (method) {
                            "GET" -> assertEquals(qid, client.getQuestion(qid, ifNoneMatchArg).id, stepName)
                            "PUT" -> {
                                val state = (stepBody?.get("state") as? String).orEmpty()
                                assertEquals(state, client.setQuestionState(qid, state, ifMatchArg).state, stepName)
                            }
                        }
                    }
                    sub == "/gaps" -> assertEquals(1, client.listGaps(ifNoneMatchArg).size, stepName)
                    sub.startsWith("/gaps?question=") -> {
                        val q = URLDecoder.decode(sub.removePrefix("/gaps?question="), StandardCharsets.UTF_8)
                        client.deleteGap(q)
                    }
                    else -> client.getNote("__unknown__")
                }

                assertTrue(expectedStatus in 200..399, "应当成功：$stepName")
                if (etag != null) lastEtagByResource[resourceKey] = etag

                val sent = assertNotNull(transport.lastRequest)
                assertEquals(method, sent.method, stepName)
                when (authKind) {
                    "bearer" -> assertEquals("Bearer secret-key", sent.headers["Authorization"])
                    "basic" -> assertTrue(sent.headers["Authorization"]?.startsWith("Basic ") == true)
                    "none" -> assertNull(sent.headers["Authorization"])
                }
                if (ifNoneMatchArg != null) assertEquals(ifNoneMatchArg, sent.headers["If-None-Match"], stepName)
                if (ifMatchArg != null) assertEquals(ifMatchArg, sent.headers["If-Match"], stepName)
                if (sent.body != null) assertEquals("application/json", sent.headers["Content-Type"], stepName)
            } catch (err: ServerApiError) {
                assertEquals(expectedStatus, err.status, "$stepName: got ${err.status}")
                val expectedCode = ((replyObj as? Map<*, *>)?.get("error") as? Map<*, *>)?.get("code") as? String
                if (expectedCode != null) assertEquals(expectedCode, err.code, stepName)
                assertFalse(err.message.contains(fixedQuestionId), "错误消息不得泄漏私密问题编号")
            }
        }
    }

    @Test
    fun 非Markio的普通WebDAV返回404或HTML时静默退回普通同步且容忍未来新增字段() = runBlocking {
        val transport = StepTransport()
        val client = ServerApiClient(
            "https://nas.example.com",
            rawBelow = "茶",
            auth = ServerApiClient.AuthStyle.Bearer("tok"),
            transport = transport,
        )

        transport.nextStatus = 404
        transport.nextBody = "Not Found".toByteArray()
        assertNull(client.probeSite())

        transport.nextStatus = 200
        transport.nextBody = "<!doctype html><html><body>NAS</body></html>".toByteArray()
        assertNull(client.probeSite())

        transport.nextStatus = 200
        transport.nextHeaders = mapOf("etag" to "W/\"weak-tag-1\"")
        transport.nextBody = """{"path":"茶/水.md","title":"泡茶的水","state":"future_review_state","public":true,"folder":"茶","few":false,"futureField":123}"""
            .toByteArray(StandardCharsets.UTF_8)
        val note = client.getNote(client.serverPath("水.md"))
        assertEquals("茶/水.md", note.path)
        assertEquals("future_review_state", note.state)
        assertEquals("W/\"weak-tag-1\"", note.etag)

        transport.nextStatus = 304
        transport.nextBody = ByteArray(0)
        val cachedNote = client.getNote(client.serverPath("水.md"))
        assertEquals(note, cachedNote)
        assertEquals("W/\"weak-tag-1\"", transport.lastRequest?.headers?.get("If-None-Match"))
    }
}
