import CZlib
import Foundation
import MarkioText
#if canImport(CryptoKit)
import CryptoKit
#endif
#if canImport(CommonCrypto)
import CommonCrypto
#endif

// MARK: - 导入与压缩包错误

public enum ImportTrouble: Error, Equatable, Sendable, LocalizedError {
    case maliciousArchive(String)
    case unsupportedFormat(String)
    case diskFull(String)
    case cancelled
    case corrupted(String)

    public var errorDescription: String? {
        switch self {
        case .maliciousArchive(let msg), .unsupportedFormat(let msg), .diskFull(let msg), .corrupted(let msg):
            return msg
        case .cancelled:
            return "已停止导入"
        }
    }
}

// MARK: - 压缩包安全限额与条目

public struct ArchiveEntry: Equatable, Sendable {
    public var path: String
    public var data: Data
    public var modified: Date?

    public init(path: String, data: Data, modified: Date? = nil) {
        (self.path, self.data, self.modified) = (path, data, modified)
    }
}

public enum ArchiveLimits {
    public static let maxTotalBytes = 4 * 1024 * 1024 * 1024 // 4 GB
    public static let maxSingleEntryBytes = 256 * 1024 * 1024 // 256 MB
    public static let maxEntryCount = 100_000
    public static let maxCompressionRatio = 200
}

// MARK: - 安全路径与文件名清洗

public enum ImportNames {
    private static let windowsReserved: Set<String> = [
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    ]

    /// 校验压缩包内部路径：拒绝绝对路径、盘符、`..`、控制字符；跳过 `__MACOSX`、`.DS_Store`、`Thumbs.db`。
    /// 返回空代表应跳过的系统附带项；抛 `maliciousArchive` 代表恶意穿越路径。
    public static func sanitizeArchivePath(_ raw: String) throws -> String? {
        if raw.isEmpty { return nil }
        if raw.unicodeScalars.contains(where: { $0.value < 0x20 && $0.value != 0x09 }) {
            throw ImportTrouble.maliciousArchive("压缩包路径含控制字符，已拒绝解包")
        }
        let normalized = raw.replacingOccurrences(of: "\\", with: "/")
        if normalized.hasPrefix("/") || normalized.hasPrefix("//") {
            throw ImportTrouble.maliciousArchive("压缩包内含绝对路径，已拒绝解包")
        }
        if normalized.count >= 2 {
            let chars = Array(normalized.prefix(2))
            if chars[0].isASCII && chars[0].isLetter && chars[1] == ":" {
                throw ImportTrouble.maliciousArchive("压缩包内含盘符路径，已拒绝解包")
            }
        }
        let segments = normalized.split(separator: "/", omittingEmptySubsequences: true).map(String.init)
        if segments.isEmpty { return nil }
        for seg in segments {
            if seg == ".." {
                throw ImportTrouble.maliciousArchive("压缩包内含路径穿越（..），已拒绝解包")
            }
        }
        if segments.first == "__MACOSX" { return nil }
        if let last = segments.last, last == ".DS_Store" || last.lowercased() == "thumbs.db" {
            return nil
        }
        let filtered = segments.filter { $0 != "." }
        return filtered.isEmpty ? nil : filtered.joined(separator: "/")
    }

    /// 笔记与文件夹名字清洗：只换掉系统不许的字符和会破坏 `[[双链]]` 的 `[]#^`，中文与中文标点一律保留。
    public static func cleanSegment(_ raw: String, fallback: String = "未命名") -> String {
        var out = ""
        for scalar in raw.precomposedStringWithCanonicalMapping.unicodeScalars {
            if scalar.value < 0x20 || scalar.value == 0x7F { continue }
            switch scalar {
            case "<", ">", ":", "\"", "/", "\\", "|", "?", "*":
                out.append(" ")
            case "[": out.append("［")
            case "]": out.append("］")
            case "#": out.append("＃")
            case "^": out.append("＾")
            default:
                out.unicodeScalars.append(scalar)
            }
        }
        var trimmed = out.trimmingCharacters(in: .whitespacesAndNewlines)
        while trimmed.hasSuffix(".") || trimmed.hasSuffix(" ") {
            trimmed.removeLast()
        }
        if trimmed.isEmpty { trimmed = fallback }
        let stemUpper = trimmed.split(separator: ".", maxSplits: 1).first.map { String($0).uppercased() } ?? trimmed.uppercased()
        if windowsReserved.contains(stemUpper) {
            trimmed = "_" + trimmed
        }
        // 按 UTF-8 180 字节以内安全截断，不在字符中间切
        if trimmed.utf8.count > 180 {
            var acc = ""
            for ch in trimmed {
                if acc.utf8.count + String(ch).utf8.count > 180 { break }
                acc.append(ch)
            }
            trimmed = acc
        }
        return trimmed.isEmpty ? fallback : trimmed
    }

    public static func cleanRelativeDocPath(_ folderSegments: [String], title: String, ext: String = "md") -> String {
        let dirs = folderSegments.map { cleanSegment($0) }.filter { !$0.isEmpty }
        let base = cleanSegment(title)
        let file = ext.isEmpty ? base : "\(base).\(ext)"
        return dirs.isEmpty ? file : (dirs + [file]).joined(separator: "/")
    }

