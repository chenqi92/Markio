package com.welape.markio.library.git

import com.welape.markio.library.Trouble
import java.io.ByteArrayOutputStream

/** 对面会什么。 */
internal data class GitTalents(
    val format: GitFormat,
    /** 能不能只要目录，不要里面的文件。 */
    val canFilter: Boolean,
    /** 一个提交都没有的仓库，也说得出默认分支叫什么。 */
    val tellsUnborn: Boolean,
)

/** 仓库里有哪些分支，各在哪个提交上。 */
internal class GitRefs(
    /** 默认的那一条，`refs/heads/` 开头。对面没说是空的。 */
    val head: String?,
    /** 默认的那一条还没有提交。 */
    val isUnborn: Boolean, val branches: Map<String, String>,
) {
    /** 没说要哪一条的时候看哪一条。 */
    val default: String
        get() {
            if (head?.startsWith(GitWire.BRANCHES) == true) return head.substring(GitWire.BRANCHES.length)
            val all = branches.keys.map { it.substring(GitWire.BRANCHES.length) }.sorted()
            return listOf("main", "master").firstOrNull { it in all } ?: all.firstOrNull() ?: "main"
        }

    /**
     * 这条分支在哪个提交上，一个提交都没有的仓库是空的。
     *
     * 别的分支还在、只有它没了的要报错：绝不能当成文件都删了，HEAD 还指着它也不算数。
     */
    fun tip(branch: String): String? = branches[GitWire.BRANCHES + branch] ?: if (branches.isEmpty()) null else throw missing(branch)

    companion object {
        fun missing(branch: String) = Trouble(Trouble.Code.NotFound, "对面没有“$branch”这条分支")
    }
}

/** 推过去以后对面怎么说。 */
internal class GitVerdict(
    /** 收了没有，空的是没说完，成没成都有可能。 */
    val isTaken: Boolean?,
    /** 没收的原话。 */
    val say: String = "",
    /** 服务器顺带说的，常常比那一句明白。 */
    val aside: String = "",
    /** 别人先写了，和让不让写没有关系。 */
    val isMoved: Boolean = false,
    /** 说不清成没成的，是出了什么岔子。 */
    val why: Trouble? = null,
) {
    /** 几个人同时写的时候才会说的话。多等几次，不急着当成不让写。 */
    val isRace: Boolean get() = say.has("lock", "fetch first", "non-fast-forward", "stale", "already exists", "atomic", "failed to update ref")

    /**
     * 明说了是不让写。盘满了、内部出错这些过一会儿自己会好，不能就此改成只收，等人来点。
     * 钩子自己连不上里面的服务，也会说成是它拒收的。
     */
    val isPolicy: Boolean
        get() = say.has("declin", "protected", "violat", "permission", "permitted", "not allowed", "denied", "deny", "prohibit", "forbid", "refus", "checked out", "read-only", "read only") &&
            !say.has("unpack", "internal server error", "internal error") &&
            !aside.has("internal error", "internal server error", "internal api", "unreachable", "unavailable", "timed out", "timeout", "try again")

    private fun String.has(vararg words: String) = words.any { contains(it, ignoreCase = true) }

    /** 给人看的一句。 */
    val words: String get() = listOf(say, aside).filter { it.isNotEmpty() }.joinToString("；")
}

/** 跟 git 服务器说话的几样：要什么怎么写，回的怎么读。只管字节，不碰网络。 */
internal object GitWire {
    const val BRANCHES = "refs/heads/"
    private const val SERVICE = "# service="

    // 会什么

    /** 头一次打招呼的回应。只会老协议的说清楚。 */
    fun greeting(body: ByteArray): GitTalents {
        val lines = ArrayList<String>()
        greeted(body, lines::add)
        if (lines.firstOrNull() != "version 2") throw Trouble(Trouble.Code.BadServer, "这台 Git 服务器太旧，不会第 2 版协议")
        val format = lines.firstOrNull { it.startsWith("object-format=") }?.substringAfter('=') ?: "sha1"
        val fetch = lines.firstOrNull { it.startsWith("fetch=") }.orEmpty().split('=', ' ')
        val refs = lines.firstOrNull { it.startsWith("ls-refs=") }.orEmpty()
        return GitTalents(GitFormat.named(format) ?: throw Trouble(Trouble.Code.BadServer, "没见过的仓库格式“${plain(format)}”"), "filter" in fetch, "unborn" in refs)
    }

