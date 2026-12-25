import Foundation

/// 阿里云盘开放平台只读来源：没有同名条件覆盖接口，一律只收不发。
final class AlipanRemote: Remote, Browsing, @unchecked Sendable {
    private static let label = "阿里云盘"
    private static let host = "openapi.alipan.com"
    private static let base = "https://openapi.alipan.com"

    private let lock = NSLock()
    private var origin: Place.Alipan
    private let caller: Caller

    init(_ origin: Place.Alipan, _ key: Key, _ transport: any Transport) {
        self.origin = origin
        self.caller = Caller(Self.label, service: "alipan", key: key, transport: transport, hosts: [Self.host])
    }

    var identity: String {
        let current = lock.withLock { origin }
        let drive = current.drive.isEmpty ? "default" : current.drive
        let folder = current.id.isEmpty ? "root" : current.id
        return "alipan://\(drive)/\(folder)"
    }

    var settled: Place.Origin? { lock.withLock { .alipan(origin) } }

    private func ensureDrive() async throws -> String {
        if let existing = lock.withLock({ origin.drive.isEmpty ? nil : origin.drive }) {
            return existing
        }
        let info = try await postJSON("/adrive/v1.0/user/getDriveInfo", body: "{}")
        guard let drive = info.text("default_drive_id") ?? info.text("backup_drive_id"), !drive.isEmpty else {
            throw CloudJSON.broken
        }
        lock.withLock {
            origin.drive = drive
            if origin.id.isEmpty { origin.id = "root" }
        }
        return drive
    }

    func probe(writing _: Bool) async throws -> RemoteTraits {
        let drive = try await ensureDrive()
        let folderId = lock.withLock { origin.id.isEmpty ? "root" : origin.id }
        if folderId != "root" {
            let body = "{\"drive_id\":\(CloudJSON.quote(drive)),\"file_id\":\(CloudJSON.quote(folderId))}"
            _ = try await postJSON("/adrive/v1.0/openFile/get", body: body)
        }
        return RemoteTraits()
    }

    func folders() async throws -> [CloudFolder] {
        let drive = try await ensureDrive()
        let current = lock.withLock { origin }
        let parentId = current.id.isEmpty ? "root" : current.id
        var out = [CloudFolder]()
        for item in try await listChildren(drive: drive, parentId: parentId, onlyFolders: true) {
            guard item.text("type") == "folder",
                  let id = item.text("file_id"), !id.isEmpty,
                  let name = item.text("name"), !name.isEmpty
            else { continue }
            let nextPath = current.path.isEmpty ? "/\(name)" : "\(current.path)/\(name)"
            out.append(CloudFolder(name: name, origin: .alipan(Place.Alipan(id: id, path: nextPath, drive: drive))))
        }
        return out.sorted { $0.name.localizedStandardCompare($1.name) == .orderedAscending }
    }

    func makeFolder(_: String) async throws -> CloudFolder {
        throw Self.readOnlyTrouble
    }

    func list() async throws -> RemoteListing {
        let drive = try await ensureDrive()
        let rootId = lock.withLock { origin.id.isEmpty ? "root" : origin.id }
        var out = RemoteListing(isWhole: true, isCaseBlind: false)
        var queue: [(id: String, prefix: String)] = [(rootId, "")]
        while !queue.isEmpty {
            let current = queue.removeFirst()
            let items = try await listChildren(drive: drive, parentId: current.id, onlyFolders: false)
            for item in items {
                guard let kind = item.text("type"),
                      let id = item.text("file_id"), !id.isEmpty,
                      let name = item.text("name"), !name.isEmpty
                else { throw CloudJSON.broken }
                let rel = current.prefix.isEmpty ? name : "\(current.prefix)/\(name)"
                guard Paths.isSound(rel) else {
                    out.unseen[rel] = "名字在这台设备上用不了"
                    continue
                }
                if Skipped.hides(path: rel) { continue }
                if kind == "folder" {
                    queue.append((id, rel))
                } else if kind == "file" {
                    let size = item.number("size") ?? -1
                    let modified = item.date("updated_at")
                    let stamp = item.text("content_hash") ?? item.text("updated_at") ?? ""
                    let tag = "\(id):\(stamp)"
                    out.files.append(RemoteFile(path: rel, version: RemoteVersion(tag: tag, size: size, modified: modified, isSettled: true)))
                }
            }
        }
        out.files.sort { $0.path < $1.path }
        return out
    }

