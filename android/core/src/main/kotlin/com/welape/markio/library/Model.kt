package com.welape.markio.library

import com.welape.markio.text.FrontMatter
import com.welape.markio.text.Span
import java.time.Instant
import java.util.UUID

typealias DocID = UUID
typealias PlaceID = UUID

/** 一处来源：一个文件夹，也许还和别处同步着。 */
data class Place(
    val id: PlaceID,
    val name: String,
    val origin: Origin,
    /** 只看，不往原件写。 */
    val isReadOnly: Boolean = false,
    val habits: Habits = Habits(),
) {
    sealed interface Origin {
        /** 应用自己的文件夹，文件管理器里也看得见。 */
        data object Own : Origin

        /** 用户挑的文件夹：本机的、别家网盘的，只要系统的文件选择器里有。`tree` 是系统给的地址。 */
        data class Folder(val tree: String) : Origin
        data class WebDAV(val address: String, val user: String) : Origin
        data class S3(val endpoint: String, val region: String, val bucket: String, val prefix: String, val keyID: String) : Origin

        /** Git 仓库里的一条分支。只有地址是一定要的，别的连上时会补全。 */
        data class Git(
            val address: String, val branch: String = "",
            /** 只同步仓库里的这个文件夹，空的是整个。 */
            val path: String = "",
            val user: String = "",
            /** 提交时写的名字和邮箱。 */
            val author: String = "", val mail: String = "",
        ) : Origin

        /** OneDrive 里的一个文件夹。`id` 空着是整个网盘。 */
        data class OneDrive(val id: String = "", val path: String = "", val isChina: Boolean = false) : Origin

        /** Dropbox 里的一个文件夹。`path` 空着是整个网盘。 */
        data class Dropbox(val path: String = "", val account: String = "") : Origin

        /** 百度网盘里的一个文件夹（只读来源，没有防覆盖写接口）。 */
        data class Baidu(val path: String = "", val account: String = "") : Origin

        /** 阿里云盘里的一个文件夹（只读来源，没有同名覆盖写接口）。 */
        data class Alipan(val id: String = "", val path: String = "", val drive: String = "") : Origin

        /** 自己另一台正本设备（双向 TLS + 六位码核对过公钥指纹，底层走 WebDAV）。 */
        data class Peer(val address: String, val spki: String, val device: String = "") : Origin

        /** 另一头在服务器上，要同步。 */
        val isRemote: Boolean get() = this !is Own && this !is Folder

        /** 服务端协议本身没有安全的条件覆盖接口，只允许只读拉取。 */
        val isAlwaysReadOnly: Boolean get() = this is Baidu || this is Alipan

        /** 用得上登录换来的令牌。别的只会把它当成密码送出去。 */
        val takesGrant: Boolean get() = this is Git || this is OneDrive || this is Dropbox || this is Baidu || this is Alipan
    }
}

/** 连上网盘之前，一层一层点着挑的文件夹。 */
data class CloudFolder(val name: String, val origin: Place.Origin)

