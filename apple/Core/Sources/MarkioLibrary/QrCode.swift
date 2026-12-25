import Foundation

/// 纯原生二维码编码器（ISO/IEC 18004 Byte 模式，纠错等级 M，版本 1 至 10，最多 213 UTF-8 字节）。
public struct QrCode: Sendable, Equatable {
    public let version: Int
    public let size: Int
    public let modules: [[Bool]]

    public var lines: [String] {
        modules.map { row in String(row.map { $0 ? "#" : "." }) }
    }

    private struct Spec {
        let ecPerBlock: Int
        let b1: Int
        let d1: Int
        let b2: Int
        let d2: Int
        var totalData: Int { b1 * d1 + b2 * d2 }
    }

    private static let specs: [Spec] = [
        Spec(ecPerBlock: 10, b1: 1, d1: 16, b2: 0, d2: 0),
        Spec(ecPerBlock: 16, b1: 1, d1: 28, b2: 0, d2: 0),
        Spec(ecPerBlock: 26, b1: 1, d1: 44, b2: 0, d2: 0),
        Spec(ecPerBlock: 18, b1: 2, d1: 32, b2: 0, d2: 0),
        Spec(ecPerBlock: 24, b1: 2, d1: 43, b2: 0, d2: 0),
        Spec(ecPerBlock: 16, b1: 4, d1: 27, b2: 0, d2: 0),
        Spec(ecPerBlock: 18, b1: 4, d1: 31, b2: 0, d2: 0),
        Spec(ecPerBlock: 22, b1: 2, d1: 38, b2: 2, d2: 39),
        Spec(ecPerBlock: 22, b1: 3, d1: 36, b2: 2, d2: 37),
        Spec(ecPerBlock: 26, b1: 4, d1: 43, b2: 1, d2: 44),
    ]

    private static let aligns: [[Int]] = [
        [], [6, 18], [6, 22], [6, 26], [6, 30],
        [6, 34], [6, 22, 38], [6, 24, 42], [6, 26, 46], [6, 28, 50],
    ]

