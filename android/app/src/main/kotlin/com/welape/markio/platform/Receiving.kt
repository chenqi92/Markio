package com.welape.markio.platform

import android.content.ContentResolver
import android.content.Intent
import android.net.Uri
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.runtime.snapshotFlow
import androidx.core.content.IntentCompat
import com.welape.markio.editor.keptPicture
import com.welape.markio.editor.pictureName
import com.welape.markio.library.Coding
import com.welape.markio.library.DocCard
import com.welape.markio.library.FileNode
import com.welape.markio.library.PlaceID
import com.welape.markio.library.SaveResult
import com.welape.markio.library.Trouble
import com.welape.markio.model.AppModel
import com.welape.markio.model.NOWHERE
import com.welape.markio.model.daily
import com.welape.markio.text.Graphemes
import com.welape.markio.text.Links
import com.welape.markio.text.Span
import com.welape.markio.text.TextCodec
import java.time.LocalDate
import kotlin.math.min
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.withContext

/** 别的应用分享来的一份。还没挑放在哪里，什么都没写。 */
class Gift(val title: String, val words: String, val files: List<Uri>, val type: String, val html: String = "") {
    val isEmpty get() = words.isBlank() && html.isBlank() && files.isEmpty()

    val hasWebClipCandidate: Boolean
        get() = html.isNotBlank() || words.trim().let { !it.contains('\n') && (it.startsWith("http://") || it.startsWith("https://")) }

    /** 挑好了，正在放。 */
    var isGoing by mutableStateOf(false)

    /** 给人看一眼是什么。 */
    val about get() = listOf(title, words.trim(), if (files.isEmpty()) "" else "${files.size} ${if (type.startsWith("image/")) "张图" else "个文件"}").filter { it.isNotEmpty() }.distinct().joinToString("\n")

    /** 被系统收走再回来，照这个样子记着。太长的系统不让记，只记得有过。 */
    fun kept(): List<String> = if (words.length + html.length > MOST) listOf(LOST) else listOf(title, words, type, html) + files.map(Uri::toString)

    companion object {
        private const val MOST = 100_000
        private const val LOST = "没留住"

        /** 没留住的是空的。 */
        fun of(kept: List<String>) = if (kept.size < 4) null else Gift(kept[0], kept[1], kept.drop(4).map(Uri::parse), kept[2], kept[3])
    }
}

/** 别的应用分享来的是什么，不是分享的是空的。从最近任务里翻出来的旧请求不算。 */
fun Intent.toGift(): Gift? {
    val isSeveral = action == Intent.ACTION_SEND_MULTIPLE
    if (action != Intent.ACTION_SEND && !isSeveral || flags and Intent.FLAG_ACTIVITY_LAUNCHED_FROM_HISTORY != 0) return null
    return try {
        val words = if (isSeveral) getCharSequenceArrayListExtra(Intent.EXTRA_TEXT)?.joinToString("\n\n") ?: getCharSequenceExtra(Intent.EXTRA_TEXT) else getCharSequenceExtra(Intent.EXTRA_TEXT)
        val html = getStringExtra(Intent.EXTRA_HTML_TEXT)
            ?: clipData?.takeIf { it.itemCount > 0 }?.getItemAt(0)?.htmlText.orEmpty()
        val files = if (isSeveral) IntentCompat.getParcelableArrayListExtra(this, Intent.EXTRA_STREAM, Uri::class.java).orEmpty() else listOfNotNull(IntentCompat.getParcelableExtra(this, Intent.EXTRA_STREAM, Uri::class.java))
        // 只收系统转交的地址，说是文件路径的可能指着应用自己的东西。
        Gift(getCharSequenceExtra(Intent.EXTRA_SUBJECT)?.toString()?.trim().orEmpty(), words?.toString().orEmpty(), files.filter { it.scheme == ContentResolver.SCHEME_CONTENT }.distinct(), type.orEmpty(), html)
    } catch (_: RuntimeException) {
        // 塞了别的东西，拆不开。
        Gift("", "", emptyList(), "")
    }
}

/** 收到一份分享，等人挑放在哪里。 */
fun AppModel.receive(new: Gift) = act {
    snapshotFlow { isLoaded }.first { it }
    if (new.isEmpty) throw Trouble(Trouble.Code.Unreadable, "分享过来的是空的")
    if (writable.isEmpty()) throw Trouble(Trouble.Code.ReadOnly, NOWHERE)
    gift = new
}

/** 拆开的一样：一段自己成篇的文字，或者放进附件的一个文件。 */
private sealed interface Got {
    class Words(val name: String, val text: String) : Got
    class Thing(val name: String, val data: ByteArray, val isPicture: Boolean) : Got
}

/** 全部读进来，有一样读不出来就抛，那时还什么都没写。 */
private suspend fun ContentResolver.unwrap(gift: Gift): List<Got> {
    val most = min(100L shl 20, Runtime.getRuntime().maxMemory() / 4)
    var size = 0L
    return gift.files.map { uri ->
        val got = receive(uri)
        if (got.data.isEmpty()) throw Trouble(Trouble.Code.Unreadable, "“${got.name}”是空的")
        size += got.data.size
        if (size > most) throw Trouble(Trouble.Code.TooLarge, "一共太大了，分几次来")
        val type = getType(uri) ?: gift.type.takeIf { '*' !in it && it.isNotEmpty() } ?: mimeOf(got.name)
        val picture = keptPicture(got, type)
        when {
            picture != null -> Got.Thing(pictureName(picture.second), picture.first, isPicture = true)
            isNote(got.name, type) -> words(got) ?: Got.Thing(got.name, got.data, isPicture = false)
            else -> Got.Thing(got.name, got.data, isPicture = false)
        }
    }
}

