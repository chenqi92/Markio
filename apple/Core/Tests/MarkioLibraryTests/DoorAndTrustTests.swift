import Foundation
import Testing
@testable import MarkioLibrary
#if canImport(Network) && canImport(Security)
import Network
import Security
#endif

@Suite("地址补全、文件夹挑取、换地址对比与自签证书")
struct DoorAndTrustTests {
    @Test func WebDAV常见种类地址补全与识别() throws {
        let cases: [(id: String, host: String, user: String, want: String)] = [
            ("synology", "nas.example.com", "", "https://nas.example.com:5006/"),
            ("synology", "192.168.1.2:5001", "", "https://192.168.1.2:5006/"),
            ("synology", "http://192.168.1.2:5000", "", "http://192.168.1.2:5005/"),
            ("synology", "http://192.168.1.2", "", "http://192.168.1.2:5005/"),
            ("synology", "[fd00::2]", "", "https://[fd00::2]:5006/"),
            ("jianguoyun", "随便", "", "https://dav.jianguoyun.com/dav/"),
            ("nextcloud", "cloud.example.com", "chen@a", "https://cloud.example.com/remote.php/dav/files/chen%40a/"),
            ("nextcloud", "https://example.com/nextcloud/index.php/apps/files", "chen", "https://example.com/nextcloud/remote.php/dav/files/chen/"),
            ("markio", "docs.example.com", "", "https://docs.example.com/dav/"),
            ("markio", "https://docs.example.com/desk", "", "https://docs.example.com/dav/"),
            ("other", "nas.example.com/dav", "", "https://nas.example.com/dav/"),
        ]
        for c in cases {
            let kind = try #require(DavKind.all.first { $0.id == c.id })
            let got = try kind.address(" \(c.host) ", user: c.user)
            #expect(got == c.want)
            if kind.fixed == nil {
                #expect(try kind.address(got, user: c.user) == c.want)
            }
        }
        let dsm = DavKind.all.first { $0.id == "synology" }!
        #expect(throws: Trouble.self) { try dsm.address("mynas") }
        #expect(throws: Trouble.self) { try dsm.address("https://mynas.quickconnect.to") }
    }

    @Test func Git仓库地址识别() {
        let gh = GitHost.of("git@github.com:chen/notes.git")
        #expect(gh?.id == "github" && gh?.name == "GitHub" && gh?.needsUser == false)
        let gitee = GitHost.of("gitee.com/chen/notes")
        #expect(gitee?.id == "gitee" && gitee?.needsUser == true)
        let own = GitHost.of("https://git.example.com:3000/chen/notes.git")
        #expect(own?.id == "own" && own?.name == "git.example.com" && own?.tokenPage == nil)
        #expect(GitHost.of("随便写写") == nil)
    }

    #if os(macOS) || os(Linux)
    @Test(arguments: [0, 1, 2])
    func WebDAV与S3与Git挑文件夹并新建(_ kind: Int) async throws {
        if kind == 2, !FakeHost.isHere { return }
        let server: any FakeServer = switch kind {
        case 0: FakeDAV()
        case 1: FakeS3()
        default: FakeGit()
        }
        let two = Rig(server)
        try two.put(["工作/会议.md": "一\n", "工作/旧/存.md": "二\n", "茶/一.md": "三\n"])
        _ = try await two.sync()
        _ = try await two.sync()

        let top: Place.Origin = switch kind {
        case 0: .webdav(address: FakeDAV.address, user: "小陈")
        case 1: .s3(endpoint: FakeS3.endpoint, region: "cn-north-1", bucket: FakeS3.bucket, prefix: "笔记/a+b &", keyID: "AKIDEXAMPLE")
        default: .git(Place.Git((server as! FakeGit).address, user: "chen"))
        }
        let secret = kind == 0 ? "密码" : (kind == 1 ? "钥匙" : FakeGit.token)
        let home = Scratch(), files = Scratch()
        let lib = try Library(home: home.url, files: files.url, device: "书房", secrets: Secrets(), transport: server)

        let topFolders = try await lib.folders(in: top, secret: secret)
        #expect(topFolders.map(\.name) == ["工作", "茶"])
        let work = try #require(topFolders.first { $0.name == "工作" })
        #expect(try await lib.folders(in: work.origin, secret: secret).map(\.name) == ["旧"])

        let made = try await lib.makeFolder(" 新夹 ", in: work.origin, secret: secret)
        #expect(made.name == "新夹")
        let dupErr = await trouble { _ = try await lib.makeFolder("旧", in: work.origin, secret: secret) }
        #expect(dupErr?.code == .exists)
    }
    #endif

