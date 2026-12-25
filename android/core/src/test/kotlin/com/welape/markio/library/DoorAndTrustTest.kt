package com.welape.markio.library

import com.sun.net.httpserver.HttpsConfigurator
import com.sun.net.httpserver.HttpsParameters
import com.sun.net.httpserver.HttpsServer
import java.io.File
import java.net.InetSocketAddress
import java.nio.file.Files
import java.security.KeyStore
import java.security.SecureRandom
import java.security.cert.X509Certificate
import java.util.Collections
import java.util.concurrent.Executors
import javax.net.ssl.KeyManagerFactory
import javax.net.ssl.SSLContext
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue
import okhttp3.HttpUrl.Companion.toHttpUrl

/** 地址补全、文件夹一层一层挑取、换地址对比继承，以及真实本地 TLS 自签证书握手前拦截。 */
class DoorAndTrustTest : Bench() {
    @Test
    fun WebDAV常见种类地址补全与识别() {
        val cases = listOf(
            Triple("synology", "nas.example.com" to "", "https://nas.example.com:5006/"),
            Triple("synology", "192.168.1.2:5001" to "", "https://192.168.1.2:5006/"),
            Triple("synology", "http://192.168.1.2:5000" to "", "http://192.168.1.2:5005/"),
            Triple("synology", "http://192.168.1.2" to "", "http://192.168.1.2:5005/"),
            Triple("synology", "[fd00::2]" to "", "https://[fd00::2]:5006/"),
            Triple("jianguoyun", "随便" to "", "https://dav.jianguoyun.com/dav/"),
            Triple("nextcloud", "cloud.example.com" to "chen@a", "https://cloud.example.com/remote.php/dav/files/chen%40a/"),
            Triple("nextcloud", "https://example.com/nextcloud/index.php/apps/files" to "chen", "https://example.com/nextcloud/remote.php/dav/files/chen/"),
            Triple("markio", "docs.example.com" to "", "https://docs.example.com/dav/"),
            Triple("markio", "https://docs.example.com/desk" to "", "https://docs.example.com/dav/"),
            Triple("other", "nas.example.com/dav" to "", "https://nas.example.com/dav/"),
        )
        for ((id, input, want) in cases) {
            val kind = DavKind.all.first { it.id == id }
            val got = kind.address(" ${input.first} ", user = input.second)
            assertEquals(want, got)
            if (kind.fixed == null) {
                assertEquals(want, kind.address(got, user = input.second))
            }
        }
        val dsm = DavKind.all.first { it.id == "synology" }
        throws<Trouble> { dsm.address("mynas") }
        throws<Trouble> { dsm.address("https://mynas.quickconnect.to") }
    }

    @Test
    fun Git仓库地址识别() {
        val gh = GitHost.of("git@github.com:chen/notes.git")
        assertTrue(gh?.id == "github" && gh.name == "GitHub" && !gh.needsUser)
        val gitee = GitHost.of("gitee.com/chen/notes")
        assertTrue(gitee?.id == "gitee" && gitee.needsUser)
        val own = GitHost.of("https://git.example.com:3000/chen/notes.git")
        assertTrue(own?.id == "own" && own.name == "git.example.com" && own.tokenPage == null)
        assertNull(GitHost.of("随便写写"))
    }

    @Test
    fun WebDAV与S3与Git挑文件夹并新建() = test {
        for (kind in listOf(0, 1, 2)) {
            if (kind == 2 && System.getenv(FAKE).isNullOrEmpty()) continue
            val server: FakeServer = when (kind) {
                0 -> FakeDAV()
                1 -> FakeS3()
                else -> FakeGit()
            }
            val two = Rig(this@DoorAndTrustTest, server)
            two.put("工作/会议.md" to "一\n", "工作/旧/存.md" to "二\n", "茶/一.md" to "三\n")
            two.sync()
            two.sync()

            val top: Place.Origin = when (kind) {
                0 -> Place.Origin.WebDAV("${FakeDAV.ADDRESS}", "小陈")
                1 -> Place.Origin.S3("${FakeS3.ENDPOINT}", "cn-north-1", FakeS3.BUCKET, "笔记/a+b &", "AKIDEXAMPLE")
                else -> Place.Origin.Git((server as FakeGit).address, user = "chen")
            }
            val secret = when (kind) {
                0 -> "密码"
                1 -> "钥匙"
                else -> FakeGit.TOKEN
            }
            val home = scratch()
            val lib = FileLibrary(home.root, File(home.root, "f"), "书房", Secrets(), disks, server, Pace())
            closeLater { lib.close() }

            val topFolders = lib.folders(top, secret)
            assertEquals(listOf("工作", "茶"), topFolders.map { it.name })
            val work = topFolders.first { it.name == "工作" }
            assertEquals(listOf("旧"), lib.folders(work.origin, secret).map { it.name })

            val made = lib.makeFolder(" 新夹 ", work.origin, secret)
            assertEquals("新夹", made.name)
            val dupErr = throws<Trouble> { lib.makeFolder("旧", work.origin, secret) }
            assertEquals(Trouble.Code.Exists, dupErr.code)
        }
    }

