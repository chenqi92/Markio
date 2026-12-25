package com.welape.markio.library

import com.welape.markio.text.byCode
import com.welape.markio.text.canon
import java.util.UUID
import java.util.concurrent.locks.ReentrantLock
import kotlin.concurrent.withLock
import kotlin.coroutines.AbstractCoroutineContextElement
import kotlin.coroutines.CoroutineContext
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Deferred
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.withContext

/** 要取，可是这会儿不取：按流量算钱，或者说好了点开再取。 */
internal class Postponed : Exception()

/** 点开才取的附件取到了多少字节。总数不知道时 `all` 是空的。 */
data class Fetched(val done: Long, val all: Long?)

/** 单次下载附件时在协程上下文里挂一个字节进度回调。 */
internal class ArrivingContext(val tell: (done: Long, all: Long?) -> Unit) : AbstractCoroutineContextElement(ArrivingContext) {
    companion object Key : CoroutineContext.Key<ArrivingContext>
}

internal suspend fun tellArriving(done: Long, all: Long?) {
    currentCoroutineContext()[ArrivingContext]?.tell?.invoke(done, all)
}

/** 几个地方同时要取同一个附件的，合并成同一次网络请求；所有等的人都取消了才停。 */
internal class Bringing(
    private val scope: CoroutineScope,
    private val start: suspend ((Long, Long?) -> Unit) -> String,
) {
    private val lock = ReentrantLock()
    private val listeners = HashMap<UUID, (Long, Long?) -> Unit>()
    private var job: Deferred<String>? = null
    private var finished = false

    val isOver: Boolean get() = lock.withLock { finished }

    private fun notify(done: Long, all: Long?) {
        val current = lock.withLock { listeners.values.toList() }
        for (tell in current) tell(done, all)
    }

    suspend fun join(progress: ((Long, Long?) -> Unit)?): String {
        val id = UUID.randomUUID()
        val running = lock.withLock {
            if (progress != null) listeners[id] = progress
            job ?: scope.async(Dispatchers.Default) {
                start { done, all -> notify(done, all) }
            }.also { job = it }
        }
        return try {
            val result = running.await()
            lock.withLock {
                listeners.remove(id)
                finished = true
            }
            result
        } catch (cancel: CancellationException) {
            leave(id)
            throw cancel
        } catch (err: Throwable) {
            lock.withLock {
                listeners.remove(id)
                finished = true
            }
            throw err
        }
    }

    private fun leave(id: UUID) {
        val toCancel = lock.withLock {
            listeners.remove(id)
            if (listeners.isEmpty() && !finished) {
                finished = true
                job
            } else {
                null
            }
        }
        toCancel?.cancel()
    }

    suspend fun stop() {
        val toCancel = lock.withLock {
            finished = true
            listeners.clear()
            job
        }
        toCancel?.cancel()
        runCatching { toCancel?.await() }
    }
}

// MARK: - Engine 按需附件处理

/** 文档总是取。文字文件平常也取，超过 5 MiB 的才算大附件。 */
internal fun isAttachmentPath(path: String, size: Long): Boolean = when (FileNode.Kind.of(Paths.name(path))) {
    FileNode.Kind.DOC -> false
    FileNode.Kind.TEXT -> size > Habits.BIG
    FileNode.Kind.PICTURE, FileNode.Kind.OTHER, FileNode.Kind.FOLDER -> true
}

/** 这会儿能不能去取它的内容。不知道多大的，按流量算钱时当成大的。 */
internal fun Engine.mayFetch(path: String, size: Long): Boolean {
    val h = currentHabits
    if (!isAttachmentPath(path, size)) return true
    return when (h.attachments) {
        Attaching.All -> true
        Attaching.Asked -> false
        Attaching.Thrifty -> (size in 0..Habits.BIG) || !isMetered()
    }
}