    @Test func 换了地址还是同一处接着算不丢改动() async throws {
        let server = FakeDAV()
        for at in 0..<10 { server.put(words(at * 10..<at * 10 + 5), "\(at).md") }
        let home = Scratch(), files = Scratch()
        let lib = try Library(home: home.url, files: files.url, device: "书房", secrets: Secrets(), transport: server)
        let addr1 = URL(string: "https://192.168.1.2/dav/笔记/")!
        let addr2 = URL(string: "https://nas.example.net/dav/笔记/")!
        let place = try await lib.addRemote(name: "家里", origin: .webdav(address: addr1, user: "小陈"), secret: "密码").id
        try await lib.refresh(place)

        let card3 = try #require(try await lib.docs().first { $0.path == "3.md" })
        let opened = try await lib.open(card3.id)
        _ = try await lib.save(card3.id, text: opened.text + "本地未同步\n", from: opened.version)

        let like = try await lib.compare(place, with: .webdav(address: addr2, user: "小陈"), secret: nil)
        #expect(like == Likeness(isSame: true, found: 10, known: 10, equal: 10))
        #expect(!like.isDoubtful)

        try await lib.reconnect(place, origin: .webdav(address: addr2, user: "小陈"), secret: nil)
        try await lib.refresh(place)
        #expect(server.all["3.md"]?.contains("本地未同步") == true)
        #expect(try await lib.docs().count == 10)
        #expect(await lib.binned().isEmpty)
    }

    #if canImport(Network) && canImport(Security) && os(macOS)
    /// 用 `/usr/bin/openssl` 现造测试证书，配合 `NWListener` 在本机起真实 TLS 握手服务器。
    private struct GeneratedPaper {
        var cert: SecCertificate
        var identity: SecIdentity
        var der: Data
        var fingerprint: String
        private let scratch: Scratch
        private let keychainURL: URL

        func cleanup() {
            try? FileManager.default.removeItem(at: keychainURL)
        }

