import Foundation
#if canImport(FoundationNetworking)
import FoundationNetworking
#endif
#if canImport(Security)
import Security
#endif

package struct HTTPRequest: Sendable {
    package var method: String
    package var url: URL
    package var headers: [String: String] = [:]
    package var body: Data?
    /// 攒在内存里的回应最多这么大，不写就照网络那一层自己的。
    package var most: Int?
    /// 这一趟最多等多久没有动静。挂着等通知的比平常久。
    package var patience: TimeInterval?

    package init(method: String, url: URL, headers: [String: String] = [:], body: Data? = nil) { (self.method, self.url, self.headers, self.body) = (method, url, headers, body) }
}

package struct HTTPReply: Sendable {
    package var status: Int
    /// 名字都是小写。
    package var headers: [String: String]
    package var body = Data()

    package init(status: Int, headers: [String: String], body: Data = Data()) { (self.status, self.headers, self.body) = (status, headers, body) }

    var isDone: Bool { 200..<300 ~= status }

    /// 对面的钟。拿它和文件的时间比，两边的钟差多少都不要紧。
    var date: Date { headers["date"].flatMap(HTTPDate.read) ?? .now }
}

/// 把请求送出去，拿回应。测试时换成进程里的假服务器。
package protocol Transport: Sendable {
    /// 不跟着跳转，不自己加账号。
    func send(_ request: HTTPRequest) async throws -> HTTPReply
    /// 做成了的，正文来一块就交给 `take` 一块，不攒在内存里；没做成的照旧放在回应里。
    ///
    /// `take` 一次只叫一个，它报错就不收了。
    func pour(_ request: HTTPRequest, _ take: @escaping @Sendable (Data) throws -> Void) async throws -> HTTPReply
}

extension Transport {
    package func pour(_ request: HTTPRequest, _ take: @escaping @Sendable (Data) throws -> Void) async throws -> HTTPReply {
        var reply = try await send(request)
        guard reply.isDone else { return reply }
        try take(reply.body)
        reply.body = Data()
        return reply
    }
}

/// 边来边收的回应。
package struct HTTPStream: Sendable {
    package var status: Int
    /// 名字都是小写。
    package var headers: [String: String]
    /// 来一包给一包。不取了，连接就断开。
    package var body: AsyncThrowingStream<Data, any Error>

    package init(status: Int, headers: [String: String], body: AsyncThrowingStream<Data, any Error>) { (self.status, self.headers, self.body) = (status, headers, body) }
}

package protocol StreamTransport: Sendable {
    /// 不跟着跳转。头一到就回来，后面的在 `body` 里慢慢来。
    func stream(_ request: HTTPRequest) async throws -> HTTPStream
}

/// `Sun, 06 Nov 1994 08:49:37 GMT`。系统的格式化器不能几个线程一起用，这里又问得勤，就自己拆。
enum HTTPDate {
    private static let months = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"]
    private static let days = ["Sun", "Mon", "Tue", "Wed", "Thu", "Fri", "Sat"]

    static func read(_ text: String) -> Date? {
        let parts = text.split(whereSeparator: { " ,:-".contains($0) })
        guard parts.count >= 7, let day = Int(parts[1]), let month = months.firstIndex(of: String(parts[2])), var year = Int(parts[3]),
              let hour = Int(parts[4]), let minute = Int(parts[5]), let second = Int(parts[6])
        else { return nil }
        // 老写法只有两位数的年份。
        if year < 100 { year += year < 70 ? 2000 : 1900 }
        return DateComponents(calendar: .utc, year: year, month: month + 1, day: day, hour: hour, minute: minute, second: second).date
    }

    static func write(_ date: Date) -> String {
        let at = Calendar.utc.dateComponents([.year, .month, .day, .weekday, .hour, .minute, .second], from: date)
        let time = String(format: "%02d:%02d:%02d", at.hour!, at.minute!, at.second!)
        return "\(days[at.weekday! - 1]), \(String(format: "%02d", at.day!)) \(months[at.month! - 1]) \(at.year!) \(time) GMT"
    }
}

extension Calendar {
    static let utc: Calendar = {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = .gmt
        return calendar
    }()

    /// `20261222` 和 `140559`。
    func digits(_ date: Date) -> (day: String, time: String) {
        let at = dateComponents([.year, .month, .day, .hour, .minute, .second], from: date)
        return (String(format: "%04d%02d%02d", at.year!, at.month!, at.day!), String(format: "%02d%02d%02d", at.hour!, at.minute!, at.second!))
    }
}

