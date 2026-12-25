package com.welape.markio.library

import com.welape.markio.text.byCode
import com.welape.markio.text.canon
import java.util.Locale

// MARK: - 整夹改名自动跟随 + 只发模式 + 方向切换

/**
 * 这一趟开跑前，检查之前勾上或去掉的文件夹是不是整夹改了名（本地改的，或者对面改的）。
 * 认出来了就让 `rechoose` 把 `Habits.folders` 跟着搬过去，并返回刚才搬过的旧文件夹名单：
 * 这一趟里那些旧位置上的 `bases` 还要留着参与 `Renames` 配对，这样对面的文件夹才能跟着一起改名！
 */
internal suspend fun Engine.followFolders(
    bases: Map<String, Ledger.Base>,
    known: Map<String, Ledger.Hash>,
    local: Folder.Listing,
    there: RemoteListing,
): Set<String> {
    val startHabits = currentHabits
    if (startHabits.folders.isAll) return emptySet()
    val isBlind = remote.isCaseBlind || folder.isCaseBlind
    val strays = ledger.strays()
    val moves = ledger.moves()
    val prevRemoteFolders = ledger.lines()
    var nextTicks = startHabits.folders
    val followed = HashSet<String>()

    for (mark in startHabits.folders.marks) {
        val root = mark.folder
        if (root.isEmpty()) continue
        if (mark.isOn) {
            // 1. 勾着要同步的一夹：看是不是本地整夹改了名，或者对面整夹改了名。
            val underBases = bases.values.filter { Paths.isInside(it.path, root) && it.path != root }
            if (underBases.isEmpty()) continue
            val localSet = local.items.mapTo(HashSet()) { it.path.canon() }
            val remoteSet = there.files.mapTo(HashSet()) { it.path.canon() }

            // 情况 A：本地这一夹整个不见了，文件出现在本地另一个新文件夹里（优先看 moves，再看 stamp/hash 投票）。
            if (underBases.none { it.path in localSet } && !local.hides(root)) {
                val target = renamedFolder(
                    root = root,
                    were = underBases.map { it.path },
                    isBlind = isBlind,
                    candidatesFor = { oldPath ->
                        val moved = moves[oldPath]?.let { listOf(it) }
                        if (!moved.isNullOrEmpty()) return@renamedFolder moved
                        val oldHash = known[oldPath]?.hash ?: bases[oldPath]?.hash
                        val oldStamp = known[oldPath]?.stamp
                        local.items.filter { item ->
                            val p = item.path.canon()
                            p !in bases && (oldStamp != null && oldStamp.isNotEmpty() && item.stamp == oldStamp || strays[p] == oldHash)
                        }.map { it.path.canon() }
                    },
                    wasAlreadyThere = { candidate ->
                        bases.keys.any { Paths.isInside(it, candidate) } || strays.keys.any { Paths.isInside(it, candidate) }
                    },
                )
                if (target != null) {
                    nextTicks = nextTicks.moved(root, target, isBlind)
                    followed += root
                    continue
                }
            }

            // 情况 B：对面这一夹整个不见了，文件出现在对面另一个新文件夹里。
            if ((batch != null || there.isWhole && there.why(root) == null) && underBases.none { it.path in remoteSet }) {
                val byTag = HashMap<String, MutableList<String>>()
                val bySize = HashMap<Long, MutableList<String>>()
                for (rf in there.files) {
                    val p = rf.path.canon()
                    if (p in bases) continue
                    rf.version.tag?.let { byTag.getOrPut(it) { ArrayList() }.add(p) }
                    if (rf.version.size > 0) bySize.getOrPut(rf.version.size) { ArrayList() }.add(p)
                }
                val target = renamedFolder(
                    root = root,
                    were = underBases.map { it.path },
                    isBlind = isBlind,
                    candidatesFor = { oldPath ->
                        val b = bases[oldPath] ?: return@renamedFolder emptyList()
                        val tagMatches = b.version.tag?.let { byTag[it] }
                        if (!tagMatches.isNullOrEmpty()) tagMatches
                        else if (b.version.size > 0) bySize[b.version.size].orEmpty()
                        else emptyList()
                    },
                    wasAlreadyThere = { candidate ->
                        prevRemoteFolders.any { Paths.isInside(it, candidate) }
                    },
                )
                if (target != null) {
                    nextTicks = nextTicks.moved(root, target, isBlind)
                    followed += root
                }
            }
        } else {
            // 2. 去掉了勾（不要同步）的一夹：如果对面整夹改了名（旧文件夹没了，新文件夹冒出来），新名字也接着不要！
            if (prevRemoteFolders.none { Paths.isInside(it, root) }) continue
            val remoteFoldersNow = remoteFolderSet(there)
            if (remoteFoldersNow.any { Paths.isInside(it, root) }) continue
            // 找对面刚消失的以 root 开头的子路径结构，是否完整搬到了某个上趟没见过的新前缀下
            val subFilesWere = prevRemoteFolders.filter { Paths.isInside(it, root) && it != root }
            if (subFilesWere.isNotEmpty()) {
                val freshFolders = remoteFoldersNow.filter { f -> prevRemoteFolders.none { Paths.isInside(it, f) || Paths.isInside(f, it) } }
                val target = renamedBySuffix(root, subFilesWere, freshFolders, isBlind)
                if (target != null) {
                    nextTicks = nextTicks.moved(root, target, isBlind)
                }
            }
        }
    }

    if (nextTicks != startHabits.folders) {
        val updated = startHabits.copy(folders = nextTicks)
        setHabits(updated)
        rechoose(updated)
    }
    return followed
}

