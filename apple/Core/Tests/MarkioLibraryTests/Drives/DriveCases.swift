import Foundation
@testable import MarkioLibrary
import Testing

/// 照 `onedrive.json`、`dropbox.json`、`sharepoint.json` 里写的一来一回，一个请求都不多、不少。
enum DriveCases {
    private static let apis: Set<String> = [
        "https://graph.microsoft.com",
        "https://microsoftgraph.chinacloudapi.cn",
        "https://api.dropboxapi.com",
        "https://content.dropboxapi.com",
    ]

    private static let sure = RemoteTraits(
        guardsWrites: true, guardsRemoval: true, canMove: true, guardsNewMove: true, tellsTag: true
    )

    static func containsSecretToken(_ text: String) -> Bool {
        text.range(of: #"\b[TSR]\d+\b"#, options: .regularExpression) != nil
    }

    /// 照着念台词的对面。令牌只许去它自己那一台，换来的要先存好才许用。
    final class Script: Transport, SecretStore, @unchecked Sendable {
        private let gate = NSLock()
        private var exchanges: [[[String: Any]]] = []
        private var at = 0
        private var due: String?
        var data = Data()
        var stored: Grant.Shape!
        private var rawSecret: String?
        var faults: [String] = []

        func secret(for _: String) throws -> String? { gate.withLock { rawSecret } }

        func set(_ secret: String?, for _: String) throws {
            gate.withLock {
                rawSecret = secret
                if let secret, let grant = Grant(secret: secret) {
                    stored = grant.inside
                }
            }
        }

        private func fail(_ message: String) {
            gate.withLock { faults.append(message) }
        }

        func begin(_ list: [Any]) throws {
            let parsed = try list.map { item -> [[String: Any]] in
                guard let pair = item as? [[String: Any]], pair.count == 2 else {
                    throw Part.Odd(description: "exchanges 格式不对")
                }
                return pair
            }
            gate.withLock {
                exchanges = parsed
                at = 0
            }
        }

        func end() throws {
            let problem: String? = gate.withLock {
                skipLocked(nil)
                guard at == exchanges.count else {
                    return "少问了第 \(at + 1) 条：\(exchanges[at][0])"
                }
                return faults.isEmpty ? nil : faults.joined(separator: "；")
            }
            if let problem { throw Part.Odd(description: problem) }
        }

        private func skipLocked(_ ask: HTTPRequest?) {
            while at < exchanges.count, exchanges[at][0]["optional"] != nil {
                if let ask, (exchanges[at][0]["url"] as? String) == ask.url.absoluteString { break }
                at += 1
            }
        }

        func send(_ request: HTTPRequest) async throws -> HTTPReply {
            let pair: [[String: Any]] = try gate.withLock {
                skipLocked(request)
                guard at < exchanges.count else {
                    let msg = "多问了一次：\(request.method) \(request.url.absoluteString)"
                    faults.append(msg)
                    throw Part.Odd(description: msg)
                }
                defer { at += 1 }
                return exchanges[at]
            }
            let want = Part(all: pair[0])
            try want.known("method url headers body part optional")
            let wantMethod = try want.text("method")
            let wantURL = try want.text("url")
            if request.method != wantMethod || request.url.absoluteString != wantURL {
                let msg = "请求不对：要 \(wantMethod) \(wantURL)，是 \(request.method) \(request.url.absoluteString)"
                fail(msg)
                throw Part.Odd(description: msg)
            }
            try guardSecrets(request)

            let reqHeaders = Dictionary(uniqueKeysWithValues: request.headers.map { ($0.key.lowercased(), $0.value) })
            var expectedHeaders: [String: String?] = [:]
            if want.has("headers"), let rawHeaders = pair[0]["headers"] as? [String: Any] {
                for (k, v) in rawHeaders {
                    expectedHeaders[k.lowercased()] = v is NSNull ? nil : (v as? String)
                }
            }
            if !expectedHeaders.keys.contains("authorization") {
                expectedHeaders["authorization"] = request.url.path(percentEncoded: false).hasSuffix("/token") ? nil : "Bearer T1"
            }
            for (name, wanted) in expectedHeaders {
                let actual = reqHeaders[name]
                if name == "dropbox-api-arg" {
                    guard let actual, let wanted else {
                        fail("缺少头 \(name)")
                        throw Part.Odd(description: "缺少头 \(name)")
                    }
                    if !actual.utf16.allSatisfy({ $0 < 0x7f }) {
                        let msg = "头里只能是 ASCII：\(actual)"
                        fail(msg)
                        throw Part.Odd(description: msg)
                    }
                    try assertSameJSONOrText(wanted, actual)
                } else if actual != wanted {
                    let msg = "头 \(name) 不对：要 \(String(describing: wanted))，是 \(String(describing: actual))"
                    fail(msg)
                    throw Part.Odd(description: msg)
                }
            }
            if want.has("body") {
                let gotBody = String(decoding: request.body ?? Data(), as: UTF8.self)
                try assertSameJSONOrText(try want.text("body"), gotBody)
            }
            if want.has("part") {
                let bounds = try want.list("part")
                guard bounds.count == 2, let start = bounds[0] as? Int, let end = bounds[1] as? Int else {
                    throw Part.Odd(description: "part 格式不对")
                }
                let slice = data.subdata(in: start..<end)
                if (request.body ?? Data()) != slice {
                    let msg = "正文不是 [\(start), \(end)) 那一段"
                    fail(msg)
                    throw Part.Odd(description: msg)
                }
            }

            let say = Part(all: pair[1])
            if say.has("lost") {
                try say.known("lost")
                throw Trouble(.offline, "断了")
            }
            try say.known("status headers body")
            let status = try say.number("status")
            var replyHeaders: [String: String] = [:]
            if say.has("headers") {
                for (k, v) in try say.part("headers").table() {
                    replyHeaders[k.lowercased()] = v
                }
            }
            let answer = say.maybe("body") ?? ""
            let answerData = Data(answer.utf8)
            if request.url.path(percentEncoded: false).hasSuffix("/token"), status == 200 {
                let refreshed = CloudJSON.maybe(answerData)?.text("refresh_token")
                gate.withLock { if let refreshed { due = refreshed } }
            }
            return HTTPReply(status: status, headers: replyHeaders, body: answerData)
        }

        private func guardSecrets(_ request: HTTPRequest) throws {
            let auth = request.headers.first { $0.key.lowercased() == "authorization" }?.value ?? ""
            var comps = URLComponents(url: request.url, resolvingAgainstBaseURL: true)
            comps?.path = ""
            comps?.query = nil
            comps?.fragment = nil
            let authority = comps?.url?.absoluteString ?? ""
            let (currentStored, currentDue) = gate.withLock { (stored!, due) }

            if auth.hasPrefix("Bearer T"), !DriveCases.apis.contains(authority) {
                let msg = "接口的令牌送到了 \(authority)"
                fail(msg)
                throw Part.Odd(description: msg)
            }
            if auth.hasPrefix("Bearer S"), authority != "https://\(currentStored.site?.host ?? "")" {
                let msg = "SharePoint 令牌送到了 \(authority)，该是 https://\(currentStored.site?.host ?? "")"
                fail(msg)
                throw Part.Odd(description: msg)
            }
            if let query = request.url.query(percentEncoded: true), DriveCases.containsSecretToken(query) {
                let msg = "地址查询串里带了令牌：\(query)"
                fail(msg)
                throw Part.Odd(description: msg)
            }
            if !auth.isEmpty, let currentDue, currentStored.refresh != currentDue {
                let msg = "新的续期令牌 \(currentDue) 还没存进钥匙串（现在是 \(currentStored.refresh ?? "nil")）就发请求了"
                fail(msg)
                throw Part.Odd(description: msg)
            }
        }
    }

    private static func assertSameJSONOrText(_ want: String, _ got: String) throws {
        if let wantObj = try? JSONSerialization.jsonObject(with: Data(want.utf8), options: .fragmentsAllowed) as? NSObject,
           !want.trimmingCharacters(in: .whitespaces).isEmpty,
           "{[\"".contains(want.trimmingCharacters(in: .whitespaces).first!) {
            guard let gotObj = try? JSONSerialization.jsonObject(with: Data(got.utf8), options: .fragmentsAllowed) as? NSObject,
                  wantObj == gotObj
            else {
                throw Part.Odd(description: "JSON 不一样：要 \(want)，是 \(got)")
            }
            return
        }
        guard want == got else {
            throw Part.Odd(description: "正文不一样：要 \(want)，是 \(got)")
        }
    }

    static func run(_ file: Part, isOne: Bool) throws {
        try file.known("about cases")
        let cases = try file.each(
            "cases",
            "name known china now do exchanges out refused error gone wait say stored then"
        )
        var wrong: [String] = []
        for one in cases {
            let done = DispatchSemaphore(value: 0)
            let failure = Box<String?>(nil)
            Task {
                do {
                    try await play(one, isOne: isOne)
                } catch {
                    failure.change { $0 = "\((try? one.text("name")) ?? "?")：\(error)" }
                }
                done.signal()
            }
            done.wait()
            if let err = failure.value { wrong.append(err) }
        }
        #expect(wrong.isEmpty, "\(wrong.joined(separator: "\n\n"))")
    }

    private static func play(_ one: Part, isOne: Bool) async throws {
        let scratch = Scratch()
        let ledger = try Ledger(scratch.file("同步.sqlite"))
        defer { ledger.close() }
        let isChina = one.has("china")
        let known: Part? = one.has("known") ? try {
            let k = try one.part("known")
            try k.known("files folders site")
            return k
        }() : nil

        let script = Script()
        let serviceID = isChina ? Services.china.id : (isOne ? "onedrive" : "dropbox")
        let initialSite = try known.flatMap { $0.has("site") ? try siteOf($0.part("site")) : nil }
        let secret = Grant(.init(service: serviceID, app: "APP", access: "T1", refresh: "R1", site: initialSite)).secret
        script.stored = Grant(secret: secret)!.inside
        let nowSeconds = one.has("now") ? try one.number("now") : 1_800_000_000
        let signIn = SignIn(transport: script, now: { Date(timeIntervalSince1970: Double(nowSeconds)) })
        let key = Key(secret, signIn)
        try key.keep(in: script, "place", saved: nil)

        let origin: Place.Origin = isOne
            ? .onedrive(.init(id: "F", path: "笔记", isChina: isChina))
            : .dropbox(.init(path: "/笔记"))
        let remote = try origin.remote(secret: secret, transport: script, key: key)!
        let clockSeconds = Box<Double>(1)
        pace(remote) { clockSeconds.value }

        try recall(ledger, known: known, work: try one.part("do"), isOne: isOne)
        try remote.use(ledger, isWriting: true)

        try await step(one, remote: remote, ledger: ledger, script: script, isOne: isOne)
        if one.has("then") {
            for next in try one.each("then", "after do exchanges out refused error gone wait say stored") {
                let delta = try next.real("after")
                clockSeconds.change { $0 += delta }
                try await step(next, remote: remote, ledger: ledger, script: script, isOne: isOne)
            }
        }
    }

    static func pace(_ remote: any Remote, clock: @escaping @Sendable () -> Double) {
        if let one = remote as? OneDrive {
            one.caller.breather = Breather("OneDrive", clock: clock)
        } else if let box = remote as? Dropbox {
            box.caller.breather = Breather("Dropbox", clock: clock)
        }
    }

    private enum Outcome {
        case done
        case text(String)
        case listened(Bool, TimeInterval)
        case version(RemoteVersion)
        case listing(RemoteListing)
        case refused
        case failed(Trouble, isRefused: Bool)
    }

    private static func step(_ step: Part, remote: any Remote, ledger: Ledger, script: Script, isOne: Bool) async throws {
        let work = try step.part("do")
        try work.known("list listen create replace remove move read in to text over size seed slice most")
        let seed = work.has("seed") ? try work.number("seed") : 0
        if work.has("size") {
            let size = try work.number("size")
            script.data = Data((0..<size).map { UInt8((seed + $0) % 251) })
        } else {
            script.data = Data((work.maybe("text") ?? "").utf8)
        }
        if work.has("slice") {
            let slice = try work.number("slice")
            if let one = remote as? OneDrive {
                one.piece = slice
            } else if let box = remote as? Dropbox {
                box.pieces = (slice, slice)
            }
        }
        if work.has("most"), let one = remote as? OneDrive {
            one.mostAsked = try work.number("most")
        }
        try script.begin(try step.list("exchanges"))

        let got: Outcome
        do {
            got = try await perform(remote, work: work, data: script.data, isOne: isOne)
        } catch let refused as Refused {
            switch refused {
            case .changed:
                got = .refused
            case let .no(trouble):
                if containsSecretToken("\(trouble)") { throw Part.Odd(description: "错误里泄露了令牌：\(trouble)") }
                got = .failed(trouble, isRefused: true)
            }
        } catch let trouble as Trouble {
            if containsSecretToken("\(trouble)") { throw Part.Odd(description: "错误里泄露了令牌：\(trouble)") }
            got = .failed(trouble, isRefused: false)
        }
        try script.end()

        if step.has("error") {
            let wantKind = try step.text("error")
            guard case let .failed(trouble, isRefused) = got else {
                throw Part.Odd(description: "该报 \(wantKind)，结果是 \(got)")
            }
            let wantWait = step.has("wait") ? try step.real("wait") : nil
            guard kind(of: trouble) == wantKind, trouble.wait == wantWait else {
                throw Part.Odd(description: "错误不对：要 (\(wantKind), \(String(describing: wantWait)))，是 (\(kind(of: trouble)), \(String(describing: trouble.wait))) — \(trouble.message)")
            }
            if step.has("gone"), isRefused {
                throw Part.Odd(description: "原来那一份已经没了，不能说成对面什么都没动（Refused）")
            }
            if step.has("say") {
                let wantSay = try step.text("say")
                guard trouble.message == wantSay else {
                    throw Part.Odd(description: "提示语不对：要 \(wantSay)，是 \(trouble.message)")
                }
            }
        } else if step.has("refused") {
            guard case .refused = got else {
                throw Part.Odd(description: "该是 refused，结果是 \(got)")
            }
        } else {
            try compare(step: step, got: got, work: work, remote: remote, ledger: ledger, isOne: isOne)
        }

        if step.has("stored") {
            let wantStored = try step.part("stored")
            try wantStored.known("access refresh site")
            let wantSite = wantStored.has("site") ? try siteOf(wantStored.part("site")) : nil
            let actual = script.stored!
            guard actual.access == (try wantStored.text("access")),
                  actual.refresh == (try wantStored.text("refresh")),
                  actual.site == wantSite
            else {
                throw Part.Odd(description: "存着的凭据不对：\(actual)")
            }
        }
    }

    private static func perform(_ remote: any Remote, work: Part, data: Data, isOne: Bool) async throws -> Outcome {
        let over: RemoteVersion? = work.has("over")
            ? RemoteVersion(tag: tagOf(try work.part("over"), isOne: isOne), isSettled: true)
            : nil
        if work.has("in") {
            guard try work.text("in") == "F" else { throw Part.Odd(description: "in 不是 F") }
        }
        if work.all.keys.contains("list") { return .listing(try await remote.list()) }
        if work.all.keys.contains("listen") {
            let (changed, pause) = try await (remote as! any Listening).listen()
            return .listened(changed, pause)
        }
        if work.has("create") {
            return .version(try await remote.write(data, to: try work.text("create"), over: nil, sure))
        }
        if work.has("replace") {
            return .version(try await remote.write(data, to: try work.text("replace"), over: over, sure))
        }
        if work.has("move") {
            return .version(try await remote.move(try work.text("move"), to: try work.text("to"), over!, sure))
        }
        if work.has("read") {
            let (bytes, _) = try await remote.read(try work.text("read"), listed: over)
            return .text(String(decoding: bytes, as: UTF8.self))
        }
        try await remote.remove(try work.text("remove"), over!, sure)
        return .done
    }

    private static func siteOf(_ part: Part) throws -> Grant.Site {
        try part.known("host access until")
        return Grant.Site(
            host: try part.text("host"),
            access: try part.text("access"),
            until: part.has("until") ? try part.number("until") : nil
        )
    }

    private static func kind(of trouble: Trouble) -> String {
        switch trouble.code {
        case .badServer: "badServer"
        case .notFound: "notFound"
        case .busy: "slow"
        case .badCredentials: "badCredentials"
        case .full: "full"
        case .noPermission: "noPermission"
        case .invalidName: "badName"
        case .tooLarge: "tooLarge"
        case .other: "moved"
        default: trouble.code.rawValue
        }
    }

    private static func tagOf(_ part: Part, isOne: Bool) -> String? {
        isOne ? (part.maybe("cTag") ?? part.maybe("eTag")) : part.maybe("rev")
    }

    private static func atlas(of remote: any Remote) -> Atlas {
        if let one = remote as? OneDrive { return one.currentAtlas }
        return (remote as! Dropbox).atlas
    }

    private static func compare(step: Part, got: Outcome, work: Part, remote: any Remote, ledger: Ledger, isOne: Bool) throws {
        switch got {
        case .done:
            guard try step.flag("out") else { throw Part.Odd(description: "out 不是 true") }
        case let .text(text):
            let out = try step.part("out")
            try out.known("text")
            guard try out.text("text") == text else { throw Part.Odd(description: "读到的字不对：\(text)") }
        case let .listened(changed, pause):
            let out = try step.part("out")
            try out.known("changes backoff")
            guard try out.flag("changes") == changed, try out.real("backoff") == pause else {
                throw Part.Odd(description: "listen 结果不对：(\(changed), \(pause))")
            }
        case let .version(version):
            let want = try step.part("out")
            try want.known("id eTag cTag rev hash name")
            let targetPath = work.maybe("to") ?? work.maybe("create") ?? work.maybe("replace") ?? ""
            let name = want.maybe("name") ?? Paths.name(targetPath)
            let matches = atlas(of: remote).things.values.filter { $0.name == name }
            guard matches.count == 1, let thing = matches.first else {
                throw Part.Odd(description: "atlas 里叫 \(name) 的有 \(matches.count) 个")
            }
            guard version.tag == tagOf(want, isOne: isOne),
                  thing.hash == want.maybe("hash"),
                  thing.id == (want.maybe("id") ?? thing.id)
            else {
                throw Part.Odd(description: "写完版本不对：version=\(version), thing=\(thing)")
            }
            if want.all.keys.contains("eTag"), thing.eTag != want.maybe("eTag") {
                throw Part.Odd(description: "eTag 不对：要 \(String(describing: want.maybe("eTag")))，是 \(String(describing: thing.eTag))")
            }
        case let .listing(listing):
            try compareListing(try step.part("out"), got: listing, atlas: atlas(of: remote), ledger: ledger, isOne: isOne)
        case .refused, .failed:
            throw Part.Odd(description: "不该失败：\(got)")
        }
    }

    private static func compareListing(_ want: Part, got: RemoteListing, atlas: Atlas, ledger: Ledger, isOne: Bool) throws {
        try want.known("files unclear cursor folders")
        guard got.isWhole else { throw Part.Odd(description: "isWhole 不是 true") }
        let rawFiles = try want.part("files").all
        let wantPaths = rawFiles.keys.sorted()
        let gotPaths = got.files.map(\.path).sorted()
        guard wantPaths == gotPaths else {
            throw Part.Odd(description: "文件列表不对：要 \(wantPaths)，是 \(gotPaths)")
        }
        for file in got.files {
            guard let dict = rawFiles[file.path] as? [String: Any] else { throw Part.Odd(description: file.path) }
            let about = Part(all: dict)
            try about.known("id eTag cTag rev hash")
            guard let thing = atlas.find(file.path) else { throw Part.Odd(description: "atlas 找不到 \(file.path)") }
            guard file.version.tag == tagOf(about, isOne: isOne), thing.hash == about.maybe("hash") else {
                throw Part.Odd(description: "\(file.path) 版本或散列不对")
            }
            if isOne, thing.id != about.maybe("id") {
                throw Part.Odd(description: "\(file.path) id 不对")
            }
            if about.all.keys.contains("eTag"), thing.eTag != about.maybe("eTag") {
                throw Part.Odd(description: "\(file.path) eTag 不对")
            }
        }
        let wantUnclear = want.has("unclear") ? try want.texts("unclear").sorted() : []
        let gotUnclear = got.unseen.keys.sorted()
        guard wantUnclear == gotUnclear else {
            throw Part.Odd(description: "unseen 不对：要 \(wantUnclear)，是 \(gotUnclear)")
        }
        let savedCursor = try ledger.fact(Ledger.markerFact)
        guard savedCursor == (try want.text("cursor")) else {
            throw Part.Odd(description: "cursor 不对：\(String(describing: savedCursor))")
        }
        if want.has("folders") {
            let rawFolders = try want.part("folders").all
            var wantList: [String] = []
            for (id, val) in rawFolders {
                guard let pair = val as? [Any], pair.count == 2, let path = pair[0] as? String else {
                    throw Part.Odd(description: "folders 格式不对")
                }
                let up = pair[1] as? String ?? "nil"
                wantList.append("\(id)|\(path)|\(up)")
            }
            let pathByID = Dictionary(uniqueKeysWithValues: atlas.all.map { ($0.thing.id, $0.path) })
            let gotList = atlas.things.values.filter(\.isFolder).map { thing in
                "\(thing.id)|\(pathByID[thing.id] ?? "")|\(thing.up ?? "nil")"
            }
            guard wantList.sorted() == gotList.sorted() else {
                throw Part.Odd(description: "folders 不对：要 \(wantList.sorted())，是 \(gotList.sorted())")
            }
        }
    }

    private static func recall(_ ledger: Ledger, known: Part?, work: Part, isOne: Bool) throws {
        let marker = work.maybe("list") ?? work.maybe("listen") ?? (work.all.keys.contains("list") ? nil : "上次的")
        guard let marker else { return }
        var things: [String: Thing] = [:]
        if isOne { things["F"] = Thing(id: "F", up: nil, name: "笔记", kind: .folder) }

        var folders: [String: (path: String, up: String?)] = [:]
        if let known, known.has("folders") {
            for (id, val) in try known.part("folders").all {
                guard let pair = val as? [Any], pair.count == 2, let path = pair[0] as? String else {
                    throw Part.Odd(description: "known.folders 格式不对")
                }
                let up = pair[1] as? String
                folders[id] = (path, up)
                if let up {
                    things[id] = Thing(id: id, up: up, name: Paths.name(path), kind: .folder)
                }
            }
        }

        var files: [String: [String: Any]] = [:]
        if let known, known.has("files") {
            for (k, v) in try known.part("files").all {
                guard let dict = v as? [String: Any] else { throw Part.Odd(description: k) }
                files[k] = dict
            }
        }
        if work.has("over") {
            let path = work.maybe("replace") ?? work.maybe("remove") ?? work.maybe("move") ?? work.maybe("read") ?? ""
            files[path] = try work.part("over").all
        }

        func ensureDropboxFolder(_ path: String) -> String {
            let lower = path.lowercased()
            if !path.isEmpty, things[lower] == nil {
                let parent = ensureDropboxFolder(Paths.folder(path))
                things[lower] = Thing(id: lower, up: parent, name: Paths.name(path), kind: .folder)
            }
            return lower
        }

        for (path, rawAbout) in files {
            let about = Part(all: rawAbout)
            try about.known("id eTag cTag rev hash size")
            let parentPath = Paths.folder(path)
            let up: String = if !isOne {
                ensureDropboxFolder(parentPath)
            } else {
                folders.first { $0.value.path == parentPath }?.key ?? "F"
            }
            let id = isOne ? try about.text("id") : path.lowercased()
            things[id] = Thing(
                id: id,
                up: up,
                name: Paths.name(path),
                kind: .file,
                eTag: about.maybe("eTag"),
                cTag: about.maybe(isOne ? "cTag" : "rev"),
                hash: about.maybe("hash"),
                size: about.has("size") ? try about.number("size") : -1
            )
        }
        try ledger.setThings(Array(things.values), gone: [], marker: marker)
    }

    // MARK: pause.json & names.json

    private struct Always: Transport {
        let reply: HTTPReply
        func send(_: HTTPRequest) async throws -> HTTPReply { reply }
    }

    static func pause(_ file: Part) throws {
        try file.known("about replies series")
        for one in try file.each("replies", "name status headers body wait") {
            let name = try one.text("name")
            let status = try one.number("status")
            var headers: [String: String] = [:]
            if one.has("headers") {
                for (k, v) in try one.part("headers").table() { headers[k.lowercased()] = v }
            }
            let reply = HTTPReply(status: status, headers: headers, body: Data((try one.text("body")).utf8))
            let wantWait = try one.real("wait")
            for isOne in [true, false] {
                let origin: Place.Origin = isOne ? .onedrive(.init(id: "F")) : .dropbox(.init(path: "/笔记"))
                let secret = Grant(.init(service: isOne ? "onedrive" : "dropbox", app: "APP", access: "T1")).secret
                let remote = try origin.remote(secret: secret, transport: Always(reply: reply))!
                pace(remote) { 1 }
                let done = DispatchSemaphore(value: 0)
                let caught = Box<Trouble?>(nil)
                Task {
                    do { _ = try await remote.list() } catch let t as Trouble { caught.change { $0 = t } } catch {}
                    done.signal()
                }
                done.wait()
                #expect(caught.value?.code == .busy && caught.value?.wait == wantWait, "\(name) isOne=\(isOne): \(String(describing: caught.value))")
            }
        }
        for one in try file.each("series", "name refused") {
            let name = try one.text("name")
            let now = Box<Double>(0)
            let breather = Breather("OneDrive", clock: { now.value })
            for refused in try one.each("refused", "at told wait") {
                let at = try refused.real("at")
                now.change { $0 = 1 + at }
                let told: TimeInterval? = refused.has("told") ? try refused.real("told") : nil
                let trouble = breather.take(told)
                #expect(trouble.wait == (try refused.real("wait")), "\(name) at=\(at): \(String(describing: trouble.wait))")
                #expect(throws: Trouble.self) { try breather.check() }
            }
        }
    }

    static func names(_ file: Part) throws {
        try file.known("about onedrive dropbox")
        for isOne in [true, false] {
            for one in try file.each(isOne ? "onedrive" : "dropbox", "path above ok why") {
                let path = try one.text("path")
                let origin: Place.Origin = isOne
                    ? .onedrive(.init(id: "F", path: one.maybe("above") ?? ""))
                    : .dropbox(.init(path: "/笔记"))
                let remote = try origin.remote(secret: "", transport: Always(reply: HTTPReply(status: 500, headers: [:])))!
                let why = remote.objection(path, 6)
                let ok = try one.flag("ok")
                #expect((why == nil) == ok && (why == nil || why?.code == .invalidName), "\(path): \(String(describing: why))")
            }
        }
    }
}