    @Test
    fun 换了地址还是同一处接着算不丢改动() = test {
        val server = FakeDAV()
        for (at in 0 until 10) server.put(words(at * 10 until at * 10 + 5), "$at.md")
        val home = scratch()
        val lib = FileLibrary(home.root, File(home.root, "f"), "书房", Secrets(), disks, server, Pace())
        closeLater { lib.close() }
        val addr1 = Place.Origin.WebDAV("https://192.168.1.2/dav/笔记/", "小陈")
        val addr2 = Place.Origin.WebDAV("https://nas.example.net/dav/笔记/", "小陈")
        val place = lib.addRemote("家里", addr1, "密码").id
        lib.refresh(place)
        assertEquals(10, lib.docs().size)

        // 本地改了一篇还没同步出去，这时家里 NAS 换了域名
        val card0 = lib.docs().first { it.path == "0.md" }
        lib.save(card0.id, "换域名之前本地改的\n", lib.open(card0.id).version)

        val likeness = lib.likeness(place, addr2, "")
        assertTrue(likeness.isSame)
        assertEquals(10, likeness.found)
        assertEquals(10, likeness.equal)

        lib.reconnect(place, addr2, "", isSamePlace = likeness.isSame)
        server.forgetRequests()
        lib.refresh(place)
        assertEquals("换域名之前本地改的\n", server.all["0.md"])
        assertEquals(10, lib.docs().size)
        assertTrue(lib.binned().isEmpty())
        // 因为保留了原账本基线，未变动的 9 篇没有被重新下载一遍！
        val untouchedNames = (1..9).mapTo(HashSet()) { "$it.md" }
        val gets = server.requests.count { it.method == "GET" && it.url.pathSegments.lastOrNull() in untouchedNames }
        assertEquals(0, gets)
    }

    /** 用 openssl 现造 PKCS12 证书并在本机起真实 TLS `HttpsServer`，检验握手前拦截与零凭据泄露。 */
    private class GeneratedPaper(
        val sslContext: SSLContext,
        val cert: X509Certificate,
        val fingerprint: String,
        val keyPem: File,
    )

    private fun runOpenSSL(args: List<String>) {
        val proc = ProcessBuilder(listOf("/usr/bin/openssl") + args).redirectErrorStream(true).start()
        val out = proc.inputStream.bufferedReader().readText()
        val code = proc.waitFor()
        if (code != 0) throw Trouble(Trouble.Code.Other, "openssl ${args.joinToString(" ")}: $out")
    }