private fun remoteFolderSet(there: RemoteListing): Set<String> {
    val set = HashSet<String>()
    for (f in there.files) {
        var at = Paths.folder(f.path.canon())
        while (at.isNotEmpty() && set.add(at)) at = Paths.folder(at)
    }
    return set
}

private fun renamedBySuffix(root: String, oldSubfolders: List<String>, freshFolders: List<String>, isBlind: Boolean): String? {
    val rootNorm = root.canon()
    fun spelled(s: String) = s.canon().let { if (isBlind) it.uppercase(Locale.ROOT) else it }
    val suffixes = oldSubfolders.map { it.canon().substring(rootNorm.length) } // "/sub"
    val votes = HashMap<String, Int>()
    for (suf in suffixes) {
        for (f in freshFolders) {
            if (spelled(f).endsWith(spelled(suf)) && f.length > suf.length) {
                val prefix = f.substring(0, f.length - suf.length)
                if (prefix.isNotEmpty()) votes[prefix] = (votes[prefix] ?: 0) + 1
            }
        }
    }
    val best = votes.entries.maxByOrNull { it.value } ?: return null
    return if (best.value * 2 >= suffixes.size) best.key else null
}

internal fun renamedFolder(
    root: String,
    were: List<String>,
    isBlind: Boolean,
    candidatesFor: (String) -> List<String>,
    wasAlreadyThere: (String) -> Boolean,
): String? {
    if (were.isEmpty()) return null
    val rootNorm = root.canon()
    fun spelled(s: String) = s.canon().let { if (isBlind) it.uppercase(Locale.ROOT) else it }
    val votes = HashMap<String, Int>()
    val sample = if (were.size > 60) were.take(60) else were
    for (old in sample) {
        val norm = old.canon()
        if (!norm.startsWith("$rootNorm/")) continue
        val tail = norm.substring(rootNorm.length) // "/..."
        val hits = candidatesFor(old)
        if (hits.size > 50) continue
        val distinctRoots = HashSet<String>()
        for (cand in hits) {
            val cNorm = cand.canon()
            if (spelled(cNorm).endsWith(spelled(tail)) && cNorm.length > tail.length) {
                val prefix = cNorm.substring(0, cNorm.length - tail.length)
                if (prefix.isNotEmpty() && spelled(prefix) != spelled(rootNorm)) {
                    distinctRoots += prefix
                }
            }
        }
        for (r in distinctRoots) votes[r] = (votes[r] ?: 0) + 1
    }
    val ranked = votes.entries.sortedByDescending { it.value }
    for ((folder, count) in ranked) {
        if (count * 2 >= sample.size && !wasAlreadyThere(folder)) return folder
    }
    return null
}

/** 记住这一趟对面见过的文件夹，并清理 WebDAV 关掉的文件夹的时间缓存。 */
internal fun Engine.remember(there: RemoteListing, reach: Realm) {
    if (there.isWhole || batch != null) {
        ledger.setLines(remoteFolderSet(there))
    }
    if (!reach.isWhole) {
        val cached = ledger.folders()
        if (cached != null) {
            val filtered = cached.mapValues { (folder, seen) -> if (folder.isNotEmpty() && reach.shuts(folder)) null else seen }
            if (filtered != cached) ledger.setFolders(filtered)
        }
    }
}

/** 方向和上一趟不一样了，先把账本调顺再跑。 */
internal fun Engine.turn(there: RemoteListing, localHashes: Map<String, String>) {
    val dir = currentHabits.direction
    val prev = Direction.of(ledger.fact("direction"))
    if (ledger.fact("direction") == null) {
        if (dir == Direction.Send) ledger.rebase(dir, there.files, localHashes)
        else ledger.setFact("direction", dir.code)
        return
    }
    if (prev != dir) {
        ledger.rebase(dir, there.files, localHashes)
    }
}

