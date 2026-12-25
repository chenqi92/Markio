import Foundation
import MarkioText

// MARK: - 导入种类、清单账本、预览计划与落盘结果

public enum ImportSourceKind: String, Codable, CaseIterable, Sendable {
    case auto
    case folder
    case bear
    case obsidian
    case docx
    case lakebook
    case notion
    case enex
    case siyuan
    case flomo
    case weread
    case logseq
    case roam
}

public struct ImportWarning: Equatable, Codable, Sendable {
    public var docTitle: String
    public var detail: String

    public init(docTitle: String, detail: String) {
        (self.docTitle, self.detail) = (docTitle, detail)
    }
}

public struct ImportAttachmentDraft: Equatable, Sendable {
    public var relativePath: String
    public var data: Data
    public var contentHash: String

    public init(relativePath: String, data: Data) {
        self.relativePath = relativePath
        self.data = data
        self.contentHash = Digest.hex(data)
    }
}

public struct ImportDocDraft: Equatable, Sendable {
    public var sourceId: String
    public var sourceHash: String
    public var relativePath: String
    public var title: String
    public var markdown: String
    public var modified: Date?

    public init(
        sourceId: String,
        sourceHash: String? = nil,
        relativePath: String,
        title: String,
        markdown: String,
        modified: Date? = nil
    ) {
        self.sourceId = sourceId
        self.sourceHash = sourceHash ?? Digest.hex(Data(markdown.utf8))
        self.relativePath = relativePath
        self.title = title
        self.markdown = markdown
        self.modified = modified
    }
}

public struct ImportPlan: Equatable, Sendable {
    public var kind: ImportSourceKind
    public var targetFolder: String
    public var docs: [ImportDocDraft]
    public var attachments: [ImportAttachmentDraft]
    public var warnings: [ImportWarning]
    /// 碰到 `.opml` 订阅源清单时直接转交订阅引擎处理。
    public var detectedOpml: String?
    /// 碰到 `.doc`、印象 `.notes`、Logseq `db.sqlite`、OneNote `.one` 时直接说明怎么导，不建空文档。
    public var rejectedReason: String?

    public var docsCount: Int { docs.count }
    public var attachmentsCount: Int { attachments.count }

    public init(
        kind: ImportSourceKind,
        targetFolder: String = "",
        docs: [ImportDocDraft] = [],
        attachments: [ImportAttachmentDraft] = [],
        warnings: [ImportWarning] = [],
        detectedOpml: String? = nil,
        rejectedReason: String? = nil
    ) {
        self.kind = kind
        self.targetFolder = targetFolder
        self.docs = docs
        self.attachments = attachments
        self.warnings = warnings
        self.detectedOpml = detectedOpml
        self.rejectedReason = rejectedReason
    }
}

public struct ImportLedgerEntry: Codable, Equatable, Sendable {
    public var key: String
    public var path: String
    public var sourceHash: String
    public var writtenHash: String

    public init(key: String, path: String, sourceHash: String, writtenHash: String) {
        (self.key, self.path, self.sourceHash, self.writtenHash) = (key, path, sourceHash, writtenHash)
    }
}

public final class ImportLedger: @unchecked Sendable {
    private let fileURL: URL?
    private let lock = NSLock()
    private var entries: [String: ImportLedgerEntry] = [:]

    public init(fileURL: URL? = nil) {
        self.fileURL = fileURL
        if let url = fileURL, let raw = try? Data(contentsOf: url),
           let decoded = try? JSONDecoder().decode([String: ImportLedgerEntry].self, from: raw) {
            self.entries = decoded
        }
    }

    public static func makeKey(kind: ImportSourceKind, sourceId: String) -> String {
        "\(kind.rawValue)|\(sourceId)"
    }

    public func lookup(kind: ImportSourceKind, sourceId: String) -> ImportLedgerEntry? {
        let k = Self.makeKey(kind: kind, sourceId: sourceId)
        return lock.withLock { entries[k] }
    }

    public func allEntries(for kind: ImportSourceKind) -> [ImportLedgerEntry] {
        let prefix = "\(kind.rawValue)|"
        return lock.withLock { entries.values.filter { $0.key.hasPrefix(prefix) } }
    }

    public func record(kind: ImportSourceKind, sourceId: String, path: String, sourceHash: String, writtenHash: String) {
        let k = Self.makeKey(kind: kind, sourceId: sourceId)
        lock.withLock {
            entries[k] = ImportLedgerEntry(key: k, path: path, sourceHash: sourceHash, writtenHash: writtenHash)
        }
    }

    public func save() {
        guard let url = fileURL else { return }
        let snapshot = lock.withLock { entries }
        if let encoded = try? JSONEncoder().encode(snapshot) {
            try? FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
            try? encoded.write(to: url, options: .atomic)
        }
    }
}

public struct ImportOutcome: Equatable, Sendable {
    public var writtenCount = 0
    public var updatedCount = 0
    public var skippedUnchangedCount = 0
    public var conflictBesideCount = 0
    public var attachmentsWrittenCount = 0
    public var reportPath: String?
    /// 本批新增的文件相对路径清单，点底部“撤销”时整批移入回收站。
    public var batchCreatedPaths: [String] = []
    public var wasCancelled = false
    public var stoppedError: String?

    public init() {}
}

/// 抽象目标写入器（既能接真实的 `Library` / `WritableFolder`，也能在高速内存测试中模拟磁盘满与中途取消）。
public protocol ImportSink {
    func readExisting(_ path: String) -> Data?
    /// 写入新文件或覆盖未改过的旧文件（`isUpdate` 为真时旧版已留进以前的版本）。
    func write(_ data: Data, at path: String, isUpdate: Bool) throws
    func deleteHalfWritten(_ path: String)
}

public final class MemoryImportSink: ImportSink, @unchecked Sendable {
    public var files: [String: Data] = [:]
    public var historySnapshots: [String: [Data]] = [:]
    public var failAfterWrites: Int?
    private var writesSoFar = 0

    public init(initial: [String: Data] = [:], failAfterWrites: Int? = nil) {
        self.files = initial
        self.failAfterWrites = failAfterWrites
    }

    public func readExisting(_ path: String) -> Data? { files[path] }

    public func write(_ data: Data, at path: String, isUpdate: Bool) throws {
        if let limit = failAfterWrites, writesSoFar >= limit {
            throw ImportTrouble.diskFull("磁盘空间不足")
        }
        writesSoFar += 1
        if isUpdate, let prev = files[path] {
            historySnapshots[path, default: []].append(prev)
        }
        files[path] = data
    }

    public func deleteHalfWritten(_ path: String) {
        files.removeValue(forKey: path)
    }
}

// MARK: - 主导入引擎

public enum NoteImporter {
    public struct Input: Sendable {
        public var kind: ImportSourceKind
        public var targetFolder: String
        public var fileName: String
        public var rawData: Data?
        public var entries: [ArchiveEntry]?
        public var enexPassphrase: String?
        public var includeBearTrashed: Bool

        public init(
            kind: ImportSourceKind = .auto,
            targetFolder: String = "",
            fileName: String = "",
            rawData: Data? = nil,
            entries: [ArchiveEntry]? = nil,
            enexPassphrase: String? = nil,
            includeBearTrashed: Bool = false
        ) {
            self.kind = kind
            self.targetFolder = targetFolder
            self.fileName = fileName
            self.rawData = rawData
            self.entries = entries
            self.enexPassphrase = enexPassphrase
            self.includeBearTrashed = includeBearTrashed
        }
    }

    // MARK: 第一步：先看后做（生成预览单子，不落地任何文件）

    public static func preview(_ input: Input) throws -> ImportPlan {
        let lowerName = input.fileName.lowercased()

        // 1. 提前识别明确不做、需要给出一句导出指引的格式
        if let data = input.rawData {
            if data.starts(with: [0xD0, 0xCF, 0x11, 0xE0]) {
                return ImportPlan(
                    kind: .docx,
                    targetFolder: input.targetFolder,
                    rejectedReason: "这是旧版 .doc / .wps 或加密文档，请先在原软件里另存为 .docx 再导入。"
                )
            }
            if lowerName.hasSuffix(".one") || lowerName.hasSuffix(".onepkg") {
                return ImportPlan(
                    kind: .folder,
                    targetFolder: input.targetFolder,
                    rejectedReason: "OneNote 原生包暂不直接解析，请在 OneNote 里导出为 .docx 再导入。"
                )
            }
            if lowerName.hasSuffix(".notes") || (data.count < 2_000_000 && String(decoding: data.prefix(4096), as: UTF8.self).contains("encoding=\"base64:aes\"")) {
                return ImportPlan(
                    kind: .enex,
                    targetFolder: input.targetFolder,
                    rejectedReason: "印象笔记 .notes 正文已加密，请在印象笔记里改成导出 .enex 或 HTML 再导入。"
                )
            }
        }
        if let entries = input.entries, entries.contains(where: { Paths.name($0.path).lowercased() == "db.sqlite" }) {
            return ImportPlan(
                kind: .logseq,
                targetFolder: input.targetFolder,
                rejectedReason: "这是 Logseq 数据库版，请先在 Logseq 里“导出 > 标准 Markdown”，再按文件夹导入。"
            )
        }

        // 2. 解开外层容器（若是单文件如 .enex / .txt / .md / .opml 则保留 rawData）
        let unpackedEntries: [ArchiveEntry]
        if let given = input.entries {
            unpackedEntries = try sanitizeProvidedEntries(given)
        } else if let raw = input.rawData {
            if lowerName.hasSuffix(".lakebook") || lowerName.hasSuffix(".tar.gz") || lowerName.hasSuffix(".tgz") || SafeTar.isGzip(raw) {
                unpackedEntries = try SafeTar.read(raw)
            } else if SafeZip.isZip(raw) {
                unpackedEntries = try SafeZip.read(raw)
            } else {
                unpackedEntries = []
            }
        } else {
            unpackedEntries = []
        }

        let resolvedKind = resolveKind(requested: input.kind, fileName: lowerName, rawData: input.rawData, entries: unpackedEntries)

        switch resolvedKind {
        case .docx:
            return try parseDocx(entries: unpackedEntries, fileName: input.fileName, targetFolder: input.targetFolder)
        case .bear:
            return parseBearAndTextBundle(entries: unpackedEntries, targetFolder: input.targetFolder, includeTrashed: input.includeBearTrashed)
        case .obsidian:
            return parseObsidian(entries: unpackedEntries, targetFolder: input.targetFolder)
        case .lakebook:
            return parseLakebook(entries: unpackedEntries, targetFolder: input.targetFolder)
        case .notion:
            return try parseNotion(outerEntries: unpackedEntries, targetFolder: input.targetFolder)
        case .enex:
            let xmlText = input.rawData.map { WebCharset.decode($0).text } ?? unpackedEntries.first.map { WebCharset.decode($0.data).text } ?? ""
            if xmlText.contains("encoding=\"base64:aes\"") || xmlText.contains("<yinxiang-export") {
                return ImportPlan(kind: .enex, targetFolder: input.targetFolder, rejectedReason: "印象笔记 .notes 正文已加密，请在印象笔记里改成导出 .enex 或 HTML 再导入。")
            }
            return parseEnex(xml: xmlText, passphrase: input.enexPassphrase, targetFolder: input.targetFolder)
        case .siyuan:
            return parseSiYuan(entries: unpackedEntries, targetFolder: input.targetFolder)
        case .flomo:
            return parseFlomo(entries: unpackedEntries, targetFolder: input.targetFolder)
        case .weread:
            let rawText = input.rawData.map { WebCharset.decode($0).text } ?? unpackedEntries.first.map { WebCharset.decode($0.data).text } ?? ""
            return parseWeRead(text: rawText, targetFolder: input.targetFolder)
        case .logseq:
            return parseLogseq(entries: unpackedEntries, targetFolder: input.targetFolder)
        case .roam:
            let jsonData = unpackedEntries.first(where: { $0.path.lowercased().hasSuffix(".json") })?.data ?? input.rawData ?? Data()
            return parseRoam(jsonData: jsonData, targetFolder: input.targetFolder)
        case .folder, .auto:
            if unpackedEntries.isEmpty, let raw = input.rawData {
                let singleName = input.fileName.isEmpty ? "导入笔记.md" : input.fileName
                if singleName.lowercased().hasSuffix(".opml") {
                    let opml = WebCharset.decode(raw).text
                    if opml.lowercased().contains("xmlurl") {
                        return ImportPlan(kind: .folder, targetFolder: input.targetFolder, detectedOpml: opml)
                    }
                }
                return parseGenericEntries([ArchiveEntry(path: singleName, data: raw)], targetFolder: input.targetFolder)
            }
            return parseGenericEntries(unpackedEntries, targetFolder: input.targetFolder)
        }
    }

    // MARK: 第二步：按清单幂等落盘（支持增量更新、双边冲突另存、中途取消清理半篇、磁盘满保留已完成、生成导入记录与整批撤销）

    public static func execute(
        _ plan: ImportPlan,
        into sink: any ImportSink,
        ledger: ImportLedger,
        isCancelled: () -> Bool = { false }
    ) -> ImportOutcome {
        var outcome = ImportOutcome()
        if let rejected = plan.rejectedReason {
            outcome.stoppedError = rejected
            return outcome
        }

        let baseFolder = plan.targetFolder.trimmingCharacters(in: CharacterSet(charactersIn: "/"))
        func fullPath(_ rel: String) -> String {
            let cleanRel = rel.trimmingCharacters(in: CharacterSet(charactersIn: "/"))
            return baseFolder.isEmpty ? cleanRel : "\(baseFolder)/\(cleanRel)"
        }

        var runtimeWarnings = plan.warnings
        let seenSourceKeys = Set(plan.docs.map { ImportLedger.makeKey(kind: plan.kind, sourceId: $0.sourceId) })
        let disappearedCount = ledger.allEntries(for: plan.kind).filter { !seenSourceKeys.contains($0.key) }.count
        if disappearedCount > 0 {
            runtimeWarnings.append(ImportWarning(docTitle: "来源变更", detail: "原来源里少了 \(disappearedCount) 篇，本地已保留未删"))
        }

        // 1. 先按内容散列去重落盘附件
        var writtenHashToPath: [String: String] = [:]
        for att in plan.attachments {
            if isCancelled() {
                outcome.wasCancelled = true
                return outcome
            }
            let dest = fullPath(att.relativePath)
            if let existing = sink.readExisting(dest), Digest.hex(existing) == att.contentHash {
                writtenHashToPath[att.contentHash] = dest
                continue
            }
            do {
                try sink.write(att.data, at: dest, isUpdate: false)
                writtenHashToPath[att.contentHash] = dest
                outcome.attachmentsWrittenCount += 1
                outcome.batchCreatedPaths.append(dest)
            } catch let ImportTrouble.diskFull(msg) {
                sink.deleteHalfWritten(dest)
                outcome.stoppedError = "\(msg)：停在附件 \(dest)，前面写好的已保留"
                return outcome
            } catch {
                sink.deleteHalfWritten(dest)
                outcome.stoppedError = error.localizedDescription
                return outcome
            }
        }

        // 2. 逐篇核对导入账本并写出文档
        var allocatedPaths = Set<String>()
        for doc in plan.docs {
            if isCancelled() {
                outcome.wasCancelled = true
                break
            }
            let prev = ledger.lookup(kind: plan.kind, sourceId: doc.sourceId)
            let desiredPath = fullPath(doc.relativePath)

            if let prev {
                if prev.sourceHash == doc.sourceHash, sink.readExisting(prev.path) != nil {
                    outcome.skippedUnchangedCount += 1
                    allocatedPaths.insert(prev.path.lowercased())
                    continue
                }
                if let currentBytes = sink.readExisting(prev.path) {
                    let currentLocalHash = Digest.hex(currentBytes)
                    if currentLocalHash == prev.writtenHash {
                        // 来源变了、本地没改过 -> 原地更新（旧版进历史）
                        let outBytes = Data(doc.markdown.utf8)
                        do {
                            try sink.write(outBytes, at: prev.path, isUpdate: true)
                            if isCancelled() {
                                // 取消发生在当前篇写出中途时撤回半篇
                                try? sink.write(currentBytes, at: prev.path, isUpdate: false)
                                outcome.wasCancelled = true
                                break
                            }
                            ledger.record(kind: plan.kind, sourceId: doc.sourceId, path: prev.path, sourceHash: doc.sourceHash, writtenHash: Digest.hex(outBytes))
                            outcome.updatedCount += 1
                            allocatedPaths.insert(prev.path.lowercased())
                            continue
                        } catch {
                            outcome.stoppedError = "写入 \(prev.path) 时出错（\(error.localizedDescription)），前面写好的已保留"
                            break
                        }
                    } else {
                        // 两边都改过 -> 不盖本地，旁边另放一篇“甲（重新导入）.md”并记入导入记录
                        let beside = uniqueNonCollidingPath(besidePath(for: prev.path), sink: sink, allocated: &allocatedPaths)
                        let outBytes = Data(doc.markdown.utf8)
                        do {
                            try sink.write(outBytes, at: beside, isUpdate: false)
                            if isCancelled() {
                                sink.deleteHalfWritten(beside)
                                outcome.wasCancelled = true
                                break
                            }
                            ledger.record(kind: plan.kind, sourceId: doc.sourceId, path: beside, sourceHash: doc.sourceHash, writtenHash: Digest.hex(outBytes))
                            outcome.conflictBesideCount += 1
                            outcome.batchCreatedPaths.append(beside)
                            runtimeWarnings.append(ImportWarning(docTitle: doc.title, detail: "来源与本地都改过，已另存为 \(beside)"))
                            continue
                        } catch {
                            sink.deleteHalfWritten(beside)
                            outcome.stoppedError = "写入 \(beside) 时出错（\(error.localizedDescription)），前面写好的已保留"
                            break
                        }
                    }
                }
            }

            // 全新导入（决不覆盖已有同名文件，大小写不敏感避让）
            let finalPath = uniqueNonCollidingPath(desiredPath, sink: sink, allocated: &allocatedPaths)
            let outBytes = Data(doc.markdown.utf8)
            do {
                try sink.write(outBytes, at: finalPath, isUpdate: false)
                if isCancelled() {
                    sink.deleteHalfWritten(finalPath)
                    outcome.wasCancelled = true
                    break
                }
                ledger.record(kind: plan.kind, sourceId: doc.sourceId, path: finalPath, sourceHash: doc.sourceHash, writtenHash: Digest.hex(outBytes))
                outcome.writtenCount += 1
                outcome.batchCreatedPaths.append(finalPath)
            } catch {
                sink.deleteHalfWritten(finalPath)
                outcome.stoppedError = "磁盘满或写入失败（停在第 \(outcome.writtenCount + 1) 篇 \(finalPath)），前面写好的已保留"
                break
            }
        }

        // 3. 带不过来的特性、冲突或跳过情况一律写成《导入记录.md》，绝不悄悄丢
        if !runtimeWarnings.isEmpty || outcome.conflictBesideCount > 0 {
            let reportRel = fullPath("导入记录.md")
            let reportDest = uniqueNonCollidingPath(reportRel, sink: sink, allocated: &allocatedPaths)
            let reportMd = buildImportReportMarkdown(kind: plan.kind, outcome: outcome, warnings: runtimeWarnings)
            if (try? sink.write(Data(reportMd.utf8), at: reportDest, isUpdate: false)) != nil {
                outcome.reportPath = reportDest
                outcome.batchCreatedPaths.append(reportDest)
            }
        }

        ledger.save()
        return outcome
    }

