package com.welape.markio.library

import com.welape.markio.library.git.GitRepo
import com.welape.markio.library.signin.DeviceCode
import com.welape.markio.library.signin.Grant
import com.welape.markio.library.signin.Service
import com.welape.markio.text.Glob
import com.welape.markio.text.Heading
import com.welape.markio.text.Query
import com.welape.markio.text.TextCodec
import java.io.OutputStream
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.SharedFlow

/** 所有来源合成的一个库。文件是原件，目录和索引丢了可以重建。 */
interface Library {
    val events: SharedFlow<LibraryEvent>
    suspend fun places(): List<Place>
    suspend fun status(place: PlaceID): PlaceStatus

    /** 在应用自己的地方开一处来源。 */
    suspend fun addOwn(name: String): Place
    suspend fun addFolder(tree: String, name: String): Place

    /** 连得上才加进来，密码不对、地址不通都会抛 [Trouble]。 */
    suspend fun addRemote(name: String, origin: Place.Origin, secret: String): Place

    /** 给连着服务器的改地址、换密码，编号不变。`secret` 空着就是不改。先连上试一遍，不成就抛，还是老样子。 */
    suspend fun reconnect(place: PlaceID, origin: Place.Origin, secret: String, isSamePlace: Boolean = false)

    /** 换了地址以后，先问是不是还是原来那一处。 */
    suspend fun likeness(place: PlaceID, origin: Place.Origin, secret: String): Likeness

    /** 改这一处在这台设备上的同步设置。两边的文件都不动。 */
    suspend fun setHabits(place: PlaceID, habits: Habits)

    /** 这一处里已知的文件夹，给设置页摆出来点着勾。 */
    suspend fun knownFolders(place: PlaceID): List<FolderChoice>

    /** 点开才取的附件，现在就取下来。 */
    suspend fun fetch(path: String, place: PlaceID, progress: (Fetched) -> Unit = {}) = fetch(listOf(path), place, progress)
    suspend fun fetch(paths: List<String>, place: PlaceID, progress: (Fetched) -> Unit = {})

    /** 只发模式下，专门去对面把指定路径或文件夹取回来一次。 */
    suspend fun reclaim(prefix: String, place: PlaceID): Int

    /** 人核对过指纹，就认这一台主机的这张自签证书。 */
    suspend fun trust(certificate: ServerCertificate, host: String, port: Int)
    suspend fun trustedCertificate(place: PlaceID): ServerCertificate?
    suspend fun untrustCertificate(place: PlaceID)

    /** 同步记录：每趟一行、单趟明细，以及整份脱敏文本导出。 */
    suspend fun syncLog(place: PlaceID, most: Int = 200, before: Long? = null): List<SyncPass>
    suspend fun syncSteps(place: PlaceID, pass: SyncPass): List<SyncStep>
    suspend fun syncLogText(place: PlaceID): String

    /** 自己设备之间直连的正本开关、六位码配对与已配对设备管理。 */
    suspend fun startPeerHost(place: PlaceID, port: Int = 0): PeerHostSnapshot = throw Trouble(Trouble.Code.Other, "不支持正本直连服务")
    suspend fun stopPeerHost(place: PlaceID): PeerHostSnapshot = PeerHostSnapshot()
    suspend fun peerHostStatus(place: PlaceID): PeerHostSnapshot = PeerHostSnapshot()
    suspend fun openPeerPairing(place: PlaceID, port: Int = 0): PeerHostSnapshot = throw Trouble(Trouble.Code.Other, "不支持正本直连服务")
    suspend fun closePeerPairing(place: PlaceID): PeerHostSnapshot = PeerHostSnapshot()
    suspend fun approvePeerPairing(place: PlaceID, session: String, matched: Boolean): PeerHostSnapshot = throw Trouble(Trouble.Code.Other, "不支持正本直连服务")
    suspend fun removePairedPeer(spki: String, place: PlaceID): PeerHostSnapshot = PeerHostSnapshot()
    suspend fun beginPeerPairing(host: String, expectedSpki: String? = null, ticket: String = ""): PeerPairingSession =
        throw Trouble(Trouble.Code.Other, "不支持设备配对")
    suspend fun confirmPeerPairing(pairing: PeerPairingSession, matched: Boolean): Place.Origin.Peer? =
        throw Trouble(Trouble.Code.Other, "不支持设备配对")

