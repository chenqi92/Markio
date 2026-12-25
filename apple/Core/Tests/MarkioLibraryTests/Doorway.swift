import Foundation
@testable import MarkioLibrary
#if canImport(Darwin)
import Darwin
#else
import Glibc
#endif

/// 本机端口上一个真的 HTTP 服务器，收到的请求交给假服务器去答。用它来试真的走网络的那一段。
final class Doorway: @unchecked Sendable {
    /// 回应送出去之前动点手脚。
    enum Trick: Sendable {
        case none
        /// 说好这么长，只给前一半就挂断。
        case hangUp
        /// 收了请求，不回话。
        case silent
        case redirect(String)
        /// 不说有多长，一直给到完。
        case unsized
    }

    let port: Int
    private let socket: Int32
    private let server: any Transport
    let trick = Box<@Sendable (HTTPRequest) -> Trick>({ _ in .none })
    let seen = Box<[HTTPRequest]>([])

    init(_ server: any Transport) throws {
        self.server = server
        #if canImport(Darwin)
        let socket = Darwin.socket(AF_INET, SOCK_STREAM, 0)
        #else
        let socket = Glibc.socket(AF_INET, Int32(SOCK_STREAM.rawValue), 0)
        #endif
        self.socket = socket
        var address = sockaddr_in()
        address.sin_family = sa_family_t(AF_INET)
        address.sin_addr.s_addr = inet_addr("127.0.0.1")
        var size = socklen_t(MemoryLayout<sockaddr_in>.size)
        let (opened, bound) = withUnsafeMutablePointer(to: &address) { pointer in
            pointer.withMemoryRebound(to: sockaddr.self, capacity: 1) {
                (bind(socket, $0, size) == 0 && listen(socket, 64) == 0, getsockname(socket, $0, &size) == 0)
            }
        }
        guard opened, bound else { throw Trouble(.other, "端口打不开") }
        port = Int(UInt16(bigEndian: address.sin_port))
        Thread.detachNewThread { [socket, weak self] in
            while true {
                let client = accept(socket, nil, nil)
                guard client >= 0, let door = self else { return }
                #if canImport(Darwin)
                // 对面先挂断时不要收信号，不然整个测试跟着退出。
                var yes: Int32 = 1
                setsockopt(client, SOL_SOCKET, SO_NOSIGPIPE, &yes, socklen_t(MemoryLayout<Int32>.size))
                #endif
                Thread.detachNewThread { door.serve(client) }
            }
        }
    }

    func stop() {
        shutdown(socket, Int32(SHUT_RDWR))
        close(socket)
    }

    private func serve(_ client: Int32) {
        guard let request = Self.read(client, port) else { return _ = close(client) }
        seen.change { $0.append(request) }
        let trick = trick.value(request)
        Task { [server] in
            defer { close(client) }
            var reply = (try? await server.send(request)) ?? HTTPReply(status: 500, headers: [:])
            var body = request.method == "HEAD" ? Data() : reply.body
            if reply.headers["content-length"] == nil { reply.headers["content-length"] = "\(reply.body.count)" }
            switch trick {
            case .none: break
            case .unsized: reply.headers["content-length"] = nil
            case .hangUp: body = body.prefix(body.count / 2)
            case .silent:
                try? await Task.sleep(for: .seconds(3))
                return
            case let .redirect(goal): (reply, body) = (HTTPReply(status: 302, headers: ["location": goal, "content-length": "0"]), Data())
            }
            // 204 不该有长度，有的系统见了会等下去。
            if reply.status == 204 { reply.headers["content-length"] = nil }
            let head = "HTTP/1.1 \(reply.status) X\r\n" + reply.headers.map { "\($0): \($1)\r\n" }.joined() + "connection: close\r\n\r\n"
            Self.write(Data(head.utf8) + body, client)
        }
    }

    private static func write(_ data: Data, _ client: Int32) {
        data.withUnsafeBytes { bytes in
            var at = 0
            while at < bytes.count {
                #if canImport(Darwin)
                let sent = send(client, bytes.baseAddress! + at, bytes.count - at, 0)
                #else
                let sent = send(client, bytes.baseAddress! + at, bytes.count - at, Int32(MSG_NOSIGNAL))
                #endif
                if sent <= 0 { return }
                at += sent
            }
        }
    }

    private static func read(_ client: Int32, _ port: Int) -> HTTPRequest? {
        var (all, chunk) = (Data(), [UInt8](repeating: 0, count: 65_536))
        func more() -> Bool {
            let got = recv(client, &chunk, chunk.count, 0)
            if got > 0 { all.append(contentsOf: chunk[..<got]) }
            return got > 0
        }
        let end = Data("\r\n\r\n".utf8)
        while all.range(of: end) == nil { if !more() { return nil } }
        guard let head = all.range(of: end) else { return nil }
        let lines = String(decoding: all[..<head.lowerBound], as: UTF8.self).components(separatedBy: "\r\n")
        let first = lines[0].split(separator: " ")
        guard first.count == 3, let url = URL(string: "http://127.0.0.1:\(port)\(first[1])") else { return nil }
        var headers = [String: String]()
        for line in lines.dropFirst() {
            guard let colon = line.firstIndex(of: ":") else { continue }
            let name = line[..<colon].split(separator: "-").map { $0.prefix(1).uppercased() + $0.dropFirst().lowercased() }.joined(separator: "-")
            headers[name] = line[line.index(after: colon)...].trimmingCharacters(in: .whitespaces)
        }
        let size = headers["Content-Length"].flatMap { Int($0) } ?? 0
        while all.count - head.upperBound < size { if !more() { return nil } }
        return HTTPRequest(method: String(first[0]), url: url, headers: headers, body: size > 0 ? all.subdata(in: head.upperBound..<head.upperBound + size) : nil)
    }
}
