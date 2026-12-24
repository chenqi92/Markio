package com.welape.markio.text

import java.nio.ByteBuffer
import java.nio.charset.CharacterCodingException
import java.nio.charset.Charset
import java.nio.charset.CodingErrorAction

/** `text` 不含 BOM，换行符保持原样。 */
data class DecodedText(val text: String, val encoding: TextCodec.Encoding, val newline: TextCodec.Newline)

/** 字节和文字之间的转换。没改过的内容读成文字再写回去，逐字节相同；做不到的一律不当文字打开。 */
object TextCodec {
    /** `code` 是存进资料库的写法，各个平台一样；`title` 是给人看的。 */
    enum class Encoding(val code: String, val title: String, internal val mark: List<Int>) {
        UTF8("utf8", "UTF-8", emptyList()),
        UTF8_BOM("utf8_bom", "UTF-8 带 BOM", listOf(0xEF, 0xBB, 0xBF)),
        UTF16_LE("utf16_le", "UTF-16 LE", listOf(0xFF, 0xFE)),
        UTF16_BE("utf16_be", "UTF-16 BE", listOf(0xFE, 0xFF)),
        GB18030("gb18030", "GB18030", emptyList());

        internal val charset: Charset
            get() = when (this) {
                UTF8, UTF8_BOM -> Charsets.UTF_8
                UTF16_LE -> Charsets.UTF_16LE
                UTF16_BE -> Charsets.UTF_16BE
                GB18030 -> Charset.forName("GB18030")
            }
    }

    /** 原文用的换行符。文字里保留着原来的，这里只说明新加的行该用哪种。 */
    enum class Newline(val code: String, val title: String) {
        LF("lf", "LF"),
        CRLF("cr_lf", "CRLF"),

        /** 两种都有，或者有单独的回车。 */
        MIXED("mixed", "混着");

        val text: String get() = if (this == CRLF) "\r\n" else "\n"
    }

    class Failure(val reason: Reason) : Exception(reason.name) {
        enum class Reason {
            /** 二进制文件。 */
            BINARY,

            /** 认不出是什么编码，猜错会写坏，只能只读。 */
            UNKNOWN_ENCODING,

            /** 有的字写不进这种编码，要改存成 UTF-8。 */
            UNENCODABLE,
        }
    }

    /** 带 BOM 的按 BOM 来；没有 BOM 又不是 UTF-8 的，只有确实像中文的 GB18030 才认，其余不猜。 */
    fun decode(data: ByteArray): DecodedText {
        if (data.startsWith(listOf(0xFF, 0xFE, 0, 0))) throw Failure(Failure.Reason.UNKNOWN_ENCODING)
        val marked = listOf(Encoding.UTF8_BOM, Encoding.UTF16_LE, Encoding.UTF16_BE).firstOrNull { data.startsWith(it.mark) }
        if (marked != null) {
            val text = strictly(data.copyOfRange(marked.mark.size, data.size), marked.charset)
            // 落单的代理项存不进文件，空字符多半说明根本不是文字，都整篇拒绝。
            return decoded(text?.takeIf { marked == Encoding.UTF8_BOM || END !in it }, marked)
        }
        if (isBinary(data)) throw Failure(Failure.Reason.BINARY)
        strictly(data, Charsets.UTF_8)?.let { return decoded(it, Encoding.UTF8) }
        val isLikely = data.startsWith(listOf(0x84, 0x31, 0x95, 0x33)) || Census(data).isChinese
        val text = if (isLikely) strictly(data, Encoding.GB18030.charset) else null
        // 有几个字节组合解得开、写回去却是另一种写法，所以必须真的写一遍来比。
        return decoded(text?.takeIf { gb18030(it)?.contentEquals(data) == true }, Encoding.GB18030)
    }

    private fun decoded(text: String?, encoding: Encoding): DecodedText {
        if (text == null) throw Failure(Failure.Reason.UNKNOWN_ENCODING)
        return DecodedText(text, encoding, newline(text))
    }

    /** 换行符原样写出，不做转换。 */
    fun encode(text: String, encoding: Encoding): ByteArray {
        val mark = ByteArray(encoding.mark.size) { encoding.mark[it].toByte() }
        // 落单的半个字存不进任何文件，标准库会写成问号，写成 U+FFFD 才看得出来。
        val whole = if (encoding == Encoding.GB18030 || text.none { it.isSurrogate() }) text else repaired(text)
        if (encoding != Encoding.GB18030) return mark + whole.toByteArray(encoding.charset)
        return gb18030(text)?.takeIf { strictly(it, encoding.charset) == text } ?: throw Failure(Failure.Reason.UNENCODABLE)
    }

    private fun repaired(text: String): String {
        val units = Units(text)
        val out = StringBuilder(text.length)
        var at = 0
        while (at < units.count) {
            val code = units.codeAt(at)
            out.appendCodePoint(code)
            at += width(code)
        }
        return out.toString()
    }

