package com.welape.markio.library

import com.welape.markio.library.signin.Tokens
import java.io.ByteArrayInputStream
import java.io.ByteArrayOutputStream
import java.io.File
import java.net.Socket
import java.net.URI
import java.nio.file.Files
import java.nio.file.StandardCopyOption
import java.security.KeyFactory
import java.security.KeyPairGenerator
import java.security.Principal
import java.security.PrivateKey
import java.security.SecureRandom
import java.security.Signature
import java.security.cert.CertificateException
import java.security.cert.CertificateFactory
import java.security.cert.X509Certificate
import java.security.spec.ECGenParameterSpec
import java.security.spec.PKCS8EncodedKeySpec
import java.time.Instant
import java.util.Locale
import javax.net.ssl.HostnameVerifier
import javax.net.ssl.SSLContext
import javax.net.ssl.SSLEngine
import javax.net.ssl.SSLSocketFactory
import javax.net.ssl.X509ExtendedKeyManager
import javax.net.ssl.X509TrustManager
import okhttp3.HttpUrl.Companion.toHttpUrlOrNull

/** 双向 TLS 六位数字短认证码（先承诺、后亮牌）与指纹计算。 */
object PeerSAS {
    /** 客户端先承诺：`SHA256("pair-v1" || spkiB || spkiA || Nb)`（小写十六进制）。 */
    fun commit(clientSpki: ByteArray, serverSpki: ByteArray, clientNonce: ByteArray): String {
        val out = ByteArrayOutputStream(7 + clientSpki.size + serverSpki.size + clientNonce.size)
        out.write("pair-v1".toByteArray(Charsets.UTF_8))
        out.write(clientSpki)
        out.write(serverSpki)
        out.write(clientNonce)
        return Digest.hex(Digest.sha256(out.toByteArray()))
    }

    /** 两边算同一个六位数字：`uint64_be(SHA256("pair-v1-code" || spkiA || spkiB || Na || Nb)[0..<8]) mod 1_000_000`。 */
    fun code(serverSpki: ByteArray, clientSpki: ByteArray, serverNonce: ByteArray, clientNonce: ByteArray): String {
        val out = ByteArrayOutputStream(12 + serverSpki.size + clientSpki.size + serverNonce.size + clientNonce.size)
        out.write("pair-v1-code".toByteArray(Charsets.UTF_8))
        out.write(serverSpki)
        out.write(clientSpki)
        out.write(serverNonce)
        out.write(clientNonce)
        val hash = Digest.sha256(out.toByteArray())
        var value = 0uL
        for (i in 0 until 8) {
            value = (value shl 8) or (hash[i].toULong() and 0xffuL)
        }
        return "%06d".format(Locale.ROOT, (value % 1_000_000uL).toLong())
    }

    /** 公钥 SPKI 的 SHA-256（64 位小写十六进制）。 */
    fun spkiFingerprint(spki: ByteArray): String = Digest.hex(Digest.sha256(spki))

    /** 给人看的分组六位码，如 `042 819`。 */
    fun grouped(code: String): String =
        if (code.length == 6) "${code.substring(0, 3)} ${code.substring(3)}" else code

    /** 常量时间比对两串十六进制承诺，避免按字节早退。 */
    fun constantTimeEquals(a: String, b: String): Boolean {
        val ab = a.lowercase(Locale.ROOT).toByteArray(Charsets.UTF_8)
        val bb = b.lowercase(Locale.ROOT).toByteArray(Charsets.UTF_8)
        if (ab.size != bb.size || ab.isEmpty()) return false
        var diff = 0
        for (i in ab.indices) diff = diff or (ab[i].toInt() xor bb[i].toInt())
        return diff == 0
    }

    fun randomNonce(): ByteArray = ByteArray(32).also(SecureRandom()::nextBytes)

    fun hex(bytes: ByteArray): String = Digest.hex(bytes)