    public static func encode(_ text: String) throws -> QrCode {
        let raw = Array(text.utf8)
        guard let idx = specs.indices.first(where: { i in
            let ver = i + 1
            let ccBits = ver <= 9 ? 8 : 16
            return 4 + ccBits + raw.count * 8 <= specs[i].totalData * 8
        }) else {
            throw Trouble(.tooLarge, "二维码装不下这么长的地址")
        }
        let ver = idx + 1
        let spec = specs[idx]
        let ccBits = ver <= 9 ? 8 : 16
        var bits = [Int]()
        bits.reserveCapacity(spec.totalData * 8)
        func put(_ val: Int, _ count: Int) {
            for shift in stride(from: count - 1, through: 0, by: -1) {
                bits.append((val >> shift) & 1)
            }
        }
        put(0b0100, 4)
        put(raw.count, ccBits)
        for byte in raw { put(Int(byte), 8) }
        put(0, min(4, spec.totalData * 8 - bits.count))
        while bits.count % 8 != 0 { bits.append(0) }

        var data = [UInt8]()
        data.reserveCapacity(spec.totalData)
        for start in stride(from: 0, to: bits.count, by: 8) {
            var byte = 0
            for j in 0..<8 { byte |= bits[start + j] << (7 - j) }
            data.append(UInt8(byte))
        }
        let pads: [UInt8] = [0xEC, 0x11]
        let baseLen = data.count
        while data.count < spec.totalData {
            data.append(pads[(data.count - baseLen) % 2])
        }

        let gen = rsGenerator(spec.ecPerBlock)
        var blocksD = [[UInt8]]()
        var blocksE = [[UInt8]]()
        var pos = 0
        for (cnt, dlen) in [(spec.b1, spec.d1), (spec.b2, spec.d2)] where cnt > 0 {
            for _ in 0..<cnt {
                let blk = Array(data[pos..<(pos + dlen)])
                pos += dlen
                blocksD.append(blk)
                blocksE.append(rsRemainder(blk, gen))
            }
        }
        var codewords = [UInt8]()
        codewords.reserveCapacity(spec.totalData + blocksD.count * spec.ecPerBlock)
        let maxD = max(spec.d1, spec.d2)
        for i in 0..<maxD {
            for blk in blocksD where i < blk.count { codewords.append(blk[i]) }
        }
        for i in 0..<spec.ecPerBlock {
            for blk in blocksE { codewords.append(blk[i]) }
        }

        let size = ver * 4 + 17
        var mod = Array(repeating: Array(repeating: false, count: size), count: size)
        var isFunc = Array(repeating: Array(repeating: false, count: size), count: size)
        func setF(_ x: Int, _ y: Int, _ dark: Bool) {
            mod[y][x] = dark
            isFunc[y][x] = true
        }
        func finder(_ cx: Int, _ cy: Int) {
            for dy in -4...4 {
                for dx in -4...4 {
                    let x = cx + dx, y = cy + dy
                    if 0..<size ~= x, 0..<size ~= y {
                        let dist = max(abs(dx), abs(dy))
                        setF(x, y, dist != 2 && dist != 4)
                    }
                }
            }
        }
        finder(3, 3)
        finder(size - 4, 3)
        finder(3, size - 4)
        for i in 0..<size {
            if !isFunc[6][i] { setF(i, 6, i % 2 == 0) }
            if !isFunc[i][6] { setF(6, i, i % 2 == 0) }
        }
        let coords = aligns[idx]
        for cy in coords {
            for cx in coords {
                if (cx == 6 && cy == 6) || (cx == 6 && cy == size - 7) || (cx == size - 7 && cy == 6) { continue }
                for dy in -2...2 {
                    for dx in -2...2 {
                        setF(cx + dx, cy + dy, max(abs(dx), abs(dy)) != 1)
                    }
                }
            }
        }
        for i in 0..<9 where i != 6 {
            setF(8, i, false)
            setF(i, 8, false)
        }
        for i in 0..<8 {
            setF(size - 1 - i, 8, false)
            setF(8, size - 1 - i, false)
        }
        setF(8, size - 8, true)
        if ver >= 7 {
            var rem = ver
            for _ in 0..<12 { rem = (rem << 1) ^ ((rem >> 11) * 0x1F25) }
            let vbits = (ver << 12) | rem
            for i in 0..<18 {
                let bit = ((vbits >> i) & 1) != 0
                let a = size - 11 + (i % 3), b = i / 3
                setF(a, b, bit)
                setF(b, a, bit)
            }
        }

        var stream = [Bool]()
        stream.reserveCapacity(codewords.count * 8)
        for cw in codewords {
            for shift in stride(from: 7, through: 0, by: -1) {
                stream.append(((Int(cw) >> shift) & 1) != 0)
            }
        }
        var bitIdx = 0
        var x = size - 1
        var upward = true
        while x >= 1 {
            if x == 6 { x -= 1 }
            let ys: [Int] = upward ? Array(stride(from: size - 1, through: 0, by: -1)) : Array(0..<size)
            for y in ys {
                for dx in [0, -1] {
                    let xx = x + dx
                    if !isFunc[y][xx] {
                        mod[y][xx] = bitIdx < stream.count ? stream[bitIdx] : false
                        bitIdx += 1
                    }
                }
            }
            upward.toggle()
            x -= 2
        }

        var bestGrid = mod
        var bestPenalty = Int.max
        for mask in 0..<8 {
            var g = mod
            for y in 0..<size {
                for x in 0..<size where !isFunc[y][x] && maskBit(mask, x: x, y: y) {
                    g[y][x].toggle()
                }
            }
            drawFormat(&g, size: size, mask: mask)
            let p = penalty(g, size: size)
            if p < bestPenalty {
                bestPenalty = p
                bestGrid = g
            }
        }
        return QrCode(version: ver, size: size, modules: bestGrid)
    }

    private static func gfMul(_ aIn: UInt8, _ bIn: UInt8) -> UInt8 {
        var a = Int(aIn), b = Int(bIn), p = 0
        for _ in 0..<8 {
            if (b & 1) != 0 { p ^= a }
            let hi = a & 0x80
            a = (a << 1) & 0xFF
            if hi != 0 { a ^= 0x1D }
            b >>= 1
        }
        return UInt8(p)
    }

