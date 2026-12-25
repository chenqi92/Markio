package com.welape.markio.library.git

import com.welape.markio.library.Batching
import com.welape.markio.library.CloudFolder
import com.welape.markio.library.Ignoring
import com.welape.markio.library.Ledger
import com.welape.markio.library.Paths
import com.welape.markio.library.Place
import com.welape.markio.library.Refused
import com.welape.markio.library.Remote
import com.welape.markio.library.RemoteFile
import com.welape.markio.library.RemoteListing
import com.welape.markio.library.RemoteTraits
import com.welape.markio.library.RemoteVersion
import com.welape.markio.library.Skipped
import com.welape.markio.library.Transport
import com.welape.markio.library.Trouble
import com.welape.markio.library.Web
import com.welape.markio.library.decodedPlace
import com.welape.markio.library.drives.Browsing
import com.welape.markio.library.signin.Key
import com.welape.markio.text.byCode
import java.time.ZonedDateTime
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import okhttp3.HttpUrl.Companion.toHttpUrl

/** 连接之前看一眼的仓库。 */
data class GitRepo(
    /** 补全了的：没写分支的，写上了默认的那一条。 */
    val origin: Place.Origin.Git,
    val branches: List<String>,
    /** 这条分支上有哪些文件夹。空的是这会儿列不出来，由人自己写。 */
    val folders: List<String>?,
)

/**
 * Git 仓库里的一条分支。自己说第 2 版协议，不靠本机装的 git。
 *
 * 文件的版本就是它的编号，编号又是内容的散列：内容一样不用取就知道，改过没有也不用猜。写、删、改名先放进篮子，
 * 一趟做完再合成一个提交推过去（[submit]）。
 */
internal class GitRemote(origin: Place.Origin.Git, read: GitAddress, private val key: Key, transport: Transport, private val now: () -> ZonedDateTime = ZonedDateTime::now) : Batching, Browsing {
    private val line = GitLine(read.address, origin.user.ifEmpty { read.user }, key, transport)
    private var origin = origin.copy(
        branch = origin.branch.ifEmpty { read.branch }, user = line.user,
        path = (if (origin.path.isNotEmpty() || origin.branch.isNotEmpty()) origin.path else read.folder).trim('/'),
    )
    private var ledger: Ledger? = null
    private var sight = GitSight(GitFormat.Sha1, null, null, emptyMap())

    /** 上面那个样子是真看过的，不是还没看。 */
    private var isSeen = false

    /** 认出来是大文件的条子，内容不在仓库里。 */
    private val pointers = HashSet<String>()

    /** 有新认出来的，还没记下。 */
    private var hasPointers = false
    private var rules = Ignoring.nothing
    private var marks = GitMarks("")
    private val reading = GitReading(line)
    private val basket = GitBasket()

    private val branch: String get() = GitWire.BRANCHES + origin.branch

    /** 不带账号：换个人登录，仓库还是那个仓库。末尾的 `.git` 写不写也是同一个。 */
    override val identity: String
        get() = line.address.toHttpUrl().let { url -> "git|${url.door}${url.encodedPath.removeSuffix(".git")}|${origin.branch}|${origin.path}" }

    override val settled: Place.Origin.Git
        get() {
            val name = origin.author.ifEmpty { origin.user.ifEmpty { line.address.toHttpUrl().encodedPathSegments[0].let { decodedPlace(it) ?: it }.removeSuffix(".git") } }
            return origin.copy(address = line.address, author = name, mail = origin.mail.ifEmpty { "$name@${line.host}" })
        }

    override val head: String? get() = sight.commit
    override val isExact: Boolean get() = true
    override val hasOwnTags: Boolean get() = true

    // 连上

    override suspend fun probe(isWriting: Boolean): RemoteTraits {
        line.forgetHome()
        val refs = line.refs(null)
        settle(refs)
        refs.tip(origin.branch)
        // 看一眼让不让写。真写要多出一个提交，不试。
        if (isWriting) line.greetForPush()
        return RemoteTraits(guardsWrites = true, guardsRemoval = true, canMove = true, guardsNewMove = true, guardsMove = true, tellsTag = true, isBatched = true)
    }

