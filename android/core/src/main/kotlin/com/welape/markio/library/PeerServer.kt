package com.welape.markio.library

import com.welape.markio.library.drives.CloudJson
import java.io.BufferedInputStream
import java.io.BufferedOutputStream
import java.io.ByteArrayOutputStream
import java.io.EOFException
import java.io.File
import java.io.InputStream
import java.net.Inet4Address
import java.net.NetworkInterface
import java.net.SocketTimeoutException
import java.nio.file.Files
import java.nio.file.StandardCopyOption
import java.security.cert.X509Certificate
import java.time.Instant
import java.util.Locale
import java.util.UUID
import java.util.concurrent.Executors
import java.util.concurrent.ScheduledExecutorService
import java.util.concurrent.TimeUnit
import java.util.concurrent.locks.ReentrantLock
import javax.net.ssl.SSLServerSocket
import javax.net.ssl.SSLSocket
import kotlin.concurrent.withLock
import kotlin.math.ceil
import kotlinx.coroutines.CompletableDeferred
import kotlinx.coroutines.delay
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeoutOrNull
import okhttp3.HttpUrl.Companion.toHttpUrlOrNull

/** 自己设备之间的正本 HTTPS + 双向 TLS 服务：`/pair/` 六位码先承诺后亮牌，`/dav/` WebDAV 条件读写，`/api/v1/changes` 实时通知。 */
internal class PeerServer(
    private val home: File,
    private val placeId: PlaceID,
    @Volatile private var placeName: String,
    private val deviceName: String,
    private val folder: Folder,
    private val identity: DeviceIdentity,
    private val onChanged: () -> Unit,
) {
    private data class SessionState(
        val id: String,
        val clientSpki: ByteArray,
        val clientSpkiHex: String,
        val clientName: String,
        val commitment: String,
        val serverNonce: ByteArray,
        var clientNonce: ByteArray? = null,
        var code: String? = null,
        var hostApproved: Boolean = false,
        var clientApproved: Boolean = false,
        var rejected: Boolean = false,
        val createdNano: Long = System.nanoTime(),
    )

    private data class TicketState(val token: String, val expiresNano: Long, var used: Boolean = false)
    private data class ChangeEntry(val seq: Int, val path: String, val actor: String)

    private val lock = ReentrantLock()
    private val peers: HashMap<String, PairedPeer> = loadPeers(home, placeId)
    private var serverSocket: SSLServerSocket? = null
    private var acceptPool = Executors.newCachedThreadPool()
    private var timerPool: ScheduledExecutorService = Executors.newSingleThreadScheduledExecutor()

    @Volatile var port: Int = 0
        private set

    private var acceptingPairing = false
    private var activeTicket: TicketState? = null
    private val sessions = HashMap<String, SessionState>()
    private var activeSessionId: String? = null
    private var failedStrikes = 0
    private var cooldownUntilNano: Long = 0L

    private val serverEpoch = UUID.randomUUID().toString().take(8)
    private var changeSeq = 0
    private val recentChanges = ArrayList<ChangeEntry>()
    private val changeWaiters = HashMap<UUID, CompletableDeferred<Unit>>()

    fun updatePlaceName(name: String) {
        placeName = name
    }

    fun start(preferredPort: Int = 0) {
        lock.withLock {
            if (serverSocket != null) return
            if (acceptPool.isShutdown) acceptPool = Executors.newCachedThreadPool()
            if (timerPool.isShutdown) timerPool = Executors.newSingleThreadScheduledExecutor()
            val ssf = identity.serverSslContext().serverSocketFactory
            val sock = (ssf.createServerSocket(preferredPort) as SSLServerSocket).apply {
                reuseAddress = true
                needClientAuth = true
                val modern = supportedProtocols.filter { it == "TLSv1.3" || it == "TLSv1.2" }
                if (modern.isNotEmpty()) enabledProtocols = modern.toTypedArray()
            }
            serverSocket = sock
            port = sock.localPort
            acceptPool.execute { acceptLoop(sock) }
        }
    }

    fun stop() {
        val (sock, waiters) = lock.withLock {
            val old = serverSocket
            serverSocket = null
            port = 0
            acceptingPairing = false
            activeTicket = null
            sessions.clear()
            activeSessionId = null
            val w = changeWaiters.values.toList()
            changeWaiters.clear()
            old to w
        }
        runCatching { sock?.close() }
        waiters.forEach { it.complete(Unit) }
        acceptPool.shutdownNow()
        timerPool.shutdownNow()
    }

    fun openPairing(): PeerHostSnapshot {
        lock.withLock {
            acceptingPairing = true
            val tok = PeerSAS.hex(PeerSAS.randomNonce().copyOfRange(0, 12))
            activeTicket = TicketState(tok, System.nanoTime() + 120_000_000_000L, used = false)
            sessions.clear()
            activeSessionId = null
        }
        return snapshot()
    }

    fun closePairing(): PeerHostSnapshot {
        lock.withLock {
            acceptingPairing = false
            activeTicket = null
            sessions.clear()
            activeSessionId = null
        }
        return snapshot()
    }

    fun approvePairing(sessionId: String, matched: Boolean): PeerHostSnapshot {
        lock.withLock {
            val s = sessions[sessionId]
            if (s == null || s.code == null || s.rejected) {
                throw Trouble(Trouble.Code.NotFound, "配对会话已过期，请重新发起")
            }
            if (!matched) {
                s.rejected = true
                if (activeSessionId == sessionId) activeSessionId = null
                recordFailureLocked()
            } else {
                s.hostApproved = true
                finalizeIfBothApprovedLocked(sessionId)
            }
        }
        return snapshot()
    }

    fun removePeer(spki: String): PeerHostSnapshot {
        lock.withLock {
            peers.remove(spki.lowercase(Locale.ROOT))
            savePeers(peers, home, placeId)
        }
        return snapshot()
    }

    fun noteLocalChange(path: String = "") {
        recordChange(path, actor = "")
    }

    fun snapshot(): PeerHostSnapshot {
        val addrs = localAddresses()
        return lock.withLock {
            val now = System.nanoTime()
            var cool = 0
            if (cooldownUntilNano > 0L) {
                val leftSec = (cooldownUntilNano - now) / 1_000_000_000.0
                if (leftSec > 0.0) {
                    cool = ceil(leftSec).toInt()
                } else {
                    cooldownUntilNano = 0L
                    failedStrikes = 0
                }
            }
            var qr: String? = null
            val curPort = port
            val hostIp = addrs.firstOrNull()
            if (acceptingPairing && curPort > 0 && hostIp != null) {
                val formatted = if (':' in hostIp) "[$hostIp]:$curPort" else "$hostIp:$curPort"
                val t = activeTicket
                val ticket = if (t != null && !t.used && t.expiresNano > now) t.token else ""
                qr = ConnectLink.Peer(host = formatted, spki = identity.spkiHex, ticket = ticket).urlString
            }
            val active = activeSessionId?.let { sessions[it] }
            val sortedPeers = peers.values.sortedByDescending { it.added }
            PeerHostSnapshot(
                isRunning = serverSocket != null,
                port = curPort,
                addresses = addrs,
                spki = identity.spkiHex,
                isAcceptingPairing = acceptingPairing,
                qrLink = qr,
                pendingSession = active?.id,
                pendingCode = active?.code,
                pendingPeerName = active?.clientName,
                hostApproved = active?.hostApproved ?: false,
                cooldownSeconds = cool,
                peers = sortedPeers,
            )
        }
    }

    private fun recordFailureLocked() {
        failedStrikes += 1
        if (failedStrikes >= 3) {
            cooldownUntilNano = System.nanoTime() + 60_000_000_000L
            failedStrikes = 0
        }
    }

    private fun finalizeIfBothApprovedLocked(sessionId: String) {
        val s = sessions[sessionId] ?: return
        if (!s.hostApproved || !s.clientApproved || s.rejected) return
        val peer = PairedPeer(
            spki = s.clientSpkiHex,
            name = s.clientName.ifEmpty { "另一台设备" },
            added = Instant.now(),
        )
        peers[s.clientSpkiHex] = peer
        savePeers(peers, home, placeId)
        if (activeSessionId == sessionId) activeSessionId = null
        acceptingPairing = false
        activeTicket = null
    }

    // MARK: TLS 监听与 HTTP/1.1 收发

    private fun acceptLoop(sock: SSLServerSocket) {
        while (!sock.isClosed) {
            val client = try {
                sock.accept() as SSLSocket
            } catch (_: Throwable) {
                if (sock.isClosed) break else continue
            }
            acceptPool.execute { serveSocket(client) }
        }
    }

    private data class RawHttp(
        val method: String,
        val target: String,
        val path: String,
        val query: Map<String, String>,
        val headers: Map<String, String>,
        val body: ByteArray,
    )

    private fun serveSocket(socket: SSLSocket) {
        socket.use { sock ->
            try {
                sock.soTimeout = 65_000
                sock.startHandshake()
                val cert = sock.session.peerCertificates.firstOrNull() as? X509Certificate ?: return
                val clientSpki = cert.publicKey?.encoded ?: return
                val input = BufferedInputStream(sock.inputStream, 16_384)
                val output = BufferedOutputStream(sock.outputStream, 16_384)
                while (true) {
                    val req = readHttpRequest(input) ?: break
                    val wantsClose = req.headers["connection"].equals("close", ignoreCase = true)
                    val reply = runBlocking { route(req, clientSpki) }
                    writeHttpReply(output, reply, close = wantsClose)
                    if (wantsClose) break
                }
            } catch (_: SocketTimeoutException) {
            } catch (_: Throwable) {
            }
        }
    }

    private fun readHttpRequest(input: InputStream): RawHttp? {
        val firstLine = readAsciiLine(input, maxBytes = 8_192) ?: return null
        if (firstLine.isEmpty()) return null
        val parts = firstLine.split(' ', limit = 3)
        if (parts.size < 2) return null
        val method = parts[0]
        val target = parts[1]
        val headers = LinkedHashMap<String, String>()
        var headerBytes = firstLine.length
        while (true) {
            val line = readAsciiLine(input, maxBytes = 16_384) ?: return null
            if (line.isEmpty()) break
            headerBytes += line.length
            if (headerBytes > 65_536) return null
            val colon = line.indexOf(':')
            if (colon > 0) {
                headers[line.substring(0, colon).trim().lowercase(Locale.ROOT)] = line.substring(colon + 1).trim()
            }
        }
        val body = if (headers["transfer-encoding"]?.lowercase(Locale.ROOT)?.contains("chunked") == true) {
            readChunkedBody(input) ?: return null
        } else {
            val len = headers["content-length"]?.toIntOrNull() ?: 0
            if (len < 0 || len > (256 shl 20)) return null
            readExact(input, len) ?: return null
        }
        val (pathPart, queryMap) = splitTarget(target)
        return RawHttp(method, target, pathPart, queryMap, headers, body)
    }

    private fun readAsciiLine(input: InputStream, maxBytes: Int): String? {
        val buf = ByteArrayOutputStream(128)
        while (true) {
            val b = input.read()
            if (b < 0) return if (buf.size() == 0) null else null
            if (b == '\n'.code) {
                val arr = buf.toByteArray()
                val len = if (arr.isNotEmpty() && arr[arr.lastIndex] == '\r'.code.toByte()) arr.size - 1 else arr.size
                return String(arr, 0, len, Charsets.UTF_8)
            }
            buf.write(b)
            if (buf.size() > maxBytes) return null
        }
    }

    private fun readExact(input: InputStream, length: Int): ByteArray? {
        if (length == 0) return ByteArray(0)
        val out = ByteArray(length)
        var off = 0
        while (off < length) {
            val got = input.read(out, off, length - off)
            if (got < 0) return null
            off += got
        }
        return out
    }

    private fun readChunkedBody(input: InputStream): ByteArray? {
        val out = ByteArrayOutputStream()
        while (true) {
            val sizeLine = readAsciiLine(input, maxBytes = 256) ?: return null
            val sizeHex = sizeLine.substringBefore(';').trim()
            val chunkSize = sizeHex.toIntOrNull(16) ?: return null
            if (chunkSize < 0 || out.size() + chunkSize > (256 shl 20)) return null
            if (chunkSize == 0) {
                // 读完结尾空行（或可选 trailer）
                while (true) {
                    val trailer = readAsciiLine(input, maxBytes = 4_096) ?: return null
                    if (trailer.isEmpty()) break
                }
                return out.toByteArray()
            }
            val chunk = readExact(input, chunkSize) ?: return null
            out.write(chunk)
            val crlf = readExact(input, 2) ?: return null
            if (crlf[0] != '\r'.code.toByte() || crlf[1] != '\n'.code.toByte()) return null
        }
    }

    private fun writeHttpReply(output: BufferedOutputStream, reply: HttpReply, close: Boolean) {
        val sb = StringBuilder(256)
        sb.append("HTTP/1.1 ").append(reply.status).append(' ').append(reason(reply.status)).append("\r\n")
        val hdrs = LinkedHashMap<String, String>()
        for ((k, v) in reply.headers) hdrs[k] = v
        if (reply.status != 204 && reply.status != 304) {
            hdrs["Content-Length"] = "${reply.body.size}"
        }
        hdrs["Date"] = HttpDate.write(Instant.now())
        hdrs["Connection"] = if (close) "close" else "keep-alive"
        for ((k, v) in hdrs) {
            sb.append(k).append(": ").append(v).append("\r\n")
        }
        sb.append("\r\n")
        output.write(sb.toString().toByteArray(Charsets.UTF_8))
        if (reply.status != 204 && reply.status != 304 && reply.body.isNotEmpty()) {
            output.write(reply.body)
        }
        output.flush()
    }

    // MARK: 路由

    private suspend fun route(req: RawHttp, clientSpki: ByteArray): HttpReply {
        val clientHex = PeerSAS.spkiFingerprint(clientSpki)
        if (req.path.startsWith("/pair/")) {
            return routePair(req, clientSpki, clientHex)
        }
        val authorized = lock.withLock { clientHex in peers }
        if (!authorized) {
            return jsonReply(403, "{\"error\":\"unpaired\"}")
        }
        if (req.path == "/api/v1/changes" && req.method == "GET") {
            return handleChanges(req)
        }
        if (req.path == "/dav" || req.path.startsWith("/dav/")) {
            return handleDav(req)
        }
        return HttpReply(404, emptyMap())
    }

    private fun routePair(req: RawHttp, clientSpki: ByteArray, clientHex: String): HttpReply = lock.withLock {
        val now = System.nanoTime()
        if (cooldownUntilNano > 0L) {
            val leftSec = (cooldownUntilNano - now) / 1_000_000_000.0
            if (leftSec > 0.0) {
                return@withLock jsonReply(429, "{\"error\":\"cooldown\",\"retry_after\":${ceil(leftSec).toInt()}}")
            }
            cooldownUntilNano = 0L
            failedStrikes = 0
        }
        if (!acceptingPairing && req.path != "/pair/status") {
            return@withLock jsonReply(423, "{\"error\":\"closed\"}")
        }

        when (req.method to req.path) {
            "POST" to "/pair/commit" -> {
                val body = CloudJson.maybe(req.body) ?: return@withLock jsonReply(400, "{\"error\":\"bad_request\"}")
                val commit = body.text("commitment")?.lowercase(Locale.ROOT).orEmpty()
                if (commit.length != 64) return@withLock jsonReply(400, "{\"error\":\"bad_request\"}")
                val askedTicket = body.text("ticket").orEmpty()
                if (askedTicket.isNotEmpty()) {
                    val cur = activeTicket
                    if (cur == null || cur.used || cur.expiresNano <= now || !PeerSAS.constantTimeEquals(askedTicket, cur.token)) {
                        recordFailureLocked()
                        return@withLock jsonReply(410, "{\"error\":\"ticket_expired\"}")
                    }
                    cur.used = true
                }
                val sid = UUID.randomUUID().toString().lowercase(Locale.ROOT)
                val na = PeerSAS.randomNonce()
                val peerName = body.text("device")?.trim().orEmpty()
                sessions[sid] = SessionState(
                    id = sid,
                    clientSpki = clientSpki,
                    clientSpkiHex = clientHex,
                    clientName = peerName,
                    commitment = commit,
                    serverNonce = na,
                    createdNano = now,
                )
                jsonReply(
                    200,
                    "{\"session\":${CloudJson.quote(sid)},\"nonce\":${CloudJson.quote(PeerSAS.hex(na))},\"device\":${CloudJson.quote(deviceName)},\"place\":${CloudJson.quote(placeName)}}",
                )
            }

            "POST" to "/pair/reveal" -> {
                val body = CloudJson.maybe(req.body) ?: return@withLock jsonReply(400, "{\"error\":\"bad_session\"}")
                val sid = body.text("session").orEmpty()
                val s = sessions[sid]
                val nb = body.text("nonce")?.let(PeerSAS::fromHex)
                if (s == null || s.clientSpkiHex != clientHex || (now - s.createdNano) >= 120_000_000_000L || nb == null || nb.size != 32) {
                    return@withLock jsonReply(400, "{\"error\":\"bad_session\"}")
                }
                val expected = PeerSAS.commit(clientSpki = clientSpki, serverSpki = identity.spki, clientNonce = nb)
                if (!PeerSAS.constantTimeEquals(expected, s.commitment)) {
                    sessions.remove(sid)
                    recordFailureLocked()
                    return@withLock jsonReply(409, "{\"error\":\"commitment_mismatch\"}")
                }
                s.clientNonce = nb
                s.code = PeerSAS.code(serverSpki = identity.spki, clientSpki = clientSpki, serverNonce = s.serverNonce, clientNonce = nb)
                activeSessionId = sid
                jsonReply(200, "{\"ok\":true}")
            }

            "POST" to "/pair/confirm" -> {
                val body = CloudJson.maybe(req.body) ?: return@withLock jsonReply(400, "{\"error\":\"bad_session\"}")
                val sid = body.text("session").orEmpty()
                val s = sessions[sid]
                val matched = body.flag("matched")
                if (s == null || s.clientSpkiHex != clientHex || s.code == null || matched == null) {
                    return@withLock jsonReply(400, "{\"error\":\"bad_session\"}")
                }
                if (!matched) {
                    s.rejected = true
                    if (activeSessionId == sid) activeSessionId = null
                    recordFailureLocked()
                    return@withLock jsonReply(200, "{\"state\":\"rejected\"}")
                }
                s.clientApproved = true
                finalizeIfBothApprovedLocked(sid)
                val state = if (clientHex in peers) "paired" else "waiting"
                jsonReply(200, "{\"state\":${CloudJson.quote(state)},\"path\":\"/dav/\"}")
            }

            "GET" to "/pair/status" -> {
                val sid = req.query["session"].orEmpty()
                val s = sessions[sid]
                if (s == null || s.clientSpkiHex != clientHex) {
                    return@withLock jsonReply(404, "{\"error\":\"not_found\"}")
                }
                val state = when {
                    s.rejected -> "rejected"
                    clientHex in peers && s.hostApproved && s.clientApproved -> "paired"
                    else -> "waiting"
                }
                jsonReply(200, "{\"state\":${CloudJson.quote(state)},\"path\":\"/dav/\"}")
            }

            else -> HttpReply(404, emptyMap())
        }
    }

    // MARK: WebDAV 正本读写

    private suspend fun handleDav(req: RawHttp): HttpReply {
        val relPath = decodeDavPath(req.path) ?: return HttpReply(400, emptyMap())
        val actor = req.headers["markio-client"].orEmpty()
        return when (req.method) {
            "OPTIONS" -> HttpReply(200, mapOf("dav" to "1, 2", "allow" to "OPTIONS, PROPFIND, GET, HEAD, PUT, MKCOL, DELETE, MOVE"))
            "PROPFIND" -> propfind(relPath, req.headers["depth"]?.toIntOrNull() ?: 1)
            "GET", "HEAD" -> getFile(relPath, headOnly = req.method == "HEAD", ifNoneMatch = req.headers["if-none-match"])
            "PUT" -> {
                val res = putFile(relPath, req.body, req.headers["if-match"], req.headers["if-none-match"])
                if (res.isDone && !isProbeFile(relPath)) {
                    recordChange(relPath, actor)
                    onChanged()
                }
                res
            }
            "MKCOL" -> {
                val res = mkcol(relPath)
                if (res.isDone) {
                    recordChange(relPath, actor)
                    onChanged()
                }
                res
            }
            "DELETE" -> {
                val res = deleteItem(relPath, req.headers["if-match"])
                if (res.isDone && !isProbeFile(relPath)) {
                    recordChange(relPath, actor)
                    onChanged()
                }
                res
            }
            "MOVE" -> {
                val res = moveItem(
                    relPath,
                    destination = req.headers["destination"],
                    overwrite = !req.headers["overwrite"].equals("F", ignoreCase = true),
                    ifHeader = req.headers["if"],
                )
                if (res.isDone && !isProbeFile(relPath)) {
                    recordChange(relPath, actor)
                    destinationRelPath(req.headers["destination"])?.let { dst -> recordChange(dst, actor) }
                    onChanged()
                }
                res
            }
            else -> HttpReply(405, emptyMap())
        }
    }

    private suspend fun propfind(rel: String, depth: Int): HttpReply = try {
        val xml = folder.run { f ->
            val entries = ArrayList<String>()
            if (rel.isEmpty() || f.isFolder(rel)) {
                entries += xmlFolderEntry(href(rel, isFolder = true))
                if (depth >= 1) {
                    for (name in f.names(rel)) {
                        if (Skipped.hides(name)) continue
                        val child = Paths.join(rel, name)
                        if (f.isFolder(child)) {
                            entries += xmlFolderEntry(href(child, isFolder = true))
                        } else {
                            val item = f.item(child)
                            val data = f.calmly(child)
                            if (item != null && data != null) {
                                entries += xmlFileEntry(href(child, isFolder = false), item.size, item.modified, "\"${Digest.version(data)}\"")
                            }
                        }
                    }
                }
                wrapMultistatus(entries)
            } else {
                val item = f.item(rel)
                val data = f.calmly(rel)
                if (item != null && data != null) {
                    entries += xmlFileEntry(href(rel, isFolder = false), item.size, item.modified, "\"${Digest.version(data)}\"")
                    wrapMultistatus(entries)
                } else null
            }
        }
        if (xml == null) HttpReply(404, emptyMap())
        else HttpReply(207, mapOf("content-type" to "application/xml; charset=utf-8"), xml.toByteArray(Charsets.UTF_8))
    } catch (_: Throwable) {
        HttpReply(500, emptyMap())
    }

    private suspend fun getFile(rel: String, headOnly: Boolean, ifNoneMatch: String?): HttpReply {
        if (rel.isEmpty()) return HttpReply(404, emptyMap())
        return try {
            val got = folder.run { f ->
                val item = f.item(rel) ?: return@run null
                val data = f.calmly(rel) ?: return@run null
                data to item.modified
            } ?: return HttpReply(404, emptyMap())
            val etag = "\"${Digest.version(got.first)}\""
            if (ifNoneMatch != null && etagMatches(ifNoneMatch, etag)) {
                return HttpReply(304, mapOf("etag" to etag))
            }
            HttpReply(
                status = 200,
                headers = mapOf(
                    "etag" to etag,
                    "last-modified" to HttpDate.write(got.second),
                    "content-type" to "application/octet-stream",
                ),
                body = if (headOnly) ByteArray(0) else got.first,
            )
        } catch (_: Throwable) {
            HttpReply(404, emptyMap())
        }
    }

    private suspend fun putFile(rel: String, data: ByteArray, ifMatch: String?, ifNoneMatch: String?): HttpReply {
        if (rel.isEmpty()) return HttpReply(405, emptyMap())
        return try {
            val (status, etag) = folder.run { f ->
                if (f.isFolder(rel)) return@run 409 to ""
                val existing = f.calmly(rel)
                val existingVer = existing?.let(Digest::version)
                val currentTag = existingVer?.let { "\"$it\"" }
                if (ifNoneMatch?.trim() == "*" && currentTag != null) return@run 412 to ""
                if (ifMatch != null) {
                    if (currentTag == null || !etagMatches(ifMatch, currentTag)) return@run 412 to ""
                }
                when {
                    ifMatch != null && existingVer != null -> f.write(data, rel, existingVer)
                    ifNoneMatch?.trim() == "*" -> f.write(data, rel, null)
                    else -> f.overwrite(data, rel)
                }
                val newTag = "\"${Digest.version(data)}\""
                (if (existing == null) 201 else 200) to newTag
            }
            if (status == 412 || status == 409) HttpReply(status, emptyMap())
            else HttpReply(status, mapOf("etag" to etag))
        } catch (_: Folder.Changed) {
            HttpReply(412, emptyMap())
        } catch (_: Throwable) {
            HttpReply(500, emptyMap())
        }
    }

    private suspend fun mkcol(rel: String): HttpReply {
        if (rel.isEmpty()) return HttpReply(405, emptyMap())
        return try {
            val status = folder.run { f ->
                if (f.isFolder(rel) || f.item(rel) != null) return@run 405
                val parent = Paths.folder(rel)
                if (parent.isNotEmpty() && !f.isFolder(parent)) return@run 409
                f.makeFolder(rel)
                201
            }
            HttpReply(status, emptyMap())
        } catch (_: Folder.Changed) {
            HttpReply(405, emptyMap())
        } catch (_: Throwable) {
            HttpReply(500, emptyMap())
        }
    }

    private suspend fun deleteItem(rel: String, ifMatch: String?): HttpReply {
        if (rel.isEmpty()) return HttpReply(403, emptyMap())
        return try {
            val status = folder.run { f ->
                if (f.isFolder(rel)) {
                    f.sweep(rel)
                    return@run if (f.isFolder(rel)) 409 else 204
                }
                val existing = f.calmly(rel) ?: return@run 404
                val ver = Digest.version(existing)
                val currentTag = "\"$ver\""
                if (ifMatch != null && !etagMatches(ifMatch, currentTag)) return@run 412
                if (isProbeFile(rel)) f.remove(rel, ver) else f.trash(rel, ver)
                204
            }
            HttpReply(status, emptyMap())
        } catch (_: Folder.Changed) {
            HttpReply(412, emptyMap())
        } catch (_: Throwable) {
            HttpReply(500, emptyMap())
        }
    }

    private suspend fun moveItem(rel: String, destination: String?, overwrite: Boolean, ifHeader: String?): HttpReply {
        val dst = destinationRelPath(destination)
        if (rel.isEmpty() || dst.isNullOrEmpty()) return HttpReply(400, emptyMap())
        if (rel == dst) return HttpReply(204, emptyMap())
        val expectedDestTag = extractIfBracketTag(ifHeader)
        return try {
            val status = folder.run { f ->
                if (f.isFolder(rel)) {
                    if ((f.isFolder(dst) || f.item(dst) != null) && !overwrite) return@run 412
                    f.moveFolder(rel, dst)
                    return@run 201
                }
                val srcData = f.calmly(rel) ?: return@run 404
                val dstExisting = f.calmly(dst)
                if ((dstExisting != null || f.isFolder(dst)) && !overwrite) return@run 412
                if (expectedDestTag != null) {
                    val dstData = dstExisting ?: return@run 412
                    val actualTag = "\"${Digest.version(dstData)}\""
                    if (!etagMatches(expectedDestTag, actualTag)) return@run 412
                }
                if (dstExisting != null) {
                    f.overwrite(srcData, dst)
                    f.remove(rel, Digest.version(srcData))
                    204
                } else {
                    f.move(rel, dst)
                    201
                }
            }
            HttpReply(status, emptyMap())
        } catch (_: Folder.Changed) {
            HttpReply(412, emptyMap())
        } catch (_: Throwable) {
            HttpReply(500, emptyMap())
        }
    }

    // MARK: `/api/v1/changes` 实时变化流（与 `服务端接口.md` 第 7 节一致）

    private fun recordChange(path: String, actor: String) {
        val waiters = lock.withLock {
            changeSeq += 1
            recentChanges += ChangeEntry(changeSeq, path, actor)
            if (recentChanges.size > 250) {
                recentChanges.subList(0, recentChanges.size - 200).clear()
            }
            val w = changeWaiters.values.toList()
            changeWaiters.clear()
            w
        }
        waiters.forEach { it.complete(Unit) }
    }

    private suspend fun handleChanges(req: RawHttp): HttpReply {
        val since = req.query["since"].orEmpty()
        val waitSecs = (req.query["wait"]?.toIntOrNull() ?: 0).coerceIn(0, 50)
        val clientActor = req.headers["markio-client"].orEmpty()

        fun evaluate(): Pair<Boolean, String> = lock.withLock {
            val mark = "$serverEpoch-$changeSeq"
            if (since.isEmpty()) {
                return@withLock true to "{\"mark\":${CloudJson.quote(mark)},\"all\":true,\"paths\":[]}"
            }
            val parts = since.split('-', limit = 2)
            val seenSeq = parts.getOrNull(1)?.toIntOrNull()
            if (parts.size != 2 || parts[0] != serverEpoch || seenSeq == null || seenSeq > changeSeq) {
                return@withLock true to "{\"mark\":${CloudJson.quote(mark)},\"all\":true,\"paths\":[]}"
            }
            val oldest = recentChanges.firstOrNull()
            if (oldest != null && seenSeq < oldest.seq - 1) {
                return@withLock true to "{\"mark\":${CloudJson.quote(mark)},\"all\":true,\"paths\":[]}"
            }
            val fresh = recentChanges.filter { it.seq > seenSeq && (clientActor.isEmpty() || it.actor != clientActor) }
            if (fresh.isEmpty() && waitSecs > 0) {
                return@withLock false to "{\"mark\":${CloudJson.quote(mark)},\"all\":false,\"paths\":[]}"
            }
            if (fresh.any { it.path.isEmpty() } || fresh.size > 200) {
                return@withLock true to "{\"mark\":${CloudJson.quote(mark)},\"all\":true,\"paths\":[]}"
            }
            val pathsJson = fresh.map { it.path }.distinct().sorted().joinToString(",") { CloudJson.quote(it) }
            true to "{\"mark\":${CloudJson.quote(mark)},\"all\":false,\"paths\":[$pathsJson]}"
        }

        val (ready, firstBody) = evaluate()
        if (ready || waitSecs == 0) return jsonReply(200, firstBody)

        val waiterId = UUID.randomUUID()
        val deferred = CompletableDeferred<Unit>()
        lock.withLock { changeWaiters[waiterId] = deferred }
        val timeoutFuture = runCatching {
            timerPool.schedule({
                lock.withLock { changeWaiters.remove(waiterId) }?.complete(Unit)
            }, waitSecs.toLong(), TimeUnit.SECONDS)
        }.getOrNull()
        try {
            withTimeoutOrNull(waitSecs * 1_000L + 200L) { deferred.await() }
        } finally {
            timeoutFuture?.cancel(false)
            lock.withLock { changeWaiters.remove(waiterId) }
        }
        return jsonReply(200, evaluate().second)
    }

    private fun decodeDavPath(rawPath: String): String? {
        val stripped = when {
            rawPath == "/dav" || rawPath == "/dav/" -> ""
            rawPath.startsWith("/dav/") -> rawPath.substring(5)
            else -> return null
        }
        val clean = stripped.trim('/')
        if (clean.isEmpty()) return ""
        val rawParts = clean.split('/')
        val decoded = rawParts.map { decodedPlace(it) ?: return null }
        val joined = decoded.joinToString("/")
        if (isProbeFile(joined)) {
            return if (".." in decoded || "." in decoded) null else joined
        }
        return if (Paths.isSound(joined)) joined else null
    }

    private fun destinationRelPath(destination: String?): String? {
        if (destination.isNullOrEmpty()) return null
        val rawPath = destination.toHttpUrlOrNull()?.encodedPath ?: destination
        return decodeDavPath(rawPath)
    }

    private fun jsonReply(status: Int, body: String): HttpReply =
        HttpReply(status, mapOf("content-type" to "application/json; charset=utf-8"), body.toByteArray(Charsets.UTF_8))

    companion object {
        private fun isProbeFile(rel: String): Boolean = Paths.name(rel).startsWith(".markio-tmp-")

        private fun splitTarget(target: String): Pair<String, Map<String, String>> {
            val qIdx = target.indexOf('?')
            if (qIdx < 0) return target to emptyMap()
            val rawPath = target.substring(0, qIdx)
            val query = LinkedHashMap<String, String>()
            for (item in target.substring(qIdx + 1).split('&')) {
                val eq = item.indexOf('=')
                if (eq > 0) {
                    val k = decodedPlace(item.substring(0, eq)) ?: continue
                    val v = decodedPlace(item.substring(eq + 1).replace('+', ' ')) ?: continue
                    query[k] = v
                }
            }
            return rawPath to query
        }

        private fun etagMatches(rawHeader: String, current: String): Boolean {
            val trimmed = rawHeader.trim()
            if (trimmed == "*") return true
            val normCurrent = current.trim('"', ' ')
            for (part in trimmed.split(',')) {
                var token = part.trim()
                if (token.startsWith("W/")) token = token.drop(2)
                token = token.trim('"', ' ')
                if (token == normCurrent) return true
            }
            return false
        }

        private fun extractIfBracketTag(ifHeader: String?): String? {
            if (ifHeader == null) return null
            val open = ifHeader.indexOf('[')
            if (open < 0) return null
            val close = ifHeader.indexOf(']', open + 1)
            return if (close > open + 1) ifHeader.substring(open + 1, close) else null
        }

        private fun href(rel: String, isFolder: Boolean): String =
            if (rel.isEmpty()) "/dav/" else "/dav/${encoded(rel)}${if (isFolder) "/" else ""}"

        private fun xmlEscape(s: String): String = s
            .replace("&", "&amp;")
            .replace("<", "&lt;")
            .replace(">", "&gt;")
            .replace("\"", "&quot;")

        private fun xmlFolderEntry(href: String): String =
            "<response><href>${xmlEscape(href)}</href><propstat><prop><resourcetype><collection/></resourcetype></prop><status>HTTP/1.1 200 OK</status></propstat></response>"

        private fun xmlFileEntry(href: String, size: Long, modified: Instant, etag: String): String =
            "<response><href>${xmlEscape(href)}</href><propstat><prop><resourcetype/><getcontentlength>$size</getcontentlength><getlastmodified>${xmlEscape(HttpDate.write(modified))}</getlastmodified><getetag>${xmlEscape(etag)}</getetag></prop><status>HTTP/1.1 200 OK</status></propstat></response>"

        private fun wrapMultistatus(entries: List<String>): String =
            "<?xml version=\"1.0\" encoding=\"utf-8\"?><multistatus xmlns=\"DAV:\">${entries.joinToString("")}</multistatus>"

        private fun reason(status: Int): String = when (status) {
            200 -> "OK"
            201 -> "Created"
            204 -> "No Content"
            207 -> "Multi-Status"
            304 -> "Not Modified"
            400 -> "Bad Request"
            401 -> "Unauthorized"
            403 -> "Forbidden"
            404 -> "Not Found"
            405 -> "Method Not Allowed"
            409 -> "Conflict"
            410 -> "Gone"
            412 -> "Precondition Failed"
            423 -> "Locked"
            429 -> "Too Many Requests"
            else -> "Server Error"
        }

        internal fun peersFile(home: File, placeId: PlaceID): File =
            File(home, "peer/peers-$placeId.json")

        internal fun loadPeers(home: File, placeId: PlaceID): HashMap<String, PairedPeer> {
            val out = HashMap<String, PairedPeer>()
            val file = peersFile(home, placeId)
            if (!file.isFile) return out
            val list = runCatching { Json.read(file.readText()) as? List<*> }.getOrNull() ?: return out
            for (item in list) {
                val map = item as? Map<*, *> ?: continue
                val spki = (map["spki"] as? String)?.lowercase(Locale.ROOT) ?: continue
                val name = (map["name"] as? String).orEmpty()
                val addedMs = (map["added"] as? Number)?.toLong() ?: 0L
                out[spki] = PairedPeer(spki, name, Instant.ofEpochMilli(addedMs))
            }
            return out
        }

        internal fun savePeers(peers: Map<String, PairedPeer>, home: File, placeId: PlaceID) {
            runCatching {
                val file = peersFile(home, placeId)
                file.parentFile?.mkdirs()
                val encoded = peers.values.sortedBy { it.spki }.map {
                    linkedMapOf("spki" to it.spki, "name" to it.name, "added" to it.added.toEpochMilli())
                }
                val tmp = File(file.parentFile, "${file.name}.tmp")
                tmp.writeText(Json.write(encoded))
                Files.move(tmp.toPath(), file.toPath(), StandardCopyOption.REPLACE_EXISTING)
            }
        }

        fun localAddresses(): List<String> {
            val out = ArrayList<String>()
            runCatching {
                val ifaces = NetworkInterface.getNetworkInterfaces() ?: return@runCatching
                for (iface in ifaces) {
                    if (!iface.isUp || iface.isLoopback) continue
                    for (addr in iface.inetAddresses) {
                        if (addr is Inet4Address && !addr.isLoopbackAddress && !addr.isLinkLocalAddress) {
                            val ip = addr.hostAddress
                            if (!ip.isNullOrEmpty() && ip !in out) out += ip
                        }
                    }
                }
            }
            return out.ifEmpty { listOf("127.0.0.1") }
        }
    }
}

