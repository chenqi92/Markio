import CZlib
import Darwin
import Foundation
import Testing
@testable import MarkioLibrary
@testable import MarkioText

@Suite struct 第五节点导入剪藏发布导出与关系图测试 {
    private var repoRoot: URL {
        URL(filePath: #filePath)
            .deletingLastPathComponent()
            .deletingLastPathComponent()
            .deletingLastPathComponent()
            .deletingLastPathComponent()
            .deletingLastPathComponent()
    }

    private func scratchDir() throws -> URL {
        let dir = FileManager.default.temporaryDirectory.appending(path: "markio-n5-\(UUID().uuidString)")
        try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        return dir
    }

    private func currentRssMB() -> Double {
        var info = mach_task_basic_info()
        var count = mach_msg_type_number_t(MemoryLayout<mach_task_basic_info>.size) / 4
        let kr = withUnsafeMutablePointer(to: &info) { ptr in
            ptr.withMemoryRebound(to: integer_t.self, capacity: Int(count)) { iPtr in
                task_info(mach_task_self_, task_flavor_t(MACH_TASK_BASIC_INFO), iPtr, &count)
            }
        }
        guard kr == KERN_SUCCESS else { return 0 }
        return Double(info.resident_size) / (1024.0 * 1024.0)
    }

    private func decodeHex(_ hex: String) -> Data {
        var data = Data()
        let chars = Array(hex.trimmingCharacters(in: .whitespacesAndNewlines))
        var i = 0
        while i + 1 < chars.count {
            if let b = UInt8(String(chars[i...i + 1]), radix: 16) {
                data.append(b)
            }
            i += 2
        }
        return data
    }

    private func parseEntryValue(_ val: Any) -> Data {
        if let s = val as? String {
            return Data(s.utf8)
        }
        if let dict = val as? [String: Any], let hex = dict["hex"] as? String {
            return decodeHex(hex)
        }
        return Data()
    }

    // MARK: 1. `intake/imports.json` 全部十五种各家格式与拒绝指引

    @Test func 共用导入用例全集十五项逐一核对() throws {
        let file = repoRoot.appending(path: "intake/imports.json")
        let root = try #require(try JSONSerialization.jsonObject(with: Data(contentsOf: file)) as? [String: Any])
        let cases = try #require(root["cases"] as? [[String: Any]])
        #expect(cases.count == 16)

        for item in cases {
            let name = (item["name"] as? String) ?? "未命名用例"
            let kindStr = try #require(item["kind"] as? String)
            let kind = try #require(ImportSourceKind(rawValue: kindStr))
            let container = try #require(item["container"] as? String)

            let plan: ImportPlan
            switch container {
            case "folder":
                let rawEntries = try #require(item["entries"] as? [String: Any])
                let entries = rawEntries.keys.sorted().map { k in
                    ArchiveEntry(path: k, data: parseEntryValue(rawEntries[k]!))
                }
                plan = try NoteImporter.preview(.init(kind: kind, fileName: name, entries: entries))

            case "zip":
                let archiveName = (item["archiveName"] as? String) ?? "sample.zip"
                let rawEntries = try #require(item["entries"] as? [String: Any])
                let zipItems = rawEntries.keys.sorted().map { k in
                    (path: k, data: parseEntryValue(rawEntries[k]!), compress: true)
                }
                let zipBytes = SafeZip.writeZip(zipItems)
                plan = try NoteImporter.preview(.init(kind: kind, fileName: archiveName, rawData: zipBytes))

            case "tar.gz":
                let archiveName = (item["archiveName"] as? String) ?? "sample.tar.gz"
                let rawEntries = try #require(item["entries"] as? [String: Any])
                let tarItems = rawEntries.keys.sorted().map { k in
                    (path: k, data: parseEntryValue(rawEntries[k]!))
                }
                let tarGzBytes = try SafeTar.writeTarGz(tarItems)
                plan = try NoteImporter.preview(.init(kind: kind, fileName: archiveName, rawData: tarGzBytes))

            case "nested_zip":
                let archiveName = (item["archiveName"] as? String) ?? "outer.zip"
                let parts = try #require(item["parts"] as? [String: [String: Any]])
                let outerItems = parts.keys.sorted().map { partName -> (path: String, data: Data, compress: Bool) in
                    let innerDict = parts[partName] ?? [:]
                    let innerZip = SafeZip.writeZip(innerDict.keys.sorted().map { k in
                        (path: k, data: parseEntryValue(innerDict[k]!), compress: true)
                    })
                    return (path: partName, data: innerZip, compress: false)
                }
                let outerBytes = SafeZip.writeZip(outerItems)
                plan = try NoteImporter.preview(.init(kind: kind, fileName: archiveName, rawData: outerBytes))

            case "file":
                let fileName = try #require(item["fileName"] as? String)
                let bytes: Data
                if let text = item["text"] as? String {
                    bytes = Data(text.utf8)
                } else if let hex = item["bytesHex"] as? String {
                    bytes = decodeHex(hex)
                } else {
                    bytes = Data()
                }
                plan = try NoteImporter.preview(.init(kind: kind, fileName: fileName, rawData: bytes))

            default:
                Issue.record("未知容器类型：\(container)")
                continue
            }

            if let expectRej = item["expectRejected"] as? String {
                let reason = try #require(plan.rejectedReason, "用例[\(name)]应当拒绝并给出导出指引")
                #expect(reason.contains(expectRej), "用例[\(name)]拒绝文案[\(reason)]未包含[\(expectRej)]")
                #expect(plan.docs.isEmpty)
                continue
            }

            #expect(plan.rejectedReason == nil, "用例[\(name)]不应被拒绝：\(plan.rejectedReason ?? "")")
            let sink = MemoryImportSink()
            let ledger = ImportLedger()
            let outcome = NoteImporter.execute(plan, into: sink, ledger: ledger)
            #expect(outcome.writtenCount == plan.docs.count)

            if let expectDocs = item["expectDocs"] as? [String: [String: Any]] {
                for (docPath, spec) in expectDocs {
                    guard let rawDoc = sink.files[docPath] else {
                        Issue.record("用例[\(name)]缺少期望文档[\(docPath)]，实际产出：\(sink.files.keys.sorted())")
                        continue
                    }
                    let content = String(decoding: rawDoc, as: UTF8.self)
                    if let mustHave = spec["has"] as? [String] {
                        for needle in mustHave {
                            #expect(content.contains(needle), "用例[\(name)]文档[\(docPath)]缺少[\(needle)]，实际内容：\n\(content)")
                        }
                    }
                }
            }

            if let forbidDocs = item["forbidDocs"] as? [String] {
                for f in forbidDocs {
                    #expect(sink.files[f] == nil, "用例[\(name)]不该写出[\(f)]")
                }
            }

            if let expectAtts = item["expectAttachments"] as? [String] {
                for att in expectAtts {
                    #expect(sink.files[att] != nil, "用例[\(name)]缺少附件[\(att)]，实际文件：\(sink.files.keys.sorted())")
                }
            }

            if let expectWarns = item["expectWarnings"] as? [String] {
                let reportPath = try #require(outcome.reportPath, "用例[\(name)]有告警时必须生成导入记录")
                let reportMd = String(decoding: try #require(sink.files[reportPath]), as: UTF8.self)
                for w in expectWarns {
                    #expect(reportMd.contains(w), "用例[\(name)]导入记录未写明[\(w)]：\n\(reportMd)")
                }
            }
        }
    }

    // MARK: 2. 再导一次、改一处再导一次、两边都改、中断、磁盘满、恶意包与编码

    @Test func 增量重导与双向冲突另存及中断和磁盘满保护() throws {
        let sink = MemoryImportSink()
        let ledger = ImportLedger()

        let entries1 = [
            ArchiveEntry(path: "春茶.md", data: Data("# 春茶\n\n第一版。\n".utf8)),
            ArchiveEntry(path: "秋茶.md", data: Data("# 秋茶\n\n乌龙。\n".utf8)),
        ]
        let plan1 = try NoteImporter.preview(.init(kind: .folder, fileName: "batch1", entries: entries1))
        let out1 = NoteImporter.execute(plan1, into: sink, ledger: ledger)
        #expect(out1.writtenCount == 2)

        // 1) 原样再导一次：全部跳过
        let out2 = NoteImporter.execute(plan1, into: sink, ledger: ledger)
        #expect(out2.skippedUnchangedCount == 2)
        #expect(out2.writtenCount == 0)
        #expect(out2.updatedCount == 0)

        // 2) 来源变了、本地没动过：就地更新且把旧版留进历史
        let entries3 = [
            ArchiveEntry(path: "春茶.md", data: Data("# 春茶\n\n来源更新第二版。\n".utf8)),
            ArchiveEntry(path: "秋茶.md", data: Data("# 秋茶\n\n乌龙。\n".utf8)),
        ]
        let plan3 = try NoteImporter.preview(.init(kind: .folder, fileName: "batch3", entries: entries3))
        let out3 = NoteImporter.execute(plan3, into: sink, ledger: ledger)
        #expect(out3.updatedCount == 1)
        #expect(out3.skippedUnchangedCount == 1)
        let updatedSpring = String(decoding: sink.files["春茶.md"] ?? Data(), as: UTF8.self)
        let prevSpring = String(decoding: sink.historySnapshots["春茶.md"]?.first ?? Data(), as: UTF8.self)
        #expect(updatedSpring.contains("来源更新第二版"))
        #expect(prevSpring.contains("第一版"))

        // 3) 两边都改了，且来源删掉了秋茶：绝不覆盖本地修改，旁放一篇（重新导入）并记进导入记录，且不删本地的秋茶
        sink.files["春茶.md"] = Data("# 春茶\n\n用户亲手加的批注。\n".utf8)
        let entries4 = [
            ArchiveEntry(path: "春茶.md", data: Data("# 春茶\n\n来源第三版。\n".utf8)),
        ]
        let plan4 = try NoteImporter.preview(.init(kind: .folder, fileName: "batch4", entries: entries4))
        let out4 = NoteImporter.execute(plan4, into: sink, ledger: ledger)
        #expect(out4.conflictBesideCount == 1)
        let localSpring = String(decoding: sink.files["春茶.md"] ?? Data(), as: UTF8.self)
        #expect(localSpring.contains("用户亲手加的批注"))
        let besideKey = sink.files.keys.first { $0.hasPrefix("春茶") && $0 != "春茶.md" }
        let besidePath = try #require(besideKey)
        let besideSpring = String(decoding: sink.files[besidePath] ?? Data(), as: UTF8.self)
        #expect(besideSpring.contains("来源第三版"))
        #expect(sink.files["秋茶.md"] != nil)
        #expect(out4.reportPath != nil)

        // 4) 断在中间：已写好的保留，没有半篇残稿
        let cancelSink = MemoryImportSink()
        let cancelPlan = try NoteImporter.preview(.init(kind: .folder, fileName: "cancel", entries: [
            ArchiveEntry(path: "甲.md", data: Data("# 甲\n".utf8)),
            ArchiveEntry(path: "乙.md", data: Data("# 乙\n".utf8)),
            ArchiveEntry(path: "丙.md", data: Data("# 丙\n".utf8)),
        ]))
        var calls = 0
        let cancelOut = NoteImporter.execute(cancelPlan, into: cancelSink, ledger: ImportLedger(), isCancelled: {
            calls += 1
            return calls >= 4 // 第 1、2 次放行写完甲.md，第 4 次在乙.md 写出一半时取消并清理半篇
        })
        #expect(cancelOut.wasCancelled)
        #expect(cancelSink.files["甲.md"] != nil)
        #expect(cancelSink.files["乙.md"] == nil)
        #expect(cancelSink.files["丙.md"] == nil)

        // 5) 磁盘满：写好第一篇后第二篇磁盘满停下，第一篇与账本完好保留
        let fullSink = MemoryImportSink(failAfterWrites: 1)
        let fullOut = NoteImporter.execute(cancelPlan, into: fullSink, ledger: ImportLedger())
        #expect(fullOut.stoppedError?.contains("磁盘") == true)
        #expect(fullSink.files["甲.md"] != nil)
        #expect(fullSink.files["乙.md"] == nil)
    }

    @Test func 恶意压缩包拦截与编码识别及Evernote解密() throws {
        // 1) 路径穿越 `..`
        let traversalZip = SafeZip.writeZip([("../escape.md", Data("bad".utf8), false)])
        #expect(throws: ImportTrouble.self) {
            _ = try SafeZip.readEntries(from: traversalZip)
        }

        // 2) 绝对路径
        let absZip = SafeZip.writeZip([("/etc/passwd", Data("bad".utf8), false)])
        #expect(throws: ImportTrouble.self) {
            _ = try SafeZip.readEntries(from: absZip)
        }

        // 3) 超过 200 倍压缩比炸弹：2 MB 重复字节压缩后仅两千字节，流式解压当场熔断
        let zeros = Data(repeating: 0x41, count: 2 * 1024 * 1024)
        let bombZip = SafeZip.writeZip([("bomb.md", zeros, true)])
        #expect(throws: ImportTrouble.self) {
            _ = try SafeZip.readEntries(from: bombZip)
        }

