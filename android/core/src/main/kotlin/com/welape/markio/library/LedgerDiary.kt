package com.welape.markio.library

import com.welape.markio.text.byCode
import java.time.Instant
import java.time.ZoneId
import java.time.format.DateTimeFormatter
import java.util.Locale
import java.util.concurrent.locks.ReentrantLock
import kotlin.concurrent.withLock

/** 一趟里对一个文件做了什么。 */
enum class StepKind(val code: Int) {
    /** 从对面取进来（新建或合并）。 */
    Taken(1),
    /** 写给了对面。 */
    Sent(2),
    /** 对面删了，本地放进回收站。 */
    Trashed(3),
    /** 本地删了，对面也跟着删。 */
    Removed(4),
    /** 改名或挪地方，`why` 里写新位置。 */
    Moved(5),
    /** 合不上，另存了一份冲突副本。 */
    Split(6),
    /** 这一个没同步成，`why` 里写原因。 */
    Failed(7),
    /** 只在记录里说一声（如只发模式下对面多出来的或改过的）。 */
    Said(8);

    companion object {
        fun of(code: Int): StepKind = entries.firstOrNull { it.code == code } ?: Said
    }
}

data class SyncStep(
    val kind: StepKind,
    val path: String,
    val why: String? = null,
)

/** 一趟同步留下的记录。什么都没做的那些趟不记。 */
data class SyncPass(
    val id: Long,
    val date: Instant,
    /** 连着几趟都是同一个原因没成时，合在这一行里，写到什么时候为止。 */
    val until: Instant? = null,
    val taken: Int = 0,
    val sent: Int = 0,
    val removed: Int = 0,
    val moved: Int = 0,
    val failed: Int = 0,
    /** 整处没成的原因，或者几个文件没成的汇总。 */
    val why: String? = null,
) {
    val summary: String
        get() {
            val parts = ArrayList<String>()
            if (taken > 0) parts += "收 $taken 个"
            if (sent > 0) parts += "传 $sent 个"
            if (moved > 0) parts += "挪 $moved 个"
            if (removed > 0) parts += "删 $removed 个"
            if (why != null) parts += why
            return if (parts.isEmpty()) "同步好了" else parts.joinToString("，")
        }
}

internal const val MOST_PASSES = 2_000
private const val KEPT_DAYS = 30L

internal fun Ledger.openPass(at: Instant): SyncPass {
    val id = db.transaction {
        db.run("INSERT INTO passes (at, taken, sent, removed, moved, failed) VALUES (?, 0, 0, 0, 0, 0)", at)
        val newId = db.lastID
        val cutoff = at.minusSeconds(KEPT_DAYS * 86_400L)
        db.run("DELETE FROM steps WHERE pass IN (SELECT id FROM passes WHERE at < ? OR id <= ?)", cutoff, newId - MOST_PASSES)
        db.run("DELETE FROM passes WHERE at < ? OR id <= ?", cutoff, newId - MOST_PASSES)
        newId
    }
    return SyncPass(id = id, date = at)
}

internal fun Ledger.addSteps(passId: Long, steps: List<SyncStep>) {
    if (steps.isEmpty()) return
    db.transaction {
        for (step in steps) {
            db.run("INSERT INTO steps (pass, kind, path, why) VALUES (?, ?, ?, ?)", passId, step.kind.code, step.path, step.why)
        }
    }
}

internal fun Ledger.tallyPass(pass: SyncPass) {
    db.run(
        "UPDATE passes SET until = ?, taken = ?, sent = ?, removed = ?, moved = ?, failed = ?, why = ? WHERE id = ?",
        pass.until, pass.taken, pass.sent, pass.removed, pass.moved, pass.failed, pass.why, pass.id,
    )
}

internal fun Ledger.setPassUntil(passId: Long, until: Instant) {
    db.run("UPDATE passes SET until = ? WHERE id = ?", until, passId)
}