    fun fromHex(text: String): ByteArray? {
        val clean = text.trim()
        if (clean.length % 2 != 0) return null
        val out = ByteArray(clean.length / 2)
        fun nibble(c: Char): Int = when (c) {
            in '0'..'9' -> c - '0'
            in 'a'..'f' -> c - 'a' + 10
            in 'A'..'F' -> c - 'A' + 10
            else -> -1
        }
        for (i in out.indices) {
            val hi = nibble(clean[i * 2])
            val lo = nibble(clean[i * 2 + 1])
            if (hi < 0 || lo < 0) return null
            out[i] = ((hi shl 4) or lo).toByte()
        }
        return out
    }
}

/** 扫码或粘链接连接：`com.welape.markio://connect?kind=…`。 */
sealed interface ConnectLink {
    val urlString: String

    data class Peer(val host: String, val spki: String, val ticket: String = "") : ConnectLink {
        override val urlString: String
            get() {
                val fields = ArrayList<Pair<String, String>>(4)
                fields += "kind" to "peer"
                fields += "host" to host
                fields += "spki" to spki.lowercase(Locale.ROOT)
                if (ticket.isNotEmpty()) fields += "ticket" to ticket
                return "$SCHEME://connect?${Tokens.form(*fields.toTypedArray())}"
            }
    }

    data class WebDAV(val address: String, val user: String = "") : ConnectLink {
        override val urlString: String
            get() {
                val fields = ArrayList<Pair<String, String>>(3)
                fields += "kind" to "webdav"
                fields += "url" to address
                if (user.isNotEmpty()) fields += "user" to user
                return "$SCHEME://connect?${Tokens.form(*fields.toTypedArray())}"
            }
    }

    companion object {
        const val SCHEME = "com.welape.markio"

        fun parse(raw: String): ConnectLink? {
            val trimmed = raw.trim()
            val uri = try {
                URI(trimmed)
            } catch (_: Exception) {
                return null
            }
            if (!SCHEME.equals(uri.scheme, ignoreCase = true)) return null
            if (!"connect".equals(uri.authority, ignoreCase = true)) return null
            if (!uri.path.isNullOrEmpty()) return null
            val rawQuery = uri.rawQuery ?: return null
            val map = LinkedHashMap<String, String>()
            for (part in rawQuery.split('&')) {
                val eq = part.indexOf('=')
                if (eq <= 0) continue
                val key = decodedPlace(part.substring(0, eq)) ?: return null
                val value = decodedPlace(part.substring(eq + 1)) ?: return null
                map[key] = value
            }
            return when (map["kind"]) {
                "peer" -> {
                    val host = map["host"]?.trim() ?: return null
                    if (!isValidHostPort(host)) return null
                    val spki = map["spki"]?.trim()?.lowercase(Locale.ROOT) ?: return null
                    if (spki.length != 64 || PeerSAS.fromHex(spki)?.size != 32) return null
                    Peer(host = host, spki = spki, ticket = map["ticket"].orEmpty())
                }
                "webdav" -> {
                    val addr = map["url"]?.trim() ?: return null
                    val parsed = addr.toHttpUrlOrNull() ?: return null
                    if (parsed.scheme != "http" && parsed.scheme != "https") return null
                    if (parsed.host.isEmpty() || parsed.encodedUsername.isNotEmpty() || parsed.encodedPassword.isNotEmpty()) return null
                    val addrUri = runCatching { URI(addr) }.getOrNull() ?: return null
                    if (addrUri.rawUserInfo != null) return null
                    WebDAV(address = addr, user = map["user"].orEmpty())
                }
                else -> null
            }
        }

        fun isValidHostPort(text: String): Boolean {
            if (text.isEmpty() || '/' in text || '?' in text || '#' in text || '@' in text || ' ' in text) return false
            val portPart = if (text.startsWith("[")) {
                val close = text.indexOf(']')
                if (close <= 1 || close + 2 > text.length || text[close + 1] != ':') return false
                text.substring(close + 2)
            } else {
                val firstColon = text.indexOf(':')
                val lastColon = text.lastIndexOf(':')
                if (firstColon <= 0 || firstColon != lastColon || lastColon + 1 >= text.length) return false
                text.substring(lastColon + 1)
            }
            val portNum = portPart.toIntOrNull() ?: return false
            if (portNum !in 1..65535) return false
            val parsed = "https://$text".toHttpUrlOrNull() ?: return false
            return parsed.host.isNotEmpty() && parsed.port == portNum && parsed.encodedPath == "/" && parsed.query == null
        }
    }
}

