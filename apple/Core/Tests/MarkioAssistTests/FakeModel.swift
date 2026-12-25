import Foundation
#if canImport(Darwin)
import Darwin
#else
import Glibc
#endif

/// 本机端口上一个假的模型。收到什么记下来，照安排好的一包一包地回。核心、Mac、模拟器的测试都用它，绝不连真的。
final class FakeModel: @unchecked Sendable {
    struct Seen: Sendable {
        var method: String
        var path: String
        /// 名字都是小写。
        var headers: [String: String]
        var body: Data

        var json: [String: Any] { (try? JSONSerialization.jsonObject(with: body)) as? [String: Any] ?? [:] }
        /// 最后一句人说的话。
        var last: String { (json["messages"] as? [[String: Any]])?.last { $0["role"] as? String == "user" }?["content"] as? String ?? "" }
    }

    struct Answer: Sendable {
        var status = 200
        var headers = ["content-type": "text/event-stream"]
        var chunks: [Data]
        /// 每一包之前等多久。
        var pause: Double = 0
        /// 说完不收尾，一直挂着。
        var hangs = false
    }

    let port: Int
    private let socket: Int32
    private let lock = NSLock()
    private var all: [Seen] = []
    private var reply: @Sendable (Seen, Int) -> Answer
    private var open = 0
    private var isShut = false

    /// 第几次来的、来的是什么，答什么。
    init(_ reply: @escaping @Sendable (Seen, Int) -> Answer) throws {
        self.reply = reply
        #if canImport(Darwin)
        let socket = Darwin.socket(AF_INET, SOCK_STREAM, 0)
        #else
        let socket = Glibc.socket(AF_INET, Int32(SOCK_STREAM.rawValue), 0)
        #endif
        self.socket = socket
        var address = sockaddr_in(), size = socklen_t(MemoryLayout<sockaddr_in>.size)
        address.sin_family = sa_family_t(AF_INET)
        address.sin_addr.s_addr = inet_addr("127.0.0.1")
        let isOpen = withUnsafeMutablePointer(to: &address) { pointer in
            pointer.withMemoryRebound(to: sockaddr.self, capacity: 1) { bind(socket, $0, size) == 0 && listen(socket, 64) == 0 && getsockname(socket, $0, &size) == 0 }
        }
        guard isOpen else { throw CocoaError(.fileWriteUnknown) }
        port = Int(UInt16(bigEndian: address.sin_port))
        Thread.detachNewThread { [weak self] in
            while true {
                let client = accept(socket, nil, nil)
                if client < 0 {
                    let err = errno
                    if err == EINTR || err == ECONNABORTED {
                        if self?.lock.withLock({ self?.isShut ?? true }) == false { continue }
                    }
                    return
                }
                guard let own = self else {
                    close(client)
                    return
                }
                #if canImport(Darwin)
                var yes: Int32 = 1
                setsockopt(client, SOL_SOCKET, SO_NOSIGPIPE, &yes, socklen_t(MemoryLayout<Int32>.size))
                #endif
                Thread.detachNewThread { own.serve(client) }
            }
        }
    }

    deinit { stop() }

    /// 只关一次。那个号码也许已经是别人的了，再关就把别的测试刚开的口子关掉。
    func stop() {
        let wasShut = lock.withLock {
            defer { isShut = true }
            return isShut
        }
        if wasShut { return }
        shutdown(socket, Int32(SHUT_RDWR))
        close(socket)
    }

    var base: String { "http://127.0.0.1:\(port)/v1" }
    var seen: [Seen] { lock.withLock { all } }
    /// 还没断开的有几个。
    var active: Int { lock.withLock { open } }
    func change(_ reply: @escaping @Sendable (Seen, Int) -> Answer) { lock.withLock { self.reply = reply } }

    // MARK: 常用的几种回答

    /// 一段话，几个字一包。
    static func say(_ words: String, thinking: String = "", step: Int = 4, pause: Double = 0, stop: String = "stop") -> Answer {
        var events: [[String: Any]] = pieces(thinking, step).map { ["reasoning_content": $0] } + pieces(words, step).map { ["content": $0] }
        if events.isEmpty { events = [["content": ""]] }
        var chunks = events.map { line(["choices": [["index": 0, "delta": $0, "finish_reason": NSNull()]]]) }
        chunks.append(line(["choices": [["index": 0, "delta": [String: Any](), "finish_reason": stop]]]))
        chunks.append(line(["choices": [Any](), "usage": ["prompt_tokens": 120, "completion_tokens": 34]]))
        chunks.append(Data("data: [DONE]\n\n".utf8))
        return Answer(chunks: chunks, pause: pause)
    }

    /// 要做几件事。
    static func call(_ calls: [(name: String, input: [String: Any])], saying words: String = "") -> Answer {
        var chunks: [Data] = words.isEmpty ? [] : [line(["choices": [["index": 0, "delta": ["content": words], "finish_reason": NSNull()]]])]
        for (at, one) in calls.enumerated() {
            let input = String(decoding: (try? JSONSerialization.data(withJSONObject: one.input)) ?? Data("{}".utf8), as: UTF8.self)
            chunks.append(line(["choices": [["index": 0, "delta": ["tool_calls": [["index": at, "id": "c\(at)-\(UUID().uuidString.prefix(4))", "type": "function", "function": ["name": one.name, "arguments": input]]]], "finish_reason": NSNull()]]]))
        }
        chunks.append(line(["choices": [["index": 0, "delta": [String: Any](), "finish_reason": "tool_calls"]]]))
        chunks.append(Data("data: [DONE]\n\n".utf8))
        return Answer(chunks: chunks)
    }