    private fun makeSelfSigned(
        keyFile: File? = null,
        name: String = "127.0.0.1",
        days: Int = 300,
        expired: Boolean = false,
    ): GeneratedPaper {
        val dir = scratch().root
        val key = keyFile ?: File(dir, "key.pem")
        if (keyFile == null) {
            runOpenSSL(listOf("ecparam", "-name", "prime256v1", "-genkey", "-noout", "-out", key.path))
        }
        val certPem = File(dir, "cert.pem")
        val cnf = File(dir, "openssl.cnf")
        val isIp = name.split('.').let { it.size == 4 && it.all { p -> p.isNotEmpty() && p.all(Char::isDigit) } }
        val san = if (isIp) "IP:$name" else "DNS:$name"
        cnf.writeText(
            """
            [req]
            distinguished_name = dn
            x509_extensions = v3_req
            prompt = no
            [dn]
            CN = $name
            [v3_req]
            subjectAltName = $san
            """.trimIndent(),
        )
        if (expired) {
            val caDir = File(dir, "demoCA").also { File(it, "newcerts").mkdirs() }
            File(caDir, "index.txt").writeBytes(ByteArray(0))
            File(caDir, "serial").writeText("01\n")
            val caCnf = File(dir, "ca.cnf")
            val csr = File(dir, "exp.csr")
            val caCert = File(dir, "ca.pem")
            caCnf.writeText(
                """
                [ca]
                default_ca = CA_default
                [CA_default]
                dir = ${caDir.path}
                new_certs_dir = ${caDir.path}/newcerts
                database = ${caDir.path}/index.txt
                serial = ${caDir.path}/serial
                default_md = sha256
                policy = policy_any
                x509_extensions = v3_req
                copy_extensions = copy
                [policy_any]
                commonName = optional
                [req]
                distinguished_name = dn
                req_extensions = v3_req
                prompt = no
                [dn]
                CN = $name
                [v3_req]
                subjectAltName = $san
                """.trimIndent(),
            )
            runOpenSSL(listOf("req", "-new", "-x509", "-key", key.path, "-out", caCert.path, "-days", "365", "-config", cnf.path, "-extensions", "v3_req"))
            runOpenSSL(listOf("req", "-new", "-key", key.path, "-out", csr.path, "-config", caCnf.path))
            runOpenSSL(
                listOf(
                    "ca", "-batch", "-config", caCnf.path, "-cert", caCert.path, "-keyfile", key.path,
                    "-in", csr.path, "-out", certPem.path,
                    "-startdate", "20200101000000Z", "-enddate", "20210101000000Z",
                ),
            )
        } else {
            runOpenSSL(listOf("req", "-new", "-x509", "-key", key.path, "-out", certPem.path, "-days", "$days", "-config", cnf.path, "-extensions", "v3_req"))
        }
        val p12 = File(dir, "id.p12")
        val pass = "markio-test".toCharArray()
        runOpenSSL(listOf("pkcs12", "-export", "-inkey", key.path, "-in", certPem.path, "-out", p12.path, "-passout", "pass:markio-test"))

        val ks = KeyStore.getInstance("PKCS12")
        p12.inputStream().use { ks.load(it, pass) }
        val alias = ks.aliases().nextElement()
        val cert = ks.getCertificate(alias) as X509Certificate
        val kmf = KeyManagerFactory.getInstance(KeyManagerFactory.getDefaultAlgorithm())
        kmf.init(ks, pass)
        val ctx = SSLContext.getInstance("TLS")
        ctx.init(kmf.keyManagers, null, SecureRandom())
        val fp = Digest.sha256(cert.encoded).joinToString(":") { "%02X".format(it.toInt() and 0xff) }
        return GeneratedPaper(ctx, cert, fp, key)
    }

    private class CliffServer(initial: GeneratedPaper, private val dav: FakeDAV) : AutoCloseable {
        @Volatile var paper: GeneratedPaper = initial
        val receivedAuth: MutableList<String> = Collections.synchronizedList(ArrayList())
        private val exec = Executors.newCachedThreadPool()
        private val server: HttpsServer = HttpsServer.create(InetSocketAddress("127.0.0.1", 0), 0)

        val port: Int get() = server.address.port

