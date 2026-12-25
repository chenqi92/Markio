import Foundation
@testable import MarkioLibrary
import Testing

/// 散列、解压、拼包这一层。真 git 造的样本在 `SyncCaseTests` 里。
@Suite struct PackTests {
    private func summed(_ kind: Sum.Kind, _ data: Data, by step: Int) -> String {
        var sum = Sum(kind)
        for start in stride(from: 0, to: data.count, by: step) { sum.add(Data(data[start..<min(data.count, start + step)])) }
        return Digest.hex(sum.done())
    }

    @Test func 散列和公布的例子一样分几段喂都一样() {
        let million = Data(repeating: UInt8(ascii: "a"), count: 1_000_000), two = Data("abcdbcdecdefdefgefghfghighijhijkijkljklmklmnlmnomnopnopq".utf8)
        for step in [1, 7, 63, 64, 65, 1_000_000] {
            if step > 65 {
                #expect(summed(.sha1, million, by: step) == "34aa973cd4c4daa4f61eeb2bdbad27316534016f")
                #expect(summed(.sha256, million, by: step) == "cdc76e5c9914fb9281a1c7e284d73e67f1809a48a497200e046d39ccc7112cd0")
            }
            #expect(summed(.sha1, Data("abc".utf8), by: step) == "a9993e364706816aba3e25717850c26c9cd0d89d")
            #expect(summed(.sha1, two, by: step) == "84983e441c3bd26ebaae4aa1f95129e5e54670f1")
            #expect(summed(.sha256, two, by: step) == "248d6a61d20638b8e5c026930c3e6039a33ce45964ff2167f6ecedd419db06c1")
        }
        #expect(Digest.hex(Sum(.sha1).done()) == "da39a3ee5e6b4b0d3255bfef95601890afd80709")
        #expect(Digest.hex(Sum(.sha256).done()) == "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855")
        #expect(GitFormat.sha1.id(.blob, Data()) == "e69de29bb2d1d6434b8b29ae775ad8c2e48c5391")
        #expect(GitFormat.sha256.id(.blob, Data()) == "473a0f4c3be8a93681a267e3b1e9a7dcda1185436fe141f7749120a303721813")
        #expect(GitFormat.sha1.id(.tree, Data()) == "4b825dc642cb6eb9a060e54bf8d69288fbee4904")
    }

    private func zipped(_ data: Data) throws -> Data {
        var out = Data()
        try Deflater.run(data) { out.add($0) }
        return out
    }

    /// 每次喂 `step` 个，解到头为止。返回解出来的，和一共吃了几个。
    private func unzipped(_ data: Data, step: Int, room: Int = 1_000) throws -> (Data, Int) {
        let inflater = Inflater()
        var (out, used) = (Data(), 0), buffer = [UInt8](repeating: 0, count: room)
        while used < data.count {
            let part = Data(data[used..<min(data.count, used + step)])
            let (eaten, made, isEnded) = try part.withUnsafeBytes { input in try buffer.withUnsafeMutableBytes { try inflater.step(input, into: $0) } }
            out.append(contentsOf: buffer.prefix(made))
            used += eaten
            if isEnded { return (out, used) }
        }
        throw Garbled()
    }

    @Test func 解开的一样而且说得清吃了几个字节() throws {
        var dice = Dice(7)
        for turn in 0..<40 {
            // 从全是一个字，到完全没有规律。
            let kinds = dice.roll(1..<257), size = turn < 20 ? turn : dice.roll(1..<40_000)
            let data = Data((0..<size).map { _ in UInt8(dice.roll(0..<kinds)) }), packed = try zipped(data)
            for step in turn < 24 ? [1, 100, 1 << 20] : [100, 1 << 20] {
                // 后面紧跟着别的东西，不能多吃。
                let (out, used) = try unzipped(packed + [0x78, 0x9c, 1, 2, 3], step: step, room: step == 1 ? 1 : 1_000)
                #expect(out == data && used == packed.count)
            }
        }
    }

