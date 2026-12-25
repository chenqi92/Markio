package com.welape.markio.library

import com.welape.markio.text.canon
import java.io.File
import java.time.Instant
import java.util.UUID
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive

/**
 * 把应用自己建的那一处搬进用户选的文件夹。
 *
 * 先全部抄过去，一个个读回来核对，再把来源指到新地方，最后才清旧的。抄过去的边抄边记账，断在哪一步都能接着来。
 */
internal class Rehoming(private val sites: Sites, private val joining: Joining) {
    suspend fun run(place: PlaceID, tree: String) {
        val site = sites.site(place)
        val about = sites.place(place)
        if (about.origin != Place.Origin.Own) throw Trouble(Trouble.Code.Other, "“${about.name}”不是应用自己建的，不用搬")
        if (site.isMoving) throw Trouble(Trouble.Code.Other, "“${about.name}”正在搬，稍等一下")
        joining.checkApart(tree)
        site.isMoving = true
        try {
            val origin = Place.Origin.Folder(tree)
            sites.trip(place).use { book ->
                val trip = Trip(sites.folder(place), sites.probe(Roster.Entry(about.copy(origin = origin))), book)
                away { trip.begin(tree) }
                var turns = 0
                do {
                    val paths = away { trip.rest() }
                    paths.forEachIndexed { at, path ->
                        currentCoroutineContext().ensureActive()
                        away { trip.bring(path) }
                        sites.keeper.told(at + 1, paths.size, place)
                    }
                    turns += 1
                    // 抄的这会儿又写了字的，再抄一遍。连着追了两次还在写的，关上门把最后那一点补齐，中间插不进别的。
                } while (!away { trip.isDone(shutting = turns >= 2) })
                joining.swap(place) { sites.settle(sites.place(place).copy(origin = origin)) }
            }
        } finally {
            // 没搬成的，门还要再打开。
            site.folder = null
            site.isMoving = false
            sites.update(place) { it.copy(progress = null) }
        }
        clear(place)
    }

    /** 上次来源已经换好、旧的还没清完的，接着清。 */
    suspend fun clear() = sites.trips().forEach { clear(it) }

    private suspend fun clear(place: PlaceID) {
        val origin = (sites.places + sites.left.map { it.place }).firstOrNull { it.id == place }?.origin
        // 还没换过去的，旧的才是真的。
        if (origin !is Place.Origin.Folder) return
        val root = sites.leftover(place)
        val isDone = sites.trip(place).use { book -> root == null || away { isCleared(root, book) } }
        if (isDone) sites.endTrip(place)
    }

    /** 只删抄过去的那一份。后来又变过、又多出来的都留着。编号最后才拿掉，断了还找得到。 */
    private fun isCleared(root: File, book: Ledger): Boolean {
        val old = Folder(DiskTree(root.toPath()))
        var isDone = true
        for (base in book.bases().values) {
            try {
                old.remove(base.there, base.hash)
                old.tidy(Paths.folder(base.there))
            } catch (_: Folder.Changed) {
                continue
            } catch (_: Trouble) {
                isDone = false
            }
        }
        if (!isDone) return false
        File(root, Roster.MARK).delete()
        old.tidy(Paths.folder(Roster.MARK))
        // 里面还有东西就删不掉，正好。
        root.delete()
        return true
    }

    /** 从 `old` 搬到 `new` 的这一趟。`book` 里说好的，就是抄过去核对过的。 */
    private class Trip(private val old: Folder, private val new: Folder, private val book: Ledger) {
        /** 不合适的先说出来，一个都不抄。 */
        fun begin(tree: String) {
            new.peek()
            checkOutside()
            book.belong(tree)
            val taken = new.taken(rest()).filter { path -> old.version(path).let { it != null && !isMine(path, new.version(path), it) } }
            if (taken.isNotEmpty()) throw occupied(taken[0])
        }

        /** 选的就是它自己，或者在它里面：抄一遍再清旧的，就什么都没了。放个记号看看。 */
        private fun checkOutside() {
            val name = ".markio-${UUID.randomUUID()}"
            val empty = ByteArray(0)
            new.overwrite(empty, name)
            try {
                if (old.everything().any { Paths.name(it.path) == name }) throw Trouble(Trouble.Code.Exists, "选的就是它自己，换一个文件夹")
            } finally {
                new.remove(name, Digest.version(empty))
            }
        }

        /** 还没抄的、抄过以后又变了的，和抄过以后原来那边又删掉的。 */
        fun rest(): List<String> {
            val here = old.everything().filter { it.path != Roster.MARK && !Skipped.isLitter(Paths.name(it.path)) }
            here.groupBy { it.path.canon() }.values.firstOrNull { it.size > 1 }?.let {
                throw Trouble(Trouble.Code.Exists, "有两个名字看起来一样的文件：“${Paths.name(it[0].path)}”，改一个名再搬")
            }
            val hashes = Engine.hashes(old, book, here, Instant.now()) { _, trouble -> if (trouble.code != Trouble.Code.NotFound) throw trouble }
            val done = book.bases()
            val gone = done.values.filter { it.path !in hashes }.map { it.there } + book.sent().keys.filter { it !in hashes && it !in done }
            return here.map { it.path }.filter { path -> path.canon().let { it in hashes && done[it]?.hash != hashes[it] } } + gone
        }

        fun isDone(shutting: Boolean): Boolean = old.shut {
            val left = rest()
            if (left.isEmpty()) true
            else if (!shutting) false
            else {
                left.forEach(::bring)
                true
            }
        }

        fun bring(path: String) {
            val there = new.version(path)
            val data = try {
                old.read(path)
            } catch (trouble: Trouble) {
                if (trouble.code != Trouble.Code.NotFound) throw trouble
                if (there != null && isMine(path, there)) new.remove(path, there)
                return book.forget(path)
            }
            val hash = Digest.version(data)
            if (there != hash) {
                if (!isMine(path, there)) throw occupied(path)
                // 先记下要写什么。断了以后才认得出是自己抄的，不是别人的。
                book.intend(Ledger.Sent(path, null, hash, Instant.now()), null)
                new.write(data, path, there)
                if (!new.holds(path, data)) throw Trouble(Trouble.Code.Other, "“${Paths.name(path)}”没抄全，原来的都还在")
            }
            book.agree(Ledger.Base(path, path, hash, RemoteVersion.unknown), null)
        }

        /** 那里空着，或者是上次抄过去的，可以换。 */
        private fun isMine(path: String, there: String?, now: String? = null): Boolean =
            there == null || there == now || book.bases()[path.canon()]?.hash == there || book.sent(path).any { it.mine == there }

        private fun occupied(path: String) = Trouble(Trouble.Code.Exists, "那个文件夹里已经有“${Paths.name(path)}”，内容不一样，换一个文件夹")
    }
}