/** 是一篇文字，不是表格、日志那一类文件。 */
private fun isNote(name: String, type: String) = FileNode.Kind.of(name) == FileNode.Kind.DOC || type.startsWith("text/") && name.substringAfterLast('.', "").lowercase().let { it.isEmpty() || it == "txt" }

private suspend fun words(got: Dropped): Got? = withContext(Dispatchers.Default) {
    try {
        Got.Words(got.name.substringBeforeLast('.', got.name), TextCodec.decode(got.data).text)
    } catch (_: TextCodec.Failure) {
        null
    }
}

/**
 * 放进 [place]：新写一篇，或者接在今日笔记后面，然后打开它。图和别的文件放进那一篇旁边的“附件”。
 *
 * 没放成的，已经放好的收回去，这一份还在手上，可以换个地方再放。
 */
fun AppModel.accept(gift: Gift, place: PlaceID, isToday: Boolean, files: ContentResolver) = act {
    if (gift.isGoing) return@act
    gift.isGoing = true
    val put = ArrayList<String>()
    try {
        val got = files.unwrap(gift)
        val day = LocalDate.now()
        val folder = if (isToday) daily(day).first.substringBeforeLast('/') else ""
        suspend fun link(one: Got.Thing): String {
            val path = library.attach(one.data, one.name, if (folder.isEmpty()) "附件" else "$folder/附件", place).also { put += it }
            val from = if (folder.isEmpty()) "一.md" else "$folder/一.md"
            return if (one.isPicture) Links.picture(path, from) else Links.file(path, from)
        }
        val notes = got.filterIsInstance<Got.Words>()
        val own = listOf(Coding().unify(gift.words).trim('\n')).filter { it.isNotBlank() } + got.filterIsInstance<Got.Thing>().map { link(it) }
        val card = if (isToday) {
            val title = gift.title.takeIf { it.isNotEmpty() && it !in gift.words }
            append((listOfNotNull(title) + own + notes.map { Coding().unify(it.text).trim('\n') }).joinToString("\n\n"), day, place)
        } else {
            // 一个文字文件就是一篇，不和别的揉在一起。
            val all = notes.map { it.name to it.text } + if (own.isEmpty()) emptyList() else listOf(name(gift) to own.joinToString("\n\n", postfix = "\n"))
            all.map { (name, text) -> library.create(place, "", name, text).also { put += it.path } }.last() to 0
        }
        put.clear()
        if (this.gift === gift) this.gift = null
        refresh()
        note(card.first)
        show(card.first.id, if (card.second > 0) AppModel.Spot.Words(Span.at(card.second)) else null)
        visitor = card.first.id
    } catch (error: Throwable) {
        for (path in put) try { library.trash(path, place) } catch (_: Trouble) { }
        throw error
    } finally {
        gift.isGoing = false
    }
}

/** 接在今日笔记后面，还没有就先写一篇。原来的字一个都不动。返回那一篇，和新的从第几个字开始。 */
private suspend fun AppModel.append(words: String, day: LocalDate, place: PlaceID): Pair<DocCard, Int> {
    val (path, head) = daily(day)
    // 手上正写着的先存好，接上去的才在最后面。
    keeping.saveAll()
    var opened = try {
        library.open(path, place)
    } catch (trouble: Trouble) {
        if (trouble.code != Trouble.Code.NotFound) throw trouble
        return library.create(place, path.substringBeforeLast('/'), "$day", "$head$words\n") to head.length
    }
    while (true) {
        val line = opened.coding.newline.text
        val old = opened.text
        val gap = when { old.isEmpty() || old.endsWith(line + line) -> ""; old.endsWith(line) -> line; else -> line + line }
        val new = old + gap + (words + "\n").replace("\n", line)
        when (val done = library.save(opened.card.id, new, opened.version)) {
            is SaveResult.Written -> return (opened.card to old.length + gap.length).also { tell(opened.card.id) }
            is SaveResult.ChangedOnDisk -> opened = opened.copy(text = done.text, version = done.version)
        }
    }
}

/** 新的一篇叫什么：带着题目的用题目，不然用开头那一行，网址用它是哪里的。只有图的照图叫。 */
private fun name(gift: Gift): String {
    if (gift.title.isNotEmpty()) return gift.title
    val line = gift.words.lineSequence().map { it.trim().trimStart('#', '>', '-', '*', ' ') }.firstOrNull { it.isNotBlank() } ?: return pictureName("").removeSuffix(".")
    val host = if (line.none(Char::isWhitespace)) Uri.parse(line).takeIf { it.scheme == "http" || it.scheme == "https" }?.host else null
    return host ?: Graphemes.split(line.take(2_000)).take(40).joinToString("")
}