/** 对面新有的一个，先不取。手边就有一样内容的，不用下载也能落盘，就不算“先不取”。 */
internal suspend fun Engine.isLater(item: Engine.Item, pass: Engine.Pass): Boolean {
    val file = item.remote ?: return false
    if (item.base != null || item.local != null) return false
    if (currentHabits.direction == Direction.Send) return false
    if (!pass.holds(item.path)) return false
    val size = if (file.version.size >= 0) file.version.size else -1L
    if (mayFetch(file.path, size)) return false
    if (file.version.hash != null) {
        val same = folder.run { ready(item, file, pass) }
        if (same != null) return false
    }
    return true
}

/** 每一趟配对完先过一遍已记着的 `laters`：不管了的忘掉，本地自己放了同名文件的交回正常合并，网通了（Wi-Fi）该自动取的放回队列。 */
internal suspend fun Engine.settleLaters(
    items: MutableList<Engine.Item>,
    pass: Engine.Pass,
    there: RemoteListing,
) {
    val existing = ledger.laters()
    if (existing.isEmpty()) return
    val byPath = items.associateBy { it.path }
    val remoteByThere = there.files.associateBy { it.path.canon() }
    for (one in existing) {
        if (!pass.holds(one.path) || currentHabits.direction == Direction.Send) {
            ledger.dropLater(one.path)
            continue
        }
        val item = byPath[one.path]
        // 本地已经有了同名文件：不再是“没取的附件”，删掉 later 让正常 `meet` 去对齐/合并。
        if (item?.local != null) {
            ledger.dropLater(one.path)
            continue
        }
        val remoteFile = item?.remote ?: remoteByThere[one.there.canon()]
        if (remoteFile == null) {
            // 对面删掉了（且确定那一处列全了）：直接忘掉 later，本地本来就没下过。
            if (batch != null || there.isWhole && there.why(one.there) == null) {
                ledger.dropLater(one.path)
            }
            continue
        }
        // 若应用里给未下载的附件改过名（`one.path != one.there`），顺手看看现在能不能让对面跟着改名或更新版本。
        if (one.path == remoteFile.path.canon()) {
            val size = if (remoteFile.version.size >= 0) remoteFile.version.size else one.version.size
            if (mayFetch(remoteFile.path, size)) {
                // 现在可以自动取了（例如连上了 Wi-Fi 或改成了“都取”）：从 laters 移出，让这一趟的 `take` 下载它！
                ledger.dropLater(one.path)
            } else {
                // 还是先不取：更新最新远端版本，并从本趟待处理 items 里拿掉，绝不当成删除！
                if (!one.version.isSame(remoteFile.version) || one.there != remoteFile.path) {
                    ledger.putLater(LaterFile(one.path, remoteFile.path, remoteFile.version))
                }
                if (item != null) items.remove(item)
            }
        } else if (item == null || item.remote == null) {
            // 应用里改过名、还没推给对面的未下载附件：由 `moveLaters` 去给对面改名，原名字 `one.there` 不能当成新文件再收一遍。
            byPath[one.there.canon()]?.let { if (it.base == null && it.local == null) items.remove(it) }
        }
    }
}

/** 这一趟发现先不取的新附件，记进 `laters` 并从待下载列表拿掉。 */
internal suspend fun Engine.putOff(items: MutableList<Engine.Item>, pass: Engine.Pass): Int {
    val kept = ArrayList<Engine.Item>(items.size)
    val deferred = ArrayList<LaterFile>()
    for (item in items) {
        if (isLater(item, pass)) {
            val r = item.remote!!
            deferred += LaterFile(item.path, r.path, r.version)
        } else {
            kept += item
        }
    }
    if (deferred.isNotEmpty()) {
        ledger.together {
            for (one in deferred) ledger.putLater(one)
        }
        items.clear()
        items.addAll(kept)
    }
    return ledger.laters().size
}