    /** 用户选的文件夹换到 [tree] 的话，原来的文档有几篇在那里找得到。换之前先问，什么都不动。 */
    suspend fun overlap(place: PlaceID, tree: String): Overlap

    /** 给用户选的文件夹换个位置，编号不变，以前的版本都还在。 */
    suspend fun relocate(place: PlaceID, tree: String)

    /**
     * 把应用自己建的那一处整个搬进用户选的文件夹，编号不变，历史和回收站都还在。先抄过去核对好再换，最后才清旧的。
     *
     * 搬的时候照样能写，做到第几件在状态里。中途取消、断了，都还在原来的地方，再叫一次接着来。
     * 那边已经有同名、内容不一样的文件就抛 `Exists`，一个都不动。
     */
    suspend fun rehome(place: PlaceID, tree: String)
    suspend fun rename(place: PlaceID, name: String)
    suspend fun setReadOnly(place: PlaceID, isReadOnly: Boolean)

    /** 断开。原来的文件都不动。 */
    suspend fun remove(place: PlaceID)
    suspend fun refresh(place: PlaceID)

    /** 写过、还没传出去的有几个，断开之前问一声。不同步的来源是零。 */
    suspend fun unsent(place: PlaceID): Int

    /** 对面不让写、改成只收了的来源，再试一次能不能写。 */
    suspend fun retry(place: PlaceID)

    // 登录。换来的 [Grant.secret] 当密码交给 addRemote、reconnect，看仓库、连上用同一份就行，中间换过令牌也认得

    /** 去网页上登录，返回要用系统浏览器打开的地址。名单里没有编号的，`app` 是人填自己登记的。`redirect` 是回来的地址，名单里写得全的不用给。 */
    suspend fun signIn(service: Service, app: String = "", redirect: String? = null): String

    /** 从网页上回来了，带着这个地址。应用被系统收走过也接得上。不是这一次发起的、早就用过的是空的，不用管；点了不同意的抛 [Trouble]。 */
    suspend fun signedIn(address: String): Grant?

    /** 到网页上去填几位字的那种登录，先要这几位。 */
    suspend fun askCode(service: Service, app: String = ""): DeviceCode

    /** 等人在网页上填好那几位。不想等了取消就行，几位字还能接着用 [waitingCode] 找回来。 */
    suspend fun signIn(code: DeviceCode): Grant

    /** 显示过、还没填好也没过期的那几位字。应用被系统收走以后回来，接着等它。 */
    suspend fun waitingCode(): DeviceCode?

    /** 登录好了、还没用来连上的那一份。应用被系统收走以后回来，页面从这里接着。 */
    suspend fun freshGrant(): Grant?

    /** 不登了，登好了的也不要了。 */
    suspend fun forgetSignIn()

    /** 连接之前看看这个仓库：有哪些分支，这条分支上有哪些文件夹。地址先用 [com.welape.markio.library.git.GitAddress.read] 认一遍。 */
    suspend fun survey(origin: Place.Origin.Git, secret: String): GitRepo

    /** 连上之前一层一层点着挑文件夹。挑进下一层时把那一层的 [CloudFolder.origin] 再给过来；挑好了拿它去 [addRemote]。 */
    suspend fun folders(origin: Place.Origin, secret: String): List<CloudFolder>
    suspend fun makeFolder(name: String, origin: Place.Origin, secret: String): CloudFolder
    suspend fun folders(origin: Place.Origin, place: PlaceID): List<CloudFolder>
    suspend fun makeFolder(name: String, origin: Place.Origin, place: PlaceID): CloudFolder

    /** 对面少了一大批，是不是真删了由人来答。 */
    suspend fun answerHeld(place: PlaceID, isGone: Boolean)

    suspend fun docs(): List<DocCard>
    suspend fun create(place: PlaceID, folder: String, name: String, text: String): DocCard

    /**
     * 打开一篇，或者打开过的文字文件。`isQuiet` 是不算“最近打开过”，换掉正开着的那一份时用。
     *
     * 不是文字的、认不出编码的抛 `Unreadable`，太大的抛 `TooLarge`。
     */
    suspend fun open(id: DocID, isQuiet: Boolean = false): OpenedDoc