    private static func besidePath(for path: String) -> String {
        let dir = Paths.folder(path)
        let stem = Paths.stem(path)
        let file = "\(stem)（重新导入）.md"
        return dir.isEmpty ? file : "\(dir)/\(file)"
    }

    private static func uniqueNonCollidingPath(_ desired: String, sink: any ImportSink, allocated: inout Set<String>) -> String {
        let dir = Paths.folder(desired)
        let name = Paths.name(desired)
        let dot = name.lastIndex(of: ".")
        let stem = dot.map { String(name[..<$0]) } ?? name
        let ext = dot.map { String(name[$0...]) } ?? ""
        var candidate = desired
        var n = 2
        while allocated.contains(candidate.lowercased()) || sink.readExisting(candidate) != nil {
            let numbered = "\(stem) \(n)\(ext)"
            candidate = dir.isEmpty ? numbered : "\(dir)/\(numbered)"
            n += 1
        }
        allocated.insert(candidate.lowercased())
        return candidate
    }

    private static func buildImportReportMarkdown(kind: ImportSourceKind, outcome: ImportOutcome, warnings: [ImportWarning]) -> String {
        var lines: [String] = [
            "# 导入记录",
            "",
            "- 来源类型：\(kind.rawValue)",
            "- 新增文档：\(outcome.writtenCount) 篇，更新：\(outcome.updatedCount) 篇，未变跳过：\(outcome.skippedUnchangedCount) 篇，双边改动另存：\(outcome.conflictBesideCount) 篇，附件：\(outcome.attachmentsWrittenCount) 个",
            "",
            "## 未能原样带入或需留意的项目",
            "",
        ]
        var grouped: [String: [String]] = [:]
        var order: [String] = []
        for w in warnings {
            if grouped[w.docTitle] == nil { order.append(w.docTitle) }
            if !(grouped[w.docTitle]?.contains(w.detail) ?? false) {
                grouped[w.docTitle, default: []].append(w.detail)
            }
        }
        for title in order {
            let details = (grouped[title] ?? []).joined(separator: "；")
            lines.append("- [[\(ImportNames.cleanSegment(title))|\(title)]]：\(details)")
        }
        lines.append("")
        return lines.joined(separator: "\n")
    }

    // MARK: 来源自动识别

    private static func sanitizeProvidedEntries(_ entries: [ArchiveEntry]) throws -> [ArchiveEntry] {
        var out: [ArchiveEntry] = []
        out.reserveCapacity(entries.count)
        for e in entries {
            if let clean = try ImportNames.sanitizeArchivePath(e.path) {
                out.append(ArchiveEntry(path: clean, data: e.data, modified: e.modified))
            }
        }
        return out
    }

    private static func resolveKind(requested: ImportSourceKind, fileName: String, rawData: Data?, entries: [ArchiveEntry]) -> ImportSourceKind {
        if requested != .auto { return requested }
        if fileName.hasSuffix(".docx") || entries.contains(where: { $0.path == "word/document.xml" }) { return .docx }
        if fileName.hasSuffix(".bear2bk") || fileName.hasSuffix(".bearnote") || fileName.hasSuffix(".textpack")
            || entries.contains(where: { $0.path.lowercased().contains(".textbundle/info.json") || $0.path.lowercased() == "info.json" }) {
            return .bear
        }
        if fileName.hasSuffix(".lakebook") || entries.contains(where: { $0.path.hasSuffix("$meta.json") }) { return .lakebook }
        if fileName.hasSuffix(".enex") || fileName.hasSuffix(".notes") { return .enex }
        if fileName.hasSuffix(".sy.zip") || entries.contains(where: { $0.path.lowercased().hasSuffix(".sy") }) { return .siyuan }
        if entries.contains(where: { $0.path.hasPrefix("logseq/") || $0.path.contains("___") }) { return .logseq }
        if entries.contains(where: { $0.path.hasPrefix(".obsidian/") || $0.path.lowercased().hasSuffix(".canvas") }) { return .obsidian }
        if entries.contains(where: { $0.path.hasPrefix("Export-") && ($0.path.hasSuffix(".zip") || $0.path.contains("/")) })
            || entries.contains(where: { notionUuidSplit(Paths.name($0.path)) != nil }) {
            return .notion
        }
        if entries.contains(where: { $0.path.lowercased().contains("flomo") && $0.path.lowercased().hasSuffix(".html") }) {
            return .flomo
        }
        if fileName.hasSuffix(".json") || (entries.count == 1 && entries[0].path.lowercased().hasSuffix(".json")) {
            let sample = String(decoding: (entries.first?.data ?? rawData ?? Data()).prefix(512), as: UTF8.self)
            if sample.contains("\"children\"") && (sample.contains("\"uid\"") || sample.contains("\"create-time\"")) {
                return .roam
            }
        }
        if let rawData {
            let head = WebCharset.decode(rawData.prefix(1024)).text
            if head.contains("<en-export") { return .enex }
            if head.contains("◆ ") && head.contains(">>") { return .weread }
        }
        return .folder
    }

    // MARK: 1. 通用文件夹 / Markdown / 飞书编码链接 / Apple Notes / FreeMind .mm / HTML

    private static func parseGenericEntries(_ entries: [ArchiveEntry], targetFolder: String) -> ImportPlan {
        var docs: [ImportDocDraft] = []
        var attachments: [ImportAttachmentDraft] = []
        var warnings: [ImportWarning] = []
        var attachmentMap: [String: String] = [:] // 原路径 -> 新附件相对路径
        var hashToAttPath: [String: String] = [:]

        // 第一遍：收集非文档附件，放进对应文件夹下的 `附件/`
        for entry in entries {
            let ext = Paths.ext(entry.path).lowercased()
            let isDocExt = ["md", "markdown", "txt", "html", "htm", "mm", "opml"].contains(ext)
            if !isDocExt {
                let hash = Digest.hex(entry.data)
                let parentDir = stripAttachmentsFolder(Paths.folder(entry.path))
                let attRel: String
                if let reused = hashToAttPath[hash] {
                    attRel = reused
                } else {
                    let cleanName = ImportNames.cleanSegment(Paths.stem(entry.path)) + (ext.isEmpty ? "" : ".\(ext)")
                    attRel = parentDir.isEmpty ? "附件/\(cleanName)" : "\(parentDir)/附件/\(cleanName)"
                    hashToAttPath[hash] = attRel
                    attachments.append(ImportAttachmentDraft(relativePath: attRel, data: entry.data))
                }
                attachmentMap[entry.path] = attRel
            }
        }

        // 第二遍：转换文档与改写附件路径
        for entry in entries {
            let ext = Paths.ext(entry.path).lowercased()
            guard ["md", "markdown", "txt", "html", "htm", "mm"].contains(ext) else { continue }
            let rawText = WebCharset.decode(entry.data).text
            let folderParts = Paths.folder(entry.path).split(separator: "/").map(String.init)
            let title = Paths.stem(entry.path)
            let relPath = ImportNames.cleanRelativeDocPath(folderParts, title: title)

            var md: String
            switch ext {
            case "html", "htm":
                let conv = HtmlPaste.convert(rawText)
                md = conv.markdown
                if conv.mergedCells > 0 {
                    warnings.append(ImportWarning(docTitle: title, detail: "表格含 \(conv.mergedCells) 处合并单元格，值已放左上格"))
                }
            case "mm":
                md = convertFreeMindXml(rawText, fallbackTitle: title)
            default:
                md = fixFeishuEncodedLinks(rawText)
            }
            md = rewriteAttachmentReferences(in: md, docFolder: Paths.folder(entry.path), attachmentMap: attachmentMap)
            docs.append(ImportDocDraft(
                sourceId: entry.path,
                sourceHash: Digest.hex(entry.data),
                relativePath: relPath,
                title: title,
                markdown: md,
                modified: entry.modified
            ))
        }
        return ImportPlan(kind: .folder, targetFolder: targetFolder, docs: docs, attachments: attachments, warnings: warnings)
    }

    private static func stripAttachmentsFolder(_ folder: String) -> String {
        let parts = folder.split(separator: "/").map(String.init)
        if let last = parts.last, ["attachments", "assets", "media", "files"].contains(last.lowercased()) {
            return parts.dropLast().joined(separator: "/")
        }
        return folder
    }

    private static func fixFeishuEncodedLinks(_ md: String) -> String {
        guard md.contains("https%3A%2F%2F") || md.contains("http%3A%2F%2F") else { return md }
        let pattern = #"(\]\()https?%3A%2F%2F[^)\s]+"#
        guard let rx = try? NSRegularExpression(pattern: pattern, options: [.caseInsensitive]) else { return md }
        let matches = rx.matches(in: md, range: NSRange(md.startIndex..., in: md))
        var out = md
        for m in matches.reversed() {
            guard let r = Range(m.range, in: out) else { continue }
            let raw = String(out[r])
            let urlPart = String(raw.dropFirst(2))
            if let decoded = urlPart.removingPercentEncoding {
                out.replaceSubrange(r, with: "](\(decoded)")
            }
        }
        return out
    }

    private static func rewriteAttachmentReferences(in md: String, docFolder: String, attachmentMap: [String: String]) -> String {
        if attachmentMap.isEmpty { return md }
        var out = md
        for (origPath, newPath) in attachmentMap {
            let relFromDoc: String
            if !docFolder.isEmpty && origPath.hasPrefix(docFolder + "/") {
                relFromDoc = String(origPath.dropFirst(docFolder.count + 1))
            } else {
                relFromDoc = origPath
            }
            let newRel: String
            if !docFolder.isEmpty && newPath.hasPrefix(docFolder + "/") {
                newRel = String(newPath.dropFirst(docFolder.count + 1))
            } else {
                newRel = newPath
            }
            out = out.replacingOccurrences(of: "](\(relFromDoc))", with: "](\(newRel))")
            if let encoded = relFromDoc.addingPercentEncoding(withAllowedCharacters: .urlPathAllowed) {
                out = out.replacingOccurrences(of: "](\(encoded))", with: "](\(newRel))")
            }
        }
        return out
    }

    private static func convertFreeMindXml(_ xml: String, fallbackTitle: String) -> String {
        // 轻量扫描 `<node TEXT="...">` 层级：根节点作 `# 标题`，第二层 `##`，更深层 `- ` 列表
        var lines: [String] = []
        var depth = 0
        var i = xml.startIndex
        while i < xml.endIndex {
            guard let lt = xml[i...].firstIndex(of: "<") else { break }
            guard let gt = xml[lt...].firstIndex(of: ">") else { break }
            let tagBody = String(xml[xml.index(after: lt)..<gt]).trimmingCharacters(in: .whitespacesAndNewlines)
            i = xml.index(after: gt)
            if tagBody.lowercased().hasPrefix("/node") {
                depth = max(0, depth - 1)
                continue
            }
            if tagBody.lowercased().hasPrefix("node") {
                let isSelfClosing = tagBody.hasSuffix("/")
                let text = extractXmlAttr(tagBody, name: "TEXT") ?? ""
                let decoded = decodeXmlEntities(text).trimmingCharacters(in: .whitespacesAndNewlines)
                if !decoded.isEmpty {
                    if depth == 0 {
                        lines.append("# \(decoded)")
                        lines.append("")
                    } else if depth == 1 {
                        lines.append("## \(decoded)")
                        lines.append("")
                    } else {
                        let indent = String(repeating: "  ", count: depth - 2)
                        lines.append("\(indent)- \(decoded)")
                    }
                }
                if !isSelfClosing { depth += 1 }
            }
        }
        if lines.isEmpty { return "# \(fallbackTitle)\n" }
        return lines.joined(separator: "\n").trimmingCharacters(in: .whitespacesAndNewlines) + "\n"
    }

    // MARK: 2. Bear (.bear2bk / .bearnote) 与 TextBundle / TextPack

    private static func parseBearAndTextBundle(entries: [ArchiveEntry], targetFolder: String, includeTrashed: Bool) -> ImportPlan {
        // 按 `.textbundle/` 分组（若直接就是单层 info.json + text.md，组名为 ""）
        var bundles: [String: [String: ArchiveEntry]] = [:]
        for entry in entries {
            if let range = entry.path.range(of: ".textbundle/", options: .caseInsensitive) {
                let bundlePrefix = String(entry.path[..<range.lowerBound])
                let inner = String(entry.path[range.upperBound...])
                bundles[bundlePrefix, default: [:]][inner] = entry
            } else if !entry.path.hasSuffix("tags.json") {
                bundles["笔记", default: [:]][entry.path] = entry
            }
        }

        var docs: [ImportDocDraft] = []
        var attachments: [ImportAttachmentDraft] = []
        var warnings: [ImportWarning] = []
        var hashToAtt: [String: String] = [:]
        var trashedSkipped = 0

        for bundleKey in bundles.keys.sorted() {
            let files = bundles[bundleKey]!
            let bundleTitle = Paths.name(bundleKey)
            let infoJson = files["info.json"].flatMap { try? JSONSerialization.jsonObject(with: $0.data) as? [String: Any] }
            let bearMeta = infoJson?["net.shinyfrog.bear"] as? [String: Any]

            let uniqueId = (bearMeta?["uniqueIdentifier"] as? String) ?? bundleKey
            let isPinned = (bearMeta?["pinned"] as? Int ?? 0) != 0 || (bearMeta?["pinned"] as? Bool ?? false)
            let isArchived = (bearMeta?["archived"] as? Int ?? 0) != 0 || (bearMeta?["archived"] as? Bool ?? false)
            let isTrashed = (bearMeta?["trashed"] as? Int ?? 0) != 0 || (bearMeta?["trashed"] as? Bool ?? false)
            let isEncrypted = (bearMeta?["encrypted"] as? Int ?? 0) != 0 || (bearMeta?["encrypted"] as? Bool ?? false)
            let created = bearMeta?["creationDate"] as? String
            let updated = bearMeta?["modificationDate"] as? String
            let bearTags = bearMeta?["tags"] as? [String] ?? []

            if isTrashed && !includeTrashed {
                trashedSkipped += 1
                continue
            }

            let textEntry = files.first { k, _ in k.lowercased().hasPrefix("text.") && !k.contains("/") }?.value
            let rawBytes = textEntry?.data ?? Data()

            // 关键红线：加密且 0 字节绝不生成空文档！
            if isEncrypted && rawBytes.isEmpty {
                warnings.append(ImportWarning(docTitle: bundleTitle, detail: "在 Bear 中已加密（备份里正文为 0 字节），请先在 Bear 解锁后再备份导入"))
                continue
            }

            var md = WebCharset.decode(rawBytes).text
            let subFolders = isArchived ? ["归档"] : []
            let attFolderPrefix = isArchived ? "归档/附件" : "附件"

            // 处理 assets/*
            for (innerPath, attEntry) in files where innerPath.lowercased().hasPrefix("assets/") {
                let fileName = ImportNames.cleanSegment(Paths.stem(innerPath)) + (Paths.ext(innerPath).isEmpty ? "" : ".\(Paths.ext(innerPath))")
                let hash = Digest.hex(attEntry.data)
                let savedRel: String
                if let existing = hashToAtt[hash] {
                    savedRel = existing
                } else {
                    savedRel = "\(attFolderPrefix)/\(fileName)"
                    hashToAtt[hash] = savedRel
                    attachments.append(ImportAttachmentDraft(relativePath: savedRel, data: attEntry.data))
                }
                let localRef = isArchived ? "附件/\(Paths.name(savedRel))" : savedRel
                // `![](assets/x.png)<!-- {"width":300} -->` -> `![|300](附件/x.png)`
                let escapedInner = NSRegularExpression.escapedPattern(for: innerPath)
                let widthPat = #"!\[([^\]]*)\]\("# + escapedInner + #"\)\s*<!--\s*\{\s*"width"\s*:\s*(\d+)[^}]*\}\s*-->"#
                if let rx = try? NSRegularExpression(pattern: widthPat) {
                    md = rx.stringByReplacingMatches(
                        in: md,
                        range: NSRange(md.startIndex..., in: md),
                        withTemplate: "![$1|$2](\(localRef))"
                    )
                }
                md = md.replacingOccurrences(of: "](\(innerPath))", with: "](\(localRef))")
                if let enc = innerPath.addingPercentEncoding(withAllowedCharacters: .urlPathAllowed) {
                    md = md.replacingOccurrences(of: "](\(enc))", with: "](\(localRef))")
                }
            }

            md = transformBearMarkdown(md)
            md = attachFrontMatter(
                to: md,
                pinned: isPinned,
                created: created,
                updated: updated,
                tags: bearTags
            )

            let relPath = ImportNames.cleanRelativeDocPath(subFolders, title: bundleTitle)
            docs.append(ImportDocDraft(
                sourceId: uniqueId,
                sourceHash: Digest.hex(rawBytes),
                relativePath: relPath,
                title: bundleTitle,
                markdown: md
            ))
        }

        if trashedSkipped > 0 {
            warnings.append(ImportWarning(docTitle: "Bear 回收站", detail: "已默认跳过回收站里的 \(trashedSkipped) 篇笔记"))
        }
        return ImportPlan(kind: .bear, targetFolder: targetFolder, docs: docs, attachments: attachments, warnings: warnings)
    }

    private static func transformBearMarkdown(_ src: String) -> String {
        var out = src
        // 1. `#two words#` 多词闭合标签 -> `#two-words`
        if let tagRx = try? NSRegularExpression(pattern: #"(?<!\S)#([^\s#][^#\n]*?\s+[^#\n]*?)#"#) {
            let matches = tagRx.matches(in: out, range: NSRange(out.startIndex..., in: out))
            for m in matches.reversed() {
                if let full = Range(m.range, in: out), let inner = Range(m.range(at: 1), in: out) {
                    let hyphenated = out[inner].split(whereSeparator: \.isWhitespace).joined(separator: "-")
                    out.replaceSubrange(full, with: "#\(hyphenated)")
                }
            }
        }
        // 2. 单波浪线 `~下划线~` -> `<u>下划线</u>`，保持双波浪线 `~~删除~~` 不动
        if let uRx = try? NSRegularExpression(pattern: #"(?<!~)~([^~\n]+)~(?!~)"#) {
            out = uRx.stringByReplacingMatches(in: out, range: NSRange(out.startIndex..., in: out), withTemplate: "<u>$1</u>")
        }
        // 3. 表格前若没有空行则补一行空行
        let lines = out.components(separatedBy: "\n")
        var fixedLines: [String] = []
        for (idx, line) in lines.enumerated() {
            let trimmed = line.trimmingCharacters(in: .whitespaces)
            if trimmed.hasPrefix("|"), idx > 0 {
                let prev = lines[idx - 1].trimmingCharacters(in: .whitespaces)
                if !prev.isEmpty && !prev.hasPrefix("|") {
                    fixedLines.append("")
                }
            }
            fixedLines.append(line)
        }
        return fixedLines.joined(separator: "\n")
    }