internal fun Ledger.passes(most: Int = MOST_PASSES, before: Long? = null): List<SyncPass> {
    val limit = most.coerceIn(1, MOST_PASSES)
    return if (before == null) {
        db.rows(
            "SELECT id, at, until, taken, sent, removed, moved, failed, why FROM passes ORDER BY id DESC LIMIT ?",
            limit,
            map = ::readPassRow,
        )
    } else {
        db.rows(
            "SELECT id, at, until, taken, sent, removed, moved, failed, why FROM passes WHERE id < ? ORDER BY id DESC LIMIT ?",
            before, limit,
            map = ::readPassRow,
        )
    }
}

private fun readPassRow(row: Database.Row) = SyncPass(
    id = row.long(0),
    date = row.date(1) ?: Instant.EPOCH,
    until = row.date(2),
    taken = row.int(3),
    sent = row.int(4),
    removed = row.int(5),
    moved = row.int(6),
    failed = row.int(7),
    why = row.maybe(8),
)

internal fun Ledger.steps(pass: Long): List<SyncStep> =
    db.rows("SELECT kind, path, why FROM steps WHERE pass = ? ORDER BY rowid", pass) { row ->
        SyncStep(StepKind.of(row.int(0)), row.text(1), row.maybe(2))
    }

/** 一趟里做了什么，边做边记。攒一批才落一次盘，什么都没做、原因也和上次一样的，一个字都不写。 */
internal class Journal(
    private val ledger: Ledger,
    private val now: () -> Instant = Instant::now,
    private val hidden: () -> List<String> = { emptyList() },
) {
    private val lock = ReentrantLock()
    private val waiting = ArrayList<SyncStep>()
    private var sinceNano = System.nanoTime()
    private var current: SyncPass? = null

    fun add(kind: StepKind, path: String, why: String? = null) {
        val cleaned = why?.let(::clean)
        val isDue = lock.withLock {
            if (waiting.isEmpty()) sinceNano = System.nanoTime()
            waiting += SyncStep(kind, path, cleaned)
            waiting.size >= BATCH || System.nanoTime() - sinceNano > 1_000_000_000L
        }
        if (isDue) flush()
    }

    /** 攒着的落盘。记不上不能连累同步。 */
    fun flush() {
        val hasWaiting = lock.withLock { waiting.isNotEmpty() }
        if (!hasWaiting) return
        runCatching { ledger.together { write() } }
    }

    /** 半路被取消了，已经做过的也要留下来。 */
    fun close() {
        flush()
        current = null
    }

    private fun open() {
        if (current == null) current = ledger.openPass(now())
    }

    private fun write() {
        val batch = lock.withLock {
            if (waiting.isEmpty()) return
            ArrayList(waiting).also { waiting.clear() }
        }
        open()
        val pass = counted(current!!, batch)
        current = pass
        ledger.addSteps(pass.id, batch)
        ledger.tallyPass(pass)
    }

    private fun counted(pass: SyncPass, all: List<SyncStep>): SyncPass = pass.copy(
        taken = pass.taken + all.count { it.kind == StepKind.Taken },
        sent = pass.sent + all.count { it.kind == StepKind.Sent },
        removed = pass.removed + all.count { it.kind == StepKind.Trashed || it.kind == StepKind.Removed },
        moved = pass.moved + all.count { it.kind == StepKind.Moved },
        failed = pass.failed + all.count { it.kind == StepKind.Failed },
    )

    /** 这一趟完了。`why` 是整处没成的原因，`troubles` 是一个个没成的。 */
    fun end(why: String?, troubles: Map<String, String>? = null) {
        runCatching { endImpl(why, troubles) }
    }

    private fun endImpl(rawWhy: String?, troubles: Map<String, String>?) {
        val why = rawWhy?.let(::clean)
        val failed = troubles.orEmpty().entries.sortedWith { a, b -> byCode.compare(a.key, b.key) }.map { (p, w) ->
            SyncStep(StepKind.Failed, p, clean(w))
        }
        val complaint: String? = if (why == null && failed.isEmpty()) {
            null
        } else {
            val joined = (listOf(why.orEmpty()) + failed.map { "${it.path}\t${it.why.orEmpty()}" }).joinToString("\n")
            Digest.version(joined.toByteArray())
        }
        val lastParts = ledger.fact(LAST_FACT)?.split(' ')
        val isIdle = current == null && lock.withLock { waiting.isEmpty() }
        val isSame = if (lastParts != null && lastParts.isNotEmpty()) lastParts[0] == complaint else complaint == null
        if (isIdle && isSame) return
        ledger.together {
            if (!isSame && failed.isNotEmpty()) lock.withLock { waiting += failed }
            write()
            if (complaint != null) {
                open()
                val head = if (failed.isEmpty()) "" else if (failed.size > 1) "${failed.size} 个" else "“${Paths.name(failed[0].path)}”"
                val fallbackWhy = if (failed.isEmpty()) null else "${head}没同步成：${failed[0].why.orEmpty()}"
                val next = current!!.copy(why = why ?: fallbackWhy)
                current = next
                ledger.tallyPass(next)
            }
            if (!isSame) {
                val oldId = lastParts?.getOrNull(1)?.toLongOrNull()
                if (oldId != null) ledger.setPassUntil(oldId, now())
                ledger.setFact(LAST_FACT, complaint?.let { "$it ${current!!.id}" })
            }
        }
        current = null
    }

    /** 服务器的原话、网址里也许带着账号，不能进记录。 */
    private fun clean(text: String): String {
        var out = text
        for (secret in hidden()) {
            if (secret.isEmpty()) continue
            val minLen = if (secret.all { it.code < 128 }) 3 else 2
            if (secret.length >= minLen) out = out.replace(secret, "…")
        }
        return Scrubbing.clean(out)
    }

    private companion object {
        const val LAST_FACT = "complaint"
        const val BATCH = 200
    }
}