    public static func sanitizeFileName(_ raw: String, fallback: String = "未命名") -> String {
        cleanSegment(raw, fallback: fallback)
    }
}

// MARK: - 网页与导入文本编码识别（UTF-8 -> 标签 -> GB18030 vs Big5 -> Windows-1252）

public enum WebCharset {
    private static let gb18030Encoding = String.Encoding(rawValue: 0x8000_0632)
    private static let big5HkscsEncoding = String.Encoding(rawValue: 0x8000_0A06)
    private static let big5Encoding = String.Encoding(rawValue: 0x8000_0A03)

    public static func decode(_ data: Data, httpContentType: String? = nil) -> (text: String, encodingName: String) {
        if data.isEmpty { return ("", "utf-8") }
        // 1. BOM
        if data.starts(with: [0xEF, 0xBB, 0xBF]), let s = String(validating: data.dropFirst(3), as: UTF8.self) {
            return (s, "utf-8")
        }
        if data.starts(with: [0xFF, 0xFE]), data.count % 2 == 0, let s = String(data: data.dropFirst(2), encoding: .utf16LittleEndian) {
            return (s, "utf-16le")
        }
        if data.starts(with: [0xFE, 0xFF]), data.count % 2 == 0, let s = String(data: data.dropFirst(2), encoding: .utf16BigEndian) {
            return (s, "utf-16be")
        }
        // 2. 严格整段 UTF-8
        if let s = String(validating: data, as: UTF8.self) {
            return (s, "utf-8")
        }
        // 3. HTTP 头或前 2048 字节里的 <meta charset> / <?xml encoding>
        if let hint = extractCharsetLabel(httpContentType: httpContentType, headBytes: data.prefix(2048)) {
            if let decoded = decodeWithLabel(data, label: hint) {
                return (decoded, hint)
            }
        }
        // 4. GB18030 与 Big5 比谁更像正常中文
        let gbText = decodeGb18030(data)
        let b5Text = String(data: data, encoding: big5HkscsEncoding) ?? String(data: data, encoding: big5Encoding)
        switch (gbText, b5Text) {
        case (let g?, let b?):
            return chinesePlausibilityScore(g) >= chinesePlausibilityScore(b) ? (g, "gb18030") : (b, "big5")
        case (let g?, nil):
            return (g, "gb18030")
        case (nil, let b?):
            return (b, "big5")
        case (nil, nil):
            return (String(data: data, encoding: .windowsCP1252) ?? String(decoding: data, as: UTF8.self), "windows-1252")
        }
    }

    /// ZIP 条目名解码：bit 11 标了 UTF-8 按 UTF-8，没标也先试严格 UTF-8，不成再退 GB18030 / CP437。
    public static func decodeZipFileName(_ data: Data, utf8Flag: Bool) -> String {
        if let s = String(validating: data, as: UTF8.self) { return s }
        if !utf8Flag, let gb = decodeGb18030(data) { return gb }
        return String(data: data, encoding: .windowsCP1252) ?? String(decoding: data, as: UTF8.self)
    }

    private static func decodeGb18030(_ data: Data) -> String? {
        if let s = String(data: data, encoding: gb18030Encoding) { return s }
        // 单个 0x80 在 WHATWG GBK 里是 €，先把孤立 0x80 探一下
        var patched = Data()
        patched.reserveCapacity(data.count)
        let bytes = [UInt8](data)
        var i = 0
        while i < bytes.count {
            if bytes[i] == 0x80 {
                patched.append(contentsOf: [0xA2, 0xE3]) // GB18030 欧元符号 €
                i += 1
            } else if bytes[i] >= 0x81 && i + 1 < bytes.count {
                patched.append(bytes[i])
                patched.append(bytes[i + 1])
                i += 2
            } else {
                patched.append(bytes[i])
                i += 1
            }
        }
        return String(data: patched, encoding: gb18030Encoding)
    }

    private static func decodeWithLabel(_ data: Data, label: String) -> String? {
        let low = label.lowercased()
        if low == "utf-8" || low == "utf8" || low.hasPrefix("utf-16") {
            return String(validating: data, as: UTF8.self)
        }
        if low.contains("gb") || low == "chinese" || low.contains("58") {
            return decodeGb18030(data)
        }
        if low.contains("big5") || low.contains("hkscs") {
            return String(data: data, encoding: big5HkscsEncoding) ?? String(data: data, encoding: big5Encoding)
        }
        if low.contains("1252") || low.contains("8859-1") || low.contains("latin1") {
            return String(data: data, encoding: .windowsCP1252)
        }
        return nil
    }

    private static func extractCharsetLabel(httpContentType: String?, headBytes: Data) -> String? {
        if let ct = httpContentType, let found = matchCharset(in: ct) { return found }
        let asciiHead = String(decoding: headBytes, as: UTF8.self)
        return matchCharset(in: asciiHead)
    }

    private static func matchCharset(in text: String) -> String? {
        let patterns = [
            #"charset\s*=\s*["']?([A-Za-z0-9._-]+)"#,
            #"encoding\s*=\s*["']([A-Za-z0-9._-]+)["']"#,
        ]
        for pat in patterns {
            if let rx = try? NSRegularExpression(pattern: pat, options: [.caseInsensitive]),
               let m = rx.firstMatch(in: text, range: NSRange(text.startIndex..., in: text)),
               let r = Range(m.range(at: 1), in: text) {
                return String(text[r]).lowercased()
            }
        }
        return nil
    }