    // MARK: 3. Obsidian 文件夹导入（`.canvas` 转文档与连线表、行内脚注 `^[...]`、多级双链小节、Dataview 报告）

    private static func parseObsidian(entries: [ArchiveEntry], targetFolder: String) -> ImportPlan {
        var docs: [ImportDocDraft] = []
        var attachments: [ImportAttachmentDraft] = []
        var warnings: [ImportWarning] = []
        var hashToAtt: [String: String] = [:]

        for entry in entries {
            if entry.path.hasPrefix(".obsidian/") { continue }
            let ext = Paths.ext(entry.path).lowercased()
            let folderParts = Paths.folder(entry.path).split(separator: "/").map(String.init)
            let stem = Paths.stem(entry.path)

            if ext == "canvas" {
                let text = WebCharset.decode(entry.data).text
                let md = convertJsonCanvas(text, title: stem)
                warnings.append(ImportWarning(docTitle: entry.path, detail: "JSON Canvas 画布坐标无法保留，已转为分组小节与连线表"))
                docs.append(ImportDocDraft(
                    sourceId: entry.path,
                    sourceHash: Digest.hex(entry.data),
                    relativePath: ImportNames.cleanRelativeDocPath(folderParts, title: stem),
                    title: stem,
                    markdown: md
                ))
            } else if ext == "base" {
                warnings.append(ImportWarning(docTitle: entry.path, detail: "Obsidian .base 视图语法暂不执行，原文件已作为附件保留"))
                attachments.append(ImportAttachmentDraft(relativePath: entry.path, data: entry.data))
            } else if ext == "md" || ext == "markdown" {
                var md = WebCharset.decode(entry.data).text
                md = transformObsidianMarkdown(md, docTitle: stem, warnings: &warnings)
                docs.append(ImportDocDraft(
                    sourceId: entry.path,
                    sourceHash: Digest.hex(entry.data),
                    relativePath: ImportNames.cleanRelativeDocPath(folderParts, title: stem),
                    title: stem,
                    markdown: md
                ))
            } else {
                let h = Digest.hex(entry.data)
                if hashToAtt[h] == nil {
                    hashToAtt[h] = entry.path
                    attachments.append(ImportAttachmentDraft(relativePath: entry.path, data: entry.data))
                }
            }
        }
        return ImportPlan(kind: .obsidian, targetFolder: targetFolder, docs: docs, attachments: attachments, warnings: warnings)
    }

    private static func transformObsidianMarkdown(_ src: String, docTitle: String, warnings: inout [ImportWarning]) -> String {
        var out = src
        // 报告 Dataview / Templater
        if out.range(of: "```dataview", options: .caseInsensitive) != nil {
            warnings.append(ImportWarning(docTitle: docTitle, detail: "包含 dataview 动态查询代码块（已保留原代码）"))
        }
        if out.contains("<%") && out.contains("%>") {
            warnings.append(ImportWarning(docTitle: docTitle, detail: "包含 Templater 模板指令（已保留原文）"))
        }
        // `[[甲#节#小节]]` -> 留最后一段 `[[甲#小节]]`
        if let multiHeadingRx = try? NSRegularExpression(pattern: #"\[\[([^\]|#]+)#(?:[^\]|#]+#)+([^\]|]+)(\|[^\]]+)?\]\]"#) {
            out = multiHeadingRx.stringByReplacingMatches(in: out, range: NSRange(out.startIndex..., in: out), withTemplate: "[[$1#$2$3]]")
        }
        // `![[文.pdf#page=3]]` -> `[文.pdf](文.pdf)`
        if let pdfRx = try? NSRegularExpression(pattern: #"!\[\[([^\]|#]+\.pdf)#[^\]]+\]\]"#, options: [.caseInsensitive]) {
            out = pdfRx.stringByReplacingMatches(in: out, range: NSRange(out.startIndex..., in: out), withTemplate: "[$1]($1)")
        }
        // 行内脚注 `^[脚注内容]` -> `[^1]` + 文末 `[^1]: 脚注内容`
        if let fnRx = try? NSRegularExpression(pattern: #"\^\[([^\]]+)\]"#) {
            let matches = fnRx.matches(in: out, range: NSRange(out.startIndex..., in: out))
            if !matches.isEmpty {
                var definitions: [String] = []
                var counter = matches.count
                for m in matches.reversed() {
                    if let full = Range(m.range, in: out), let body = Range(m.range(at: 1), in: out) {
                        let noteBody = String(out[body])
                        definitions.insert("[^\(counter)]: \(noteBody)", at: 0)
                        out.replaceSubrange(full, with: "[^\(counter)]")
                        counter -= 1
                    }
                }
                out = out.trimmingCharacters(in: .whitespacesAndNewlines) + "\n\n" + definitions.joined(separator: "\n") + "\n"
            }
        }
        return out
    }

    private static func convertJsonCanvas(_ jsonText: String, title: String) -> String {
        guard let data = jsonText.data(using: .utf8),
              let root = try? JSONSerialization.jsonObject(with: data) as? [String: Any]
        else { return "# \(title)\n" }
        let nodes = (root["nodes"] as? [[String: Any]]) ?? []
        let edges = (root["edges"] as? [[String: Any]]) ?? []

        struct CanvasNode {
            var id: String
            var type: String
            var label: String
            var text: String
            var file: String
            var url: String
            var x: Double
            var y: Double
            var w: Double
            var h: Double
        }
        let parsed: [CanvasNode] = nodes.map { d in
            CanvasNode(
                id: d["id"] as? String ?? "",
                type: d["type"] as? String ?? "text",
                label: d["label"] as? String ?? "",
                text: d["text"] as? String ?? "",
                file: d["file"] as? String ?? "",
                url: d["url"] as? String ?? "",
                x: (d["x"] as? NSNumber)?.doubleValue ?? 0,
                y: (d["y"] as? NSNumber)?.doubleValue ?? 0,
                w: (d["width"] as? NSNumber)?.doubleValue ?? 0,
                h: (d["height"] as? NSNumber)?.doubleValue ?? 0
            )
        }
        let groups = parsed.filter { $0.type == "group" }.sorted { ($0.y, $0.x) < ($1.y, $1.x) }
        let items = parsed.filter { $0.type != "group" }.sorted { ($0.y, $0.x) < ($1.y, $1.x) }
        var idToDisplay: [String: String] = [:]
        for n in parsed {
            let disp = !n.label.isEmpty ? n.label : (!n.file.isEmpty ? n.file : (!n.text.isEmpty ? String(n.text.prefix(24)).replacingOccurrences(of: "\n", with: " ") : n.url))
            idToDisplay[n.id] = disp.isEmpty ? n.id : disp
        }

        func renderItem(_ item: CanvasNode) -> String {
            switch item.type {
            case "file": return "![[\(item.file)]]"
            case "link": return "<\(item.url)>"
            default: return item.text
            }
        }

        var out: [String] = ["# \(title)", ""]
        var placed = Set<String>()
        for g in groups {
            out.append("## \(g.label.isEmpty ? "分组" : g.label)")
            out.append("")
            for item in items where !placed.contains(item.id) {
                if item.x >= g.x && item.x <= g.x + g.w && item.y >= g.y && item.y <= g.y + g.h {
                    placed.insert(item.id)
                    out.append(renderItem(item))
                    out.append("")
                }
            }
        }
        for item in items where !placed.contains(item.id) {
            out.append(renderItem(item))
            out.append("")
        }
        if !edges.isEmpty {
            out.append("| 从 | 到 | 说明 |")
            out.append("| --- | --- | --- |")
            for e in edges {
                let fromId = e["fromNode"] as? String ?? ""
                let toId = e["toNode"] as? String ?? ""
                let label = (e["label"] as? String ?? "").replacingOccurrences(of: "|", with: "\\|")
                let fromName = (idToDisplay[fromId] ?? fromId).replacingOccurrences(of: "|", with: "\\|")
                let toName = (idToDisplay[toId] ?? toId).replacingOccurrences(of: "|", with: "\\|")
                out.append("| \(fromName) | \(toName) | \(label) |")
            }
            out.append("")
        }
        return out.joined(separator: "\n")
    }

    // MARK: 4. Word (.docx) 统一读取器（飞书字号标题补全、中文自动编号、w:shd 高亮、脚注、图片、OMML 公式转 TeX）

    private static func parseDocx(entries: [ArchiveEntry], fileName: String, targetFolder: String) throws -> ImportPlan {
        let map = Dictionary(uniqueKeysWithValues: entries.map { ($0.path, $0.data) })
        // 经 `_rels/.rels` 定位主文档路径（不写死 word/document.xml）
        var mainDocPath = "word/document.xml"
        if let relsData = map["_rels/.rels"] {
            let relsXml = WebCharset.decode(relsData).text
            if let target = findRelationshipTarget(in: relsXml, typeContains: "officedocument") {
                mainDocPath = target.trimmingCharacters(in: CharacterSet(charactersIn: "/"))
            }
        }
        guard let docXmlData = map[mainDocPath] else {
            throw ImportTrouble.corrupted("不是有效的 .docx 文档（缺少 \(mainDocPath)）")
        }
        let wordDir = Paths.folder(mainDocPath)
        let docRelsPath = wordDir.isEmpty ? "_rels/\(Paths.name(mainDocPath)).rels" : "\(wordDir)/_rels/\(Paths.name(mainDocPath)).rels"
        let docRels = map[docRelsPath].map { parseRelationshipsXml(WebCharset.decode($0).text) } ?? [:]

        func resolvePart(_ relType: String, fallback: String) -> String? {
            if let hit = docRels.values.first(where: { $0.type.lowercased().contains(relType) }) {
                let t = hit.target
                if t.hasPrefix("/") { return String(t.dropFirst()) }
                return wordDir.isEmpty ? t : "\(wordDir)/\(t)"
            }
            return map[fallback] != nil ? fallback : nil
        }

        let stylesMap = resolvePart("styles", fallback: "word/styles.xml")
            .flatMap { map[$0] }
            .map { parseDocxStyles(WebCharset.decode($0).text) } ?? [:]
        let numberingDefs = resolvePart("numbering", fallback: "word/numbering.xml")
            .flatMap { map[$0] }
            .map { parseDocxNumbering(WebCharset.decode($0).text) } ?? DocxNumbering()
        let footnotesMap = resolvePart("footnotes", fallback: "word/footnotes.xml")
            .flatMap { map[$0] }
            .map { parseDocxFootnotes(WebCharset.decode($0).text) } ?? [:]

        var attachments: [ImportAttachmentDraft] = []
        var rIdToAttPath: [String: String] = [:]
        var hashToAtt: [String: String] = [:]
        for (rId, rel) in docRels where rel.type.lowercased().contains("/image") {
            let mediaPath = rel.target.hasPrefix("/") ? String(rel.target.dropFirst()) : (wordDir.isEmpty ? rel.target : "\(wordDir)/\(rel.target)")
            if let imgData = map[mediaPath] {
                let h = Digest.hex(imgData)
                let saved: String
                if let prev = hashToAtt[h] {
                    saved = prev
                } else {
                    saved = "附件/\(ImportNames.cleanSegment(Paths.stem(mediaPath))).\(Paths.ext(mediaPath).isEmpty ? "png" : Paths.ext(mediaPath))"
                    hashToAtt[h] = saved
                    attachments.append(ImportAttachmentDraft(relativePath: saved, data: imgData))
                }
                rIdToAttPath[rId] = saved
            }
        }

        let docTitle = Paths.stem(fileName.isEmpty ? "导入文档.docx" : fileName)
        var warnings: [ImportWarning] = []
        let md = renderDocxBody(
            xml: WebCharset.decode(docXmlData).text,
            styles: stylesMap,
            numbering: numberingDefs,
            footnotes: footnotesMap,
            rIdImages: rIdToAttPath,
            rels: docRels,
            docTitle: docTitle,
            warnings: &warnings
        )
        let draft = ImportDocDraft(
            sourceId: fileName.isEmpty ? mainDocPath : fileName,
            sourceHash: Digest.hex(docXmlData),
            relativePath: ImportNames.cleanRelativeDocPath([], title: docTitle),
            title: docTitle,
            markdown: md
        )
        return ImportPlan(kind: .docx, targetFolder: targetFolder, docs: [draft], attachments: attachments, warnings: warnings)
    }

    private struct RelTarget {
        var type: String
        var target: String
        var isExternal: Bool
    }

    private static func findRelationshipTarget(in xml: String, typeContains: String) -> String? {
        for (_, rel) in parseRelationshipsXml(xml) where rel.type.lowercased().contains(typeContains) {
            return rel.target
        }
        return nil
    }

    private static func parseRelationshipsXml(_ xml: String) -> [String: RelTarget] {
        var out: [String: RelTarget] = [:]
        let root = MiniDom.parse(xml)
        func walk(_ nodes: [MiniDom.Node]) {
            for n in nodes {
                guard case .element(let el) = n else { continue }
                if el.tag.hasSuffix("relationship"),
                   let id = el.attrs["id"], let target = el.attrs["target"] {
                    let tp = el.attrs["type"] ?? ""
                    let ext = el.attrs["targetmode"]?.lowercased() == "external"
                    out[id] = RelTarget(type: tp, target: target, isExternal: ext)
                }
                walk(el.children)
            }
        }
        walk(root.children)
        return out
    }

    private static func parseDocxStyles(_ xml: String) -> [String: Int] {
        // styleId -> heading level (1..6)，按 w:name / w:outlineLvl / w:basedOn 继承链推断，不信裸 styleId 数字！
        var rawLevels: [String: Int] = [:]
        var basedOn: [String: String] = [:]
        let root = MiniDom.parse(xml)
        func walk(_ nodes: [MiniDom.Node]) {
            for n in nodes {
                guard case .element(let el) = n else { continue }
                if el.tag == "w:style" || el.tag == "style" {
                    let styleId = el.attrs["w:styleid"] ?? el.attrs["styleid"] ?? ""
                    if !styleId.isEmpty {
                        for child in el.children {
                            guard case .element(let sub) = child else { continue }
                            let val = sub.attrs["w:val"] ?? sub.attrs["val"] ?? ""
                            if sub.tag.hasSuffix("name") {
                                if let lv = headingLevelFromStyleName(val) { rawLevels[styleId] = lv }
                            } else if sub.tag.hasSuffix("basedon"), !val.isEmpty {
                                basedOn[styleId] = val
                            } else if sub.tag.hasSuffix("ppr") {
                                for pChild in sub.children {
                                    if case .element(let pSub) = pChild, pSub.tag.hasSuffix("outlinelvl"),
                                       let ol = Int(pSub.attrs["w:val"] ?? pSub.attrs["val"] ?? ""), (0...5).contains(ol) {
                                        rawLevels[styleId] = rawLevels[styleId] ?? (ol + 1)
                                    }
                                }
                            }
                        }
                    }
                } else {
                    walk(el.children)
                }
            }
        }
        walk(root.children)
        var resolved = rawLevels
        for sid in basedOn.keys where resolved[sid] == nil {
            var cur: String? = sid
            var hops = 0
            while let c = cur, hops < 8 {
                if let lv = resolved[c] { resolved[sid] = lv; break }
                cur = basedOn[c]
                hops += 1
            }
        }
        return resolved
    }

    private static func headingLevelFromStyleName(_ name: String) -> Int? {
        let low = name.trimmingCharacters(in: .whitespaces).lowercased()
        for prefix in ["heading ", "heading", "标题 ", "标题"] {
            if low.hasPrefix(prefix) {
                let rest = low.dropFirst(prefix.count).trimmingCharacters(in: .whitespaces)
                if let n = Int(rest), (1...6).contains(n) { return n }
            }
        }
        return nil
    }

    private struct DocxNumbering {
        struct LevelFmt {
            var start: Int = 1
            var numFmt: String = "decimal"
            var lvlText: String = "%1."
        }
        var abstractLevels: [String: [Int: LevelFmt]] = [:]
        var numToAbstract: [String: String] = [:]
    }

    private static func parseDocxNumbering(_ xml: String) -> DocxNumbering {
        var out = DocxNumbering()
        let root = MiniDom.parse(xml)
        func walk(_ nodes: [MiniDom.Node]) {
            for n in nodes {
                guard case .element(let el) = n else { continue }
                if el.tag.hasSuffix("abstractnum") {
                    let aid = el.attrs["w:abstractnumid"] ?? el.attrs["abstractnumid"] ?? ""
                    var lvls: [Int: DocxNumbering.LevelFmt] = [:]
                    for c in el.children {
                        guard case .element(let lEl) = c, lEl.tag.hasSuffix("lvl") else { continue }
                        let ilvl = Int(lEl.attrs["w:ilvl"] ?? lEl.attrs["ilvl"] ?? "0") ?? 0
                        var fmt = DocxNumbering.LevelFmt()
                        for sub in lEl.children {
                            guard case .element(let sEl) = sub else { continue }
                            let v = sEl.attrs["w:val"] ?? sEl.attrs["val"] ?? ""
                            if sEl.tag.hasSuffix("start") { fmt.start = Int(v) ?? 1 }
                            else if sEl.tag.hasSuffix("numfmt") { fmt.numFmt = v }
                            else if sEl.tag.hasSuffix("lvltext") { fmt.lvlText = v }
                        }
                        lvls[ilvl] = fmt
                    }
                    if !aid.isEmpty { out.abstractLevels[aid] = lvls }
                } else if el.tag == "w:num" || el.tag == "num" {
                    let nid = el.attrs["w:numid"] ?? el.attrs["numid"] ?? ""
                    for c in el.children {
                        if case .element(let aEl) = c, aEl.tag.hasSuffix("abstractnumid") {
                            let aid = aEl.attrs["w:val"] ?? aEl.attrs["val"] ?? ""
                            if !nid.isEmpty && !aid.isEmpty { out.numToAbstract[nid] = aid }
                        }
                    }
                } else {
                    walk(el.children)
                }
            }
        }
        walk(root.children)
        return out
    }

    private static func parseDocxFootnotes(_ xml: String) -> [String: String] {
        var out: [String: String] = [:]
        let root = MiniDom.parse(xml)
        func collectText(_ nodes: [MiniDom.Node]) -> String {
            var s = ""
            for n in nodes {
                switch n {
                case .text(let t): s += t
                case .element(let e):
                    if e.tag.hasSuffix(":t") || e.tag == "t" || e.tag.hasSuffix(":p") || e.tag.hasSuffix(":r") {
                        s += collectText(e.children)
                    }
                }
            }
            return s
        }
        func walk(_ nodes: [MiniDom.Node]) {
            for n in nodes {
                guard case .element(let el) = n else { continue }
                if el.tag.hasSuffix("footnote") && !el.tag.hasSuffix("footnotes") {
                    let tp = (el.attrs["w:type"] ?? el.attrs["type"] ?? "").lowercased()
                    if tp == "separator" || tp == "continuationseparator" { continue }
                    let id = el.attrs["w:id"] ?? el.attrs["id"] ?? ""
                    if !id.isEmpty && id != "0" && id != "-1" {
                        let txt = collectText(el.children).trimmingCharacters(in: .whitespacesAndNewlines)
                        if !txt.isEmpty { out[id] = txt }
                    }
                } else {
                    walk(el.children)
                }
            }
        }
        walk(root.children)
        return out
    }

