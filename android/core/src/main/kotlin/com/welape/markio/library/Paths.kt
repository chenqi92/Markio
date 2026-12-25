package com.welape.markio.library

import com.welape.markio.text.Graphemes
import com.welape.markio.text.canon
import com.welape.markio.text.isNumeric
import java.time.Instant
import java.time.ZoneId
import java.time.format.DateTimeFormatter
import java.util.Locale

/** 来源里的相对路径：`/` 隔开，开头没有斜杠。拿来查表之前先过 `canon()`，两种拼法的重音字母是同一个。 */
internal object Paths {
    fun isDoc(path: String): Boolean = ext(path).lowercase(Locale.ROOT) in kinds

    private val kinds = setOf("md", "markdown", "mkd", "mdown")

    fun name(path: String): String = path.substringAfterLast('/')

    fun folder(path: String): String = path.substringBeforeLast('/', "")

    fun join(folder: String, name: String): String = if (folder.isEmpty()) name else "$folder/$name"

    /** 不带点。 */
    fun ext(path: String): String {
        val name = name(path)
        val dot = name.lastIndexOf('.')
        return if (dot > 0) name.substring(dot + 1) else ""
    }

    fun stem(path: String): String {
        val ext = ext(path)
        return if (ext.isEmpty()) name(path) else name(path).dropLast(ext.length + 1)
    }

    /** `path` 是不是就是 `folder`，或者在它里面。 */
    fun isInside(path: String, folder: String): Boolean {
        val inner = path.canon()
        val outer = folder.canon()
        return inner == outer || (outer.isNotEmpty() && inner.startsWith("$outer/"))
    }

    fun same(a: String, b: String): Boolean = a.canon() == b.canon()

    /** 是不是正经的相对路径。点开头的归系统和同步用，不许碰；NAS 自己留着用的名字，放进去就看不见了。 */
    fun check(path: String): String {
        val isSound = path.split('/').all { part ->
            part.isNotEmpty() && !Skipped.hides(part) && bytes(part) <= 255 && part.none { it.code < 32 || it.code == 127 }
        }
        if (!isSound) throw Trouble(Trouble.Code.InvalidName, "“$path”不能当文件名")
        return path
    }

    /** 这个名字放得进这台设备的文件夹。 */
    fun isSound(name: String): Boolean = try {
        check(name)
        true
    } catch (_: Trouble) {
        false
    }

    /** 文件名最长 255 个字节，编号和扩展名要占掉一些。 */
    const val LONGEST = 240

    /** 用户起的名字变成哪里都放得下的文件名。 */
    fun clean(name: String): String {
        val plain = String(CharArray(name.length) { at -> name[at].let { if (it.code < 32 || it.code == 127 || it in "/\\:*?\"<>|") ' ' else it } })
        return cut(plain.split(' ').filter { it.isNotEmpty() }.joinToString(" ").trimStart('.'), LONGEST).trim { it == '\t' || Character.isSpaceChar(it) }
    }

    const val UNNAMED = "未命名"

    /** 新建以后一直没起名字的。 */
    fun isUnnamed(path: String): Boolean {
        val rest = stem(path).takeIf { it.startsWith(UNNAMED) }?.substring(UNNAMED.length) ?: return false
        return rest.isEmpty() || rest[0] == ' ' && rest.drop(1).all { it in '0'..'9' }
    }

    /** 从尾上去掉几个字，直到装得下。一个字不会被切成两半。 */
    fun cut(text: String, most: Int): String {
        if (bytes(text) <= most) return text
        val out = StringBuilder()
        var size = 0
        for (letter in Graphemes.split(text)) {
            size += bytes(letter)
            if (size > most) break
            out.append(letter)
        }
        return out.toString()
    }

    /** 写成 UTF-8 有多少个字节。 */
    fun bytes(text: String): Int = text.sumOf { unit ->
        when {
            unit.code < 0x80 -> 1
            unit.code < 0x800 -> 2
            // 一对代理合起来是四个字节。
            unit.isSurrogate() -> 2
            else -> 3
        }
    }

    /** `茶.md`、`茶 2.md`、`茶 3.md`…… */
    fun numbered(path: String): Sequence<String> {
        val end = ext(path).let { if (it.isEmpty()) "" else ".$it" }
        return generateSequence(1) { it + 1 }.map { if (it == 1) path else join(folder(path), "${stem(path)} $it$end") }
    }

    // 冲突副本

    /** 合不上时另一份的名字，不带文件夹和扩展名：`原名（冲突 设备名 2026-12-22 1405）`。三端写得一样，互相认得。 */
    fun clashName(path: String, device: String, date: Instant = Instant.now()): String {
        val label = cut(clean(device.filter { it !in "（）" }), 48).ifEmpty { "另一台设备" }
        val time = DateTimeFormatter.ofPattern("uuuu-MM-dd HHmm", Locale.ROOT).withZone(ZoneId.systemDefault()).format(date)
        val mark = "（冲突 $label $time）"
        // 副本自己又冲突时，不要一层套一层。
        return cut(stem(clashOriginal(path) ?: path), LONGEST - bytes(mark)) + mark
    }

    /** 冲突副本是从哪一篇分出来的。不是副本就是空的。只看名字，这样别的设备同步过去也认得。 */
    fun clashOriginal(path: String): String? {
        val stem = stem(path)
        val mark = stem.lastIndexOf("（冲突 ")
        val end = stem.lastIndexOf('）')
        if (mark <= 0 || end < mark + 4) return null
        val isNumbered = Graphemes.split(stem.substring(end + 1)).all { it == " " || isNumeric(it.codePointAt(0)) }
        val ext = ext(path).let { if (it.isEmpty()) "" else ".$it" }
        return if (isNumbered) join(folder(path), stem.substring(0, mark) + ext) else null
    }
}