    private static func chinesePlausibilityScore(_ text: String) -> Int {
        var score = 0
        for scalar in text.unicodeScalars {
            let v = scalar.value
            if v == 0xFFFD { score -= 20 }
            else if (0x4E00...0x9FA5).contains(v) {
                // 常用汉字区加分，极冷僻字微加
                score += (v <= 0x9400) ? 4 : 1
            } else if (0x3000...0x303F).contains(v) || (0xFF00...0xFF5E).contains(v) {
                score += 3 // 中文标点
            } else if (0xE000...0xF8FF).contains(v) {
                score -= 15 // 私用区多半是解错了
            }
        }
        return score
    }
}

// MARK: - 原生安全 ZIP 读写器（支持中央目录、流式膨胀防炸弹、STORED 首项无扩展字段）

public enum SafeZip {
    public struct WriteItem: Sendable {
        public var path: String
        public var data: Data
        public var compress: Bool

        public init(path: String, data: Data, compress: Bool = true) {
            (self.path, self.data, self.compress) = (path, data, compress)
        }
    }

    public static func isZip(_ data: Data) -> Bool {
        data.count >= 4 && data[data.startIndex] == 0x50 && data[data.startIndex + 1] == 0x4B
    }

    public static func read(
        _ archive: Data,
        maxTotalBytes: Int = ArchiveLimits.maxTotalBytes,
        maxRatio: Int = ArchiveLimits.maxCompressionRatio
    ) throws -> [ArchiveEntry] {
        let bytes = [UInt8](archive)
        guard bytes.count >= 22 else {
            throw ImportTrouble.corrupted("压缩包不完整")
        }
        // 从尾部往前找 End of Central Directory (0x06054b50)
        let minSearch = max(0, bytes.count - 65_558)
        var eocdOffset = -1
        var pos = bytes.count - 22
        while pos >= minSearch {
            if bytes[pos] == 0x50 && bytes[pos + 1] == 0x4B && bytes[pos + 2] == 0x05 && bytes[pos + 3] == 0x06 {
                eocdOffset = pos
                break
            }
            pos -= 1
        }
        guard eocdOffset >= 0 else {
            throw ImportTrouble.corrupted("找不到 ZIP 中央目录")
        }

        var totalEntries = Int(readU16(bytes, eocdOffset + 10))
        var cdSize = Int(readU32(bytes, eocdOffset + 12))
        var cdOffset = Int(readU32(bytes, eocdOffset + 16))

        // ZIP64 EOCD Locator (0x07064b50) 紧挨在 EOCD 前面 20 字节
        if eocdOffset >= 20,
           bytes[eocdOffset - 20] == 0x50, bytes[eocdOffset - 19] == 0x4B,
           bytes[eocdOffset - 18] == 0x06, bytes[eocdOffset - 17] == 0x07 {
            let z64Offset = Int(readU64(bytes, eocdOffset - 12))
            if z64Offset >= 0 && z64Offset + 56 <= bytes.count,
               bytes[z64Offset] == 0x50, bytes[z64Offset + 1] == 0x4B,
               bytes[z64Offset + 2] == 0x06, bytes[z64Offset + 3] == 0x06 {
                totalEntries = Int(readU64(bytes, z64Offset + 32))
                cdSize = Int(readU64(bytes, z64Offset + 40))
                cdOffset = Int(readU64(bytes, z64Offset + 48))
            }
        }

        if totalEntries > ArchiveLimits.maxEntryCount {
            throw ImportTrouble.maliciousArchive("压缩包内文件数超过上限（\(ArchiveLimits.maxEntryCount)）")
        }
        guard cdOffset >= 0 && cdSize >= 0 && cdOffset + cdSize <= bytes.count else {
            throw ImportTrouble.corrupted("ZIP 中央目录偏移超出文件大小")
        }

        var results: [ArchiveEntry] = []
        var totalUncompressed = 0
        var ptr = cdOffset
        let cdEnd = cdOffset + cdSize

        while ptr + 46 <= cdEnd {
            guard bytes[ptr] == 0x50 && bytes[ptr + 1] == 0x4B && bytes[ptr + 2] == 0x01 && bytes[ptr + 3] == 0x02 else {
                break
            }
            let versionMadeBy = readU16(bytes, ptr + 4)
            let flags = readU16(bytes, ptr + 8)
            let method = readU16(bytes, ptr + 10)
            let dosTime = readU16(bytes, ptr + 12)
            let dosDate = readU16(bytes, ptr + 14)
            var compSize = Int(readU32(bytes, ptr + 20))
            var uncompSize = Int(readU32(bytes, ptr + 24))
            let nameLen = Int(readU16(bytes, ptr + 28))
            let extraLen = Int(readU16(bytes, ptr + 30))
            let commentLen = Int(readU16(bytes, ptr + 32))
            let externalAttr = readU32(bytes, ptr + 38)
            var localHeaderOffset = Int(readU32(bytes, ptr + 42))

            let headerEnd = ptr + 46 + nameLen + extraLen + commentLen
            guard headerEnd <= bytes.count else {
                throw ImportTrouble.corrupted("ZIP 条目头损坏")
            }

            // ZIP64 扩展字段
            if compSize == 0xFFFF_FFFF || uncompSize == 0xFFFF_FFFF || localHeaderOffset == 0xFFFF_FFFF {
                var ep = ptr + 46 + nameLen
                let epEnd = ep + extraLen
                while ep + 4 <= epEnd {
                    let tag = readU16(bytes, ep)
                    let sz = Int(readU16(bytes, ep + 2))
                    if tag == 0x0001 {
                        var zp = ep + 4
                        if uncompSize == 0xFFFF_FFFF && zp + 8 <= ep + 4 + sz { uncompSize = Int(readU64(bytes, zp)); zp += 8 }
                        if compSize == 0xFFFF_FFFF && zp + 8 <= ep + 4 + sz { compSize = Int(readU64(bytes, zp)); zp += 8 }
                        if localHeaderOffset == 0xFFFF_FFFF && zp + 8 <= ep + 4 + sz { localHeaderOffset = Int(readU64(bytes, zp)) }
                        break
                    }
                    ep += 4 + sz
                }
            }

            let nameData = Data(bytes[(ptr + 46)..<(ptr + 46 + nameLen)])
            ptr = headerEnd

            // 跳过符号链接（UNIX creator = 3）
            if (versionMadeBy >> 8) == 3 {
                let unixMode = (externalAttr >> 16) & 0xF000
                if unixMode == 0xA000 { continue }
            }

            let rawName = WebCharset.decodeZipFileName(nameData, utf8Flag: (flags & 0x0800) != 0)
            if rawName.hasSuffix("/") { continue }
            guard let cleanPath = try ImportNames.sanitizeArchivePath(rawName) else { continue }

            // 加密 ZIP 条目
            if (flags & 0x0001) != 0 {
                throw ImportTrouble.unsupportedFormat("压缩包已设密码，请先解压后再导入")
            }
            if uncompSize > ArchiveLimits.maxSingleEntryBytes {
                throw ImportTrouble.maliciousArchive("单个文件超过 256 MB 上限：\(cleanPath)")
            }
            if compSize > 0 && uncompSize > 1_048_576 && uncompSize / max(1, compSize) > maxRatio {
                throw ImportTrouble.maliciousArchive("压缩包膨胀比超过 \(maxRatio) 倍，已停止读取")
            }

            guard localHeaderOffset >= 0 && localHeaderOffset + 30 <= bytes.count,
                  bytes[localHeaderOffset] == 0x50, bytes[localHeaderOffset + 1] == 0x4B,
                  bytes[localHeaderOffset + 2] == 0x03, bytes[localHeaderOffset + 3] == 0x04
            else {
                throw ImportTrouble.corrupted("ZIP 本地文件头损坏：\(cleanPath)")
            }
            let lNameLen = Int(readU16(bytes, localHeaderOffset + 26))
            let lExtraLen = Int(readU16(bytes, localHeaderOffset + 28))
            let dataStart = localHeaderOffset + 30 + lNameLen + lExtraLen
            guard dataStart >= 0 && dataStart + compSize <= bytes.count else {
                throw ImportTrouble.corrupted("ZIP 数据区越界：\(cleanPath)")
            }

            let entryData: Data
            let remainingBudget = maxTotalBytes - totalUncompressed
            if remainingBudget < 0 {
                throw ImportTrouble.maliciousArchive("压缩包解压总量超过上限")
            }
            switch method {
            case 0:
                if compSize > remainingBudget {
                    throw ImportTrouble.maliciousArchive("压缩包解压总量超过上限")
                }
                entryData = Data(bytes[dataStart..<(dataStart + compSize)])
            case 8:
                let maxAllowedForEntry = min(
                    ArchiveLimits.maxSingleEntryBytes,
                    remainingBudget,
                    compSize > 0 ? max(1_048_576, compSize * maxRatio) : 1_048_576
                )
                entryData = try inflateRaw(bytes, offset: dataStart, length: compSize, maxOutput: maxAllowedForEntry, ratioLimit: maxRatio)
            default:
                throw ImportTrouble.unsupportedFormat("不支持的 ZIP 压缩算法（method=\(method)）")
            }

            totalUncompressed += entryData.count
            if totalUncompressed > maxTotalBytes {
                throw ImportTrouble.maliciousArchive("压缩包解压总量超过上限")
            }

            results.append(ArchiveEntry(path: cleanPath, data: entryData, modified: dosDateTime(date: dosDate, time: dosTime)))
        }
        return results
    }

