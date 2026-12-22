import Foundation

/// 实测服务器会什么。光看它拒绝不拒绝不够：有的见了条件就一律拒绝，对的也要放行才算会。
extension WebDAV {
    func probe(writing: Bool) async throws -> RemoteTraits {
        _ = try await level("")
        guard writing else { return RemoteTraits() }
        let trial = Trial(dav: self, name: Self.draftPrefix + UUID().uuidString)
        let result = await Swift.Result { try await trial.run() }
        await trial.clean()
        return try result.get()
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
            let first = try await dav.put(one, dav.url(a))
            guard first.isDone else { throw (first.refusal("试着写一个文件") as? Refused)?.trouble ?? first.refusal("试着写一个文件") }
            guard try await holds(a, one), let seen = try await dav.look(a) else {
                throw Trouble(.badServer, "写进去的文件读不回来，这个地址没法用来同步")
            }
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

        func clean() async {
            for left in [a, b, c] { _ = try? await dav.send("DELETE", dav.url(left)) }
        }

        private func holds(_ name: String, _ data: Data) async throws -> Bool {
            let reply = try await dav.send("GET", dav.url(name))
            return reply.status == 200 && reply.body == data
        }

        private func write(_ data: Data, _ name: String, _ condition: [String: String] = [:]) async throws -> Bool {
            try await dav.put(data, dav.url(name), condition).isDone
        }

        private func move(_ from: String, _ to: String, over: Bool = false, tag: String? = nil) async throws -> Bool {
            var headers = ["Destination": dav.url(to).absoluteString, "Overwrite": over ? "T" : "F"]
            if let tag { headers["If"] = "<\(dav.url(to).absoluteString)> ([\(tag)])" }
            let reply = try await dav.send("MOVE", dav.url(from), headers)
            return reply.isDone && reply.status != 207
        }

        private func guardsWrites(_ tag: String) async throws -> Bool {
            if try await write(two, a, ["If-Match": wrong]) { return false }
            if try await write(two, a, ["If-None-Match": "*"]) { return false }
            guard try await holds(a, one), try await write(two, a, ["If-Match": tag]) else { return false }
            return try await holds(a, two)
        }

        private func guardsRemoval() async throws -> Bool {
            guard try await write(one, c), let tag = try await dav.look(c)?.condition else { return false }
            if try await dav.send("DELETE", dav.url(c), ["If-Match": wrong]).isDone { return false }
            guard try await holds(c, one) else { return false }
            return try await dav.send("DELETE", dav.url(c), ["If-Match": tag]).isDone
        }

        private func canMove() async throws -> Bool {
            guard try await write(one, a), try await move(a, b) else { return false }
            return try await holds(b, one)
        }

        private func guardsNewMove() async throws -> Bool {
            guard try await write(two, c) else { return false }
            if try await move(c, b) { return false }
            guard try await holds(b, one) else { return false }
            return try await holds(c, two)
        }

        private func guardsMove() async throws -> Bool {
            guard let tag = try await dav.look(b)?.condition else { return false }
            if try await move(c, b, over: true, tag: wrong) { return false }
            guard try await holds(b, one), try await move(c, b, over: true, tag: tag) else { return false }
            return try await holds(b, two)
        }
    }
}

private extension Result where Failure == any Error {
    init(_ work: () async throws -> Success) async {
        do { self = .success(try await work()) } catch { self = .failure(error) }
    }
}