    /** 有内容的那几行，一行一行交给 `take`，不都留在手上。对面说不行的，就在这里报出来。返回最后停在哪一种记号上。 */
    private fun each(body: ByteArray, take: (String) -> Unit): Packet.Mark? {
        var last: Packet.Mark? = null
        val reader = PacketReader { packet ->
            last = packet.mark
            if (packet.mark == null) {
                check(packet)
                take(packet.line)
            }
        }
        reader.feed(body)
        if (!reader.isWhole) throw PacketReader.broken()
        return last
    }

    /** 打招呼的回应，除了开头那一段“# service=…”。 */
    private fun greeted(body: ByteArray, take: (String) -> Unit) {
        var isFirst = true
        try {
            each(body) { line -> if (!isFirst || !line.startsWith(SERVICE)) take(line).also { isFirst = false } }
        } catch (trouble: Trouble) {
            if (looksRight(body)) throw trouble
            throw Trouble(Trouble.Code.BadServer, "这个地址不是 Git 仓库")
        }
    }

    private fun looksRight(body: ByteArray): Boolean = body.size >= 4 && (0 until 4).all { body[it].toInt().toChar().let { sign -> sign in '0'..'9' || sign in 'a'..'f' } }

    fun check(packet: Packet) {
        if (packet.startsWith("ERR ")) throw said(packet.line.substring(4))
    }

    private const val SAYING = "服务器说："

    fun said(words: String) = Trouble(Trouble.Code.BadServer, SAYING + plain(words))

    /** 是对面明说的，不是网络断了、回应坏了。 */
    fun isSaid(trouble: Trouble): Boolean = trouble.message.startsWith(SAYING)

    /** 服务器说的话是外面来的，去掉控制符，太长的截断。 */
    fun plain(words: String): String {
        val clean = words.split(' ', '\n', '\r', '\t').map { word -> word.filter { !it.isISOControl() } }.filter { it.isNotEmpty() }.joinToString(" ")
        return if (clean.length <= 300) clean else clean.take(300) + "…"
    }

    // 有哪些分支

    /** `branch` 空的是全部。 */
    fun askRefs(talents: GitTalents, branch: String?): ByteArray = ByteArrayOutputStream().apply {
        line("command=ls-refs")
        line("object-format=${talents.format.label}")
        put(Packet.Mark.Split)
        line("symrefs")
        if (talents.tellsUnborn) line("unborn")
        line("ref-prefix HEAD")
        line("ref-prefix $BRANCHES${branch.orEmpty()}")
        put(Packet.Mark.End)
    }.toByteArray()

    fun readRefs(body: ByteArray, format: GitFormat): GitRefs {
        var head: String? = null
        var isUnborn = false
        val all = LinkedHashMap<String, String>()
        val last = each(body) { line ->
            val parts = line.split(' ')
            if (parts.size < 2 || parts[0] != "unborn" && !format.isId(parts[0])) throw Trouble(Trouble.Code.BadServer, "服务器给的分支看不懂")
            if (parts[1] == "HEAD") {
                head = parts.drop(2).firstOrNull { it.startsWith("symref-target:") }?.substringAfter(':')
                isUnborn = parts[0] == "unborn"
            } else if (parts[1].startsWith(BRANCHES)) {
                all[parts[1]] = parts[0]
            }
        }
        // 没有收尾的就是没说完。照着做的话，会以为分支没了。
        if (last != Packet.Mark.End) throw PacketReader.broken()
        return GitRefs(head, isUnborn, all)
    }

    // 取东西

    /**
     * `have` 是手上已经有的那个提交，对面只给变了的。`isWhole` 是要的是提交，不是单独几个文件。`onlyFolders` 是只要目录，不要里面的文件。
     */
    fun askFetch(talents: GitTalents, want: List<String>, have: String? = null, isWhole: Boolean = true, onlyFolders: Boolean = false): ByteArray = ByteArrayOutputStream().apply {
        line("command=fetch")
        line("object-format=${talents.format.label}")
        put(Packet.Mark.Split)
        for (id in want) line("want $id")
        if (have != null) {
            line("shallow $have")
            line("have $have")
        }
        if (isWhole) line("deepen 1")
        if (onlyFolders) line("filter blob:none")
        // 不说 thin-pack：说了它会照着手上没有的东西拼。
        for (word in listOf("no-progress", "ofs-delta", "done")) line(word)
        put(Packet.Mark.End)
    }.toByteArray()