    /// 生成标准 ZIP（EPUB 3.3 要求第一项 `mimetype` 为 STORED 且扩展字段长度为 0，这里所有条目扩展字段均为 0）。
    public static func readEntries(from archive: Data) throws -> [ArchiveEntry] {
        try read(archive)
    }

    public static func writeZip(_ items: [(path: String, data: Data, compress: Bool)]) -> Data {
        (try? write(items.map { WriteItem(path: $0.path, data: $0.data, compress: $0.compress) })) ?? Data()
    }

    public static func write(_ items: [WriteItem]) throws -> Data {
        var out = Data()
        var central = Data()
        var recordsCount: UInt16 = 0

        for item in items {
            let nameBytes = [UInt8](item.path.utf8)
            let rawBytes = [UInt8](item.data)
            let crc = computeCRC32(rawBytes)
            let shouldCompress = item.compress && !rawBytes.isEmpty
            let compressed: [UInt8]
            let method: UInt16
            if shouldCompress, let deflated = try? deflateRaw(rawBytes), deflated.count < rawBytes.count {
                compressed = deflated
                method = 8
            } else {
                compressed = rawBytes
                method = 0
            }

            let localOffset = UInt32(out.count)
            // Local file header (30 bytes, zero extra field!)
            appendU32(&out, 0x0403_4B50)
            appendU16(&out, 20)
            appendU16(&out, 0x0800) // UTF-8 filename bit
            appendU16(&out, method)
            appendU16(&out, 0)
            appendU16(&out, 0x5998) // 2026-12-24
            appendU32(&out, crc)
            appendU32(&out, UInt32(compressed.count))
            appendU32(&out, UInt32(rawBytes.count))
            appendU16(&out, UInt16(nameBytes.count))
            appendU16(&out, 0) // extra length MUST be 0 for EPUB mimetype!
            out.append(contentsOf: nameBytes)
            out.append(contentsOf: compressed)

            // Central directory header (46 bytes)
            appendU32(&central, 0x0201_4B50)
            appendU16(&central, 20)
            appendU16(&central, 20)
            appendU16(&central, 0x0800)
            appendU16(&central, method)
            appendU16(&central, 0)
            appendU16(&central, 0x5998)
            appendU32(&central, crc)
            appendU32(&central, UInt32(compressed.count))
            appendU32(&central, UInt32(rawBytes.count))
            appendU16(&central, UInt16(nameBytes.count))
            appendU16(&central, 0)
            appendU16(&central, 0)
            appendU16(&central, 0)
            appendU16(&central, 0)
            appendU32(&central, 0)
            appendU32(&central, localOffset)
            central.append(contentsOf: nameBytes)
            recordsCount &+= 1
        }

        let cdOffset = UInt32(out.count)
        out.append(central)
        // EOCD (22 bytes)
        appendU32(&out, 0x0605_4B50)
        appendU16(&out, 0)
        appendU16(&out, 0)
        appendU16(&out, recordsCount)
        appendU16(&out, recordsCount)
        appendU32(&out, UInt32(central.count))
        appendU32(&out, cdOffset)
        appendU16(&out, 0)
        return out
    }

