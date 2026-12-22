import Foundation

/// 实测服务器会什么。光看它拒绝不拒绝不够：有的见了条件就一律拒绝，对的也要放行才算会。
extension WebDAV {
    func probe(writing: Bool) async throws -> RemoteTraits {
        _ = try await level("")
        guard writing else { return RemoteTraits() }
        return try await Answer.agreed(where: { $0.guardsWrites && $0.guardsRemoval && $0.guardsMove && $0.tellsTag }) {
            let trial = Trial(dav: self, name: Self.draftPrefix + UUID().uuidString)
            let result = await Swift.Result { try await trial.run() }
            await trial.clean()
            return try result.get()
        }
    }

    private struct Trial {
        let dav: WebDAV
        let name: String
        let one = Data("1".utf8)
        let two = Data("22".utf8)
        let wrong = "\"markio-0\""

        var a: String { name + "-a" }
        var b: String { name + "-b" }
        var c: String { name + "-c" }

        func run() async throws -> RemoteTraits {
            var traits = RemoteTraits()
            let first = try await ask("PUT", a, [:], one)
            guard first.isDone else { throw (first.refusal("试着写一个文件") as? Refused)?.trouble ?? first.refusal("试着写一个文件") }
            guard try await holds(a, one), let seen = try await dav.look(a) else { throw Answer.unreadable }
            if let tag = seen.condition {
                traits.tellsTag = first.headers["etag"] == tag
                traits.guardsWrites = try await guardsWrites(tag)
                traits.guardsRemoval = try await guardsRemoval()
            }
            traits.canMove = try await canMove()
            if traits.canMove { traits.guardsNewMove = try await guardsNewMove() }
            if traits.guardsNewMove { traits.guardsMove = try await guardsMove() }
            traits.mayTear = !traits.canMove || traits.guardsWrites && !(traits.guardsMove && traits.guardsNewMove)
            return traits
        }

        /// 一时忙不过来的，再试两次。试错了会一直记着，以后都用没有保护的写法。
        private func ask(_ method: String, _ name: String, _ headers: [String: String] = [:], _ body: Data? = nil) async throws -> HTTPReply {
            try await Answer.settled { try await dav.send(method, dav.url(name), headers, body: body) }
        }

        func clean() async {
            for left in [a, b, c] { _ = try? await dav.send("DELETE", dav.url(left)) }
        }

        private func holds(_ name: String, _ data: Data) async throws -> Bool {
            try await Answer.holds(ask("GET", name), data, of: [one, two])
        }

        private func write(_ data: Data, _ name: String, _ condition: [String: String] = [:]) async throws -> Answer {
            try await Answer(ask("PUT", name, condition, data))
        }

        private func move(_ from: String, _ to: String, over: Bool = false, tag: String? = nil) async throws -> Answer {
            var headers = ["Destination": dav.url(to).absoluteString, "Overwrite": over ? "T" : "F"]
            if let tag { headers["If"] = "<\(dav.url(to).absoluteString)> ([\(tag)])" }
            let reply = try await ask("MOVE", from, headers)
            return reply.status == 207 ? .unclear : Answer(reply)
        }

        private func guardsWrites(_ tag: String) async throws -> Bool {
            guard try await write(two, a, ["If-Match": wrong]) == .refused, try await write(two, a, ["If-None-Match": "*"]) == .refused,
                  try await holds(a, one), try await write(two, a, ["If-Match": tag]) == .done
            else { return false }
            return try await holds(a, two)
        }

        private func guardsRemoval() async throws -> Bool {
            guard try await write(one, c) == .done, let tag = try await dav.look(c)?.condition else { return false }
            guard try await Answer(ask("DELETE", c, ["If-Match": wrong])) == .refused, try await holds(c, one) else { return false }
            return try await Answer(ask("DELETE", c, ["If-Match": tag])) == .done
        }

        private func canMove() async throws -> Bool {
            guard try await write(one, a) == .done, try await move(a, b) == .done else { return false }
            return try await holds(b, one)
        }

        private func guardsNewMove() async throws -> Bool {
            guard try await write(two, c) == .done, try await move(c, b) == .refused, try await holds(b, one) else { return false }
            return try await holds(c, two)
        }

        private func guardsMove() async throws -> Bool {
            guard let tag = try await dav.look(b)?.condition else { return false }
            guard try await move(c, b, over: true, tag: wrong) == .refused, try await holds(b, one),
                  try await move(c, b, over: true, tag: tag) == .done
            else { return false }
            return try await holds(b, two)
        }
    }
}

/// 试本领时的一个回答。
enum Answer {
    case done, refused
    /// 出了别的毛病，说明不了它会不会。
    case unclear

    init(_ reply: HTTPReply) { self = reply.isDone ? .done : 400..<500 ~= reply.status && !Self.isBusy(reply) ? .refused : .unclear }

    static let unreadable = Trouble(.badServer, "写进去的文件读不回来，这个地址没法用来同步")

    /// 那里现在是不是 `data`。读回来的不是试着写的任何一份，多半是登录页，这一次试的都不算数。
    static func holds(_ reply: HTTPReply, _ data: Data, of all: [Data]) throws -> Bool {
        if reply.status == 404 || reply.status == 410 { return false }
        guard reply.status == 200, all.contains(reply.body) else { throw unreadable }
        return reply.body == data
    }

    /// 样样都会的一次就算数。有不会的，要两次试出来一样才信：碰上一回登录页，也会显得它不会。
    static func agreed(where isWhole: (RemoteTraits) -> Bool, _ trial: () async throws -> RemoteTraits) async throws -> RemoteTraits {
        var last = try await trial()
        for _ in 0..<4 where !isWhole(last) {
            let next = try await trial()
            if next == last { return next }
            last = next
        }
        return last
    }

    /// 一时忙不过来的，歇一下再试两次。
    static func settled(_ ask: () async throws -> HTTPReply) async throws -> HTTPReply {
        for pause in [100, 400] {
            let reply = try await ask()
            guard isBusy(reply) else { return reply }
            try await Task.sleep(for: .milliseconds(pause))
        }
        return try await ask()
    }

    private static func isBusy(_ reply: HTTPReply) -> Bool { reply.status >= 500 && reply.status != 501 || [408, 423, 425, 429].contains(reply.status) }
}

private extension Result where Failure == any Error {
    init(_ work: () async throws -> Success) async {
        do { self = .success(try await work()) } catch { self = .failure(error) }
    }
}