/** 已经和这处正本配对过的另一台设备。 */
data class PairedPeer(
    val spki: String,
    val name: String,
    val added: Instant = Instant.now(),
)

/** 正本端当前状态：监听端口、局域网地址、配对窗口、六位码、冷却剩余秒数与已配对设备。 */
data class PeerHostSnapshot(
    val isRunning: Boolean = false,
    val port: Int = 0,
    val addresses: List<String> = emptyList(),
    val spki: String = "",
    val isAcceptingPairing: Boolean = false,
    val qrLink: String? = null,
    val pendingSession: String? = null,
    val pendingCode: String? = null,
    val pendingPeerName: String? = null,
    val hostApproved: Boolean = false,
    val cooldownSeconds: Int = 0,
    val peers: List<PairedPeer> = emptyList(),
)

/** 连向正本端发起配对时拿到的握手凭据：屏幕展示 [code]，人点“两边数字一样”后调 [Library.confirmPeerPairing]。 */
data class PeerPairingSession(
    val host: String,
    val session: String,
    val code: String,
    val serverSpki: String,
    val remoteDevice: String,
    val remotePlace: String,
)

/** 这台设备自己的 ECDSA P-256 密钥与自签名 X.509v3 证书，和苹果/Windows 生成一模一样的 91 字节 SPKI。 */
internal class DeviceIdentity private constructor(
    val privateKey: PrivateKey,
    val certificate: X509Certificate,
    val certificateDer: ByteArray,
    val spki: ByteArray,
) {
    val spkiHex: String = PeerSAS.spkiFingerprint(spki)

    private val keyManager = object : X509ExtendedKeyManager() {
        private val alias = "markio-device"
        override fun getClientAliases(keyType: String?, issuers: Array<out Principal>?): Array<String> = arrayOf(alias)
        override fun chooseClientAlias(keyType: Array<out String>?, issuers: Array<out Principal>?, socket: Socket?): String = alias
        override fun chooseEngineClientAlias(keyType: Array<out String>?, issuers: Array<out Principal>?, engine: SSLEngine?): String = alias
        override fun getServerAliases(keyType: String?, issuers: Array<out Principal>?): Array<String> = arrayOf(alias)
        override fun chooseServerAlias(keyType: String?, issuers: Array<out Principal>?, socket: Socket?): String = alias
        override fun chooseEngineServerAlias(keyType: String?, issuers: Array<out Principal>?, engine: SSLEngine?): String = alias
        override fun getCertificateChain(alias: String?): Array<X509Certificate> = arrayOf(certificate)
        override fun getPrivateKey(alias: String?): PrivateKey = privateKey
    }

    /** 给客户端连正本设备用的双向 TLS 配置：递上本机证书，并按公钥 SPKI 指纹核对（或握手探针记录）对面证书。 */
    fun clientTls(
        pinnedServerSpki: String? = null,
        serverSpkiRecorder: ((ByteArray) -> Unit)? = null,
    ): Triple<SSLSocketFactory, X509TrustManager, HostnameVerifier> {
        val trustManager = object : X509TrustManager {
            override fun checkClientTrusted(chain: Array<out X509Certificate>?, authType: String?) =
                throw CertificateException("不作服务端用")

            override fun getAcceptedIssuers(): Array<X509Certificate> = emptyArray()

            override fun checkServerTrusted(chain: Array<out X509Certificate>?, authType: String?) {
                if (chain.isNullOrEmpty()) throw CertificateException("对面没有给设备证书")
                val spkiBytes = chain[0].publicKey.encoded
                if (spkiBytes == null || spkiBytes.isEmpty()) throw CertificateException("读不出对面设备的公钥")
                if (pinnedServerSpki != null) {
                    val actual = PeerSAS.spkiFingerprint(spkiBytes)
                    if (!PeerSAS.constantTimeEquals(actual, pinnedServerSpki)) {
                        throw CertificateException("对面设备的公钥指纹不匹配")
                    }
                    return
                }
                if (serverSpkiRecorder != null) {
                    serverSpkiRecorder(spkiBytes)
                    return
                }
                throw CertificateException("没有锁定对面设备的公钥")
            }
        }
        val ssl = SSLContext.getInstance("TLS")
        ssl.init(arrayOf(keyManager), arrayOf(trustManager), SecureRandom())
        val verifier = HostnameVerifier { _, session ->
            val cert = runCatching { session.peerCertificates.firstOrNull() as? X509Certificate }.getOrNull() ?: return@HostnameVerifier false
            val spkiBytes = cert.publicKey?.encoded ?: return@HostnameVerifier false
            when {
                pinnedServerSpki != null -> PeerSAS.constantTimeEquals(PeerSAS.spkiFingerprint(spkiBytes), pinnedServerSpki)
                serverSpkiRecorder != null -> spkiBytes.isNotEmpty()
                else -> false
            }
        }
        return Triple(ssl.socketFactory, trustManager, verifier)
    }

    /** 给正本端 HTTPS 服务用的双向 TLS 上下文：要求所有连上来的客户端出示自己的设备证书。 */
    fun serverSslContext(): SSLContext {
        val acceptClientCert = object : X509TrustManager {
            override fun checkClientTrusted(chain: Array<out X509Certificate>?, authType: String?) {
                if (chain.isNullOrEmpty()) throw CertificateException("缺少客户端设备证书")
                val leaf = chain[0]
                val encodedKey = leaf.publicKey?.encoded
                if (encodedKey == null || encodedKey.isEmpty()) throw CertificateException("客户端公钥无效")
            }

            override fun checkServerTrusted(chain: Array<out X509Certificate>?, authType: String?) =
                throw CertificateException("不作客户端用")

            override fun getAcceptedIssuers(): Array<X509Certificate> = emptyArray()
        }
        return SSLContext.getInstance("TLS").apply {
            init(arrayOf(keyManager), arrayOf(acceptClientCert), SecureRandom())
        }
    }

    companion object {
        fun loadOrCreate(home: File): DeviceIdentity {
            val dir = File(home, "peer")
            val keyFile = File(dir, "device-pkcs8.der")
            val certFile = File(dir, "device-cert.der")
            if (keyFile.isFile && certFile.isFile) {
                runCatching { restore(keyFile.readBytes(), certFile.readBytes()) }.getOrNull()?.let { return it }
            }
            val created = generate()
            dir.mkdirs()
            val pkcs8 = created.privateKey.encoded ?: throw Trouble(Trouble.Code.Other, "导出设备私钥失败")
            writeAtomic(keyFile, pkcs8)
            writeAtomic(certFile, created.certificateDer)
            return created
        }

        fun generate(commonName: String = "Markio Device"): DeviceIdentity {
            val kpg = KeyPairGenerator.getInstance("EC")
            kpg.initialize(ECGenParameterSpec("secp256r1"), SecureRandom())
            val pair = kpg.generateKeyPair()
            val spkiBytes = pair.public.encoded
            if (spkiBytes == null || spkiBytes.size != 91) {
                throw Trouble(Trouble.Code.Other, "设备公钥格式异常")
            }
            val alg = der(0x30, byteArrayOf(0x06, 0x08, 0x2A, 0x86.toByte(), 0x48, 0xCE.toByte(), 0x3D, 0x04, 0x03, 0x02))
            val dn = der(
                0x30,
                der(
                    0x31,
                    der(
                        0x30,
                        byteArrayOf(0x06, 0x03, 0x55, 0x04, 0x03) + der(0x0C, commonName.toByteArray(Charsets.UTF_8)),
                    ),
                ),
            )
            val validity = der(
                0x30,
                der(0x17, "250101000000Z".toByteArray(Charsets.US_ASCII)) + der(0x17, "361231235959Z".toByteArray(Charsets.US_ASCII)),
            )
            val serial = PeerSAS.randomNonce().copyOfRange(0, 16)
            serial[0] = (serial[0].toInt() and 0x7F).toByte()
            if (serial[0].toInt() == 0) serial[0] = 0x01
            val bc = der(0x30, byteArrayOf(0x06, 0x03, 0x55, 0x1D, 0x13, 0x04, 0x02, 0x30, 0x00))
            val ku = der(
                0x30,
                byteArrayOf(0x06, 0x03, 0x55, 0x1D, 0x0F, 0x01, 0x01, 0xFF.toByte(), 0x04, 0x04, 0x03, 0x02, 0x07, 0x80.toByte()),
            )
            val eku = der(
                0x30,
                byteArrayOf(
                    0x06, 0x03, 0x55, 0x1D, 0x25, 0x04, 0x16, 0x30, 0x14,
                    0x06, 0x08, 0x2B, 0x06, 0x01, 0x05, 0x05, 0x07, 0x03, 0x01,
                    0x06, 0x08, 0x2B, 0x06, 0x01, 0x05, 0x05, 0x07, 0x03, 0x02,
                ),
            )
            val exts = der(0xA3, der(0x30, bc + ku + eku))
            val tbs = der(
                0x30,
                der(0xA0, byteArrayOf(0x02, 0x01, 0x02)) + der(0x02, serial) + alg + dn + validity + dn + spkiBytes + exts,
            )
            val sig = Signature.getInstance("SHA256withECDSA").apply {
                initSign(pair.private)
                update(tbs)
            }.sign()
            val certDer = der(0x30, tbs + alg + der(0x03, byteArrayOf(0x00) + sig))
            val cert = CertificateFactory.getInstance("X.509")
                .generateCertificate(ByteArrayInputStream(certDer)) as X509Certificate
            return DeviceIdentity(pair.private, cert, certDer, spkiBytes)
        }

        private fun restore(pkcs8: ByteArray, certDer: ByteArray): DeviceIdentity {
            val priv = KeyFactory.getInstance("EC").generatePrivate(PKCS8EncodedKeySpec(pkcs8))
            val cert = CertificateFactory.getInstance("X.509")
                .generateCertificate(ByteArrayInputStream(certDer)) as X509Certificate
            val spki = cert.publicKey.encoded
            require(spki != null && spki.size == 91) { "invalid SPKI length" }
            return DeviceIdentity(priv, cert, certDer, spki)
        }

        private fun writeAtomic(target: File, bytes: ByteArray) {
            val tmp = File(target.parentFile, "${target.name}.tmp")
            tmp.writeBytes(bytes)
            Files.move(tmp.toPath(), target.toPath(), StandardCopyOption.REPLACE_EXISTING)
        }

        private fun der(tag: Int, body: ByteArray): ByteArray {
            val n = body.size
            val head = when {
                n < 128 -> byteArrayOf(tag.toByte(), n.toByte())
                n < 256 -> byteArrayOf(tag.toByte(), 0x81.toByte(), n.toByte())
                else -> byteArrayOf(tag.toByte(), 0x82.toByte(), ((n ushr 8) and 0xff).toByte(), (n and 0xff).toByte())
            }
            return head + body
        }
    }
}