    // MARK: zlib 流式解压缩与压缩

    static func inflateRaw(
        _ bytes: [UInt8],
        offset: Int,
        length: Int,
        maxOutput: Int,
        ratioLimit: Int,
        windowBits: Int32 = -MAX_WBITS
    ) throws -> Data {
        if length == 0 { return Data() }
        var stream = z_stream()
        let initRc = inflateInit2_(&stream, windowBits, ZLIB_VERSION, Int32(MemoryLayout<z_stream>.size))
        guard initRc == Z_OK else {
            throw ImportTrouble.corrupted("解压初始化失败")
        }
        defer { inflateEnd(&stream) }

        var output = Data()
        let chunkSize = 32_768
        var buffer = [UInt8](repeating: 0, count: chunkSize)

        try bytes.withUnsafeBufferPointer { srcPtr in
            stream.next_in = UnsafeMutablePointer(mutating: srcPtr.baseAddress! + offset)
            stream.avail_in = uInt(length)

            while true {
                let rc: Int32 = buffer.withUnsafeMutableBufferPointer { dstPtr in
                    stream.next_out = dstPtr.baseAddress
                    stream.avail_out = uInt(chunkSize)
                    return CZlib.inflate(&stream, Z_NO_FLUSH)
                }
                let produced = chunkSize - Int(stream.avail_out)
                if produced > 0 {
                    if output.count + produced > maxOutput {
                        if length > 0 && (output.count + produced) > 1_048_576 && (output.count + produced) / max(1, length) > ratioLimit {
                            throw ImportTrouble.maliciousArchive("压缩包膨胀比超过 \(ratioLimit) 倍，已停止读取")
                        }
                        throw ImportTrouble.maliciousArchive("压缩包解压大小超过安全上限")
                    }
                    output.append(buffer, count: produced)
                }
                if rc == Z_STREAM_END { break }
                if rc != Z_OK {
                    if rc == Z_BUF_ERROR && stream.avail_in == 0 { break }
                    throw ImportTrouble.corrupted("压缩数据损坏（zlib=\(rc)）")
                }
            }
        }
        return output
    }

    static func deflateRaw(_ bytes: [UInt8], windowBits: Int32 = -MAX_WBITS) throws -> [UInt8] {
        var stream = z_stream()
        let initRc = deflateInit2_(
            &stream, Z_DEFAULT_COMPRESSION, Z_DEFLATED, windowBits, 8, Z_DEFAULT_STRATEGY,
            ZLIB_VERSION, Int32(MemoryLayout<z_stream>.size)
        )
        guard initRc == Z_OK else { throw ImportTrouble.corrupted("压缩初始化失败") }
        defer { deflateEnd(&stream) }

        var out: [UInt8] = []
        let chunkSize = 32_768
        var buffer = [UInt8](repeating: 0, count: chunkSize)

        bytes.withUnsafeBufferPointer { srcPtr in
            stream.next_in = UnsafeMutablePointer(mutating: srcPtr.baseAddress)
            stream.avail_in = uInt(bytes.count)
            repeat {
                buffer.withUnsafeMutableBufferPointer { dstPtr in
                    stream.next_out = dstPtr.baseAddress
                    stream.avail_out = uInt(chunkSize)
                    _ = CZlib.deflate(&stream, Z_FINISH)
                }
                let produced = chunkSize - Int(stream.avail_out)
                if produced > 0 { out.append(contentsOf: buffer[0..<produced]) }
            } while stream.avail_out == 0
        }
        return out
    }

