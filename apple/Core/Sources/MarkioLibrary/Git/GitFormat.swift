import Foundation

/// 仓库里的一样东西是什么。
enum GitKind: String, Sendable {
    case commit, tree, blob, tag

    /// 在包里写成几号。
    var number: UInt8 {
        switch self {
        case .commit: 1
        case .tree: 2
        case .blob: 3
        case .tag: 4
        }
    }

    static func numbered(_ number: UInt8) -> GitKind? { [1: .commit, 2: .tree, 3: .blob, 4: .tag][number] }
}

/// 一个仓库用哪一种散列。编号都写成小写的十六进制，长度由它定，别处不写死。
enum GitFormat: String, Codable, Sendable {
    case sha1, sha256

    /// 编号有几个字节，写出来是两倍的字。
    var size: Int { self == .sha1 ? 20 : 32 }

    /// 没有这个分支的时候，旧编号这么写。
    var zero: String { String(repeating: "0", count: size * 2) }

    var sum: Sum { Sum(self == .sha1 ? .sha1 : .sha256) }

    /// 编号就是内容的散列，前面接上是什么、有多长。
    func id(_ kind: GitKind, _ data: Data) -> String {
        var sum = opening(kind, data.count)
        sum.add(data)
        return Digest.hex(sum.done())
    }

    /// 开了头的，后面接着喂内容。
    func opening(_ kind: GitKind, _ size: Int) -> Sum {
        var sum = sum
        sum.add(Data("\(kind.rawValue) \(size)\0".utf8))
        return sum
    }

    func isID(_ text: some StringProtocol) -> Bool { text.utf8.count == size * 2 && text.utf8.allSatisfy { 48...57 ~= $0 || 97...102 ~= $0 } }
}

extension Digest {
    /// 十六进制写的变回字节，不是的就是空的。
    static func bytes(_ hex: String) -> [UInt8]? {
        let digits = hex.utf8.compactMap { unit -> UInt8? in
            switch unit {
            case 48...57: unit - 48
            case 97...102: unit - 87
            default: nil
            }
        }
        guard digits.count == hex.utf8.count, digits.count % 2 == 0 else { return nil }
        return stride(from: 0, to: digits.count, by: 2).map { digits[$0] << 4 | digits[$0 + 1] }
    }
}

/// 照原样比的文字。`String` 把重音字母的两种拼法当成一个，仓库里却是两个名字。
struct Exact: Hashable, Sendable {
    let text: String

    init(_ text: String) { self.text = text }

    static func == (a: Exact, b: Exact) -> Bool { a.text.utf8.elementsEqual(b.text.utf8) }

    func hash(into hasher: inout Hasher) {
        var text = text
        text.withUTF8 { hasher.combine(bytes: UnsafeRawBufferPointer($0)) }
    }
}