    /** 打开来源里的任何一个文字文件，文档也行。以后读、存、改名、以前的版本都用它的编号，和文档一样。`encoding` 是认不出来的时候人指定的。 */
    suspend fun open(path: String, place: PlaceID, encoding: TextCodec.Encoding? = null): OpenedDoc

    /** 从系统来的一个文件（“打开方式”、文件选择器）。在哪个来源里的就是那里的那一篇；都不在就单独打开，不看旁边有什么，也不在旁边留东西。 */
    suspend fun openFile(address: String): OpenedDoc

    /** 用别的编码重新读。这次打开应用期间都照它读，读不通抛 `Unreadable`。 */
    suspend fun reopen(id: DocID, encoding: TextCodec.Encoding): OpenedDoc

    /** 一个文件的编号。同一个文件每次都一样，改了名也还是它。 */
    suspend fun id(path: String, place: PlaceID): DocID

    /** 这个编号现在叫什么、在哪里，不读文件。标签页、退回来的时候用。不在了的是空的。 */
    suspend fun card(id: DocID): DocCard?

    /** 这一篇能不能写：来源设成只看不改的、断开了的都不能。变了会报一次 [LibraryEvent.Docs]。 */
    suspend fun isWritable(id: DocID): Boolean

    /**
     * `version` 是打开或上次存完时的那一版，磁盘上已经不是它就不写。
     *
     * `coding` 平常不用给，原来是什么编码还是什么编码；人选了别的才给，换行也照它统一。有字存不进去就抛 `Unencodable`，说得出是哪个字，什么也不写。
     */
    suspend fun save(id: DocID, text: String, version: String, coding: Coding? = null): SaveResult

    /** 存失败了（主动取消的不算）马上叫：整篇先留在应用自己这里。同一篇只留最后一份。 */
    suspend fun rescue(one: Rescue)

    /** 留着的底稿，最近写的在前。多了少了会报一次 [LibraryEvent.Docs]。 */
    suspend fun rescues(): List<Rescue>

    /** 存成了、不要了才叫。[save] 不会自己删：勾一下待办也是存，那时底稿里的字还没进去。 */
    suspend fun forgetRescue(id: DocID)

    /** 点了底稿那一行：打开那一篇，[OpenedDoc.rescue] 就是它。那一篇打不开了，就在第一个能写的来源里照原名新写一篇，打开它。 */
    suspend fun resume(one: Rescue): OpenedDoc

    /** 把底稿另存成一篇，放在 [place]，空着就是第一个能写的来源。写成了底稿就删掉。 */
    suspend fun rebuild(one: Rescue, place: PlaceID? = null): DocCard

    /** 和正写着的合不到一起，别处的那份放在旁边，名字里写明是冲突的。 */
    suspend fun setAside(id: DocID, text: String): DocCard

    /** 改名、挪地方，连着的链接一起改。返回改了几篇。 */
    suspend fun move(id: DocID, path: String): Int
    suspend fun trash(id: DocID)

    // 任何一个文件，不只文档。位置都是来源里的相对路径

    /** 一处来源的全部文件。刚打开应用时先给上次记得的，看完磁盘会报 [LibraryEvent.Docs]，再来要一份就全了。 */
    suspend fun tree(place: PlaceID): FileTree

    /** 改名、挪地方，引用它的链接一起改。文档的扩展名没写就用原来的。 */
    suspend fun move(path: String, goal: String, place: PlaceID): Moved
    suspend fun trash(path: String, place: PlaceID)

    /** 再来一份，放在旁边，名字往后编号。返回放在了哪里。 */
    suspend fun duplicate(path: String, place: PlaceID): String

    /** 建文件夹，哪一层都行，上面几层没有的一起建。返回真正用的位置。 */
    suspend fun makeFolder(path: String, place: PlaceID): String

    /** 整个文件夹改名、挪地方，里外的链接都还对。返回真正用的位置。 */
    suspend fun moveFolder(path: String, goal: String, place: PlaceID): String

    /** 连里面的附件一起进回收站，都能还原。里面还有藏着的文件时文件夹留着，抛出来说一声。 */
    suspend fun trashFolder(path: String, place: PlaceID)

    // 收藏、最近打开、上次开着什么

    /** 先收藏的在前。不在了的不列，回来了还在。变了会报一次 [LibraryEvent.Docs]。 */
    suspend fun stars(): List<Star>
    suspend fun setStar(path: String, place: PlaceID, isOn: Boolean)

