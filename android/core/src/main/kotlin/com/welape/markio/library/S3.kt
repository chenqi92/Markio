package com.welape.markio.library

import com.welape.markio.library.drives.Browsing
import com.welape.markio.text.byCode
import java.time.Duration
import java.time.Instant
import java.util.UUID
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.withContext
import okhttp3.HttpUrl

/** S3 和照着它做的那些：MinIO、R2、阿里云、腾讯云。 */
internal class S3(
    private val endpoint: HttpUrl, private val region: String, private val bucket: String, rawPrefix: String, private val keyID: String, secret: String, private val transport: Transport,
) : Remote, Browsing {
    private val folderPrefix = rawPrefix.split('/').filter { it.isNotEmpty() }.joinToString("/")
    private val prefix = if (folderPrefix.isEmpty()) "" else "$folderPrefix/"
    private val signer = S3Signer(endpoint, region.ifEmpty { "us-east-1" }, bucket, keyID, secret)
    override val identity = "s3|$endpoint|$bucket|${this.prefix}|$keyID"

    /** 桶名放在主机名里，还是放在路径里。有的只认前一种。 */
    @Volatile private var isHostStyle = endpoint.host.startsWith("$bucket.")

    /** 这台设备的钟和对面差多少。差太多对面不认签名。 */
    @Volatile private var skew = Duration.ZERO

    // 请求

    private suspend fun send(
        method: String, key: String, headers: Map<String, String> = emptyMap(), body: ByteArray? = null, query: List<Pair<String, String>> = emptyList(),
    ): HttpReply {
        repeat(3) {
            val isHost = isHostStyle
            val reply = transport.send(signer.sign(method, key, query, headers, body, isHost, Instant.now() + skew))
            val code = if (reply.isDone) null else code(reply)
            val there = reply.headers["date"]?.let(HttpDate::read)
            when {
                code == "RequestTimeTooSkewed" && there != null -> skew = Duration.between(Instant.now(), there)
                code != null && !isHost && ("Domain" in code || "PathStyle" in code) -> isHostStyle = true
                else -> return reply
            }
        }
        throw bad("服务器一直不认这个地址")
    }

    private fun refusal(reply: HttpReply, doing: String): Exception = when (code(reply)) {
        "InvalidAccessKeyId", "SignatureDoesNotMatch", "InvalidSecurity", "ExpiredToken" -> Refused.No(Trouble(Trouble.Code.BadCredentials, "访问密钥不对"))
        "NoSuchBucket" -> Refused.No(Trouble(Trouble.Code.NotFound, "没有叫“$bucket”的桶"))
        "PermanentRedirect", "AuthorizationHeaderMalformed", "TemporaryRedirect" -> Refused.No(bad("桶不在这个区域，看看地址和区域填得对不对"))
        // 两台设备同时带着条件写，对面让后到的重来。
        "ConditionalRequestConflict", "PreconditionFailed" -> Refused.Changed()
        else -> if (reply.status in 300..399) bad("服务器让转到别处去，没有跟过去") else reply.refusal(doing)
    }

    // 看

    override suspend fun list(): RemoteListing {
        val out = RemoteListing(isWhole = true)
        val seen = HashSet<String>()
        var token: String? = null
        do {
            val query = listOf("list-type" to "2", "encoding-type" to "url", "max-keys" to "1000", "prefix" to prefix)
            val reply = send("GET", "", query = token?.let { query + ("continuation-token" to it) } ?: query)
            if (reply.status != 200) throw refusal(reply, "打开这个桶").let { (it as? Refused)?.trouble ?: it }
            val page = S3Page.read(reply.body)?.takeIf { it.isWhole(bucket, prefix) } ?: throw bad("服务器给的文件列表不完整")
            for (item in page.items) take(item, out)
            token = page.next
            // 同一页翻来翻去，永远列不完。
            if (token != null && !seen.add(token)) throw bad("服务器给的文件列表翻不完")
        } while (token != null)
        return out
    }

    private fun take(item: S3Page.Item, out: RemoteListing) {
        val path = item.key.removePrefix(prefix)
        // `/` 结尾的是假装的文件夹。
        if (!item.key.startsWith(prefix) || path.isEmpty() || path.endsWith("/") || Skipped.hidesPath(path)) return
        try {
            out.files += RemoteFile(Paths.check(path), version(item.tag, item.size, item.modified))
        } catch (_: Trouble) {
            out.unseen[path] = "“$path”这个名字放不进文件夹"
        }
    }

    override suspend fun look(path: String): RemoteVersion? {
        val reply = send("HEAD", prefix + path)
        if (reply.status == 404) return null
        if (reply.status != 200) throw refusal(reply, "看“$path”")
        return version(reply, null)
    }

    override suspend fun read(path: String, listed: RemoteVersion?): Remote.Read {
        val doing = "取“$path”"
        val reply = send("GET", prefix + path)
        if (reply.status != 200) throw if (reply.isDone) bad("$doing：服务器给的不是整个文件") else refusal(reply, doing)
        val size = reply.body.size.toLong()
        fun whole(told: Long?) {
            if (told != null && told >= 0 && told != size) throw bad("$doing：没有收全，下次再取")
        }
        whole(reply.headers["content-length"]?.toLongOrNull())
        // 登录页的状态也是 200，可是没有标记，收下就会并进正文里。
        val tag = version(reply, size).tag ?: throw bad("$doing：服务器给的不像是这个文件")
        if (listed != null && listed.tag == tag) {
            whole(listed.size)
            return Remote.Read(reply.body, listed)
        }
        // 和目录里说的不一样，再问一遍才算。
        val now = look(path)
        if (now?.tag != tag) throw Refused.Changed()
        whole(now.size)
        return Remote.Read(reply.body, now)
    }

    // 写

    override suspend fun write(data: ByteArray, path: String, old: RemoteVersion?, traits: RemoteTraits): RemoteVersion {
        val headers = hashMapOf("content-type" to if (Paths.isDoc(path)) "text/markdown; charset=utf-8" else "application/octet-stream")
        if (traits.guards(old)) {
            headers[if (old == null) "if-none-match" else "if-match"] = old?.condition ?: "*"
        } else if (!isSame(old, look(path))) {
            throw Refused.Changed()
        }
        val reply = send("PUT", prefix + path, headers, data)
        if (!reply.isDone) throw refusal(reply, "存“$path”")
        // 整个收好才换上去，所以给的标记就是这一份的。
        if (traits.tellsTag && "etag" in reply.headers) return version(reply, data.size.toLong())
        return try {
            read(path, null).takeIf { it.data.contentEquals(data) }?.version ?: RemoteVersion.unknown
        } catch (_: Trouble) {
            RemoteVersion.unknown
        } catch (_: Refused) {
            RemoteVersion.unknown
        }
    }

    override suspend fun remove(path: String, version: RemoteVersion, traits: RemoteTraits) {
        val tag = if (traits.guardsRemoval) version.condition else null
        if (tag == null) {
            val now = look(path) ?: return
            if (!version.isSame(now)) throw Refused.Changed()
        }
        val reply = send("DELETE", prefix + path, tag?.let { mapOf("if-match" to it) }.orEmpty())
        if (!reply.isDone && reply.status != 404) throw refusal(reply, "删“$path”")
    }

    /** S3 没有换名字这回事，引擎会先写新的再删旧的。 */
    override suspend fun move(from: String, to: String, version: RemoteVersion, traits: RemoteTraits) =
        throw Refused.No(Trouble(Trouble.Code.Other, "S3 不能直接换名字"))

    // 连上之前挑文件夹

    private suspend fun <T> styled(work: suspend () -> T): T = try {
        work()
    } catch (first: Trouble) {
        if (first.isAway || first.code == Trouble.Code.BadCredentials || first.code == Trouble.Code.Untrusted || isHostStyle) throw first
        isHostStyle = true
        try {
            work()
        } catch (_: Trouble) {
            isHostStyle = false
            throw first
        }
    }

    override suspend fun folders(): List<CloudFolder> = styled {
        val all = HashSet<String>()
        val seen = HashSet<String>()
        var token: String? = null
        do {
            val query = listOf("list-type" to "2", "encoding-type" to "url", "max-keys" to "1000", "prefix" to prefix, "delimiter" to "/")
            val reply = send("GET", "", query = token?.let { query + ("continuation-token" to it) } ?: query)
            if (reply.status != 200) throw refusal(reply, "看有哪些文件夹").let { (it as? Refused)?.trouble ?: it }
            val page = S3Page.read(reply.body)?.takeIf { it.isWhole(bucket, prefix) } ?: throw bad("服务器给的文件列表不完整")
            for (one in page.prefixes) {
                if (!one.startsWith(prefix)) continue
                val tail = one.drop(prefix.length).trim('/')
                if (tail.isNotEmpty() && !Skipped.hides(tail)) all += tail
            }
            token = page.next
            if (token != null && !seen.add(token)) throw bad("服务器给的文件列表翻不完")
        } while (token != null)
        all.sortedWith(byCode).map { CloudFolder(it, inside(it)) }
    }

    override suspend fun makeFolder(name: String): CloudFolder {
        if (name.isEmpty() || '/' in name || !Paths.isSound(name)) {
            throw Trouble(Trouble.Code.InvalidName, if (name.isEmpty()) "要有个名字" else "“$name”不能当文件夹的名字")
        }
        if (folders().any { Paths.same(it.name, name) }) {
            throw Trouble(Trouble.Code.Exists, "已经有“$name”了")
        }
        val reply = styled { send("PUT", "$prefix$name/", body = ByteArray(0)) }
        if (!reply.isDone) throw refusal(reply, "新建文件夹“$name”").let { (it as? Refused)?.trouble ?: it }
        return CloudFolder(name, inside(name))
    }

    private fun inside(name: String): Place.Origin =
        Place.Origin.S3(endpoint.toString(), region, bucket, Paths.join(folderPrefix, name), keyID)

    // 试

    override fun recall(traits: RemoteTraits) {
        if (traits.isHostStyle) isHostStyle = true
    }

    override suspend fun probe(isWriting: Boolean): RemoteTraits {
        styled { list() }
        if (!isWriting) return RemoteTraits(isHostStyle = isHostStyle)
        return Answer.agreed({ it.guardsWrites && it.guardsRemoval && it.tellsTag }) {
            val key = prefix + Tree.DRAFT + UUID.randomUUID()
            try {
                trial(key).copy(isHostStyle = isHostStyle)
            } catch (refused: Refused) {
                throw refused.trouble
            } finally {
                clean(key)
            }
        }
    }

    private suspend fun clean(key: String) = withContext(NonCancellable) {
        try {
            send("DELETE", key)
        } catch (_: Trouble) {
            // 收拾不掉的，名字点开头，不会当成文档。
        }
    }

    private suspend fun trial(key: String): RemoteTraits {
        val one = "1".toByteArray()
        val two = "22".toByteArray()
        suspend fun ask(method: String, headers: Map<String, String> = emptyMap(), body: ByteArray? = null) = Answer.settled { send(method, key, headers, body) }
        suspend fun answer(method: String, name: String, value: String, body: ByteArray? = null) = Answer.of(ask(method, mapOf(name to value), body))
        suspend fun holds(data: ByteArray) = Answer.holds(ask("GET"), data, listOf(one, two))
        val first = ask("PUT", body = one)
        if (!first.isDone) throw refusal(first, "试着写一个文件")
        val tag = (if (holds(one)) version(ask("HEAD"), 1).tag else null) ?: throw Answer.unreadable()
        val traits = RemoteTraits(tellsTag = version(first, 1).tag == tag)
        val isGuarded = answer("PUT", "if-match", WRONG, two) == Answer.REFUSED && answer("PUT", "if-none-match", "*", two) == Answer.REFUSED && holds(one)
        if (!isGuarded) return traits
        val isAllowed = answer("PUT", "if-match", tag, two) == Answer.DONE
        val guardsWrites = holds(two) && isAllowed
        val isRefused = answer("DELETE", "if-match", WRONG) == Answer.REFUSED
        return traits.copy(guardsWrites = guardsWrites, guardsRemoval = holds(two) && isRefused)
    }

    private companion object {
        const val WRONG = "\"00000000000000000000000000000000\""

        fun bad(text: String) = Trouble(Trouble.Code.BadServer, text)

        fun code(reply: HttpReply): String? {
            val text = String(reply.body, 0, minOf(reply.body.size, 4_096))
            return if ("<Code>" in text && "</Code>" in text) text.substringAfter("<Code>").substringBefore("</Code>") else null
        }

        /** 两边的引号写法不一样，统一成带引号的。 */
        fun version(tag: String?, size: Long, modified: Instant?): RemoteVersion {
            val bare = tag?.trim('"').orEmpty()
            return RemoteVersion(if (bare.isEmpty()) null else "\"$bare\"", size = size, modified = modified, isSettled = bare.isNotEmpty())
        }

        fun version(reply: HttpReply, size: Long?): RemoteVersion =
            version(reply.headers["etag"], size ?: reply.headers["content-length"]?.toLongOrNull() ?: -1, reply.headers["last-modified"]?.let(HttpDate::read))
    }
}