        init {
            server.httpsConfigurator = object : HttpsConfigurator(initial.sslContext) {
                override fun configure(params: HttpsParameters) {
                    val engine = paper.sslContext.createSSLEngine()
                    params.needClientAuth = false
                    params.cipherSuites = engine.enabledCipherSuites
                    params.protocols = engine.enabledProtocols
                    params.setSSLParameters(paper.sslContext.defaultSSLParameters)
                }
            }
            // 用动态 SSLContext 包装底层服务端还不够：HttpsServer 内部持创建时的 SSLContext，因此换证书时可换端口或动态 KeyManager！
            server.executor = exec
            server.createContext("/") { exchange ->
                try {
                    exchange.requestHeaders.getFirst("Authorization")?.let { receivedAuth.add(it) }
                    val method = exchange.requestMethod
                    val rawUri = exchange.requestURI.toString()
                    val url = "https://127.0.0.1:$port$rawUri".toHttpUrl()
                    val headers = HashMap<String, String>()
                    for ((k, vals) in exchange.requestHeaders) {
                        if (vals.isNotEmpty()) headers[k] = vals.joinToString(", ")
                    }
                    val body = exchange.requestBody.readBytes()
                    val reply = kotlinx.coroutines.runBlocking {
                        dav.send(HttpRequest(method, url, headers, body.takeIf { it.isNotEmpty() }))
                    }
                    for ((k, v) in reply.headers) {
                        if (!k.equals("content-length", ignoreCase = true)) {
                            exchange.responseHeaders.set(k, v)
                        }
                    }
                    if (reply.body.isEmpty()) {
                        exchange.sendResponseHeaders(reply.status, -1)
                    } else {
                        exchange.sendResponseHeaders(reply.status, reply.body.size.toLong())
                        exchange.responseBody.use { it.write(reply.body) }
                    }
                } finally {
                    exchange.close()
                }
            }
            server.start()
        }

        override fun close() {
            server.stop(0)
            exec.shutdownNow()
        }
    }

    /** 支持在同一个端口实时切换服务端证书的动态 X509ExtendedKeyManager！ */
    private class DynamicCliffServer(initial: GeneratedPaper, private val dav: FakeDAV) : AutoCloseable {
        @Volatile private var currentKeyManager = keyManagerOf(initial)
        val receivedAuth: MutableList<String> = Collections.synchronizedList(ArrayList())
        private val exec = Executors.newCachedThreadPool()
        private val server: HttpsServer

        val port: Int get() = server.address.port

        fun switchPaper(next: GeneratedPaper) {
            currentKeyManager = keyManagerOf(next)
        }

        init {
            val delegatingKm = object : javax.net.ssl.X509ExtendedKeyManager() {
                override fun getClientAliases(keyType: String?, issuers: Array<out java.security.Principal>?) = currentKeyManager.getClientAliases(keyType, issuers)
                override fun chooseClientAlias(keyType: Array<out String>?, issuers: Array<out java.security.Principal>?, socket: java.net.Socket?) = currentKeyManager.chooseClientAlias(keyType, issuers, socket)
                override fun getServerAliases(keyType: String?, issuers: Array<out java.security.Principal>?) = currentKeyManager.getServerAliases(keyType, issuers)
                override fun chooseServerAlias(keyType: String?, issuers: Array<out java.security.Principal>?, socket: java.net.Socket?) = currentKeyManager.chooseServerAlias(keyType, issuers, socket)
                override fun getCertificateChain(alias: String?) = currentKeyManager.getCertificateChain(alias)
                override fun getPrivateKey(alias: String?) = currentKeyManager.getPrivateKey(alias)
                override fun chooseEngineClientAlias(keyType: Array<out String>?, issuers: Array<out java.security.Principal>?, engine: javax.net.ssl.SSLEngine?) = currentKeyManager.chooseEngineClientAlias(keyType, issuers, engine)
                override fun chooseEngineServerAlias(keyType: String?, issuers: Array<out java.security.Principal>?, engine: javax.net.ssl.SSLEngine?) = currentKeyManager.chooseEngineServerAlias(keyType, issuers, engine)
            }
            val ctx = SSLContext.getInstance("TLS")
            ctx.init(arrayOf(delegatingKm), null, SecureRandom())
            server = HttpsServer.create(InetSocketAddress("127.0.0.1", 0), 0)
            server.httpsConfigurator = HttpsConfigurator(ctx)
            server.executor = exec
            server.createContext("/") { exchange ->
                try {
                    exchange.requestHeaders.getFirst("Authorization")?.let { receivedAuth.add(it) }
                    val method = exchange.requestMethod
                    val rawUri = exchange.requestURI.toString()
                    val url = "https://127.0.0.1:$port$rawUri".toHttpUrl()
                    val headers = HashMap<String, String>()
                    for ((k, vals) in exchange.requestHeaders) {
                        if (vals.isNotEmpty()) headers[k] = vals.joinToString(", ")
                    }
                    val body = exchange.requestBody.readBytes()
                    val reply = kotlinx.coroutines.runBlocking {
                        dav.send(HttpRequest(method, url, headers, body.takeIf { it.isNotEmpty() }))
                    }
                    for ((k, v) in reply.headers) {
                        if (!k.equals("content-length", ignoreCase = true)) {
                            exchange.responseHeaders.set(k, v)
                        }
                    }
                    if (reply.body.isEmpty()) {
                        exchange.sendResponseHeaders(reply.status, -1)
                    } else {
                        exchange.sendResponseHeaders(reply.status, reply.body.size.toLong())
                        exchange.responseBody.use { it.write(reply.body) }
                    }
                } finally {
                    exchange.close()
                }
            }
            server.start()
        }