    /** 定下是哪条分支、哪个文件夹。 */
    private fun settle(refs: GitRefs) {
        if (origin.branch.isEmpty()) {
            origin = origin.copy(branch = refs.default)
            return
        }
        fun has(name: String) = GitWire.BRANCHES + name in refs.branches
        if (has(origin.branch) || refs.branches.isEmpty()) return
        // 从网址里抄来的，分支名字里可能也有斜杠。
        val rest = origin.path.split('/').filter { it.isNotEmpty() }
        var name = origin.branch
        for ((count, part) in rest.withIndex()) {
            name = "$name/$part"
            if (!has(name)) continue
            origin = origin.copy(branch = name, path = rest.drop(count + 1).joinToString("/"))
            return
        }
        throw GitRefs.missing(origin.branch)
    }

    /** 有哪些分支、哪些文件夹可以挑。 */
    suspend fun survey(): GitRepo {
        line.forgetHome()
        val refs = line.refs(null)
        settle(refs)
        val folders = try {
            folders(refs.branches[branch])
        } finally {
            tidy()
        }
        return GitRepo(settled, refs.branches.keys.map { it.substring(GitWire.BRANCHES.length) }.sortedWith(byCode), folders)
    }

    override suspend fun folders(): List<CloudFolder> {
        line.forgetHome()
        val refs = line.refs(null)
        settle(refs)
        val tip = refs.branches[branch] ?: return emptyList()
        if (!line.home!!.canFilter) {
            throw Trouble(Trouble.Code.Other, "这台服务器不会只给目录，仓库里的文件夹要自己写")
        }
        return try {
            sight = see(tip)
            val start = if (origin.path.isEmpty()) {
                sight.root
            } else {
                val found = sight.find(origin.path)
                if (found != null && found.isFolder) found.id
                else throw Trouble(Trouble.Code.NotFound, "仓库里没有“${origin.path}”这个文件夹")
            }
            sight.entries(start ?: return emptyList()).orEmpty()
                .mapNotNull { entry ->
                    val name = entry.text
                    if (entry.isFolder && name != null && !Skipped.hides(name) && Paths.isSound(name)) name else null
                }
                .sortedWith(byCode)
                .map(::cloudFolder)
        } finally {
            tidy()
        }
    }

    override suspend fun makeFolder(name: String): CloudFolder {
        if (name.isEmpty() || '/' in name || !Paths.isSound(name)) {
            throw Trouble(Trouble.Code.InvalidName, if (name.isEmpty()) "要有个名字" else "“$name”不能当文件夹的名字")
        }
        if (folders().any { Paths.same(it.name, name) }) {
            throw Trouble(Trouble.Code.Exists, "已经有“$name”了")
        }
        return cloudFolder(name)
    }

    private fun cloudFolder(name: String): CloudFolder =
        CloudFolder(name, settled.copy(path = Paths.join(origin.path, name)))

    /** 说不上来的是空的：不会只给目录的，看一眼就要把整个仓库取下来；太大的列不完。都不耽误连上。 */
    private suspend fun folders(tip: String?): List<String>? {
        if (!line.home!!.canFilter && tip != null) return null
        return try {
            sight = see(tip)
            val folders = ArrayList<String>()
            walk(sight.root) { path, entry, why -> if (entry.isFolder && why == null) folders += path }
            folders.sortedWith(byCode)
        } catch (trouble: Trouble) {
            if (trouble.code == Trouble.Code.TooLarge) null else throw trouble
        }
    }

    // 目录

    override fun use(ledger: Ledger) {
        if (this.ledger === ledger) return
        this.ledger = ledger
        line.recall(ledger.fact(HOME)?.let(GitLine.Home::read)) { ledger.setFact(HOME, it.written()) }
        pointers.clear()
        ledger.fact(POINTERS)?.split('\n')?.let(pointers::addAll)
        reading.huge.clear()
        ledger.fact(HUGE)?.split('\n')?.let(reading.huge::addAll)
        val home = line.home ?: return
        rules = Ignoring(rest(ledger, RULES))
        marks = GitMarks(rest(ledger, MARKS))
        val commit = ledger.fact(COMMIT)
        sight = GitSight(home.talents.format, commit, ledger.fact(ROOT), ledger.trees())
        // 账本里缺了一棵的，当成没看过，重新取一遍。
        isSeen = commit != null && sight.isWhole()
        if (commit != null && !isSeen) sight = GitSight(home.talents.format, null, null, emptyMap())
    }