    static func gzipCompress(_ data: Data) throws -> Data {
        Data(try deflateRaw([UInt8](data), windowBits: MAX_WBITS + 16))
    }

    private static func computeCRC32(_ bytes: [UInt8]) -> UInt32 {
        var crc = CZlib.crc32(0, nil, 0)
        bytes.withUnsafeBufferPointer { ptr in
            if let base = ptr.baseAddress, !bytes.isEmpty {
                crc = CZlib.crc32(crc, base, uInt(bytes.count))
            }
        }
        return UInt32(truncatingIfNeeded: crc)
    }

    private static func readU16(_ b: [UInt8], _ o: Int) -> UInt16 {
        UInt16(b[o]) | (UInt16(b[o + 1]) << 8)
    }

    private static func readU32(_ b: [UInt8], _ o: Int) -> UInt32 {
        UInt32(b[o]) | (UInt32(b[o + 1]) << 8) | (UInt32(b[o + 2]) << 16) | (UInt32(b[o + 3]) << 24)
    }

    private static func readU64(_ b: [UInt8], _ o: Int) -> UInt64 {
        var v: UInt64 = 0
        for i in 0..<8 { v |= UInt64(b[o + i]) << (i * 8) }
        return v
    }

    private static func appendU16(_ d: inout Data, _ v: UInt16) {
        d.append(UInt8(v & 0xFF))
        d.append(UInt8((v >> 8) & 0xFF))
    }

    private static func appendU32(_ d: inout Data, _ v: UInt32) {
        for shift in stride(from: 0, to: 32, by: 8) {
            d.append(UInt8((v >> shift) & 0xFF))
        }
    }

    private static func dosDateTime(date: UInt16, time: UInt16) -> Date? {
        if date == 0 { return nil }
        var comps = DateComponents()
        comps.calendar = Calendar(identifier: .gregorian)
        comps.timeZone = TimeZone(secondsFromGMT: 0)
        comps.year = Int((date >> 9) & 0x7F) + 1980
        comps.month = max(1, Int((date >> 5) & 0x0F))
        comps.day = max(1, Int(date & 0x1F))
        comps.hour = Int((time >> 11) & 0x1F)
        comps.minute = Int((time >> 5) & 0x3F)
        comps.second = Int((time & 0x1F) * 2)
        return comps.date
    }
}

// MARK: - 原生安全 TAR / .tar.gz 读写器（支持 ustar、GNU LongLink、PAX path，用于语雀 .lakebook）

public enum SafeTar {
    public static func isGzip(_ data: Data) -> Bool {
        data.count >= 2 && data[data.startIndex] == 0x1F && data[data.startIndex + 1] == 0x8B
    }

    public static func read(
        _ rawArchive: Data,
        maxTotalBytes: Int = ArchiveLimits.maxTotalBytes,
        maxRatio: Int = ArchiveLimits.maxCompressionRatio
    ) throws -> [ArchiveEntry] {
        let tarData: Data
        if isGzip(rawArchive) {
            let src = [UInt8](rawArchive)
            let cap = min(maxTotalBytes, max(1_048_576, src.count * maxRatio))
            tarData = try SafeZip.inflateRaw(src, offset: 0, length: src.count, maxOutput: cap, ratioLimit: maxRatio, windowBits: MAX_WBITS + 32)
        } else {
            tarData = rawArchive
        }

        let bytes = [UInt8](tarData)
        var offset = 0
        var results: [ArchiveEntry] = []
        var totalBytes = 0
        var nextLongName: String?
        var nextPaxPath: String?

        while offset + 512 <= bytes.count {
            let header = bytes[offset..<(offset + 512)]
            if header.allSatisfy({ $0 == 0 }) { break }

            let nameRaw = readNullTerminated(bytes, offset, 100)
            let sizeOctal = readNullTerminated(bytes, offset + 124, 12).trimmingCharacters(in: .whitespaces)
            let mtimeOctal = readNullTerminated(bytes, offset + 136, 12).trimmingCharacters(in: .whitespaces)
            let typeFlag = bytes[offset + 156]
            let prefixRaw = readNullTerminated(bytes, offset + 345, 155)

            let size = Int(sizeOctal, radix: 8) ?? 0
            let dataStart = offset + 512
            guard size >= 0 && dataStart + size <= bytes.count else {
                throw ImportTrouble.corrupted("TAR 条目长度越界")
            }
            let paddedBlocks = ((size + 511) / 512) * 512
            offset = dataStart + paddedBlocks

            if typeFlag == 0x4C { // GNU LongLink 'L'
                nextLongName = String(decoding: bytes[dataStart..<(dataStart + size)], as: UTF8.self)
                    .trimmingCharacters(in: CharacterSet(charactersIn: "\0"))
                continue
            }
            if typeFlag == 0x78 || typeFlag == 0x67 { // PAX 'x' / 'g'
                let paxText = String(decoding: bytes[dataStart..<(dataStart + size)], as: UTF8.self)
                if let p = parsePaxPath(paxText) {
                    if typeFlag == 0x78 { nextPaxPath = p }
                }
                continue
            }

            let combinedName: String
            if let pax = nextPaxPath {
                combinedName = pax
                nextPaxPath = nil
                nextLongName = nil
            } else if let long = nextLongName {
                combinedName = long
                nextLongName = nil
            } else if !prefixRaw.isEmpty {
                combinedName = prefixRaw + "/" + nameRaw
            } else {
                combinedName = nameRaw
            }

            // 只保留常规文件（'0' 或 '\0'）；跳过目录 '5' 和符号链接 '1'/'2'
            guard typeFlag == 0 || typeFlag == 0x30 else { continue }
            guard let cleanPath = try ImportNames.sanitizeArchivePath(combinedName) else { continue }

            totalBytes += size
            if totalBytes > maxTotalBytes || results.count >= ArchiveLimits.maxEntryCount {
                throw ImportTrouble.maliciousArchive("TAR 包内容超过安全上限")
            }
            let modDate = Int64(mtimeOctal, radix: 8).map { Date(timeIntervalSince1970: TimeInterval($0)) }
            results.append(ArchiveEntry(path: cleanPath, data: Data(bytes[dataStart..<(dataStart + size)]), modified: modDate))
        }
        return results
    }