    func read(_ path: String, listed: RemoteVersion?) async throws -> (Data, RemoteVersion) {
        let drive = try await ensureDrive()
        let fileId: String
        var version = listed ?? .unknown
        if let tag = listed?.tag, let colon = tag.firstIndex(of: ":"), colon > tag.startIndex {
            fileId = String(tag[..<colon])
        } else if let found = try await resolvePath(drive: drive, path: path) {
            fileId = found.fileId
            version = found.version
        } else {
            throw Refused.no(Trouble(.notFound, "“\(Paths.name(path))”在对面已经没有了"))
        }

        let askBody = "{\"drive_id\":\(CloudJSON.quote(drive)),\"file_id\":\(CloudJSON.quote(fileId))}"
        let dlInfo = try await postJSON("/adrive/v1.0/openFile/getDownloadUrl", body: askBody)
        guard let rawURL = dlInfo.text("url"), let url = percentExact(rawURL), url.scheme == "https" else {
            throw CloudJSON.broken
        }
        let reply = try await caller.bare(HTTPRequest(method: "GET", url: url, headers: ["Accept-Encoding": "identity"]))
        guard reply.isDone else {
            if reply.status == 404 {
                throw Refused.no(Trouble(.notFound, "“\(Paths.name(path))”在对面已经没有了"))
            }
            throw Trouble(.badServer, "阿里云盘下载失败（\(reply.status)）")
        }
        if version.size < 0, let sz = dlInfo.number("size") {
            version.size = sz
        }
        if version.tag == nil {
            version = RemoteVersion(tag: "\(fileId):\(dlInfo.text("content_hash") ?? "")", size: reply.body.count, isSettled: true)
        }
        return (reply.body, version)
    }

    func look(_ path: String) async throws -> RemoteVersion? {
        let drive = try await ensureDrive()
        return try await resolvePath(drive: drive, path: path)?.version
    }

    func write(_: Data, to _: String, over _: RemoteVersion?, _: RemoteTraits) async throws -> RemoteVersion {
        throw Refused.no(Self.readOnlyTrouble)
    }

    func remove(_: String, _: RemoteVersion, _: RemoteTraits) async throws {
        throw Refused.no(Self.readOnlyTrouble)
    }

    func move(_: String, to _: String, _: RemoteVersion, _: RemoteTraits) async throws -> RemoteVersion {
        throw Refused.no(Self.readOnlyTrouble)
    }

    private static var readOnlyTrouble: Trouble {
        Trouble(.readOnly, "阿里云盘没有覆盖接口，只收不发")
    }

    private func resolvePath(drive: String, path: String) async throws -> (fileId: String, version: RemoteVersion)? {
        let parts = path.split(separator: "/").map(String.init)
        guard !parts.isEmpty else { return nil }
        var currentId = lock.withLock { origin.id.isEmpty ? "root" : origin.id }
        for (idx, part) in parts.enumerated() {
            let isLast = idx == parts.count - 1
            let items = try await listChildren(drive: drive, parentId: currentId, onlyFolders: !isLast)
            guard let match = items.first(where: { $0.text("name") == part && $0.text("type") == (isLast ? "file" : "folder") }),
                  let id = match.text("file_id"), !id.isEmpty
            else { return nil }
            if isLast {
                let size = match.number("size") ?? -1
                let modified = match.date("updated_at")
                let stamp = match.text("content_hash") ?? match.text("updated_at") ?? ""
                return (id, RemoteVersion(tag: "\(id):\(stamp)", size: size, modified: modified, isSettled: true))
            }
            currentId = id
        }
        return nil
    }

    private func listChildren(drive: String, parentId: String, onlyFolders: Bool) async throws -> [CloudJSON] {
        var all = [CloudJSON]()
        var marker = ""
        var seenMarkers = Set<String>()
        while true {
            var fields = [
                "\"drive_id\":\(CloudJSON.quote(drive))",
                "\"parent_file_id\":\(CloudJSON.quote(parentId))",
                "\"limit\":100",
            ]
            if onlyFolders { fields.append("\"type\":\"folder\"") }
            if !marker.isEmpty { fields.append("\"marker\":\(CloudJSON.quote(marker))") }
            let page = try await postJSON("/adrive/v1.0/openFile/list", body: "{\(fields.joined(separator: ","))}")
            all.append(contentsOf: try page.list("items"))
            let next = page.text("next_marker") ?? ""
            if next.isEmpty { break }
            guard seenMarkers.insert(next).inserted else { throw CloudJSON.broken }
            marker = next
        }
        return all
    }

    private func postJSON(_ path: String, body: String) async throws -> CloudJSON {
        guard let url = URL(string: "\(Self.base)\(path)") else { throw CloudJSON.broken }
        let req = HTTPRequest(
            method: "POST",
            url: url,
            headers: ["Accept": "application/json", "Content-Type": "application/json"],
            body: Data(body.utf8)
        )
        let reply = try await caller.ask(req, isFollowing: false)
        if !reply.isDone {
            let code = CloudJSON.maybe(reply.body)?.text("code") ?? ""
            switch (reply.status, code) {
            case (401, _), (_, "AccessTokenInvalid"), (_, "AccessTokenExpired"):
                throw Tokens.expired()
            case (429, _), (_, "TooManyRequests"):
                throw caller.rest()
            case (404, _), (_, "NotFound.File"), (_, "NotFound.FileId"):
                throw Trouble(.notFound, "阿里云盘上找不到这个文件夹或文件")
            case (403, _):
                throw Trouble(.noPermission, "阿里云盘没有访问权限")
            default:
                throw Trouble(.badServer, "阿里云盘出错了（\(reply.status)）")
            }
        }
        return try CloudJSON.read(reply.body)
    }
}