    override suspend fun list(): RemoteListing = try {
        // 放不下的，应用重开过也不自己再拉一遍：等多久都一样，人点了才试。
        ledger?.fact(OVERFULL)?.let { throw Trouble(Trouble.Code.TooLarge, it) }
        gather()
    } catch (trouble: Trouble) {
        if (trouble.code == Trouble.Code.TooLarge) ledger?.setFact(OVERFULL, trouble.message)
        throw trouble
    }

    private suspend fun gather(): RemoteListing {
        drop()
        reading.clear()
        // 几百个条子一起记，不认出一个就落一次盘。
        if (hasPointers) ledger?.setFact(POINTERS, pointers.joinToString("\n"))
        hasPointers = false
        jot()
        val commit = tip()
        if (!isSeen || commit != sight.commit || sight.format != line.home!!.talents.format) {
            sight = see(commit)
            isSeen = true
            remember()
        }
        learn()
        return listed()
    }

    private fun jot() {
        if (!reading.hasNews) return
        reading.hasNews = false
        ledger?.setFact(HUGE, reading.huge.joinToString("\n"))
    }

    /** 取来的都还回去。 */
    override fun tidy() {
        reading.clear()
        jot()
    }

    override fun lighten() {
        reading.huge.clear()
        ledger?.setFact(HUGE, null)
        ledger?.setFact(OVERFULL, null)
    }

    /** 这条分支现在在哪个提交上。一个提交都没有的是空的。 */
    private suspend fun tip(): String? {
        val refs = line.refs(origin.branch)
        // 只问这一条的没有，再问全部：是整个仓库都空着，还是只有这条分支没了？
        return refs.branches[branch] ?: line.refs(null).tip(origin.branch)
    }

    private suspend fun see(commit: String?): GitSight {
        val format = line.home!!.talents.format
        if (commit == null) return GitSight(format, null, null, emptyMap())
        val have = sight.commit?.takeIf { sight.format == format }
        if (have != null) {
            try {
                fetch(commit, have)?.let { return it }
            } catch (trouble: Trouble) {
                // 对面可能已经没有上次那个提交了，从头要一遍。
                if (trouble.code != Trouble.Code.BadServer) throw trouble
            }
        }
        return fetch(commit, null) ?: throw Trouble(Trouble.Code.BadServer, "服务器给的目录不全")
    }

    /** 取这个提交的目录。拼不齐的是空的。 */
    private suspend fun fetch(commit: String, have: String?): GitSight? {
        val talents = line.home!!.talents
        val known = if (have == null) emptyMap() else sight.objects
        val pack = line.fetch(GitWire.askFetch(talents, listOf(commit), have, onlyFolders = talents.canFilter)) { id -> known[id]?.let { GitItem("tree", it) } }
        var found: GitSight? = null
        try {
            found = pack.commits[commit]?.let { GitSight(talents.format, commit, GitCommit.treeOf(it), known + pack.trees).trimmed() }
        } finally {
            if (found == null) pack.close()
        }
        // 对面不会只给目录，跟着来的文件这一趟留着用。
        if (found != null) reading.keep(pack)
        return found
    }

    override suspend fun landed(ids: Set<String>, since: String?): Set<String> {
        val tip = sight.commit
        // 接在同一个后面的，最多成了一个。
        if (tip == null || tip in ids || !line.home!!.talents.canFilter) return ids.filterTo(HashSet()) { it == tip }
        return try {
            line.fetch(GitWire.askHistory(line.home!!.talents, tip, since), most = MOST_HISTORY).use { pack -> ids.filterTo(HashSet()) { it in pack.commits } }
        } catch (trouble: Trouble) {
            // 断了的下次再问。不会答的、历史太长的，照着字去认。
            if (trouble.isAway || trouble.code == Trouble.Code.BadCredentials) throw trouble
            emptySet()
        }
    }

    private fun remember() {
        val ledger = ledger ?: return
        ledger.together {
            ledger.setTrees(sight.objects)
            ledger.setFact(COMMIT, sight.commit)
            ledger.setFact(ROOT, sight.root)
        }
    }