    private static func renderDocxBody(
        xml: String,
        styles: [String: Int],
        numbering: DocxNumbering,
        footnotes: [String: String],
        rIdImages: [String: String],
        rels: [String: RelTarget],
        docTitle: String,
        warnings: inout [ImportWarning]
    ) -> String {
        let root = MiniDom.parse(xml)
        guard let bodyEl = findFirstTagSuffix(in: root, suffix: "body") else { return "" }

        struct ParsedPara {
            var explicitHeading: Int?
            var maxFontHalfPt: Int
            var isBoldAll: Bool
            var numId: String?
            var ilvl: Int
            var text: String
            var isTableBlock: Bool
        }

        var rawItems: [ParsedPara] = []
        var usedFootnotes: [String] = []
        var counters: [String: Int] = [:]

        for child in bodyEl.children {
            guard case .element(let el) = child else { continue }
            if el.tag.hasSuffix(":p") || el.tag == "p" {
                let p = renderDocxParagraph(
                    el,
                    styles: styles,
                    numbering: numbering,
                    counters: &counters,
                    rIdImages: rIdImages,
                    rels: rels,
                    usedFootnotes: &usedFootnotes
                )
                if !p.text.isEmpty {
                    rawItems.append(ParsedPara(
                        explicitHeading: p.explicitHeading,
                        maxFontHalfPt: p.maxFontHalfPt,
                        isBoldAll: p.isBoldAll,
                        numId: p.numId,
                        ilvl: p.ilvl,
                        text: p.text,
                        isTableBlock: p.isTableBlock
                    ))
                }
            } else if el.tag.hasSuffix(":tbl") || el.tag == "tbl" {
                let (tblMd, merged) = renderDocxTable(
                    el,
                    styles: styles,
                    numbering: numbering,
                    rIdImages: rIdImages,
                    rels: rels,
                    usedFootnotes: &usedFootnotes
                )
                if merged > 0 {
                    warnings.append(ImportWarning(docTitle: docTitle, detail: "Word 表格含 \(merged) 处合并单元格，值已放左上格"))
                }
                if !tblMd.isEmpty {
                    rawItems.append(ParsedPara(explicitHeading: nil, maxFontHalfPt: 0, isBoldAll: false, numId: nil, ilvl: 0, text: tblMd, isTableBlock: true))
                }
            }
        }

        // 飞书导出的 .docx 完全不用标题样式：当全篇一个显式标题都没有时，按明显大字号补标题层级
        let hasAnyExplicitHeading = rawItems.contains { $0.explicitHeading != nil }
        var inferredSizes: [Int: Int] = [:]
        if !hasAnyExplicitHeading {
            let bodyHalfPt = 24 // 12pt = 24 half-points
            let largeSizes = Array(Set(rawItems.filter { !$0.isTableBlock && $0.maxFontHalfPt >= 28 && $0.text.count <= 80 }.map(\.maxFontHalfPt))).sorted(by: >)
            for (idx, sz) in largeSizes.prefix(4).enumerated() where sz > bodyHalfPt + 2 {
                inferredSizes[sz] = idx + 1
            }
        }

        var blocks: [String] = []
        for item in rawItems {
            if item.isTableBlock {
                blocks.append(item.text)
                continue
            }
            if let lv = item.explicitHeading ?? inferredSizes[item.maxFontHalfPt] {
                let cleanHeading = item.text.replacingOccurrences(of: "**", with: "").trimmingCharacters(in: .whitespacesAndNewlines)
                blocks.append(String(repeating: "#", count: min(6, max(1, lv))) + " " + cleanHeading)
            } else {
                blocks.append(item.text)
            }
        }

        for fid in usedFootnotes {
            if let noteBody = footnotes[fid] {
                blocks.append("[^\(fid)]: \(noteBody)")
            }
        }
        return blocks.joined(separator: "\n\n") + (blocks.isEmpty ? "" : "\n")
    }

    private static func findFirstTagSuffix(in el: MiniDom.Element, suffix: String) -> MiniDom.Element? {
        for c in el.children {
            guard case .element(let sub) = c else { continue }
            if sub.tag == suffix || sub.tag.hasSuffix(":\(suffix)") { return sub }
            if let found = findFirstTagSuffix(in: sub, suffix: suffix) { return found }
        }
        return nil
    }

    private static func renderDocxParagraph(
        _ pEl: MiniDom.Element,
        styles: [String: Int],
        numbering: DocxNumbering,
        counters: inout [String: Int],
        rIdImages: [String: String],
        rels: [String: RelTarget],
        usedFootnotes: inout [String]
    ) -> (explicitHeading: Int?, maxFontHalfPt: Int, isBoldAll: Bool, numId: String?, ilvl: Int, text: String, isTableBlock: Bool) {
        var headingLv: Int?
        var numId: String?
        var ilvl = 0
        var checkboxState: Bool?

        for c in pEl.children {
            guard case .element(let sub) = c else { continue }
            if sub.tag.hasSuffix("ppr") {
                for pSub in sub.children {
                    guard case .element(let prop) = pSub else { continue }
                    let val = prop.attrs["w:val"] ?? prop.attrs["val"] ?? ""
                    if prop.tag.hasSuffix("pstyle"), let lv = styles[val] {
                        headingLv = lv
                    } else if prop.tag.hasSuffix("outlinelvl"), let ol = Int(val), (0...5).contains(ol) {
                        headingLv = headingLv ?? (ol + 1)
                    } else if prop.tag.hasSuffix("numpr") {
                        for nChild in prop.children {
                            guard case .element(let nProp) = nChild else { continue }
                            let nv = nProp.attrs["w:val"] ?? nProp.attrs["val"] ?? ""
                            if nProp.tag.hasSuffix("ilvl") { ilvl = Int(nv) ?? 0 }
                            else if nProp.tag.hasSuffix("numid") { numId = nv }
                        }
                    }
                }
            }
        }

        // 先合并相邻同格式 run，避免 `**茶****经**`
        struct StyledRun {
            var text: String
            var bold: Bool = false
            var italic: Bool = false
            var strike: Bool = false
            var highlight: Bool = false
            var isRawMarkdown: Bool = false
            var fontHalfPt: Int = 0
        }
        var runs: [StyledRun] = []
        var maxSz = 0

        func collectRuns(_ nodes: [MiniDom.Node], linkHref: String? = nil) {
            for node in nodes {
                guard case .element(let el) = node else { continue }
                if el.tag.hasSuffix("sdt") {
                    if findFirstTagSuffix(in: el, suffix: "checkbox") != nil {
                        let checkedEl = findFirstTagSuffix(in: el, suffix: "checked")
                        let v = checkedEl?.attrs["w:val"] ?? checkedEl?.attrs["w14:val"] ?? checkedEl?.attrs["val"] ?? "0"
                        checkboxState = (v == "1" || v.lowercased() == "true")
                    }
                    if let content = findFirstTagSuffix(in: el, suffix: "sdtcontent") {
                        collectRuns(content.children, linkHref: linkHref)
                    }
                    continue
                }
                if el.tag.hasSuffix("hyperlink") {
                    let rid = el.attrs["r:id"] ?? el.attrs["id"] ?? ""
                    let href = rels[rid]?.target
                    var linkRuns: [StyledRun] = []
                    let beforeCount = runs.count
                    collectRuns(el.children, linkHref: nil)
                    if runs.count > beforeCount {
                        linkRuns = Array(runs[beforeCount...])
                        runs.removeSubrange(beforeCount...)
                    }
                    let label = formatRuns(linkRuns)
                    if let href, !href.isEmpty {
                        runs.append(StyledRun(text: "[\(label)](\(href))", isRawMarkdown: true))
                    } else if !label.isEmpty {
                        runs.append(StyledRun(text: label, isRawMarkdown: true))
                    }
                    continue
                }
                if el.tag.hasSuffix("omathpara") || el.tag == "m:omathpara" {
                    let tex = convertOmmlToTex(el).trimmingCharacters(in: .whitespacesAndNewlines)
                    if !tex.isEmpty { runs.append(StyledRun(text: "$$\(tex)$$", isRawMarkdown: true)) }
                    continue
                }
                if el.tag.hasSuffix("omath") || el.tag == "m:omath" {
                    let tex = convertOmmlToTex(el).trimmingCharacters(in: .whitespacesAndNewlines)
                    if !tex.isEmpty { runs.append(StyledRun(text: "$\(tex)$", isRawMarkdown: true)) }
                    continue
                }
                if el.tag.hasSuffix("footnotereference") {
                    let fid = el.attrs["w:id"] ?? el.attrs["id"] ?? ""
                    if !fid.isEmpty && fid != "0" && fid != "-1" {
                        if !usedFootnotes.contains(fid) { usedFootnotes.append(fid) }
                        runs.append(StyledRun(text: "[^\(fid)]", isRawMarkdown: true))
                    }
                    continue
                }
                if el.tag.hasSuffix(":r") || el.tag == "r" {
                    var (b, i, s, h, sz) = (false, false, false, false, 0)
                    var runText = ""
                    for rChild in el.children {
                        guard case .element(let sub) = rChild else { continue }
                        if sub.tag.hasSuffix("rpr") {
                            for rp in sub.children {
                                guard case .element(let rProp) = rp else { continue }
                                let v = (rProp.attrs["w:val"] ?? rProp.attrs["val"] ?? "").lowercased()
                                if (rProp.tag == "w:b" || rProp.tag == "b") && v != "0" && v != "false" { b = true }
                                else if (rProp.tag == "w:i" || rProp.tag == "i") && v != "0" && v != "false" { i = true }
                                else if (rProp.tag.hasSuffix("strike")) && v != "0" && v != "false" { s = true }
                                else if rProp.tag.hasSuffix("highlight") && v != "none" && !v.isEmpty { h = true }
                                else if rProp.tag.hasSuffix("shd") {
                                    let fill = (rProp.attrs["w:fill"] ?? rProp.attrs["fill"] ?? "").lowercased()
                                    if !fill.isEmpty && fill != "auto" && fill != "ffffff" && fill != "none" { h = true }
                                } else if rProp.tag == "w:sz" || rProp.tag == "sz" {
                                    sz = max(sz, Int(v) ?? 0)
                                }
                            }
                        } else if sub.tag == "w:t" || sub.tag == "t" {
                            for tNode in sub.children {
                                if case .text(let t) = tNode { runText += t }
                            }
                        } else if sub.tag.hasSuffix("tab") {
                            runText += "\t"
                        } else if sub.tag.hasSuffix("br") {
                            runText += "\n"
                        } else if sub.tag.hasSuffix("footnotereference") {
                            let fid = sub.attrs["w:id"] ?? sub.attrs["id"] ?? ""
                            if !fid.isEmpty && fid != "0" && fid != "-1" {
                                if !usedFootnotes.contains(fid) { usedFootnotes.append(fid) }
                                if !runText.isEmpty {
                                    runs.append(StyledRun(text: runText, bold: b, italic: i, strike: s, highlight: h, fontHalfPt: sz))
                                    runText = ""
                                }
                                runs.append(StyledRun(text: "[^\(fid)]", isRawMarkdown: true))
                            }
                        } else if sub.tag.hasSuffix("drawing") || sub.tag.hasSuffix("pict") {
                            if let blip = findFirstTagSuffix(in: sub, suffix: "blip"),
                               let embed = blip.attrs["r:embed"] ?? blip.attrs["embed"],
                               let imgPath = rIdImages[embed] {
                                if !runText.isEmpty {
                                    runs.append(StyledRun(text: runText, bold: b, italic: i, strike: s, highlight: h, fontHalfPt: sz))
                                    runText = ""
                                }
                                runs.append(StyledRun(text: "![](\(imgPath))", isRawMarkdown: true))
                            }
                        }
                    }
                    maxSz = max(maxSz, sz)
                    if !runText.isEmpty {
                        if let last = runs.last, !last.isRawMarkdown,
                           last.bold == b, last.italic == i, last.strike == s, last.highlight == h {
                            runs[runs.count - 1].text += runText
                        } else {
                            runs.append(StyledRun(text: runText, bold: b, italic: i, strike: s, highlight: h, fontHalfPt: sz))
                        }
                    }
                }
            }
        }

        func formatRuns(_ list: [StyledRun]) -> String {
            var out = ""
            for r in list {
                if r.isRawMarkdown {
                    out += r.text
                    continue
                }
                var t = r.text
                if t == "☐" || t == "□" { checkboxState = checkboxState ?? false; continue }
                if t == "☑" || t == "☒" { checkboxState = checkboxState ?? true; continue }
                if r.highlight { t = "==\(t)==" }
                if r.strike { t = "~~\(t)~~" }
                if r.italic { t = "*\(t)*" }
                if r.bold { t = "**\(t)**" }
                out += t
            }
            return out
        }

        collectRuns(pEl.children)
        var text = formatRuns(runs).trimmingCharacters(in: .whitespacesAndNewlines)
        if text.isEmpty { return (headingLv, maxSz, false, numId, ilvl, "", false) }

        if let cb = checkboxState {
            let indent = String(repeating: "  ", count: max(0, min(8, ilvl)))
            text = "\(indent)- [\(cb ? "x" : " ")] \(text)"
        } else if let nid = numId, nid != "0", headingLv == nil {
            let indent = String(repeating: "  ", count: max(0, min(8, ilvl)))
            if let aid = numbering.numToAbstract[nid], let fmt = numbering.abstractLevels[aid]?[ilvl] {
                let key = "\(nid):\(ilvl)"
                let seq = (counters[key] ?? (fmt.start - 1)) + 1
                counters[key] = seq
                if fmt.numFmt == "bullet" {
                    text = "\(indent)- \(text)"
                } else if fmt.numFmt.lowercased().contains("chinese") {
                    let cn = chineseNumeral(seq)
                    let prefix = fmt.lvlText.replacingOccurrences(of: "%\(ilvl + 1)", with: cn).replacingOccurrences(of: "%1", with: cn)
                    text = "\(indent)\(prefix)\(text)"
                } else {
                    text = "\(indent)\(seq). \(text)"
                }
            } else {
                text = "\(indent)- \(text)"
            }
        }

        let allBold = !runs.isEmpty && runs.allSatisfy { $0.isRawMarkdown || $0.bold }
        return (headingLv, maxSz, allBold, numId, ilvl, text, false)
    }

    private static func chineseNumeral(_ n: Int) -> String {
        let digits = ["零", "一", "二", "三", "四", "五", "六", "七", "八", "九"]
        if n <= 0 { return "零" }
        if n < 10 { return digits[n] }
        if n == 10 { return "十" }
        if n < 20 { return "十" + digits[n % 10] }
        if n < 100 {
            let tens = digits[n / 10] + "十"
            return n % 10 == 0 ? tens : tens + digits[n % 10]
        }
        return "\(n)"
    }

    private static func renderDocxTable(
        _ tblEl: MiniDom.Element,
        styles: [String: Int],
        numbering: DocxNumbering,
        rIdImages: [String: String],
        rels: [String: RelTarget],
        usedFootnotes: inout [String]
    ) -> (markdown: String, mergedCount: Int) {
        var grid: [[String]] = []
        var vMergeActiveCols: [Int: Bool] = [:]
        var mergedCount = 0
        var maxCols = 0

        for child in tblEl.children {
            guard case .element(let tr) = child, (tr.tag.hasSuffix(":tr") || tr.tag == "tr") else { continue }
            var rowValues: [String] = []
            var col = 0
            for tcNode in tr.children {
                guard case .element(let tc) = tcNode, (tc.tag.hasSuffix(":tc") || tc.tag == "tc") else { continue }
                var gridSpan = 1
                var isVMergeContinue = false
                if let tcPr = findFirstTagSuffix(in: tc, suffix: "tcpr") {
                    if let gs = findFirstTagSuffix(in: tcPr, suffix: "gridspan") {
                        gridSpan = max(1, Int(gs.attrs["w:val"] ?? gs.attrs["val"] ?? "1") ?? 1)
                    }
                    if let vm = findFirstTagSuffix(in: tcPr, suffix: "vmerge") {
                        let v = (vm.attrs["w:val"] ?? vm.attrs["val"] ?? "").lowercased()
                        if v != "restart" {
                            isVMergeContinue = true
                        }
                    }
                }
                if gridSpan > 1 || isVMergeContinue { mergedCount += 1 }
                var cellParas: [String] = []
                var dummyCounters: [String: Int] = [:]
                for pNode in tc.children {
                    if case .element(let pEl) = pNode, (pEl.tag.hasSuffix(":p") || pEl.tag == "p") {
                        let rendered = renderDocxParagraph(
                            pEl, styles: styles, numbering: numbering, counters: &dummyCounters,
                            rIdImages: rIdImages, rels: rels, usedFootnotes: &usedFootnotes
                        ).text
                        if !rendered.isEmpty { cellParas.append(rendered) }
                    }
                }
                let cellText = isVMergeContinue ? "" : cellParas.joined(separator: " ").replacingOccurrences(of: "|", with: "\\|")
                vMergeActiveCols[col] = isVMergeContinue
                rowValues.append(cellText)
                for _ in 1..<gridSpan { rowValues.append("") }
                col += gridSpan
            }
            maxCols = max(maxCols, rowValues.count)
            if !rowValues.isEmpty { grid.append(rowValues) }
        }
        guard maxCols > 0, !grid.isEmpty else { return ("", 0) }
        func fmtRow(_ r: [String]) -> String {
            let padded = (0..<maxCols).map { idx in " \(idx < r.count ? r[idx] : "") " }
            return "|" + padded.joined(separator: "|") + "|"
        }
        let sep = "|" + Array(repeating: " --- ", count: maxCols).joined(separator: "|") + "|"
        var out = [fmtRow(grid[0]), sep]
        for r in grid.dropFirst() { out.append(fmtRow(r)) }
        return (out.joined(separator: "\n"), mergedCount)
    }