/** 应用里给还没取下来的附件改过名、挪过地方，或者删除了（`allowed`）：同步时在对面把改名或删除做完！ */
internal suspend fun Engine.moveLaters(
    items: MutableList<Engine.Item>,
    pass: Engine.Pass,
    report: Engine.Report,
    again: MutableSet<String>,
) {
    val all = ledger.laters()
    if (all.isEmpty()) return
    val allowed = ledger.allowed()
    val remoteFiles = items.mapNotNull { it.remote }.associateBy { it.path.canon() }
    for (one in all) {
        // 用户在应用里把未下载的附件删掉了（进了 `allowed`）：若可写且非只收，去对面删掉！
        if (one.path in allowed) {
            if (!writes || currentHabits.direction == Direction.Receive) {
                ledger.together {
                    ledger.dropLater(one.path)
                    ledger.disallow(one.path)
                }
                continue
            }
            if (pass.isHolding) {
                report.isWaiting = true
                continue
            }
            try {
                if (batch != null) {
                    remote.remove(one.there, one.version, pass.traits)
                    val staged = Engine.Staged(
                        Ledger.Pushed(one.path, one.there, "", null),
                        intend = {},
                        agree = {
                            ledger.dropLater(one.path)
                            ledger.disallow(one.path)
                            journal?.add(StepKind.Removed, one.there)
                        },
                        undo = {},
                    )
                    synchronized(pass.basket) { pass.basket += staged }
                } else {
                    remote.remove(one.there, one.version, pass.traits)
                    ledger.together {
                        ledger.dropLater(one.path)
                        ledger.disallow(one.path)
                    }
                    journal?.add(StepKind.Removed, one.there)
                    report.didWork = true
                }
                items.removeAll { it.path == one.there.canon() && it.local == null }
            } catch (_: Refused.Changed) {
                again += one.path
            } catch (err: Exception) {
                report.troubles[one.path] = Engine.trouble(err).message
            }
            continue
        }

        // 应用里给未下载的附件改了名（`one.path != one.there.canon()`）：让对面跟着改名！
        if (one.path != one.there.canon() && writes && currentHabits.direction != Direction.Receive) {
            if (pass.isHolding) {
                report.isWaiting = true
                continue
            }
            val goal = if (remote.isCaseBlind) remote.spell(one.path) else one.path
            val currentVer = remoteFiles[one.there.canon()]?.version ?: one.version
            try {
                if (pass.traits.canMove || batch != null) {
                    val movedVer = remote.move(one.there, goal, currentVer, pass.traits)
                    if (batch != null) {
                        val staged = Engine.Staged(
                            Ledger.Pushed(one.path, goal, "", movedVer, old = one.there.canon()),
                            intend = {},
                            agree = {
                                ledger.putLater(LaterFile(one.path, goal, movedVer))
                                ledger.unmove(listOf(one.path))
                                journal?.add(StepKind.Moved, one.there, goal)
                            },
                            undo = {},
                        )
                        synchronized(pass.basket) { pass.basket += staged }
                    } else {
                        ledger.together {
                            ledger.putLater(LaterFile(one.path, goal, movedVer))
                            ledger.unmove(listOf(one.path))
                        }
                        journal?.add(StepKind.Moved, one.there, goal)
                        report.didWork = true
                    }
                    items.removeAll { it.path == one.there.canon() && it.local == null }
                }
            } catch (_: Refused.Changed) {
                again += one.path
            } catch (_: Refused) {
                // 不支持直接 MOVE（如 S3）：保持 later 映射，等真正点开下载后再上传改名。
            } catch (err: Trouble) {
                if (err.code == Trouble.Code.BadCredentials || err.code == Trouble.Code.Untrusted) report.stopped = err
                else report.troubles[one.path] = err.message
            }
        }
    }
}