        override fun close() {
            server.stop(0)
            exec.shutdownNow()
        }

        companion object {
            private fun keyManagerOf(paper: GeneratedPaper): javax.net.ssl.X509ExtendedKeyManager {
                val dir = Files.createTempDirectory("km-").toFile()
                try {
                    val p12 = File(dir, "k.p12")
                    val pem = File(dir, "c.pem")
                    pem.writeText("-----BEGIN CERTIFICATE-----\n${java.util.Base64.getMimeEncoder(64, "\n".toByteArray()).encodeToString(paper.cert.encoded)}\n-----END CERTIFICATE-----\n")
                    val proc = ProcessBuilder("/usr/bin/openssl", "pkcs12", "-export", "-inkey", paper.keyPem.path, "-in", pem.path, "-out", p12.path, "-passout", "pass:km").start()
                    check(proc.waitFor() == 0)
                    val ks = KeyStore.getInstance("PKCS12")
                    p12.inputStream().use { ks.load(it, "km".toCharArray()) }
                    val kmf = KeyManagerFactory.getInstance(KeyManagerFactory.getDefaultAlgorithm())
                    kmf.init(ks, "km".toCharArray())
                    return kmf.keyManagers.filterIsInstance<javax.net.ssl.X509ExtendedKeyManager>().first()
                } finally {
                    dir.deleteRecursively()
                }
            }
        }
    }

