package com.welape.markio.library

import java.io.File
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue

class Node3CoreTest : Bench() {
    @Test
    fun 图片头部就能读出各种格式宽高() {
        // PNG 640x480
        val png = byteArrayOf(
            0x89.toByte(), 'P'.code.toByte(), 'N'.code.toByte(), 'G'.code.toByte(), 0x0D, 0x0A, 0x1A, 0x0A,
            0x00, 0x00, 0x00, 0x0D,
            'I'.code.toByte(), 'H'.code.toByte(), 'D'.code.toByte(), 'R'.code.toByte(),
            0x00, 0x00, 0x02, 0x80.toByte(),
            0x00, 0x00, 0x01, 0xE0.toByte(),
            0x08, 0x06, 0x00, 0x00, 0x00,
        )
        assertEquals(640 to 480, ImageSize.of(png))

        // GIF89a 320x200
        val gif = "GIF89a".encodeToByteArray() + byteArrayOf(0x40, 0x01, 0xC8.toByte(), 0x00)
        assertEquals(320 to 200, ImageSize.of(gif))

        // BMP 800x(-600)
        val bmp = byteArrayOf('B'.code.toByte(), 'M'.code.toByte()) +
            ByteArray(16) +
            byteArrayOf(0x20, 0x03, 0x00, 0x00, 0xA8.toByte(), 0xFD.toByte(), 0xFF.toByte(), 0xFF.toByte())
        assertEquals(800 to 600, ImageSize.of(bmp))

        // WebP VP8X 1024x768
        val webp = "RIFF".encodeToByteArray() +
            byteArrayOf(0x24, 0x00, 0x00, 0x00) +
            "WEBP".encodeToByteArray() +
            "VP8X".encodeToByteArray() +
            byteArrayOf(0x0A, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00) +
            byteArrayOf(0xFF.toByte(), 0x03, 0x00, 0xFF.toByte(), 0x02, 0x00)
        assertEquals(1024 to 768, ImageSize.of(webp))

        // JPEG 1000x500 + EXIF Orientation 6 -> 500x1000
        val exif = "Exif\u0000\u0000".encodeToByteArray() + byteArrayOf(
            0x4D, 0x4D, 0x00, 0x2A, 0x00, 0x00, 0x00, 0x08,
            0x00, 0x01,
            0x01, 0x12, 0x00, 0x03, 0x00, 0x00, 0x00, 0x01, 0x00, 0x06, 0x00, 0x00,
            0x00, 0x00, 0x00, 0x00,
        )
        val app1Len = exif.size + 2
        val jpg = byteArrayOf(0xFF.toByte(), 0xD8.toByte(), 0xFF.toByte(), 0xE1.toByte(), (app1Len ushr 8).toByte(), (app1Len and 0xFF).toByte()) +
            exif +
            byteArrayOf(0xFF.toByte(), 0xC0.toByte(), 0x00, 0x0B, 0x08, 0x01, 0xF4.toByte(), 0x03, 0xE8.toByte(), 0x01, 0x01, 0x11, 0x00)
        assertEquals(500 to 1000, ImageSize.of(jpg))

        // SVG viewBox
        val svg = """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 420 280"><rect/></svg>""".encodeToByteArray()
        assertEquals(420 to 280, ImageSize.of(svg))

        assertNull(ImageSize.of(byteArrayOf(1, 2, 3)))
    }

    @Test
    fun 搜索跳转精确定位到命中的词而不标整段() = test {
        val para = "第一句铺垫写得很长很长。中间说到中文检索的细节与索引方式。最后一句收尾也很长。"
        val text = "# 检索说明\n\n$para\n\n- 买**茶叶**一斤带回家慢慢泡\n"
        val desk = desk("甲.md" to text)

        val hit1 = desk.library.search("中文检索").first()
        val jump1 = assertNotNull(hit1.jumpRange)
        assertEquals("中文检索", text.substring(jump1.start, jump1.end))
        assertTrue(assertNotNull(hit1.range).length > jump1.length)

        val hit2 = desk.library.search("茶叶一").first()
        val jump2 = assertNotNull(hit2.jumpRange)
        assertEquals("茶叶**一", text.substring(jump2.start, jump2.end))
    }

