package com.welape.markio.library

import com.welape.markio.text.Graphemes
import com.welape.markio.text.TextCodec
import com.welape.markio.text.TextCodec.Encoding
import com.welape.markio.text.TextCodec.Newline
import com.welape.markio.text.evenLines
import com.welape.markio.text.forEachCode

/** 一个文件是什么编码、怎么换行。 */
data class Coding(val encoding: Encoding = Encoding.UTF8, val newline: Newline = Newline.LF) {
    /** 全篇的换行都换成这一种。“混着”的原样不动。 */
    fun unify(text: String): String = when (newline) {
        Newline.MIXED -> text
        Newline.LF -> text.evenLines()
        Newline.CRLF -> text.evenLines().replace("\n", "\r\n")
    }

    /** 存成字节。有字存不下就说清楚是哪一个，不换成问号，也不悄悄换编码。 */
    internal fun data(text: String): ByteArray {
        val whole = unify(text)
        return try {
            TextCodec.encode(whole, encoding)
        } catch (error: TextCodec.Failure) {
            throw Trouble(Trouble.Code.Unencodable, "${misfit(whole) ?: "有的字"}存不进 ${encoding.title}，改存成 UTF-8 就行", error)
        }
    }

    /** 头一个存不下的字：`第 3 行的“☃”`。 */
    private fun misfit(text: String): String? {
        val known = HashSet<Int>()
        var line = 1
        var at = 0
        while (at < text.length) {
            val end = Graphemes.next(text, at)
            val letter = text.substring(at, end)
            if (letter[0] == '\n' || letter[0] == '\r') line++
            letter.forEachCode { code -> if (code >= 128 && known.add(code) && !fits(String(Character.toChars(code)))) return "第 $line 行的“$letter”" }
            at = end
        }
        return null
    }

    private fun fits(text: String): Boolean = try {
        TextCodec.encode(text, encoding)
        true
    } catch (_: TextCodec.Failure) {
        false
    }

    /** 读出来的文字，和它原来是怎么写的。 */
    internal class Read(val text: String, val coding: Coding)

    internal companion object {
        /** 自己认是什么编码。 */
        fun read(data: ByteArray, path: String): Read = try {
            TextCodec.decode(data).let { Read(it.text, Coding(it.encoding, it.newline)) }
        } catch (error: TextCodec.Failure) {
            val why = if (error.reason == TextCodec.Failure.Reason.BINARY) "不是文字文件" else "认不出是什么编码，硬打开会写坏"
            throw Trouble(Trouble.Code.Unreadable, "“${Paths.name(path)}”$why", error)
        }

        /** 照 `encoding` 读。读不通的、再存回去就不是原样的，都不硬来。 */
        fun readAs(encoding: Encoding, data: ByteArray, path: String): Read {
            decoded(data)?.let { if (it.encoding == encoding) return Read(it.text, Coding(encoding, it.newline)) }
            // 开头的标记可有可无，别的都要一字不差。
            val mark = TextCodec.encode("", if (encoding == Encoding.UTF8) Encoding.UTF8_BOM else encoding)
            val hasMark = data.size >= mark.size && mark.indices.all { data[it] == mark[it] }
            val body = if (hasMark) data.copyOfRange(mark.size, data.size) else data
            val text = TextCodec.strictly(body, encoding.charset)
            val back = try {
                text?.let { TextCodec.encode(it, encoding) }
            } catch (_: TextCodec.Failure) {
                null
            }
            val lead = if (encoding == Encoding.UTF8) 0 else mark.size
            if (text == null || back == null || !back.copyOfRange(lead, back.size).contentEquals(body)) {
                throw Trouble(Trouble.Code.Unreadable, "“${Paths.name(path)}”照 ${encoding.title} 读不通")
            }
            return Read(text, Coding(encoding, TextCodec.newline(text)))
        }

        /** 以前指定过照 `hint` 读的先照它，读不通了再自己认。 */
        fun readHinted(hint: Encoding?, data: ByteArray, path: String): Read {
            if (hint != null) {
                try {
                    return readAs(hint, data, path)
                } catch (_: Trouble) {
                    // 别处换过编码了。
                }
            }
            return read(data, path)
        }
    }
}
