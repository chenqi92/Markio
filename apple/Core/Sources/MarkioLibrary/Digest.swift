import Foundation
#if canImport(CryptoKit)
import CryptoKit
#endif

/// SHA-256，认内容和给请求签名用。
package enum Digest {
    package static func hex(_ data: Data) -> String { hex(sha256(data)) }

    static func hex(_ bytes: [UInt8]) -> String {
        let digits = Array("0123456789abcdef".utf8)
        return String(decoding: bytes.flatMap { [digits[Int($0 >> 4)], digits[Int($0 & 15)]] }, as: UTF8.self)
    }

    static func hmac(_ key: [UInt8], _ text: String) -> [UInt8] {
        #if canImport(CryptoKit)
        return Array(HMAC<SHA256>.authenticationCode(for: Data(text.utf8), using: SymmetricKey(data: key)))
        #else
        var block = key.count > 64 ? sha256(Data(key)) : key
        block += [UInt8](repeating: 0, count: 64 - block.count)
        let inner = sha256(Data(block.map { $0 ^ 0x36 }) + Data(text.utf8))
        return sha256(Data(block.map { $0 ^ 0x5c } + inner))
        #endif
    }

    static func sha256(_ data: Data) -> [UInt8] {
        #if canImport(CryptoKit)
        return Array(SHA256.hash(data: data))
        #else
        var sum = Sum(.sha256)
        sum.add(data)
        return sum.done()
        #endif
    }
}

/// 一段一段地算，不用等东西都到齐。
struct Sum {
    enum Kind { case sha1, sha256 }

    #if canImport(CryptoKit)
    private var one: Insecure.SHA1?
    private var two: SHA256?

    init(_ kind: Kind) { if kind == .sha1 { one = .init() } else { two = .init() } }

    mutating func add(_ bytes: UnsafeRawBufferPointer) {
        one?.update(bufferPointer: bytes)
        two?.update(bufferPointer: bytes)
    }

    func done() -> [UInt8] { one.map { Array($0.finalize()) } ?? two.map { Array($0.finalize()) } ?? [] }
    #else
    private var inside: Plain

    init(_ kind: Kind) { inside = Plain(kind) }

    mutating func add(_ bytes: UnsafeRawBufferPointer) { inside.add(bytes) }

    func done() -> [UInt8] { inside.done() }
    #endif

    mutating func add(_ data: Data) { data.withUnsafeBytes { add($0) } }
}

#if !canImport(CryptoKit)
/// 没有系统加密库的平台上测试用。
private struct Plain {
    private static let k: [UInt32] = [
        0x428a2f98, 0x71374491, 0xb5c0fbcf, 0xe9b5dba5, 0x3956c25b, 0x59f111f1, 0x923f82a4, 0xab1c5ed5, 0xd807aa98, 0x12835b01,
        0x243185be, 0x550c7dc3, 0x72be5d74, 0x80deb1fe, 0x9bdc06a7, 0xc19bf174, 0xe49b69c1, 0xefbe4786, 0x0fc19dc6, 0x240ca1cc,
        0x2de92c6f, 0x4a7484aa, 0x5cb0a9dc, 0x76f988da, 0x983e5152, 0xa831c66d, 0xb00327c8, 0xbf597fc7, 0xc6e00bf3, 0xd5a79147,
        0x06ca6351, 0x14292967, 0x27b70a85, 0x2e1b2138, 0x4d2c6dfc, 0x53380d13, 0x650a7354, 0x766a0abb, 0x81c2c92e, 0x92722c85,
        0xa2bfe8a1, 0xa81a664b, 0xc24b8b70, 0xc76c51a3, 0xd192e819, 0xd6990624, 0xf40e3585, 0x106aa070, 0x19a4c116, 0x1e376c08,
        0x2748774c, 0x34b0bcb5, 0x391c0cb3, 0x4ed8aa4a, 0x5b9cca4f, 0x682e6ff3, 0x748f82ee, 0x78a5636f, 0x84c87814, 0x8cc70208,
        0x90befffa, 0xa4506ceb, 0xbef9a3f7, 0xc67178f2,
    ]

    private let kind: Sum.Kind
    private var state: [UInt32]
    /// 不够一整块、等着后面的。
    private var rest = [UInt8]()
    private var count = 0

    init(_ kind: Sum.Kind) {
        self.kind = kind
        state = kind == .sha1 ? [0x67452301, 0xefcdab89, 0x98badcfe, 0x10325476, 0xc3d2e1f0]
            : [0x6a09e667, 0xbb67ae85, 0x3c6ef372, 0xa54ff53a, 0x510e527f, 0x9b05688c, 0x1f83d9ab, 0x5be0cd19]
    }

