package com.welape.markio.library

import com.welape.markio.library.drives.AlipanRemote
import com.welape.markio.library.drives.BaiduRemote
import com.welape.markio.library.drives.Dropbox
import com.welape.markio.library.drives.OneDrive
import com.welape.markio.library.git.GitAddress
import com.welape.markio.library.git.GitRemote
import com.welape.markio.library.git.GitVerdict
import com.welape.markio.library.signin.Grant
import com.welape.markio.library.signin.Key
import com.welape.markio.library.signin.Tokens
import java.time.Instant
import okhttp3.HttpUrl.Companion.toHttpUrlOrNull

/** 对面某个文件的一版。 */
internal data class RemoteVersion(
    /** 去掉引号外面 `W/` 的 ETag。 */
    val tag: String? = null,
    val isWeak: Boolean = false,
    val size: Long = -1,
    val modified: Instant? = null,
    /** 内容再变，标记一定跟着变。只有时间和大小、又是十秒内写的，不敢这么说。 */
    val isSettled: Boolean = false,
    /** 对面算好的内容散列，信得过的才给：和 [Remote.hashOf] 算的一样就不用取。只在这一趟里用，不进账本。 */
    val hash: String? = null,
) {
    fun isSame(other: RemoteVersion): Boolean {
        if (tag != null && other.tag != null) return tag == other.tag && (size < 0 || other.size < 0 || size == other.size)
        return tag == other.tag && size >= 0 && size == other.size && modified != null && modified == other.modified
    }

    /** 能放进 If-Match 的。 */
    val condition: String? get() = if (isWeak) null else tag

    companion object {
        /** 说不清是哪一版，下次一定要读出来比。 */
        val unknown = RemoteVersion()
    }
}

/** 没有的和没有的算一样。 */
internal fun isSame(old: RemoteVersion?, now: RemoteVersion?): Boolean = if (now == null) old == null else old?.isSame(now) == true

internal class RemoteFile(val path: String, val version: RemoteVersion)

internal class RemoteListing(
    /** 该看的都看到了，[unseen] 里只有说好不碰的：链接、别的仓库、名字放不下的。 */
    val isWhole: Boolean = false,
) {
    val files = ArrayList<RemoteFile>()

    /** 没列成的文件夹、说不清的文件，和原因。那里面的不能当成没有了。 */
    val unseen = LinkedHashMap<String, String>()

    fun why(path: String): String? = unseen.entries.firstOrNull { path == it.key || path.startsWith(it.key + "/") }?.value
}

/** 对面会什么，连接时实测出来的。 */
internal data class RemoteTraits(
    /** 写的时候认版本条件，两台设备同时写也只有一台写得进去。 */
    val guardsWrites: Boolean = false,
    val guardsRemoval: Boolean = false,
    val canMove: Boolean = false,
    /** 换名字时，新名字上已经有东西就不动。 */
    val guardsNewMove: Boolean = false,
    /** 换名字时，认得“新名字上还是这一版才换”。 */
    val guardsMove: Boolean = false,
    /** 写完给的标记和列目录时的一样，不用再问一遍。 */
    val tellsTag: Boolean = false,
    /** 有时要直接往原来的位置写，断了可能只剩前半截。 */
    val mayTear: Boolean = false,
    /** S3 的桶名要放在主机名里。 */
    val isHostStyle: Boolean = false,
    /** 写、删、改名先攒着，一趟做完再一起推过去。 */
    val isBatched: Boolean = false,
) {
    /** 能先写到旁边，再在对面核对过版本以后换上去。 */
    fun canSwap(old: RemoteVersion?): Boolean = canMove && if (old == null) guardsNewMove else guardsMove && old.condition != null

    /** 盖掉 `old` 这一版的时候，别人插不进来。 */
    fun guards(old: RemoteVersion?): Boolean = canSwap(old) || guardsWrites && (old == null || old.condition != null)

    /** 写好的这一版，没看过它的人盖不掉、也删不掉。不然过一会儿还得回头看。 */
    fun protects(version: RemoteVersion): Boolean = version.condition != null && guards(version) && guardsRemoval

    /** 存进记录里的样子。 */
    val code: String
        get() = listOf(guardsWrites, guardsRemoval, canMove, guardsNewMove, guardsMove, tellsTag, mayTear, isHostStyle).joinToString("") { if (it) "1" else "0" } + if (isBatched) "1" else ""

    companion object {
        fun read(code: String): RemoteTraits? {
            if (code.length !in 8..9) return null
            val all = code.map { it == '1' }
            return RemoteTraits(all[0], all[1], all[2], all[3], all[4], all[5], all[6], all[7], all.getOrElse(8) { false })
        }
    }
}

/** 同步的另一头。 */
internal interface Remote {
    /** 服务器、位置、账号拼在一起。变了就不能拿以前的记录来对。 */
    val identity: String

    /** 连上试一遍。`isWriting` 是要不要连写也试。 */
    suspend fun probe(isWriting: Boolean): RemoteTraits

    /** 以前试出来的，这次直接用。 */
    fun recall(traits: RemoteTraits) = Unit

    /** 目录、问到了哪里这些记在账本里，下次不用从头问。 */
    fun use(ledger: Ledger) = Unit
    fun use(ledger: Ledger, isWriting: Boolean) = use(ledger)

    /** 这一趟不管的文件夹，列目录时不用往里走。 */
    fun setRealm(realm: Realm) = Unit