/** 去掉一句话里像账号、令牌的。 */
internal object Scrubbing {
    private val rules: List<Pair<Regex, String>> = listOf(
        Regex("(://)[^/@\\s]+@", RegexOption.IGNORE_CASE) to "$1…",
        Regex("(\\b(?:bearer|basic|token)\\s+)[A-Za-z0-9._~+/=-]{8,}", RegexOption.IGNORE_CASE) to "$1…",
        Regex("([?&](?:access_token|token|sig|signature|key|x-amz-[a-z-]+)=)[^&\\s]+", RegexOption.IGNORE_CASE) to "$1…",
        Regex("\\b(?:gh[pousr]_|github_pat_|glpat-|sl\\.)[A-Za-z0-9_.-]+", RegexOption.IGNORE_CASE) to "…",
    )

    fun clean(text: String): String {
        var out = text
        for ((regex, replacement) in rules) out = regex.replace(out, replacement)
        return out
    }
}

/** 整份记录写成文字。 */
internal object SyncText {
    private val formatter = DateTimeFormatter.ofPattern("uuuu-MM-dd HH:mm", Locale.ROOT)

    fun of(name: String, ledger: Ledger): String {
        val out = StringBuilder("$name 的同步记录\n")
        for (pass in ledger.passes(MOST_PASSES)) {
            out.append('\n').append(at(pass.date))
            if (pass.until != null) out.append(" 到 ").append(at(pass.until))
            out.append("  ").append(pass.summary).append('\n')
            for (step in ledger.steps(pass.id)) {
                out.append("    ").append(of(step)).append('\n')
            }
        }
        return out.toString()
    }

    private fun at(date: Instant): String = formatter.withZone(ZoneId.systemDefault()).format(date)

    fun of(step: SyncStep): String = when (step.kind) {
        StepKind.Taken -> "收  ${step.path}"
        StepKind.Sent -> "传  ${step.path}"
        StepKind.Trashed -> "回收站  ${step.path}"
        StepKind.Removed -> "删  ${step.path}"
        StepKind.Moved -> "挪  ${step.path} → ${step.why.orEmpty()}"
        StepKind.Split -> "另存  ${step.path}"
        StepKind.Failed -> "没成  ${step.path}：${step.why.orEmpty()}"
        StepKind.Said -> if (step.path.isEmpty()) step.why.orEmpty() else "${step.path}：${step.why.orEmpty()}"
    }
}