    mutating func add(_ bytes: UnsafeRawBufferPointer) {
        count += bytes.count
        var bytes = bytes[...]
        if !rest.isEmpty {
            let more = bytes.prefix(64 - rest.count)
            rest += more
            bytes = bytes.dropFirst(more.count)
            guard rest.count == 64 else { return }
            rest.withUnsafeBytes { Self.mix(&state, $0, kind) }
            rest = []
        }
        let whole = bytes.count / 64 * 64
        if whole > 0 { Self.mix(&state, UnsafeRawBufferPointer(rebasing: bytes.prefix(whole)), kind) }
        rest += bytes.dropFirst(whole)
    }

    func done() -> [UInt8] {
        var state = state, last = rest + [0x80]
        last += [UInt8](repeating: 0, count: (120 - last.count % 64) % 64)
        let bits = UInt64(count) * 8
        last += (0..<8).map { UInt8(truncatingIfNeeded: bits >> (56 - 8 * $0)) }
        last.withUnsafeBytes { Self.mix(&state, $0, kind) }
        return state.flatMap { word in (0..<4).map { UInt8(truncatingIfNeeded: word >> (24 - 8 * $0)) } }
    }

    private static func mix(_ state: inout [UInt32], _ bytes: UnsafeRawBufferPointer, _ kind: Sum.Kind) {
        k.withUnsafeBufferPointer { k in
            state.withUnsafeMutableBufferPointer { state in
                withUnsafeTemporaryAllocation(of: UInt32.self, capacity: 80) { w in
                    for start in stride(from: 0, to: bytes.count, by: 64) {
                        for i in 0..<16 { w[i] = UInt32(bigEndian: bytes.loadUnaligned(fromByteOffset: start + i * 4, as: UInt32.self)) }
                        kind == .sha1 ? one(state, w) : two(state, k, w)
                    }
                }
            }
        }
    }

    private static func one(_ state: UnsafeMutableBufferPointer<UInt32>, _ w: UnsafeMutableBufferPointer<UInt32>) {
        func turn(_ x: UInt32, _ n: UInt32) -> UInt32 { x << n | x >> (32 - n) }
        for i in 16..<80 { w[i] = turn(w[i - 3] ^ w[i - 8] ^ w[i - 14] ^ w[i - 16], 1) }
        var (a, b, c, d, e) = (state[0], state[1], state[2], state[3], state[4])
        for i in 0..<80 {
            let (f, k): (UInt32, UInt32) = switch i {
            case ..<20: (b & c | ~b & d, 0x5a827999)
            case ..<40: (b ^ c ^ d, 0x6ed9eba1)
            case ..<60: (b & c | b & d | c & d, 0x8f1bbcdc)
            default: (b ^ c ^ d, 0xca62c1d6)
            }
            let next = turn(a, 5) &+ f &+ e &+ k &+ w[i]
            (e, d, c, b, a) = (d, c, turn(b, 30), a, next)
        }
        state[0] &+= a
        state[1] &+= b
        state[2] &+= c
        state[3] &+= d
        state[4] &+= e
    }

    private static func two(_ state: UnsafeMutableBufferPointer<UInt32>, _ k: UnsafeBufferPointer<UInt32>, _ w: UnsafeMutableBufferPointer<UInt32>) {
        func turn(_ x: UInt32, _ n: UInt32) -> UInt32 { x >> n | x << (32 - n) }
        for i in 16..<64 {
            let s0 = turn(w[i - 15], 7) ^ turn(w[i - 15], 18) ^ w[i - 15] >> 3
            let s1 = turn(w[i - 2], 17) ^ turn(w[i - 2], 19) ^ w[i - 2] >> 10
            w[i] = w[i - 16] &+ s0 &+ w[i - 7] &+ s1
        }
        var (a, b, c, d) = (state[0], state[1], state[2], state[3])
        var (e, f, g, h) = (state[4], state[5], state[6], state[7])
        for i in 0..<64 {
            let s1 = turn(e, 6) ^ turn(e, 11) ^ turn(e, 25)
            let t1 = h &+ s1 &+ (e & f ^ ~e & g) &+ k[i] &+ w[i]
            let t2 = (turn(a, 2) ^ turn(a, 13) ^ turn(a, 22)) &+ (a & b ^ a & c ^ b & c)
            (h, g, f, e, d, c, b, a) = (g, f, e, d &+ t1, c, b, a, t1 &+ t2)
        }
        for (i, value) in [a, b, c, d, e, f, g, h].enumerated() { state[i] &+= value }
    }
}
#endif
