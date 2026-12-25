package com.welape.markio.library

import java.time.Instant
import java.time.OffsetDateTime
import java.time.format.DateTimeParseException

/** 列目录的一页。 */
internal class S3Page private constructor(
    val items: List<Item>,
    val prefixes: List<String>,
    private val fields: Map<String, String>,
) {
    data class Item(val key: String = "", val tag: String? = null, val size: Long = -1, val modified: Instant? = null)

    val next: String? get() = if (fields["IsTruncated"] == "true") fields["NextContinuationToken"] else null

    /** 问的就是这个桶、这个位置，而且一条不少。 */
    fun isWhole(bucket: String, prefix: String): Boolean {
        val there = fields["Prefix"].orEmpty().let { if (fields["EncodingType"] == "url") plain(it) else it }
        if ((fields["Name"] ?: bucket) != bucket || there != prefix || items.any { it.key.isEmpty() || it.size < 0 }) return false
        val count = fields["KeyCount"]?.toIntOrNull()
        if (count != null && count != items.size + prefixes.size) return false
        return when (fields["IsTruncated"]) {
            "true" -> !fields["NextContinuationToken"].isNullOrEmpty()
            "false" -> true
            else -> false
        }
    }

    private class Reader : XmlReading() {
        var isAnswer = false
        val items = ArrayList<Item>()
        val prefixes = ArrayList<String>()
        val fields = HashMap<String, String>()
        private var item = Item()
        private var commonPrefix = ""

        /** 照着做的那些，名字空间各写各的。 */
        override fun shown(space: String, name: String) = name

        override fun begin(space: String, name: String) {
            if (path.isEmpty()) isAnswer = name == "ListBucketResult"
            if (name == "Contents") item = Item()
            if (name == "CommonPrefixes") commonPrefix = ""
        }

        override fun end(name: String, parent: String?, text: String) {
            when (parent) {
                "Contents" -> when (name) {
                    "Key" -> item = item.copy(key = text)
                    "ETag" -> item = item.copy(tag = text)
                    "Size" -> item = item.copy(size = text.toLongOrNull() ?: -1)
                    "LastModified" -> item = item.copy(modified = date(text))
                }
                "CommonPrefixes" -> if (name == "Prefix") commonPrefix = text
                "ListBucketResult" -> when (name) {
                    "Contents" -> items.add(item)
                    "CommonPrefixes" -> prefixes.add(commonPrefix)
                    else -> fields[name] = text
                }
            }
        }

        private fun date(text: String): Instant? = try {
            OffsetDateTime.parse(text).toInstant()
        } catch (_: DateTimeParseException) {
            null
        }
    }

    companion object {
        fun read(body: ByteArray): S3Page? {
            val reader = Reader()
            if (!reader.read(body) || !reader.isAnswer) return null
            val isEncoded = reader.fields["EncodingType"] == "url"
            val items = if (isEncoded) reader.items.map { it.copy(key = plain(it.key)) } else reader.items
            val prefixes = if (isEncoded) reader.prefixes.map(::plain) else reader.prefixes
            return S3Page(items, prefixes, reader.fields)
        }

        /** 这里的编码把空格写成加号。 */
        private fun plain(text: String): String = text.replace('+', ' ').let { decodedPlace(it) ?: it }
    }
}