    /** 最外面那两份规矩变了就重新取。 */
    private suspend fun learn() {
        for ((name, fact) in listOf(".gitignore" to RULES, ".gitattributes" to MARKS)) {
            val id = sight.find(name)?.takeIf { it.isFile }?.id
            if (id == ledger?.fact(fact)?.substringBefore('\n')) continue
            val text = if (id == null) "" else reading.blob(id).let { if (it.size > MOST_RULES) throw Web.tooLarge("仓库里的 $name ") else String(it) }
            if (fact == RULES) rules = Ignoring(text) else marks = GitMarks(text)
            ledger?.setFact(fact, id?.let { "$it\n$text" })
        }
    }

    /** 从 `start` 一级一级往下看，看到一项叫一次。不碰的说明原因，也不往里走。 */
    private suspend fun walk(start: String?, found: (path: String, entry: GitEntry, why: String?) -> Unit) {
        val context = currentCoroutineContext()
        var count = 0
        fun go(id: String, folder: String, level: Int) {
            context.ensureActive()
            for (entry in sight.entries(id).orEmpty()) {
                if (++count > GitTree.MOST) throw GitTree.tooMany()
                val name = entry.text ?: GitWire.plain(String(entry.name))
                if (Skipped.hides(name)) continue
                val why = when {
                    entry.text == null -> "名字不是 UTF-8，没有动它"
                    !Paths.isSound(name) -> "“$name”这个名字放不进文件夹"
                    entry.isFolder && level == MOST_LEVELS -> "套得太深，没有动它"
                    else -> null
                }
                val path = Paths.join(folder, name)
                found(path, entry, why)
                if (entry.isFolder && why == null) go(entry.id, path, level + 1)
            }
        }
        if (start != null) go(start, "", 1)
    }

    private suspend fun listed(): RemoteListing {
        val listing = RemoteListing(isWhole = true)
        val start = if (origin.path.isEmpty()) sight.root else sight.find(origin.path)?.let {
            if (it.isFolder) it.id else throw Trouble(Trouble.Code.NotFound, "仓库里的“${origin.path}”不是文件夹")
        }
        walk(start) { path, entry, unfit ->
            val why = unfit ?: when {
                entry.isFolder -> null
                entry.mode == GitEntry.LINK -> "对面是一个链接，没有动它"
                !entry.isFile -> "对面是另一个仓库，没有动它"
                entry.id in pointers -> "对面放在 Git LFS 里，没有动它"
                else -> null
            }
            if (why != null) {
                // 看不懂的名字，几个可能写出来一样。
                generateSequence(1) { it + 1 }.map { if (it == 1) path else "$path $it" }.first { it !in listing.unseen }.let { listing.unseen[it] = why }
            } else if (entry.isFile) {
                listing.files += RemoteFile(path, RemoteVersion(entry.id, isSettled = true, hash = entry.id))
            }
        }
        return listing
    }

    override fun hashOf(data: ByteArray): String = sight.format.id("blob", data)

    /** 要写进仓库里的位置。 */
    private fun full(path: String): String = Paths.join(origin.path, path)

    override fun ignores(path: String): Boolean = rules.holds(full(path))

    override suspend fun look(path: String): RemoteVersion? = sight.find(full(path))?.takeIf { it.isFile }?.let { RemoteVersion(it.id, isSettled = true) }

    // 取

    override fun expect(files: List<RemoteFile>) = reading.expect(files)

    override suspend fun read(path: String, listed: RemoteVersion?): Remote.Read {
        val id = listed?.tag ?: sight.find(full(path))?.id ?: throw Refused.Changed()
        val data = reading.blob(id)
        if (GitPointer.size(data) == null) return Remote.Read(data, RemoteVersion(id, size = data.size.toLong(), isSettled = true))
        synchronized(pointers) {
            pointers += id
            hasPointers = true
        }
        // 再列一遍，它就归到“说不清的”里去了。
        throw Refused.Changed()
    }

    // 写回去：先攒着，再做成一个提交推过去

    /** 推上去以后就是这样。 */
    private var next: GitSight? = null

    override val load: Long get() = basket.load

    override fun weight(path: String): Long = basket.weight(full(path))

    override fun drop() {
        basket.clear()
        next = null
    }

    override fun objection(path: String, size: Long): Trouble? = when {
        size > LARGEST -> Trouble(Trouble.Code.TooLarge, "超过 ${LARGEST shr 20} MB，Git 仓库放不下")
        marks.isLfs(full(path)) -> Trouble(Trouble.Code.Other, "仓库里写明了这种文件要放进 Git LFS，这里还不会放")
        else -> null
    }

