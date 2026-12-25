package com.welape.markio.library

import com.welape.markio.library.git.GitAddress
import java.io.File
import java.net.InetAddress
import java.nio.file.Files
import java.nio.file.StandardCopyOption
import java.security.KeyStore
import java.security.SecureRandom
import java.security.cert.CertificateException
import java.security.cert.X509Certificate
import java.time.Instant
import java.util.Locale
import java.util.concurrent.locks.ReentrantLock
import javax.naming.ldap.LdapName
import javax.net.ssl.HostnameVerifier
import javax.net.ssl.SSLContext
import javax.net.ssl.SSLSession
import javax.net.ssl.SSLSocketFactory
import javax.net.ssl.TrustManagerFactory
import javax.net.ssl.X509TrustManager
import kotlin.concurrent.withLock
import okhttp3.HttpUrl.Companion.toHttpUrlOrNull

/** 服务器递过来的一张证书。给人核对用的几项，和认续期用的公钥散列。 */
data class ServerCertificate(
    /** 整张证书的 SHA-256，两位一节冒号隔开。 */
    val fingerprint: String,
    val from: Instant,
    val until: Instant,
    val name: String,
    /** 写明了给哪些主机和 IP 用的。 */
    val hosts: List<String>,
    /** 公钥（SubjectPublicKeyInfo）的 SHA-256。续期没换钥匙时它不变。 */
    val key: String = "",
) {
    internal fun toMap(): Map<String, Any?> = linkedMapOf(
        "fingerprint" to fingerprint,
        "from" to from.epochSecond,
        "until" to until.epochSecond,
        "name" to name,
        "hosts" to hosts,
        "key" to key,
    )

    companion object {
        internal fun fromMap(map: Map<*, *>): ServerCertificate? {
            val fp = map["fingerprint"] as? String ?: return null
            val fromSec = (map["from"] as? Number)?.toLong() ?: return null
            val untilSec = (map["until"] as? Number)?.toLong() ?: return null
            val name = (map["name"] as? String).orEmpty()
            val hosts = (map["hosts"] as? List<*>)?.mapNotNull { it as? String }.orEmpty()
            val key = (map["key"] as? String).orEmpty()
            return ServerCertificate(fp, Instant.ofEpochSecond(fromSec), Instant.ofEpochSecond(untilSec), name, hosts, key)
        }

        internal fun of(cert: X509Certificate): Pair<ServerCertificate, Boolean> {
            val fp = Digest.sha256(cert.encoded).joinToString(":") { "%02X".format(it.toInt() and 0xff) }
            val spkiKey = runCatching { Digest.hex(Digest.sha256(cert.publicKey.encoded)).uppercase(Locale.ROOT) }.getOrDefault("")
            val cn = extractCN(cert.subjectX500Principal.name)
            val hosts = extractHosts(cert)
            val isSelfSigned = cert.subjectX500Principal == cert.issuerX500Principal &&
                runCatching { cert.verify(cert.publicKey) }.isSuccess
            return ServerCertificate(
                fingerprint = fp,
                from = cert.notBefore.toInstant(),
                until = cert.notAfter.toInstant(),
                name = cn.ifEmpty { hosts.firstOrNull().orEmpty() },
                hosts = hosts,
                key = spkiKey,
            ) to isSelfSigned
        }

        private fun extractCN(dn: String): String = runCatching {
            LdapName(dn).rdns.lastOrNull { it.type.equals("CN", ignoreCase = true) }?.value?.toString().orEmpty()
        }.getOrDefault("")

        private fun extractHosts(cert: X509Certificate): List<String> {
            val out = ArrayList<String>()
            val sans = runCatching { cert.subjectAlternativeNames }.getOrNull() ?: return out
            for (entry in sans) {
                val type = entry.getOrNull(0) as? Int ?: continue
                val raw = entry.getOrNull(1) ?: continue
                when (type) {
                    2 -> (raw as? String)?.takeIf { it.isNotEmpty() }?.let(out::add)
                    7 -> when (raw) {
                        is String -> normalizeIp(raw)?.let(out::add) ?: out.add(raw)
                        is ByteArray -> runCatching { InetAddress.getByAddress(raw).hostAddress }.getOrNull()?.let(out::add)
                    }
                }
            }
            return out.distinct()
        }

        internal fun normalizeIp(text: String): String? {
            val clean = text.trim('[', ']')
            if (clean.isEmpty()) return null
            val looksIp = ':' in clean || clean.split('.').let { it.size == 4 && it.all { part -> part.isNotEmpty() && part.all(Char::isDigit) } }
            if (!looksIp) return null
            return runCatching { InetAddress.getByName(clean).hostAddress }.getOrNull()
        }
    }
}