    /// 供单元测试现压 `.lakebook` (`.tar.gz`) 用。
    public static func writeTarGz(_ entries: [(path: String, data: Data)]) throws -> Data {
        var tar = Data()
        for item in entries {
            var block = [UInt8](repeating: 0, count: 512)
            let nameBytes = [UInt8](item.path.utf8.prefix(99))
            for (i, b) in nameBytes.enumerated() { block[i] = b }
            writeOctal(&block, offset: 100, length: 8, value: 0o644)
            writeOctal(&block, offset: 124, length: 12, value: item.data.count)
            writeOctal(&block, offset: 136, length: 12, value: 1_766_534_400)
            block[156] = 0x30 // '0'
            let magic = [UInt8]("ustar\000".utf8)
            for (i, b) in magic.enumerated() where 257 + i < 512 { block[257 + i] = b }
            for i in 148..<156 { block[i] = 0x20 }
            let sum = block.reduce(0) { $0 + Int($1) }
            writeOctal(&block, offset: 148, length: 7, value: sum)
            tar.append(contentsOf: block)
            tar.append(item.data)
            let rem = item.data.count % 512
            if rem != 0 {
                tar.append(Data(repeating: 0, count: 512 - rem))
            }
        }
        tar.append(Data(repeating: 0, count: 1024))
        return try SafeZip.gzipCompress(tar)
    }

    private static func writeOctal(_ block: inout [UInt8], offset: Int, length: Int, value: Int) {
        let s = String(value, radix: 8)
        let padded = String(repeating: "0", count: max(0, length - 1 - s.count)) + s
        for (i, b) in padded.utf8.prefix(length - 1).enumerated() {
            block[offset + i] = b
        }
        block[offset + length - 1] = 0
    }

    private static func readNullTerminated(_ bytes: [UInt8], _ offset: Int, _ maxLen: Int) -> String {
        var end = offset
        let limit = min(bytes.count, offset + maxLen)
        while end < limit && bytes[end] != 0 { end += 1 }
        return WebCharset.decodeZipFileName(Data(bytes[offset..<end]), utf8Flag: true)
    }

    private static func parsePaxPath(_ pax: String) -> String? {
        for line in pax.split(separator: "\n") {
            if let sp = line.firstIndex(of: " ") {
                let kv = line[line.index(after: sp)...]
                if kv.hasPrefix("path=") {
                    return String(kv.dropFirst("path=".count))
                }
            }
        }
        return nil
    }
}

// MARK: - MD5（Evernote `<en-media hash>` 匹配）与 ENC0 解密、JPEG GPS EXIF 剥离

public enum ImportCrypto {
    public static func stripJpegGpsExif(_ data: Data) -> Data {
        stripExifMetadata(data)
    }

    public static func sniffImageType(_ data: Data) -> (ext: String, mime: String)? {
        sniffImageFormat(data).map { ($0.ext, $0.mime) }
    }
    static func md5Hex(_ data: Data) -> String {
        #if canImport(CryptoKit)
        let digest = Insecure.MD5.hash(data: data)
        return digest.map { String(format: "%02x", $0) }.joined()
        #else
        return Digest.hex(data)
        #endif
    }

