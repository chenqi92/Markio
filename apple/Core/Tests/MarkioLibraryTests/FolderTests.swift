import Foundation
@testable import MarkioLibrary
import Testing

@Suite("文件夹") struct FolderTests {
    let disk = Scratch()
    var folder: Folder { Folder(disk.url) }

    private func version(_ text: String) -> String { Folder.version(Data(text.utf8)) }

    @Test func 跳过点开头的和软链接() throws {
        let outside = Scratch()
        try outside.put("别处的", "外面.md")
        for path in ["茶.md", "读书/水经注.md", ".藏着.md", ".git/config", "读书/.DS_Store", "名字 & # % 空格.md"] { try disk.put("x", path) }
        try FileManager.default.createSymbolicLink(at: disk.file("链接"), withDestinationURL: outside.url)
        try FileManager.default.createSymbolicLink(at: disk.file("链接.md"), withDestinationURL: outside.file("外面.md"))
        #expect(try Set(folder.list().items.map(\.path)) == ["茶.md", "读书/水经注.md", "名字 & # % 空格.md"])
        #expect(throws: Trouble.self) { try folder.read("链接/外面.md") }
        #expect(throws: Trouble.self) { try folder.write(Data("改".utf8), to: "链接/外面.md", expect: .version(version("别处的"))) }
        #expect(outside.text("外面.md") == "别处的")
    }

    @Test func 没下载的也看得见() throws {
        try disk.put("", "读书/.水经注.md.icloud")
        let item = try #require(folder.list().items.first)
        #expect(item.path == "读书/水经注.md" && item.isAway)
    }

    @Test func 写之前核对内容不看时间() throws {
        try folder.write(Data("一".utf8), to: "深/一点/茶.md", expect: .absent)
        #expect(throws: Folder.Changed.self) { try folder.write(Data("二".utf8), to: "深/一点/茶.md", expect: .absent) }
        let modified = try #require(folder.item("深/一点/茶.md")).modified
        // 别的程序改了内容，又把时间改了回去。
        try disk.put("丨", "深/一点/茶.md")
        try FileManager.default.setAttributes([.modificationDate: modified], ofItemAtPath: disk.file("深/一点/茶.md").path)
        #expect(throws: Folder.Changed.self) { try folder.write(Data("二".utf8), to: "深/一点/茶.md", expect: .version(version("一"))) }
        #expect(disk.text("深/一点/茶.md") == "丨")
        let old = try folder.write(Data("二".utf8), to: "深/一点/茶.md", expect: .version(version("丨")))
        #expect(old == Data("丨".utf8) && disk.text("深/一点/茶.md") == "二")
        #expect(try FileManager.default.contentsOfDirectory(atPath: disk.file("深/一点").path) == ["茶.md"], "没有留下临时文件")
    }

    @Test func 内容变了标记就变() throws {
        try disk.put("一", "茶.md")
        let before = try #require(folder.item("茶.md"))
        try disk.put("丨", "茶.md")
        try FileManager.default.setAttributes([.modificationDate: before.modified], ofItemAtPath: disk.file("茶.md").path)
        #expect(folder.item("茶.md")?.stamp != before.stamp)
    }

    @Test func 名字撞了往后编号() throws {
        #expect(try folder.add(Data("1".utf8), at: "图/a.png") == "图/a.png")
        #expect(try folder.add(Data("2".utf8), at: "图/a.png") == "图/a 2.png")
        #expect(try folder.add(Data("3".utf8), at: "图/a.png") == "图/a 3.png")
        #expect(disk.text("图/a.png") == "1")
    }

    @Test func 挪动不会盖掉别的() throws {
        try disk.put("茶", "茶.md")
        try disk.put("水", "水.md")
        #expect(throws: Folder.Changed.self) { try folder.move("茶.md", to: "水.md") }
        try folder.move("茶.md", to: "喝/茶.md")
        #expect(disk.all() == ["喝/茶.md": "茶", "水.md": "水"])
    }

