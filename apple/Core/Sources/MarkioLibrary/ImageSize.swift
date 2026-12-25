import Foundation

/// 只读文件头，算出图片的像素宽高（含 JPEG EXIF 旋转方向与 SVG 视口），无需整张解码。
public enum ImageSize {
    public static func of(_ data: Data) -> (width: Int, height: Int)? {
        guard let (w, h) = read(data), w > 0, h > 0, w <= 100_000, h <= 100_000 else { return nil }
        return (w, h)
    }

    private static func read(_ data: Data) -> (Int, Int)? {
        let count = data.count
        if count >= 24, data[0] == 0x89, data[1] == 0x50, data[2] == 0x4E, data[3] == 0x47 {
            return (u32BE(data, 16), u32BE(data, 20))
        }
        if count >= 10, data[0] == 0x47, data[1] == 0x49, data[2] == 0x46, data[3] == 0x38 {
            return (u16LE(data, 6), u16LE(data, 8))
        }
        if count >= 26, data[0] == 0x42, data[1] == 0x4D {
            let w = Int(Int32(bitPattern: UInt32(u32LE(data, 18))))
            let h = Int(Int32(bitPattern: UInt32(u32LE(data, 22))))
            return (w, abs(h))
        }
        if count >= 30,
           data[0] == 0x52, data[1] == 0x49, data[2] == 0x46, data[3] == 0x46,
           data[8] == 0x57, data[9] == 0x45, data[10] == 0x42, data[11] == 0x50
        {
            return webp(data)
        }
        if count >= 4, data[0] == 0xFF, data[1] == 0xD8 {
            return jpeg(data)
        }
        return svg(data)
    }

    private static func u16BE(_ d: Data, _ at: Int) -> Int { (Int(d[at]) << 8) | Int(d[at + 1]) }
    private static func u16LE(_ d: Data, _ at: Int) -> Int { Int(d[at]) | (Int(d[at + 1]) << 8) }
    private static func u24LE(_ d: Data, _ at: Int) -> Int { Int(d[at]) | (Int(d[at + 1]) << 8) | (Int(d[at + 2]) << 16) }

    private static func u32BE(_ d: Data, _ at: Int) -> Int {
        (Int(d[at]) << 24) | (Int(d[at + 1]) << 16) | (Int(d[at + 2]) << 8) | Int(d[at + 3])
    }

    private static func u32LE(_ d: Data, _ at: Int) -> Int {
        Int(d[at]) | (Int(d[at + 1]) << 8) | (Int(d[at + 2]) << 16) | (Int(d[at + 3]) << 24)
    }

    private static func webp(_ d: Data) -> (Int, Int)? {
        let tag = String(bytes: d[12..<16], encoding: .ascii)
        switch tag {
        case "VP8X":
            guard d.count >= 30 else { return nil }
            return (u24LE(d, 24) + 1, u24LE(d, 27) + 1)
        case "VP8L":
            guard d.count >= 25 else { return nil }
            let bits = UInt32(bitPattern: Int32(truncatingIfNeeded: u32LE(d, 21)))
            return (Int(bits & 0x3FFF) + 1, Int((bits >> 14) & 0x3FFF) + 1)
        case "VP8 ":
            guard d.count >= 30 else { return nil }
            return (u16LE(d, 26) & 0x3FFF, u16LE(d, 28) & 0x3FFF)
        default:
            return nil
        }
    }

    private static func jpeg(_ d: Data) -> (Int, Int)? {
        var at = 2
        var isTurned = false
        while at + 4 <= d.count {
            guard d[at] == 0xFF else { return nil }
            let mark = d[at + 1]
            if mark == 0xFF {
                at += 1
                continue
            }
            if mark == 0xD9 || mark == 0xDA { return nil }
            let len = u16BE(d, at + 2)
            guard len >= 2, at + 2 + len <= d.count else { return nil }
            let bodyStart = at + 4
            if (0xC0...0xCF).contains(mark), mark != 0xC4, mark != 0xC8, mark != 0xCC {
                guard len >= 7 else { return nil }
                let h = u16BE(d, bodyStart + 1)
                let w = u16BE(d, bodyStart + 3)
                return isTurned ? (h, w) : (w, h)
            }
            if mark == 0xE1, len >= 14,
               d[bodyStart] == 0x45, d[bodyStart + 1] == 0x78, d[bodyStart + 2] == 0x69, d[bodyStart + 3] == 0x66,
               d[bodyStart + 4] == 0, d[bodyStart + 5] == 0
            {
                let tiffStart = bodyStart + 6
                let tiffEnd = at + 2 + len
                isTurned = orientation(d, start: tiffStart, end: tiffEnd) >= 5
            }
            at += 2 + len
        }
        return nil
    }

    private static func orientation(_ d: Data, start: Int, end: Int) -> Int {
        let len = end - start
        guard len >= 8 else { return 1 }
        let isLittle = d[start] == 0x49
        func two(_ off: Int) -> Int { isLittle ? u16LE(d, start + off) : u16BE(d, start + off) }
        func four(_ off: Int) -> Int { isLittle ? u32LE(d, start + off) : u32BE(d, start + off) }
        let ifd = four(4)
        guard ifd >= 8, ifd + 2 <= len else { return 1 }
        let count = two(ifd)
        var pos = ifd + 2
        for _ in 0..<count {
            guard pos + 12 <= len else { break }
            if two(pos) == 0x0112 { return two(pos + 8) }
            pos += 12
        }
        return 1
    }

    private static func svg(_ data: Data) -> (Int, Int)? {
        let head = data.prefix(2048)
        guard let text = String(data: head, encoding: .utf8),
              let svgRange = text.range(of: "<svg", options: .caseInsensitive)
        else { return nil }
        let tail = text[svgRange.lowerBound...]
        let tagEnd = tail.firstIndex(of: ">") ?? tail.endIndex
        let tag = String(tail[..<tagEnd])

        func attr(_ name: String) -> Double? {
            guard let r = tag.range(of: "\\b\(name)\\s*=\\s*[\"']([^\"']+)[\"']", options: [.regularExpression, .caseInsensitive]) else { return nil }
            let raw = String(tag[r])
            guard let q1 = raw.firstIndex(where: { $0 == "\"" || $0 == "'" }),
                  let q2 = raw[raw.index(after: q1)...].firstIndex(of: raw[q1])
            else { return nil }
            let val = raw[raw.index(after: q1)..<q2].trimmingCharacters(in: .whitespaces)
            if val.hasSuffix("%") { return nil }
            let digits = val.prefix { $0.isNumber || $0 == "." }
            return Double(digits)
        }

        if let w = attr("width"), let h = attr("height"), w > 0, h > 0 {
            return (Int(w.rounded()), Int(h.rounded()))
        }
        if let vbRange = tag.range(of: "\\bviewBox\\s*=\\s*[\"']([^\"']+)[\"']", options: [.regularExpression, .caseInsensitive]) {
            let raw = String(tag[vbRange])
            if let q1 = raw.firstIndex(where: { $0 == "\"" || $0 == "'" }),
               let q2 = raw[raw.index(after: q1)...].firstIndex(of: raw[q1])
            {
                let nums = raw[raw.index(after: q1)..<q2]
                    .split { $0.isWhitespace || $0 == "," }
                    .compactMap { Double($0) }
                if nums.count == 4, nums[2] > 0, nums[3] > 0 {
                    return (Int(nums[2].rounded()), Int(nums[3].rounded()))
                }
            }
        }
        return nil
    }
}