        static func makeSelfSigned(keyFile: URL? = nil, name: String = "127.0.0.1", days: Int = 300, expired: Bool = false) throws -> (paper: GeneratedPaper, keyURL: URL) {
            let scratch = Scratch()
            let dir = scratch.url
            let key = keyFile ?? dir.appending(path: "key.pem")
            if keyFile == nil {
                try runOpenSSL(["ecparam", "-name", "prime256v1", "-genkey", "-noout", "-out", key.path])
            }
            let certPEM = dir.appending(path: "cert.pem")
            let cnf = dir.appending(path: "openssl.cnf")
            let isIP = name.split(separator: ".").count == 4 && name.allSatisfy { $0.isNumber || $0 == "." }
            let san = isIP ? "IP:\(name)" : "DNS:\(name)"
            try Data("""
            [req]
            distinguished_name = dn
            x509_extensions = v3_req
            prompt = no
            [dn]
            CN = \(name)
            [v3_req]
            subjectAltName = \(san)
            """.utf8).write(to: cnf)

            if expired {
                let csr = dir.appending(path: "req.csr")
                try runOpenSSL(["req", "-new", "-key", key.path, "-out", csr.path, "-config", cnf.path])
                // notBefore 2020, notAfter 2021
                try runOpenSSL(["x509", "-req", "-in", csr.path, "-signkey", key.path, "-out", certPEM.path, "-extfile", cnf.path, "-extensions", "v3_req", "-days", "1"])
                // 用 faketime 不依赖外部工具：改用 openssl ca 或直接用 ASN.1 改年份为 2021
                var der = try pemToDER(certPEM)
                der = backdateDERToExpired(der, keyPath: key.path, dir: dir) ?? der
                let pemAgain = "-----BEGIN CERTIFICATE-----\n\(der.base64EncodedString(options: [.lineLength64Characters]))\n-----END CERTIFICATE-----\n"
                try Data(pemAgain.utf8).write(to: certPEM)
            } else {
                try runOpenSSL(["req", "-new", "-x509", "-key", key.path, "-out", certPEM.path, "-days", "\(days)", "-config", cnf.path, "-extensions", "v3_req"])
            }
            let p12 = dir.appending(path: "id.p12")
            let pass = "markio-test"
            try runOpenSSL(["pkcs12", "-export", "-inkey", key.path, "-in", certPEM.path, "-out", p12.path, "-passout", "pass:\(pass)"])
            let der = try pemToDER(certPEM)
            let (identity, secCert, kcURL) = try loadIdentity(p12: p12, password: pass, dir: dir)
            let fp = Digest.sha256(der).map { String(format: "%02X", $0) }.joined(separator: ":")
            return (GeneratedPaper(cert: secCert, identity: identity, der: der, fingerprint: fp, scratch: scratch, keychainURL: kcURL), key)
        }

        private static func backdateDERToExpired(_ der: Data, keyPath: String, dir: URL) -> Data? {
            // 使用 openssl ca 指定 -startdate / -enddate 签发真实过期自签证书
            let caDir = dir.appending(path: "demoCA")
            try? FileManager.default.createDirectory(at: caDir.appending(path: "newcerts"), withIntermediateDirectories: true)
            try? Data().write(to: caDir.appending(path: "index.txt"))
            try? Data("01\n".utf8).write(to: caDir.appending(path: "serial"))
            let caCnf = dir.appending(path: "ca.cnf")
            let csr = dir.appending(path: "exp.csr")
            let selfCert = dir.appending(path: "cert.pem")
            let outCert = dir.appending(path: "exp.pem")
            let cfg = """
            [ca]
            default_ca = CA_default
            [CA_default]
            dir = \(caDir.path)
            new_certs_dir = $dir/newcerts
            database = $dir/index.txt
            serial = $dir/serial
            default_md = sha256
            policy = policy_any
            x509_extensions = v3_req
            [policy_any]
            commonName = supplied
            [req]
            distinguished_name = dn
            prompt = no
            [dn]
            CN = 127.0.0.1
            [v3_req]
            subjectAltName = IP:127.0.0.1
            """
            try? Data(cfg.utf8).write(to: caCnf)
            try? runOpenSSL(["req", "-new", "-key", keyPath, "-out", csr.path, "-config", caCnf.path])
            try? runOpenSSL([
                "ca", "-batch", "-selfsign", "-config", caCnf.path,
                "-keyfile", keyPath, "-cert", selfCert.path,
                "-startdate", "20210101000000Z", "-enddate", "20210102000000Z",
                "-in", csr.path, "-out", outCert.path,
            ])
            return try? pemToDER(outCert)
        }

        private static func pemToDER(_ pemURL: URL) throws -> Data {
            let derURL = pemURL.deletingLastPathComponent().appending(path: UUID().uuidString + ".der")
            try runOpenSSL(["x509", "-in", pemURL.path, "-outform", "DER", "-out", derURL.path])
            return try Data(contentsOf: derURL)
        }