/** 一处来源这会儿怎么样。 */
data class PlaceStatus(
    val isSyncing: Boolean = false,
    val isIndexing: Boolean = false,
    val lastSynced: Instant? = null,
    /** 没同步成的原因，一句能给人看的话。 */
    val trouble: String? = null,
    /** 对面少了一大批，等人确认是不是真删了：确认之前两边都不删。 */
    val held: List<String> = emptyList(),
    /** 没同步成是哪一种原因，照它带人去修。只是一两个文件的事，这里是空的。 */
    val kind: Trouble.Code? = null,
    /** 这一趟要做的不少，做到第几件了。几件小事一眨眼就完，不说。 */
    val progress: Progress? = null,
    /** 对面不让写，改成只收了，这是它的原话。别处写的照样收，本地写的都留着，点了再试一次才接着传。 */
    val refused: String? = null,
    /** 对面有、这里不碰的，不算没同步成。 */
    val untouched: List<Untouched> = emptyList(),
    /** 对面让歇到什么时候。 */
    val until: Instant? = null,
    /** 还要歇几秒。 */
    val left: Int? = null,
    /** 系统不信对面的证书，等人看一眼。认了用 [Library.trust]。 */
    val certificate: CertificateQuestion? = null,
    /** 说好了只发的时候，对面多出来、改过、删掉的都没有跟，和各自的原因。 */
    val unfollowed: List<Untouched> = emptyList(),
    /** 还有几个附件没取到这台设备上。 */
    val later: Int = 0,
) {
    /** 还要歇几秒，不在歇着的是空的。到点了、还没开始试的那一下是零。 */
    fun seconds(now: Instant = Instant.now()): Int? {
        val target = until ?: return null
        val diff = kotlin.math.ceil((target.toEpochMilli() - now.toEpochMilli()) / 1_000.0)
        return when {
            diff <= 0.0 -> 0
            diff > Int.MAX_VALUE -> Int.MAX_VALUE
            else -> diff.toInt()
        }
    }

    /** 没同步成的原因，照这一刻说：还要歇几秒是一直在变的。 */
    fun why(now: Instant = Instant.now()): String? = when (val sec = seconds(now)) {
        null -> trouble
        0 -> "正要再试"
        else -> "过 $sec 秒再试"
    }

    /** 要不要人来管。密码不对、文件夹没了、空间满了，等多久都好不了；连不上的多半过一会儿自己就好，一整天都没好才说。 */
    fun needsYou(now: Instant = Instant.now()): Boolean = when (kind) {
        Trouble.Code.BadCredentials, Trouble.Code.NotFound, Trouble.Code.NoPermission, Trouble.Code.Full, Trouble.Code.Untrusted -> true
        Trouble.Code.Offline, Trouble.Code.Slow, Trouble.Code.BadServer -> lastSynced == null || lastSynced < now.minusSeconds(86_400)
        Trouble.Code.Busy -> lastSynced != null && lastSynced < now.minusSeconds(86_400)
        else -> false
    }
}

/** 对面有、这里没有动的一个，和原因：链接、别的仓库、放不下的名字。 */
data class Untouched(val path: String, val why: String)

/** 换到另一个文件夹的话，原来的 [known] 篇里有 [found] 篇在那里找得到。 */
data class Overlap(val found: Int, val known: Int) {
    /** 多半指错了地方，先问一句。 */
    val isDoubtful: Boolean get() = found * 2 < known
}

/** 换了地址以后，那里是不是还是原来那一处。 */
data class Likeness(
    val isSame: Boolean,
    val found: Int,
    val known: Int,
    val equal: Int,
) {
    val isDoubtful: Boolean get() = !isSame && found * 2 < known
}

/** 挪到了哪里，改了几篇里的链接。 */
data class Moved(val path: String, val links: Int)

data class Progress(val done: Int, val all: Int)

/** 文档颜色标记（写在属性 `color: red | orange | yellow | green | blue | gray` 里）。 */
enum class DocColor(val tag: String) {
    Red("red"), Orange("orange"), Yellow("yellow"), Green("green"), Blue("blue"), Gray("gray");

    companion object {
        fun fromTag(raw: String?): DocColor? {
            val lower = raw?.trim()?.lowercase(java.util.Locale.ROOT).orEmpty()
            if (lower.isEmpty()) return null
            return entries.firstOrNull { it.tag == lower }
        }
    }
}

/** 列表和书架上的一篇。 */
data class DocCard(
    val id: DocID,
    val place: PlaceID,
    /** 在来源里的位置，用 `/` 隔开。 */
    val path: String,
    /** 标题，没有就是文件名。 */
    val name: String,
    /** 去掉标记的开头。 */
    val excerpt: String,
    val modified: Instant,
    val opened: Instant? = null,
    /** 去掉空白的字数。 */
    val words: Int = 0,
    /** 合不上时留下的另一份，`original` 是原来那一篇。 */
    val original: DocID? = null,
    /** 属性里的 `order`，自己排先后时用。 */
    val order: Int? = null,
    /** 属性里 `pinned: true` 的钉在最前。 */
    val isPinned: Boolean = false,
    /** 属性里的 `color`。 */
    val color: DocColor? = null,
    /** 全部 YAML 属性（供按属性查和属性表使用）。 */
    val props: Map<String, FrontMatter.Value> = emptyMap(),
) {
    /** 所在的文件夹，最外面是空的。 */
    val folder: String get() = path.substringBeforeLast('/', "")

    /** 文件名，带扩展名。 */
    val file: String get() = path.substringAfterLast('/')

    /** 文件名，不带扩展名。 */
    val stem: String get() = Paths.stem(path)

    /** 是 Markdown。别的文字文件只有源码可看。 */
    val isDoc: Boolean get() = Paths.isDoc(path)

    /** 直接打开的一个文件，不在哪个来源里。 */
    val isLoose: Boolean get() = place == id
}

