package com.welape.markio.library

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

internal class RemoteListing {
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
) {
    /** 能先写到旁边，再在对面核对过版本以后换上去。 */
    fun canSwap(old: RemoteVersion?): Boolean = canMove && if (old == null) guardsNewMove else guardsMove && old.condition != null

    /** 盖掉 `old` 这一版的时候，别人插不进来。 */
    fun guards(old: RemoteVersion?): Boolean = canSwap(old) || guardsWrites && (old == null || old.condition != null)

    /** 写好的这一版，没看过它的人盖不掉、也删不掉。不然过一会儿还得回头看。 */
    fun protects(version: RemoteVersion): Boolean = version.condition != null && guards(version) && guardsRemoval

    /** 存进记录里的样子。 */
    val code: String
        get() = listOf(guardsWrites, guardsRemoval, canMove, guardsNewMove, guardsMove, tellsTag, mayTear, isHostStyle).joinToString("") { if (it) "1" else "0" }

    companion object {
        fun read(code: String): RemoteTraits? {
            if (code.length != 8) return null
            val all = code.map { it == '1' }
            return RemoteTraits(all[0], all[1], all[2], all[3], all[4], all[5], all[6], all[7])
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

    /** 拿不到、看不懂都要报错，绝不能给一份空的。 */
    suspend fun list(): RemoteListing

    /** `listed` 是列目录时看到的那一版，对得上就不用再问。 */
    suspend fun read(path: String, listed: RemoteVersion?): Read

    /** 单独问一个。没有就是空的。 */
    suspend fun look(path: String): RemoteVersion?

    /** `old` 是要盖掉的那一版，空的是新建。报 [Refused] 以外的错时，写成没写成都有可能。 */
    suspend fun write(data: ByteArray, path: String, old: RemoteVersion?, traits: RemoteTraits): RemoteVersion
    suspend fun remove(path: String, version: RemoteVersion, traits: RemoteTraits)
    suspend fun move(from: String, to: String, version: RemoteVersion, traits: RemoteTraits)

    /** 读出来的内容，和它是哪一版。 */
    class Read(val data: ByteArray, val version: RemoteVersion) {
        operator fun component1() = data
        operator fun component2() = version
    }
}

/** 本机的、用户挑的文件夹没有另一头，地址写错了的也没有。 */
internal fun Place.Origin.remote(secret: String, transport: Transport): Remote? = when (this) {
    Place.Origin.Own, is Place.Origin.Folder -> null
    is Place.Origin.WebDAV -> address.trim().toHttpUrlOrNull()?.let { WebDAV(it, user, secret, transport) }
    is Place.Origin.S3 -> endpoint.trim().toHttpUrlOrNull()?.let { S3(it, region, bucket, prefix, keyID, secret, transport) }
}