    /// Evernote `ENC0` 加密块解密（PBKDF2-HMAC-SHA256 50000 轮 + AES-128-CBC + HMAC-SHA256 校验）。
    static func decryptEvernoteENC0(base64Payload: String, passphrase: String) -> String? {
        guard let raw = Data(base64Encoded: base64Payload.trimmingCharacters(in: .whitespacesAndNewlines)),
              raw.count > 4 + 16 + 16 + 16 + 32,
              String(decoding: raw.prefix(4), as: UTF8.self) == "ENC0"
        else { return nil }
        #if canImport(CommonCrypto)
        let salt = [UInt8](raw[4..<20])
        let salthmac = [UInt8](raw[20..<36])
        let iv = [UInt8](raw[36..<52])
        let cipherBody = [UInt8](raw[52..<(raw.count - 32)])
        let expectedHmac = [UInt8](raw[(raw.count - 32)...])
        let passBytes = [UInt8](passphrase.utf8)

        var hmacKey = [UInt8](repeating: 0, count: 16)
        let r1 = CCKeyDerivationPBKDF(
            CCPBKDFAlgorithm(kCCPBKDF2), passphrase, passBytes.count,
            salthmac, salthmac.count, CCPseudoRandomAlgorithm(kCCPRFHmacAlgSHA256),
            50_000, &hmacKey, 16
        )
        guard r1 == kCCSuccess else { return nil }

        let signedSlice = [UInt8](raw[0..<(raw.count - 32)])
        var actualHmac = [UInt8](repeating: 0, count: 32)
        CCHmac(CCHmacAlgorithm(kCCHmacAlgSHA256), hmacKey, hmacKey.count, signedSlice, signedSlice.count, &actualHmac)
        var diff: UInt8 = 0
        for i in 0..<32 { diff |= actualHmac[i] ^ expectedHmac[i] }
        guard diff == 0 else { return nil }

        var aesKey = [UInt8](repeating: 0, count: 16)
        let r2 = CCKeyDerivationPBKDF(
            CCPBKDFAlgorithm(kCCPBKDF2), passphrase, passBytes.count,
            salt, salt.count, CCPseudoRandomAlgorithm(kCCPRFHmacAlgSHA256),
            50_000, &aesKey, 16
        )
        guard r2 == kCCSuccess else { return nil }

        var plainBuf = [UInt8](repeating: 0, count: cipherBody.count + kCCBlockSizeAES128)
        var plainLen = 0
        let r3 = CCCrypt(
            CCOperation(kCCDecrypt), CCAlgorithm(kCCAlgorithmAES), CCOptions(kCCOptionPKCS7Padding),
            aesKey, aesKey.count, iv, cipherBody, cipherBody.count, &plainBuf, plainBuf.count, &plainLen
        )
        guard r3 == kCCSuccess else { return nil }
        return String(decoding: plainBuf[0..<plainLen], as: UTF8.self)
        #else
        return nil
        #endif
    }

    /// 外发（图床、静态网站）前剥掉 JPEG 的 APP1 EXIF（含 GPS 坐标），保留 APP0 JFIF 与图像本体字节无损。
    public static func stripExifMetadata(_ data: Data) -> Data {
        let bytes = [UInt8](data)
        guard bytes.count > 4 && bytes[0] == 0xFF && bytes[1] == 0xD8 else { return data }
        var out = Data([0xFF, 0xD8])
        var i = 2
        while i + 1 < bytes.count {
            guard bytes[i] == 0xFF else {
                out.append(contentsOf: bytes[i...])
                break
            }
            let marker = bytes[i + 1]
            if marker == 0xDA || marker == 0xD9 { // SOS 或 EOI：后面是压缩图像流，原样接上
                out.append(contentsOf: bytes[i...])
                break
            }
            if marker == 0x00 || (0xD0...0xD7).contains(marker) {
                out.append(bytes[i])
                out.append(marker)
                i += 2
                continue
            }
            guard i + 3 < bytes.count else {
                out.append(contentsOf: bytes[i...])
                break
            }
            let segLen = (Int(bytes[i + 2]) << 8) | Int(bytes[i + 3])
            guard segLen >= 2 && i + 2 + segLen <= bytes.count else {
                out.append(contentsOf: bytes[i...])
                break
            }
            // 0xE1 = APP1 (Exif / XMP)，含拍摄地点 GPS，外发时去掉
            if marker != 0xE1 {
                out.append(contentsOf: bytes[i..<(i + 2 + segLen)])
            }
            i += 2 + segLen
        }
        return out
    }

    /// 按文件魔数判断真实图片类型（不信 URL 后缀和 Content-Type）。
    public static func sniffImageFormat(_ data: Data) -> (mime: String, ext: String)? {
        let b = [UInt8](data.prefix(16))
        if b.count >= 8 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47 {
            return ("image/png", "png")
        }
        if b.count >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF {
            return ("image/jpeg", "jpg")
        }
        if b.count >= 6 && b[0] == 0x47 && b[1] == 0x49 && b[2] == 0x46 && b[3] == 0x38 {
            return ("image/gif", "gif")
        }
        if b.count >= 12 && b[0] == 0x52 && b[1] == 0x49 && b[2] == 0x46 && b[3] == 0x46 &&
            b[8] == 0x57 && b[9] == 0x45 && b[10] == 0x42 && b[11] == 0x50 {
            return ("image/webp", "webp")
        }
        if b.count >= 2 && b[0] == 0x42 && b[1] == 0x4D {
            return ("image/bmp", "bmp")
        }
        let headStr = String(decoding: data.prefix(256), as: UTF8.self).trimmingCharacters(in: .whitespacesAndNewlines)
        if headStr.hasPrefix("<svg") || (headStr.hasPrefix("<?xml") && headStr.contains("<svg")) {
            return ("image/svg+xml", "svg")
        }
        return nil
    }
}