/** 系统不信对面的证书，连接已经断开，账号密码都没有发出去。认不认由人定，认了用 [Library.trust]。 */
data class CertificateQuestion(
    val host: String,
    val port: Int,
    val certificate: ServerCertificate,
    /** 以前认过这一台，现在公钥都换了，旧的那张并排摆出来。 */
    val previous: ServerCertificate? = null,
    /** 系统为什么不信，一句一条。 */
    val reasons: List<String> = emptyList(),
)

/** 握手阶段拦下不可信证书时抛出的异常，不发任何请求头或凭据。 */
internal class UntrustedCertificateException(val question: CertificateQuestion) : CertificateException("系统不信“${question.host}”的证书")

/** 人点过头认下的证书，按“主机:端口”记在本地。系统本来就信的不走这里。 */
internal class Vouched(
    home: File,
    private val systemTrust: X509TrustManager = defaultTrustManager(),
    private val now: () -> Instant = Instant::now,
) {
    private val file = File(home, "certificates.json")
    private val lock = ReentrantLock()
    private var all: HashMap<String, ServerCertificate> = load(file)

    private fun slot(host: String, port: Int): String = "${host.trim('[', ']').lowercase(Locale.ROOT)}:$port"

    fun trusted(host: String, port: Int): ServerCertificate? = lock.withLock { all[slot(host, port)] }

    fun trust(certificate: ServerCertificate, host: String, port: Int) {
        lock.withLock {
            all[slot(host, port)] = certificate
            save(all)
        }
    }

    fun forget(host: String, port: Int) {
        lock.withLock {
            if (all.remove(slot(host, port)) != null) save(all)
        }
    }

    /** 给单个来源的 OkHttpClient 用的 TLS 校验与主机名核对。绝不改全局默认。 */
    fun tlsFor(targetHost: String, targetPort: Int): Triple<SSLSocketFactory, X509TrustManager, HostnameVerifier> {
        val cleanTarget = targetHost.trim('[', ']').lowercase(Locale.ROOT)
        val lastAccepted = ThreadLocal<String?>()
        val manager = object : X509TrustManager {
            override fun checkClientTrusted(chain: Array<out X509Certificate>?, authType: String?) =
                systemTrust.checkClientTrusted(chain, authType)

            override fun getAcceptedIssuers(): Array<X509Certificate> = systemTrust.acceptedIssuers

            override fun checkServerTrusted(chain: Array<out X509Certificate>?, authType: String?) {
                lastAccepted.remove()
                if (chain.isNullOrEmpty()) throw CertificateException("服务器没有给证书")
                val leaf = chain[0]
                val systemError = try {
                    systemTrust.checkServerTrusted(chain, authType)
                    null
                } catch (err: CertificateException) {
                    err
                }
                if (systemError == null) {
                    // 系统信任根签发的证书，仍须核对主机名（除非用户专门认过这一张）。
                    val (offered, _) = ServerCertificate.of(leaf)
                    if (matchesHost(cleanTarget, offered) || isVouched(cleanTarget, targetPort, offered)) {
                        lastAccepted.set(offered.fingerprint)
                        return
                    }
                    throw UntrustedCertificateException(
                        CertificateQuestion(
                            host = cleanTarget,
                            port = targetPort,
                            certificate = offered,
                            previous = null,
                            reasons = listOf("不是写给这个主机名的"),
                        ),
                    )
                }

                val (offered, isSelfSigned) = ServerCertificate.of(leaf)
                if (isVouched(cleanTarget, targetPort, offered)) {
                    lastAccepted.set(offered.fingerprint)
                    return
                }

                val saved = trusted(cleanTarget, targetPort)
                val previous = if (saved != null && (saved.key.isEmpty() || saved.key != offered.key)) saved else null
                val reasons = ArrayList<String>()
                if (previous != null) {
                    reasons += "服务器的公钥换了"
                } else {
                    reasons += if (isSelfSigned) "自签名的证书" else "签发这张证书的机构不在系统信任名单里"
                }
                if (!matchesHost(cleanTarget, offered)) reasons += "不是写给这个主机名的"
                val current = now()
                if (current.isAfter(offered.until)) reasons += "已经过期了"
                else if (offered.from.isAfter(current)) reasons += "还没有到生效时间"

                throw UntrustedCertificateException(
                    CertificateQuestion(
                        host = cleanTarget,
                        port = targetPort,
                        certificate = offered,
                        previous = previous,
                        reasons = reasons.distinct(),
                    ),
                )
            }
        }
        val context = SSLContext.getInstance("TLS")
        context.init(null, arrayOf(manager), SecureRandom())
        val verifier = HostnameVerifier { hostname, session: SSLSession ->
            val clean = hostname.trim('[', ']').lowercase(Locale.ROOT)
            if (clean != cleanTarget) {
                // 跳转到其他主机（例如网盘 CDN 下载）绝不套用自签豁免，走标准主机名校验。
                val peer = runCatching { session.peerCertificates.firstOrNull() as? X509Certificate }.getOrNull() ?: return@HostnameVerifier false
                val (offered, _) = ServerCertificate.of(peer)
                matchesHost(clean, offered)
            } else {
                val peer = runCatching { session.peerCertificates.firstOrNull() as? X509Certificate }.getOrNull() ?: return@HostnameVerifier false
                val (offered, _) = ServerCertificate.of(peer)
                lastAccepted.get() == offered.fingerprint || isVouched(cleanTarget, targetPort, offered) || matchesHost(cleanTarget, offered)
            }
        }
        return Triple(context.socketFactory, manager, verifier)
    }

    private fun isVouched(host: String, port: Int, offered: ServerCertificate): Boolean {
        val saved = trusted(host, port) ?: return false
        if (saved.fingerprint == offered.fingerprint) return true
        val current = now()
        val inWindow = !offered.from.isAfter(current) && !current.isAfter(offered.until)
        if (saved.key.isNotEmpty() && saved.key == offered.key && inWindow) {
            trust(offered, host, port)
            return true
        }
        return false
    }

    private fun save(map: Map<String, ServerCertificate>) {
        runCatching {
            file.absoluteFile.parentFile?.mkdirs()
            val encoded = LinkedHashMap<String, Any?>()
            for ((k, v) in map.entries.sortedBy { it.key }) encoded[k] = v.toMap()
            val tmp = File(file.parentFile, "${file.name}.tmp")
            tmp.writeText(Json.write(encoded))
            Files.move(tmp.toPath(), file.toPath(), StandardCopyOption.REPLACE_EXISTING)
        }
    }

    companion object {
        internal fun defaultTrustManager(): X509TrustManager {
            val factory = TrustManagerFactory.getInstance(TrustManagerFactory.getDefaultAlgorithm())
            factory.init(null as KeyStore?)
            return factory.trustManagers.filterIsInstance<X509TrustManager>().first()
        }

        private fun load(file: File): HashMap<String, ServerCertificate> {
            val out = HashMap<String, ServerCertificate>()
            if (!file.isFile) return out
            val raw = runCatching { Json.read(file.readText()) as? Map<*, *> }.getOrNull() ?: return out
            for ((k, v) in raw) {
                val slot = k as? String ?: continue
                val map = v as? Map<*, *> ?: continue
                ServerCertificate.fromMap(map)?.let { out[slot] = it }
            }
            return out
        }

        internal fun matchesHost(host: String, cert: ServerCertificate): Boolean {
            val clean = host.trim('[', ']').lowercase(Locale.ROOT)
            val targetIp = ServerCertificate.normalizeIp(clean)
            val names = cert.hosts.ifEmpty { listOfNotNull(cert.name.takeIf { it.isNotEmpty() }) }
            if (targetIp != null) {
                return names.any { ServerCertificate.normalizeIp(it) == targetIp }
            }
            return names.any { pattern ->
                val p = pattern.lowercase(Locale.ROOT)
                when {
                    p == clean -> true
                    p.startsWith("*.") && p.count { it == '.' } >= 2 -> {
                        val suffix = p.drop(1) // ".example.com"
                        clean.endsWith(suffix) && clean.length > suffix.length && '.' !in clean.dropLast(suffix.length)
                    }
                    else -> false
                }
            }
        }

        /** 自己填地址的几种才让人认。几家固定的，证书不对就是真的有问题。 */
        fun mayAsk(origin: Place.Origin): Boolean = when (origin) {
            is Place.Origin.WebDAV, is Place.Origin.S3 -> true
            is Place.Origin.Git -> {
                val host = GitAddress.read(origin.address)?.address?.toHttpUrlOrNull()?.host
                !host.isNullOrEmpty() && !GitHost.isPublic(host)
            }
            Place.Origin.Own, is Place.Origin.Folder, is Place.Origin.OneDrive, is Place.Origin.Dropbox,
            is Place.Origin.Baidu, is Place.Origin.Alipan, is Place.Origin.Peer -> false
        }

        /** 这一处来源连的是哪台主机的哪个端口。 */
        fun door(origin: Place.Origin): Pair<String, Int>? {
            val url = when (origin) {
                is Place.Origin.WebDAV -> origin.address.trim().toHttpUrlOrNull()
                is Place.Origin.S3 -> origin.endpoint.trim().toHttpUrlOrNull()
                is Place.Origin.Git -> GitAddress.read(origin.address)?.address?.toHttpUrlOrNull()
                Place.Origin.Own, is Place.Origin.Folder, is Place.Origin.OneDrive, is Place.Origin.Dropbox,
                is Place.Origin.Baidu, is Place.Origin.Alipan, is Place.Origin.Peer -> null
            } ?: return null
            if (!url.isHttps || url.host.isEmpty()) return null
            return url.host.trim('[', ']').lowercase(Locale.ROOT) to url.port
        }
    }
}