        private static func loadIdentity(p12: URL, password: String, dir: URL) throws -> (SecIdentity, SecCertificate, URL) {
            let kcURL = dir.appending(path: "temp-\(UUID().uuidString).keychain-db")
            var kc: SecKeychain?
            let kcStatus = SecKeychainCreate(kcURL.path, UInt32(password.utf8.count), password, false, nil, &kc)
            var options: [String: Any] = [kSecImportExportPassphrase as String: password]
            if kcStatus == errSecSuccess, let kc {
                options[kSecImportExportKeychain as String] = kc
            }
            var items: CFArray?
            let status = SecPKCS12Import(try Data(contentsOf: p12) as CFData, options as CFDictionary, &items)
            guard status == errSecSuccess,
                  let array = items as? [[String: Any]],
                  let first = array.first,
                  let rawID = first[kSecImportItemIdentity as String]
            else {
                throw Trouble(.other, "SecPKCS12Import failed: \(status)")
            }
            let identity = rawID as! SecIdentity
            var cert: SecCertificate?
            SecIdentityCopyCertificate(identity, &cert)
            return (identity, cert!, kcURL)
        }

        private static func runOpenSSL(_ args: [String]) throws {
            let p = Process()
            p.executableURL = URL(filePath: "/usr/bin/openssl")
            p.arguments = args
            let errPipe = Pipe()
            p.standardOutput = Pipe()
            p.standardError = errPipe
            try p.run()
            p.waitUntilExit()
            guard p.terminationStatus == 0 else {
                let err = String(decoding: errPipe.fileHandleForReading.readDataToEndOfFile(), as: UTF8.self)
                throw Trouble(.other, "openssl \(args.joined(separator: " ")): \(err)")
            }
        }
    }

    /// 本机真实 HTTPS 服务器：握手没过之前收不到任何 HTTP 报文。
    private final class CliffServer: @unchecked Sendable {
        private let lock = NSLock()
        private var listener: NWListener?
        private let queue = DispatchQueue(label: "markio.test.cliff")
        private let backend: any Transport
        private(set) var port: Int = 0
        private var currentPaper: GeneratedPaper
        private var heardRequests: [String] = []
        private var knockCount = 0

        var heard: [String] { lock.withLock { heardRequests } }
        var knocks: Int { lock.withLock { knockCount } }

        init(paper: GeneratedPaper, backend: any Transport) async throws {
            self.currentPaper = paper
            self.backend = backend
            try await startListener(paper: paper, onPort: .any)
        }

        func switchPaper(_ paper: GeneratedPaper) async throws {
            let targetPort = NWEndpoint.Port(rawValue: UInt16(port))!
            listener?.cancel()
            listener = nil
            try await Task.sleep(for: .milliseconds(30))
            lock.withLock { currentPaper = paper }
            try await startListener(paper: paper, onPort: targetPort)
        }

        private func startListener(paper: GeneratedPaper, onPort: NWEndpoint.Port) async throws {
            let tls = NWProtocolTLS.Options()
            if let secIdentity = sec_identity_create(paper.identity) {
                sec_protocol_options_set_local_identity(tls.securityProtocolOptions, secIdentity)
            }
            let params = NWParameters(tls: tls)
            params.allowLocalEndpointReuse = true
            let l = try NWListener(using: params, on: onPort)
            let ready = Box(false)
            try await withCheckedThrowingContinuation { (cont: CheckedContinuation<Void, any Error>) in
                l.stateUpdateHandler = { state in
                    switch state {
                    case .ready:
                        if ready.change({ let old = $0; $0 = true; return !old }) {
                            cont.resume()
                        }
                    case let .failed(err):
                        if ready.change({ let old = $0; $0 = true; return !old }) {
                            cont.resume(throwing: err)
                        }
                    default: break
                    }
                }
                l.newConnectionHandler = { [weak self] conn in
                    self?.handle(conn)
                }
                l.start(queue: queue)
            }
            self.listener = l
            self.port = Int(l.port!.rawValue)
        }

        func close() {
            listener?.cancel()
            listener = nil
        }

        private func handle(_ conn: NWConnection) {
            lock.withLock { knockCount += 1 }
            conn.start(queue: queue)
            Task {
                await serve(conn)
                conn.cancel()
            }
        }