/** 用户主动点开了还没下载的附件：不管当前是不是流量网、是不是 `Asked`，立刻去对面取下来落盘并记进 `bases`！ */
internal suspend fun Engine.bring(path: String): String = withContext(Dispatchers.Default) {
    ledger.belong(remote.identity)
    remote.use(ledger, writes)
    val norm = path.canon()
    val later = ledger.laterAt(norm) ?: run {
        if (folder.run { it.item(path) != null }) return@withContext path
        throw Trouble(Trouble.Code.NotFound, "“${Paths.name(path)}”不在了")
    }
    if (batch != null) {
        // Git 批量对象需要先确保本地树缓存就绪并声明要取的单个文件。
        if (batch.head == null) remote.list()
        batch.expect(listOf(RemoteFile(later.there, later.version)))
    }
    val (data, version) = try {
        remote.read(later.there, later.version)
    } catch (_: Refused.Changed) {
        remote.read(later.there, null)
    } finally {
        batch?.tidy()
    }
    val expected = if (version.size >= 0) version.size else data.size.toLong()
    tellArriving(data.size.toLong(), expected)
    folder.run { f ->
        if (f.item(later.path) == null) f.write(data, later.path, null)
    }
    val hash = Digest.version(data)
    ledger.together {
        ledger.dropLater(norm)
        // 如果还没在对面完成改名（如 S3），保持 base 指向 `later.there` 或记新 `base`：
        if (later.there.canon() == norm) {
            ledger.agree(Ledger.Base(norm, later.there, hash, version), keptText(later.path, data))
        } else {
            // 原名留给下一趟同步按改名同步到对面。
            ledger.agree(Ledger.Base(later.there.canon(), later.there, hash, version), keptText(later.path, data))
        }
    }
    journal?.let {
        it.add(StepKind.Taken, later.path)
        it.end(null)
    }
    later.path
}

/** 只发模式下，人专门点“从对面取回这一篇/这一夹”：把对面有的取下来合并进本地。 */
internal suspend fun Engine.reclaim(prefix: String): Int = withContext(Dispatchers.Default) {
    ledger.belong(remote.identity)
    remote.use(ledger, writes)
    val normPrefix = prefix.trim('/').canon()
    val there = remote.list()
    val wanted = there.files.filter { normPrefix.isEmpty() || Paths.isInside(it.path, normPrefix) }
        .sortedWith(compareBy(byCode) { it.path })
    if (wanted.isEmpty()) return@withContext 0
    batch?.expect(wanted)
    var count = 0
    try {
        for (file in wanted) {
            val (data, version) = remote.read(file.path, file.version)
            val hash = Digest.version(data)
            val norm = file.path.canon()
            val existing = folder.run { it.item(file.path)?.let { item -> it.read(item.path) } }
            if (existing == null) {
                folder.run { it.write(data, file.path, null) }
                count += 1
            } else if (!existing.contentEquals(data)) {
                val baseHash = ledger.bases()[norm]?.hash
                val baseBytes = baseHash?.let(ledger::text)
                val merged = mergeOrAside(file.path, existing, data, baseBytes)
                if (merged != null) count += 1
            }
            val finalLocal = folder.run { it.read(file.path) }
            val finalHash = Digest.version(finalLocal)
            if (finalHash == hash) {
                ledger.agree(Ledger.Base(norm, file.path, hash, version), keptText(file.path, data))
            }
            ledger.dropPassed(norm)
            if (count > 0) journal?.add(StepKind.Taken, file.path)
        }
    } finally {
        batch?.tidy()
        journal?.end(null)
    }
    count
}

private suspend fun Engine.mergeOrAside(path: String, localBytes: ByteArray, remoteBytes: ByteArray, baseBytes: ByteArray?): ByteArray? {
    val localDoc = decoded(localBytes)
    val remoteDoc = decoded(remoteBytes)
    if (Paths.isDoc(path) && localDoc != null && remoteDoc != null) {
        val baseText = baseBytes?.let { decoded(it)?.text }
        val start = if (baseText != null) Traces.Start.Agreed("") else Traces.Start.Nowhere
        val merged = Traces.merge(start, baseText, localDoc.text, remoteDoc.text)
        if (merged is com.welape.markio.text.Merge.Result.Merged) {
            val encodedBytes = com.welape.markio.text.TextCodec.encode(merged.text, localDoc.encoding)
            keep(path, localBytes)
            folder.run { it.overwrite(encodedBytes, path) }
            return encodedBytes
        }
    }
    val ext = Paths.ext(path).let { if (it.isEmpty()) "" else ".$it" }
    val copyGoal = Paths.join(Paths.folder(path), Paths.clashName(path, "服务器", now()) + ext)
    folder.run { it.add(remoteBytes, copyGoal) }
    return remoteBytes
}

internal fun Engine.keptText(path: String, data: ByteArray): ByteArray? =
    if (Paths.isDoc(path) && data.size <= History.MOST_MERGED) data else null