/// 一台服务器：带上凭据，跟着跳转，把错误换成人话。
struct Server: Sendable {
    let home: URL
    let transport: any Transport
    /// 给请求加上凭据。只对用户填的那台主机调用。
    let authorize: @Sendable (inout HTTPRequest) -> Void

    func send(_ request: HTTPRequest) async throws -> HTTPReply {
        var request = request
        request.headers["Accept-Encoding"] = "identity"
        for _ in 0..<6 {
            var ready = request
            // 跳到别的主机就不带账号密码。
            if isHome(request.url) { authorize(&ready) }
            let reply = try await transport.send(ready)
            guard [301, 302, 303, 307, 308].contains(reply.status), let to = reply.headers["location"],
                  let next = URL(string: to, relativeTo: request.url)?.absoluteURL
            else { return reply }
            // 只有下载可以转到别处，很多网盘这么给下载地址。写的内容不能送到没说好的地方。
            guard isHome(next) || request.method == "GET", next.scheme == "https" || home.scheme == "http" else {
                throw Trouble(.badServer, "服务器让转到 \(next.scheme ?? "")://\(next.host() ?? "别处")，没有跟过去。请直接填那个地址")
            }
            request.url = next
        }
        throw Trouble(.badServer, "服务器让来回转个不停")
    }

    private func isHome(_ url: URL) -> Bool {
        let port = { (url: URL) in url.port ?? (url.scheme == "https" ? 443 : 80) }
        return url.host()?.lowercased() == home.host()?.lowercased() && url.scheme == home.scheme && port(url) == port(home)
    }
}

extension HTTPReply {
    /// 没做成的原因，一句能给人看的话。4xx 是对面明说不收，其余的说不清成没成。
    func refusal(_ doing: String) -> any Error {
        let trouble = switch status {
        case 401: Trouble(.badCredentials, "账号或密码不对")
        case 403: Trouble(.noPermission, "\(doing)：服务器不许（403）")
        case 404, 410: Trouble(.notFound, "\(doing)：找不到")
        case 413: Trouble(.tooLarge, "\(doing)：文件太大，服务器不收")
        case 423: Trouble(.other, "\(doing)：正被别的程序占着，过一会儿再试")
        case 429: Trouble(.offline, "\(doing)：问得太勤，服务器让歇一会儿")
        case 507: Trouble(.full, "\(doing)：服务器上没有空间了")
        case 500...: Trouble(.badServer, "\(doing)：服务器出错了（\(status)）")
        default: Trouble(.badServer, "\(doing)：服务器的回应看不懂（\(status)）")
        }
        if status == 412 { return Refused.changed }
        return 400..<500 ~= status && status != 408 || status == 507 ? Refused.no(trouble) : trouble
    }
}

extension Refused {
    var trouble: Trouble {
        switch self {
        case .changed: Trouble(.other, "刚刚在别处被改过")
        case let .no(trouble): trouble
        }
    }
}

/// 路径里的一段写进网址：不拿不准的一律编码。
func encoded(_ path: String) -> String {
    let plain = CharacterSet(charactersIn: "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-._~/")
    return path.addingPercentEncoding(withAllowedCharacters: plain) ?? path
}

// MARK: 真的走网络