    @Test
    fun 自签证书握手前拦下且续期放行换钥再问并禁止公共云放行() = test {
        if (!File("/usr/bin/openssl").canExecute()) return@test
        val dav = FakeDAV()
        dav.put("家里的笔记\n", "一.md")
        val p1 = makeSelfSigned(name = "127.0.0.1", days = 300)
        val cliff = DynamicCliffServer(p1, dav)
        closeLater { cliff.close() }

        val home = scratch()
        val secrets = Secrets()
        val lib = FileLibrary(home.root, File(home.root, "f"), "书房", secrets, disks, mayReachLocal = { true })
        closeLater { lib.close() }

        val origin = Place.Origin.WebDAV("https://127.0.0.1:${cliff.port}/dav/%E7%AC%94%E8%AE%B0/", "小陈")
        val pass = "密码"

        // 1. 初次连接未知自签证书：TLS 握手阶段直接掐断，返回 Untrusted + 证书指纹，且绝没有发出任何 Authorization 头！
        val firstErr = throws<Trouble> { lib.addRemote("家里NAS", origin, pass) }
        assertEquals(Trouble.Code.Untrusted, firstErr.code)
        val q1 = assertNotNull(firstErr.certificate)
        assertEquals("127.0.0.1", q1.host)
        assertEquals(cliff.port, q1.port)
        assertEquals(p1.fingerprint, q1.certificate.fingerprint)
        assertTrue("自签名的证书" in q1.reasons)
        assertTrue(cliff.receivedAuth.isEmpty(), "不可信证书握手断开前绝不能发送账号密码")

        // 2. 人核对指纹点“就认这一张”：成功连接并持久化到 certificates.json
        lib.trust(q1.certificate, q1.host, q1.port)
        val place = lib.addRemote("家里NAS", origin, pass).id
        lib.refresh(place)
        assertEquals(listOf("一.md"), lib.docs().map { it.path })
        assertEquals(p1.fingerprint, lib.trustedCertificate(place)?.fingerprint)
        assertTrue(cliff.receivedAuth.isNotEmpty())

        // 3. 同公钥（SPKI）续期换新证书：自动放行并把存着的指纹更新为新证书！
        val p1Renewed = makeSelfSigned(keyFile = p1.keyPem, name = "127.0.0.1", days = 365)
        assertTrue(p1Renewed.fingerprint != p1.fingerprint)
        cliff.switchPaper(p1Renewed)
        // 清掉旧连接池以强制重新走 TLS 握手
        val lib2 = FileLibrary(home.root, File(home.root, "f"), "书房", secrets, disks, mayReachLocal = { true })
        closeLater { lib2.close() }
        dav.put("续期后写的\n", "二.md")
        lib2.refresh(place)
        assertEquals(listOf("一.md", "二.md"), lib2.docs().map { it.path }.sorted())
        assertEquals(p1Renewed.fingerprint, lib2.trustedCertificate(place)?.fingerprint)

        // 4. 服务器换了另一把私钥：必须拦下，并同时给出新旧两张指纹对比，且绝不泄露密码！
        val p2NewKey = makeSelfSigned(name = "127.0.0.1", days = 300)
        cliff.switchPaper(p2NewKey)
        cliff.receivedAuth.clear()
        val lib3 = FileLibrary(home.root, File(home.root, "f"), "书房", secrets, disks, mayReachLocal = { true })
        closeLater { lib3.close() }
        val keyChangeErr = throws<Trouble> { lib3.refresh(place) }
        assertEquals(Trouble.Code.Untrusted, keyChangeErr.code)
        val q2 = assertNotNull(keyChangeErr.certificate)
        assertEquals(p2NewKey.fingerprint, q2.certificate.fingerprint)
        assertEquals(p1Renewed.fingerprint, q2.previous?.fingerprint)
        assertTrue("服务器的公钥换了" in q2.reasons)
        assertTrue(cliff.receivedAuth.isEmpty(), "公钥变更拦下时绝不能发送账号密码")
        val st = lib3.status(place)
        assertEquals(p2NewKey.fingerprint, st.certificate?.certificate?.fingerprint)
        assertTrue(st.needsYou())

        // 5. 过期证书与主机名不符的提示语准确
        val pExpired = makeSelfSigned(name = "127.0.0.1", expired = true)
        val cliffExp = CliffServer(pExpired, dav)
        closeLater { cliffExp.close() }
        val expOrigin = Place.Origin.WebDAV("https://127.0.0.1:${cliffExp.port}/dav/%E7%AC%94%E8%AE%B0/", "小陈")
        val expErr = throws<Trouble> { lib3.addRemote("过期", expOrigin, pass) }
        assertTrue(expErr.certificate?.reasons?.contains("已经过期了") == true)

        val pWrongHost = makeSelfSigned(name = "other.example.net", days = 300)
        val cliffWrong = CliffServer(pWrongHost, dav)
        closeLater { cliffWrong.close() }
        val wrongOrigin = Place.Origin.WebDAV("https://127.0.0.1:${cliffWrong.port}/dav/%E7%AC%94%E8%AE%B0/", "小陈")
        val wrongErr = throws<Trouble> { lib3.addRemote("错名", wrongOrigin, pass) }
        assertTrue(wrongErr.certificate?.reasons?.contains("不是写给这个主机名的") == true)

        // 6. 公共云与固定大平台绝不允许自签证书，plain 通道也绝不认自签证书
        assertFalse(Vouched.mayAsk(Place.Origin.OneDrive()))
        assertFalse(Vouched.mayAsk(Place.Origin.Dropbox()))
        for (h in listOf("https://github.com/a/b", "git@github.com:a/b.git", "https://gitlab.com/a/b", "https://gitee.com/a/b")) {
            assertFalse(Vouched.mayAsk(Place.Origin.Git(h)))
        }
        assertTrue(Vouched.mayAsk(Place.Origin.Git("https://git.example.com/a/b")))

        val wires = Wires(only = null, vouched = Vouched(home.root))
        closeLater { wires.close() }
        val plainErr = throws<Trouble> {
            wires.plain.send(HttpRequest("GET", "https://127.0.0.1:${cliff.port}/".toHttpUrl(), mapOf("Authorization" to "Bearer secret")))
        }
        assertEquals(Trouble.Code.BadServer, plainErr.code)
        assertNull(plainErr.certificate)
    }
}