    /** 长轮询挂着等变化用的通道。 */
    fun setListenTransport(transport: Transport?) = Unit

    /** 文件要么整个在，要么不在，取来的也核对过：不会有只传了一半的。 */
    val isExact: Boolean get() = false

    /** 两个位置上的标记一样，就是同一份内容：挪过地方的不用取也认得出。 */
    val hasOwnTags: Boolean get() = false

    /** 名字只差大小写的，对面放不下两个。 */
    val isCaseBlind: Boolean get() = false

    /** 文件夹那一段照对面已经有的大小写写。 */
    fun spell(path: String): String = path

    /** 这个文件不能传的原因，不用读内容就知道。 */
    fun objection(path: String, size: Long): Trouble? = null

    /** 照对面的办法算出来的散列。不会算的是空的。 */
    fun hashOf(data: ByteArray): String? = null

    /** 连上以后才知道的补全了的来源，名单里记这一份。 */
    val settled: Place.Origin? get() = null

    /** 拿不到、看不懂都要报错，绝不能给一份空的。 */
    suspend fun list(): RemoteListing

    /** `listed` 是列目录时看到的那一版，对得上就不用再问。 */
    suspend fun read(path: String, listed: RemoteVersion?): Read

    /** 单独问一个。没有就是空的。 */
    suspend fun look(path: String): RemoteVersion?

    /** `old` 是要盖掉的那一版，空的是新建。报 [Refused] 以外的错时，写成没写成都有可能。 */
    suspend fun write(data: ByteArray, path: String, old: RemoteVersion?, traits: RemoteTraits): RemoteVersion
    suspend fun remove(path: String, version: RemoteVersion, traits: RemoteTraits)
    suspend fun move(from: String, to: String, version: RemoteVersion, traits: RemoteTraits): RemoteVersion

    /** 读出来的内容，和它是哪一版。 */
    class Read(val data: ByteArray, val version: RemoteVersion) {
        operator fun component1() = data
        operator fun component2() = version
    }
}

/**
 * 攒着的那一种。写、删、改名只放进篮子，版本当场就知道；[submit] 才真的写过去，要么全成，要么一样都没动。
 *
 * 版本的标记是照内容算的：内容一样，标记就一样。
 */
internal interface Batching : Remote {
    /** 这一趟看到的是哪一次写完以后的样子。 */
    val head: String?

    /** 对面写明了不要的。已经在对面的照常同步。 */
    fun ignores(path: String): Boolean

    /** 接下来要取哪些、照什么先后，好合在一起要。 */
    fun expect(files: List<RemoteFile>)

    /** 篮子里攒了多少字节。 */
    val load: Long

    /** 其中这个位置上的有多少。内容对面已经有的是零。 */
    fun weight(path: String): Long
    fun drop()

    /**
     * 推过去。对面明说整个不收的（没有权限、太大）抛 [Refused]。
     *
     * 真的要往外送了，先拿做好的提交叫一声 `sending`：打算写什么在那里记。没叫过的，对面一定没有收到过什么。
     */
    suspend fun submit(sending: (id: String) -> Unit): GitVerdict

    /**
     * `ids` 是以前推过、没听到回音的提交，都接在 `since` 后面。里面哪几个在对面现在的历史里，也就是其实推成了的。
     *
     * 光问对面有没有它不算数：没收下的也常常留在那里。说不上来的当成没有。
     */
    suspend fun landed(ids: Set<String>, since: String?): Set<String>

    /** 推成了，从现在起照新的样子算。和记账放在一个事务里。 */
    fun accept()

    /** 这一趟做完了，取来没用上的都还回去。 */
    fun tidy()

    /** 人说再试一次：记着放不下的，再取一遍看看。 */
    fun lighten()
}

/** 本机的、用户挑的文件夹没有另一头，地址写错了的也没有。`key` 是令牌要换的那一种，一处来源得一直用同一个。 */
internal fun Place.Origin.remote(key: Key, transport: Transport): Remote? = when (this) {
    Place.Origin.Own, is Place.Origin.Folder -> null
    is Place.Origin.WebDAV -> {
        if (key.isGrant || Grant.of(key.secret) != null) throw Tokens.elsewhere()
        address.trim().toHttpUrlOrNull()?.let { WebDAV(it, user, key.secret, transport) }
    }
    is Place.Origin.S3 -> {
        if (key.isGrant || Grant.of(key.secret) != null) throw Tokens.elsewhere()
        endpoint.trim().toHttpUrlOrNull()?.let { S3(it, region, bucket, prefix, keyID, key.secret, transport) }
    }
    is Place.Origin.Git -> GitAddress.read(address)?.let { GitRemote(this, it, key, transport) }
    is Place.Origin.OneDrive -> OneDrive(this, key, transport)
    is Place.Origin.Dropbox -> Dropbox(this, key, transport)
    is Place.Origin.Baidu -> BaiduRemote(this, key, transport)
    is Place.Origin.Alipan -> AlipanRemote(this, key, transport)
    is Place.Origin.Peer -> {
        if (key.isGrant || Grant.of(key.secret) != null) throw Tokens.elsewhere()
        val spkiClean = spki.trim().lowercase(java.util.Locale.ROOT)
        address.trim().toHttpUrlOrNull()?.takeIf { spkiClean.length == 64 }?.let {
            WebDAV(it, "", "", transport, customIdentity = "peer://$spkiClean", peerTemplate = this)
        }
    }
}
