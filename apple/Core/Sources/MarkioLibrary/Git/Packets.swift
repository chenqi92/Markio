import Foundation

/// git 说话用的分包：四位十六进制的长度，连这四个字节一起算，后面跟着内容。
enum Packets {
    /// 没有内容的三种：结束、分段、回应到此为止。
    enum Mark: Int, Sendable { case end, split, close }

    enum Packet: Equatable, Sendable {
        case mark(Mark), data(Data)

        /// 当一行字看，末尾的换行不算内容。
        var line: String? {
            guard case let .data(data) = self else { return nil }
            return Packets.line(data)
        }
    }

    static func line(_ data: some DataProtocol) -> String {
        var text = String(decoding: data, as: UTF8.self)
        while text.utf8.last == 10 { text.removeLast() }
        return text
    }

    /// 一包一包地给，返回读到了哪里。停在半包前面，等后面的来；长度写得不对的是坏的。
    static func walk(_ bytes: UnsafeRawBufferPointer, _ take: (Mark?, UnsafeRawBufferPointer) throws -> Void) rethrows -> (used: Int, isGood: Bool) {
        var at = 0
        while at + 4 <= bytes.count {
            var size = 0
            for unit in bytes[at..<at + 4] {
                switch unit {
                case 48...57: size = size << 4 | Int(unit - 48)
                case 65...70: size = size << 4 | Int(unit - 55)
                case 97...102: size = size << 4 | Int(unit - 87)
                default: return (at, false)
                }
            }
            if size < 4 {
                guard let mark = Mark(rawValue: size) else { return (at, false) }
                try take(mark, UnsafeRawBufferPointer(rebasing: bytes[0..<0]))
                at += 4
                continue
            }
            guard at + size <= bytes.count else { break }
            try take(nil, UnsafeRawBufferPointer(rebasing: bytes[at + 4..<at + size]))
            at += size
        }
        return (at, true)
    }

    /// 读到哪里算哪里，说一声是不是都读通了。
    static func scan(_ bytes: Data) -> (all: [Packet], isWhole: Bool) {
        var all = [Packet]()
        let (used, isGood) = bytes.withUnsafeBytes { bytes in walk(bytes) { all.append($0.map(Packet.mark) ?? .data(Data($1))) } }
        return (all, isGood && used == bytes.count)
    }

    /// 断在半截、长度不对的都要报错，不能当成到头了。
    static func read(_ bytes: Data) throws -> [Packet] {
        let (all, isWhole) = scan(bytes)
        guard isWhole else { throw Trouble(.badServer, "服务器的回应不完整") }
        return all
    }
}

extension Data {
    /// 一行一包，末尾带换行。
    mutating func line(_ text: String) { pack(Data((text + "\n").utf8)) }

    mutating func pack(_ data: Data) {
        append(contentsOf: String(format: "%04x", data.count + 4).utf8)
        append(data)
    }

    mutating func put(_ mark: Packets.Mark) { append(contentsOf: "000\(mark.rawValue)".utf8) }
}
