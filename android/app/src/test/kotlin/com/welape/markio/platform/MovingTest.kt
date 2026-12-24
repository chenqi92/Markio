package com.welape.markio.platform

import java.io.File
import javax.xml.parsers.DocumentBuilderFactory
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertTrue
import org.w3c.dom.Element

/** 对话、换算好的数、答应过的地址、密钥只在这台设备上：不进云备份，换新手机也不跟着搬。 */
class MovingTest {
    private val main = File("src/main")
    private fun read(file: File): Element = DocumentBuilderFactory.newInstance().newDocumentBuilder().parse(file).documentElement
    private fun Element.all(name: String) = getElementsByTagName(name).let { all -> List(all.length) { all.item(it) as Element } }

    @Test fun keepsWhatWasSaidOnThisDevice() {
        val rules = read(File(main, "AndroidManifest.xml")).all("application").single().getAttribute("android:dataExtractionRules")
        assertTrue(rules.startsWith("@xml/"), "没有写哪些不搬：$rules")
        val root = read(File(main, "res/xml/${rules.removePrefix("@xml/")}.xml"))
        assertEquals("data-extraction-rules", root.tagName)
        for (way in listOf("cloud-backup", "device-transfer")) {
            val one = root.all(way).single()
            assertEquals(emptyList(), one.all("include"), "写了只搬哪些，别的就都不搬了")
            val left = one.all("exclude").map { it.getAttribute("domain") to it.getAttribute("path") }.toSet()
            for (path in listOf("home/chats", "home/vectors.db", "home/vectors.db-wal", "home/vectors.db-shm", "home/ai.json")) assertTrue("file" to path in left, "$way 里少了 $path")
            assertTrue("sharedpref" to "secrets.xml" in left, "$way 里少了密钥")
        }
    }
}
