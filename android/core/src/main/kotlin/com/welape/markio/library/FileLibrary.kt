package com.welape.markio.library

import com.welape.markio.library.drives.Browsing
import com.welape.markio.library.git.GitRemote
import com.welape.markio.library.git.GitRepo
import com.welape.markio.library.signin.DeviceCode
import com.welape.markio.library.signin.Key
import com.welape.markio.library.signin.Service
import com.welape.markio.text.Glob
import com.welape.markio.text.Heading
import com.welape.markio.text.Query
import com.welape.markio.text.TextCodec
import java.io.File
import java.io.OutputStream
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

/**
 * 资料库。`home` 放目录、索引、历史、同步记录和远端来源在本机的那一份；`files` 是用户看得见的地方，应用自己建的来源各占一个文件夹。
 *
 * 两处都可以整个挪走再打开：里面只记相对的位置。
 */
class FileLibrary internal constructor(
    home: File,
    files: File,
    device: String,
    secrets: SecretStore,
    trees: Trees,
    transport: Transport?,
    pace: Pace,
    network: NetworkMeter = PlainNetwork,
    mayReachLocal: () -> Boolean = { true },
) : Library {
    /** `mayReachLocal` 是系统让不让连本地网络里的机器，每次要连之前都会问。 */
    constructor(
        home: File,
        files: File,
        device: String,
        secrets: SecretStore,
        trees: Trees,
        mayReachLocal: () -> Boolean = { true },
        network: NetworkMeter = PlainNetwork,
    ) : this(home, files, device, secrets, trees, null, Pace(), network, mayReachLocal)

    internal val sites = Sites(home, files, device, secrets, trees, transport, pace, network, mayReachLocal)
    private val docs = Docs(sites)
    private val moving = Moving(sites)
    private val folders = Folders(sites, docs)
    private val marking = Marking(sites, docs)
    private val grep = Grep(sites)
    private val replacing = Replacing(sites, docs)
    private val headings = Headings(sites, docs, replacing)
    private val handing = Handing(sites, docs, trees)
    private val lookup = Lookup(sites)
    private val answering = Answering(sites, lookup)
    private val joining = Joining(sites)
    private val rehoming = Rehoming(sites, joining)

    override val events get() = sites.hub.events

    /** 看的，不想看了可以随时丢下。 */
    private suspend fun <T> seeing(work: suspend () -> T): T = withContext(sites.lane) { plainly(work) }

    /** 要写的，开了头就做完：界面关掉了也不能写到一半，字不能丢。 */
    private suspend fun <T> writing(work: suspend () -> T): T = withContext(NonCancellable) { withContext(sites.lane) { plainly(work) } }

    /** 不让里面的错误直接漏到界面上。 */
    private suspend fun <T> plainly(work: suspend () -> T): T = try {
        work()
    } catch (failure: Database.Failure) {
        throw Trouble(Trouble.Code.Other, "资料库打不开：${failure.message}", failure)
    }

    // 来源

    override suspend fun places() = seeing { sites.places }
    override suspend fun status(place: PlaceID) = seeing { sites.find(place)?.status ?: PlaceStatus() }
    override suspend fun addOwn(name: String) = writing { joining.own(name) }
    override suspend fun addFolder(tree: String, name: String) = writing { joining.folder(tree, name) }
    override suspend fun addRemote(name: String, origin: Place.Origin, secret: String) = seeing { joining.remote(name, origin, secret) }
    override suspend fun reconnect(place: PlaceID, origin: Place.Origin, secret: String, isSamePlace: Boolean) = seeing { joining.reconnect(place, origin, secret, isSamePlace) }
    override suspend fun likeness(place: PlaceID, origin: Place.Origin, secret: String) = seeing { joining.likeness(place, origin, secret) }
    override suspend fun setHabits(place: PlaceID, habits: Habits) = writing { joining.setHabits(place, habits) }
    override suspend fun knownFolders(place: PlaceID) = seeing { joining.knownFolders(place) }
    override suspend fun fetch(paths: List<String>, place: PlaceID, progress: (Fetched) -> Unit) = seeing { sites.keeper.fetch(paths, place, progress) }
    override suspend fun reclaim(prefix: String, place: PlaceID) = seeing { sites.keeper.reclaim(prefix, place) }
    override suspend fun trust(certificate: ServerCertificate, host: String, port: Int) = writing { joining.trust(certificate, host, port) }
    override suspend fun trustedCertificate(place: PlaceID) = seeing { joining.trustedCertificate(place) }
    override suspend fun untrustCertificate(place: PlaceID) = writing { joining.untrustCertificate(place) }
    override suspend fun syncLog(place: PlaceID, most: Int, before: Long?) = seeing { sites.ledger(place)?.passes(most, before).orEmpty() }
    override suspend fun syncSteps(place: PlaceID, pass: SyncPass) = seeing { sites.ledger(place)?.steps(pass.id).orEmpty() }
    override suspend fun syncLogText(place: PlaceID) = seeing {
        val about = sites.place(place)
        val ledger = sites.ledger(place) ?: return@seeing ""
        SyncText.of(about.name, ledger)
    }

    override suspend fun startPeerHost(place: PlaceID, port: Int): PeerHostSnapshot = writing {
        val about = sites.place(place)
        sites.peerServers[place]?.let { running ->
            running.updatePlaceName(about.name)
            return@writing running.snapshot()
        }
        val identity = sites.wires.deviceIdentity()
        val targetFolder = sites.folder(place)
        val server = PeerServer(
            home = sites.home,
            placeId = place,
            placeName = about.name,
            deviceName = sites.device,
            folder = targetFolder,
            identity = identity,
            onChanged = {
                sites.scope.launch {
                    try {
                        sites.keeper.survey(place)
                    } catch (_: Throwable) {
                    }
                }
            },
        )
        withContext(Dispatchers.IO) { server.start(port) }
        sites.peerServers[place] = server
        server.snapshot()
    }

    override suspend fun stopPeerHost(place: PlaceID): PeerHostSnapshot = writing {
        sites.peerServers.remove(place)?.stop()
        val saved = PeerServer.loadPeers(sites.home, place).values.sortedByDescending { it.added }
        val spki = runCatching { sites.wires.deviceIdentity().spkiHex }.getOrDefault("")
        PeerHostSnapshot(isRunning = false, spki = spki, peers = saved)
    }

    override suspend fun peerHostStatus(place: PlaceID): PeerHostSnapshot = seeing {
        sites.peerServers[place]?.snapshot() ?: run {
            val saved = PeerServer.loadPeers(sites.home, place).values.sortedByDescending { it.added }
            val spki = runCatching { sites.wires.deviceIdentity().spkiHex }.getOrDefault("")
            PeerHostSnapshot(isRunning = false, spki = spki, peers = saved)
        }
    }

    override suspend fun openPeerPairing(place: PlaceID, port: Int): PeerHostSnapshot = writing {
        val about = sites.place(place)
        val server = sites.peerServers[place]?.also { it.updatePlaceName(about.name) } ?: run {
            val identity = sites.wires.deviceIdentity()
            val targetFolder = sites.folder(place)
            PeerServer(
                home = sites.home,
                placeId = place,
                placeName = about.name,
                deviceName = sites.device,
                folder = targetFolder,
                identity = identity,
                onChanged = {
                    sites.scope.launch {
                        try {
                            sites.keeper.survey(place)
                        } catch (_: Throwable) {
                        }
                    }
                },
            ).also {
                withContext(Dispatchers.IO) { it.start(port) }
                sites.peerServers[place] = it
            }
        }
        server.openPairing()
    }

    override suspend fun closePeerPairing(place: PlaceID): PeerHostSnapshot = writing {
        sites.peerServers[place]?.closePairing() ?: run {
            val saved = PeerServer.loadPeers(sites.home, place).values.sortedByDescending { it.added }
            val spki = runCatching { sites.wires.deviceIdentity().spkiHex }.getOrDefault("")
            PeerHostSnapshot(isRunning = false, spki = spki, peers = saved)
        }
    }

    override suspend fun approvePeerPairing(place: PlaceID, session: String, matched: Boolean): PeerHostSnapshot = writing {
        val server = sites.peerServers[place] ?: throw Trouble(Trouble.Code.NotFound, "正本直连服务没有打开")
        server.approvePairing(session, matched)
    }

    override suspend fun removePairedPeer(spki: String, place: PlaceID): PeerHostSnapshot = writing {
        sites.peerServers[place]?.let { return@writing it.removePeer(spki) }
        val map = PeerServer.loadPeers(sites.home, place)
        map.remove(spki.lowercase(java.util.Locale.ROOT))
        PeerServer.savePeers(map, sites.home, place)
        val saved = map.values.sortedByDescending { it.added }
        val mySpki = runCatching { sites.wires.deviceIdentity().spkiHex }.getOrDefault("")
        PeerHostSnapshot(isRunning = false, spki = mySpki, peers = saved)
    }

    override suspend fun beginPeerPairing(host: String, expectedSpki: String?, ticket: String): PeerPairingSession = seeing {
        val identity = sites.wires.deviceIdentity()
        withContext(Dispatchers.IO) {
            PeerClient.beginPairing(
                host = host,
                deviceName = sites.device,
                myIdentity = identity,
                expectedSpki = expectedSpki,
                ticket = ticket,
                mayReachLocal = sites.wires.mayReachLocal,
            )
        }
    }

    override suspend fun confirmPeerPairing(pairing: PeerPairingSession, matched: Boolean): Place.Origin.Peer? = seeing {
        val identity = sites.wires.deviceIdentity()
        withContext(Dispatchers.IO) {
            PeerClient.confirmPairing(
                pairing = pairing,
                matched = matched,
                myIdentity = identity,
                mayReachLocal = sites.wires.mayReachLocal,
            )
        }
    }
    override suspend fun overlap(place: PlaceID, tree: String) = seeing { joining.overlap(place, tree) }
    override suspend fun relocate(place: PlaceID, tree: String) = seeing { joining.relocate(place, tree) }
    override suspend fun rehome(place: PlaceID, tree: String) = seeing { rehoming.run(place, tree) }
    override suspend fun rename(place: PlaceID, name: String) = writing { joining.rename(place, name) }
    override suspend fun setReadOnly(place: PlaceID, isReadOnly: Boolean) = writing { joining.setReadOnly(place, isReadOnly) }
    override suspend fun remove(place: PlaceID) = writing { joining.remove(place) }
    override suspend fun refresh(place: PlaceID) = seeing { sites.keeper.refresh(place) }
    override suspend fun unsent(place: PlaceID) = seeing { sites.keeper.unsent(place) }
    override suspend fun retry(place: PlaceID) = seeing { joining.retry(place) }

    // 登录

    override suspend fun signIn(service: Service, app: String, redirect: String?) = writing { sites.entrance.start(service, app, redirect) }

    // 授权码只能用一次，换到一半不能停。
    override suspend fun signedIn(address: String) = writing { sites.entrance.finish(address) }
    override suspend fun askCode(service: Service, app: String) = seeing { sites.entrance.code(service, app) }
    override suspend fun signIn(code: DeviceCode) = seeing { sites.entrance.wait(code) }
    override suspend fun waitingCode() = seeing { sites.entrance.waiting() }
    override suspend fun freshGrant() = seeing { sites.entrance.done() }
    override suspend fun forgetSignIn() = writing { sites.entrance.forget() }

    override suspend fun survey(origin: Place.Origin.Git, secret: String): GitRepo = seeing {
        val key = sites.keyFor(secret)
        sites.share(key, secret)
        sites.briefly(origin, key) { remote ->
            val git = remote as? GitRemote ?: throw Trouble(Trouble.Code.BadServer, "这个地址不是 Git 仓库")
            // 大仓库光是把目录读一遍也要一会儿，别的不能跟着等。
            withContext(Dispatchers.Default) { git.survey() }
        }
    }

    override suspend fun folders(origin: Place.Origin, secret: String): List<CloudFolder> = seeing {
        val key = sites.keyFor(secret)
        sites.share(key, secret)
        browse(origin, key) { it.folders() }
    }

    override suspend fun makeFolder(name: String, origin: Place.Origin, secret: String): CloudFolder = seeing {
        val key = sites.keyFor(secret)
        sites.share(key, secret)
        browse(origin, key) { it.makeFolder(name.trim()) }
    }

    override suspend fun folders(origin: Place.Origin, place: PlaceID): List<CloudFolder> = seeing {
        browse(origin, keyOf(place)) { it.folders() }
    }

    override suspend fun makeFolder(name: String, origin: Place.Origin, place: PlaceID): CloudFolder = seeing {
        browse(origin, keyOf(place)) { it.makeFolder(name.trim()) }
    }

    private fun keyOf(place: PlaceID): Key {
        val about = sites.place(place)
        return sites.key(place)
            ?: if (about.origin is Place.Origin.Peer) sites.keyFor("")
            else throw Trouble(Trouble.Code.BadCredentials, "这台设备上没有“${about.name}”的密码")
    }

    private suspend fun <T> browse(origin: Place.Origin, key: Key, work: suspend (Browsing) -> T): T =
        sites.briefly(origin, key) { remote ->
            val browser = remote as? Browsing ?: throw Trouble(Trouble.Code.Other, "这种来源不能点着挑文件夹")
            withContext(Dispatchers.Default) { work(browser) }
        }

    override suspend fun answerHeld(place: PlaceID, isGone: Boolean) = writing { sites.keeper.answerHeld(place, isGone) }

    // 文档

    override suspend fun docs() = seeing { sites.records.catalog.cards() }
    override suspend fun create(place: PlaceID, folder: String, name: String, text: String) = writing { docs.create(place, folder, name, text) }
    override suspend fun open(id: DocID, isQuiet: Boolean) = seeing { docs.open(id, isQuiet) }
    override suspend fun open(path: String, place: PlaceID, encoding: TextCodec.Encoding?) = seeing { docs.open(path, place, encoding) }
    override suspend fun openFile(address: String) = seeing { docs.openLone(address) }
    override suspend fun reopen(id: DocID, encoding: TextCodec.Encoding) = seeing { docs.reopen(id, encoding) }
    override suspend fun id(path: String, place: PlaceID) = seeing { docs.id(path, place) }
    override suspend fun card(id: DocID) = seeing { docs.known(id) }
    override suspend fun isWritable(id: DocID) = seeing { docs.isWritable(id) }
    override suspend fun save(id: DocID, text: String, version: String, coding: Coding?) = writing { docs.save(id, text, version, coding) }
    override suspend fun rescue(one: Rescue) = writing { docs.rescue(one) }
    override suspend fun rescues() = seeing { sites.rescues.list() }
    override suspend fun forgetRescue(id: DocID) = writing { docs.forgetRescue(id) }
    override suspend fun resume(one: Rescue) = writing { docs.resume(one) }
    override suspend fun rebuild(one: Rescue, place: PlaceID?) = writing { docs.rebuild(one, place) }
    override suspend fun setAside(id: DocID, text: String) = writing { docs.setAside(id, text) }
    override suspend fun move(id: DocID, path: String) = writing { moving.run(id, path) }
    override suspend fun trash(id: DocID) = writing { docs.trash(id) }
    override suspend fun tidy(id: DocID) = writing { docs.tidy(id) }
    override suspend fun binned() = seeing { docs.binned() }
    override suspend fun restore(one: Binned) = writing { docs.restore(one.path, one.place, one.date) }
    override suspend fun emptyBin() = writing { docs.emptyBin() }
    override suspend fun history(id: DocID) = seeing { docs.history(id) }
    override suspend fun settle(copy: DocID, keepCopy: Boolean) = writing { docs.settle(copy, keepCopy) }
    override suspend fun attach(data: ByteArray, name: String, folder: String, place: PlaceID) = writing { docs.attach(data, name, folder, place) }
    override suspend fun write(data: ByteArray, path: String, place: PlaceID) = writing { docs.write(data, path, place) }
    override suspend fun read(path: String, place: PlaceID) = seeing { docs.read(path, place) }

    // 任何一个文件

    override suspend fun tree(place: PlaceID): FileTree = seeing {
        sites.site(place)
        // 几万个文件要摆一会儿，不占着资料库。
        val tree = away { sites.records.catalog.tree(place) }
        if (tree.isPartial) sites.keeper.lookOnce(place)
        tree
    }
    override suspend fun move(path: String, goal: String, place: PlaceID) = writing { moving.run(path, goal, place) }
    override suspend fun trash(path: String, place: PlaceID) = writing { docs.trash(path, place) }
    override suspend fun duplicate(path: String, place: PlaceID) = writing { docs.duplicate(path, place) }
    override suspend fun makeFolder(path: String, place: PlaceID) = writing { folders.make(path, place) }
    override suspend fun moveFolder(path: String, goal: String, place: PlaceID) = writing { moving.folder(path, goal, place) }
    override suspend fun trashFolder(path: String, place: PlaceID) = writing { folders.trash(path, place) }
    override suspend fun stars() = seeing { marking.stars() }
    override suspend fun setStar(path: String, place: PlaceID, isOn: Boolean) = writing { marking.setStar(path, place, isOn) }
    override suspend fun recents() = seeing { marking.recents() }
    override suspend fun forgetRecent(id: DocID?) = writing { marking.forget(id) }
    override suspend fun lastSession() = seeing { sites.seats.last() }
    override suspend fun remember(now: Session) = seeing { sites.seats.remember(now) }
    override suspend fun grep(query: Query, scope: Scope, glob: Glob) = seeing { grep.run(query, scope, glob) }
    override suspend fun replace(files: List<FileHits>, query: Query, words: String, goesOn: () -> Boolean) = writing { replacing.replace(files, query, words, goesOn) }
    override suspend fun carryOut(changes: List<Proposal>) = writing { replacing.carryOut(changes) }
    override suspend fun undo(report: ReplaceReport) = writing { replacing.undo(report) }
    override suspend fun renameTag(old: String, new: String) = writing { replacing.retag(old, new) }
    override suspend fun retitling(id: DocID, heading: Int, name: String) = seeing { headings.plan(id, heading, name) }
    override suspend fun retitling(id: DocID, was: List<Heading>) = seeing { headings.plan(id, was) }
    override suspend fun retitle(plan: Retitling, leaving: Set<String>) = writing { headings.apply(plan, leaving) }
    override suspend fun outgoing(docs: List<DocID>, withLinked: Boolean) = seeing { handing.plan(docs, withLinked) }
    override suspend fun handOff(plan: Outgoing, tree: String, name: String, leaving: Set<String>, progress: (Int, Int) -> Unit) = seeing { handing.run(plan, tree, name, leaving, progress) }
    override suspend fun handOff(plan: Outgoing, out: OutputStream, name: String, leaving: Set<String>, progress: (Int, Int) -> Unit) = seeing { handing.run(plan, out, name, leaving, progress) }

    internal suspend fun trashed(place: PlaceID) = seeing { docs.trashed(place) }
    internal suspend fun restore(path: String, place: PlaceID) = writing { docs.restore(path, place) }

    // 查

    override suspend fun locate(target: String, from: DocID) = seeing { lookup.locate(target, from) }
    override suspend fun follow(target: String, from: DocID) = seeing { lookup.follow(target, from) }
    override suspend fun search(query: String, limit: Int, place: PlaceID?) = seeing { lookup.search(query, limit, place) }
    override suspend fun answers(question: String, scope: Scope, most: Int) = seeing { answering.find(question, scope, most) }
    override suspend fun editions() = seeing { answering.editions() }
    override suspend fun passages(docs: Collection<DocID>) = seeing { answering.passages(docs) }
    override suspend fun backlinks(id: DocID) = seeing { lookup.backlinks(id) }
    override suspend fun tags() = seeing { lookup.tags() }
    override suspend fun docs(tag: String) = seeing { lookup.docs(tag) }
    override suspend fun todos(limit: Int) = seeing { lookup.todos(limit) }
    override suspend fun attachments(place: PlaceID, openDrafts: Map<DocID, String>) = seeing { scanAttachmentsInPlace(place, openDrafts) }
    override suspend fun moveAcrossPlaces(id: DocID, targetPlace: PlaceID, targetFolder: String) = writing { moveDocAcrossPlaces(id, targetPlace, targetFolder) }
    override suspend fun monthlyWritingStats() = seeing { computeMonthlyWritingStats() }
    override suspend fun executeImport(plan: ImportPlan, place: PlaceID, ledger: ImportLedger, isCancelled: () -> Boolean) =
        writing { executeImportInPlace(plan, place, ledger, isCancelled) }
    override suspend fun undoImportBatch(createdPaths: List<String>, place: PlaceID) {
        for (path in createdPaths.asReversed()) {
            runCatching { trash(path, place) }
        }
    }

    override val homeDirectory: File get() = sites.home

    private val serverApiClients = java.util.concurrent.ConcurrentHashMap<PlaceID, ServerApiClient>()

    private fun resolveMarkioServerEndpoint(place: PlaceID): Triple<String, String, String>? {
        val about = sites.places.firstOrNull { it.id == place } ?: return null
        val origin = about.origin as? Place.Origin.WebDAV ?: return null
        val parsed = okhttp3.HttpUrl.Companion.run { origin.address.toHttpUrlOrNull() } ?: return null
        val segments = parsed.pathSegments.filter { it.isNotEmpty() }
        if (segments.firstOrNull()?.equals("dav", ignoreCase = true) != true) return null
        val below = segments.drop(1).joinToString("/")
        val hostPart = if (':' in parsed.host && !parsed.host.startsWith("[")) "[${parsed.host}]" else parsed.host
        val portPart = if (parsed.port == okhttp3.HttpUrl.defaultPort(parsed.scheme)) "" else ":${parsed.port}"
        val root = "${parsed.scheme}://$hostPart$portPart"
        val token = sites.key(place)?.secret.orEmpty()
        return if (token.isEmpty()) null else Triple(root, below, token)
    }

    private fun resolveMarkioServerBase(place: PlaceID): Pair<String, String>? =
        resolveMarkioServerEndpoint(place)?.let { (root, _, token) -> root to token }

    private fun resolveServerApiClient(place: PlaceID): ServerApiClient? {
        val (root, below, token) = resolveMarkioServerEndpoint(place) ?: run {
            serverApiClients.remove(place)
            return null
        }
        val existing = serverApiClients[place]
        if (existing != null && existing.siteBase == root && existing.below == below) return existing
        val about = sites.place(place)
        val wire = sites.wires.wire(place, about.origin)
        val created = ServerApiClient(root, below, ServerApiClient.AuthStyle.Bearer(token), wire)
        serverApiClients[place] = created
        return created
    }

    private fun requireServerApiClient(place: PlaceID): ServerApiClient =
        resolveServerApiClient(place) ?: throw ServerApiError(404, "not_markio_server", "当前来源未连接 Markio 服务端")

    override suspend fun serverProbeSite(place: PlaceID): ServerSiteInfo? = seeing {
        resolveServerApiClient(place)?.probeSite()
    }

    override suspend fun serverListBooks(place: PlaceID): List<ServerBookSummary> = seeing {
        requireServerApiClient(place).listBooks().first
    }

    override suspend fun serverGetBook(place: PlaceID, localFolder: String): ServerBookDetail = seeing {
        val client = requireServerApiClient(place)
        client.getBook(client.serverFolder(localFolder))
    }

    override suspend fun serverPutBook(
        place: PlaceID,
        localFolder: String,
        docs: List<String>?,
        auto: Boolean?,
        few: Boolean?,
        ifMatch: String?,
    ): ServerBookDetail = seeing {
        val client = requireServerApiClient(place)
        client.putBook(client.serverFolder(localFolder), docs, auto, few, ifMatch)
    }

    override suspend fun serverDeleteBook(place: PlaceID, localFolder: String, ifMatch: String?) = seeing {
        val client = requireServerApiClient(place)
        client.deleteBook(client.serverFolder(localFolder), ifMatch)
    }

    override suspend fun serverGetNote(place: PlaceID, localPath: String): ServerNoteDetail = seeing {
        val client = requireServerApiClient(place)
        client.getNote(client.serverPath(localPath))
    }

    override suspend fun serverPutNote(
        place: PlaceID,
        localPath: String,
        few: Boolean?,
        ifMatch: String?,
    ): ServerNoteDetail = seeing {
        val client = requireServerApiClient(place)
        client.putNote(client.serverPath(localPath), few, ifMatch)
    }

    override suspend fun serverDeleteNote(place: PlaceID, localPath: String, ifMatch: String?): ServerNoteDetail = seeing {
        val client = requireServerApiClient(place)
        client.deleteNote(client.serverPath(localPath), ifMatch)
    }

    override suspend fun serverListQuestions(place: PlaceID, state: String?): ServerQuestionsPage = seeing {
        requireServerApiClient(place).listQuestions(state)
    }

    override suspend fun serverGetQuestion(place: PlaceID, id: String): ServerQuestionThread = seeing {
        requireServerApiClient(place).getQuestion(id)
    }

    override suspend fun serverGetQuestionRefs(place: PlaceID, id: String): List<ServerQuestionRef> = seeing {
        requireServerApiClient(place).getQuestionRefs(id)
    }

    override suspend fun serverReplyQuestion(place: PlaceID, id: String, text: String, ifMatch: String?): ServerQuestionThread = seeing {
        requireServerApiClient(place).replyQuestion(id, text, ifMatch)
    }

    override suspend fun serverSetQuestionState(place: PlaceID, id: String, state: String, ifMatch: String?): ServerQuestionThread = seeing {
        requireServerApiClient(place).setQuestionState(id, state, ifMatch)
    }

    override suspend fun serverListGaps(place: PlaceID): List<ServerGapItem> = seeing {
        requireServerApiClient(place).listGaps()
    }

    override suspend fun serverDeleteGap(place: PlaceID, question: String) = seeing {
        requireServerApiClient(place).deleteGap(question)
    }

    override suspend fun checkServerWeChatEnabled(place: PlaceID): Boolean = seeing {
        val (baseUrl, token) = resolveMarkioServerBase(place) ?: return@seeing false
        val about = sites.place(place)
        val wire = sites.wires.wire(place, about.origin)
        NotePublisher.checkServerWeChatEnabled(baseUrl, token, wire)
    }

    override suspend fun saveToServerWeChatDraft(
        place: PlaceID,
        article: com.welape.markio.text.WeChatRenderedArticle,
        author: String,
        digest: String,
        sourceUrl: String,
        coverDataUrl: String,
        existingMediaId: String?,
    ): String = seeing {
        val (baseUrl, token) = resolveMarkioServerBase(place)
            ?: throw Trouble(Trouble.Code.BadServer, "这一处不是 Markio 服务端来源")
        val about = sites.place(place)
        val wire = sites.wires.wire(place, about.origin)
        NotePublisher.saveToServerWeChatDraft(
            serverBaseUrl = baseUrl,
            token = token,
            article = article,
            author = author,
            digest = digest,
            sourceUrl = sourceUrl,
            coverDataUrl = coverDataUrl,
            existingMediaId = existingMediaId,
            transport = wire,
        )
    }

    override suspend fun fetchPublicWebData(
        url: String,
        headers: Map<String, String>,
    ): Triple<Int, Map<String, String>, ByteArray> = withContext(Dispatchers.IO) {
        var current = okhttp3.HttpUrl.Companion.run { url.toHttpUrlOrNull() }
            ?: throw Trouble(Trouble.Code.Other, "网址格式不对")
        repeat(5) {
            if (current.scheme != "http" && current.scheme != "https" || WebClipper.isPrivateOrLoopbackHost(current.host)) {
                throw Trouble(Trouble.Code.NoPermission, "不允许访问本机或内网地址")
            }
            val reqHeaders = LinkedHashMap(headers)
            if ("User-Agent" !in reqHeaders) {
                reqHeaders["User-Agent"] = "Mozilla/5.0 (Linux; Android 15) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Mobile Safari/537.36"
            }
            if (current.host.lowercase().endsWith("qpic.cn")) {
                reqHeaders.remove("Referer")
                reqHeaders.remove("referer")
            }
            val reply = sites.wires.plain.send(HttpRequest("GET", current, reqHeaders))
            if (reply.status in listOf(301, 302, 303, 307, 308)) {
                val loc = reply.headers["location"] ?: reply.headers["Location"]
                val next = loc?.let { current.resolve(it) }
                if (next != null) {
                    current = next
                    return@repeat
                }
            }
            return@withContext Triple(reply.status, reply.headers, reply.body)
        }
        throw Trouble(Trouble.Code.BadServer, "网页跳转次数过多")
    }

    override suspend fun probePicGo(config: ImageBedPicGoConfig): Boolean = withContext(Dispatchers.IO) {
        ImageBedClient.probePicGo(config, sites.wires.plain)
    }

    override suspend fun uploadToPicGo(imageData: ByteArray, config: ImageBedPicGoConfig): String = withContext(Dispatchers.IO) {
        ImageBedClient.uploadToPicGo(imageData, config, sites.wires.plain)
    }

    override suspend fun uploadToS3ImageBed(
        imageData: ByteArray,
        config: ImageBedS3Config,
    ): Pair<String, ImageBedVerifyDiagnostic> = withContext(Dispatchers.IO) {
        ImageBedClient.uploadToS3(imageData, config, transport = sites.wires.plain)
    }

    // 跟上外面的变化

    override fun start() = telling {
        sites.keeper.start()
        rehoming.clear()
    }
    override fun front(isFront: Boolean) = telling {
        sites.keeper.front(isFront)
    }
    override fun pause() = telling {
        sites.keeper.pause()
        sites.marks.settle()
        sites.seats.write()
    }
    override suspend fun lookAgain() = seeing { sites.lones.changed().forEach { sites.hub.tell(LibraryEvent.Incoming(it)) } }
    override fun wake() = telling { sites.keeper.wake() }
    override suspend fun depart(id: DocID) = seeing { sites.records.catalog.known(id)?.let { sites.keeper.depart(it.place) } ?: Unit }
    override suspend fun flush() = withContext(sites.lane) { quietly { sites.keeper.flush() } }

    /** 说一声就走，按说的先后来。 */
    private fun telling(work: suspend () -> Unit) {
        sites.scope.launch { quietly(work) }
    }

    /** 资料库打不开的不抛，界面取列表时会说原因。 */
    private suspend fun quietly(work: suspend () -> Unit) = try {
        plainly(work)
    } catch (_: Trouble) {
    }

    override suspend fun stop() = writing {
        sites.marks.settle()
        sites.seats.write()
        sites.keeper.stop()
    }

    /** 不再用了。应用里它跟着进程活着，只有测试要关。 */
    internal suspend fun close() {
        stop()
        withContext(sites.lane) { sites.close() }
    }
}