    static func json(_ value: Any, status: Int = 200, headers: [String: String] = [:]) -> Answer {
        Answer(status: status, headers: ["content-type": "application/json"].merging(headers) { $1 }, chunks: [(try? JSONSerialization.data(withJSONObject: value)) ?? Data()])
    }

    /// 有哪几个模型。
    static func roll(_ ids: [String]) -> Answer { json(["data": ids.map { ["id": $0] }]) }

    static func line(_ value: [String: Any]) -> Data {
        Data("data: ".utf8) + ((try? JSONSerialization.data(withJSONObject: value)) ?? Data()) + Data("\n\n".utf8)
    }

    private static func pieces(_ words: String, _ step: Int) -> [String] {
        var (out, rest) = ([String](), words[...])
        while !rest.isEmpty {
            out.append(String(rest.prefix(step)))
            rest = rest.dropFirst(step)
        }
        return out
    }

    // MARK: 收发

    private func serve(_ client: Int32) {
        defer { close(client) }
        guard let request = Self.read(client) else { return }
        let (reply, at) = lock.withLock {
            all.append(request)
            open += 1
            return (reply, all.count - 1)
        }
        var countedOpen = true
        func markClosed() {
            if countedOpen {
                countedOpen = false
                lock.withLock { open -= 1 }
            }
        }
        defer { markClosed() }
        let answer = reply(request, at)
        let head = "HTTP/1.1 \(answer.status) X\r\n" + answer.headers.map { "\($0): \($1)\r\n" }.joined() + "transfer-encoding: chunked\r\nconnection: close\r\n\r\n"
        guard Self.write(Data(head.utf8), client) else { return }
        for chunk in answer.chunks where !chunk.isEmpty {
            if answer.pause > 0 { Thread.sleep(forTimeInterval: answer.pause) }
            guard Self.write(Data("\(String(chunk.count, radix: 16))\r\n".utf8) + chunk + Data("\r\n".utf8), client) else { return }
        }
        // 挂着，直到对面先走。
        if answer.hangs {
            var byte: UInt8 = 0
            while true {
                let n = recv(client, &byte, 1, 0)
                if n > 0 { continue }
                if n < 0 && errno == EINTR { continue }
                break
            }
        } else {
            _ = Self.write(Data("0\r\n\r\n".utf8), client)
            markClosed()
            // 先半关写端发 FIN，等对端读完 4xx/5xx 响应再 close，避免回环套接字触发 TCP RST。
            _ = shutdown(client, Int32(SHUT_WR))
            var timeout = timeval(tv_sec: 0, tv_usec: 200_000)
            _ = setsockopt(client, SOL_SOCKET, SO_RCVTIMEO, &timeout, socklen_t(MemoryLayout<timeval>.size))
            var drain = [UInt8](repeating: 0, count: 512)
            while true {
                let n = recv(client, &drain, drain.count, 0)
                if n > 0 { continue }
                if n < 0 && errno == EINTR { continue }
                break
            }
        }
    }

    private static func write(_ data: Data, _ client: Int32) -> Bool {
        data.withUnsafeBytes { bytes in
            var at = 0
            while at < bytes.count {
                #if canImport(Darwin)
                let sent = send(client, bytes.baseAddress! + at, bytes.count - at, 0)
                #else
                let sent = send(client, bytes.baseAddress! + at, bytes.count - at, Int32(MSG_NOSIGNAL))
                #endif
                if sent < 0 && errno == EINTR { continue }
                if sent <= 0 { return false }
                at += sent
            }
            return true
        }
    }

    private static func read(_ client: Int32) -> Seen? {
        var (all, chunk) = (Data(), [UInt8](repeating: 0, count: 65_536))
        func more() -> Bool {
            while true {
                let got = recv(client, &chunk, chunk.count, 0)
                if got < 0 && errno == EINTR { continue }
                if got > 0 { all.append(contentsOf: chunk[..<got]) }
                return got > 0
            }
        }
        let end = Data("\r\n\r\n".utf8)
        while all.range(of: end) == nil { if !more() { return nil } }
        guard let head = all.range(of: end) else { return nil }
        let lines = String(decoding: all[..<head.lowerBound], as: UTF8.self).components(separatedBy: "\r\n"), first = lines[0].split(separator: " ")
        guard first.count == 3 else { return nil }
        var headers = [String: String]()
        for line in lines.dropFirst() {
            guard let colon = line.firstIndex(of: ":") else { continue }
            headers[line[..<colon].lowercased()] = line[line.index(after: colon)...].trimmingCharacters(in: .whitespaces)
        }
        let size = headers["content-length"].flatMap { Int($0) } ?? 0
        while all.count - head.upperBound < size { if !more() { return nil } }
        return Seen(method: String(first[0]), path: String(first[1]), headers: headers, body: all.subdata(in: head.upperBound..<head.upperBound + size))
    }
}