    @Test func 坏了的都要报错不能给出错的内容() throws {
        var dice = Dice(3)
        let data = Data((0..<400).map { "第 \($0) 行，水温八十五度。\n" }.joined().utf8), packed = try zipped(data)
        for turn in 0..<300 {
            var broken = packed
            if turn % 2 == 0 { broken = broken.prefix(dice.roll(0..<packed.count)) } else { broken[dice.roll(0..<packed.count)] ^= UInt8(1 << dice.roll(0..<8)) }
            // 开头那两个字节里有几位只是说压得多用力，改了也不影响内容。
            if let (out, _) = try? unzipped(Data(broken), step: 5_000) { #expect(out == data) }
        }
    }

    private func pack(_ items: [(GitKind, Data)], _ format: GitFormat) throws -> Data {
        let out = try Spool()
        var pack = try GitPacking(items.count, format, into: out)
        for (kind, data) in items { try pack.add(kind, data) }
        try pack.finish()
        return try out.mapped()
    }

    @Test(arguments: [GitFormat.sha1, .sha256]) func 装起来再读回来一样(_ format: GitFormat) throws {
        var dice = Dice(5)
        var all: [(GitKind, Data)] = [(.blob, Data()), (.commit, Data("tree x\n".utf8))]
        for size in [1, 15, 16, 17, 2_047, 2_048, 70_000, 200_000] { all.append((.blob, Data((0..<size).map { _ in UInt8(truncatingIfNeeded: dice.next()) }))) }
        let bytes = try pack(all, format)
        // 一个字节一个字节地来，和一口气来，是一样的。
        for step in [bytes.count, 1_013, 1] where step > 1 || format == .sha1 {
            let back = try GitPack(format)
            if step == 1 {
                let small = try pack(Array(all.prefix(7)), format)
                for unit in small { try [unit].withUnsafeBytes { try back.add($0) } }
                try back.finish()
                #expect(back.kinds.count == 7)
                continue
            }
            for start in stride(from: 0, to: bytes.count, by: step) { try Data(bytes[start..<min(bytes.count, start + step)]).withUnsafeBytes { try back.add($0) } }
            try back.finish()
            #expect(back.kinds.count == all.count)
            for (kind, data) in all {
                let id = format.id(kind, data)
                #expect(try back.data(id) == data && back.kind(of: id) == kind && back.size(of: id) == data.count)
            }
        }
        #expect(try GitPack.read(try pack([], format), format).kinds.isEmpty)
    }

    /// 手写一包：先放一样原文，后面几样都说是照着它改的。
    private func patched(_ first: Data, _ patches: [Data], isNear: Bool = false) throws -> Data {
        let format = GitFormat.sha1
        var out = Data("PACK".utf8) + [0, 0, 0, 2, 0, 0, 0, UInt8(patches.count + 1)], starts = [Int]()
        func put(_ kind: Int, _ data: Data, _ about: [UInt8]) throws {
            starts.append(out.count)
            var head = kind << 4 | data.count & 15, left = data.count >> 4
            while left > 0 {
                out.append(UInt8(head | 128))
                (head, left) = (left & 127, left >> 7)
            }
            out.append(UInt8(head))
            out.append(contentsOf: about)
            out.append(try zipped(data))
        }
        try put(3, first, [])
        for patch in patches {
            // 说前面几个字节的地方：七位一组，高位在前，进位要加一。
            var back = out.count - 12, about = [UInt8(back & 127)]
            while back >> 7 > 0 {
                back = back >> 7 - 1
                about.insert(UInt8(back & 127 | 128), at: 0)
            }
            if isNear { try put(6, patch, about) } else { try put(7, patch, Digest.bytes(format.id(.blob, first)) ?? []) }
        }
        var sum = format.sum
        sum.add(out)
        return out + sum.done()
    }

    @Test(arguments: [true, false]) func 照着改的写得不对也说得清楚(_ isNear: Bool) throws {
        let old = Data("茶a".utf8)
        let good = try GitPack.read(try patched(old, [Data([4, 7, 0x90, 4, 3, 1, 2, 3])], isNear: isNear), .sha1)
        #expect(good.kinds.count == 2)
        #expect(try good.data(GitFormat.sha1.id(.blob, old + [1, 2, 3])) == old + [1, 2, 3])
        for (patch, what) in [
            ([4, 2, 5, 1, 2, 3, 4, 5], "插进去的比说好的长"), ([4, 3, 0x90, 4], "抄过来的比说好的长"), ([4, 5, 0x91, 2, 3], "抄到外面去了"), ([4, 1, 0], "没有这种写法"),
            ([9, 4, 0x90, 4], "照着改的不是这一份"), ([4, 9, 0x90, 4], "拼出来的比说好的短"), ([4, 9, 9, 1], "写到一半没了"),
        ] as [([UInt8], String)] {
            let bytes = try patched(old, [Data(patch)], isNear: isNear)
            #expect(throws: Trouble(.badServer, "服务器给的内容拼不齐"), "\(what)") { try GitPack.read(bytes, .sha1) }
        }
    }

    /// 一层照着一层改，几十层也拼得出来；照着的那一份还没到的，等到了再拼。
    @Test func 一层一层照着改的也拼得出来() throws {
        let format = GitFormat.sha1
        var texts = [Data("头\n".utf8)]
        for at in 1...60 { texts.append(texts[at - 1] + Data("第\(at)行\n".utf8)) }
        func patch(_ at: Int) -> Data {
            let (old, new) = (texts[at - 1], texts[at])
            func size(_ value: Int) -> [UInt8] { value < 128 ? [UInt8(value)] : [UInt8(value & 127 | 128), UInt8(value >> 7)] }
            let more = new.dropFirst(old.count)
            return Data(size(old.count) + size(new.count) + [0xb0, UInt8(old.count & 255), UInt8(old.count >> 8), UInt8(more.count)]) + more
        }
        // 倒着放：每一样照着的都在自己后面。
        var out = Data("PACK".utf8) + [0, 0, 0, 2, 0, 0, 0, 61]
        for at in (0...60).reversed() {
            let data = at == 0 ? texts[0] : patch(at)
            out.append(contentsOf: data.count < 16 ? [UInt8((at == 0 ? 3 : 7) << 4 | data.count)] : [UInt8((at == 0 ? 3 : 7) << 4 | data.count & 15 | 128), UInt8(data.count >> 4)])
            if at > 0 { out.append(contentsOf: Digest.bytes(format.id(.blob, texts[at - 1])) ?? []) }
            out.append(try zipped(data))
        }
        var sum = format.sum
        sum.add(out)
        let back = try GitPack.read(out + sum.done(), format)
        for text in texts { #expect(try back.data(format.id(.blob, text)) == text) }
    }

    /// 一样一样都不大，加起来也能把盘占满：解开的、拼出来的都算进总数。
    @Test func 加起来太大的不往下解() throws {
        let format = GitFormat.sha1, big = Data(count: 1 << 20)
        var bytes = try pack((0..<5).map { (.blob, big + [UInt8($0)]) }, format)
        #expect(try GitPack.read(bytes, format).kinds.count == 5)
        #expect { try GitPack.read(bytes, format, most: 3 << 20) } throws: { ($0 as? Trouble)?.code == .tooLarge }
        // 十几个字节的改动，每一处都拼出一兆来。
        func patch(_ mark: UInt8) -> Data {
            Data([0x80, 0x80, 0x40, 0x81, 0x80, 0x40] + (0..<16).flatMap { _ in [0xb0, 0xff, 0xff] as [UInt8] } + [0x90, 16, 1, mark])
        }
        bytes = try patched(big, (0..<5).map { patch(UInt8($0)) })
        #expect(bytes.count < 4_000)
        #expect(try GitPack.read(bytes, format).kinds.count == 6)
        #expect { try GitPack.read(bytes, format, most: 3 << 20) } throws: { ($0 as? Trouble)?.code == .tooLarge }
    }

    /// 光吃不吐的、说自己有几十亿样的：解出来的一个字节都没有，也不能一直收下去。
    @Test func 只占地方的包收不下多少() throws {
        let nothing = [UInt8]((0..<20_000).flatMap { _ in [0, 0, 0, 0xff, 0xff] as [UInt8] }), pack = try GitPack(.sha1, most: 1 << 20)
        #expect(throws: Trouble.self) {
            try (Array("PACK".utf8) + [0, 0, 0, 2, 0, 0, 0, 1, 0x30, 0x78, 0x9c] as [UInt8]).withUnsafeBytes { try pack.add($0) }
            for _ in 0..<30 { try nothing.withUnsafeBytes { try pack.add($0) } }
        }
        let many = try GitPack(.sha1)
        #expect(throws: Trouble.self) { try (Array("PACK".utf8) + [0, 0, 0, 2, 0xff, 0xff, 0xff, 0xff] as [UInt8]).withUnsafeBytes { try many.add($0) } }
        // 压不动的、空的，平常的压法多出来的那几个字节都收得下。
        var dice = Dice(3)
        let texts = [Data(), Data([1]), Data((0..<300_000).map { _ in UInt8(truncatingIfNeeded: dice.next()) })]
        #expect(try GitPack.read(self.pack(texts.map { (.blob, $0) }, .sha1), .sha1).kinds.count == 3)
    }

    #if os(Linux)
    /// 几百 MB 的一包，内存里不能跟着涨几百 MB。别的测试一起跑就量不准：`MARKIO_ALONE=1 C=release … --filter 再大的一包`。
    @Test(.enabled(if: ProcessInfo.processInfo.environment["MARKIO_ALONE"] != nil, "要单独跑才量得准，给了 MARKIO_ALONE 才跑")) func 再大的一包也不整个留在内存里() throws {
        func resident() -> Int {
            let text = (try? String(contentsOfFile: "/proc/self/statm", encoding: .utf8)) ?? ""
            return (Int(text.split(separator: " ").dropFirst().first ?? "") ?? 0) * 4 // KB
        }
        // 每样 4 MB，压不动。
        let many = 60
        let format = GitFormat.sha1, back = try GitPack(format)
        var dice = Dice(1), sum = format.sum, ids = [String](), most = 0
        let noise = Data((0..<1 << 16).map { _ in UInt8(truncatingIfNeeded: dice.next()) })
        func give(_ bytes: UnsafeRawBufferPointer) throws {
            sum.add(bytes)
            try back.add(bytes)
        }
        let before = resident()
        try (Array("PACK".utf8) + [0, 0, 0, 2, 0, 0, 0, UInt8(many)] as [UInt8]).withUnsafeBytes(give)
        for at in 0..<many {
            var data = Data(capacity: 4 << 20)
            for turn in 0..<64 { data.append(contentsOf: noise.suffix(from: turn * 7 + at)) ; data.append(contentsOf: noise.prefix(turn * 7 + at)) }
            ids.append(format.id(.blob, data))
            try GitPacking.entry(.blob, data, give)
            most = max(most, resident() - before)
        }
        try sum.done().withUnsafeBytes { try back.add($0) }
        try back.finish()
        for id in ids { #expect(try back.data(id)?.count == 4 << 20) }
        most = max(most, resident() - before)
        print("\(many * 4) MB 的一包，内存多用了 \(most / 1_024) MB")
        #expect(most < 60 << 10)
    }
    #endif

    // MARK: 树

    private func one(_ name: String, _ mode: String = GitEntry.plain, _ id: UInt8 = 0) -> GitEntry { GitEntry(mode, name, GitFormat.sha1.id(.blob, Data([id]))) }

    @Test func 树照git的先后排() throws {
        // 文件夹当它末尾有一道斜杠：茶-1.md 在前，茶/ 在后，茶.md 在中间。
        let data = GitTree.write([one("茶", GitEntry.folder), one("茶.md"), one("茶-1.md"), one("a0"), one("a", GitEntry.folder), one("a.b")])
        #expect(try GitTree.read(data, .sha1).map(\.name) == ["a.b", "a", "a0", "茶-1.md", "茶.md", "茶"])
        #expect(throws: Trouble.self) { try GitTree.read(data.dropLast(), .sha1) }
    }

    @Test func 改几处不动别的() throws {
        let format = GitFormat.sha1
        // 名字不是 UTF-8 的，重音字母两种拼法各有一个的，都要一个字节不差地带回去。
        let strange = GitEntry(GitEntry.plain, bytes: [0xff, 0xfe, 97] as [UInt8], format.id(.blob, Data([1])))
        let inside = GitTree.write([one("跑.sh", "100755", 2), one("一.md", GitEntry.plain, 3)])
        let top = GitTree.write([
            strange, one("别名.md", GitEntry.link, 4), one("子仓库", GitEntry.module, 5), one("Caf\u{e9}.md", GitEntry.plain, 6), one("Cafe\u{301}.md", GitEntry.plain, 7),
            GitEntry(GitEntry.folder, "茶", format.id(.tree, inside)),
        ])
        let sight = GitSight(format, commit: format.zero, root: format.id(.tree, top), trees: [format.id(.tree, inside): inside, format.id(.tree, top): top])
        #expect(sight.find("Cafe\u{301}.md")?.id == format.id(.blob, Data([7])) && sight.find("Caf\u{e9}.md")?.id == format.id(.blob, Data([6])))
        // 一篇不剩的文件夹不留。
        let nine = GitSight.Change(id: format.id(.blob, Data([9])))
        let (root, made) = try sight.with([Exact("茶/跑.sh"): .init(id: nil), Exact("茶/一.md"): .init(id: nil), Exact("新/深/二.md"): nine, Exact("Cafe\u{301}.md"): nine])
        let now = try GitTree.read(made[root] ?? Data(), format)
        #expect(now.count == 6 && !now.contains { $0.name == "茶" })
        #expect(now.contains { $0.odd == [0xff, 0xfe, 97] && $0.id == strange.id })
        #expect(now.first { $0.name == "子仓库" }?.mode == GitEntry.module)
        #expect(now.first { Exact($0.name) == Exact("Caf\u{e9}.md") }?.id == format.id(.blob, Data([6])))
        #expect(now.first { Exact($0.name) == Exact("Cafe\u{301}.md") }?.id == nine.id)
        // 链接、子模块、文件夹的位置上放不了文件，文件的位置上放不了文件夹。
        for path in ["别名.md", "子仓库", "茶", "别名.md/一.md", "茶/一.md/二.md"] {
            #expect { try sight.with([Exact(path): nine]) } throws: { if case Refused.no? = $0 as? Refused { true } else { false } }
        }
        // 什么都不剩就是一棵空的树，它也当成手上有的。
        #expect(try GitSight(format).with([:]).root == "4b825dc642cb6eb9a060e54bf8d69288fbee4904")
        #expect(try GitSight(format, root: "4b825dc642cb6eb9a060e54bf8d69288fbee4904").trimmed() != nil)
    }

    @Test func 哪些要放进大文件() {
        for (text, path, isLFS) in [
            ("*.psd filter=lfs diff=lfs merge=lfs -text", "图/大.psd", true), ("*.psd filter=lfs", "图/大.png", false), ("*.png filter=lfs\n图标/*.png !filter", "图标/a.png", false),
            ("*.png filter=lfs\n图标/*.png -filter", "别的/a.png", true), ("\"大 图/**\" filter=lfs", "大 图/一.png", true), ("# *.psd filter=lfs", "a.psd", false), ("*.psd text", "a.psd", false),
            ("*.psd filter=lfs\r\n*.mp4 filter=lfs\r\n", "a.psd", true),
        ] { #expect(GitMarks(text).isLFS(path) == isLFS, "\(text) \(path)") }
    }
}