    private static func convertOmmlToTex(_ el: MiniDom.Element) -> String {
        let localTag = el.tag.split(separator: ":").last.map(String.init) ?? el.tag
        func child(_ name: String) -> MiniDom.Element? {
            for c in el.children {
                if case .element(let sub) = c {
                    let sName = sub.tag.split(separator: ":").last.map(String.init) ?? sub.tag
                    if sName == name { return sub }
                }
            }
            return nil
        }
        func renderChildren(_ target: MiniDom.Element) -> String {
            var s = ""
            for c in target.children {
                switch c {
                case .text(let t): s += t
                case .element(let sub): s += convertOmmlToTex(sub)
                }
            }
            return s
        }

        switch localTag {
        case "t":
            return el.children.compactMap { if case .text(let t) = $0 { return t } else { return nil } }.joined()
        case "f":
            let num = child("num").map(renderChildren) ?? ""
            let den = child("den").map(renderChildren) ?? ""
            return "\\frac{\(num)}{\(den)}"
        case "rad":
            let deg = child("deg").map(renderChildren)?.trimmingCharacters(in: .whitespaces) ?? ""
            let base = child("e").map(renderChildren) ?? ""
            return deg.isEmpty ? "\\sqrt{\(base)}" : "\\sqrt[\(deg)]{\(base)}"
        case "ssup":
            let base = child("e").map(renderChildren) ?? ""
            let sup = child("sup").map(renderChildren) ?? ""
            return "{\(base)}^{\(sup)}"
        case "ssub":
            let base = child("e").map(renderChildren) ?? ""
            let sub = child("sub").map(renderChildren) ?? ""
            return "{\(base)}_{\(sub)}"
        case "ssubsup":
            let base = child("e").map(renderChildren) ?? ""
            let sub = child("sub").map(renderChildren) ?? ""
            let sup = child("sup").map(renderChildren) ?? ""
            return "{\(base)}_{\(sub)}^{\(sup)}"
        case "nary":
            var chr = "\\sum"
            if let pr = child("narypr"), let chrEl = findFirstTagSuffix(in: pr, suffix: "chr") {
                let v = chrEl.attrs["m:val"] ?? chrEl.attrs["val"] ?? ""
                if v == "∫" { chr = "\\int" } else if v == "∏" { chr = "\\prod" }
            }
            let sub = child("sub").map(renderChildren) ?? ""
            let sup = child("sup").map(renderChildren) ?? ""
            let body = child("e").map(renderChildren) ?? ""
            var out = chr
            if !sub.isEmpty { out += "_{\(sub)}" }
            if !sup.isEmpty { out += "^{\(sup)}" }
            return "\(out) \(body)"
        case "d":
            let inner = el.children.compactMap { node -> String? in
                if case .element(let sub) = node, (sub.tag == "e" || sub.tag.hasSuffix(":e")) {
                    return renderChildren(sub)
                }
                return nil
            }.joined(separator: ", ")
            return "\\left(\(inner)\\right)"
        case "m":
            var rows: [String] = []
            for c in el.children {
                if case .element(let mr) = c, (mr.tag == "mr" || mr.tag.hasSuffix(":mr")) {
                    let cells = mr.children.compactMap { cell -> String? in
                        if case .element(let me) = cell, (me.tag == "e" || me.tag.hasSuffix(":e")) {
                            return renderChildren(me)
                        }
                        return nil
                    }
                    rows.append(cells.joined(separator: " & "))
                }
            }
            return "\\begin{pmatrix} \(rows.joined(separator: " \\\\ ")) \\end{pmatrix}"
        case "fpr", "rpr", "ctrlpr", "narypr", "radpr", "dpr", "mpr", "eqarrpr":
            return ""
        default:
            return renderChildren(el)
        }
    }

    // MARK: 5. 语雀 `.lakebook`（读 `body_asl` + `$meta.json` `tocYml` + `<card>` 解包 + 内部链接改双链）

    private static func parseLakebook(entries: [ArchiveEntry], targetFolder: String) -> ImportPlan {
        var tocParents: [String: String] = [:]
        var uuidTitle: [String: String] = [:]
        var slugToFolders: [String: [String]] = [:]

        if let metaEntry = entries.first(where: { $0.path.hasSuffix("$meta.json") }),
           let outer = try? JSONSerialization.jsonObject(with: metaEntry.data) as? [String: Any] {
            let metaObj: [String: Any]?
            if let metaStr = outer["meta"] as? String, let d = metaStr.data(using: .utf8) {
                metaObj = try? JSONSerialization.jsonObject(with: d) as? [String: Any]
            } else {
                metaObj = outer["meta"] as? [String: Any]
            }
            if let book = metaObj?["book"] as? [String: Any], let tocYml = book["tocYml"] as? String {
                let tocItems = parseYuqueTocYml(tocYml)
                for item in tocItems {
                    uuidTitle[item.uuid] = item.title
                    if !item.parentUuid.isEmpty { tocParents[item.uuid] = item.parentUuid }
                }
                for item in tocItems where !item.url.isEmpty {
                    var chain: [String] = []
                    var p = tocParents[item.uuid]
                    var guardCount = 0
                    while let cur = p, !cur.isEmpty, guardCount < 16 {
                        if let t = uuidTitle[cur], !t.isEmpty { chain.insert(t, at: 0) }
                        p = tocParents[cur]
                        guardCount += 1
                    }
                    slugToFolders[item.url] = chain
                }
            }
        }

        // 第一遍：编目录 `slug -> title`
        struct RawYuqueDoc {
            var slug: String
            var title: String
            var created: String?
            var updated: String?
            var aslHtml: String
            var rawHash: String
        }
        var rawDocs: [RawYuqueDoc] = []
        var slugToTitle: [String: String] = [:]

        for entry in entries where entry.path.lowercased().hasSuffix(".json") && !entry.path.hasSuffix("$meta.json") {
            guard let root = try? JSONSerialization.jsonObject(with: entry.data) as? [String: Any],
                  let doc = (root["doc"] as? [String: Any]) ?? root as [String: Any]?
            else { continue }
            let slug = (doc["slug"] as? String) ?? Paths.stem(entry.path)
            let title = (doc["title"] as? String)?.trimmingCharacters(in: .whitespacesAndNewlines) ?? slug
            let bodyAsl = (doc["body_asl"] as? String) ?? (doc["body_draft_asl"] as? String) ?? (doc["body"] as? String) ?? ""
            guard !bodyAsl.isEmpty || doc["title"] != nil else { continue }
            slugToTitle[slug] = title
            rawDocs.append(RawYuqueDoc(
                slug: slug,
                title: title,
                created: doc["created_at"] as? String,
                updated: doc["updated_at"] as? String,
                aslHtml: bodyAsl,
                rawHash: Digest.hex(entry.data)
            ))
        }

        // 第二遍：解 `<card>`、转 Markdown、改内部语雀链接为双链
        var docs: [ImportDocDraft] = []
        var warnings: [ImportWarning] = []
        for item in rawDocs {
            let expanded = expandYuqueLakeCards(item.aslHtml, slugToTitle: slugToTitle, docTitle: item.title, warnings: &warnings)
            var md = HtmlPaste.convert(expanded).markdown
            md = rewriteYuqueInternalLinks(md, slugToTitle: slugToTitle)
            md = attachFrontMatter(to: md, pinned: false, created: item.created, updated: item.updated, tags: [])
            let folders = slugToFolders[item.slug] ?? []
            docs.append(ImportDocDraft(
                sourceId: item.slug,
                sourceHash: item.rawHash,
                relativePath: ImportNames.cleanRelativeDocPath(folders, title: item.title),
                title: item.title,
                markdown: md
            ))
        }
        return ImportPlan(kind: .lakebook, targetFolder: targetFolder, docs: docs, attachments: [], warnings: warnings)
    }

    private struct YuqueTocItem {
        var title = ""
        var url = ""
        var uuid = ""
        var parentUuid = ""
    }

    private static func parseYuqueTocYml(_ yml: String) -> [YuqueTocItem] {
        var items: [YuqueTocItem] = []
        var current: YuqueTocItem?
        for rawLine in yml.components(separatedBy: "\n") {
            let trimmed = rawLine.trimmingCharacters(in: .whitespacesAndNewlines)
            if trimmed.hasPrefix("- ") {
                if let current { items.append(current) }
                current = YuqueTocItem()
                let rest = String(trimmed.dropFirst(2))
                applyYmlKv(rest, to: &current!)
            } else if current != nil {
                applyYmlKv(trimmed, to: &current!)
            }
        }
        if let current { items.append(current) }
        return items
    }

    private static func applyYmlKv(_ line: String, to item: inout YuqueTocItem) {
        let parts = line.split(separator: ":", maxSplits: 1).map { $0.trimmingCharacters(in: .whitespaces) }
        guard parts.count == 2 else { return }
        let val = parts[1].trimmingCharacters(in: CharacterSet(charactersIn: "\"'"))
        switch parts[0] {
        case "title": item.title = val
        case "url": item.url = val
        case "uuid": item.uuid = val
        case "parent_uuid": item.parentUuid = val
        default: break
        }
    }

    private static func expandYuqueLakeCards(
        _ html: String,
        slugToTitle: [String: String],
        docTitle: String,
        warnings: inout [ImportWarning]
    ) -> String {
        var src = html
        if let dtRange = src.range(of: "<!doctype lake>", options: .caseInsensitive) {
            src.removeSubrange(dtRange)
        }
        let pattern = #"<card\b([^>]*?)(?:></card>|/>)"#
        guard let rx = try? NSRegularExpression(pattern: pattern, options: [.caseInsensitive]) else { return src }
        let matches = rx.matches(in: src, range: NSRange(src.startIndex..., in: src))
        for m in matches.reversed() {
            guard let full = Range(m.range, in: src), let attrR = Range(m.range(at: 1), in: src) else { continue }
            let attrStr = String(src[attrR])
            let name = (extractXmlAttr(attrStr, name: "name") ?? "").lowercased()
            let rawVal = extractXmlAttr(attrStr, name: "value") ?? ""
            let jsonPayload = rawVal.hasPrefix("data:") ? (String(rawVal.dropFirst(5)).removingPercentEncoding ?? "") : ""
            let dict = jsonPayload.data(using: .utf8).flatMap { try? JSONSerialization.jsonObject(with: $0) as? [String: Any] } ?? [:]

            var replacement = ""
            switch name {
            case "checkbox":
                let checked = (dict["checked"] as? Bool) ?? false
                replacement = "<input type=\"checkbox\"\(checked ? " checked" : "")> "
            case "math":
                let tex = (dict["code"] as? String) ?? ""
                let esc = tex.webSafe
                replacement = "<markio-math data-display=\"0\" data-tex=\"\(esc)\"></markio-math>"
            case "codeblock":
                let mode = (dict["mode"] as? String) ?? ""
                let code = (dict["code"] as? String) ?? ""
                replacement = "<pre data-lang=\"\(mode.webSafe)\"><code>\(code.webSafe)</code></pre>"
            case "diagram":
                let code = (dict["code"] as? String) ?? ""
                let tp = (dict["type"] as? String ?? "mermaid").lowercased()
                replacement = "<pre data-lang=\"\(tp.webSafe)\"><code>\(code.webSafe)</code></pre>"
            case "image":
                let imgSrc = cleanYuqueImageUrl((dict["src"] as? String) ?? "")
                let alt = (dict["name"] as? String) ?? ""
                if !imgSrc.isEmpty {
                    warnings.append(ImportWarning(docTitle: docTitle, detail: "保留了语雀在线图片地址 \(imgSrc)"))
                    replacement = "<img src=\"\(imgSrc.webSafe)\" alt=\"\(alt.webSafe)\">"
                }
            case "file":
                let fSrc = (dict["src"] as? String) ?? ""
                let fName = (dict["name"] as? String) ?? "附件"
                replacement = fSrc.isEmpty ? fName.webSafe : "<a href=\"\(fSrc.webSafe)\">\(fName.webSafe)</a>"
            case "yuque":
                let u = (dict["src"] as? String) ?? (dict["url"] as? String) ?? ""
                let t = (dict["title"] as? String) ?? u
                replacement = "<a href=\"\(u.webSafe)\">\(t.webSafe)</a>"
            case "hr":
                replacement = "<hr>"
            case "lockedtext":
                warnings.append(ImportWarning(docTitle: docTitle, detail: "包含语雀加密文本卡片，内容无法读取"))
                replacement = "<p>（此处有语雀加密文本块）</p>"
            default:
                if !name.isEmpty {
                    warnings.append(ImportWarning(docTitle: docTitle, detail: "语雀卡片 \(name) 无法原样转换"))
                }
            }
            src.replaceSubrange(full, with: replacement)
        }
        return src
    }

    private static func cleanYuqueImageUrl(_ url: String) -> String {
        var u = url.split(separator: "#").first.map(String.init) ?? url
        if let qIdx = u.range(of: "?x-oss-process=") {
            u = String(u[..<qIdx.lowerBound])
        }
        return u
    }

    private static func rewriteYuqueInternalLinks(_ md: String, slugToTitle: [String: String]) -> String {
        let pattern = #"\[([^\]]+)\]\(https?://(?:www\.)?yuque\.com/[^)\s]+/([A-Za-z0-9._-]+)\)"#
        guard let rx = try? NSRegularExpression(pattern: pattern) else { return md }
        let matches = rx.matches(in: md, range: NSRange(md.startIndex..., in: md))
        var out = md
        for m in matches.reversed() {
            guard let full = Range(m.range, in: out),
                  let labelR = Range(m.range(at: 1), in: out),
                  let slugR = Range(m.range(at: 2), in: out)
            else { continue }
            let slug = String(out[slugR])
            let label = String(out[labelR])
            if let targetTitle = slugToTitle[slug] {
                let cleanTarget = ImportNames.cleanSegment(targetTitle)
                let link = (cleanTarget == label) ? "[[\(cleanTarget)]]" : "[[\(cleanTarget)|\(label)]]"
                out.replaceSubrange(full, with: link)
            }
        }
        return out
    }

    // MARK: 6. Notion（展开顶层 `Export-*-Part-*.zip`、按 32 位十六进制编号对齐双链、数据库 CSV 转文件头属性与 ```查询 块）

