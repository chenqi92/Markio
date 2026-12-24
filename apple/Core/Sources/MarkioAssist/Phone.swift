import Foundation
import MarkioLibrary

/// 往外发的只有这一个出口。发的是 `Ask`，里面人写的、笔记里的都已经洗过。
public struct Phone: Sendable {
    private let wire: any StreamTransport
    /// 自己再试之前等一会儿，测试里不真的等。
    var sleep: @Sendable (Double) async throws -> Void = { try await Task.sleep(for: .seconds($0)) }

    public init() { wire = Web(timeout: 300) }
    init(_ wire: any StreamTransport) { self.wire = wire }

    /// 一次正在说的。
    public struct Call: Sendable {
        /// 一件一件来，最后一件总是 `over`，叫停了也有。
        public let heard: AsyncStream<Heard>
        fileprivate let work: Task<Void, Never>
        /// 停在这里，已经出来的字都算数，连接马上断开。
        public func stop() { work.cancel() }
    }

    /// 问一次。连不上、对面说忙的，自己悄悄再试，最多两次。已经回了 200 的，断了也不自己重发：那边也许已经算了钱。
    public func ask(_ ask: Ask, key: String?) -> Call {
        let (stream, tell) = AsyncStream.makeStream(of: Heard.self)
        let work = Task {
            let stamp = Speaker.stamp(ask)
            var tries = 0
            while true {
                var listener = Listener(ask.provider, model: ask.model), fault: Fault?, last = End.cut, hasBegun = false
                func pass(_ events: [Event]) {
                    for event in events { if case let .end(end, why) = event { (last, fault) = (end, end == .failed ? why : nil) } else { tell.yield(.event(event)) } }
                }
                do {
                    let request = try Speaker.request(ask, key: key), answer = try await wire.stream(request)
                    if answer.status == 200 {
                        hasBegun = true
                        for try await chunk in answer.body {
                            pass(listener.feed(chunk))
                            // 说完了的不等它断开。
                            if listener.isOver { break }
                        }
                        pass(listener.finish())
                    } else {
                        var body = Data()
                        for try await chunk in answer.body where body.count < 1 << 20 { body += chunk }
                        (last, fault) = (.failed, Fault(status: answer.status, body: body, after: answer.headers["retry-after"], tries: tries))
                    }
                } catch {
                    // 地址写错了这些，再试也没用。
                    switch (error as? Trouble)?.code {
                    case .slow: (last, fault) = (hasBegun ? .cut : .failed, .slow)
                    case _ where hasBegun: (last, fault) = (.cut, nil)
                    case .offline, nil: (last, fault) = (.failed, Fault(status: 0, tries: tries))
                    default: (last, fault) = (.failed, Fault(error.localizedDescription))
                    }
                }
                if !hasBegun, !Task.isCancelled, let wait = fault?.wait, (try? await sleep(wait)) != nil, !Task.isCancelled {
                    tries += 1
                    continue
                }
                // 收尾前剩下的几个字也给出来。对面说过停了的，断在后面也算说完。
                for event in listener.isOver ? [] : listener.finish() {
                    if case let .end(end, _) = event { if last == .cut, fault == nil { last = end } } else { tell.yield(.event(event)) }
                }
                if Task.isCancelled { (last, fault) = (.stopped, nil) }
                var reply = listener.reply
                reply.stamp = stamp
                tell.yield(.over(last, fault, reply, listener.usage))
                return tell.finish()
            }
        }
        // 没有人听了，也不接着说。
        tell.onTermination = { _ in work.cancel() }
        return Call(heard: stream, work: work)
    }

    /// 收到的：一件一件的事，和最后的收尾。
    public enum Heard: Sendable {
        case event(Event)
        case over(End, Fault?, Reply, Usage?)
    }

    /// 对面有哪几个模型。一页一页要，全要齐。
    public func models(_ provider: Provider, key: String?, hides: Catalogue) async throws -> [ModelInfo] { try await models(provider, key: key, hides: hides.hides) }

    /// 能把字换算成数的那几个。
    public func rulers(_ provider: Provider, key: String?) async throws -> [ModelInfo] {
        try await models(provider, key: key, hides: []).filter { model in ["embed", "bge", "gte-", "e5-"].contains { model.id.lowercased().contains($0) } }
    }

    private func models(_ provider: Provider, key: String?, hides: [String]) async throws -> [ModelInfo] {
        guard let first = Roll.url(provider) else { throw Fault("地址写得不对") }
        var (out, next, seen) = ([ModelInfo](), URL?.some(first), Set<String>())
        for _ in 0..<20 {
            guard let url = next else { break }
            let body = try await patiently(HTTPRequest(method: "GET", url: url, headers: Speaker.headers(provider, key)))
            let page = Roll.read(body, provider, hides: hides)
            out += page.models.filter { seen.insert($0.id).inserted }
            next = page.next == url ? nil : page.next
        }
        return out
    }

    /// 要一份东西。没成的按说好的再试。
    func patiently(_ request: HTTPRequest) async throws -> JSON {
        var tries = 0
        while true {
            let fault: Fault
            do {
                let reply = try await collect(request)
                if reply.status == 200 {
                    guard let body = JSON(reply.body) else { throw reply.body.first { ![9, 10, 13, 32].contains($0) } == UInt8(ascii: "<") ? Fault.page : Fault(status: 404) }
                    return body
                }
                fault = Fault(status: reply.status, body: reply.body, after: reply.headers["retry-after"], tries: tries)
            } catch let known as Fault { throw known } catch {
                try Task.checkCancellation()
                if (error as? Trouble)?.code == .slow { throw Fault.slow }
                fault = Fault(status: 0, tries: tries)
            }
            guard let wait = fault.wait else { throw fault }
            try await sleep(wait)
            tries += 1
        }
    }

    /// 一次收完的。
    func collect(_ request: HTTPRequest) async throws -> HTTPReply {
        let answer = try await wire.stream(request)
        var body = Data()
        do {
            for try await chunk in answer.body {
                body += chunk
                if body.count > 64 << 20 { throw Fault("回来的东西太大") }
            }
        } catch where answer.status == 200 && !(error is Fault) {
            // 已经答应了的，断在半路也不再要一遍。
            try Task.checkCancellation()
            throw (error as? Trouble)?.code == .slow ? Fault.slow : Fault("连接断了")
        }
        return HTTPReply(status: answer.status, headers: answer.headers, body: body)
    }
}
