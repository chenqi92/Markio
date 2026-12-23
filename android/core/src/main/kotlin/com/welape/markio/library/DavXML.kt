package com.welape.markio.library

import java.io.ByteArrayInputStream
import java.io.IOException
import java.io.StringReader
import javax.xml.parsers.SAXParserFactory
import org.xml.sax.Attributes
import org.xml.sax.InputSource
import org.xml.sax.SAXException
import org.xml.sax.helpers.DefaultHandler

/** PROPFIND 的回应。 */
internal object DavXML {
    data class Entry(
        val href: String = "",
        val isFolder: Boolean = false,
        val size: Long? = null,
        val tag: String? = null,
        val modified: String? = null,
        /** 对面单独给这一条的状态，没说就是正常。 */
        val status: Int = 200,
    )

    val ask = ("<?xml version=\"1.0\" encoding=\"utf-8\"?><propfind xmlns=\"DAV:\"><prop><resourcetype/><getcontentlength/><getlastmodified/><getetag/>" +
        "</prop></propfind>").toByteArray()

    /** 只认写完整的 multistatus。登录页、断在半路的、空的都是读不懂。 */
    fun read(body: ByteArray): List<Entry>? {
        val reader = Reader()
        return reader.entries.takeIf { reader.read(body) && reader.isAnswer && it.isNotEmpty() }
    }

    private class Reader : XmlReading() {
        var isAnswer = false
        val entries = ArrayList<Entry>()
        private var entry = Entry()

        /** 一组属性先收着，等看到这一组的状态是 200 才算数。 */
        private var props = Entry()

        override fun begin(space: String, name: String) {
            if (path.isEmpty()) isAnswer = name == "multistatus" && space == "DAV:"
            when (if (space == "DAV:") name else return) {
                "response" -> entry = Entry()
                "propstat" -> props = Entry()
                "collection" -> if (path.lastOrNull() == "resourcetype") props = props.copy(isFolder = true)
            }
        }

        override fun end(name: String, parent: String?, text: String) {
            val value = text.trim()
            when (parent) {
                "response" -> when (name) {
                    "href" -> entry = entry.copy(href = value)
                    "status" -> entry = entry.copy(status = code(value))
                }
                "propstat" -> if (name == "status") props = props.copy(status = code(value))
                "prop" -> when (name) {
                    "getcontentlength" -> props = props.copy(size = value.toLongOrNull())
                    "getetag" -> props = props.copy(tag = value.ifEmpty { null })
                    "getlastmodified" -> props = props.copy(modified = value.ifEmpty { null })
                }
            }
            when (name) {
                "propstat" -> if (props.status in 200..299) {
                    entry = entry.copy(
                        isFolder = entry.isFolder || props.isFolder, size = entry.size ?: props.size, tag = entry.tag ?: props.tag,
                        modified = entry.modified ?: props.modified,
                    )
                }
                "response" -> entries.add(entry)
            }
        }

        private fun code(line: String): Int = line.split(' ').firstNotNullOfOrNull { it.toIntOrNull() } ?: 0
    }
}

/** 一层一层读 XML。不是这个名字空间里的，名字换成问号。 */
internal abstract class XmlReading : DefaultHandler() {
    /** 外面的几层，不含正开始、正结束的这一个。 */
    protected val path = ArrayList<String>()
    private val text = StringBuilder()

    abstract fun begin(space: String, name: String)
    abstract fun end(name: String, parent: String?, text: String)

    /** 读不通、没有收尾就是假。 */
    fun read(body: ByteArray): Boolean = try {
        val reader = SAXParserFactory.newInstance().apply { isNamespaceAware = true }.newSAXParser().xmlReader
        reader.contentHandler = this
        reader.errorHandler = this
        reader.entityResolver = this
        reader.parse(InputSource(ByteArrayInputStream(body)))
        path.isEmpty()
    } catch (_: SAXException) {
        false
    } catch (_: IOException) {
        false
    }

    /** 回应里指到外面去的一律当成空的，不去取。 */
    override fun resolveEntity(publicId: String?, systemId: String?) = InputSource(StringReader(""))

    override fun startElement(uri: String, localName: String, qName: String, attributes: Attributes) {
        begin(uri, localName)
        path.add(shown(uri, localName))
        text.setLength(0)
    }

    /** 名字要不要算数。 */
    open fun shown(space: String, name: String): String = if (space == "DAV:") name else "?"

    override fun characters(letters: CharArray, start: Int, length: Int) {
        text.append(letters, start, length)
    }

    override fun endElement(uri: String, localName: String, qName: String) {
        val name = path.removeAt(path.lastIndex)
        end(name, path.lastOrNull(), text.toString())
        text.setLength(0)
    }
}