/** 搜到、引用到的一处。 */
data class Found(
    val card: DocCard,
    /** 命中的那一段，`marks` 是要标出来的地方。 */
    val snippet: String,
    val marks: List<Span>,
    /** 这一段在原文的哪里，跳过去用。只有题目对得上时没有。 */
    val range: Span?,
    /** 命中的具体词在原文里的精确 UTF-16 范围，跳过去闪亮这一处词而不是整段。 */
    val wordRange: Span? = null,
) {
    val jumpRange: Span? get() = wordRange ?: range
}

data class TagCount(val name: String, val count: Int)

data class Todo(val card: DocCard, val text: String, /** 方括号里那个字的位置。 */ val mark: Int)

/** 扔进回收站的一个文件。[path] 是它原来的位置，[title] 是文档里写的标题。 */
data class Binned(val place: PlaceID, val path: String, val date: Instant, val title: String? = null) {
    val isDoc get() = Paths.isDoc(path)

    /** 文档叫标题，没写就叫文件名，不带扩展名。图片这些带着。 */
    val name get() = title ?: if (isDoc) Paths.stem(path) else Paths.name(path)
    val folder get() = Paths.folder(path)
}

data class OldVersion(val id: Long, val date: Instant, val text: String)

/** 打开的一篇：文字，和它对应磁盘上的哪一版。 */
data class OpenedDoc(
    val card: DocCard,
    val text: String,
    val version: String,
    /** 上次没存进去的字。接着它写：正写着的是它的 `text`，存的时候从它的 `base`、`version` 算起，磁盘上的当成别处来的。 */
    val rescue: Rescue? = null,
    /** 磁盘上是什么编码、怎么换行。 */
    val coding: Coding = Coding(),
)

sealed interface SaveResult {
    data class Written(val version: String) : SaveResult

    /** 磁盘上已经是别处来的新内容。合好再存，绝不盖掉。 */
    data class ChangedOnDisk(val text: String, val version: String) : SaveResult
}

sealed interface LibraryEvent {
    /** 列表变了。 */
    data class Docs(val place: PlaceID) : LibraryEvent
    data class Status(val place: PlaceID) : LibraryEvent

    /** 没取的附件取来了，用到它的地方可以重新画。 */
    data class Arrived(val place: PlaceID, val path: String) : LibraryEvent

    /** 这一篇在别处被改过，正开着的要并进来。 */
    data class Incoming(val doc: DocID) : LibraryEvent
}

/** 说得清楚的错误，`message` 直接给人看。 */
class Trouble(
    val code: Code,
    override val message: String,
    cause: Throwable? = null,
    val wait: Double? = null,
    val certificate: CertificateQuestion? = null,
) : Exception(message, cause) {
    /** `Offline` 是根本连不上，`Slow` 是连上了，等很久也没有回应。 */
    enum class Code { NotFound, Exists, InvalidName, NoPermission, ReadOnly, Offline, Slow, BadCredentials, BadServer, TooLarge, Unreadable, Other,

        /** 对面让歇一会儿再问。 */
        Busy,

        /** 对面没有空间了。 */
        Full,

        /** 系统不信对面的证书。 */
        Untrusted,

        /** 附件还没取到这台设备上。 */
        Away,

        /** 有字存不进这种编码。 */
        Unencodable,

        /** 人自己不要的，比如在网页上点了不同意。 */
        Cancelled,
    }

    /** 对面够不着，不是哪个文件的事。 */
    internal val isAway: Boolean get() = code == Code.Offline || code == Code.Slow
}

/** 放密码的地方。安卓上是系统的密钥库。 */
interface SecretStore {
    fun secret(name: String): String?

    /** 空的就是删掉。 */
    fun set(secret: String?, name: String)
}