        private func serve(_ conn: NWConnection) async {
            var buffer = Data()
            let sep = Data("\r\n\r\n".utf8)
            var headerEnd: Int?
            while headerEnd == nil {
                guard let chunk = await receive(conn), !chunk.isEmpty else { return }
                buffer.append(chunk)
                if let range = buffer.range(of: sep) { headerEnd = range.lowerBound }
            }
            let end = headerEnd!
            let headText = String(decoding: buffer[..<end], as: UTF8.self)
            let lines = headText.components(separatedBy: "\r\n")
            guard let firstLine = lines.first else { return }
            let parts = firstLine.split(separator: " ")
            guard parts.count >= 2 else { return }
            let method = String(parts[0]), target = String(parts[1])
            var headers = [String: String]()
            var contentLen = 0
            for line in lines.dropFirst() {
                guard let colon = line.firstIndex(of: ":") else { continue }
                let k = String(line[..<colon]).trimmingCharacters(in: .whitespaces)
                let v = String(line[line.index(after: colon)...]).trimmingCharacters(in: .whitespaces)
                headers[k] = v
                if k.caseInsensitiveCompare("Content-Length") == .orderedSame { contentLen = Int(v) ?? 0 }
            }
            while buffer.count < end + 4 + contentLen {
                guard let chunk = await receive(conn), !chunk.isEmpty else { return }
                buffer.append(chunk)
            }
            let rawText = String(decoding: buffer, as: UTF8.self)
            lock.withLock { heardRequests.append(rawText) }
            let body = contentLen > 0 ? Data(buffer[(end + 4)..<(end + 4 + contentLen)]) : nil
            guard let url = URL(string: "https://127.0.0.1:\(port)\(target)") else { return }
            let req = HTTPRequest(method: method, url: url, headers: headers, body: body)
            guard let reply = try? await backend.send(req) else { return }
            var respHead = "HTTP/1.1 \(reply.status) OK\r\n"
            var respHeaders = reply.headers
            if reply.status != 204 { respHeaders["content-length"] = "\(reply.body.count)" }
            respHeaders["connection"] = "close"
            for (k, v) in respHeaders { respHead += "\(k): \(v)\r\n" }
            respHead += "\r\n"
            var out = Data(respHead.utf8)
            if method != "HEAD" { out.append(reply.body) }
            await sendData(conn, out)
        }

        private func receive(_ conn: NWConnection) async -> Data? {
            await withCheckedContinuation { cont in
                conn.receive(minimumIncompleteLength: 1, maximumLength: 65_536) { data, _, _, err in
                    if err != nil { cont.resume(returning: nil) } else { cont.resume(returning: data) }
                }
            }
        }

        private func sendData(_ conn: NWConnection, _ data: Data) async {
            await withCheckedContinuation { (cont: CheckedContinuation<Void, Never>) in
                conn.send(content: data, completion: .contentProcessed { _ in cont.resume() })
            }
        }
    }