    @Test
    fun 全部主题与全部封面画法对比度均不低于四点五() {
        val repoRoot = generateSequence(File(System.getProperty("user.dir") ?: ".").canonicalFile) { it.parentFile }
            .firstOrNull { File(it, "design/covers.json").isFile }
        val root = assertNotNull(repoRoot, "找不到仓库根目录 design/covers.json")

        @Suppress("UNCHECKED_CAST")
        val coversObj = Json.read(File(root, "design/covers.json").readText()) as Map<String, Any?>
        @Suppress("UNCHECKED_CAST")
        val stylesMap = coversObj["styles"] as Map<String, List<List<Map<String, Any?>>>>
        assertTrue(stylesMap.isNotEmpty())

        val themeFiles = File(root, "design/themes").listFiles { f -> f.extension == "json" }.orEmpty().sortedBy { it.name }
        assertTrue(themeFiles.isNotEmpty())

        for (themeFile in themeFiles) {
            @Suppress("UNCHECKED_CAST")
            val theme = Json.read(themeFile.readText()) as Map<String, Any?>
            val themeId = theme["id"] as String
            @Suppress("UNCHECKED_CAST")
            val coversLight = (theme["covers"] as List<*>).map { it.toString() }
            @Suppress("UNCHECKED_CAST")
            val coversDark = (theme["coversDark"] as List<*>).map { it.toString() }
            @Suppress("UNCHECKED_CAST")
            val light = theme["light"] as Map<String, Any?>
            @Suppress("UNCHECKED_CAST")
            val dark = theme["dark"] as Map<String, Any?>

            for ((styleName, variants) in stylesMap) {
                val spot = CoverContrast.titleSpot(styleName)
                for (isDark in listOf(false, true)) {
                    val palette = if (isDark) dark else light
                    val coverColors = if (isDark) coversDark else coversLight
                    val paper = CoverContrast.RGB.fromHex(palette["coverPaper"]?.toString())
                    val ink = CoverContrast.RGB.fromHex(palette["coverInk"]?.toString())
                    val lamp = CoverContrast.RGB.fromHex(palette["lamp"]?.toString())
                    val page = CoverContrast.RGB.fromHex(palette["page"]?.toString())

                    for (index in 0 until 12) {
                        val variant = variants[index % variants.size]
                        val specs = variant.map { m ->
                            CoverContrast.MarkSpec(
                                d = m["d"].toString(),
                                fill = m["fill"]?.toString(),
                                fillAlpha = (m["fillAlpha"] as? Number)?.toDouble() ?: 1.0,
                                evenOdd = (m["evenOdd"] as? Boolean) ?: false,
                                clip = m["clip"]?.toString(),
                            )
                        }
                        val c = CoverContrast.RGB.fromHex(coverColors[index % coverColors.size])
                        val bg = CoverContrast.ground(specs, spot.x, spot.y, c, paper, ink, lamp, page)
                        val fg = CoverContrast.readable(
                            ground = bg,
                            preferred = if (spot.prefersPaper) paper else ink,
                            fallback = if (spot.prefersPaper) ink else paper,
                        )
                        val ratio = fg.contrast(bg)
                        assertTrue(
                            ratio >= 4.5 - 1e-6,
                            "封皮对比度不足 4.5：theme=$themeId style=$styleName dark=$isDark idx=$index ratio=$ratio",
                        )
                    }
                }
            }
        }
    }

    @Test
    fun 安卓应用所有动画与平滑滚动均经过唯一门禁Motion() {
        val repoRoot = generateSequence(File(System.getProperty("user.dir") ?: ".").canonicalFile) { it.parentFile }
            .firstOrNull { File(it, "android/app/src/main/kotlin").isDirectory }
        val appDir = File(assertNotNull(repoRoot), "android/app/src/main/kotlin")
        val forbidden = Regex(
            """\b(smoothScrollTo|smoothScrollBy|animateScrollToItem|animateDpAsState|slideInVertically|slideOutVertically|slideInHorizontally|slideOutHorizontally|expandHorizontally|shrinkHorizontally|tween|spring)\s*\("""
        )
        val violations = ArrayList<String>()
        appDir.walkTopDown().filter { it.isFile && it.extension == "kt" }.forEach { file ->
            if (file.name == "Motion.kt") return@forEach
            file.readLines().forEachIndexed { idx, raw ->
                val line = raw.trim()
                if (line.startsWith("//") || line.startsWith("*") || line.startsWith("/*") || line.startsWith("import ")) return@forEachIndexed
                if (forbidden.containsMatchIn(line)) {
                    violations += "${file.name}:${idx + 1}: $line"
                }
            }
        }
        assertTrue(violations.isEmpty(), "绕过 Motion 门禁的动画调用：$violations")
    }
}