    private static func parseNotion(outerEntries: [ArchiveEntry], targetFolder: String) throws -> ImportPlan {
        // 1. 只展开最外层的 `Export-*.zip` 分卷，保留用户上传的深层 `.zip` 附件不展开
        var allEntries: [ArchiveEntry] = []
        for entry in outerEntries {
            if !entry.path.contains("/") && entry.path.hasPrefix("Export-") && entry.path.lowercased().hasSuffix(".zip") && SafeZip.isZip(entry.data) {
                let inner = try SafeZip.read(entry.data)
                allEntries.append(contentsOf: inner)
            } else {
                allEntries.append(entry)
            }
        }

        // 剥掉最外层 `Export-<uuid>/`
        let exportRootRx = try? NSRegularExpression(pattern: #"^Export-[0-9a-fA-F-]{32,36}/"#)
        let strippedEntries: [ArchiveEntry] = allEntries.map { e in
            if let rx = exportRootRx,
               let m = rx.firstMatch(in: e.path, range: NSRange(e.path.startIndex..., in: e.path)),
               let r = Range(m.range, in: e.path) {
                var copy = e
                copy.path = String(e.path[r.upperBound...])
                return copy
            }
            return e
        }.filter { !$0.path.isEmpty && $0.path != "index.html" }

        // 第一遍：编目录（32 位 uuid -> 干净目标路径与真题目；收集 `_all.csv` / `.csv` 数据库表属性）
        struct NotionPageEntry {
            var uuid: String
            var cleanFolders: [String]
            var title: String
            var cleanRelPath: String
            var entry: ArchiveEntry
            var isHtml: Bool
        }

        var uuidToTrueTitle: [String: String] = [:]
        var uuidHasHtml: Set<String> = []
        for entry in strippedEntries {
            let fileName = Paths.name(entry.path)
            let ext = Paths.ext(fileName).lowercased()
            guard ext == "html" || ext == "htm" || ext == "md" || ext == "markdown",
                  let split = notionUuidSplit(fileName) else { continue }
            let isHtml = (ext == "html" || ext == "htm")
            if !isHtml && uuidHasHtml.contains(split.uuid) { continue }
            if isHtml { uuidHasHtml.insert(split.uuid) }
            let text = WebCharset.decode(entry.data).text
            if let trueTitle = extractNotionTrueTitle(from: text, isHtml: isHtml), !trueTitle.isEmpty {
                uuidToTrueTitle[split.uuid] = trueTitle
            }
        }

        var pagesByUuid: [String: NotionPageEntry] = [:]
        var dbPropsByFolderAndTitle: [String: [String: [String: String]]] = [:] // dbFolderClean -> rowTitle -> props
        var dbFolders: [(folders: [String], dbName: String, uuid: String)] = []
        var rawAttachments: [(cleanFolders: [String], origPath: String, entry: ArchiveEntry)] = []

        for entry in strippedEntries {
            let rawSegs = entry.path.split(separator: "/").map(String.init)
            let fileName = rawSegs.last ?? entry.path
            let folderClean = rawSegs.dropLast().map { seg -> String in
                if let split = notionUuidSplit(seg) {
                    let resolvedTitle = uuidToTrueTitle[split.uuid] ?? (split.title.isEmpty ? "未命名" : split.title)
                    return ImportNames.cleanSegment(resolvedTitle)
                }
                return ImportNames.cleanSegment(seg)
            }
            let ext = Paths.ext(fileName).lowercased()

            if ext == "csv" {
                if let split = notionUuidSplit(fileName) {
                    let isAll = fileName.lowercased().hasSuffix("_all.csv")
                    let dbTitle = ImportNames.cleanSegment(split.title.isEmpty ? "数据库" : split.title)
                    let dbFolderKey = (folderClean + [dbTitle]).joined(separator: "/")
                    if isAll || dbPropsByFolderAndTitle[dbFolderKey] == nil {
                        let text = WebCharset.decode(entry.data).text
                        dbPropsByFolderAndTitle[dbFolderKey] = parseNotionCsv(text)
                    }
                    if !dbFolders.contains(where: { $0.uuid == split.uuid }) {
                        dbFolders.append((folderClean, dbTitle, split.uuid))
                    }
                }
                continue
            }

            if ext == "html" || ext == "htm" || ext == "md" || ext == "markdown" {
                let split = notionUuidSplit(fileName)
                let uuid = split?.uuid ?? entry.path
                let isHtml = (ext == "html" || ext == "htm")
                // HTML 与 Markdown 同时在时，HTML 优先
                if let existing = pagesByUuid[uuid], existing.isHtml && !isHtml {
                    continue
                }
                let text = WebCharset.decode(entry.data).text
                let extractedTitle = extractNotionTrueTitle(from: text, isHtml: isHtml)
                    ?? split?.title
                    ?? Paths.stem(fileName)
                let cleanTitle = extractedTitle.isEmpty ? "未命名" : extractedTitle
                let cleanRel = ImportNames.cleanRelativeDocPath(folderClean, title: cleanTitle)
                pagesByUuid[uuid] = NotionPageEntry(
                    uuid: uuid,
                    cleanFolders: folderClean,
                    title: cleanTitle,
                    cleanRelPath: cleanRel,
                    entry: entry,
                    isHtml: isHtml
                )
            } else {
                rawAttachments.append((folderClean, entry.path, entry))
            }
        }

        var attachments: [ImportAttachmentDraft] = []
        var origAttToCleanPath: [String: String] = [:]
        var hashToAtt: [String: String] = [:]
        for item in rawAttachments {
            // 非 32 位十六进制结尾的名字决不能砍掉空格后面的词（如 `My photo.png` 完整保留！）
            let rawFileName = Paths.name(item.origPath)
            let ext = Paths.ext(rawFileName)
            let stem = notionUuidSplit(rawFileName)?.title ?? Paths.stem(rawFileName)
            let cleanName = ImportNames.cleanSegment(stem) + (ext.isEmpty ? "" : ".\(ext)")
            let folderPrefix = item.cleanFolders.isEmpty ? "附件" : (item.cleanFolders.joined(separator: "/") + "/附件")
            let h = Digest.hex(item.entry.data)
            let destRel: String
            if let reused = hashToAtt[h] {
                destRel = reused
            } else {
                destRel = "\(folderPrefix)/\(cleanName)"
                hashToAtt[h] = destRel
                attachments.append(ImportAttachmentDraft(relativePath: destRel, data: item.entry.data))
            }
            origAttToCleanPath[item.origPath] = destRel
            if let dec1 = item.origPath.removingPercentEncoding { origAttToCleanPath[dec1] = destRel }
        }

        var docs: [ImportDocDraft] = []
        var warnings: [ImportWarning] = []

        // 为每个 CSV 数据库生成一篇带 ```查询 块的索引笔记
        for db in dbFolders where pagesByUuid[db.uuid] == nil {
            let dbFolderPath = (db.folders + [db.dbName]).joined(separator: "/")
            let queryMd = "# \(db.dbName)\n\n```查询\n来自 \(dbFolderPath)\n```\n"
            docs.append(ImportDocDraft(
                sourceId: "notion-db-\(db.uuid)",
                relativePath: ImportNames.cleanRelativeDocPath(db.folders, title: db.dbName),
                title: db.dbName,
                markdown: queryMd
            ))
        }

        // 第二遍：转换每篇页面、写入 CSV 行属性、按 32 位 uuid 改写跨分卷链接
        for uuid in pagesByUuid.keys.sorted() {
            let page = pagesByUuid[uuid]!
            let rawText = WebCharset.decode(page.entry.data).text
            var md: String
            if page.isHtml {
                let bodySlice = extractNotionHtmlBody(rawText)
                let conv = HtmlPaste.convert(bodySlice)
                md = conv.markdown
                if conv.mergedCells > 0 {
                    warnings.append(ImportWarning(docTitle: page.title, detail: "表格含合并单元格，值已放左上格"))
                }
            } else {
                md = normalizeNotionMarkdown(rawText)
            }

            md = rewriteNotionLinks(
                in: md,
                currentOrigFolder: Paths.folder(page.entry.path),
                currentCleanFolder: page.cleanFolders.joined(separator: "/"),
                pagesByUuid: pagesByUuid.mapValues(\.cleanRelPath),
                attachmentsByOrig: origAttToCleanPath
            )

            let parentDbKey = page.cleanFolders.joined(separator: "/")
            if let rowProps = dbPropsByFolderAndTitle[parentDbKey]?[page.title], !rowProps.isEmpty {
                md = prependCustomYamlFields(to: md, fields: rowProps)
            }

            docs.append(ImportDocDraft(
                sourceId: uuid,
                sourceHash: Digest.hex(page.entry.data),
                relativePath: page.cleanRelPath,
                title: page.title,
                markdown: md
            ))
        }

        return ImportPlan(kind: .notion, targetFolder: targetFolder, docs: docs, attachments: attachments, warnings: warnings)
    }

    /// 严格按 32 位十六进制编号拆分 Notion 名字，没匹配上决不截断！
    private static func notionUuidSplit(_ name: String) -> (title: String, uuid: String, ext: String)? {
        let pattern = #"^(.*?)\s*([0-9a-fA-F]{32})(?:_all)?(?:\.([A-Za-z0-9]+))?$"#
        guard let rx = try? NSRegularExpression(pattern: pattern),
              let m = rx.firstMatch(in: name, range: NSRange(name.startIndex..., in: name)),
              let titleR = Range(m.range(at: 1), in: name),
              let uuidR = Range(m.range(at: 2), in: name)
        else { return nil }
        let ext = Range(m.range(at: 3), in: name).map { String(name[$0]) } ?? ""
        return (String(name[titleR]).trimmingCharacters(in: .whitespaces), String(name[uuidR]).lowercased(), ext)
    }

    private static func extractNotionTrueTitle(from text: String, isHtml: Bool) -> String? {
        if isHtml {
            if let rx = try? NSRegularExpression(pattern: #"<title>([\s\S]*?)</title>"#, options: [.caseInsensitive]),
               let m = rx.firstMatch(in: text, range: NSRange(text.startIndex..., in: text)),
               let r = Range(m.range(at: 1), in: text) {
                let t = decodeXmlEntities(String(text[r])).trimmingCharacters(in: .whitespacesAndNewlines)
                if !t.isEmpty { return t }
            }
        } else {
            for line in text.components(separatedBy: "\n").prefix(5) {
                let tr = line.trimmingCharacters(in: .whitespacesAndNewlines)
                if tr.hasPrefix("# ") {
                    let t = String(tr.dropFirst(2)).trimmingCharacters(in: .whitespaces)
                    if !t.isEmpty { return t }
                }
            }
        }
        return nil
    }

    private static func extractNotionHtmlBody(_ html: String) -> String {
        if let start = html.range(of: "<article", options: .caseInsensitive),
           let end = html.range(of: "</article>", options: .caseInsensitive, range: start.lowerBound..<html.endIndex) {
            return String(html[start.lowerBound..<end.upperBound])
        }
        return html
    }

    private static func normalizeNotionMarkdown(_ md: String) -> String {
        var out = md.replacingOccurrences(of: "- [ ]  ", with: "- [ ] ").replacingOccurrences(of: "- [x]  ", with: "- [x] ")
        if let asideRx = try? NSRegularExpression(pattern: #"<aside>\s*([\s\S]*?)\s*</aside>"#, options: [.caseInsensitive]) {
            let matches = asideRx.matches(in: out, range: NSRange(out.startIndex..., in: out))
            for m in matches.reversed() {
                if let full = Range(m.range, in: out), let inner = Range(m.range(at: 1), in: out) {
                    let quoted = out[inner].components(separatedBy: "\n").map { "> \($0)" }.joined(separator: "\n")
                    out.replaceSubrange(full, with: "> [!note]\n\(quoted)")
                }
            }
        }
        return out
    }

    private static func rewriteNotionLinks(
        in md: String,
        currentOrigFolder: String,
        currentCleanFolder: String,
        pagesByUuid: [String: String],
        attachmentsByOrig: [String: String]
    ) -> String {
        let pattern = #"(!?)\[([^\]]*)\]\(([^)\s]+)\)"#
        guard let rx = try? NSRegularExpression(pattern: pattern) else { return md }
        let matches = rx.matches(in: md, range: NSRange(md.startIndex..., in: md))
        var out = md
        for m in matches.reversed() {
            guard let full = Range(m.range, in: out),
                  let bangR = Range(m.range(at: 1), in: out),
                  let labelR = Range(m.range(at: 2), in: out),
                  let targetR = Range(m.range(at: 3), in: out)
            else { continue }
            let isImg = !out[bangR].isEmpty
            let label = String(out[labelR])
            let rawHref = String(out[targetR])
            if rawHref.contains("://") || rawHref.hasPrefix("#") || rawHref.hasPrefix("mailto:") { continue }

            let dec1 = rawHref.removingPercentEncoding ?? rawHref
            let dec2 = dec1.removingPercentEncoding ?? dec1
            let filePart = Paths.name(dec2.split(separator: "#").first.map(String.init) ?? dec2)

            if !isImg, let split = notionUuidSplit(filePart), let targetDocPath = pagesByUuid[split.uuid] {
                let targetStem = Paths.stem(targetDocPath)
                let noExtTarget = String(targetDocPath.dropLast(3))
                let wiki = (label.isEmpty || label == targetStem) ? "[[\(noExtTarget)]]" : "[[\(noExtTarget)|\(label)]]"
                out.replaceSubrange(full, with: wiki)
                continue
            }

            // 附件匹配（依次试解码一次、解码两次、原样）
            for cand in [dec1, dec2, rawHref] {
                let joined = currentOrigFolder.isEmpty ? cand : "\(currentOrigFolder)/\(cand)"
                if let cleanAtt = attachmentsByOrig[joined] ?? attachmentsByOrig[cand] {
                    let rel = relativePathBetween(fromFolder: currentCleanFolder, toFile: cleanAtt)
                    out.replaceSubrange(full, with: "\(isImg ? "!" : "")[\(label)](\(rel))")
                    break
                }
            }
        }
        return out
    }

    private static func parseNotionCsv(_ csv: String) -> [String: [String: String]] {
        let stripped = csv.hasPrefix("\u{FEFF}") ? String(csv.dropFirst()) : csv
        let rows = parseRfc4180Csv(stripped)
        guard rows.count >= 2 else { return [:] }
        let headers = rows[0]
        let reserved: Set<String> = ["color", "order", "pinned", "title"]
        var out: [String: [String: String]] = [:]
        for row in rows.dropFirst() where !row.isEmpty {
            let rowTitle = row[0].trimmingCharacters(in: .whitespacesAndNewlines)
            guard !rowTitle.isEmpty else { continue }
            var props: [String: String] = [:]
            for colIdx in 1..<min(headers.count, row.count) {
                let val = row[colIdx].trimmingCharacters(in: .whitespacesAndNewlines)
                guard !val.isEmpty else { continue }
                var key = headers[colIdx].trimmingCharacters(in: .whitespacesAndNewlines)
                if reserved.contains(key.lowercased()) {
                    key = "notion_\(key.lowercased())"
                }
                props[key] = val
            }
            out[rowTitle] = props
        }
        return out
    }

    private static func parseRfc4180Csv(_ text: String) -> [[String]] {
        let normalized = text.replacingOccurrences(of: "\r\n", with: "\n").replacingOccurrences(of: "\r", with: "\n")
        var rows: [[String]] = []
        var row: [String] = []
        var cell = ""
        var inQuotes = false
        let chars = Array(normalized)
        var i = 0
        while i < chars.count {
            let c = chars[i]
            if inQuotes {
                if c == "\"" {
                    if i + 1 < chars.count && chars[i + 1] == "\"" {
                        cell.append("\"")
                        i += 2
                        continue
                    }
                    inQuotes = false
                } else {
                    cell.append(c)
                }
            } else {
                if c == "\"" {
                    inQuotes = true
                } else if c == "," {
                    row.append(cell)
                    cell = ""
                } else if c == "\r" {
                    if i + 1 < chars.count && chars[i + 1] == "\n" { i += 1 }
                    row.append(cell)
                    rows.append(row)
                    row = []
                    cell = ""
                } else if c == "\n" {
                    row.append(cell)
                    rows.append(row)
                    row = []
                    cell = ""
                } else {
                    cell.append(c)
                }
            }
            i += 1
        }
        if !cell.isEmpty || !row.isEmpty {
            row.append(cell)
            rows.append(row)
        }
        return rows
    }

    // MARK: 7. Evernote `.enex`（MD5 匹配附件、新旧两种待办 + `<task>`、`en-crypt` 口令解密或占位）

    private static func parseEnex(xml: String, passphrase: String?, targetFolder: String) -> ImportPlan {
        var docs: [ImportDocDraft] = []
        var attachments: [ImportAttachmentDraft] = []
        var warnings: [ImportWarning] = []
        var hashToAttPath: [String: String] = [:]

        // 逐段流式扫描 `<note>...</note>`，不靠 DTD
        var searchStart = xml.startIndex
        var noteIndex = 0
        while let openRange = xml.range(of: "<note>", options: [.caseInsensitive], range: searchStart..<xml.endIndex)
            ?? xml.range(of: "<note ", options: [.caseInsensitive], range: searchStart..<xml.endIndex),
              let closeRange = xml.range(of: "</note>", options: [.caseInsensitive], range: openRange.upperBound..<xml.endIndex) {
            searchStart = closeRange.upperBound
            noteIndex += 1
            let noteXml = String(xml[openRange.lowerBound..<closeRange.upperBound])

            let title = decodeXmlEntities(extractSimpleTag("title", in: noteXml) ?? "笔记 \(noteIndex)")
                .trimmingCharacters(in: .whitespacesAndNewlines)
            let created = normalizeEnexTimestamp(extractSimpleTag("created", in: noteXml))
            let updated = normalizeEnexTimestamp(extractSimpleTag("updated", in: noteXml))
            let tags = extractAllSimpleTags("tag", in: noteXml).map { decodeXmlEntities($0).trimmingCharacters(in: .whitespacesAndNewlines) }

            // 解码本篇所有 `<resource>` 并计算字节 MD5
            var md5ToRelPath: [String: (path: String, isImage: Bool)] = [:]
            for resXml in extractAllSimpleTags("resource", in: noteXml) {
                guard let b64 = extractSimpleTag("data", in: resXml) else { continue }
                let cleanedB64 = b64.components(separatedBy: .whitespacesAndNewlines).joined()
                guard let rawBytes = Data(base64Encoded: cleanedB64), !rawBytes.isEmpty else { continue }
                let md5 = ImportCrypto.md5Hex(rawBytes).lowercased()
                let mime = (extractSimpleTag("mime", in: resXml) ?? "").lowercased()
                let rawFileName = extractSimpleTag("file-name", in: resXml).map(decodeXmlEntities) ?? "\(md5.prefix(8)).\(extFromMime(mime))"
                let ext = Paths.ext(rawFileName).isEmpty ? extFromMime(mime) : Paths.ext(rawFileName)
                let cleanFile = "\(ImportNames.cleanSegment(Paths.stem(rawFileName))).\(ext)"
                let contentSha = Digest.hex(rawBytes)
                let savedPath: String
                if let reused = hashToAttPath[contentSha] {
                    savedPath = reused
                } else {
                    savedPath = "附件/\(cleanFile)"
                    hashToAttPath[contentSha] = savedPath
                    attachments.append(ImportAttachmentDraft(relativePath: savedPath, data: rawBytes))
                }
                md5ToRelPath[md5] = (savedPath, mime.hasPrefix("image/"))
            }

            // 提取 `<content>` 里的 ENML
            var enml = extractCdataOrText(of: "content", in: noteXml)
            enml = transformEnmlToHtml(
                enml,
                md5ToRelPath: md5ToRelPath,
                passphrase: passphrase,
                docTitle: title,
                warnings: &warnings
            )

            let conv = HtmlPaste.convert(enml)
            var md = conv.markdown
            if conv.mergedCells > 0 {
                warnings.append(ImportWarning(docTitle: title, detail: "表格含合并单元格，值已放左上格"))
            }

            // Evernote 10 `<task>` 清单
            var extraTasks: [String] = []
            for taskXml in extractAllSimpleTags("task", in: noteXml) {
                let tTitle = decodeXmlEntities(extractSimpleTag("title", in: taskXml) ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
                guard !tTitle.isEmpty else { continue }
                let status = (extractSimpleTag("taskStatus", in: taskXml) ?? "").lowercased()
                let done = status == "completed" || status == "closed"
                let due = normalizeEnexTimestamp(extractSimpleTag("dueDate", in: taskXml)).map { String($0.prefix(10)) }
                let suffix = due.map { " @\($0)" } ?? ""
                extraTasks.append("- [\(done ? "x" : " ")] \(tTitle)\(suffix)")
            }
            if !extraTasks.isEmpty {
                md = (md.isEmpty ? "" : md + "\n\n") + extraTasks.joined(separator: "\n")
            }

            md = attachFrontMatter(to: md, pinned: false, created: created, updated: updated, tags: tags)
            docs.append(ImportDocDraft(
                sourceId: "enex-\(title)-\(created ?? "\(noteIndex)")",
                sourceHash: Digest.hex(Data(noteXml.utf8)),
                relativePath: ImportNames.cleanRelativeDocPath([], title: title),
                title: title,
                markdown: md
            ))
        }
        return ImportPlan(kind: .enex, targetFolder: targetFolder, docs: docs, attachments: attachments, warnings: warnings)
    }

    private static func transformEnmlToHtml(
        _ rawEnml: String,
        md5ToRelPath: [String: (path: String, isImage: Bool)],
        passphrase: String?,
        docTitle: String,
        warnings: inout [ImportWarning]
    ) -> String {
        var s = rawEnml
        // 去 XML 声明与 DOCTYPE，不联网拉取 DTD
        if let rx = try? NSRegularExpression(pattern: #"<\?xml[^>]*\?>|<!DOCTYPE[^>]*>"#, options: [.caseInsensitive]) {
            s = rx.stringByReplacingMatches(in: s, range: NSRange(s.startIndex..., in: s), withTemplate: "")
        }
        // 旧版 `<en-todo checked="true"/>`
        if let todoRx = try? NSRegularExpression(pattern: #"<en-todo\b([^>]*)/?>"#, options: [.caseInsensitive]) {
            let matches = todoRx.matches(in: s, range: NSRange(s.startIndex..., in: s))
            for m in matches.reversed() {
                guard let full = Range(m.range, in: s), let attrR = Range(m.range(at: 1), in: s) else { continue }
                let checked = String(s[attrR]).lowercased().contains("true")
                s.replaceSubrange(full, with: "<input type=\"checkbox\"\(checked ? " checked" : "")> ")
            }
        }
        // Evernote 10 `--en-todo:true` 的 `<li>`
        if s.contains("--en-todo") {
            if let liRx = try? NSRegularExpression(pattern: #"<li\b([^>]*style\s*=\s*["'][^"']*--en-checked\s*:\s*(true|false)[^"']*["'][^>]*)>"#, options: [.caseInsensitive]) {
                let matches = liRx.matches(in: s, range: NSRange(s.startIndex..., in: s))
                for m in matches.reversed() {
                    if let full = Range(m.range, in: s), let flagR = Range(m.range(at: 2), in: s) {
                        let isChecked = String(s[flagR]).lowercased() == "true"
                        s.replaceSubrange(full, with: "<li><input type=\"checkbox\"\(isChecked ? " checked" : "")> ")
                    }
                }
            }
        }
        // `--en-codeblock:true` 的 `<div>` -> `<pre>`
        if s.contains("--en-codeblock") {
            if let cbRx = try? NSRegularExpression(pattern: #"<div\b[^>]*--en-codeblock\s*:\s*true[^>]*>([\s\S]*?)</div>"#, options: [.caseInsensitive]) {
                s = cbRx.stringByReplacingMatches(in: s, range: NSRange(s.startIndex..., in: s), withTemplate: "<pre><code>$1</code></pre>")
            }
        }
        // `<en-media hash="..." type="..."/>`
        if let mediaRx = try? NSRegularExpression(pattern: #"<en-media\b([^>]*)(?:></en-media>|/>)"#, options: [.caseInsensitive]) {
            let matches = mediaRx.matches(in: s, range: NSRange(s.startIndex..., in: s))
            for m in matches.reversed() {
                guard let full = Range(m.range, in: s), let attrR = Range(m.range(at: 1), in: s) else { continue }
                let attrs = String(s[attrR])
                let hash = (extractXmlAttr(attrs, name: "hash") ?? "").lowercased()
                if let hit = md5ToRelPath[hash] {
                    let rep = hit.isImage
                        ? "<img src=\"\(hit.path.webSafe)\" alt=\"\(Paths.stem(hit.path).webSafe)\">"
                        : "<a href=\"\(hit.path.webSafe)\">\(Paths.name(hit.path).webSafe)</a>"
                    s.replaceSubrange(full, with: rep)
                } else {
                    warnings.append(ImportWarning(docTitle: docTitle, detail: "一处附件（hash=\(hash)）在导出包中找不到对应资源"))
                    s.replaceSubrange(full, with: "")
                }
            }
        }
        // `<en-crypt ...>base64</en-crypt>`
        if let cryptRx = try? NSRegularExpression(pattern: #"<en-crypt\b([^>]*)>([\s\S]*?)</en-crypt>"#, options: [.caseInsensitive]) {
            let matches = cryptRx.matches(in: s, range: NSRange(s.startIndex..., in: s))
            for m in matches.reversed() {
                guard let full = Range(m.range, in: s),
                      let attrR = Range(m.range(at: 1), in: s),
                      let bodyR = Range(m.range(at: 2), in: s)
                else { continue }
                let cipher = (extractXmlAttr(String(s[attrR]), name: "cipher") ?? "AES").uppercased()
                let payload = String(s[bodyR])
                if cipher == "AES", let pass = passphrase, !pass.isEmpty,
                   let decrypted = ImportCrypto.decryptEvernoteENC0(base64Payload: payload, passphrase: pass) {
                    s.replaceSubrange(full, with: decrypted)
                } else {
                    warnings.append(ImportWarning(docTitle: docTitle, detail: "包含未解密的 Evernote 加密片段（\(cipher)），已留占位提示"))
                    s.replaceSubrange(full, with: "<p>（此处有未解密的 Evernote 加密内容）</p>")
                }
            }
        }
        return s
    }

    private static func normalizeEnexTimestamp(_ raw: String?) -> String? {
        guard let r = raw?.trimmingCharacters(in: .whitespacesAndNewlines), r.count >= 8 else { return nil }
        let chars = Array(r)
        if chars.count >= 15 && chars[8] == "T" {
            let y = String(chars[0..<4]), m = String(chars[4..<6]), d = String(chars[6..<8])
            let hh = String(chars[9..<11]), mm = String(chars[11..<13]), ss = String(chars[13..<15])
            return "\(y)-\(m)-\(d)T\(hh):\(mm):\(ss)Z"
        }
        return r
    }

    private static func extFromMime(_ mime: String) -> String {
        if mime.contains("png") { return "png" }
        if mime.contains("jpeg") || mime.contains("jpg") { return "jpg" }
        if mime.contains("gif") { return "gif" }
        if mime.contains("webp") { return "webp" }
        if mime.contains("pdf") { return "pdf" }
        return "bin"
    }

    // MARK: 8. 思源 `.sy.zip`（两遍块引用 ID 映射、14 位创建时间、base64 代码语言、去 U+200B）

    private static func parseSiYuan(entries: [ArchiveEntry], targetFolder: String) -> ImportPlan {
        struct SyDoc {
            var docId: String
            var title: String
            var folders: [String]
            var created: String?
            var root: [String: Any]
            var rawHash: String
        }
        var syDocs: [SyDoc] = []
        var blockIdToDocTitle: [String: String] = [:]
        var referencedBlockIds = Set<String>()

        func indexBlocks(_ node: [String: Any], docTitle: String) {
            if let bid = node["ID"] as? String, !bid.isEmpty {
                blockIdToDocTitle[bid] = docTitle
            }
            if (node["Type"] as? String) == "NodeTextMark",
               (node["TextMarkType"] as? String)?.contains("block-ref") == true,
               let refId = node["TextMarkBlockRefID"] as? String, !refId.isEmpty {
                referencedBlockIds.insert(refId)
            }
            for child in (node["Children"] as? [[String: Any]]) ?? [] {
                indexBlocks(child, docTitle: docTitle)
            }
        }

        for entry in entries where entry.path.lowercased().hasSuffix(".sy") {
            guard let json = try? JSONSerialization.jsonObject(with: entry.data) as? [String: Any] else { continue }
            let docId = (json["ID"] as? String) ?? Paths.stem(entry.path)
            let props = json["Properties"] as? [String: Any]
            let title = ((props?["title"] as? String) ?? Paths.stem(entry.path)).replacingOccurrences(of: "\u{200B}", with: "")
            let folders = Paths.folder(entry.path).split(separator: "/").map(String.init)
            let created = parseSiYuanIdTime(docId)
            indexBlocks(json, docTitle: title)
            syDocs.append(SyDoc(docId: docId, title: title, folders: folders, created: created, root: json, rawHash: Digest.hex(entry.data)))
        }

        var docs: [ImportDocDraft] = []
        var attachments: [ImportAttachmentDraft] = []
        for entry in entries where !entry.path.lowercased().hasSuffix(".sy") && !entry.path.lowercased().hasSuffix(".json") {
            attachments.append(ImportAttachmentDraft(relativePath: entry.path, data: entry.data))
        }

        for doc in syDocs {
            var body = renderSiYuanBlocks(
                (doc.root["Children"] as? [[String: Any]]) ?? [],
                currentDocTitle: doc.title,
                blockIdToDocTitle: blockIdToDocTitle,
                referencedBlockIds: referencedBlockIds
            )
            body = attachFrontMatter(to: body, pinned: false, created: doc.created, updated: nil, tags: [])
            docs.append(ImportDocDraft(
                sourceId: doc.docId,
                sourceHash: doc.rawHash,
                relativePath: ImportNames.cleanRelativeDocPath(doc.folders, title: doc.title),
                title: doc.title,
                markdown: body
            ))
        }
        return ImportPlan(kind: .siyuan, targetFolder: targetFolder, docs: docs, attachments: attachments)
    }

    private static func parseSiYuanIdTime(_ id: String) -> String? {
        let prefix = String(id.prefix(14))
        guard prefix.count == 14, prefix.allSatisfy(\.isNumber) else { return nil }
        let c = Array(prefix)
        return "\(String(c[0..<4]))-\(String(c[4..<6]))-\(String(c[6..<8]))T\(String(c[8..<10])):\(String(c[10..<12])):\(String(c[12..<14]))"
    }

    private static func renderSiYuanBlocks(
        _ nodes: [[String: Any]],
        currentDocTitle: String,
        blockIdToDocTitle: [String: String],
        referencedBlockIds: Set<String>
    ) -> String {
        var chunks: [String] = []
        for node in nodes {
            let tp = node["Type"] as? String ?? ""
            let bid = node["ID"] as? String ?? ""
            let suffixId = (!bid.isEmpty && referencedBlockIds.contains(bid)) ? " ^\(bid)" : ""
            let children = (node["Children"] as? [[String: Any]]) ?? []

            switch tp {
            case "NodeHeading":
                let lv = (node["HeadingLevel"] as? Int) ?? 1
                let text = renderSiYuanInlines(children, currentDocTitle: currentDocTitle, blockIdToDocTitle: blockIdToDocTitle)
                chunks.append(String(repeating: "#", count: min(6, max(1, lv))) + " " + text + suffixId)
            case "NodeParagraph":
                let text = renderSiYuanInlines(children, currentDocTitle: currentDocTitle, blockIdToDocTitle: blockIdToDocTitle)
                if !text.isEmpty { chunks.append(text + suffixId) }
            case "NodeCodeBlock":
                var lang = ""
                if let b64Info = node["CodeBlockInfo"] as? String, !b64Info.isEmpty,
                   let d = Data(base64Encoded: b64Info) {
                    lang = String(decoding: d, as: UTF8.self).trimmingCharacters(in: .whitespacesAndNewlines)
                }
                let code = children.first(where: { ($0["Type"] as? String) == "NodeCodeBlockCode" })?["Data"] as? String ?? ""
                chunks.append("```\(lang)\n\(code.replacingOccurrences(of: "\u{200B}", with: ""))\n```")
            case "NodeMathBlock":
                let math = children.first(where: { ($0["Type"] as? String) == "NodeMathBlockContent" })?["Data"] as? String ?? ""
                chunks.append("$$\n\(math)\n$$")
            case "NodeBlockquote":
                let inner = renderSiYuanBlocks(children, currentDocTitle: currentDocTitle, blockIdToDocTitle: blockIdToDocTitle, referencedBlockIds: referencedBlockIds)
                chunks.append(inner.components(separatedBy: "\n").map { "> \($0)" }.joined(separator: "\n"))
            case "NodeList":
                let items = children.map { item -> String in
                    let itemBody = renderSiYuanBlocks((item["Children"] as? [[String: Any]]) ?? [], currentDocTitle: currentDocTitle, blockIdToDocTitle: blockIdToDocTitle, referencedBlockIds: referencedBlockIds)
                    return "- " + itemBody.replacingOccurrences(of: "\n\n", with: "\n  ")
                }
                chunks.append(items.joined(separator: "\n"))
            default:
                let text = renderSiYuanInlines(children, currentDocTitle: currentDocTitle, blockIdToDocTitle: blockIdToDocTitle)
                if !text.isEmpty { chunks.append(text + suffixId) }
            }
        }
        return chunks.joined(separator: "\n\n") + (chunks.isEmpty ? "" : "\n")
    }

    private static func renderSiYuanInlines(
        _ nodes: [[String: Any]],
        currentDocTitle: String,
        blockIdToDocTitle: [String: String]
    ) -> String {
        var out = ""
        for n in nodes {
            let tp = n["Type"] as? String ?? ""
            let rawData = ((n["Data"] as? String) ?? "").replacingOccurrences(of: "\u{200B}", with: "")
            switch tp {
            case "NodeText":
                out += rawData
            case "NodeTextMark":
                let markType = n["TextMarkType"] as? String ?? ""
                let content = ((n["TextMarkTextContent"] as? String) ?? rawData).replacingOccurrences(of: "\u{200B}", with: "")
                if markType.contains("block-ref") {
                    let refId = n["TextMarkBlockRefID"] as? String ?? ""
                    if let targetDoc = blockIdToDocTitle[refId] {
                        let prefix = (targetDoc == currentDocTitle) ? "" : ImportNames.cleanSegment(targetDoc)
                        out += "[[\(prefix)#^\(refId)|\(content)]]"
                    } else {
                        out += content
                    }
                } else if markType.contains("strong") {
                    out += "**\(content)**"
                } else if markType.contains("em") {
                    out += "*\(content)*"
                } else if markType.contains("code") {
                    out += "`\(content)`"
                } else if markType.contains("mark") {
                    out += "==\(content)=="
                } else if markType.contains("a"), let href = n["TextMarkAHref"] as? String {
                    out += "[\(content)](\(href))"
                } else {
                    out += content
                }
            default:
                if let sub = n["Children"] as? [[String: Any]] {
                    out += renderSiYuanInlines(sub, currentDocTitle: currentDocTitle, blockIdToDocTitle: blockIdToDocTitle)
                }
            }
        }
        return out
    }

    // MARK: 9. flomo 导出包（按天归并 `div.memo` 并处理 `file/` 图片与音频）

    private static func parseFlomo(entries: [ArchiveEntry], targetFolder: String) -> ImportPlan {
        var attachments: [ImportAttachmentDraft] = []
        var fileNameToAtt: [String: String] = [:]
        var hashToAtt: [String: String] = [:]

        for entry in entries where !entry.path.lowercased().hasSuffix(".html") {
            let cleanFile = ImportNames.cleanSegment(Paths.stem(entry.path)) + (Paths.ext(entry.path).isEmpty ? "" : ".\(Paths.ext(entry.path))")
            let h = Digest.hex(entry.data)
            let dest: String
            if let prev = hashToAtt[h] {
                dest = prev
            } else {
                dest = "附件/\(cleanFile)"
                hashToAtt[h] = dest
                attachments.append(ImportAttachmentDraft(relativePath: dest, data: entry.data))
            }
            fileNameToAtt[Paths.name(entry.path)] = dest
        }

        var byDay: [String: [String]] = [:]
        if let htmlEntry = entries.first(where: { $0.path.lowercased().hasSuffix(".html") }) {
            let root = MiniDom.parse(WebCharset.decode(htmlEntry.data).text)
            func walkMemos(_ nodes: [MiniDom.Node]) {
                for n in nodes {
                    guard case .element(let el) = n else { continue }
                    if el.tag == "div", (el.attrs["class"] ?? "").contains("memo") {
                        var timeStr = ""
                        var contentMd = ""
                        var mediaLinks: [String] = []
                        for c in el.children {
                            guard case .element(let sub) = c else { continue }
                            let cls = sub.attrs["class"] ?? ""
                            if cls.contains("time") {
                                timeStr = collectDomPlainText(sub.children).trimmingCharacters(in: .whitespacesAndNewlines)
                            } else if cls.contains("content") {
                                contentMd = HtmlPaste.toMarkdown(serializeDomChildren(sub.children))
                                // 还原被 HtmlPaste 转义的行首 `#标签`
                                if contentMd.hasPrefix("\\#") { contentMd.removeFirst() }
                            } else if cls.contains("files") {
                                collectFlomoFiles(sub.children, map: fileNameToAtt, into: &mediaLinks)
                            }
                        }
                        let day = timeStr.count >= 10 ? String(timeStr.prefix(10)) : "flomo"
                        let clock = timeStr.count >= 16 ? String(timeStr.dropFirst(11).prefix(5)) : ""
                        var block = clock.isEmpty ? contentMd : "### \(clock)\n\n\(contentMd)"
                        if !mediaLinks.isEmpty {
                            block += "\n\n" + mediaLinks.joined(separator: "\n")
                        }
                        byDay[day, default: []].append(block)
                    } else {
                        walkMemos(el.children)
                    }
                }
            }
            walkMemos(root.children)
        }

        let docs: [ImportDocDraft] = byDay.keys.sorted().map { day in
            let body = "# \(day)\n\n" + (byDay[day] ?? []).joined(separator: "\n\n---\n\n") + "\n"
            return ImportDocDraft(
                sourceId: "flomo-\(day)",
                relativePath: ImportNames.cleanRelativeDocPath([], title: day),
                title: day,
                markdown: body
            )
        }
        return ImportPlan(kind: .flomo, targetFolder: targetFolder, docs: docs, attachments: attachments)
    }

    private static func collectFlomoFiles(_ nodes: [MiniDom.Node], map: [String: String], into out: inout [String]) {
        for n in nodes {
            guard case .element(let el) = n else { continue }
            if el.tag == "img" || el.tag == "audio" {
                if let src = el.attrs["src"]?.trimmingCharacters(in: .whitespacesAndNewlines) {
                    let fname = Paths.name(src).trimmingCharacters(in: .whitespaces)
                    if let mapped = map[fname] {
                        out.append(el.tag == "img" ? "![](\(mapped))" : "[\(fname)](\(mapped))")
                    }
                }
            }
            collectFlomoFiles(el.children, map: map, into: &out)
        }
    }

    // MARK: 10. 微信读书划线与想法文本识别

    public static func looksLikeWeReadNotes(_ text: String) -> Bool {
        let head = String(text.prefix(600))
        return head.contains("◆") && head.contains(">>") && (head.contains("个笔记") || head.contains("《"))
    }

    private static func parseWeRead(text: String, targetFolder: String) -> ImportPlan {
        let lines = text.replacingOccurrences(of: "\r\n", with: "\n").components(separatedBy: "\n")
        var bookTitle = "微信读书笔记"
        var author = ""
        var bodyLines: [String] = []
        var idx = 0

        while idx < lines.count && lines[idx].trimmingCharacters(in: .whitespaces).isEmpty { idx += 1 }
        if idx < lines.count {
            let first = lines[idx].trimmingCharacters(in: .whitespaces)
            if first.hasPrefix("《") && first.hasSuffix("》") {
                bookTitle = String(first.dropFirst().dropLast())
                idx += 1
            } else if !first.hasPrefix("◆") {
                bookTitle = first
                idx += 1
            }
        }
        if idx < lines.count {
            let second = lines[idx].trimmingCharacters(in: .whitespaces)
            if !second.isEmpty && !second.contains("个笔记") && !second.hasPrefix("◆") {
                author = second
                idx += 1
            }
        }
        if idx < lines.count && lines[idx].contains("个笔记") { idx += 1 }

        bodyLines.append("# \(bookTitle)")
        bodyLines.append("")

        var pendingThoughtDate: String?
        while idx < lines.count {
            let tr = lines[idx].trimmingCharacters(in: .whitespaces)
            idx += 1
            if tr.isEmpty { continue }
            if tr.hasPrefix("◆") {
                let chapter = tr.dropFirst().trimmingCharacters(in: .whitespaces)
                bodyLines.append("## \(chapter)")
                bodyLines.append("")
            } else if tr.hasPrefix(">>") {
                let quote = tr.dropFirst(2).trimmingCharacters(in: .whitespaces)
                bodyLines.append("> \(quote)")
                bodyLines.append("")
            } else if tr.contains("发表想法") {
                pendingThoughtDate = tr.components(separatedBy: " ").first
            } else if let date = pendingThoughtDate {
                bodyLines.append("- 想法（\(date)）：\(tr)")
                bodyLines.append("")
                pendingThoughtDate = nil
            } else {
                bodyLines.append(tr)
                bodyLines.append("")
            }
        }

        var md = bodyLines.joined(separator: "\n").trimmingCharacters(in: .whitespacesAndNewlines) + "\n"
        if !author.isEmpty {
            md = prependCustomYamlFields(to: md, fields: ["author": author])
        }
        let draft = ImportDocDraft(
            sourceId: "weread-\(bookTitle)",
            sourceHash: Digest.hex(Data(text.utf8)),
            relativePath: ImportNames.cleanRelativeDocPath([], title: bookTitle),
            title: bookTitle,
            markdown: md
        )
        return ImportPlan(kind: .weread, targetFolder: targetFolder, docs: [draft])
    }

    // MARK: 11. Logseq 文件版（`___` 层级、`journals/`、顶层 `::` 属性、`TODO` + `SCHEDULED`、两遍 `((uuid))` 块引用）

    private static func parseLogseq(entries: [ArchiveEntry], targetFolder: String) -> ImportPlan {
        struct LsFile {
            var entry: ArchiveEntry
            var cleanRelPath: String
            var docLinkTarget: String
            var isJournal: Bool
        }
        var mdFiles: [LsFile] = []
        var attachments: [ImportAttachmentDraft] = []
        var blockUuidToTarget: [String: (docTarget: String, shortId: String)] = [:]

        for entry in entries {
            if entry.path.hasPrefix("logseq/") { continue }
            let ext = Paths.ext(entry.path).lowercased()
            if ext == "md" || ext == "markdown" {
                let isJournal = entry.path.hasPrefix("journals/")
                let rawStem = (Paths.stem(entry.path).removingPercentEncoding ?? Paths.stem(entry.path))
                let cleanRel: String
                if isJournal {
                    let dateName = rawStem.replacingOccurrences(of: "_", with: "-")
                    cleanRel = ImportNames.cleanRelativeDocPath(["日记"], title: dateName)
                } else {
                    let parts = rawStem.components(separatedBy: "___")
                    let dirs = Array(parts.dropLast())
                    let leaf = parts.last ?? rawStem
                    cleanRel = ImportNames.cleanRelativeDocPath(dirs, title: leaf)
                }
                let docTarget = String(cleanRel.dropLast(3)) // 去掉 .md
                let text = WebCharset.decode(entry.data).text
                // 第一遍：扫描 `id:: <uuid>`
                for line in text.components(separatedBy: "\n") {
                    let tr = line.trimmingCharacters(in: .whitespaces)
                    if tr.lowercased().hasPrefix("id::") {
                        let uuid = tr.dropFirst(4).trimmingCharacters(in: .whitespaces)
                        if !uuid.isEmpty {
                            let short = String(uuid.filter { $0.isLetter || $0.isNumber }.prefix(8))
                            blockUuidToTarget[uuid] = (docTarget, short.isEmpty ? "blk" : short)
                        }
                    }
                }
                mdFiles.append(LsFile(entry: entry, cleanRelPath: cleanRel, docLinkTarget: docTarget, isJournal: isJournal))
            } else if entry.path.hasPrefix("assets/") {
                let name = ImportNames.cleanSegment(Paths.stem(entry.path)) + (ext.isEmpty ? "" : ".\(ext)")
                attachments.append(ImportAttachmentDraft(relativePath: "附件/\(name)", data: entry.data))
            }
        }

        // 第二遍：转换属性、待办、排期与 `((uuid))`
        var docs: [ImportDocDraft] = []
        for item in mdFiles {
            let rawText = WebCharset.decode(item.entry.data).text
            let md = transformLogseqMarkdown(rawText, selfTarget: item.docLinkTarget, uuidMap: blockUuidToTarget)
            docs.append(ImportDocDraft(
                sourceId: item.entry.path,
                sourceHash: Digest.hex(item.entry.data),
                relativePath: item.cleanRelPath,
                title: Paths.stem(item.cleanRelPath),
                markdown: md
            ))
        }
        return ImportPlan(kind: .logseq, targetFolder: targetFolder, docs: docs, attachments: attachments)
    }

    private static func transformLogseqMarkdown(
        _ raw: String,
        selfTarget: String,
        uuidMap: [String: (docTarget: String, shortId: String)]
    ) -> String {
        let lines = raw.replacingOccurrences(of: "\r\n", with: "\n").components(separatedBy: "\n")
        var frontProps: [String: String] = [:]
        var idx = 0

        // 文件顶层未缩进的 `key:: val` -> YAML 属性
        while idx < lines.count {
            let line = lines[idx]
            if line.trimmingCharacters(in: .whitespaces).isEmpty {
                idx += 1
                continue
            }
            if !line.hasPrefix(" ") && !line.hasPrefix("\t") && !line.hasPrefix("-"),
               let sep = line.range(of: "::") {
                let k = line[..<sep.lowerBound].trimmingCharacters(in: .whitespaces)
                let v = line[sep.upperBound...].trimmingCharacters(in: .whitespaces)
                if !k.isEmpty { frontProps[k] = v }
                idx += 1
            } else {
                break
            }
        }

        var outLines: [String] = []
        while idx < lines.count {
            var line = lines[idx]
            idx += 1
            // Tab 缩进统一成 2 空格
            var leadTabs = 0
            while line.hasPrefix("\t") { leadTabs += 1; line.removeFirst() }
            if leadTabs > 0 { line = String(repeating: "  ", count: leadTabs) + line }

            // 预读紧跟其后的 `SCHEDULED:` / `DEADLINE:` / `id::` 属性行
            var scheduledDate: String?
            var blockShortId: String?
            while idx < lines.count {
                let nextTrim = lines[idx].trimmingCharacters(in: .whitespaces)
                if nextTrim.hasPrefix("SCHEDULED:") || nextTrim.hasPrefix("DEADLINE:") {
                    if let dRx = try? NSRegularExpression(pattern: #"<(\d{4}-\d{2}-\d{2})"#),
                       let m = dRx.firstMatch(in: nextTrim, range: NSRange(nextTrim.startIndex..., in: nextTrim)),
                       let r = Range(m.range(at: 1), in: nextTrim) {
                        scheduledDate = String(nextTrim[r])
                    }
                    idx += 1
                } else if nextTrim.lowercased().hasPrefix("id::") {
                    let uuid = nextTrim.dropFirst(4).trimmingCharacters(in: .whitespaces)
                    blockShortId = uuidMap[uuid]?.shortId
                    idx += 1
                } else if nextTrim.lowercased() == "collapsed:: true" || nextTrim.lowercased() == "collapsed:: false" {
                    idx += 1
                } else {
                    break
                }
            }

            // `- TODO [#A] 事项` / `- DONE 事项`
            if let todoRx = try? NSRegularExpression(pattern: #"^(\s*-\s+)(TODO|DOING|NOW|LATER|WAITING|DONE|CANCELED|CANCELLED)\s+(?:\[#[A-C]\]\s+)?"#) {
                if let m = todoRx.firstMatch(in: line, range: NSRange(line.startIndex..., in: line)),
                   let full = Range(m.range, in: line),
                   let leadR = Range(m.range(at: 1), in: line),
                   let kwR = Range(m.range(at: 2), in: line) {
                    let kw = String(line[kwR])
                    let done = (kw == "DONE" || kw == "CANCELED" || kw == "CANCELLED")
                    line.replaceSubrange(full, with: "\(line[leadR])[\(done ? "x" : " ")] ")
                }
            }

            if let date = scheduledDate { line += " @\(date)" }
            if let bid = blockShortId { line += " ^\(bid)" }

            // `((uuid))` -> `[[目标页#^shortId]]`
            if let refRx = try? NSRegularExpression(pattern: #"\(\(([0-9a-fA-F-]{8,})\)\)"#) {
                let matches = refRx.matches(in: line, range: NSRange(line.startIndex..., in: line))
                for m in matches.reversed() {
                    if let full = Range(m.range, in: line), let idR = Range(m.range(at: 1), in: line) {
                        let uid = String(line[idR])
                        if let hit = uuidMap[uid] {
                            let targetPrefix = (hit.docTarget == selfTarget) ? "" : hit.docTarget
                            line.replaceSubrange(full, with: "[[\(targetPrefix)#^\(hit.shortId)]]")
                        }
                    }
                }
            }
            line = line.replacingOccurrences(of: "../assets/", with: "../附件/").replacingOccurrences(of: "(assets/", with: "(附件/")
            outLines.append(line)
        }

        var md = outLines.joined(separator: "\n").trimmingCharacters(in: .whitespacesAndNewlines) + "\n"
        if !frontProps.isEmpty {
            md = prependCustomYamlFields(to: md, fields: frontProps)
        }
        return md
    }

    // MARK: 12. Roam JSON（两遍 `uid` 跨页块引用、`{{[[TODO]]}}`、`^^高亮^^`、`__斜体__`）

    private static func parseRoam(jsonData: Data, targetFolder: String) -> ImportPlan {
        guard let pages = try? JSONSerialization.jsonObject(with: jsonData) as? [[String: Any]] else {
            return ImportPlan(kind: .roam, targetFolder: targetFolder)
        }
        var uidToPage: [String: String] = [:]
        var referencedUids = Set<String>()

        func scanRoamBlocks(_ list: [[String: Any]], pageTitle: String) {
            for b in list {
                if let uid = b["uid"] as? String, !uid.isEmpty {
                    uidToPage[uid] = pageTitle
                }
                if let str = b["string"] as? String,
                   let rx = try? NSRegularExpression(pattern: #"\(\(([A-Za-z0-9_-]{6,})\)\)"#) {
                    for m in rx.matches(in: str, range: NSRange(str.startIndex..., in: str)) {
                        if let r = Range(m.range(at: 1), in: str) {
                            referencedUids.insert(String(str[r]))
                        }
                    }
                }
                if let children = b["children"] as? [[String: Any]] {
                    scanRoamBlocks(children, pageTitle: pageTitle)
                }
            }
        }

        for p in pages {
            let title = (p["title"] as? String) ?? "未命名"
            scanRoamBlocks((p["children"] as? [[String: Any]]) ?? [], pageTitle: title)
        }

        var docs: [ImportDocDraft] = []
        for p in pages {
            let title = (p["title"] as? String) ?? "未命名"
            let cleanTitle = ImportNames.cleanSegment(title)
            let createdMs = (p["create-time"] as? NSNumber)?.doubleValue
            let editedMs = (p["edit-time"] as? NSNumber)?.doubleValue
            let createdStr = createdMs.map { isoDate(fromMillis: $0) }
            let updatedStr = editedMs.map { isoDate(fromMillis: $0) }

            let lines = renderRoamChildren(
                (p["children"] as? [[String: Any]]) ?? [],
                depth: 0,
                selfCleanTitle: cleanTitle,
                uidToPage: uidToPage,
                referencedUids: referencedUids
            )
            var md = "# \(title)\n\n" + lines.joined(separator: "\n") + "\n"
            md = attachFrontMatter(to: md, pinned: false, created: createdStr, updated: updatedStr, tags: [])
            docs.append(ImportDocDraft(
                sourceId: "roam-\(title)",
                relativePath: ImportNames.cleanRelativeDocPath([], title: title),
                title: title,
                markdown: md
            ))
        }
        return ImportPlan(kind: .roam, targetFolder: targetFolder, docs: docs)
    }

    private static func renderRoamChildren(
        _ blocks: [[String: Any]],
        depth: Int,
        selfCleanTitle: String,
        uidToPage: [String: String],
        referencedUids: Set<String>
    ) -> [String] {
        var out: [String] = []
        let indent = String(repeating: "  ", count: depth)
        for b in blocks {
            var s = (b["string"] as? String) ?? ""
            let uid = (b["uid"] as? String) ?? ""
            // `{{[[TODO]]}}` / `{{[[DONE]]}}`
            var prefix = "- "
            if s.contains("{{[[TODO]]}}") {
                s = s.replacingOccurrences(of: "{{[[TODO]]}}", with: "").trimmingCharacters(in: .whitespaces)
                prefix = "- [ ] "
            } else if s.contains("{{[[DONE]]}}") {
                s = s.replacingOccurrences(of: "{{[[DONE]]}}", with: "").trimmingCharacters(in: .whitespaces)
                prefix = "- [x] "
            }
            // `^^高亮^^` -> `==高亮==`，`__斜体__` -> `*斜体*`
            if let hlRx = try? NSRegularExpression(pattern: #"\^\^([^^\n]+)\^\^"#) {
                s = hlRx.stringByReplacingMatches(in: s, range: NSRange(s.startIndex..., in: s), withTemplate: "==$1==")
            }
            if let itRx = try? NSRegularExpression(pattern: #"__([^_\n]+)__"#) {
                s = itRx.stringByReplacingMatches(in: s, range: NSRange(s.startIndex..., in: s), withTemplate: "*$1*")
            }
            if let refRx = try? NSRegularExpression(pattern: #"\(\(([A-Za-z0-9_-]{6,})\)\)"#) {
                let matches = refRx.matches(in: s, range: NSRange(s.startIndex..., in: s))
                for m in matches.reversed() {
                    if let full = Range(m.range, in: s), let idR = Range(m.range(at: 1), in: s) {
                        let refUid = String(s[idR])
                        if let targetPage = uidToPage[refUid] {
                            let cleanTarget = ImportNames.cleanSegment(targetPage)
                            let targetPart = (cleanTarget == selfCleanTitle) ? "" : cleanTarget
                            s.replaceSubrange(full, with: "[[\(targetPart)#^\(refUid)]]")
                        }
                    }
                }
            }
            let idTail = (!uid.isEmpty && referencedUids.contains(uid)) ? " ^\(uid)" : ""
            out.append("\(indent)\(prefix)\(s)\(idTail)")
            if let children = b["children"] as? [[String: Any]], !children.isEmpty {
                out.append(contentsOf: renderRoamChildren(children, depth: depth + 1, selfCleanTitle: selfCleanTitle, uidToPage: uidToPage, referencedUids: referencedUids))
            }
        }
        return out
    }

    // MARK: YAML 属性拼装与小型 XML 辅助工具

    private static func attachFrontMatter(
        to markdown: String,
        pinned: Bool,
        created: String?,
        updated: String?,
        tags: [String]
    ) -> String {
        var fields: [(String, String)] = []
        if pinned { fields.append(("pinned", "true")) }
        if let created, !created.isEmpty { fields.append(("created", yamlQuoteIfNeeded(created))) }
        if let updated, !updated.isEmpty { fields.append(("updated", yamlQuoteIfNeeded(updated))) }
        if !tags.isEmpty {
            let cleanTags = tags.map { $0.replacingOccurrences(of: " ", with: "-") }
            fields.append(("tags", "[" + cleanTags.map(yamlQuoteIfNeeded).joined(separator: ", ") + "]"))
        }
        guard !fields.isEmpty else { return markdown }
        let block = "---\n" + fields.map { "\($0.0): \($0.1)" }.joined(separator: "\n") + "\n---\n"
        return block + markdown
    }

    private static func prependCustomYamlFields(to markdown: String, fields: [String: String]) -> String {
        guard !fields.isEmpty else { return markdown }
        let lines = fields.keys.sorted().map { k in "\(k): \(yamlQuoteIfNeeded(fields[k] ?? ""))" }
        return "---\n" + lines.joined(separator: "\n") + "\n---\n" + markdown
    }

    private static func yamlQuoteIfNeeded(_ v: String) -> String {
        if v.isEmpty { return "\"\"" }
        if v.contains(":") || v.contains("#") || v.contains("[") || v.contains("]") || v.contains("\n") || v.hasPrefix(" ") || v.hasSuffix(" ") {
            let esc = v.replacingOccurrences(of: "\\", with: "\\\\").replacingOccurrences(of: "\"", with: "\\\"")
            return "\"\(esc)\""
        }
        return v
    }

    private static func relativePathBetween(fromFolder: String, toFile: String) -> String {
        let fromSegs = fromFolder.split(separator: "/").map(String.init)
        let toSegs = toFile.split(separator: "/").map(String.init)
        var common = 0
        while common < fromSegs.count && common < toSegs.count - 1 && fromSegs[common] == toSegs[common] {
            common += 1
        }
        let ups = Array(repeating: "..", count: fromSegs.count - common)
        return (ups + Array(toSegs[common...])).joined(separator: "/")
    }

    private static func extractXmlAttr(_ tagText: String, name: String) -> String? {
        let pat = "\\b" + NSRegularExpression.escapedPattern(for: name) + #"\s*=\s*["']([^"']*)["']"#
        guard let rx = try? NSRegularExpression(pattern: pat, options: [.caseInsensitive]),
              let m = rx.firstMatch(in: tagText, range: NSRange(tagText.startIndex..., in: tagText)),
              let r = Range(m.range(at: 1), in: tagText)
        else { return nil }
        return String(tagText[r])
    }

    private static func extractSimpleTag(_ tag: String, in xml: String) -> String? {
        let pat = "<\(tag)\\b[^>]*>([\\s\\S]*?)</\(tag)>"
        guard let rx = try? NSRegularExpression(pattern: pat, options: [.caseInsensitive]),
              let m = rx.firstMatch(in: xml, range: NSRange(xml.startIndex..., in: xml)),
              let r = Range(m.range(at: 1), in: xml)
        else { return nil }
        return String(xml[r])
    }

    private static func extractAllSimpleTags(_ tag: String, in xml: String) -> [String] {
        let pat = "<\(tag)\\b[^>]*>([\\s\\S]*?)</\(tag)>"
        guard let rx = try? NSRegularExpression(pattern: pat, options: [.caseInsensitive]) else { return [] }
        return rx.matches(in: xml, range: NSRange(xml.startIndex..., in: xml)).compactMap { m in
            Range(m.range(at: 1), in: xml).map { String(xml[$0]) }
        }
    }

    private static func extractCdataOrText(of tag: String, in xml: String) -> String {
        guard var inner = extractSimpleTag(tag, in: xml) else { return "" }
        inner = inner.trimmingCharacters(in: .whitespacesAndNewlines)
        if inner.hasPrefix("<![CDATA["), let end = inner.range(of: "]]>", options: .backwards) {
            return String(inner[inner.index(inner.startIndex, offsetBy: 9)..<end.lowerBound])
        }
        return decodeXmlEntities(inner)
    }

    static func decodeXmlEntities(_ s: String) -> String {
        s.replacingOccurrences(of: "&nbsp;", with: " ")
            .replacingOccurrences(of: "&quot;", with: "\"")
            .replacingOccurrences(of: "&apos;", with: "'")
            .replacingOccurrences(of: "&lt;", with: "<")
            .replacingOccurrences(of: "&gt;", with: ">")
            .replacingOccurrences(of: "&amp;", with: "&")
    }

    private static func collectDomPlainText(_ nodes: [MiniDom.Node]) -> String {
        var out = ""
        for n in nodes {
            switch n {
            case .text(let s): out += s
            case .element(let e): out += collectDomPlainText(e.children)
            }
        }
        return out
    }

    private static func serializeDomChildren(_ nodes: [MiniDom.Node]) -> String {
        var out = ""
        for n in nodes {
            switch n {
            case .text(let s): out += s.webSafe
            case .element(let e):
                let attrs = e.attrs.map { " \($0.key)=\"\($0.value.webSafe)\"" }.joined()
                out += "<\(e.tag)\(attrs)>\(serializeDomChildren(e.children))</\(e.tag)>"
            }
        }
        return out
    }

    private static func isoDate(fromMillis ms: Double) -> String {
        let d = Date(timeIntervalSince1970: ms / 1000.0)
        let f = ISO8601DateFormatter()
        return f.string(from: d)
    }
}

// MARK: - Library 真实资料库导入与“整批移入回收站”撤销接入

extension Library {
    public func executeImport(
        _ plan: ImportPlan,
        in place: Place.ID,
        ledger: ImportLedger,
        isCancelled: @escaping @Sendable () -> Bool = { false }
    ) async throws -> ImportOutcome {
        let target = try writable(place)
        let outcome: ImportOutcome = try await target.run { [records] folder in
            struct FolderSink: ImportSink {
                let folder: Folder
                let place: Place.ID
                let records: Records

                func readExisting(_ path: String) -> Data? {
                    try? folder.read(path)
                }

                func write(_ data: Data, at path: String, isUpdate: Bool) throws {
                    let clean = try Paths.check(path)
                    let writtenPath: String
                    if isUpdate, folder.item(clean) != nil {
                        _ = try folder.overwrite(data, at: clean)
                        writtenPath = clean
                    } else {
                        writtenPath = try folder.add(data, at: clean)
                    }
                    _ = try records.note(writtenPath, data, in: place, id: nil, folder)
                }

                func deleteHalfWritten(_ path: String) {
                    if let clean = try? Paths.check(path) {
                        try? folder.trash(clean)
                    }
                }
            }
            let sink = FolderSink(folder: folder, place: place, records: records)
            return NoteImporter.execute(plan, into: sink, ledger: ledger, isCancelled: isCancelled)
        }
        wrote(in: place)
        return outcome
    }

    /// 底部“撤销”一行：把这一批导入新增的全部文档（含《导入记录.md》）与附件整批放进回收站。
    public func undoImportBatch(_ createdPaths: [String], in place: Place.ID) async throws {
        for path in createdPaths.reversed() {
            try? await trash(path: path, in: place)
        }
    }
}
