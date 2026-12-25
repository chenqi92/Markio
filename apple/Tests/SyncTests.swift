import Foundation
@testable import MarkioLibrary
import Network
import XCTest

/// 同步里只有苹果系统上才算数的几样：系统的散列、zlib、网络，还有内存。规矩和 Git 本身在核心的测试里，对面是真的 git。
final class SyncTests: XCTestCase {
    private static let cases = URL(filePath: #filePath).appending(path: "../../../sync/cases/git.json").standardizedFileURL

    /// 这会儿占着多少内存，字节。
    private static var footprint: Int {
        var info = task_vm_info_data_t(), count = mach_msg_type_number_t(MemoryLayout<task_vm_info_data_t>.size / MemoryLayout<natural_t>.size)
        let isRead = withUnsafeMutablePointer(to: &info) { info in
            info.withMemoryRebound(to: integer_t.self, capacity: Int(count)) { task_info(mach_task_self_, task_flavor_t(TASK_VM_INFO), $0, &count) } == KERN_SUCCESS
        }
        return isRead ? Int(info.phys_footprint) : 0
    }

    func test散列和公布的例子一样() {
        let million = Data(repeating: 97, count: 1_000_000)
        for step in [63, 64, 1_000_000] {
            for (kind, want) in [(Sum.Kind.sha1, "34aa973cd4c4daa4f61eeb2bdbad27316534016f"), (.sha256, "cdc76e5c9914fb9281a1c7e284d73e67f1809a48a497200e046d39ccc7112cd0")] {
                var sum = Sum(kind)
                for start in stride(from: 0, to: million.count, by: step) { sum.add(Data(million[start..<min(million.count, start + step)])) }
                XCTAssertEqual(Digest.hex(sum.done()), want)
            }
        }
        XCTAssertEqual(GitFormat.sha1.id(.blob, Data()), "e69de29bb2d1d6434b8b29ae775ad8c2e48c5391")
        XCTAssertEqual(GitFormat.sha256.id(.blob, Data()), "473a0f4c3be8a93681a267e3b1e9a7dcda1185436fe141f7749120a303721813")
    }

    /// 真的 git 造的包，两种散列都要拆得开，每一样的编号都对得上。
    func test真的git造的包拆得开() throws {
        let page = try XCTUnwrap(JSONSerialization.jsonObject(with: Data(contentsOf: Self.cases)) as? [String: Any]), repos = try XCTUnwrap(page["repos"] as? [[String: Any]])
        XCTAssertEqual(repos.count, 2)
        for repo in repos {
            let format = try XCTUnwrap(GitFormat(rawValue: repo["format"] as? String ?? ""))
            var known: [String: (kind: GitKind, data: Data)] = [:]
            for one in try XCTUnwrap(repo["fetches"] as? [[String: Any]]) {
                let body = try XCTUnwrap(Data(base64Encoded: one["bytes"] as? String ?? "")), pack = try GitWire.readFetch(body, format) { [known] in known[$0] }
                for (id, kind) in pack.kinds {
                    let data = try XCTUnwrap(pack.data(id))
                    XCTAssertEqual(format.id(kind, data), id)
                    known[id] = (kind, data)
                }
                if let blob = one["blob"] as? String { XCTAssertEqual(try pack.data(one["want"] as? String ?? ""), Data(base64Encoded: blob)) }
                XCTAssertThrowsError(try GitWire.readFetch(body.dropLast(9), format) { [known] in known[$0] })
            }
        }
    }

    private func noise(_ size: Int) -> Data {
        var dice = SystemRandomNumberGenerator(), out = Data(capacity: size + 8)
        while out.count < size { withUnsafeBytes(of: dice.next()) { out.append(contentsOf: $0) } }
        return out.prefix(size)
    }

    /// 几百 MB 的一包，解开、拼好、一样一样读出来，内存里最多多出几十 MB。
    func test再大的一包也不整个留在内存里() throws {
        let format = GitFormat.sha256, pack = try GitPack(format), chunk = noise(4 << 20)
        var sum = format.sum, ids = [String](), most = 0
        func give(_ bytes: UnsafeRawBufferPointer) throws {
            sum.add(bytes)
            try pack.add(bytes)
        }
        let before = Self.footprint
        try (Array("PACK".utf8) + [0, 0, 0, 2, 0, 0, 0, 50] as [UInt8]).withUnsafeBytes(give)
        for at in 0..<50 {
            try autoreleasepool {
                let data = chunk + Data([UInt8(at)])
                ids.append(format.id(.blob, data))
                try GitPacking.entry(.blob, data, give)
            }
            most = max(most, Self.footprint - before)
        }
        try sum.done().withUnsafeBytes { try pack.add($0) }
        try pack.finish()
        for id in ids {
            try autoreleasepool { XCTAssertEqual(try pack.data(id)?.count, 4 << 20 + 1) }
            most = max(most, Self.footprint - before)
        }
        print("SPEED 200 MB 的一包，内存最多多用 \(most >> 20) MB")
        XCTAssertLessThan(most, 60 << 20)
        // 要传出去的那一包也一样：由系统用到哪里读到哪里。
        let out = try Spool()
        for _ in 0..<50 { try out.add(chunk) }
        let mapped = try out.mapped(), now = Self.footprint
        var last: UInt8 = 0
        for at in stride(from: 0, to: mapped.count, by: 4_096) { last ^= mapped[at] }
        XCTAssertEqual(mapped.count, 200 << 20)
        XCTAssertLessThan(Self.footprint - now, 30 << 20, "\(last)")
    }

    /// 本机端口上一个只会一直往外送的服务器。
    private final class Tap: @unchecked Sendable {
        let listener: NWListener
        private let chunk: Data, times: Int, status: Int

        init(_ chunk: Data, _ times: Int, status: Int = 200) throws {
            (self.chunk, self.times, self.status) = (chunk, times, status)
            let settings = NWParameters.tcp
            settings.requiredLocalEndpoint = .hostPort(host: "127.0.0.1", port: .any)
            listener = try NWListener(using: settings)
            listener.newConnectionHandler = { [weak self] line in
                line.start(queue: .global())
                line.receive(minimumIncompleteLength: 1, maximumLength: 65_536) { _, _, _, _ in self?.answer(line) }
            }
        }

        func start() async throws -> UInt16 {
            listener.start(queue: .global())
            while listener.port == nil || listener.port == .any { try await Task.sleep(for: .milliseconds(5)) }
            return listener.port!.rawValue
        }

        private func answer(_ line: NWConnection) {
            line.send(content: Data("HTTP/1.1 \(status) X\r\nContent-Length: \(chunk.count * times)\r\nConnection: close\r\n\r\n".utf8), completion: .contentProcessed { [self] _ in send(line, times) })
        }

        private func send(_ line: NWConnection, _ left: Int) {
            guard left > 0 else { return line.send(content: nil, isComplete: true, completion: .contentProcessed { _ in line.cancel() }) }
            line.send(content: chunk, completion: .contentProcessed { [self] error in if error == nil { send(line, left - 1) } else { line.cancel() } })
        }
    }

    /// 收的人慢，对面送得快：系统要替我们拦着，不能都堆在内存里。
    func test边收边交不堆在内存里() async throws {
        let tap = try Tap(noise(1 << 20), 200), port = try await tap.start(), web = Web(timeout: 20)
        defer {
            tap.listener.cancel()
            web.close()
        }
        final class Tally: @unchecked Sendable { var size = 0, most = 0 }
        let tally = Tally(), before = Self.footprint, url = try XCTUnwrap(URL(string: "http://127.0.0.1:\(port)/"))
        let reply = try await web.pour(HTTPRequest(method: "GET", url: url)) { data in
            tally.size += data.count
            // 每兆歇 5 毫秒，像手机上一边解一边写。
            usleep(UInt32(data.count / 200))
            tally.most = max(tally.most, Self.footprint - before)
        }
        XCTAssertEqual(reply.status, 200)
        XCTAssertTrue(reply.body.isEmpty)
        XCTAssertEqual(tally.size, 200 << 20)
        print("SPEED 收 200 MB，内存最多多用 \(tally.most >> 20) MB")
        XCTAssertLessThan(tally.most, 80 << 20)
        // 中途不要了的，说得出原因，也不接着收。
        do {
            _ = try await web.pour(HTTPRequest(method: "GET", url: url)) { _ in throw Trouble(.tooLarge, "太大") }
            XCTFail("居然收完了")
        } catch { XCTAssertEqual(error as? Trouble, Trouble(.tooLarge, "太大")) }
    }

    /// 没做成的，正文照旧给出来，不交给解包的人。
    func test没做成的正文照旧留着() async throws {
        let tap = try Tap(Data("no".utf8), 1, status: 403), port = try await tap.start(), web = Web(timeout: 20)
        defer {
            tap.listener.cancel()
            web.close()
        }
        let reply = try await web.pour(HTTPRequest(method: "GET", url: URL(string: "http://127.0.0.1:\(port)/")!)) { _ in XCTFail("不该交过来") }
        XCTAssertEqual(reply.status, 403)
        XCTAssertEqual(reply.body, Data("no".utf8))
    }

    /// 名单放在应用里面，几家都有办法回来。
    func test登录的几家在苹果上都回得来() {
        XCTAssertEqual(Services.all.count, 4)
        for service in Services.all { XCTAssertTrue(service.usesCode || service.back("abc")?.contains("://") == true, service.name) }
    }
}
