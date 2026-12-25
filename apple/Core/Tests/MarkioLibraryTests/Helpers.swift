import Foundation
import Testing
@testable import MarkioLibrary

/// `dialect/` 里的一份用例。有不认识的字段就报错，免得名字写错了、其实没检查。
func cases<T: Decodable>(_ file: String, _ fields: String, as type: T.Type) throws -> [T] {
    let url = URL(filePath: #filePath).appending(path: "../../../../../dialect/\(file)").standardizedFileURL, data = try Data(contentsOf: url)
    let all = try #require(JSONSerialization.jsonObject(with: data) as? [String: Any]), raw = try #require(all["cases"] as? [[String: Any]])
    let known = Set(fields.split(separator: " ").map(String.init) + ["name"])
    for one in raw { #expect(Set(one.keys).isSubset(of: known), "\(file)：\(one["name"] ?? "")") }
    return try JSONDecoder().decode([T].self, from: JSONSerialization.data(withJSONObject: raw))
}

/// 用完就删的文件夹。
final class Scratch: Sendable {
    let url: URL

    /// 放在哪里。平常在内存盘上，要量真的磁盘就给 `MARKIO_SCRATCH`。
    static let base: URL = {
        if let own = ProcessInfo.processInfo.environment["MARKIO_SCRATCH"] { return URL(filePath: own, directoryHint: .isDirectory) }
        return FileManager.default.isWritableFile(atPath: "/dev/shm") ? URL(filePath: "/dev/shm", directoryHint: .isDirectory) : FileManager.default.temporaryDirectory
    }()

    init() {
        url = Self.base.appending(path: "markio-\(UUID().uuidString)", directoryHint: .isDirectory)
        try? FileManager.default.createDirectory(at: url, withIntermediateDirectories: true)
    }

    deinit { try? FileManager.default.removeItem(at: url) }

    func file(_ path: String) -> URL { url.appending(path: path) }

    func put(_ text: String, _ path: String) throws { try put(Data(text.utf8), path) }

    func put(_ data: Data, _ path: String) throws {
        try FileManager.default.createDirectory(at: file(path).deletingLastPathComponent(), withIntermediateDirectories: true)
        try data.write(to: file(path))
    }

    func text(_ path: String) -> String? { (try? Data(contentsOf: file(path))).map { String(decoding: $0, as: UTF8.self) } }

    /// 看得见的文件，和它们的内容。
    func all() -> [String: String] { Self.all(in: url) }

    static func all(in url: URL) -> [String: String] {
        let items = (try? Folder(url).list().items) ?? []
        return Dictionary(items.map { ($0.path, (try? Data(contentsOf: url.appending(path: $0.path))).map { String(decoding: $0, as: UTF8.self) } ?? "") }) {
            "两个名字看起来一样：\($0)\($1)"
        }
    }
}

final class Secrets: SecretStore {
    private let box = Box([String: String]())
    func secret(for name: String) -> String? { box.value[name] }
    func set(_ secret: String?, for name: String) { box.change { $0[name] = secret } }
    var all: [String: String] { box.value }
}

/// 测试里几处一起用的东西。
final class Box<T>: @unchecked Sendable {
    private let lock = NSLock()
    private var inside: T
    init(_ value: T) { inside = value }
    var value: T { lock.withLock { inside } }
    @discardableResult func change<R>(_ work: (inout T) throws -> R) rethrows -> R { try lock.withLock { try work(&inside) } }
}

/// 等到它是真的为止，等太久就算没等到。
func until(_ what: Comment = "", _ limit: Duration = .seconds(60), at: SourceLocation = #_sourceLocation, _ isIt: () async throws -> Bool) async throws {
    let start = ContinuousClock.now
    while try await !isIt() {
        guard ContinuousClock.now - start < limit else {
            Issue.record("一直没等到\(what.rawValue)", sourceLocation: at)
            throw Trouble(.slow, "一直没等到")
        }
        try await Task.sleep(for: .milliseconds(15))
    }
}

func trouble(_ work: () async throws -> Void) async -> Trouble? {
    do {
        try await work()
        return nil
    } catch { return error as? Trouble ?? Trouble(.other, "\(error)") }
}