    @Test func 自签证书握手前拦下且续期放行换钥再问并禁止公共云放行() async throws {
        let (first, key1) = try GeneratedPaper.makeSelfSigned()
        let (renewed, _) = try GeneratedPaper.makeSelfSigned(keyFile: key1, days: 600)
        let (changed, _) = try GeneratedPaper.makeSelfSigned()
        let (wrongHost, _) = try GeneratedPaper.makeSelfSigned(name: "nas.example.com")
        defer {
            first.cleanup()
            renewed.cleanup()
            changed.cleanup()
            wrongHost.cleanup()
        }

        let dav = FakeDAV()
        dav.put("春茶\n", "一.md")
        let cliff = try await CliffServer(paper: first, backend: dav)
        defer { cliff.close() }

        let user = "小陈", pass = "密码"
        let hidden = Data("\(user):\(pass)".utf8).base64EncodedString()
        let origin = Place.Origin.webdav(address: URL(string: "https://127.0.0.1:\(cliff.port)/dav/%E7%AC%94%E8%AE%B0/")!, user: user)

        let home = Scratch(), files = Scratch(), secrets = Secrets()
        let lib = try Library(home: home.url, files: files.url, device: "书房", secrets: secrets)

        // 1. 首次遇见自签证书：TLS 握手阶段即断开，账号密码一个字节都不发
        let err1 = try #require(await trouble { _ = try await lib.addRemote(name: "家里", origin: origin, secret: pass) })
        #expect(err1.code == .untrusted)
        let asked1 = try #require(err1.certificate)
        #expect(asked1.host == "127.0.0.1" && asked1.port == cliff.port)
        #expect(asked1.now.fingerprint == first.fingerprint)
        #expect(!asked1.isChanged)
        #expect(asked1.reasons.contains("是它自己签的"))
        #expect(cliff.knocks > 0)
        #expect(cliff.heard.isEmpty)

        // 2. 用户信任后即可正常连接，且持久化到磁盘
        try await lib.trust(asked1)
        let place = try await lib.addRemote(name: "家里", origin: origin, secret: pass).id
        try await lib.refresh(place)
        #expect(String(decoding: try await lib.read("一.md", in: place), as: UTF8.self) == "春茶\n")
        #expect(cliff.heard.contains { $0.contains(hidden) })

        // 3. 同一把公钥续期换新证书：自动放行并更新记录
        try await cliff.switchPaper(renewed)
        try await lib.refresh(place)
        #expect(await lib.status(of: place).trouble == nil)

        // 4. 换了另一把公钥：立即停下，新旧并排，不发凭据，且不能在来源外顺手点过
        try await cliff.switchPaper(changed)
        let heardBefore = cliff.heard.count
        _ = try await lib.create(in: place, folder: "", name: "二", text: "停着时写的\n")
        let errChanged = try #require(await trouble { try await lib.refresh(place) })
        #expect(errChanged.code == .untrusted)
        let status = await lib.status(of: place)
        let askedChanged = try #require(status.certificate)
        #expect(askedChanged.isChanged)
        #expect(askedChanged.known?.fingerprint == renewed.fingerprint)
        #expect(askedChanged.now.fingerprint == changed.fingerprint)
        #expect(status.needsYou())
        #expect(cliff.heard.count == heardBefore)
        #expect((await trouble { try await lib.trust(askedChanged) })?.code == .other)

        try await lib.trust(askedChanged, for: place)
        try await lib.refresh(place)
        #expect(dav.all["二.md"] == "停着时写的\n")

        // 5. 主机名不匹配的证书明确报“不是写给这个主机名的”
        let cliffWrong = try await CliffServer(paper: wrongHost, backend: dav)
        defer { cliffWrong.close() }
        let wrongOrigin = Place.Origin.webdav(address: URL(string: "https://127.0.0.1:\(cliffWrong.port)/dav/%E7%AC%94%E8%AE%B0/")!, user: user)
        let wrongErr = try #require(await trouble { _ = try await lib.addRemote(name: "错名", origin: wrongOrigin, secret: pass) })
        #expect(wrongErr.certificate?.reasons.contains("不是写给这个主机名的") == true)

        // 6. 公共云与固定大平台绝不允许自签证书
        #expect(!Vouched.mayAsk(.onedrive(.init())))
        #expect(!Vouched.mayAsk(.dropbox(.init())))
        for host in ["https://github.com/a/b", "git@github.com:a/b.git", "https://gitlab.com/a/b", "https://gitee.com/a/b"] {
            #expect(!Vouched.mayAsk(.git(Place.Git(host))))
        }
        #expect(Vouched.mayAsk(.git(Place.Git("https://git.example.com/a/b"))))
        let wiresScratch = Scratch()
        let wires = Wires(only: nil, vouched: Vouched(wiresScratch.url))
        defer { wires.closeAll() }
        let plainErr = try #require(await trouble {
            _ = try await wires.plain.send(HTTPRequest(method: "GET", url: URL(string: "https://127.0.0.1:\(cliff.port)/")!, headers: ["Authorization": "Bearer secret"]))
        })
        #expect(plainErr.code == .badServer && plainErr.certificate == nil)
    }
    #endif
}