/** 只发模式下，记录对面的异动（多了或者改了的不拿、也不盖，只在记录里说一声，每版只说一次）。 */
internal fun Engine.tellSendOnly(items: List<Engine.Item>) {
    if (currentHabits.direction != Direction.Send) return
    val alreadySaid = ledger.passed()
    for (item in items) {
        val file = item.remote ?: continue
        val prev = alreadySaid[item.path]
        if (prev != null && prev.isSame(file.version)) continue
        if (item.base == null && item.local == null) {
            journal?.add(StepKind.Said, file.path, "对面有这个文件，只发模式没有取")
            ledger.notePassed(item.path, file.version)
        } else if (item.local != null && (item.base == null || !item.base!!.isAt(file))) {
            // 如果对面其实已经和本地内容一模一样，在 `hand` 里已经直接 `agree` 了，不会留到这里；能对不上的才说。
            if (file.version.hash != null && item.hash != null) {
                val localBytes = runCatching { folder.read(item.local!!) }.getOrNull()
                if (localBytes != null && remote.hashOf(localBytes) == file.version.hash) continue
            }
            val exists = ledger.bases()[item.path]?.isAt(file) == true
            if (!exists) {
                journal?.add(StepKind.Said, file.path, "对面改过了，只发模式没有盖掉")
                ledger.notePassed(item.path, file.version)
            }
        }
    }
}

/** 只发模式下处理单个条目：只上传本地新增/在已知同一版基础上改动的、只删除以前同步过（在 `shadows` 或本次以后新 `agree` 的）且对面没改过的；绝不下载、绝不覆盖对面改过的！ */
internal suspend fun Settling.hand() {
    val base = item.base
    val local = item.local
    val file = item.remote

    when {
        // 1. 本地有、对面没有：无论是全新还是对面删了，只发模式把本地的发上去！
        local != null && file == null -> {
            if (!engine.writes) return
            if (engine.batch?.ignores(local.canon()) == true && item.path !in pass.moved) return
            if (isWaitingForSend()) return
            pushFromSendOnly(local, engine.placeOf(item, local), null)
            ledger.dropPassed(item.path)
        }
        // 2. 两边都有：
        local != null && file != null -> {
            // 若对面和已知 base 是同一版：本地改了就正常推上去；本地没改就无事可做。
            if (base != null && base.isAt(file)) {
                ledger.dropPassed(item.path)
                if (!engine.writes || item.hash == base.hash) return
                if (isWaitingForSend()) return
                pushFromSendOnly(local, file.path, base)
                return
            }
            // 对面不是已知 base（或者根本没有 base）：先看内容散列是不是其实一模一样！一模一样就直接认作达成一致，不下载也不覆盖。
            val localData = runCatching { engine.folder.run { it.read(local) } }.getOrNull()
            if (localData != null) {
                val localHash = Digest.version(localData)
                val remoteSame = when {
                    file.version.hash != null -> engine.remote.hashOf(localData) == file.version.hash
                    file.version.size == localData.size.toLong() && base == null -> {
                        val read = runCatching { engine.remote.read(file.path, file.version) }.getOrNull()
                        read != null && read.data.contentEquals(localData)
                    }
                    else -> false
                }
                if (remoteSame) {
                    ledger.agree(Ledger.Base(item.path, file.path, localHash, file.version), engine.keptText(item.path, localData))
                    ledger.dropPassed(item.path)
                    return
                }
            }
            // 对面和本地不一样：只发模式不拿也不盖！（由 `tellSendOnly` 在记录里说一声）
        }
        // 3. 本地没有、对面有：
        local == null && file != null -> {
            if (base == null) {
                // 对面多出来的：只发模式不拿也不删！
                return
            }
            // 以前同步过的（有 base）在本地删了：如果在 `held` 里先不动；如果对面没被别人改过，去对面删掉！对面改过了就不删。
            if (item.path in pass.held || !engine.writes) return
            val shadows = ledger.shadows()
            if (shadows.isNotEmpty() && item.path !in shadows && item.path !in ledger.allowed()) {
                // 不是切进只发之前说好的、也不是应用里主动删的，不动对面。
                return
            }
            if (!base.isAt(file)) {
                // 对面已经被别人改过了，不删对面的，忘掉 base 并记一句。
                ledger.forget(item.path)
                engine.journal?.add(StepKind.Said, file.path, "对面改过了，只发模式没有删")
                ledger.notePassed(item.path, file.version)
                return
            }
            if (isWaitingForSend()) return
            deleteRemoteFromSendOnly(base, file)
        }
        else -> ledger.forget(item.path)
    }
}