    @Test func 扔掉的能还原() throws {
        try disk.put("旧的", "读书/茶.md")
        try folder.trash("读书/茶.md", date: Date(timeIntervalSince1970: 1_000))
        try disk.put("新的", "读书/茶.md")
        try folder.trash("读书/茶.md", date: Date(timeIntervalSince1970: 1_000))
        #expect(disk.all().isEmpty)
        #expect(try folder.trashed().map(\.path) == ["读书/茶.md", "读书/茶.md"])
        #expect(try folder.restore("读书/茶.md") == "读书/茶.md")
        #expect(disk.text("读书/茶.md") == "新的", "先还最近扔的")
        #expect(try folder.restore("读书/茶.md") == "读书/茶 2.md")
        #expect(disk.text("读书/茶 2.md") == "旧的")
        #expect(throws: Trouble.self) { try folder.restore("读书/茶.md") }
    }

    @Test func 扔之前内容变了就不扔() throws {
        try disk.put("刚写的", "茶.md")
        #expect(throws: Folder.Changed.self) { try folder.trash("茶.md", version: version("以前的")) }
        #expect(disk.text("茶.md") == "刚写的")
    }

    @Test func 整个文件夹没了要报错不能当成空的() throws {
        #expect(throws: Trouble.self) { try Folder(disk.file("没有这里")).list() }
    }

    @Test(.enabled(if: geteuid() != 0)) func 看不了的子文件夹要说出来() throws {
        try disk.put("x", "锁着/茶.md")
        try FileManager.default.setAttributes([.posixPermissions: 0], ofItemAtPath: disk.file("锁着").path)
        defer { try? FileManager.default.setAttributes([.posixPermissions: 0o755], ofItemAtPath: disk.file("锁着").path) }
        let listing = try folder.list()
        #expect(listing.items.isEmpty && listing.hides("锁着/茶.md") && !listing.hides("锁着的.md"))
    }

    @Test(arguments: ["", "/茶.md", "a//b.md", "../茶.md", "a/../b.md", ".markio/x", "a/.藏.md", "a\u{0}b.md", "茶.md/"])
    func 不正经的路径都不认(path: String) {
        #expect(throws: Trouble.self) { try Paths.check(path) }
    }

    @Test func 名字里不能用的字换掉() {
        #expect(Paths.clean(" ..a/b:c*?\n<d>  e ") == "a b c d e")
        #expect(Paths.clean(String(repeating: "长", count: 300)).utf8.count <= Paths.longest)
        #expect(Paths.stem("读书/v1.0.md") == "v1.0" && Paths.ext("v1.0.md") == "md" && Paths.ext("读书.d/茶") == "")
    }

    @Test func 副本名字认得出设备又不会越来越长() throws {
        let date = try #require(DateComponents(calendar: .current, year: 2026, month: 12, day: 22, hour: 14, minute: 5).date)
        let name = Library.clashName(for: "读书/茶.md", device: "小陈的 Mac: Pro/14（新）", date: date)
        #expect(name == "茶（冲突 小陈的 Mac Pro 14新 2026-12-22 1405）")
        let path = "读书/\(name).md"
        #expect(Library.clashOriginal(of: path) == "读书/茶.md" && Library.clashOriginal(of: "读书/\(name) 2.md") == "读书/茶.md")
        #expect(Library.clashOriginal(of: "附件/账本（冲突 书房 2026-12-22 1405）") == "附件/账本")
        #expect(Library.clashOriginal(of: "读书/茶.md") == nil && Library.clashOriginal(of: "（冲突 x）.md") == nil)
        #expect(Library.clashName(for: path, device: "///", date: date) == "茶（冲突 另一台设备 2026-12-22 1405）")
        // 名字本来就很长的，也放得下。
        let long = Library.clashName(for: String(repeating: "长", count: 80) + ".md", device: String(repeating: "机", count: 40), date: date)
        #expect(long.utf8.count <= Paths.longest && Library.clashOriginal(of: long + ".md") != nil)
    }
}

@Suite("散列") struct DigestTests {
    @Test func 和标准一致() {
        #expect(Digest.hex(Data()) == "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855")
        #expect(Digest.hex(Data("abc".utf8)) == "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad")
        #expect(Digest.hex(Data(String(repeating: "a", count: 119).utf8)) == "31eba51c313a5c08226adf18d4a359cfdfd8d2e816b13f4af952f7ea6584dcfb")
        #expect(Digest.hex(Digest.hmac(Array("key".utf8), "The quick brown fox jumps over the lazy dog"))
            == "f7bc83f430538424b13298e6aa6fb143ef4d59a14946175997479dbc2d1a3cd8")
    }
}