    /** 从 `since` 到 `tip` 之间的那些提交，目录和文件都不要。`since` 空的是从头。 */
    fun askHistory(talents: GitTalents, tip: String, since: String?): ByteArray = ByteArrayOutputStream().apply {
        line("command=fetch")
        line("object-format=${talents.format.label}")
        put(Packet.Mark.Split)
        line("want $tip")
        if (since != null) line("have $since")
        line("filter tree:0")
        for (word in listOf("no-progress", "ofs-delta", "done")) line(word)
        put(Packet.Mark.End)
    }.toByteArray()

    /** 取来的回应一边收一边拆，包里的放进 `spool`。没有包、断在半截、对面中途说不行的，都要报错。 */
    class Unwrapping(private val spool: Spool) {
        private var isPack = false
        private var isEnded = false
        private val reader = PacketReader(::hear)

        fun feed(bytes: ByteArray, count: Int = bytes.size) = reader.feed(bytes, count)

        fun finish() {
            if (!isPack || !isEnded || !reader.isWhole) throw PacketReader.broken()
        }

        private fun hear(packet: Packet) {
            if (packet.mark != null) {
                isEnded = isPack && packet.mark == Packet.Mark.End
                return
            }
            check(packet)
            if (!isPack) {
                isPack = packet.line == "packfile"
                return
            }
            isEnded = false
            if (packet.data.isEmpty()) return
            when (packet.data[0].toInt()) {
                1 -> spool.write(packet.data, 1)
                2 -> Unit
                3 -> throw said(String(packet.data, 1, packet.data.size - 1))
                else -> throw Trouble(Trouble.Code.BadServer, "服务器的回应看不懂")
            }
        }
    }

    // 推过去

    /** 推之前打招呼的回应：现在各条分支在哪里，它会什么。别的（标签、合并请求）可能有几万个，不留。 */
    fun readPushing(body: ByteArray): Pair<Map<String, String>, Set<String>> {
        val refs = HashMap<String, String>()
        val talents = HashSet<String>()
        greeted(body) { line ->
            if (line.startsWith("shallow ") || line == "version 1") return@greeted
            val parts = line.split('\u0000', limit = 2)
            if (parts.size > 1) talents += parts[1].split(' ').filter { it.isNotEmpty() }
            val names = parts[0].split(' ')
            if (names.size == 2 && names[1].startsWith(BRANCHES)) refs[names[1]] = names[0]
        }
        return refs to talents
    }

    /**
     * 把 `branch` 从 `old` 换到 `now`。旧的写明了，对面已经不是它就不收，绝不强推。包接在这几句后面。
     *
     * 新提交接着的就是 `old`，我们手上没有它的过去，要说一声。`offered` 是对面说它会的，写了别的它就不理了。
     */
    fun askPush(format: GitFormat, branch: String, old: String?, now: String, offered: Set<String>): ByteArray = ByteArrayOutputStream().apply {
        if (old != null) line("shallow $old")
        val words = listOf("report-status", "side-band-64k", "object-format=${format.label}").filter { it in offered }
        pack("${old ?: format.zero} $now $branch\u0000 ${words.joinToString(" ")}".toByteArray())
        put(Packet.Mark.End)
    }.toByteArray()

    /** 推完的回应。断在半截的照听到的算，什么都没听清就是不知道。 */
    fun readPushed(body: ByteArray, branch: String): GitVerdict {
        val report = ByteArrayOutputStream()
        val aside = ByteArrayOutputStream()
        var hasBands: Boolean? = null
        for (packet in PacketReader.scan(body).first) {
            if (packet.mark != null || packet.data.isEmpty()) continue
            val band = packet.data[0].toInt()
            if (hasBands == null) hasBands = band in 1..3
            // 没分道的老服务器，里外是一样的包。
            if (!hasBands) report.pack(packet.data) else (if (band == 1) report else aside).write(packet.data, 1, packet.data.size - 1)
        }
        val words = aside(String(aside.toByteArray()))
        var unpacked = ""
        for (packet in PacketReader.scan(report.toByteArray()).first) {
            val line = packet.line
            if (line.startsWith("unpack ")) unpacked = line.substring(7)
            if (line == "ok $branch") return GitVerdict(true)
            if (line.startsWith("ng $branch")) return GitVerdict(false, plain(line.substring(3 + branch.length)), words)
        }
        // 包都没解开，就不会有哪条分支动过。
        return if (unpacked.isEmpty() || unpacked == "ok") GitVerdict(null) else GitVerdict(false, plain(unpacked), words)
    }

    /** 服务器顺带说的，去掉进度条和一行行的装饰。 */
    private fun aside(text: String): String =
        plain(text.split('\n').map { it.substringAfterLast('\r').trim().removePrefix("error: ") }.filter { line -> line.any(Char::isLetterOrDigit) }.joinToString("\n"))
}
