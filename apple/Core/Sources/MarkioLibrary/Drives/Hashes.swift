import Foundation

/// OneDrive 给文件算的散列，微软自己定的一种。
///
/// 隔着 160 个字节对调两处，算出来还是一样，所以只拿来核对取没取全，和认图片这类附件；一篇字换过几行，不能靠它说没变。
enum QuickXor {
    private static let bits = 160, step = 11, size = bits / 8

    static func of(_ data: Data) -> String {
        var stacked = [UInt8](repeating: 0, count: bits)
        data.withUnsafeBytes { raw in
            let bytes = raw.bindMemory(to: UInt8.self)
            var offset = 0
            while offset + bits <= bytes.count {
                for i in 0..<bits { stacked[i] ^= bytes[offset + i] }
                offset += bits
            }
            for i in 0..<(bytes.count - offset) { stacked[i] ^= bytes[offset + i] }
        }
        var hash = [UInt8](repeating: 0, count: size)
        for at in 0..<bits {
            let bit = (at * step) % bits
            let place = bit / 8, shift = bit % 8
            hash[place] ^= stacked[at] << shift
            if shift > 0 { hash[(place + 1) % size] ^= stacked[at] >> (8 - shift) }
        }
        var length = UInt64(data.count).littleEndian
        withUnsafeBytes(of: &length) { lenBytes in
            for at in 0..<8 { hash[size - 8 + at] ^= lenBytes[at] }
        }
        return Data(hash).base64EncodedString()
    }

    /// 像是这一种，不是别的。
    static func isOne(_ hash: String?) -> Bool {
        guard let hash, hash.utf8.count == 28, let decoded = Data(base64Encoded: hash) else { return false }
        return decoded.count == size
    }
}

/// Dropbox 给文件算的散列：每 4 MiB 算一次 SHA-256，拼起来再算一次。
enum ContentHash {
    private static let block = 4 << 20

    static func of(_ data: Data) -> String {
        var all = Sum(.sha256)
        var at = 0
        while at < data.count {
            let end = min(at + block, data.count)
            let part = Digest.sha256(data.subdata(in: at..<end))
            all.add(Data(part))
            at = end
        }
        return Digest.hex(all.done())
    }

    static func isOne(_ hash: String?) -> Bool {
        guard let hash, hash.utf8.count == 64 else { return false }
        return hash.utf8.allSatisfy { 48...57 ~= $0 || 97...102 ~= $0 }
    }
}
