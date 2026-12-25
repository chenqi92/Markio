package com.welape.markio.library

import com.welape.markio.text.canon
import java.time.Instant

/** 先不取的附件、只发模式下记过的对面版本、以及上次见过的文件夹。 */
internal data class LaterFile(
    val path: String,
    val there: String,
    val version: RemoteVersion,
)

internal fun Ledger.laters(): List<LaterFile> =
    db.rows("SELECT path, there, tag, weak, size, modified, settled FROM laters ORDER BY path") { row ->
        LaterFile(
            path = row.text(0),
            there = row.text(1),
            version = RemoteVersion(row.maybe(2), row.int(3) != 0, row.long(4), row.date(5), row.int(6) != 0),
        )
    }

internal fun Ledger.laterAt(path: String): LaterFile? =
    db.rows("SELECT path, there, tag, weak, size, modified, settled FROM laters WHERE path = ?", path.canon()) { row ->
        LaterFile(
            path = row.text(0),
            there = row.text(1),
            version = RemoteVersion(row.maybe(2), row.int(3) != 0, row.long(4), row.date(5), row.int(6) != 0),
        )
    }.firstOrNull()

internal fun Ledger.latersIn(folder: String): List<LaterFile> {
    val norm = folder.canon()
    return laters().filter { norm.isEmpty() || Paths.isInside(it.path, norm) }
}

internal fun Ledger.putLater(later: LaterFile) {
    val key = later.path.canon()
    val v = later.version
    db.transaction {
        db.run(
            "INSERT OR REPLACE INTO laters VALUES (?, ?, ?, ?, ?, ?, ?)",
            key, later.there, v.tag, v.isWeak, v.size, v.modified, v.isSettled,
        )
        for (table in listOf("bases", "sent", "allowed", "leaving", "wanted")) {
            db.run("DELETE FROM $table WHERE path = ?", key)
        }
        db.run("DELETE FROM moves WHERE now = ?", key)
    }
}

internal fun Ledger.dropLater(path: String) {
    db.run("DELETE FROM laters WHERE path = ?", path.canon())
}

/** 应用里给还没取下来的附件改了名、挪了地方：对面的 `there` 还在原处，点开时去那里取，下一趟同步再让对面跟着改名。 */
internal fun Ledger.moveLaters(moves: List<Pair<String, String>>) {
    if (moves.isEmpty()) return
    db.transaction {
        val picked = moves.mapNotNull { (from, to) -> laterAt(from)?.let { Triple(from.canon(), to.canon(), it) } }
        for ((old, _, _) in picked) db.run("DELETE FROM laters WHERE path = ?", old)
        for ((old, now, one) in picked) {
            val v = one.version
            db.run(
                "INSERT OR REPLACE INTO laters VALUES (?, ?, ?, ?, ?, ?, ?)",
                now, one.there, v.tag, v.isWeak, v.size, v.modified, v.isSettled,
            )
            val prev = db.rows("SELECT path FROM moves WHERE now = ?", old) { it.text(0) }.firstOrNull()
            db.run("DELETE FROM moves WHERE now = ?", old)
            val origin = prev ?: old
            if (origin != now) db.run("INSERT OR REPLACE INTO moves VALUES (?, ?)", origin, now)
        }
    }
}

/** 只发模式下，对每一篇上次看见对面是哪一版（说过了就不再每趟重复说）。 */
internal fun Ledger.passed(): Map<String, RemoteVersion> =
    db.rows("SELECT path, tag, size, modified FROM passed") { row ->
        row.text(0) to RemoteVersion(tag = row.maybe(1), size = row.long(2), modified = row.date(3), isSettled = true)
    }.toMap()

internal fun Ledger.notePassed(path: String, version: RemoteVersion) {
    db.run("INSERT OR REPLACE INTO passed VALUES (?, ?, ?, ?)", path.canon(), version.tag, version.size, version.modified)
}

internal fun Ledger.dropPassed(path: String) {
    db.run("DELETE FROM passed WHERE path = ?", path.canon())
}

internal fun Ledger.shadows(): Set<String> =
    db.rows("SELECT path FROM shadows") { it.text(0) }.toSet()

/** WebDAV 每个文件夹上次列目录的 HTTP 时间（秒）与全扫痕迹。 */
internal fun Ledger.folders(): Map<String, Long?>? {
    if (fact("folders_known") == null) return null
    return db.rows("SELECT path, seen FROM folders") { row ->
        row.text(0) to if (row.isNull(1)) null else row.long(1)
    }.toMap()
}

internal fun Ledger.setFolders(now: Map<String, Long?>) {
    db.transaction {
        db.run("DELETE FROM folders")
        for ((path, seen) in now) db.run("INSERT INTO folders VALUES (?, ?)", path, seen)
        setFact("folders_known", "1")
    }
}

/** 上一趟记住的对面文件夹名字（整夹改名跟随用）。 */
internal fun Ledger.lines(): List<String> =
    fact("remote_folders")?.split('\n')?.filter { it.isNotEmpty() }.orEmpty()

internal fun Ledger.setLines(folders: Collection<String>) {
    val text = folders.map { it.canon() }.distinct().sorted().joinToString("\n").ifEmpty { null }
    if (fact("remote_folders") != text) setFact("remote_folders", text)
}

/**
 * 换了同步方向（例如从“只发”切回“两边都同步”或从“只收”切到“只发”）：
 * - 切进“只发”：记下此刻已经说好的 `shadows`，那些以后本地删了才去删对面的；对面多出来的绝不删。
 * - 从“只发”切出来：两边都在、但没说好或者和 `bases` 对不上的，忘掉旧 `base`，当成“两边各有一个”去合并，绝不当成哪一边删了。
 */
internal fun Ledger.rebase(to: Direction, there: List<RemoteFile>, here: Map<String, String>) {
    db.transaction {
        db.run("DELETE FROM passed")
        if (to == Direction.Send) {
            db.run("DELETE FROM shadows")
            for (path in bases().keys) db.run("INSERT OR IGNORE INTO shadows VALUES (?)", path)
            // 先不取的附件在只发里不再算“等着取”，忘掉，两边都不动。
            db.run("DELETE FROM laters")
        } else {
            val remoteMap = there.associateBy { it.path.canon() }
            val currentBases = bases()
            val prevShadows = shadows()
            for ((path, base) in currentBases) {
                val r = remoteMap[path]
                val h = here[path]
                if (r == null && h != null && prevShadows.isNotEmpty() && path !in prevShadows) {
                    forget(path)
                } else if (r != null && h != null && (!base.isAt(r) || h != base.hash)) {
                    // 两边都在但变过：若账本没有共同原文可三方合，忘掉 base 走 meet 合并，绝不误删。
                    if (text(base.hash) == null) forget(path)
                } else if (r != null && h == null) {
                    // 只发期间本地删了没传出去，切回来不能反过来把对面的删掉，忘掉让对面补回来（或重新按需放进 laters）。
                    forget(path)
                }
            }
            db.run("DELETE FROM shadows")
        }
        setFact("direction", to.code)
    }
}