    private fun gb18030(text: String): ByteArray? = try {
        val bytes = Encoding.GB18030.charset.newEncoder().encode(java.nio.CharBuffer.wrap(text))
        ByteArray(bytes.remaining()).also { bytes.get(it) }
    } catch (_: CharacterCodingException) {
        null
    }

    /** 有一个字节不合规矩就是空的。 */
    internal fun strictly(bytes: ByteArray, charset: Charset): String? {
        if (charset != Charsets.UTF_8) return slowly(bytes, charset)
        // 不合规矩的字节都会变成 U+FFFD。一个也没有就是对的，不用再细看一遍。
        return String(bytes, charset).takeIf { Units.BROKEN.toChar() !in it } ?: slowly(bytes, charset)
    }

    private fun slowly(bytes: ByteArray, charset: Charset): String? = try {
        charset.newDecoder().onMalformedInput(CodingErrorAction.REPORT).onUnmappableCharacter(CodingErrorAction.REPORT)
            .decode(ByteBuffer.wrap(bytes)).toString()
    } catch (_: CharacterCodingException) {
        null
    }

    /** 看起来是不是二进制文件。带 UTF-16 BOM 的文本不算。 */
    fun isBinary(data: ByteArray): Boolean {
        if (data.startsWith(Encoding.UTF16_LE.mark) || data.startsWith(Encoding.UTF16_BE.mark)) return false
        // 和 Git 一样，只在前面找空字节。
        return (0 until minOf(data.size, 8000)).any { data[it].toInt() == 0 } || heads.any { data.startsWith(it) }
    }

    private fun ByteArray.startsWith(head: List<Int>): Boolean = size >= head.size && head.indices.all { this[it] == head[it].toByte() }

    /**
     * 开头几个字节就能认出来的常见二进制文件，补上可能不含空字节的。`GIF89a` 这种全是字母的不放进来：
     * 它们的文件头里总有空字节，而笔记可能正好以这几个字开头。
     */
    private val heads: List<List<Int>> =
        listOf("%PDF-", "PK\u0003\u0004", "Rar!\u001A\u0007", "BZh91AY&SY").map { head -> head.map { it.code } } + listOf(
            listOf(0x1F, 0x8B), listOf(0xFF, 0xD8, 0xFF), listOf(0x89, 0x50, 0x4E, 0x47), listOf(0x37, 0x7A, 0xBC, 0xAF),
            listOf(0xD0, 0xCF, 0x11, 0xE0),
        )

    /** 一处换行都没有时按 LF 算。 */
    internal fun newline(text: String): Newline {
        var hasPair = false
        var hasFeed = false
        var hasReturn = false
        var at = 0
        while (at < text.length) {
            val unit = text[at++]
            if (unit == '\n') hasFeed = true
            if (unit != '\r') continue
            if (at < text.length && text[at] == '\n') {
                hasPair = true
                at++
            } else {
                hasReturn = true
            }
        }
        return if (!hasPair && !hasReturn) Newline.LF else if (hasFeed || hasReturn) Newline.MIXED else Newline.CRLF
    }
}

/**
 * 解得开不等于就是 GB18030：西欧、韩文、日文、繁体旧编码的字节多半也解得开，只是变成一堆生僻字。
 * 这里按 GB2312 的分区数一数，像中文才认。
 */
private class Census(bytes: ByteArray) {
    private var total = 0
    private var symbols = 0
    private var common = 0
    private var rare = 0
    private var late = 0
    private var isBroken = false

    init {
        var at = 0
        while (at < bytes.size) {
            val lead = bytes[at].toInt() and 0xFF
            if (lead < 0x80) {
                // 有控制字符的不是文字。
                if (lead < 0x20 && lead != 9 && lead != 10 && lead != 12 && lead != 13) isBroken = true
                at++
                continue
            }
            if (at + 1 >= bytes.size) {
                isBroken = true
                break
            }
            val trail = bytes[at + 1].toInt() and 0xFF
            if (trail in 0x30..0x39) {
                at += 4
                continue
            }
            at += 2
            total++
            if (trail >= 0xA1) count(lead)
        }
    }

    private fun count(lead: Int) {
        when (lead) {
            in 0xA1..0xA3 -> symbols++
            // 一级汉字：最常用的 3755 个，按拼音排。拼音从 S 往后的单独数，韩文音节的编码全在这之前。
            in 0xB0..0xD7 -> {
                common++
                if (lead >= 0xC9) late++
            }
            in 0xD8..0xF7 -> rare++
        }
    }

    val isChinese: Boolean
        get() {
            val words = common + rare
            return !isBroken && words > 0 && (words + symbols) * 10 >= total * 9 && common * 10 >= words * 7 &&
                (words < 20 || late * 10 >= words)
        }
}