/** 连向另一台正本设备发起六位码承诺与亮牌、等待两边确认的客户端握手。 */
internal object PeerClient {
    suspend fun beginPairing(
        host: String,
        deviceName: String,
        myIdentity: DeviceIdentity,
        expectedSpki: String? = null,
        ticket: String = "",
        mayReachLocal: () -> Boolean = { true },
    ): PeerPairingSession {
        val cleanHost = host.trim()
        val commitUrl = if (ConnectLink.isValidHostPort(cleanHost)) "https://$cleanHost/pair/commit".toHttpUrlOrNull() else null
        val revealUrl = if (ConnectLink.isValidHostPort(cleanHost)) "https://$cleanHost/pair/reveal".toHttpUrlOrNull() else null
        val probeUrl = if (ConnectLink.isValidHostPort(cleanHost)) "https://$cleanHost/pair/status?session=probe".toHttpUrlOrNull() else null
        if (commitUrl == null || revealUrl == null || probeUrl == null) {
            throw Trouble(Trouble.Code.BadServer, "要填对面的地址和端口，如 192.168.1.18:48721")
        }

        var recordedSpki: ByteArray? = null
        val tls = myIdentity.clientTls(serverSpkiRecorder = { recordedSpki = it })
        Web(timeout = 15, mayReachLocal = mayReachLocal, vouched = tls).use { web ->
            runCatching { web.send(HttpRequest("GET", probeUrl)) }
            val serverSpki = recordedSpki
                ?: throw Trouble(Trouble.Code.Offline, "连不上对面设备，确认两台在同一个局域网且正本已打开配对")
            val serverSpkiHex = PeerSAS.spkiFingerprint(serverSpki)
            if (!expectedSpki.isNullOrEmpty() && !PeerSAS.constantTimeEquals(serverSpkiHex, expectedSpki)) {
                throw Trouble(Trouble.Code.BadServer, "对面的设备指纹和二维码里的不一致，已断开")
            }

            val nb = PeerSAS.randomNonce()
            val commit = PeerSAS.commit(clientSpki = myIdentity.spki, serverSpki = serverSpki, clientNonce = nb)
            val fields = ArrayList<String>(3)
            fields += "\"commitment\":${CloudJson.quote(commit)}"
            fields += "\"device\":${CloudJson.quote(deviceName)}"
            if (ticket.isNotEmpty()) fields += "\"ticket\":${CloudJson.quote(ticket)}"
            val commitReply = web.send(
                HttpRequest(
                    method = "POST",
                    url = commitUrl,
                    headers = mapOf("Content-Type" to "application/json", "Accept" to "application/json"),
                    body = "{${fields.joinToString(",")}}".toByteArray(Charsets.UTF_8),
                ),
            )
            if (commitReply.status == 429) {
                val secs = CloudJson.maybe(commitReply.body)?.long("retry_after") ?: 60L
                throw Trouble(Trouble.Code.Busy, "配对核对失败次数太多，过 $secs 秒再试", wait = secs.toDouble())
            }
            if (commitReply.status == 423 || commitReply.status == 410 || commitReply.status == 403) {
                val err = CloudJson.maybe(commitReply.body)?.text("error").orEmpty()
                throw Trouble(
                    Trouble.Code.NoPermission,
                    if (err == "ticket_expired") "二维码口令已过期，请在对面重新打开配对" else "对面还没有打开配对页",
                )
            }
            if (!commitReply.isDone) {
                throw Trouble(Trouble.Code.BadServer, "发起配对失败（${commitReply.status}）")
            }
            val commitJson = CloudJson.read(commitReply.body)
            val sessionId = commitJson.text("session")?.takeIf { it.isNotEmpty() } ?: throw CloudJson.broken()
            val na = commitJson.text("nonce")?.let(PeerSAS::fromHex)?.takeIf { it.size == 32 } ?: throw CloudJson.broken()

            val revealBody = "{\"session\":${CloudJson.quote(sessionId)},\"nonce\":${CloudJson.quote(PeerSAS.hex(nb))}}"
            val revealReply = web.send(
                HttpRequest(
                    method = "POST",
                    url = revealUrl,
                    headers = mapOf("Content-Type" to "application/json", "Accept" to "application/json"),
                    body = revealBody.toByteArray(Charsets.UTF_8),
                ),
            )
            if (!revealReply.isDone) {
                throw Trouble(Trouble.Code.BadServer, "亮牌核对未通过（${revealReply.status}）")
            }

            val code = PeerSAS.code(serverSpki = serverSpki, clientSpki = myIdentity.spki, serverNonce = na, clientNonce = nb)
            return PeerPairingSession(
                host = cleanHost,
                session = sessionId,
                code = code,
                serverSpki = serverSpkiHex,
                remoteDevice = commitJson.text("device") ?: "另一台设备",
                remotePlace = commitJson.text("place").orEmpty(),
            )
        }
    }

