package com.welape.markio.text

/** 链接的目标，拆成路径和标题两段。 */
internal data class Target(
    /** 站内的已经解码；站外的保持原样，解码会改变网址的意思。 */
    val path: String,
    val anchor: String?,
    val isExternal: Boolean,
    /** 站外的完整地址。 */
    val url: String,
) {
    companion object {
        /** `url` 是去掉 Markdown 转义以后的完整地址。 */
        fun of(url: String): Target {
            val isExternal = hasScheme(url)
            val hash = if (isMail(url)) -1 else url.indexOf('#')
            val place = if (hash < 0) url else url.substring(0, hash)
            val rest = if (hash < 0) "" else url.substring(hash + 1)
            if (isExternal) return Target(place, rest.ifEmpty { null }, true, url)
            val path = decode(place.substringBefore('?'))
            // `a%3Ab.md` 解码以后像是有协议名，补上 `./` 才不会被当成站外地址。
            return Target(if (hasScheme(path)) "./$path" else path, if (rest.isEmpty()) null else decode(rest), false, url)
        }

        /** 双链里的名字，不解码。 */
        fun named(name: String, anchor: String?): Target =
            Target(name, anchor, scheme(name)?.let { name.startsWith("://", it.length) } ?: false, name)

        /** 解出来不是 UTF-8 就保持原样。 */
        fun decode(text: String): String {
            if ('%' !in text) return text
            val source = text.toByteArray()
            val bytes = ByteArray(source.size)
            var count = 0
            var at = 0
            while (at < source.size) {
                val isEscape = source[at] == PERCENT && at + 2 < source.size && isHex(source[at + 1]) && isHex(source[at + 2])
                bytes[count++] = if (isEscape) (hex(source[at + 1]) shl 4 or hex(source[at + 2])).toByte() else source[at]
                at += if (isEscape) 3 else 1
            }
            return TextCodec.strictly(bytes.copyOf(count), Charsets.UTF_8) ?: text
        }

        private const val PERCENT = '%'.code.toByte()

        private fun isHex(byte: Byte): Boolean = byte.toInt().toChar().isHexDigit

        private fun hex(byte: Byte): Int = Character.digit(byte.toInt(), 16)

        /** 有协议名，或者以 `//` 开头：这样的地址不归链接规则管。 */
        fun hasScheme(url: String): Boolean = url.startsWith("//") || scheme(url) != null

        /** 协议名。只有一个字母的不算，那多半是 Windows 的盘符。 */
        fun scheme(url: String): String? {
            val name = url.substringBefore(':', "")
            if (name.length < 2 || !name[0].isAsciiLetter) return null
            return name.takeIf { it.all { unit -> unit.isAsciiWord || unit == '+' || unit == '-' || unit == '.' } }
        }

        /** 邮箱里的 `#` 是名字的一部分，不是标题。 */
        private fun isMail(url: String): Boolean = scheme(url)?.lowered() == "mailto"

        /** 原文 `from` 到 `to` 里能替换的那一段：站内链接到 `?` 或 `#` 为止，站外链接只去掉 `#` 以后的。 */
        fun place(text: Units, from: Int, to: Int, url: String): Span {
            if (isMail(url)) return Span(from, to)
            val isExternal = hasScheme(url)
            var at = from
            while (at < to) {
                var unit = text[at]
                var width = 1
                // `\#` 和 `&#35;` 解码后就是 `#`，也是路径的结尾。
                if (unit == '\\' && at + 1 < to && text[at + 1].isPunctuation) {
                    unit = text[at + 1]
                    width = 2
                } else if (unit == '&') {
                    Entity.scan(text, at, to)?.let {
                        unit = it.text[0]
                        width = it.length
                    }
                }
                if (unit == '#' || unit == '?' && !isExternal) break
                at += width
            }
            return Span(from, at)
        }
    }
}