    /** 最近打开的在前，最多五十个。打开的时候不另外说一声，自己来取。 */
    suspend fun recents(): List<Recent>

    /** 从最近打开里去掉一个，空着就是全部。 */
    suspend fun forgetRecent(id: DocID? = null)

    /** 上次开着什么。改过名的换成现在的位置，不在了的去掉。 */
    suspend fun lastSession(): Session?

    /** 记下现在开着什么。随便多勤都行，一秒里只写一次。 */
    suspend fun remember(now: Session)

    // 全库查找和替换

    /**
     * 照字面一个个文件找，照树里从上到下给出来。`glob` 是只看哪些文件。看的是磁盘上的，正在打的字先存好再来找。
     *
     * 取一个找一点，停下不取就停在那里，接着取就接着找；取的那个协程取消了马上停。正则写错了抛 [com.welape.markio.text.Finder.Failure]。
     */
    suspend fun grep(query: Query, scope: Scope = Scope.All, glob: Glob = Glob("")): Flow<FileHits>

    /**
     * 找到的都换掉。去掉了几处、几个文件的，就把剩下的给过来。旧的一版都留着，对不上的跳过，说为什么。
     *
     * 开了头就做完；想停的话让 `goesOn` 返回假，没改到的也会列在跳过的里面。
     */
    suspend fun replace(files: List<FileHits>, query: Query, words: String, goesOn: () -> Boolean = { true }): ReplaceReport

    /** 照人点过头的单子改。写之前再看一眼：那几个字还在、而且只有一处才换；要新建的那里已经有了就跳过。能用 [undo] 一次改回去，新建的进回收站。 */
    suspend fun carryOut(changes: List<Proposal>): ReplaceReport

    /** 刚才那一次全部改回去。后来又改过的跳过。给出来的也能再撤销，就是重做。 */
    suspend fun undo(report: ReplaceReport): ReplaceReport

    /** 全库改一个标签，下面几层跟着改。新名字不能用的抛 `InvalidName`。 */
    suspend fun renameTag(old: String, new: String): ReplaceReport

    // 标题换了说法，指着它的链接一起换

    /** 第 `heading` 个标题（从 0 数起）改叫 `name`，要动哪里。只是看，什么都不写。名字不能用的抛 `InvalidName`。 */
    suspend fun retitling(id: DocID, heading: Int, name: String): Retitling

    /** 标题已经在正文里改好、存好了，`was` 是改之前的那些标题。认不出改的是哪一个，或者没有要跟着改的，就是空的。 */
    suspend fun retitling(id: DocID, was: List<Heading>): Retitling

    /** 照看过的改，`leaving` 是去掉的几处的编号。看过以后又变了的跳过，说出来；标题自己没改成就一处都不动。能用 [undo] 一次改回去。 */
    suspend fun retitle(plan: Retitling, leaving: Set<String> = emptySet()): ReplaceReport

    // 带走几篇：抄成一个普通的文件夹或压缩包，离开这个资料库也看得到图、点得开链接

    /** 都有哪些要抄，什么都不写。`withLinked` 是它们链接到的文档也带一层。 */
    suspend fun outgoing(docs: List<DocID>, withLinked: Boolean = false): Outgoing

    /**
     * 抄进 `tree`（系统选择器给的文件夹）里面一个新的文件夹，返回它叫什么。`leaving` 是去掉不带的附件，`progress` 在别的线程上叫。
     *
     * 名字有人用了就往后编号，绝不并进别人的文件夹；不能放进自己的来源里。停下来或者出了错，只收掉自己刚建的那一个。
     */
    suspend fun handOff(plan: Outgoing, tree: String, name: String, leaving: Set<String> = emptySet(), progress: (done: Int, all: Int) -> Unit = { _, _ -> }): String

    /** 抄成一个压缩包，写进 `out`，不替人关。停下来或者出了错，没写完的那个文件由叫的人去删。 */
    suspend fun handOff(plan: Outgoing, out: OutputStream, name: String, leaving: Set<String> = emptySet(), progress: (done: Int, all: Int) -> Unit = { _, _ -> }): String

    /** 写完离开时收拾一下还叫“未命名”的：一个字都没写过就不留，写了的拿开头那句当名字。 */
    suspend fun tidy(id: DocID)

    /** 各处的回收站里有什么，最近扔的在前。设成只看不改的来源放不回去，不列。 */
    suspend fun binned(): List<Binned>
    suspend fun restore(one: Binned)

