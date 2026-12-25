import Foundation
@testable import MarkioLibrary
import Testing

/// 对着真的服务器跑。平时跳过，给了地址才跑，比如先 `rclone serve webdav 文件夹 --addr 127.0.0.1:18080 --user 用户 --pass 密码`，再：
///
/// `MARKIO_SERVER=http://用户:密码@127.0.0.1:18080/ MARKIO_SERVED=文件夹 swift test --filter 真的服务器`
///
/// S3 的地址写成 `s3+http://钥匙号:钥匙@127.0.0.1:18081/桶`。
@Suite("真的服务器", .serialized, .enabled(if: RealServer.address != nil && RealServer.served != nil)) struct RealServerTests {
    @Test func 会些什么() async throws {
        let server = try await RealServer()
        let traits = try await server.remote(over: server).probe(writing: true)
        print("它会：\(traits)")
        #expect(server.all.isEmpty, "试完要收拾干净")
    }

    @Test func 两台设备从头到尾走一遍() async throws {
        let server = try await RealServer(), bases = (Scratch(), Scratch())
        let first = try Library(home: bases.0.url, device: "书房", secrets: Secrets()), second = try Library(home: bases.1.url, device: "手机", secrets: Secrets())
        let one = try await first.addRemote(name: "家里", origin: server.origin, secret: server.secret).id
        for (path, text) in NetworkTests.files { try await first.write(Data(text.utf8), to: path, in: one) }
        try await first.refresh(one)
        #expect(await first.status(of: one).trouble == nil)
        #expect(server.all == NetworkTests.files)

        let two = try await second.addRemote(name: "家里", origin: server.origin, secret: server.secret).id
        try await second.refresh(two)
        for (path, text) in NetworkTests.files { #expect(try await second.read(path, in: two) == Data(text.utf8), "\(path)") }

        // 不设防的服务器上，刚写的要等核实过，别处删了才算数。
        try await Task.sleep(for: .seconds(try await server.crossing))
        try await first.refresh(one)

        // 两台同时改同一篇的不同地方，再改名、删除。
        let (here, there) = (try await first.docs(), try await second.docs())
        func id(_ path: String, _ cards: [DocCard]) throws -> DocID { try #require(cards.first { $0.path == path }).id }
        let long = NetworkTests.files["长的.md"]!
        _ = try await first.save(id("长的.md", here), text: "开头加的。\n" + long, from: first.open(id("长的.md", here)).version)
        _ = try await second.save(id("长的.md", there), text: long + "结尾加的。\n", from: second.open(id("长的.md", there)).version)
        _ = try await second.move(id("c#d.md", there), to: "空 格/换了 名#字.md")
        try await second.trash(id("空 格/中 文.md", there))
        for _ in 0..<2 {
            try await first.refresh(one)
            try await second.refresh(two)
        }
        try await first.refresh(one)
        let all = server.all
        #expect(all["长的.md"] == "开头加的。\n" + long + "结尾加的。\n")
        #expect(all.count == NetworkTests.files.count - 1 && all["空 格/换了 名#字.md"] == "2", "\(all.mapValues(\.count))")
        #expect(Set(try await first.docs().map(\.path)) == Set(all.keys))
        #expect(await second.status(of: two).trouble == nil)
    }

    @Test func 随机模拟() async throws {
        for seed in SimulationTests.seeds {
            let server = try await RealServer()
            let world = World(seed) { _ in server }
            do { try await world.play() } catch {
                Issue.record("种子 \(seed)：\(error)")
                if SimulationTests.environment["MARKIO_LOG"] != nil { print(world.log.joined(separator: "\n")) }
            }
        }
    }
}

/// 一个真的服务器上单独的一处地方。对面有什么，直接去它的文件夹里看。
final class RealServer: FakeServer {
    static let address = SimulationTests.environment["MARKIO_SERVER"].flatMap(URLComponents.init(string:))
    static let served = SimulationTests.environment["MARKIO_SERVED"].map { URL(filePath: $0, directoryHint: .isDirectory) }

    let origin: Place.Origin
    let secret: String
    private let folder: URL
    private let web = Web(timeout: 10)
    private let plan = Box<(@Sendable (HTTPRequest) -> Fault?)?>(nil)
    private let seen = Box<[HTTPRequest]>([])

    init() async throws {
        guard var address = Self.address, let served = Self.served else { throw Trouble(.notFound, "没有给地址") }
        let name = "试 \(UUID().uuidString)", user = address.user ?? ""
        secret = address.password ?? ""
        (address.user, address.password) = (nil, nil)
        if address.scheme?.hasPrefix("s3+") == true {
            address.scheme = String(address.scheme!.dropFirst(3))
            let bucket = address.path.split(separator: "/").first.map(String.init) ?? ""
            address.path = ""
            origin = .s3(endpoint: address.url!, region: "us-east-1", bucket: bucket, prefix: name, keyID: user)
            folder = served.appending(path: bucket).appending(path: name)
        } else {
            address.path += (address.path.hasSuffix("/") ? "" : "/") + name
            let home = address.url!
            origin = .webdav(address: home, user: user)
            folder = served.appending(path: name)
            // 地址指着的文件夹，用的人应该早就建好了。
            let login = "Basic " + Data("\(user):\(secret)".utf8).base64EncodedString()
            let made = try await web.send(HTTPRequest(method: "MKCOL", url: home, headers: ["Authorization": login]))
            guard made.isDone else { throw Trouble(.badServer, "建不了试用的文件夹：\(made.status)") }
        }
    }

    deinit { web.close() }

    /// 写完要隔多久才算核实过。写和删都认版本的不用等。
    var crossing: TimeInterval {
        get async throws {
            let traits = try await remote(over: self).probe(writing: true)
            return traits.guardsWrites && traits.guardsRemoval ? 0 : Engine.crossing
        }
    }
    var all: [String: String] { Scratch.all(in: folder) }
    var requests: [HTTPRequest] { seen.value }

    func fail(_ plan: (@Sendable (HTTPRequest) -> Fault?)?) { self.plan.change { $0 = plan } }

    /// 模拟里几台设备轮着走，每台一次只能有一个请求。
    func remote(over transport: any Transport) -> any Remote {
        guard case let .webdav(address, user) = origin else { return try! origin.remote(secret: secret, transport: transport)! }
        return WebDAV(address: address, user: user, password: secret, transport: transport, width: 1)
    }

    static func isList(_ request: HTTPRequest) -> Bool { request.method == "PROPFIND" || request.url.query()?.contains("list-type") == true }

    func send(_ request: HTTPRequest) async throws -> HTTPReply {
        seen.change { $0.append(request) }
        switch plan.value?(request) {
        case nil: return try await web.send(request)
        case let .status(code)?: return HTTPReply(status: code, headers: [:])
        case .replyLost?:
            _ = try await web.send(request)
            throw Trouble(.offline, "断了")
        case .login?: return HTTPReply(status: 200, headers: ["content-type": "text/html"], body: Data("<html>请登录</html>".utf8))
        default: throw Trouble(.offline, "断了")
        }
    }
}