    suspend fun confirmPairing(
        pairing: PeerPairingSession,
        matched: Boolean,
        myIdentity: DeviceIdentity,
        mayReachLocal: () -> Boolean = { true },
    ): Place.Origin.Peer? {
        val confirmUrl = "https://${pairing.host}/pair/confirm".toHttpUrlOrNull()
        val statusUrl = "https://${pairing.host}/pair/status?session=${encoded(pairing.session)}".toHttpUrlOrNull()
        val davUrl = "https://${pairing.host}/dav/"
        if (confirmUrl == null || statusUrl == null || davUrl.toHttpUrlOrNull() == null) {
            throw Trouble(Trouble.Code.BadServer, "配对地址无效")
        }

        val tls = myIdentity.clientTls(pinnedServerSpki = pairing.serverSpki)
        Web(timeout = 15, mayReachLocal = mayReachLocal, vouched = tls).use { web ->
            val body = "{\"session\":${CloudJson.quote(pairing.session)},\"matched\":${if (matched) "true" else "false"}}"
            val reply = web.send(
                HttpRequest(
                    method = "POST",
                    url = confirmUrl,
                    headers = mapOf("Content-Type" to "application/json", "Accept" to "application/json"),
                    body = body.toByteArray(Charsets.UTF_8),
                ),
            )
            if (!matched) return null
            if (!reply.isDone) {
                throw Trouble(Trouble.Code.BadServer, "确认配对失败（${reply.status}）")
            }
            var state = CloudJson.maybe(reply.body)?.text("state") ?: "waiting"
            val deadlineNano = System.nanoTime() + 90_000_000_000L
            while (state == "waiting") {
                if (System.nanoTime() >= deadlineNano) {
                    throw Trouble(Trouble.Code.Slow, "等了太久，对面还没有点“两边数字一样”")
                }
                delay(350)
                val poll = web.send(HttpRequest("GET", statusUrl, mapOf("Accept" to "application/json")))
                if (!poll.isDone) throw Trouble(Trouble.Code.BadServer, "配对已中断")
                state = CloudJson.maybe(poll.body)?.text("state") ?: "rejected"
            }
            if (state != "paired") {
                throw Trouble(Trouble.Code.NoPermission, "对面取消了配对")
            }
            return Place.Origin.Peer(address = davUrl, spki = pairing.serverSpki.lowercase(Locale.ROOT), device = pairing.remoteDevice)
        }
    }
}