    /** 真的删掉，找不回来了。 */
    suspend fun emptyBin()
    suspend fun history(id: DocID): List<OldVersion>
    suspend fun settle(copy: DocID, keepCopy: Boolean)
    suspend fun attach(data: ByteArray, name: String, folder: String, place: PlaceID): String
    suspend fun write(data: ByteArray, path: String, place: PlaceID)
    suspend fun read(path: String, place: PlaceID): ByteArray

    suspend fun locate(target: String, from: DocID): String?
    suspend fun follow(target: String, from: DocID): List<DocCard>
    suspend fun search(query: String, limit: Int = 50, place: PlaceID? = null): List<Found>

    /** 能回答这句话的几段，照字面打分，不用模型。`scope` 是在哪里找。 */
    suspend fun answers(question: String, scope: Scope = Scope.All, most: Int = 12): Answers

    /** 每一篇现在是哪一版，变了的才用重新看。 */
    suspend fun editions(): Map<DocID, String>

    /** 这几篇切成的一段段，和 [answers] 切得一样。 */
    suspend fun passages(docs: Collection<DocID>): List<Answered>
    suspend fun backlinks(id: DocID): List<Found>
    suspend fun tags(): List<TagCount>
    suspend fun docs(tag: String): List<DocCard>
    suspend fun todos(limit: Int = Int.MAX_VALUE): List<Todo>

    /** 盘点一处来源里的全部附件（连同正打开编辑的草稿 `openDrafts` 一起算）。 */
    suspend fun attachments(place: PlaceID, openDrafts: Map<DocID, String> = emptyMap()): List<AttachmentUsage> = emptyList()

    /** 跨来源挪动一篇文档：先在目标来源写好正文与引用的本地附件、核对落盘内容一致，再把原来源里的放进回收站。 */
    suspend fun moveAcrossPlaces(id: DocID, targetPlace: PlaceID, targetFolder: String = ""): DocCard =
        throw Trouble(Trouble.Code.Other, "不支持跨来源挪动")

    /** 按月份统计整个资料库每月写了多少字和多少篇。 */
    suspend fun monthlyWritingStats(): List<MonthlyWriting> = emptyList()

    /** 把预览好的导入方案真正写进指定来源，并记录增量重导账本。 */
    suspend fun executeImport(plan: ImportPlan, place: PlaceID, ledger: ImportLedger, isCancelled: () -> Boolean = { false }): ImportOutcome =
        throw Trouble(Trouble.Code.Other, "不支持导入")

    /** 底部“撤销”：把刚导入的一批文档、导入记录与附件整批放进回收站。 */
    suspend fun undoImportBatch(createdPaths: List<String>, place: PlaceID) = Unit

    /** 应用内部数据目录（供导入账本、订阅缓存与关系图坐标落盘）。 */
    val homeDirectory: java.io.File? get() = null

    /** 探查该来源是否为开启了公众号草稿箱的自建 Markio 服务端。 */
    suspend fun checkServerWeChatEnabled(place: PlaceID): Boolean = false

    /** 将排版好的文章保存到自建 Markio 服务端的公众号草稿箱。 */
    suspend fun saveToServerWeChatDraft(
        place: PlaceID,
        article: com.welape.markio.text.WeChatRenderedArticle,
        author: String = "",
        digest: String = "",
        sourceUrl: String = "",
        coverDataUrl: String = "",
        existingMediaId: String? = null,
    ): String = throw Trouble(Trouble.Code.BadServer, "这一处不是 Markio 服务端来源")

    /** 安全拉取公网网页、订阅源或外链图片（拦截本机与内网地址防 SSRF，微信图片不带 Referer）。 */
    suspend fun fetchPublicWebData(
        url: String,
        headers: Map<String, String> = emptyMap(),
    ): Triple<Int, Map<String, String>, ByteArray> = throw Trouble(Trouble.Code.Offline, "不支持联网抓取")

    suspend fun probePicGo(config: ImageBedPicGoConfig): Boolean = false

    suspend fun uploadToPicGo(imageData: ByteArray, config: ImageBedPicGoConfig): String =
        throw Trouble(Trouble.Code.BadServer, "PicGo 未连接")