package final class Web: NSObject, Transport, StreamTransport, URLSessionDataDelegate, @unchecked Sendable {
    private struct Waiting {
        var done: CheckedContinuation<HTTPReply, any Error>
        var body = Data()
        /// 不攒着的，来一块交出去一块。
        var take: (@Sendable (Data) throws -> Void)?
        var isPouring = false
        /// 攒着的最多这么大。
        var most: Int
        /// 对面说一共多少字节。
        var expectedLength: Int?
    }

    /// 边来边给的。头还没到的时候 `begun` 在等。
    private struct Flowing {
        var begun: CheckedContinuation<HTTPStream, any Error>?
        var tell: AsyncThrowingStream<Data, any Error>.Continuation
        var body: AsyncThrowingStream<Data, any Error>
    }

    private let lock = NSLock()
    private var waiting: [Int: Waiting] = [:]
    private var flowing: [Int: Flowing] = [:]
    private var doubts: [Int: CertificateQuestion] = [:]
    /// 还没登记上就已经取消了的。
    private var dropped: Set<Int> = []
    private var session: URLSession!
    #if !canImport(FoundationNetworking)
    private var pourSession: URLSession!
    #endif
    private var isClosed = false
    /// 再大的不收，免得把内存撑满。
    private let most: Int
    private let vouched: Vouched?
    #if canImport(Security)
    /// 系统信哪些根证书。只有测试才换。
    package var anchors: [SecCertificate]?
    /// 双向 TLS 直连时递给对面的本机证书，以及锁定对面的公钥 SPKI 指纹。
    package var peerClient: DeviceIdentity?
    package var pinnedServerSpki: String?
    /// 配对握手期间记录对面发来的原始 91 字节 SPKI，接着纳入承诺哈希。
    package var serverSpkiRecorder: (@Sendable (Data) -> Void)?
    #endif

    package init(timeout: TimeInterval = 30, most: Int = 512 << 20, vouched: Vouched? = nil) {
        self.most = most
        self.vouched = vouched
        super.init()
        let settings = URLSessionConfiguration.ephemeral
        settings.timeoutIntervalForRequest = timeout
        // 大文件要多久就给多久，半天没有动静才算断了。
        settings.timeoutIntervalForResource = 86_400
        settings.httpShouldSetCookies = false
        settings.urlCache = nil
        settings.requestCachePolicy = .reloadIgnoringLocalCacheData
        session = URLSession(configuration: settings, delegate: self, delegateQueue: nil)
        #if !canImport(FoundationNetworking)
        pourSession = URLSession(configuration: settings, delegate: PourSessionDelegate(self), delegateQueue: nil)
        #endif
    }

    /// 不关的话，会话会一直拿着自己不放。
    package func close() {
        lock.withLock { isClosed = true }
        session.finishTasksAndInvalidate()
        #if !canImport(FoundationNetworking)
        pourSession.finishTasksAndInvalidate()
        #endif
    }

    private func task(_ request: HTTPRequest) throws -> URLSessionDataTask {
        var out = URLRequest(url: request.url)
        out.httpMethod = request.method
        out.httpBody = request.body
        if let patience = request.patience { out.timeoutInterval = patience }
        request.headers.forEach { out.setValue($1, forHTTPHeaderField: $0) }
        // 会话关了以后再要，系统会直接让应用崩掉。
        return try lock.withLock {
            if isClosed { throw CancellationError() }
            return session.dataTask(with: out)
        }
    }

    package func stream(_ request: HTTPRequest) async throws -> HTTPStream {
        let task = try task(request), id = task.taskIdentifier
        let (body, tell) = AsyncThrowingStream.makeStream(of: Data.self, throwing: (any Error).self)
        // 不取了，或者取完了，都不再占着连接。
        tell.onTermination = { [weak self] _ in
            task.cancel()
            self?.lock.withLock { _ = self?.flowing.removeValue(forKey: id) }
        }
        defer { _ = lock.withLock { dropped.remove(id) } }
        return try await withTaskCancellationHandler {
            try await withCheckedThrowingContinuation { begun in
                let isLate = lock.withLock {
                    if dropped.contains(id) { return true }
                    flowing[id] = Flowing(begun: begun, tell: tell, body: body)
                    return false
                }
                if isLate { begun.resume(throwing: CancellationError()) } else { task.resume() }
            }
        } onCancel: {
            let begun = lock.withLock {
                dropped.insert(id)
                return flowing.removeValue(forKey: id)?.begun
            }
            task.cancel()
            begun?.resume(throwing: CancellationError())
        }
    }

    package func send(_ request: HTTPRequest) async throws -> HTTPReply { try await send(request, nil) }

    #if canImport(FoundationNetworking)
    package func pour(_ request: HTTPRequest, _ take: @escaping @Sendable (Data) throws -> Void) async throws -> HTTPReply { try await send(request, take) }
    #else
    private final class PourSessionDelegate: NSObject, URLSessionTaskDelegate, @unchecked Sendable {
        weak var owner: Web?
        init(_ owner: Web) { self.owner = owner }
    }

    private final class PourDelegate: NSObject, URLSessionTaskDelegate, @unchecked Sendable {
        unowned let owner: Web
        private let idLock = NSLock()
        private var storedId: Int?
        var taskId: Int? { idLock.withLock { storedId } }

        init(_ owner: Web) { self.owner = owner }

        private func note(_ task: URLSessionTask) {
            idLock.withLock { storedId = task.taskIdentifier }
        }

        func urlSession(
            _ session: URLSession, task: URLSessionTask, willPerformHTTPRedirection response: HTTPURLResponse, newRequest request: URLRequest,
            completionHandler: @escaping @Sendable (URLRequest?) -> Void
        ) {
            note(task)
            owner.urlSession(session, task: task, willPerformHTTPRedirection: response, newRequest: request, completionHandler: completionHandler)
        }

        func urlSession(
            _ session: URLSession, task: URLSessionTask, didReceive challenge: URLAuthenticationChallenge,
            completionHandler: @escaping @Sendable (URLSession.AuthChallengeDisposition, URLCredential?) -> Void
        ) {
            note(task)
            owner.urlSession(session, task: task, didReceive: challenge, completionHandler: completionHandler)
        }
    }

    package func pour(_ request: HTTPRequest, _ take: @escaping @Sendable (Data) throws -> Void) async throws -> HTTPReply {
        var out = URLRequest(url: request.url)
        out.httpMethod = request.method
        out.httpBody = request.body
        if let patience = request.patience { out.timeoutInterval = patience }
        request.headers.forEach { out.setValue($1, forHTTPHeaderField: $0) }
        let active = try lock.withLock { () -> URLSession in
            if isClosed { throw CancellationError() }
            return pourSession
        }
        let helper = PourDelegate(self)
        let bytes: URLSession.AsyncBytes
        let response: URLResponse
        do {
            (bytes, response) = try await active.bytes(for: out, delegate: helper)
        } catch {
            let doubt = helper.taskId.flatMap { id in lock.withLock { doubts.removeValue(forKey: id) } }
            if error is CancellationError, doubt == nil { throw error }
            throw Self.explain(error, doubt: doubt)
        }
        defer {
            if let id = helper.taskId { _ = lock.withLock { doubts.removeValue(forKey: id) } }
        }
        guard let answer = response as? HTTPURLResponse else {
            bytes.task.cancel()
            throw Trouble(.badServer, "对面回的不是网页协议")
        }
        let limit = min(request.most ?? most, most)
        let expected = response.expectedContentLength >= 0 ? Int(response.expectedContentLength) : nil
        guard 200..<300 ~= answer.statusCode else {
            if response.expectedContentLength > limit {
                bytes.task.cancel()
                throw Trouble(.tooLarge, "对面的文件太大，这台设备放不下")
            }
            var body = Data()
            do {
                var iterator = bytes.makeAsyncIterator()
                while let byte = try await iterator.next() {
                    body.append(byte)
                    if body.count > limit {
                        bytes.task.cancel()
                        throw Trouble(.tooLarge, "对面的文件太大，这台设备放不下")
                    }
                }
            } catch let trouble as Trouble {
                throw trouble
            } catch is CancellationError {
                bytes.task.cancel()
                throw CancellationError()
            } catch {
                bytes.task.cancel()
                let doubt = helper.taskId.flatMap { id in lock.withLock { doubts.removeValue(forKey: id) } }
                throw Self.explain(error, doubt: doubt)
            }
            return HTTPReply(status: answer.statusCode, headers: Self.headers(answer), body: body)
        }

        var chunk = [UInt8]()
        chunk.reserveCapacity(65_536)
        var total = 0
        do {
            var iterator = bytes.makeAsyncIterator()
            while let byte = try await iterator.next() {
                chunk.append(byte)
                if chunk.count == 65_536 {
                    total += chunk.count
                    try take(Data(chunk))
                    chunk.removeAll(keepingCapacity: true)
                    Arriving.tell(total, expected)
                }
            }
            if !chunk.isEmpty {
                total += chunk.count
                try take(Data(chunk))
                chunk.removeAll(keepingCapacity: true)
                Arriving.tell(total, expected)
            }
        } catch is CancellationError {
            bytes.task.cancel()
            throw CancellationError()
        } catch let urlErr as URLError {
            bytes.task.cancel()
            let doubt = helper.taskId.flatMap { id in lock.withLock { doubts.removeValue(forKey: id) } }
            throw Self.explain(urlErr, doubt: doubt)
        } catch {
            bytes.task.cancel()
            throw error
        }
        return HTTPReply(status: answer.statusCode, headers: Self.headers(answer), body: Data())
    }
    #endif

    private func send(_ request: HTTPRequest, _ take: (@Sendable (Data) throws -> Void)?) async throws -> HTTPReply {
        let task = try task(request), id = task.taskIdentifier
        defer { _ = lock.withLock { dropped.remove(id) } }
        return try await withTaskCancellationHandler {
            try await withCheckedThrowingContinuation { done in
                let isLate = lock.withLock {
                    if dropped.contains(id) { return true }
                    waiting[id] = Waiting(done: done, take: take, most: min(request.most ?? most, most))
                    return false
                }
                if isLate { done.resume(throwing: CancellationError()) } else { task.resume() }
            }
        } onCancel: {
            // 不等系统来说取消了：它可能赶在登记之前就说完，那样就永远等下去了。
            let ended = lock.withLock {
                dropped.insert(id)
                return waiting.removeValue(forKey: id)
            }
            task.cancel()
            ended?.done.resume(throwing: CancellationError())
        }
    }

    package func urlSession(
        _: URLSession, task: URLSessionTask, willPerformHTTPRedirection _: HTTPURLResponse, newRequest _: URLRequest,
        completionHandler: @escaping @Sendable (URLRequest?) -> Void
    ) {
        completionHandler(nil)
    }

    /// 一开头就说了太大的，一个字节都不用收。
    package func urlSession(
        _: URLSession, dataTask: URLSessionDataTask, didReceive response: URLResponse,
        completionHandler: @escaping @Sendable (URLSession.ResponseDisposition) -> Void
    ) {
        let ready = lock.withLock { () -> Flowing? in
            guard let own = flowing[dataTask.taskIdentifier] else { return nil }
            flowing[dataTask.taskIdentifier]?.begun = nil
            return own
        }
        if let ready {
            let answer = response as? HTTPURLResponse
            ready.begun?.resume(returning: HTTPStream(status: answer?.statusCode ?? 0, headers: answer.map(Self.headers) ?? [:], body: ready.body))
            return completionHandler(.allow)
        }
        let isPouring = lock.withLock {
            guard waiting[dataTask.taskIdentifier]?.take != nil, let status = (response as? HTTPURLResponse)?.statusCode, 200..<300 ~= status else { return false }
            waiting[dataTask.taskIdentifier]?.isPouring = true
            return true
        }
        if !isPouring, response.expectedContentLength > lock.withLock({ waiting[dataTask.taskIdentifier]?.most ?? most }) {
            refuse(dataTask)
            return completionHandler(.cancel)
        }
        let expected = response.expectedContentLength >= 0 ? Int(response.expectedContentLength) : nil
        lock.withLock { waiting[dataTask.taskIdentifier]?.expectedLength = expected }
        completionHandler(.allow)
    }

    package func urlSession(_: URLSession, dataTask: URLSessionDataTask, didReceive data: Data) {
        if let tell = lock.withLock({ flowing[dataTask.taskIdentifier]?.tell }) { return _ = tell.yield(data) }
        if let take = lock.withLock({ waiting[dataTask.taskIdentifier].flatMap { $0.isPouring ? $0.take : nil } }) {
            // 出了锁再交，它要解压、写磁盘。系统一次只叫一个，不会乱了先后。
            do { try take(data) } catch { refuse(dataTask, error) }
            return
        }
        let (isOver, count, expected) = lock.withLock { () -> (Bool, Int, Int?) in
            waiting[dataTask.taskIdentifier]?.body.append(data)
            let w = waiting[dataTask.taskIdentifier]
            return (w.map { $0.body.count > $0.most } ?? false, w?.body.count ?? 0, w?.expectedLength)
        }
        Arriving.tell(count, expected)
        if isOver { refuse(dataTask) }
    }

    #if canImport(Security)
    package func urlSession(
        _: URLSession, task: URLSessionTask, didReceive challenge: URLAuthenticationChallenge,
        completionHandler: @escaping @Sendable (URLSession.AuthChallengeDisposition, URLCredential?) -> Void
    ) {
        let method = challenge.protectionSpace.authenticationMethod
        if method == NSURLAuthenticationMethodClientCertificate, let peerClient {
            return completionHandler(
                .useCredential,
                URLCredential(identity: peerClient.identity, certificates: [peerClient.certificate], persistence: .forSession)
            )
        }
        guard method == NSURLAuthenticationMethodServerTrust,
              let trust = challenge.protectionSpace.serverTrust
        else {
            return completionHandler(.performDefaultHandling, nil)
        }
        if let pinned = pinnedServerSpki {
            guard let chain = SecTrustCopyCertificateChain(trust) as? [SecCertificate],
                  let leaf = chain.first,
                  let spki = DeviceIdentity.spkiFromCertificate(leaf),
                  PeerSAS.constantTimeEquals(PeerSAS.spkiFingerprint(spki), pinned)
            else {
                return completionHandler(.cancelAuthenticationChallenge, nil)
            }
            return completionHandler(.useCredential, URLCredential(trust: trust))
        }
        if let recorder = serverSpkiRecorder {
            guard let chain = SecTrustCopyCertificateChain(trust) as? [SecCertificate],
                  let leaf = chain.first,
                  let spki = DeviceIdentity.spkiFromCertificate(leaf)
            else {
                return completionHandler(.cancelAuthenticationChallenge, nil)
            }
            recorder(spki)
            return completionHandler(.useCredential, URLCredential(trust: trust))
        }
        guard let vouched else {
            return completionHandler(.performDefaultHandling, nil)
        }
        let host = challenge.protectionSpace.host
        let port = challenge.protectionSpace.port
        if let question = vouched.judge(host: host, port: port, trust: trust, anchors: anchors) {
            // 握手就停在这里，账号密码一个字节都还没发出去。
            lock.withLock { doubts[task.taskIdentifier] = question }
            return completionHandler(.cancelAuthenticationChallenge, nil)
        }
        completionHandler(.useCredential, URLCredential(trust: trust))
    }
    #endif

    /// 只放弃这一个。不能让人当成是整趟同步被取消了。
    private func refuse(_ task: URLSessionTask, _ why: any Error = Trouble(.tooLarge, "对面的文件太大，这台设备放不下")) {
        let ended = lock.withLock { waiting.removeValue(forKey: task.taskIdentifier) }
        task.cancel()
        ended?.done.resume(throwing: why)
    }

    package func urlSession(_: URLSession, task: URLSessionTask, didCompleteWithError error: (any Error)?) {
        let doubt = lock.withLock { doubts.removeValue(forKey: task.taskIdentifier) }
        if let ended = lock.withLock({ flowing.removeValue(forKey: task.taskIdentifier) }) {
            let why = error.map { Self.explain($0, doubt: doubt) }
            ended.begun?.resume(throwing: why ?? Trouble(.badServer, "对面回的不是网页协议"))
            return ended.tell.finish(throwing: why)
        }
        guard let ended = lock.withLock({ waiting.removeValue(forKey: task.taskIdentifier) }) else { return }
        if let error { return ended.done.resume(throwing: Self.explain(error, doubt: doubt)) }
        guard let answer = task.response as? HTTPURLResponse else {
            return ended.done.resume(throwing: Trouble(.badServer, "对面回的不是网页协议"))
        }
        ended.done.resume(returning: HTTPReply(status: answer.statusCode, headers: Self.headers(answer), body: ended.body))
    }

    private static func headers(_ answer: HTTPURLResponse) -> [String: String] {
        var headers = [String: String]()
        for (name, value) in answer.allHeaderFields { headers["\(name)".lowercased()] = "\(value)" }
        return headers
    }

    private static func explain(_ error: any Error, doubt: CertificateQuestion? = nil) -> any Error {
        if let doubt {
            let msg = doubt.isChanged ? "\(doubt.address) 换了证书，先停下来了" : "系统不信 \(doubt.address) 的证书"
            return Trouble(.untrusted, msg, certificate: doubt)
        }
        switch (error as? URLError)?.code {
        case .cancelled: return CancellationError()
        case .timedOut: return Trouble(.slow, "等了很久，服务器没有回应")
        case .notConnectedToInternet, .dataNotAllowed: return Trouble(.offline, "没有连上网络")
        case .cannotFindHost, .dnsLookupFailed: return Trouble(.offline, "找不到这台服务器，看看地址对不对")
        case .cannotConnectToHost: return Trouble(.offline, "连不上这台服务器")
        case .clientCertificateRejected, .clientCertificateRequired:
            return Trouble(.noPermission, "对面不认这台设备的证书")
        case .secureConnectionFailed, .serverCertificateUntrusted, .serverCertificateHasBadDate, .serverCertificateNotYetValid,
             .serverCertificateHasUnknownRoot:
            return Trouble(.badServer, "服务器的证书有问题，不敢连")
        default: return Trouble(.offline, "网络断了")
        }
    }
}