    private static func rsGenerator(_ degree: Int) -> [UInt8] {
        var g: [UInt8] = [1]
        var root: UInt8 = 1
        for _ in 0..<degree {
            var ng = [UInt8](repeating: 0, count: g.count + 1)
            for (i, c) in g.enumerated() {
                ng[i] ^= c
                ng[i + 1] ^= gfMul(c, root)
            }
            g = ng
            root = gfMul(root, 2)
        }
        return Array(g.dropFirst())
    }

    private static func rsRemainder(_ data: [UInt8], _ gen: [UInt8]) -> [UInt8] {
        var rem = [UInt8](repeating: 0, count: gen.count)
        for b in data {
            let factor = b ^ rem[0]
            rem.removeFirst()
            rem.append(0)
            for i in 0..<gen.count {
                rem[i] ^= gfMul(gen[i], factor)
            }
        }
        return rem
    }

    private static func drawFormat(_ grid: inout [[Bool]], size: Int, mask: Int) {
        var rem = mask
        for _ in 0..<10 { rem = (rem << 1) ^ ((rem >> 9) * 0x537) }
        let bits = ((mask << 10) | rem) ^ 0x5412
        for i in 0..<6 { grid[i][8] = ((bits >> i) & 1) != 0 }
        grid[7][8] = ((bits >> 6) & 1) != 0
        grid[8][8] = ((bits >> 7) & 1) != 0
        grid[8][7] = ((bits >> 8) & 1) != 0
        for i in 9..<15 { grid[8][14 - i] = ((bits >> i) & 1) != 0 }
        for i in 0..<8 { grid[8][size - 1 - i] = ((bits >> i) & 1) != 0 }
        for i in 8..<15 { grid[size - 15 + i][8] = ((bits >> i) & 1) != 0 }
        grid[size - 8][8] = true
    }

    private static func maskBit(_ mask: Int, x: Int, y: Int) -> Bool {
        switch mask {
        case 0: (x + y) % 2 == 0
        case 1: y % 2 == 0
        case 2: x % 3 == 0
        case 3: (x + y) % 3 == 0
        case 4: (y / 2 + x / 3) % 2 == 0
        case 5: (x * y) % 2 + (x * y) % 3 == 0
        case 6: ((x * y) % 2 + (x * y) % 3) % 2 == 0
        default: ((x + y) % 2 + (x * y) % 3) % 2 == 0
        }
    }

    private static func penalty(_ g: [[Bool]], size: Int) -> Int {
        var p = 0
        for y in 0..<size {
            var run = 1
            for x in 1..<size {
                if g[y][x] == g[y][x - 1] {
                    run += 1
                    if run == 5 { p += 3 } else if run > 5 { p += 1 }
                } else {
                    run = 1
                }
            }
        }
        for x in 0..<size {
            var run = 1
            for y in 1..<size {
                if g[y][x] == g[y - 1][x] {
                    run += 1
                    if run == 5 { p += 3 } else if run > 5 { p += 1 }
                } else {
                    run = 1
                }
            }
        }
        for y in 0..<(size - 1) {
            for x in 0..<(size - 1) {
                let c = g[y][x]
                if c == g[y][x + 1], c == g[y + 1][x], c == g[y + 1][x + 1] { p += 3 }
            }
        }
        let pat1 = [true, false, true, true, true, false, true, false, false, false, false]
        let pat2 = Array(pat1.reversed())
        for y in 0..<size {
            for x in 0..<(size - 10) {
                let slice = Array(g[y][x..<(x + 11)])
                if slice == pat1 || slice == pat2 { p += 40 }
            }
        }
        for x in 0..<size {
            for y in 0..<(size - 10) {
                var slice = [Bool]()
                slice.reserveCapacity(11)
                for k in 0..<11 { slice.append(g[y + k][x]) }
                if slice == pat1 || slice == pat2 { p += 40 }
            }
        }
        var darks = 0
        for row in g { for v in row where v { darks += 1 } }
        let total = size * size
        p += (abs(darks * 20 - total * 10) / total) * 10
        return p
    }
}
