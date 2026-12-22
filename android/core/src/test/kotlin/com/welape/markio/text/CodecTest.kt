package com.welape.markio.text

import com.welape.markio.text.TextCodec.Encoding
import com.welape.markio.text.TextCodec.Newline
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertFailsWith
import kotlin.test.assertFalse
import kotlin.test.assertTrue

class CodecTest {
    private fun bytes(vararg units: Int) = ByteArray(units.size) { units[it].toByte() }

    private fun isRefused(data: ByteArray): Boolean = try {
        TextCodec.decode(data)
        false
    } catch (_: TextCodec.Failure) {
        true
    }

    private fun roundTrip(data: ByteArray): DecodedText = TextCodec.decode(data).also {
        assertEquals(data.toList(), TextCodec.encode(it.text, it.encoding).toList(), "写回去要逐字节相同")
    }

    @Test fun 二进制文件认得出来() {
        val heads = listOf(
            "%PDF-1.7\nhello", "PK\u0003\u0004\u0014\u0000", "text with \u0000 inside", "GIF89a\u0001\u0000\u0001\u0000", "RIFF$\b\u0000\u0000WAVEfmt ",
        )
        for (head in heads) {
            val failure = assertFailsWith<TextCodec.Failure> { TextCodec.decode(head.toByteArray()) }
            assertEquals(TextCodec.Failure.Reason.BINARY, failure.reason)
        }
        for (note in listOf("GIF89a 是一种图片格式", "RIFF 文件的结构", "BZh 是 bzip2 的开头", "Rar! 开头的是压缩包")) {
            assertEquals(note, roundTrip(note.toByteArray()).text, "只是提到这些字，不是那种文件")
        }
        assertTrue(TextCodec.isBinary(bytes(0x7F, 0x45, 0x4C, 0x46, 0)))
        assertFalse(TextCodec.isBinary("茶".toByteArray()))
        assertFalse(TextCodec.isBinary(bytes(0xFF, 0xFE, 0x41, 0)))
    }

    @Test fun 坏掉的编码不硬读() {
        assertTrue(isRefused(bytes(0xEF, 0xBB, 0xBF, 0xE8, 0x8C)), "截断的 UTF-8")
        assertTrue(isRefused("茶经之源".toByteArray().copyOf(10)))
        assertTrue(isRefused(bytes(0xFF, 0xFE, 0x41)), "奇数长度的 UTF-16")
        assertTrue(isRefused(bytes(0xFF, 0xFE, 0x00, 0xD8)), "落单的代理项")
        assertTrue(isRefused(bytes(0xFF, 0xFE, 0, 0, 0x41, 0, 0, 0)), "UTF-32")
    }

    @Test fun 别的旧编码不当成中文() {
        val others = listOf(
            "西欧" to bytes(0xE9, 0x74, 0xE9, 0x20, 0xE0, 0x20, 0x6C, 0x61),
            "西欧" to bytes(0x63, 0x6F, 0x72, 0x61, 0xE7, 0xE3, 0x6F, 0x20, 0x65),
            "Big5" to bytes(0xA4, 0xA4, 0xB0, 0xEA, 0xA4, 0x48, 0xAA, 0xBA, 0xAF, 0xF9),
            "Big5" to bytes(0xA7, 0xDA, 0xAD, 0xCC, 0xA6, 0x62, 0xB3, 0x6F, 0xB8, 0xCC),
            "Shift_JIS" to bytes(0x82, 0xA8, 0x92, 0x83, 0x82, 0xCC, 0x8D, 0xEC, 0x82, 0xE8, 0x95, 0xFB),
            "EUC-JP" to bytes(0xA4, 0xAA, 0xC3, 0xE3, 0xA4, 0xCE, 0xBA, 0xEE, 0xA4, 0xEA, 0xCA, 0xFD),
            "KOI8-R" to bytes(0xD0, 0xD2, 0xC9, 0xD7, 0xC5, 0xD4, 0x2C, 0x20, 0xCD, 0xC9, 0xD2),
        )
        for ((name, data) in others) assertTrue(isRefused(data), name)
    }

    @Test fun 能解开但写不回原样的字节只读() {
        assertTrue(isRefused(bytes(0xB2, 0xE8, 0x80)), "单字节 0x80 在旧 GBK 里是欧元，写回去会变成别的字节")
        assertTrue(isRefused(bytes(0xB2, 0xE8, 0xBE)), "末尾半个字")
    }

    @Test fun 改过以后写进去再读出来还是它() {
        val text = "今天喝茶，明天写字。新加的字：𠮷🍵\r\n"
        for (encoding in Encoding.entries) {
            assertEquals(DecodedText(text, encoding, Newline.CRLF), TextCodec.decode(TextCodec.encode(text, encoding)))
        }
        assertEquals(Encoding.GB18030, roundTrip(bytes(0x84, 0x31, 0x95, 0x33, 0xB2, 0xE8)).encoding, "带 BOM 的 GB18030")
    }

    /** 各家系统的对照表不完全一样，所以只要求不悄悄变。 */
    @Test fun 写不进去的字要报错() {
        for (code in 0x80..0xFFFF) {
            if (code in 0xD800..0xDFFF) continue
            val letter = code.toChar().toString()
            val data = try {
                TextCodec.encode(letter, Encoding.GB18030)
            } catch (_: TextCodec.Failure) {
                continue
            }
            assertEquals(letter, String(data, charset("GB18030")))
        }
        assertFailsWith<TextCodec.Failure> { TextCodec.encode("茶\uD83C", Encoding.GB18030) }
    }

    @Test fun 落单的半个字写成替换符() {
        for (encoding in listOf(Encoding.UTF8, Encoding.UTF8_BOM, Encoding.UTF16_LE, Encoding.UTF16_BE)) {
            assertEquals("茶\uFFFD🍵", TextCodec.decode(TextCodec.encode("茶\uD83C🍵", encoding)).text)
        }
    }

    @Test fun 换行() {
        val cases = listOf(
            "" to Newline.LF, "a" to Newline.LF, "a\n" to Newline.LF, "a\r\nb\r\n" to Newline.CRLF, "a\rb" to Newline.MIXED, "a\r\nb\n" to Newline.MIXED,
            "\r\r\n" to Newline.MIXED,
        )
        for ((text, want) in cases) assertEquals(want, TextCodec.decode(text.toByteArray()).newline, text.quoted())
    }
}
