import CZlib
import Foundation
#if canImport(Darwin)
import Darwin
#else
import Glibc
#endif

/// 放在磁盘上、不占内存的一堆字节。文件一打开就去掉了名字，关掉、崩掉都不会留下来。
///
/// 只有一个人往里写，写完 `settle` 以后几个人可以一起读。
final class Spool: @unchecked Sendable {
    private let file: Int32
    private var waiting = [UInt8]()
    private(set) var count = 0

    init() throws {
        let path = FileManager.default.temporaryDirectory.appending(path: "markio-\(UUID().uuidString)").path(percentEncoded: false)
        file = open(path, O_RDWR | O_CREAT | O_EXCL | O_CLOEXEC, 0o600)
        guard file >= 0 else { throw Self.failure() }
        unlink(path)
    }

    deinit { close(file) }

    private static func failure() -> Trouble { Trouble.of(POSIXError(POSIXErrorCode(rawValue: errno) ?? .EIO), "临时文件") }

    func add(_ bytes: UnsafeRawBufferPointer) throws {
        count += bytes.count
        if waiting.count + bytes.count < 1 << 16 { return waiting += bytes }
        try settle()
        try write(bytes, at: count - bytes.count)
    }

    func add(_ data: some DataProtocol) throws { for part in data.regions { try part.withUnsafeBytes { try add($0) } } }

    /// 都落到磁盘上。
    func settle() throws {
        if waiting.isEmpty { return }
        let all = waiting
        waiting = []
        let start = lseek(file, 0, SEEK_END)
        guard start >= 0 else { throw Self.failure() }
        try all.withUnsafeBytes { try write($0, at: Int(start)) }
    }

    private func write(_ bytes: UnsafeRawBufferPointer, at start: Int) throws {
        var done = 0
        while done < bytes.count {
            let wrote = pwrite(file, bytes.baseAddress! + done, bytes.count - done, off_t(start + done))
            if wrote < 0, errno == EINTR { continue }
            guard wrote > 0 else { throw Self.failure() }
            done += wrote
        }
    }

    /// 从头再来，原来的不要了。
    func clear() throws {
        (waiting, count) = ([], 0)
        guard ftruncate(file, 0) == 0 else { throw Self.failure() }
    }

    /// 读多少算多少，到头了是零。
    func read(at start: Int, into buffer: UnsafeMutableRawBufferPointer) throws -> Int {
        while true {
            let got = pread(file, buffer.baseAddress, buffer.count, off_t(start))
            if got < 0, errno == EINTR { continue }
            guard got >= 0 else { throw Self.failure() }
            return got
        }
    }

    /// 一块一块地给，不一下子都读进来。
    func each(_ range: Range<Int>, _ take: (UnsafeRawBufferPointer) throws -> Void) throws {
        try withUnsafeTemporaryAllocation(byteCount: 1 << 16, alignment: 16) { buffer in
            var at = range.lowerBound
            while at < range.upperBound {
                let got = try read(at: at, into: UnsafeMutableRawBufferPointer(rebasing: buffer.prefix(range.upperBound - at)))
                guard got > 0 else { throw Trouble(.other, "临时文件少了一截") }
                try take(UnsafeRawBufferPointer(rebasing: buffer.prefix(got)))
                at += got
            }
        }
    }

    /// 当成一整份数据来用。由系统用到哪里读到哪里，几十 MB 也不进内存。
    func mapped() throws -> Data {
        try settle()
        guard count > 0 else { return Data() }
        let size = count
        guard let start = mmap(nil, size, PROT_READ, MAP_PRIVATE, file, 0), start != MAP_FAILED else { throw Self.failure() }
        return Data(bytesNoCopy: start, count: size, deallocator: .custom { start, size in munmap(start, size) })
    }
}

/// 压缩过的写得不对。
struct Garbled: Error {}

/// 解开一段一段来的 zlib，说得清吃到哪里为止。包里不写每一样压完有多长，后面那一样从哪里起全靠它。
final class Inflater {
    /// zlib 自己记着这块内存在哪里，不能挪。
    private let stream = UnsafeMutablePointer<z_stream>.allocate(capacity: 1)

    init() {
        stream.initialize(to: z_stream())
        // 只有内存不够才会开不了。
        precondition(inflateInit_(stream, ZLIB_VERSION, Int32(MemoryLayout<z_stream>.size)) == Z_OK)
    }

    deinit {
        inflateEnd(stream)
        stream.deallocate()
    }

    func reset() { inflateReset(stream) }

    /// 吃进去几个，吐出来几个，是不是到头了。
    func step(_ input: UnsafeRawBufferPointer, into output: UnsafeMutableRawBufferPointer) throws -> (eaten: Int, made: Int, isEnded: Bool) {
        stream.pointee.next_in = UnsafeMutablePointer(mutating: input.bindMemory(to: UInt8.self).baseAddress)
        stream.pointee.avail_in = UInt32(input.count)
        stream.pointee.next_out = output.bindMemory(to: UInt8.self).baseAddress
        stream.pointee.avail_out = UInt32(output.count)
        let code = inflate(stream, Z_NO_FLUSH)
        guard code == Z_OK || code == Z_STREAM_END || code == Z_BUF_ERROR else { throw Garbled() }
        return (input.count - Int(stream.pointee.avail_in), output.count - Int(stream.pointee.avail_out), code == Z_STREAM_END)
    }
}

enum Deflater {
    /// 压好的一块一块交出去。
    static func run(_ data: Data, _ give: (UnsafeRawBufferPointer) throws -> Void) throws {
        let stream = UnsafeMutablePointer<z_stream>.allocate(capacity: 1)
        stream.initialize(to: z_stream())
        precondition(deflateInit_(stream, Z_DEFAULT_COMPRESSION, ZLIB_VERSION, Int32(MemoryLayout<z_stream>.size)) == Z_OK)
        defer {
            deflateEnd(stream)
            stream.deallocate()
        }
        try withUnsafeTemporaryAllocation(byteCount: 1 << 16, alignment: 16) { output in
            func turn(_ flush: Int32) throws -> Int32 {
                stream.pointee.next_out = output.bindMemory(to: UInt8.self).baseAddress
                stream.pointee.avail_out = UInt32(output.count)
                let code = deflate(stream, flush)
                guard code == Z_OK || code == Z_STREAM_END || code == Z_BUF_ERROR else { throw Garbled() }
                try give(UnsafeRawBufferPointer(rebasing: output.prefix(output.count - Int(stream.pointee.avail_out))))
                return code
            }
            for region in data.regions {
                try region.withUnsafeBytes { (bytes: UnsafeRawBufferPointer) in
                    var at = 0
                    while at < bytes.count {
                        let part = UnsafeRawBufferPointer(rebasing: bytes[at..<min(bytes.count, at + 1 << 24)])
                        stream.pointee.next_in = UnsafeMutablePointer(mutating: part.bindMemory(to: UInt8.self).baseAddress)
                        stream.pointee.avail_in = UInt32(part.count)
                        while stream.pointee.avail_in > 0 { _ = try turn(Z_NO_FLUSH) }
                        at += part.count
                    }
                }
            }
            while try turn(Z_FINISH) != Z_STREAM_END {}
        }
    }
}