    override suspend fun write(data: ByteArray, path: String, old: RemoteVersion?, traits: RemoteTraits): RemoteVersion {
        val id = hashOf(data)
        // 仓库里别处就有一样的，写上编号就行，不用再传一遍。
        basket.put(sight, full(path), old, id, data.takeIf { !sight.hasFile(id) })
        return RemoteVersion(id, size = data.size.toLong(), isSettled = true)
    }

    override suspend fun remove(path: String, version: RemoteVersion, traits: RemoteTraits) = basket.remove(sight, full(path), version)

    override suspend fun move(from: String, to: String, version: RemoteVersion, traits: RemoteTraits): RemoteVersion {
        basket.move(sight, full(from), full(to), version)
        return version
    }

    override suspend fun submit(sending: (id: String) -> Unit): GitVerdict {
        val made = LinkedHashMap<String, ByteArray>()
        val changes = basket.changes()
        val root = sight.with(changes, made)
        // 改来改去又回到原样的，没有什么可推。
        if (root == sight.root) {
            next = sight
            return GitVerdict(true)
        }
        val (put, gone) = changes.entries.partition { it.value.id != null }.let { (put, gone) -> put.map { it.key } to gone.map { it.key } }
        val (old, fresh) = put.partition { sight.find(it) != null }
        val about = settled
        val commit = GitCommit(root, sight.commit, about.author, about.mail, now(), GitMessage.of(old, fresh, gone)).bytes()
        val id = sight.format.id("commit", commit)
        next = GitSight(sight.format, id, root, sight.objects + made).trimmed() ?: throw Trouble(Trouble.Code.BadServer, "手上的目录不全，下次再来")

        // 先看看分支还在不在原处，省得白传一趟。
        val (refs, offered) = line.greetForPush()
        if (refs[branch] != sight.commit) return GitVerdict(false, isMoved = true)
        val cargo = Packing(sight.format, GitWire.askPush(sight.format, branch, sight.commit, id, offered))
        cargo.add(GitItem("commit", commit))
        for (tree in made.values) cargo.add(GitItem("tree", tree))
        basket.pack(cargo)
        sending(id)
        val verdict = line.push(cargo, branch)
        // 没等到回音，去看看分支头是不是我们的提交。
        return if (verdict.isTaken == null && tip() == id) GitVerdict(true) else verdict
    }

    override fun accept() {
        sight = next ?: return
        remember()
        drop()
    }

    companion object {
        // 账本里的名字。
        private const val HOME = "git-home"
        private const val COMMIT = "git-commit"
        private const val ROOT = "git-root"
        private const val POINTERS = "git-pointers"
        private const val HUGE = "git-huge"

        /** 大得放不下，那时候说的话。 */
        const val OVERFULL = "git-overfull"
        private const val RULES = "git-ignore"
        private const val MARKS = "git-attributes"

        /** 最多列 [GitTree.MOST] 项、这么多层。同一棵小树套着放，几 KB 就说得出上亿个文件。 */
        private const val MOST_LEVELS = 100

        /** 问历史的时候最多收这么多，再长就不问了。 */
        private const val MOST_HISTORY = 32L shl 20

        /** 那两份规矩要整个拿在手上，还要一条一条拆开。 */
        private const val MOST_RULES = 1 shl 20

        /** 再大的不推：GitHub 拒收 100 MB 的，Gitee 只收 50 MB。 */
        const val LARGEST = 50L shl 20

        /** 记着的规矩，第一行是它的编号，后面是原文。 */
        private fun rest(ledger: Ledger, fact: String): String = ledger.fact(fact)?.substringAfter('\n', "").orEmpty()

        /** 不用连网也知道哪些是不推的。不是 Git 的都不算。 */
        fun ignoring(ledger: Ledger): (String) -> Boolean {
            val text = rest(ledger, RULES)
            val folder = ledger.fact("identity")?.split('|', limit = 4)?.getOrNull(3)
            if (text.isEmpty() || folder == null) return { false }
            val rules = Ignoring(text)
            return { path -> rules.holds(Paths.join(folder, path)) }
        }
    }
}