        // 4) Big5 无标签文本不被误判为 GB18030 假名乱码
        let big5Enc = String.Encoding(rawValue: 0x8000_0A06)
        let traditional = "今天天氣很好，我們一起去公園散步，順便品嚐台灣高山烏龍茶。"
        let big5Bytes = try #require(traditional.data(using: big5Enc))
        let decoded = WebCharset.decode(big5Bytes)
        #expect(decoded.text == traditional)
        #expect(decoded.encodingName == "big5")

        // 5) JPEG GPS EXIF 剥离保留图片尺寸但抹去 GPS IFD 指针
        let fakeJpegWithExif = Data([
            0xFF, 0xD8,
            0xFF, 0xE1, 0x00, 0x1E,
            0x45, 0x78, 0x69, 0x66, 0x00, 0x00, // Exif\0\0
            0x4D, 0x4D, 0x00, 0x2A, 0x00, 0x00, 0x00, 0x08, // Big-endian TIFF
            0x00, 0x01, // 1 IFD entry
            0x88, 0x25, 0x00, 0x04, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x1A, // GPS Tag 0x8825
            0x00, 0x00, 0x00, 0x00,
            0xFF, 0xD9,
        ])
        let stripped = ImportCrypto.stripJpegGpsExif(fakeJpegWithExif)
        // Tag 0x8825 已被零化，不再保留 GPS 偏移
        #expect(!stripped.contains([0x88, 0x25]))
    }

    // MARK: 3. 两万篇导入包与五千篇两万条线关系图性能与内存实测

    @Test func 两万篇导入包与五千点两万线关系图速度与内存基准() throws {
        let rssStart = currentRssMB()
        let t0 = ContinuousClock.now

        // 造 20,000 篇独立 Markdown 条目的 ZIP 包并走完整预览 + 落盘流水线
        var zipItems: [(path: String, data: Data, compress: Bool)] = []
        zipItems.reserveCapacity(20_000)
        for i in 0..<20_000 {
            let folder = "卷\(i / 500)"
            let body = "# 笔记 \(i)\n\n第 \(i) 篇春茶冲泡记录，水温 85 度。\n"
            zipItems.append(("\(folder)/笔记-\(i).md", Data(body.utf8), false))
        }
        let archiveData = SafeZip.writeZip(zipItems)
        let plan = try NoteImporter.preview(.init(kind: .folder, fileName: "massive-20k.zip", rawData: archiveData))
        #expect(plan.docs.count == 20_000)
        let sink = MemoryImportSink()
        let outcome = NoteImporter.execute(plan, into: sink, ledger: ImportLedger())
        let importElapsedMs = t0.duration(to: ContinuousClock.now).components.seconds * 1000
            + Int64(t0.duration(to: ContinuousClock.now).components.attoseconds / 1_000_000_000_000_000)
        let rssAfterImport = currentRssMB()

        #expect(outcome.writtenCount == 20_000)
        #expect(sink.files.count == 20_000)

        // 造 5,000 篇、20,000 条双链的关系图并计算完整空间网格力导向布局
        let g0 = ContinuousClock.now
        var analyzedDocs: [String: Analysis] = [:]
        analyzedDocs.reserveCapacity(5_000)
        for i in 0..<5_000 {
            let path = "册\(i / 250)/篇\(i).md"
            var a = Analysis()
            a.title = "篇\(i)"
            var links: [Link] = []
            for step in [1, 7, 31, 127] {
                let targetIdx = (i + step) % 5_000
                let targetPath = "册\(targetIdx / 250)/篇\(targetIdx).md"
                links.append(Link(kind: .wiki, target: targetPath, anchor: nil, label: nil, range: 0..<1, targetRange: 0..<1, isExternal: false))
            }
            a.links = links
            analyzedDocs[path] = a
        }
        let graph = NoteGraph(analyzedDocuments: analyzedDocs)
        let full = graph.fullGraph()
        #expect(full.nodes.count == 5_000)
        #expect(full.edges.count == 20_000)
        let laidOut = graph.computeLayout(for: full, iterations: 16)
        let graphElapsedMs = g0.duration(to: ContinuousClock.now).components.seconds * 1000
            + Int64(g0.duration(to: ContinuousClock.now).components.attoseconds / 1_000_000_000_000_000)
        let rssAfterGraph = currentRssMB()

        #expect(laidOut.count == 5_000)
        #expect(graphElapsedMs < 5_000)
        print("[BENCHMARK] 20000-doc import: \(importElapsedMs) ms, RSS delta: \(String(format: "%.1f", max(0, rssAfterImport - rssStart))) MB (total \(String(format: "%.1f", rssAfterImport)) MB); 5000-node/20000-edge graph layout: \(graphElapsedMs) ms, RSS: \(String(format: "%.1f", rssAfterGraph)) MB")
    }

    // MARK: 4. `intake/clipper.json` 网页剪藏与本机回环端口安全校验

    @Test func 共用网页剪藏用例与本机端口配对安全核验() throws {
        let file = repoRoot.appending(path: "intake/clipper.json")
        let root = try #require(try JSONSerialization.jsonObject(with: Data(contentsOf: file)) as? [String: Any])
        let cases = try #require(root["cases"] as? [[String: Any]])

        for c in cases {
            let name = (c["name"] as? String) ?? ""
            let url = try #require(c["url"] as? String)
            let status = (c["status"] as? Int) ?? 200
            let html = try #require(c["html"] as? String)
            let expectBlocked = try #require(c["expectBlocked"] as? Bool)

            let res = WebClipper.extract(url: url, status: status, html: html)
            #expect(res.isBlocked == expectBlocked, "剪藏用例[\(name)]拦截状态不符")
            if expectBlocked {
                if let msgNeedle = c["expectMessageHas"] as? String {
                    #expect(res.blockMessage?.contains(msgNeedle) == true)
                }
                continue
            }
            if let norm = c["expectNormalizedUrl"] as? String {
                #expect(res.normalizedUrl == norm, "剪藏用例[\(name)]归一网址不符：\(res.normalizedUrl)")
            }
            if let t = c["expectTitle"] as? String { #expect(res.title == t) }
            if let a = c["expectAuthor"] as? String { #expect(res.author == a) }
            if let s = c["expectSite"] as? String { #expect(res.site == s) }
            if let p = c["expectPublished"] as? String { #expect(res.published == p) }
            for needle in (c["expectMarkdownHas"] as? [String]) ?? [] {
                #expect(res.markdownBody.contains(needle), "剪藏用例[\(name)]缺少[\(needle)]，实际：\n\(res.markdownBody)")
            }
            for forbid in (c["expectMarkdownLacks"] as? [String]) ?? [] {
                #expect(!res.markdownBody.contains(forbid), "剪藏用例[\(name)]不该含[\(forbid)]，实际：\n\(res.markdownBody)")
            }
        }

        // SSRF 内网与本机地址拦截
        #expect(WebClipper.isPrivateOrLoopbackHost("127.0.0.1"))
        #expect(WebClipper.isPrivateOrLoopbackHost("192.168.1.10"))
        #expect(WebClipper.isPrivateOrLoopbackHost("10.0.0.8"))
        #expect(WebClipper.isPrivateOrLoopbackHost("172.20.0.1"))
        #expect(WebClipper.isPrivateOrLoopbackHost("169.254.169.254"))
        #expect(WebClipper.isPrivateOrLoopbackHost("localhost"))
        #expect(WebClipper.isPrivateOrLoopbackHost("[::1]"))
        #expect(!WebClipper.isPrivateOrLoopbackHost("tea.example.org"))

        // 同一网址重复剪藏：未改过可换，改过只能另存
        let sampleClip = ClipExtraction(normalizedUrl: "https://tea.example.org/1", title: "茶记", markdownBody: "原始正文。")
        let md = WebClipper.formatClippedMarkdown(sampleClip, clippedDateIso: "2026-12-24T10:00:00+08:00")
        let origHash = Digest.hex(Data("原始正文。".utf8))
        #expect(WebClipper.checkDuplicate(normalizedUrl: "https://tea.example.org/1", existingDocs: [("剪藏/茶记.md", md)], recordedClipHashes: ["剪藏/茶记.md": origHash]) == .canReplace(existingPath: "剪藏/茶记.md"))
        let editedMd = md.replacingOccurrences(of: "原始正文。", with: "原始正文。加上我的笔记。")
        #expect(WebClipper.checkDuplicate(normalizedUrl: "https://tea.example.org/1", existingDocs: [("剪藏/茶记.md", editedMd)], recordedClipHashes: ["剪藏/茶记.md": origHash]) == .editedLocallyMustSaveBeside(existingPath: "剪藏/茶记.md"))

        // 本机回环端口：Host 校验（防 DNS 重绑定）、Origin 校验、六位码配对与撤销
        final class ClipBox: @unchecked Sendable {
            let lock = NSLock()
            var items: [ClipInboxItem] = []
        }
        let clipBox = ClipBox()
        let server = ClipLoopbackServer { item in
            clipBox.lock.withLock { clipBox.items.append(item) }
            return "剪藏/测试.md"
        }
        let port = try server.start(preferredPorts: [0])
        defer { server.stop() }
        #expect(port > 0)

        // DNS 重绑定伪造 Host 被 403 拒绝
        let evilHost = server.handleHttpRequest(method: "GET", path: "/clip/health", headers: ["host": "evil.com:\(port)"], body: Data(), activePort: port)
        #expect(evilHost.status == 403)

        // 普通网页 Origin 被 403 拒绝且绝不返回 Access-Control-Allow-Origin: *
        let webOrigin = server.handleHttpRequest(
            method: "POST",
            path: "/clip/pair/start",
            headers: ["host": "127.0.0.1:\(port)", "origin": "https://attacker.example", "content-type": "application/json"],
            body: Data("{}".utf8),
            activePort: port
        )
        #expect(webOrigin.status == 403)
        #expect(webOrigin.headers["Access-Control-Allow-Origin"] == nil)

        // 合法浏览器扩展完整配对 -> 写入 -> 撤销后 401
        let extHeaders = ["host": "127.0.0.1:\(port)", "origin": "chrome-extension://abcdefghijklmnop", "content-type": "application/json"]
        let startRes = server.handleHttpRequest(method: "POST", path: "/clip/pair/start", headers: extHeaders, body: Data("{\"extension\":\"Chrome\"}".utf8), activePort: port)
        #expect(startRes.status == 200)
        let startJson = try #require(try JSONSerialization.jsonObject(with: startRes.body) as? [String: Any])
        let pairId = try #require(startJson["pairId"] as? String)
        let code = try #require(startJson["code"] as? String)
        #expect(code.count == 6)

        let pendingRes = server.handleHttpRequest(method: "POST", path: "/clip/pair/confirm", headers: extHeaders, body: Data("{\"pairId\":\"\(pairId)\"}".utf8), activePort: port)
        #expect(pendingRes.status == 202)

        server.approvePairing(pairId: pairId)
        let confirmRes = server.handleHttpRequest(method: "POST", path: "/clip/pair/confirm", headers: extHeaders, body: Data("{\"pairId\":\"\(pairId)\"}".utf8), activePort: port)
        #expect(confirmRes.status == 200)
        let confirmJson = try #require(try JSONSerialization.jsonObject(with: confirmRes.body) as? [String: Any])
        let token = try #require(confirmJson["token"] as? String)

        var authedHeaders = extHeaders
        authedHeaders["authorization"] = "Bearer \(token)"
        let saveRes = server.handleHttpRequest(
            method: "POST",
            path: "/clip/save",
            headers: authedHeaders,
            body: Data("{\"url\":\"https://tea.example.org/p\",\"title\":\"春茶\",\"html\":\"<p>好茶</p>\"}".utf8),
            activePort: port
        )
        #expect(saveRes.status == 200)
        #expect(clipBox.lock.withLock { clipBox.items.count } == 1)

        let pairedId = try #require(server.pairedList.first?.id)
        server.revokePairedExtension(id: pairedId)
        let revokedRes = server.handleHttpRequest(
            method: "POST",
            path: "/clip/save",
            headers: authedHeaders,
            body: Data("{\"url\":\"https://tea.example.org/p\"}".utf8),
            activePort: port
        )
        #expect(revokedRes.status == 401)
    }

    // MARK: 5. `intake/feeds.json` 四种订阅格式、OPML 2.0、自动发现与条件轮询清理

    @Test func 共用订阅解析与OPML进出及条件轮询30天清理() throws {
        let file = repoRoot.appending(path: "intake/feeds.json")
        let root = try #require(try JSONSerialization.jsonObject(with: Data(contentsOf: file)) as? [String: Any])
        let feeds = try #require(root["feeds"] as? [[String: Any]])

        for f in feeds {
            let baseUrl = try #require(f["baseUrl"] as? String)
            let raw = try #require(f["raw"] as? String)
            let parsed = try FeedEngine.parseFeed(raw: raw, baseUrl: baseUrl)
            #expect(parsed.title == (f["expectTitle"] as? String))
            #expect(parsed.siteUrl == (f["expectSiteUrl"] as? String))
            let expectItems = try #require(f["expectItems"] as? [[String: Any]])
            #expect(parsed.items.count == expectItems.count)
            for (idx, exp) in expectItems.enumerated() {
                let actual = parsed.items[idx]
                #expect(actual.id == (exp["id"] as? String))
                #expect(actual.title == (exp["title"] as? String))
                #expect(actual.url == (exp["url"] as? String))
                if let author = exp["author"] as? String { #expect(actual.author == author) }
                if let has = exp["contentHas"] as? String { #expect(actual.markdown.contains(has)) }
                if let lacks = exp["contentLacks"] as? String {
                    #expect(!actual.contentHtml.contains(lacks))
                    #expect(!actual.markdown.contains(lacks))
                }
            }
        }

        // OPML 2.0 解析与导出往返
        let opmlObj = try #require(root["opml"] as? [String: Any])
        let opmlRaw = try #require(opmlObj["raw"] as? String)
        let subs = try FeedEngine.parseOpml(opmlRaw)
        let expectSubs = try #require(opmlObj["expectSubscriptions"] as? [[String: String]])
        #expect(subs.count == expectSubs.count)
        for (i, exp) in expectSubs.enumerated() {
            #expect(subs[i].title == exp["title"])
            #expect(subs[i].feedUrl == exp["feedUrl"])
            #expect(subs[i].siteUrl == exp["siteUrl"])
            #expect(subs[i].group == exp["group"])
        }
        let exportedOpml = FeedEngine.exportOpml(subscriptions: subs)
        let roundTrip = try FeedEngine.parseOpml(exportedOpml)
        #expect(roundTrip.map(\.feedUrl) == subs.map(\.feedUrl))
        #expect(roundTrip.map(\.group) == subs.map(\.group))

        // 网页订阅发现
        let disc = try #require(root["discovery"] as? [String: String])
        let found = FeedEngine.discoverFeedUrls(inHtml: disc["html"]!, pageUrl: disc["pageUrl"]!)
        #expect(found.first?.url == disc["expectFeedUrl"])

        // FeedStore：条件请求头、200 摘要不变不重算、410 停拉、30 天已读清理（保留加星）与“留下”成笔记
        let dir = try scratchDir()
        defer { try? FileManager.default.removeItem(at: dir) }
        let store = FeedStore(storageDirectory: dir)
        #expect(!store.hasSubscriptions)
        let feedUrl = "https://tea.example.org/feed.xml"
        store.addSubscription(FeedSubscription(title: "茶刊", feedUrl: feedUrl))
        #expect(store.hasSubscriptions)

        let rssBytes = Data((feeds[0]["raw"] as! String).utf8)
        let tNow = Date(timeIntervalSince1970: 1_766_534_400)
        let added1 = store.applyFetchResponse(feedUrl: feedUrl, status: 200, headers: ["ETag": "W/\"abc\"", "Cache-Control": "max-age=7200"], body: rssBytes, now: tNow)
        #expect(added1 == 1)
        #expect(store.conditionalHeaders(for: feedUrl)["If-None-Match"] == "W/\"abc\"")

        // 即使服务器压缩返回 200，只要内容摘要相同也不新增
        let addedDup = store.applyFetchResponse(feedUrl: feedUrl, status: 200, headers: ["ETag": "W/\"abc-gzip\""], body: rssBytes, now: tNow)
        #expect(addedDup == 0)

        // 已读超过 30 天自动清掉，加星则保留
        let item = try #require(store.items(forFeed: feedUrl).first)
        store.markRead(feedUrl: feedUrl, itemId: item.id, isRead: true, now: tNow)
        let keptNote = store.renderNoteMarkdownForKeeping(item: item, clippedIso: "2026-12-24T12:00:00+08:00")
        #expect(keptNote.suggestedFileName == "明前茶采摘.md")
        #expect(keptNote.markdown.contains("source: https://tea.example.org/p/1"))

        store.pruneOldItems(now: Date(timeInterval: 31 * 86_400, since: tNow))
        #expect(store.items(forFeed: feedUrl).isEmpty)

        // 410 Gone 标记关闭
        _ = store.applyFetchResponse(feedUrl: feedUrl, status: 410, headers: [:], body: Data(), now: tNow)
        #expect(store.allSubscriptions.first?.isGone == true)
    }

    // MARK: 6. `intake/publish.json` 公众号四套样式、知乎、掘金/CSDN、小红书与图床核验

    @Test func 共用发布格式与图床上传核验() async throws {
        let file = repoRoot.appending(path: "intake/publish.json")
        let root = try #require(try JSONSerialization.jsonObject(with: Data(contentsOf: file)) as? [String: Any])
        let sampleMd = try #require(root["sampleMarkdown"] as? String)

        // 1) 公众号四种浅色主题逐一校验，且四种产出真的互不相同
        let wcSpec = try #require(root["wechat"] as? [String: Any])
        let themeNames = try #require(wcSpec["themes"] as? [String])
        let mustHave = try #require(wcSpec["mustHave"] as? [String])
        let mustLack = try #require(wcSpec["mustLack"] as? [String])

        var renderedByTheme: Set<String> = []
        for tName in themeNames {
            let theme = try #require(WeChatTheme(rawValue: tName))
            let res = NotePublisher.prepareWeChat(markdown: sampleMd, theme: theme)
            #expect(res.title == (wcSpec["expectTitle"] as? String))
            renderedByTheme.insert(res.html)
            for h in mustHave {
                #expect(res.html.contains(h), "公众号主题[\(tName)]缺少[\(h)]：\n\(res.html)")
            }
            for l in mustLack {
                #expect(!res.html.contains(l), "公众号主题[\(tName)]违反规范含[\(l)]：\n\(res.html)")
            }
            #expect(!res.html.contains("<defs"))
            #expect(!res.html.contains("<use"))
            #expect(!res.html.contains("<text"))
        }
        #expect(renderedByTheme.count == 4)

        // 2) 知乎语义 HTML
        let zhSpec = try #require(root["zhihu"] as? [String: Any])
        let zhHtml = PublishTreeWriter.renderZhihuHtml(markdown: sampleMd)
        for h in (zhSpec["mustHave"] as? [String]) ?? [] {
            #expect(zhHtml.contains(h), "知乎 HTML 缺少[\(h)]：\n\(zhHtml)")
        }
        for l in (zhSpec["mustLack"] as? [String]) ?? [] {
            #expect(!zhHtml.contains(l), "知乎 HTML 不该含[\(l)]：\n\(zhHtml)")
        }

        // 3) 小红书纯文字与掘金/CSDN 标准 Markdown
        let xhsSpec = try #require(root["xiaohongshu"] as? [String: Any])
        let xhs = PublishTreeWriter.renderXiaohongshu(markdown: sampleMd)
        #expect(xhs.title == (xhsSpec["expectTitle"] as? String))
        #expect(xhs.wordCount > 10)
        for h in (xhsSpec["mustHave"] as? [String]) ?? [] { #expect(xhs.text.contains(h)) }
        for l in (xhsSpec["mustLack"] as? [String]) ?? [] { #expect(!xhs.text.contains(l)) }

        let juejinMd = PublishTreeWriter.renderStandardMarkdown(markdown: sampleMd)
        #expect(!juejinMd.contains("secret_should_never_leak"))
        #expect(!juejinMd.contains("[[盖碗挑选]]"))
        #expect(juejinMd.contains("盖碗挑选"))

        // 4) 图床模拟传输：PicGo 部分失败检测与 S3 直传 + 匿名 GET 强制下载诊断
        struct MockTransport: Transport {
            let handler: @Sendable (HTTPRequest) throws -> HTTPReply
            func send(_ request: HTTPRequest) async throws -> HTTPReply { try handler(request) }
        }
        let png1x1 = decodeHex("89504e470d0a1a0a0000000d49484452000000010000000108060000001f15c4890000000a49444154789c63000100000500010d0a2db40000000049454e44ae426082")

        // 非本机 PicGo 默认拒绝
        let remotePicGo = ImageBedPicGoConfig(host: "192.168.1.5", port: 36677)
        await #expect(throws: Trouble.self) {
            _ = try await ImageBedClient.probePicGo(remotePicGo, transport: MockTransport { _ in HTTPReply(status: 200, headers: [:]) })
        }

        // S3 直传：检查真实 Content-Type、Cache-Control，并在匿名 GET 发现 attachment 时准确告警
        let s3Transport = MockTransport { req in
            if req.method == "PUT" {
                #expect(req.headers["content-type"] == "image/png")
                #expect(req.headers["cache-control"] == "public, max-age=31536000, immutable")
                return HTTPReply(status: 200, headers: [:])
            }
            return HTTPReply(status: 200, headers: ["content-type": "image/png", "content-disposition": "attachment"])
        }
        let s3Cfg = ImageBedS3Config(
            endpoint: "https://s3.oss-cn-hangzhou.aliyuncs.com",
            region: "cn-hangzhou",
            bucket: "tea-img",
            prefix: "2026",
            accessKeyId: "AKID",
            secretAccessKey: "SECRET",
            publicBaseUrl: "https://img.tea.example.org"
        )
        let s3Res = try await ImageBedClient.uploadToS3(imageData: png1x1, config: s3Cfg, transport: s3Transport)
        #expect(s3Res.publicUrl.hasPrefix("https://img.tea.example.org/2026/"))
        #expect(s3Res.diagnostic == .forcesAttachmentDownload)
    }

    // MARK: 7. `intake/exports.json` Word (.docx)、EPUB 3.3、PDF 补丁、静态网站与关系图

    @Test func 共用导出与关系图用例全集及正反结构校验() throws {
        let dir = try scratchDir()
        defer { try? FileManager.default.removeItem(at: dir) }

        let file = repoRoot.appending(path: "intake/exports.json")
        let root = try #require(try JSONSerialization.jsonObject(with: Data(contentsOf: file)) as? [String: Any])

        // 1) Word (.docx)
        let docxSpec = try #require(root["docx"] as? [String: Any])
        let docxMd = try #require(docxSpec["markdown"] as? String)
        let docxTitle = try #require(docxSpec["title"] as? String)
        let (docxBytes, _) = DocxExporter.export(markdown: docxMd, title: docxTitle)
        try DocxExporter.validateStructure(docxBytes)

        let docxEntries = Dictionary(uniqueKeysWithValues: try SafeZip.readEntries(from: docxBytes).map { ($0.path, $0.data) })
        for reqPart in (docxSpec["requiredParts"] as? [String]) ?? [] {
            #expect(docxEntries[reqPart] != nil, "DOCX 缺少部件：\(reqPart)")
        }
        let docXml = String(decoding: try #require(docxEntries["word/document.xml"]), as: UTF8.self)
        for h in (docxSpec["documentMustHave"] as? [String]) ?? [] {
            #expect(docXml.contains(h), "word/document.xml 缺少[\(h)]：\n\(docXml)")
        }
        for l in (docxSpec["documentMustLack"] as? [String]) ?? [] {
            #expect(!docXml.contains(l), "word/document.xml 泄露[\(l)]")
        }

        // 反例：故意调换 pPr 子元素顺序（jc 放在 pStyle 前面），校验器必须报错拦截
        var brokenDocxParts = docxEntries
        brokenDocxParts["word/document.xml"] = Data("<?xml version=\"1.0\" encoding=\"UTF-8\"?><w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body><w:p><w:pPr><w:jc w:val=\"center\"/><w:pStyle w:val=\"Normal\"/></w:pPr></w:p></w:body></w:document>".utf8)
        let brokenDocxZip = SafeZip.writeZip(brokenDocxParts.keys.sorted().map { ($0, brokenDocxParts[$0]!, true) })
        #expect(throws: ImportTrouble.self) {
            try DocxExporter.validateStructure(brokenDocxZip)
        }

        // 2) EPUB 3.3
        let epubSpec = try #require(root["epub"] as? [String: Any])
        let rawChapters = try #require(epubSpec["chapters"] as? [[String: String]])
        let epubInputs = rawChapters.map { EpubChapterInput(title: $0["title"] ?? "", markdown: $0["markdown"] ?? "") }
        let epubBytes = EpubExporter.export(
            title: epubSpec["title"] as? String ?? "",
            author: epubSpec["author"] as? String ?? "",
            chapters: epubInputs
        )
        try EpubValidator.validate(epubBytes)

        let epubEntries = Dictionary(uniqueKeysWithValues: try SafeZip.readEntries(from: epubBytes).map { ($0.path, $0.data) })
        for reqPart in (epubSpec["requiredParts"] as? [String]) ?? [] {
            #expect(epubEntries[reqPart] != nil, "EPUB 缺少部件：\(reqPart)")
        }
        if let forbid = epubSpec["forbidText"] as? String {
            for (p, d) in epubEntries {
                #expect(!String(decoding: d, as: UTF8.self).contains(forbid), "EPUB [\(p)] 泄露账号块")
            }
        }

        // 反例：把 mimetype 改成压缩存储，EPUB 结构核验器必须报错 PKG_007
        let badEpub = SafeZip.writeZip([("mimetype", Data("application/epub+zip".utf8), true)])
        #expect(throws: ImportTrouble.self) {
            try EpubValidator.validate(badEpub)
        }

        // 3) PDF 末尾增量补丁：部首字 ToUnicode 替换 + 书签大纲 + 中文语言
        let samplePdf = buildMinimalClassicPdfWithRadicalCMap()
        let patchedPdf = PdfTailPatcher.patch(
            pdfData: samplePdf,
            title: "茶学讲义",
            headings: [
                PdfOutlineHeading(level: 1, title: "一之源", pageIndex: 1, yPoints: 760),
                PdfOutlineHeading(level: 2, title: "五之煮", pageIndex: 1, yPoints: 520),
            ]
        )
        let patchedLatin = String(data: patchedPdf, encoding: .isoLatin1) ?? ""
        #expect(patchedLatin.contains("/Outlines"))
        #expect(patchedLatin.contains("/Lang (zh-CN)"))
        #expect(patchedLatin.contains("/Prev "))
        // 核验 CMap 部首字修正：康熙“⽇”(2F47)->“日”(65E5)、“⼈”(2F08)->“人”(4EBA)、“⻛”(2EDB)->“风”(98CE)
        let (fixedCMap, cmapChanged) = PdfTailPatcher.rewriteToUnicodeCMap("""
        /CIDInit /ProcSet findresource begin
        2 beginbfchar
        <0001> <2F47>
        <0002> <2EDB>
        endbfchar
        1 beginbfrange
        <0010> <0011> <2F08>
        endbfrange
        """)
        #expect(cmapChanged)
        #expect(fixedCMap.contains("<0001> <65E5>"))
        #expect(fixedCMap.contains("<0002> <98CE>"))
        #expect(fixedCMap.contains("[<4EBA> <513F>]"))

        // 4) 文件夹转静态网站
        let siteSpec = try #require(root["staticSite"] as? [String: Any])
        let siteFiles = try #require(siteSpec["files"] as? [String: String])
        let preflight = StaticSiteExporter.preflight(files: siteFiles)
        #expect(preflight.skippedPrivateOrDraft.count == 2)
        #expect(preflight.collisionRenames.count == 1)

        let outSiteDir = dir.appending(path: "site-out")
        try StaticSiteExporter.exportToDirectory(
            files: siteFiles,
            siteTitle: siteSpec["siteTitle"] as? String ?? "",
            siteUrl: siteSpec["siteUrl"] as? String ?? "",
            destinationURL: outSiteDir
        )
        for existPath in (siteSpec["mustExist"] as? [String]) ?? [] {
            #expect(FileManager.default.fileExists(atPath: outSiteDir.appending(path: existPath).path), "静态网站缺少：\(existPath)")
        }
        for notExist in (siteSpec["mustNotExist"] as? [String]) ?? [] {
            #expect(!FileManager.default.fileExists(atPath: outSiteDir.appending(path: notExist).path), "静态网站不应公开：\(notExist)")
        }
        let indexHtml = try String(contentsOf: outSiteDir.appending(path: "index.html"), encoding: .utf8)
        for needle in (siteSpec["indexHtmlMustHave"] as? [String]) ?? [] {
            #expect(indexHtml.contains(needle), "index.html 缺少编码链接[\(needle)]：\n\(indexHtml)")
        }
        if let forbidSite = siteSpec["forbidText"] as? String {
            let greenHtml = try String(contentsOf: outSiteDir.appending(path: "茶/绿茶.html"), encoding: .utf8)
            let searchDataJs = try String(contentsOf: outSiteDir.appending(path: "search-data.js"), encoding: .utf8)
            #expect(!greenHtml.contains(forbidSite))
            #expect(!searchDataJs.contains(forbidSite))
        }

        // 5) 关系图
        let graphSpec = try #require(root["graph"] as? [String: Any])
        let graphDocs = try #require(graphSpec["docs"] as? [String: String])
        let center = try #require(graphSpec["center"] as? String)
        let posFile = dir.appending(path: "graph-pos.json")

        let graph = NoteGraph(documents: graphDocs, storageFileURL: posFile)
        let hop1 = graph.neighborhood(center: center, maxHops: 1)
        #expect(hop1.nodes.map(\.path) == ((graphSpec["expectHop1Nodes"] as? [String]) ?? []).sorted())

        let hop2 = graph.neighborhood(center: center, maxHops: 2)
        #expect(hop2.nodes.map(\.path) == ((graphSpec["expectHop2Nodes"] as? [String]) ?? []).sorted())

        let full = graph.fullGraph()
        #expect(full.isolatedCount == (graphSpec["expectIsolatedCount"] as? Int))
        #expect(full.accessibleRows.count == full.nodes.count)

        let pos1 = graph.computeLayout(for: full, reduceMotion: true)
        let reopened = NoteGraph(documents: graphDocs, storageFileURL: posFile)
        let pos2 = reopened.computeLayout(for: reopened.fullGraph())
        #expect(pos1.map(\.x) == pos2.map(\.x))
        #expect(pos1.map(\.y) == pos2.map(\.y))
    }

    private func buildMinimalClassicPdfWithRadicalCMap() -> Data {
        let cmap = "/CIDInit /ProcSet findresource begin\n1 beginbfchar\n<0001> <2F47>\nendbfchar\nend\n"
        var bound = compressBound(uLong(cmap.utf8.count))
        var compressed = Data(count: Int(bound))
        _ = cmap.data(using: .utf8)!.withUnsafeBytes { src in
            compressed.withUnsafeMutableBytes { dst in
                compress2(
                    dst.bindMemory(to: Bytef.self).baseAddress!,
                    &bound,
                    src.bindMemory(to: Bytef.self).baseAddress!,
                    uLong(cmap.utf8.count),
                    Z_DEFAULT_COMPRESSION
                )
            }
        }
        compressed.count = Int(bound)

        var pdf = Data("%PDF-1.4\n".utf8)
        let off1 = pdf.count
        pdf.append(Data("1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n".utf8))
        let off2 = pdf.count
        pdf.append(Data("2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n".utf8))
        let off3 = pdf.count
        pdf.append(Data("3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] >>\nendobj\n".utf8))
        let off4 = pdf.count
        pdf.append(Data("4 0 obj\n<< /Filter /FlateDecode /Length \(compressed.count) >>\nstream\n".utf8))
        pdf.append(compressed)
        pdf.append(Data("\nendstream\nendobj\n".utf8))

        let xrefOff = pdf.count
        var xref = "xref\n0 5\n0000000000 65535 f \n"
        for off in [off1, off2, off3, off4] {
            xref += String(format: "%010d 00000 n \n", off)
        }
        xref += "trailer\n<< /Size 5 /Root 1 0 R >>\nstartxref\n\(xrefOff)\n%%EOF\n"
        pdf.append(Data(xref.utf8))
        return pdf
    }
}
