import Foundation
import Testing
@testable import MarkioLibrary

@Suite struct Node3CoreTests {
    @Test func 图片头部就能读出各种格式宽高() {
        // PNG 640x480
        var png = Data([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A])
        png.append(contentsOf: [0x00, 0x00, 0x00, 0x0D]) // length 13
        png.append(contentsOf: Array("IHDR".utf8))
        png.append(contentsOf: [0x00, 0x00, 0x02, 0x80]) // 640
        png.append(contentsOf: [0x00, 0x00, 0x01, 0xE0]) // 480
        png.append(contentsOf: [0x08, 0x06, 0x00, 0x00, 0x00])
        let pngSize = ImageSize.of(png)
        #expect(pngSize?.0 == 640 && pngSize?.1 == 480)

        // GIF89a 320x200
        var gif = Data("GIF89a".utf8)
        gif.append(contentsOf: [0x40, 0x01, 0xC8, 0x00])
        let gifSize = ImageSize.of(gif)
        #expect(gifSize?.0 == 320 && gifSize?.1 == 200)

        // BMP 800x(-600 top-down)
        var bmp = Data([0x42, 0x4D])
        bmp.append(Data(repeating: 0, count: 16))
        bmp.append(contentsOf: [0x20, 0x03, 0x00, 0x00]) // 800
        bmp.append(contentsOf: [0xA8, 0xFD, 0xFF, 0xFF]) // -600
        let bmpSize = ImageSize.of(bmp)
        #expect(bmpSize?.0 == 800 && bmpSize?.1 == 600)

        // WebP VP8X 1024x768 (stored as width-1, height-1 in 24-bit LE)
        var webp = Data("RIFF".utf8)
        webp.append(contentsOf: [0x24, 0x00, 0x00, 0x00])
        webp.append(contentsOf: Array("WEBP".utf8))
        webp.append(contentsOf: Array("VP8X".utf8))
        webp.append(contentsOf: [0x0A, 0x00, 0x00, 0x00])
        webp.append(contentsOf: [0x00, 0x00, 0x00, 0x00]) // flags + reserved
        webp.append(contentsOf: [0xFF, 0x03, 0x00]) // 1024 - 1 = 0x03FF
        webp.append(contentsOf: [0xFF, 0x02, 0x00]) // 768 - 1 = 0x02FF
        let webpSize = ImageSize.of(webp)
        #expect(webpSize?.0 == 1024 && webpSize?.1 == 768)

        // JPEG 1000x500 + EXIF Orientation 6 -> 500x1000
        var exif = Data("Exif\0\0".utf8)
        exif.append(contentsOf: [0x4D, 0x4D, 0x00, 0x2A, 0x00, 0x00, 0x00, 0x08]) // big-endian TIFF
        exif.append(contentsOf: [0x00, 0x01]) // 1 IFD entry
        exif.append(contentsOf: [0x01, 0x12, 0x00, 0x03, 0x00, 0x00, 0x00, 0x01, 0x00, 0x06, 0x00, 0x00]) // Orientation = 6
        exif.append(contentsOf: [0x00, 0x00, 0x00, 0x00])

        var jpg = Data([0xFF, 0xD8, 0xFF, 0xE1])
        let app1Len = UInt16(exif.count + 2)
        jpg.append(contentsOf: [UInt8(app1Len >> 8), UInt8(app1Len & 0xFF)])
        jpg.append(exif)
        jpg.append(contentsOf: [0xFF, 0xC0, 0x00, 0x0B, 0x08])
        jpg.append(contentsOf: [0x01, 0xF4]) // height 500
        jpg.append(contentsOf: [0x03, 0xE8]) // width 1000
        jpg.append(contentsOf: [0x01, 0x01, 0x11, 0x00])
        let jpgSize = ImageSize.of(jpg)
        #expect(jpgSize?.0 == 500 && jpgSize?.1 == 1000)

        // SVG viewBox
        let svg = Data(#"<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 420 280"><rect/></svg>"#.utf8)
        let svgSize = ImageSize.of(svg)
        #expect(svgSize?.0 == 420 && svgSize?.1 == 280)

        #expect(ImageSize.of(Data([0x01, 0x02, 0x03])) == nil)
    }

    @Test func 搜索跳转精确定位到命中的词而不标整段() async throws {
        let para = "第一句铺垫写得很长很长。中间说到中文检索的细节与索引方式。最后一句收尾也很长。"
        let text = "# 检索说明\n\n\(para)\n\n- 买**茶叶**一斤带回家慢慢泡\n"
        let desk = try await Desk(["甲.md": text])

        let hit1 = try #require(try await desk.library.search("中文检索").first)
        let jump1 = try #require(hit1.jumpRange)
        #expect((text as NSString).substring(with: NSRange(jump1)) == "中文检索")
        // 段落范围仍保留，不被缩成词范围。
        let block1 = try #require(hit1.range)
        #expect(block1.count > jump1.count)

        let hit2 = try #require(try await desk.library.search("茶叶一").first)
        let jump2 = try #require(hit2.jumpRange)
        #expect((text as NSString).substring(with: NSRange(jump2)) == "茶叶**一")
    }

    @Test func 所有界面动画都经过唯一门禁Motion() throws {
        let here = URL(fileURLWithPath: #filePath)
        let appDir = here
            .deletingLastPathComponent()
            .deletingLastPathComponent()
            .deletingLastPathComponent()
            .deletingLastPathComponent()
            .appending(path: "App")
        let enumerator = try #require(FileManager.default.enumerator(at: appDir, includingPropertiesForKeys: nil))
        var violations: [String] = []
        for case let file as URL in enumerator where file.pathExtension == "swift" {
            if file.lastPathComponent == "Motion.swift" { continue }
            let source = try String(contentsOf: file, encoding: .utf8)
            for (idx, rawLine) in source.components(separatedBy: .newlines).enumerated() {
                let line = rawLine.trimmingCharacters(in: .whitespaces)
                if line.hasPrefix("//") || line.hasPrefix("///") { continue }
                let hasRawWithAnim = line.contains("withAnimation")
                let hasRawViewAnim = line.contains(".animation(") && !line.contains("TimelineView(.animation(")
                let hasNSAnim = line.contains("NSAnimationContext")
                let hasUIAnim = line.contains("UIView.animate")
                let hasScrollAnim = line.contains("setContentOffset") && line.contains("animated: true")
                if hasRawWithAnim || hasRawViewAnim || hasNSAnim || hasUIAnim || hasScrollAnim {
                    violations.append("\(file.lastPathComponent):\(idx + 1): \(line)")
                }
            }
        }
        #expect(violations.isEmpty, "绕过 Motion 门禁的动画调用：\(violations)")
    }
}