    suspend fun uploadToS3ImageBed(
        imageData: ByteArray,
        config: ImageBedS3Config,
    ): Pair<String, ImageBedVerifyDiagnostic> = throw Trouble(Trouble.Code.BadServer, "S3 图床未配置")

    // `/api/v1/*` 自建服务端公开与访客问答接口（普通 WebDAV 返回 null / 抛 ServerApiError）
    suspend fun serverProbeSite(place: PlaceID): ServerSiteInfo? = null
    suspend fun serverListBooks(place: PlaceID): List<ServerBookSummary> =
        throw ServerApiError(404, "not_markio_server", "当前来源未连接 Markio 服务端")
    suspend fun serverGetBook(place: PlaceID, localFolder: String): ServerBookDetail =
        throw ServerApiError(404, "not_markio_server", "当前来源未连接 Markio 服务端")
    suspend fun serverPutBook(
        place: PlaceID,
        localFolder: String,
        docs: List<String>? = null,
        auto: Boolean? = null,
        few: Boolean? = null,
        ifMatch: String? = null,
    ): ServerBookDetail = throw ServerApiError(404, "not_markio_server", "当前来源未连接 Markio 服务端")
    suspend fun serverDeleteBook(place: PlaceID, localFolder: String, ifMatch: String? = null): Unit =
        throw ServerApiError(404, "not_markio_server", "当前来源未连接 Markio 服务端")
    suspend fun serverGetNote(place: PlaceID, localPath: String): ServerNoteDetail =
        throw ServerApiError(404, "not_markio_server", "当前来源未连接 Markio 服务端")
    suspend fun serverPutNote(
        place: PlaceID,
        localPath: String,
        few: Boolean? = null,
        ifMatch: String? = null,
    ): ServerNoteDetail = throw ServerApiError(404, "not_markio_server", "当前来源未连接 Markio 服务端")
    suspend fun serverDeleteNote(place: PlaceID, localPath: String, ifMatch: String? = null): ServerNoteDetail =
        throw ServerApiError(404, "not_markio_server", "当前来源未连接 Markio 服务端")
    suspend fun serverListQuestions(place: PlaceID, state: String? = null): ServerQuestionsPage =
        throw ServerApiError(404, "not_markio_server", "当前来源未连接 Markio 服务端")
    suspend fun serverGetQuestion(place: PlaceID, id: String): ServerQuestionThread =
        throw ServerApiError(404, "not_markio_server", "当前来源未连接 Markio 服务端")
    suspend fun serverGetQuestionRefs(place: PlaceID, id: String): List<ServerQuestionRef> =
        throw ServerApiError(404, "not_markio_server", "当前来源未连接 Markio 服务端")
    suspend fun serverReplyQuestion(place: PlaceID, id: String, text: String, ifMatch: String? = null): ServerQuestionThread =
        throw ServerApiError(404, "not_markio_server", "当前来源未连接 Markio 服务端")
    suspend fun serverSetQuestionState(place: PlaceID, id: String, state: String, ifMatch: String? = null): ServerQuestionThread =
        throw ServerApiError(404, "not_markio_server", "当前来源未连接 Markio 服务端")
    suspend fun serverListGaps(place: PlaceID): List<ServerGapItem> =
        throw ServerApiError(404, "not_markio_server", "当前来源未连接 Markio 服务端")
    suspend fun serverDeleteGap(place: PlaceID, question: String): Unit =
        throw ServerApiError(404, "not_markio_server", "当前来源未连接 Markio 服务端")

    fun start()

    /** 有窗口看得见，就挂着等对面说变了；都看不见了就不挂。 */
    fun front(isFront: Boolean) = Unit

    /** 切到后台时叫：不再隔几秒看一遍文件夹。 */
    fun pause()

    /** 单独打开的文件，别的软件可能改过。回到前台时叫，变了的报 [LibraryEvent.Incoming]。 */
    suspend fun lookAgain()

    /** 回到前台、网络恢复时叫：马上看一遍文件夹，同步一趟。十秒内叫几次只算一次。 */
    fun wake()

    /** 离开了这一篇，字都存好了。攒着推的来源（Git）不再等停笔，有要传的马上去传，不等它传完。 */
    suspend fun depart(id: DocID)

    /** 切走、退出之前叫：写过还没传的马上传一趟，传完才返回。没传成不抛，原因在状态里。等不及可以取消，不会丢。 */
    suspend fun flush()
    suspend fun stop()
}
