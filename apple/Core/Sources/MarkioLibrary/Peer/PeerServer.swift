import Foundation
#if canImport(Network) && canImport(Security)
import Darwin
import Network
import Security

/// 已经和这处正本配对过的另一台设备。
public struct PairedPeer: Codable, Hashable, Sendable, Identifiable {
    /// 对面设备公钥 SPKI 的 SHA-256（64 位小写十六进制）。
    public var spki: String
    public var name: String
    public var added: Date
    public var id: String { spki }

    public init(spki: String, name: String, added: Date = .now) {
        (self.spki, self.name, self.added) = (spki.lowercased(), name, added)
    }
}

/// 正本端当前状态：监听端口、局域网地址、配对窗口、六位码、冷却剩余秒数与已配对设备。
public struct PeerHostSnapshot: Hashable, Sendable {
    public var isRunning: Bool
    public var port: Int
    public var addresses: [String]
    public var spki: String
    public var isAcceptingPairing: Bool
    public var qrLink: String?
    public var pendingSession: String?
    public var pendingCode: String?
    public var pendingPeerName: String?
    public var hostApproved: Bool
    public var cooldownSeconds: Int
    public var peers: [PairedPeer]

    public init(
        isRunning: Bool = false, port: Int = 0, addresses: [String] = [], spki: String = "",
        isAcceptingPairing: Bool = false, qrLink: String? = nil, pendingSession: String? = nil,
        pendingCode: String? = nil, pendingPeerName: String? = nil, hostApproved: Bool = false,
        cooldownSeconds: Int = 0, peers: [PairedPeer] = []
    ) {
        self.isRunning = isRunning
        self.port = port
        self.addresses = addresses
        self.spki = spki
        self.isAcceptingPairing = isAcceptingPairing
        self.qrLink = qrLink
        self.pendingSession = pendingSession
        self.pendingCode = pendingCode
        self.pendingPeerName = pendingPeerName
        self.hostApproved = hostApproved
        self.cooldownSeconds = cooldownSeconds
        self.peers = peers
    }
}

/// 连向正本端发起配对时拿到的握手凭据：屏幕展示 `code`，人点“两边数字一样”后调 `Library.confirmPeerPairing`。
public struct PeerPairingSession: Hashable, Sendable {
    public var host: String
    public var session: String
    public var code: String
    public var serverSpki: String
    public var remoteDevice: String
    public var remotePlace: String

    public init(host: String, session: String, code: String, serverSpki: String, remoteDevice: String, remotePlace: String) {
        (self.host, self.session, self.code, self.serverSpki, self.remoteDevice, self.remotePlace) =
            (host, session, code, serverSpki.lowercased(), remoteDevice, remotePlace)
    }
}

/// 自己设备之间的正本 HTTPS + 双向 TLS 服务：`/pair/*` 走六位码先承诺后亮牌，`/dav/*` 走带版本条件的 WebDAV，`/api/v1/changes` 实时通知。
final class PeerServer: @unchecked Sendable {
    private struct SessionState {
        var id: String
        var clientSpki: Data
        var clientSpkiHex: String
        var clientName: String
        var commitment: String
        var serverNonce: Data
        var clientNonce: Data?
        var code: String?
        var hostApproved = false
        var clientApproved = false
        var rejected = false
        var created: ContinuousClock.Instant
    }

    private final class OnceGate: @unchecked Sendable {
        private let lock = NSLock()
        private var done = false
        func claim() -> Bool {
            lock.withLock {
                if done { return false }
                done = true
                return true
            }
        }
    }

    private struct ChangeEntry {
        var seq: Int
        var path: String
        var actor: String
    }

    private let lock = NSLock()
    private let queue = DispatchQueue(label: "markio.peer.server", attributes: .concurrent)
    private let home: URL
    private let placeID: Place.ID
    private var placeName: String
    private let deviceName: String
    private let folder: Folder
    private let identity: DeviceIdentity
    private let onChanged: @Sendable () -> Void

    private var listener: NWListener?
    private(set) var port: Int = 0
    private var peers: [String: PairedPeer] = [:]
    private var acceptingPairing = false
    private var activeTicket: (token: String, expires: ContinuousClock.Instant, used: Bool)?
    private var sessions: [String: SessionState] = [:]
    private var activeSessionID: String?
    private var failedStrikes = 0
    private var cooldownUntil: ContinuousClock.Instant?

    // `/api/v1/changes` 游标与挂起等待者
    private let serverEpoch = UUID().uuidString.prefix(8)
    private var changeSeq = 0
    private var recentChanges: [ChangeEntry] = []
    private var changeWaiters: [UUID: @Sendable () -> Void] = [:]

    init(
        home: URL, placeID: Place.ID, placeName: String, deviceName: String,
        folder: Folder, identity: DeviceIdentity, onChanged: @escaping @Sendable () -> Void
    ) {
        self.home = home
        self.placeID = placeID
        self.placeName = placeName
        self.deviceName = deviceName
        self.folder = folder
        self.identity = identity
        self.onChanged = onChanged
        self.peers = Self.loadPeers(home: home, placeID: placeID)
    }

    func updatePlaceName(_ name: String) {
        lock.withLock { placeName = name }
    }

    func start(preferredPort: UInt16 = 0, advertiseBonjour: Bool = false) async throws {
        if lock.withLock({ listener != nil }) { return }
        let tls = NWProtocolTLS.Options()
        guard let secId = sec_identity_create(identity.identity) else {
            throw Trouble(.other, "无法准备设备直连 TLS 身份")
        }
        sec_protocol_options_set_local_identity(tls.securityProtocolOptions, secId)
        sec_protocol_options_set_min_tls_protocol_version(tls.securityProtocolOptions, .TLSv12)
        sec_protocol_options_set_peer_authentication_required(tls.securityProtocolOptions, true)
        sec_protocol_options_set_verify_block(tls.securityProtocolOptions, { _, trustRef, complete in
            let secTrust = sec_trust_copy_ref(trustRef).takeRetainedValue()
            if let chain = SecTrustCopyCertificateChain(secTrust) as? [SecCertificate],
               let leaf = chain.first,
               DeviceIdentity.spkiFromCertificate(leaf) != nil {
                complete(true)
            } else {
                complete(false)
            }
        }, queue)

        let params = NWParameters(tls: tls)
        params.allowLocalEndpointReuse = true
        let nwPort: NWEndpoint.Port = preferredPort > 0 ? (NWEndpoint.Port(rawValue: preferredPort) ?? .any) : .any
        let l = try NWListener(using: params, on: nwPort)
        if advertiseBonjour {
            // 广播名用随机短串，不把谁的设备名发给整个局域网。
            let tag = "mk-" + PeerSAS.hex(Array(PeerSAS.randomNonce().prefix(4)))
            l.service = NWListener.Service(name: tag, type: "_markio._tcp")
        }
        let gate = OnceGate()
        try await withCheckedThrowingContinuation { (cont: CheckedContinuation<Void, any Error>) in
            l.stateUpdateHandler = { state in
                switch state {
                case .ready:
                    if gate.claim() { cont.resume() }
                case let .failed(err):
                    if gate.claim() { cont.resume(throwing: err) }
                default:
                    break
                }
            }
            l.newConnectionHandler = { [weak self] conn in
                self?.handle(conn)
            }
            l.start(queue: queue)
        }
        let actualPort = Int(l.port?.rawValue ?? 0)
        lock.withLock {
            listener = l
            port = actualPort
        }
    }

    func stop() {
        let (l, waiters) = lock.withLock { () -> (NWListener?, [@Sendable () -> Void]) in
            let old = listener
            listener = nil
            port = 0
            acceptingPairing = false
            activeTicket = nil
            sessions.removeAll()
            activeSessionID = nil
            let w = Array(changeWaiters.values)
            changeWaiters.removeAll()
            return (old, w)
        }
        l?.cancel()
        for wake in waiters { wake() }
    }

    func openPairing() -> PeerHostSnapshot {
        lock.withLock {
            acceptingPairing = true
            let tok = PeerSAS.hex(Array(PeerSAS.randomNonce().prefix(12)))
            activeTicket = (tok, .now + .seconds(120), false)
            sessions.removeAll()
            activeSessionID = nil
        }
        return snapshot()
    }

    func closePairing() -> PeerHostSnapshot {
        lock.withLock {
            acceptingPairing = false
            activeTicket = nil
            sessions.removeAll()
            activeSessionID = nil
        }
        return snapshot()
    }

    func approvePairing(sessionID: String, matched: Bool) throws -> PeerHostSnapshot {
        try lock.withLock {
            guard var s = sessions[sessionID], s.code != nil, !s.rejected else {
                throw Trouble(.notFound, "配对会话已过期，请重新发起")
            }
            if !matched {
                s.rejected = true
                sessions[sessionID] = s
                if activeSessionID == sessionID { activeSessionID = nil }
                recordFailureLocked()
                return
            }
            s.hostApproved = true
            sessions[sessionID] = s
            finalizeIfBothApprovedLocked(sessionID)
        }
        return snapshot()
    }

    func removePeer(spki: String) -> PeerHostSnapshot {
        lock.withLock {
            peers.removeValue(forKey: spki.lowercased())
            Self.savePeers(peers, home: home, placeID: placeID)
        }
        return snapshot()
    }

    func noteLocalChange(_ path: String = "") {
        recordChange(path: path, actor: "")
    }

    func snapshot() -> PeerHostSnapshot {
        let addrs = Self.localAddresses()
        return lock.withLock {
            let now = ContinuousClock.now
            var cool = 0
            if let until = cooldownUntil {
                let diff = (until - now).seconds
                if diff > 0 { cool = Int(ceil(diff)) } else { cooldownUntil = nil; failedStrikes = 0 }
            }
            var qr: String?
            if acceptingPairing, port > 0, let hostIP = addrs.first {
                let formatted = hostIP.contains(":") ? "[\(hostIP)]:\(port)" : "\(hostIP):\(port)"
                let ticket: String = if let t = activeTicket, !t.used, (t.expires - now).seconds > 0 { t.token } else { "" }
                qr = ConnectLink.peer(host: formatted, spki: identity.spkiHex, ticket: ticket).urlString
            }
            let active = activeSessionID.flatMap { sessions[$0] }
            let sortedPeers = peers.values.sorted { $0.added.timeIntervalSinceReferenceDate > $1.added.timeIntervalSinceReferenceDate }
            return PeerHostSnapshot(
                isRunning: listener != nil,
                port: port,
                addresses: addrs,
                spki: identity.spkiHex,
                isAcceptingPairing: acceptingPairing,
                qrLink: qr,
                pendingSession: active?.id,
                pendingCode: active?.code,
                pendingPeerName: active?.clientName,
                hostApproved: active?.hostApproved ?? false,
                cooldownSeconds: cool,
                peers: sortedPeers
            )
        }
    }

    private func recordFailureLocked() {
        failedStrikes += 1
        if failedStrikes >= 3 {
            cooldownUntil = .now + .seconds(60)
            failedStrikes = 0
        }
    }

    private func finalizeIfBothApprovedLocked(_ sessionID: String) {
        guard let s = sessions[sessionID], s.hostApproved, s.clientApproved, !s.rejected else { return }
        let peer = PairedPeer(spki: s.clientSpkiHex, name: s.clientName.isEmpty ? "另一台设备" : s.clientName, added: .now)
        peers[s.clientSpkiHex] = peer
        Self.savePeers(peers, home: home, placeID: placeID)
        if activeSessionID == sessionID { activeSessionID = nil }
        acceptingPairing = false
        activeTicket = nil
    }

    // MARK: 连接与 HTTP 收发

    private func handle(_ conn: NWConnection) {
        conn.start(queue: queue)
        Task { [weak self] in
            guard let self else { conn.cancel(); return }
            await self.serveConnection(conn)
        }
    }

    private func peerSpki(of conn: NWConnection) -> Data? {
        guard let meta = conn.metadata(definition: NWProtocolTLS.definition) as? NWProtocolTLS.Metadata else { return nil }
        var extracted: Data?
        sec_protocol_metadata_access_peer_certificate_chain(meta.securityProtocolMetadata) { secCert in
            if extracted == nil {
                let cert = sec_certificate_copy_ref(secCert).takeRetainedValue()
                extracted = DeviceIdentity.spkiFromCertificate(cert)
            }
        }
        return extracted
    }

    private func serveConnection(_ conn: NWConnection) async {
        defer { conn.cancel() }
        var buffer = Data()
        while true {
            guard let req = await readHTTPRequest(conn: conn, buffer: &buffer) else { return }
            guard let clientSpki = peerSpki(of: conn) else {
                await sendHTTPReply(conn: conn, reply: HTTPReply(status: 401, headers: [:], body: Data("missing client certificate".utf8)), close: true)
                return
            }
            let wantsClose = req.headers["connection"]?.lowercased() == "close"
            let reply = await route(req, clientSpki: clientSpki)
            await sendHTTPReply(conn: conn, reply: reply, close: wantsClose)
            if wantsClose { return }
        }
    }

    private struct RawHTTP {
        var method: String
        var target: String
        var path: String
        var query: [String: String]
        var headers: [String: String]
        var body: Data
    }

    private func readHTTPRequest(conn: NWConnection, buffer: inout Data) async -> RawHTTP? {
        let delimiter = Data("\r\n\r\n".utf8)
        while buffer.range(of: delimiter) == nil {
            if buffer.count > 65_536 { return nil }
            guard let chunk = await receiveChunk(conn), !chunk.isEmpty else { return nil }
            buffer.append(chunk)
        }
        guard let headRange = buffer.range(of: delimiter) else { return nil }
        let headData = buffer[..<headRange.lowerBound]
        buffer.removeSubrange(..<headRange.upperBound)
        guard let headText = String(data: headData, encoding: .utf8) else { return nil }
        let lines = headText.components(separatedBy: "\r\n")
        guard let first = lines.first else { return nil }
        let parts = first.split(separator: " ", maxSplits: 2)
        guard parts.count >= 2 else { return nil }
        let method = String(parts[0])
        let target = String(parts[1])
        var headers = [String: String]()
        for line in lines.dropFirst() {
            if let colon = line.firstIndex(of: ":") {
                let k = line[..<colon].trimmingCharacters(in: .whitespaces).lowercased()
                let v = line[line.index(after: colon)...].trimmingCharacters(in: .whitespaces)
                headers[k] = v
            }
        }
        let body: Data
        if headers["transfer-encoding"]?.lowercased().contains("chunked") == true {
            guard let decoded = await readChunkedBody(conn: conn, buffer: &buffer) else { return nil }
            body = decoded
        } else {
            let contentLen = headers["content-length"].flatMap(Int.init) ?? 0
            if contentLen < 0 || contentLen > (256 << 20) { return nil }
            while buffer.count < contentLen {
                guard let chunk = await receiveChunk(conn), !chunk.isEmpty else { return nil }
                buffer.append(chunk)
            }
            body = Data(buffer.prefix(contentLen))
            buffer.removeFirst(contentLen)
        }
        let (pathPart, queryMap) = Self.splitTarget(target)
        return RawHTTP(method: method, target: target, path: pathPart, query: queryMap, headers: headers, body: body)
    }

    private func readChunkedBody(conn: NWConnection, buffer: inout Data) async -> Data? {
        var out = Data()
        let crlf = Data("\r\n".utf8)
        while true {
            while buffer.range(of: crlf) == nil {
                guard let more = await receiveChunk(conn), !more.isEmpty else { return nil }
                buffer.append(more)
            }
            guard let lineEnd = buffer.range(of: crlf),
                  let sizeText = String(data: buffer[..<lineEnd.lowerBound], encoding: .ascii)?
                    .split(separator: ";").first?.trimmingCharacters(in: .whitespaces),
                  let chunkSize = Int(sizeText, radix: 16), chunkSize >= 0,
                  out.count + chunkSize <= (256 << 20)
            else { return nil }
            buffer.removeSubrange(..<lineEnd.upperBound)
            while buffer.count < chunkSize + 2 {
                guard let more = await receiveChunk(conn), !more.isEmpty else { return nil }
                buffer.append(more)
            }
            if chunkSize == 0 {
                buffer.removeFirst(2)
                return out
            }
            out.append(buffer.prefix(chunkSize))
            buffer.removeFirst(chunkSize + 2)
        }
    }

    private func receiveChunk(_ conn: NWConnection) async -> Data? {
        await withCheckedContinuation { cont in
            conn.receive(minimumIncompleteLength: 1, maximumLength: 65_536) { data, _, isComplete, error in
                if error != nil {
                    cont.resume(returning: nil)
                } else if let data, !data.isEmpty {
                    cont.resume(returning: data)
                } else if isComplete {
                    cont.resume(returning: nil)
                } else {
                    cont.resume(returning: Data())
                }
            }
        }
    }

    private func sendHTTPReply(conn: NWConnection, reply: HTTPReply, close: Bool) async {
        var head = "HTTP/1.1 \(reply.status) \(Self.reason(reply.status))\r\n"
        var hdrs = reply.headers
        if reply.status != 204 && reply.status != 304 {
            hdrs["Content-Length"] = "\(reply.body.count)"
        }
        hdrs["Date"] = HTTPDate.write(.now)
        hdrs["Connection"] = close ? "close" : "keep-alive"
        for (k, v) in hdrs { head += "\(k): \(v)\r\n" }
        head += "\r\n"
        var payload = Data(head.utf8)
        payload.append(reply.body)
        await withCheckedContinuation { (cont: CheckedContinuation<Void, Never>) in
            conn.send(content: payload, completion: .contentProcessed { _ in cont.resume() })
        }
    }

    private static func splitTarget(_ target: String) -> (String, [String: String]) {
        let parts = target.split(separator: "?", maxSplits: 1, omittingEmptySubsequences: false)
        let rawPath = String(parts[0])
        var query = [String: String]()
        if parts.count == 2 {
            for item in parts[1].split(separator: "&") {
                let kv = item.split(separator: "=", maxSplits: 1, omittingEmptySubsequences: false)
                if kv.count == 2,
                   let k = kv[0].removingPercentEncoding,
                   let v = kv[1].replacingOccurrences(of: "+", with: " ").removingPercentEncoding {
                    query[k] = v
                }
            }
        }
        return (rawPath, query)
    }

    // MARK: 路由

    private func route(_ req: RawHTTP, clientSpki: Data) async -> HTTPReply {
        let clientHex = PeerSAS.spkiFingerprint(clientSpki)
        if req.path.hasPrefix("/pair/") {
            return routePair(req, clientSpki: clientSpki, clientHex: clientHex)
        }
        let isAuthorized = lock.withLock { peers[clientHex] != nil }
        guard isAuthorized else {
            return jsonReply(403, "{\"error\":\"unpaired\"}")
        }
        if req.path == "/api/v1/changes" && req.method == "GET" {
            return await handleChanges(req)
        }
        if req.path == "/dav" || req.path.hasPrefix("/dav/") {
            return await handleDav(req)
        }
        return HTTPReply(status: 404, headers: [:])
    }

    // MARK: 六位短码双向承诺配对

    private func routePair(_ req: RawHTTP, clientSpki: Data, clientHex: String) -> HTTPReply {
        lock.withLock {
            let now = ContinuousClock.now
            if let until = cooldownUntil {
                let left = (until - now).seconds
                if left > 0 {
                    return jsonReply(429, "{\"error\":\"cooldown\",\"retry_after\":\(Int(ceil(left)))}")
                }
                cooldownUntil = nil
                failedStrikes = 0
            }
            guard acceptingPairing || req.path == "/pair/status" else {
                return jsonReply(423, "{\"error\":\"closed\"}")
            }

            switch (req.method, req.path) {
            case ("POST", "/pair/commit"):
                guard let body = CloudJSON.maybe(req.body),
                      let commit = body.text("commitment")?.lowercased(),
                      commit.count == 64
                else { return jsonReply(400, "{\"error\":\"bad_request\"}") }
                if let askedTicket = body.text("ticket"), !askedTicket.isEmpty {
                    guard let current = activeTicket,
                          !current.used,
                          (current.expires - now).seconds > 0,
                          PeerSAS.constantTimeEquals(askedTicket, current.token)
                    else {
                        recordFailureLocked()
                        return jsonReply(410, "{\"error\":\"ticket_expired\"}")
                    }
                    activeTicket?.used = true
                }
                let sid = UUID().uuidString.lowercased()
                let na = PeerSAS.randomNonce()
                let peerName = (body.text("device") ?? "").trimmingCharacters(in: .whitespacesAndNewlines)
                sessions[sid] = SessionState(
                    id: sid, clientSpki: clientSpki, clientSpkiHex: clientHex, clientName: peerName,
                    commitment: commit, serverNonce: na, created: now
                )
                return jsonReply(
                    200,
                    "{\"session\":\(CloudJSON.quote(sid)),\"nonce\":\(CloudJSON.quote(PeerSAS.hex(Array(na)))),\"device\":\(CloudJSON.quote(deviceName)),\"place\":\(CloudJSON.quote(placeName))}"
                )

            case ("POST", "/pair/reveal"):
                guard let body = CloudJSON.maybe(req.body),
                      let sid = body.text("session"),
                      var s = sessions[sid],
                      s.clientSpkiHex == clientHex,
                      (now - s.created).seconds < 120,
                      let nbHex = body.text("nonce"),
                      let nb = PeerSAS.fromHex(nbHex),
                      nb.count == 32
                else { return jsonReply(400, "{\"error\":\"bad_session\"}") }
                let expected = PeerSAS.commit(clientSpki: clientSpki, serverSpki: identity.spki, clientNonce: nb)
                guard PeerSAS.constantTimeEquals(expected, s.commitment) else {
                    sessions.removeValue(forKey: sid)
                    recordFailureLocked()
                    return jsonReply(409, "{\"error\":\"commitment_mismatch\"}")
                }
                let code = PeerSAS.code(serverSpki: identity.spki, clientSpki: clientSpki, serverNonce: s.serverNonce, clientNonce: nb)
                s.clientNonce = nb
                s.code = code
                sessions[sid] = s
                activeSessionID = sid
                return jsonReply(200, "{\"ok\":true}")

            case ("POST", "/pair/confirm"):
                guard let body = CloudJSON.maybe(req.body),
                      let sid = body.text("session"),
                      var s = sessions[sid],
                      s.clientSpkiHex == clientHex,
                      s.code != nil,
                      let matched = body.flag("matched")
                else { return jsonReply(400, "{\"error\":\"bad_session\"}") }
                if !matched {
                    s.rejected = true
                    sessions[sid] = s
                    if activeSessionID == sid { activeSessionID = nil }
                    recordFailureLocked()
                    return jsonReply(200, "{\"state\":\"rejected\"}")
                }
                s.clientApproved = true
                sessions[sid] = s
                finalizeIfBothApprovedLocked(sid)
                let state = peers[clientHex] != nil ? "paired" : "waiting"
                return jsonReply(200, "{\"state\":\(CloudJSON.quote(state)),\"path\":\"/dav/\"}")

            case ("GET", "/pair/status"):
                guard let sid = req.query["session"],
                      let s = sessions[sid],
                      s.clientSpkiHex == clientHex
                else { return jsonReply(404, "{\"error\":\"not_found\"}") }
                let state = s.rejected ? "rejected" : (peers[clientHex] != nil && s.hostApproved && s.clientApproved ? "paired" : "waiting")
                return jsonReply(200, "{\"state\":\(CloudJSON.quote(state)),\"path\":\"/dav/\"}")

            default:
                return HTTPReply(status: 404, headers: [:])
            }
        }
    }

    // MARK: WebDAV 正本读写

    private func handleDav(_ req: RawHTTP) async -> HTTPReply {
        guard let relPath = decodeDavPath(req.path) else {
            return HTTPReply(status: 400, headers: [:])
        }
        let actor = req.headers["markio-client"] ?? ""
        switch req.method {
        case "OPTIONS":
            return HTTPReply(status: 200, headers: ["DAV": "1, 2", "Allow": "OPTIONS, PROPFIND, GET, HEAD, PUT, MKCOL, DELETE, MOVE"])
        case "PROPFIND":
            let depth = req.headers["depth"].flatMap(Int.init) ?? 1
            return await propfind(relPath, depth: depth)
        case "GET", "HEAD":
            return await getFile(relPath, headOnly: req.method == "HEAD", ifNoneMatch: req.headers["if-none-match"])
        case "PUT":
            let res = await putFile(relPath, data: req.body, ifMatch: req.headers["if-match"], ifNoneMatch: req.headers["if-none-match"])
            if res.isDone, !Self.isProbeFile(relPath) {
                recordChange(path: relPath, actor: actor)
                onChanged()
            }
            return res
        case "MKCOL":
            let res = await mkcol(relPath)
            if res.isDone {
                recordChange(path: relPath, actor: actor)
                onChanged()
            }
            return res
        case "DELETE":
            let res = await deleteItem(relPath, ifMatch: req.headers["if-match"])
            if res.isDone, !Self.isProbeFile(relPath) {
                recordChange(path: relPath, actor: actor)
                onChanged()
            }
            return res
        case "MOVE":
            let res = await moveItem(
                relPath,
                destination: req.headers["destination"],
                overwrite: (req.headers["overwrite"] ?? "T").uppercased() != "F",
                ifHeader: req.headers["if"]
            )
            if res.isDone, !Self.isProbeFile(relPath) {
                recordChange(path: relPath, actor: actor)
                if let dst = destinationRelPath(req.headers["destination"]) {
                    recordChange(path: dst, actor: actor)
                }
                onChanged()
            }
            return res
        default:
            return HTTPReply(status: 405, headers: [:])
        }
    }

    private static func isProbeFile(_ rel: String) -> Bool {
        Paths.name(rel).hasPrefix(".markio-tmp-")
    }

    private func decodeDavPath(_ rawPath: String) -> String? {
        let stripped: String
        if rawPath == "/dav" || rawPath == "/dav/" {
            stripped = ""
        } else if rawPath.hasPrefix("/dav/") {
            stripped = String(rawPath.dropFirst(5))
        } else {
            return nil
        }
        let clean = stripped.trimmingCharacters(in: CharacterSet(charactersIn: "/"))
        if clean.isEmpty { return "" }
        let parts = clean.split(separator: "/").compactMap { $0.removingPercentEncoding }
        guard parts.count == clean.split(separator: "/").count else { return nil }
        let joined = parts.joined(separator: "/")
        if Self.isProbeFile(joined) {
            return parts.contains("..") || parts.contains(".") ? nil : joined
        }
        return Paths.isSound(joined) ? joined : nil
    }

    private func destinationRelPath(_ destination: String?) -> String? {
        guard let destination else { return nil }
        let rawPath: String = if let url = URL(string: destination) { url.path(percentEncoded: true) } else { destination }
        return decodeDavPath(rawPath)
    }

    private func propfind(_ rel: String, depth: Int) async -> HTTPReply {
        do {
            let xml = try await folder.run { folder -> String? in
                var entries = [String]()
                if rel.isEmpty || folder.isFolder(rel) {
                    entries.append(Self.xmlFolderEntry(href: Self.href(of: rel, isFolder: true)))
                    if depth >= 1 {
                        for name in folder.names(in: rel) where !Skipped.hides(name) {
                            let child = Paths.join(rel, name)
                            if folder.isFolder(child) {
                                entries.append(Self.xmlFolderEntry(href: Self.href(of: child, isFolder: true)))
                            } else if let item = folder.item(child), let data = try? folder.read(child) {
                                let tag = "\"\(Folder.version(data))\""
                                entries.append(Self.xmlFileEntry(href: Self.href(of: child, isFolder: false), size: item.size, modified: item.modified, etag: tag))
                            }
                        }
                    }
                    return Self.wrapMultistatus(entries)
                }
                if let item = folder.item(rel), let data = try? folder.read(rel) {
                    let tag = "\"\(Folder.version(data))\""
                    entries.append(Self.xmlFileEntry(href: Self.href(of: rel, isFolder: false), size: item.size, modified: item.modified, etag: tag))
                    return Self.wrapMultistatus(entries)
                }
                return nil
            }
            guard let xml else { return HTTPReply(status: 404, headers: [:]) }
            return HTTPReply(status: 207, headers: ["Content-Type": "application/xml; charset=utf-8"], body: Data(xml.utf8))
        } catch {
            return HTTPReply(status: 500, headers: [:])
        }
    }

    private func getFile(_ rel: String, headOnly: Bool, ifNoneMatch: String?) async -> HTTPReply {
        guard !rel.isEmpty else { return HTTPReply(status: 404, headers: [:]) }
        do {
            let got = try await folder.run { folder -> (Data, Date)? in
                guard let item = folder.item(rel) else { return nil }
                return (try folder.read(rel), item.modified)
            }
            guard let (data, modified) = got else { return HTTPReply(status: 404, headers: [:]) }
            let etag = "\"\(Folder.version(data))\""
            if let inm = ifNoneMatch, Self.etagMatches(inm, current: etag) {
                return HTTPReply(status: 304, headers: ["ETag": etag])
            }
            return HTTPReply(
                status: 200,
                headers: [
                    "ETag": etag,
                    "Last-Modified": HTTPDate.write(modified),
                    "Content-Type": "application/octet-stream",
                ],
                body: headOnly ? Data() : data
            )
        } catch {
            return HTTPReply(status: 404, headers: [:])
        }
    }

    private func putFile(_ rel: String, data: Data, ifMatch: String?, ifNoneMatch: String?) async -> HTTPReply {
        guard !rel.isEmpty else { return HTTPReply(status: 405, headers: [:]) }
        do {
            let (status, etag) = try await folder.run { folder -> (Int, String)? in
                if folder.isFolder(rel) { return nil }
                let existing = try? folder.read(rel)
                let currentTag = existing.map { "\"\(Folder.version($0))\"" }
                if ifNoneMatch?.trimmingCharacters(in: .whitespaces) == "*", currentTag != nil {
                    return (412, "")
                }
                if let im = ifMatch {
                    guard let currentTag, Self.etagMatches(im, current: currentTag) else {
                        return (412, "")
                    }
                }
                if let im = ifMatch, let existing {
                    _ = im
                    try folder.write(data, to: rel, expect: .same(existing), allowReserved: true)
                } else if ifNoneMatch?.trimmingCharacters(in: .whitespaces) == "*" {
                    try folder.write(data, to: rel, expect: .absent, allowReserved: true)
                } else {
                    try folder.overwrite(data, at: rel)
                }
                let newTag = "\"\(Folder.version(data))\""
                return (existing == nil ? 201 : 200, newTag)
            } ?? (409, "")
            if status == 412 || status == 409 { return HTTPReply(status: status, headers: [:]) }
            return HTTPReply(status: status, headers: ["ETag": etag])
        } catch is Folder.Changed {
            return HTTPReply(status: 412, headers: [:])
        } catch {
            return HTTPReply(status: 500, headers: [:])
        }
    }

    private func mkcol(_ rel: String) async -> HTTPReply {
        guard !rel.isEmpty else { return HTTPReply(status: 405, headers: [:]) }
        do {
            let status = try await folder.run { folder -> Int in
                if folder.isFolder(rel) || folder.item(rel) != nil { return 405 }
                let parent = Paths.folder(rel)
                if !parent.isEmpty, !folder.isFolder(parent) { return 409 }
                try folder.makeFolder(rel)
                return 201
            }
            return HTTPReply(status: status, headers: [:])
        } catch is Folder.Changed {
            return HTTPReply(status: 405, headers: [:])
        } catch {
            return HTTPReply(status: 500, headers: [:])
        }
    }

    private func deleteItem(_ rel: String, ifMatch: String?) async -> HTTPReply {
        guard !rel.isEmpty else { return HTTPReply(status: 403, headers: [:]) }
        do {
            let status = try await folder.run { folder -> Int in
                if folder.isFolder(rel) {
                    folder.sweep(folder: rel)
                    return folder.isFolder(rel) ? 409 : 204
                }
                guard let existing = try? folder.read(rel) else { return 404 }
                let ver = Folder.version(existing)
                let currentTag = "\"\(ver)\""
                if let im = ifMatch, !Self.etagMatches(im, current: currentTag) {
                    return 412
                }
                if Self.isProbeFile(rel) {
                    try folder.remove(rel, version: ver)
                } else {
                    try folder.trash(rel, version: ver)
                }
                return 204
            }
            return HTTPReply(status: status, headers: [:])
        } catch is Folder.Changed {
            return HTTPReply(status: 412, headers: [:])
        } catch {
            return HTTPReply(status: 500, headers: [:])
        }
    }

    private func moveItem(_ rel: String, destination: String?, overwrite: Bool, ifHeader: String?) async -> HTTPReply {
        guard !rel.isEmpty, let dst = destinationRelPath(destination), !dst.isEmpty else {
            return HTTPReply(status: 400, headers: [:])
        }
        if rel == dst { return HTTPReply(status: 204, headers: [:]) }
        let expectedDestTag = Self.extractIfBracketTag(ifHeader)
        do {
            let status = try await folder.run { folder -> Int in
                if folder.isFolder(rel) {
                    if folder.isFolder(dst) || folder.item(dst) != nil {
                        if !overwrite { return 412 }
                    }
                    try folder.moveFolder(rel, to: dst)
                    return 201
                }
                guard let srcData = try? folder.read(rel) else { return 404 }
                let dstExisting = try? folder.read(dst)
                if dstExisting != nil || folder.isFolder(dst) {
                    if !overwrite { return 412 }
                }
                if let wantTag = expectedDestTag {
                    guard let dstData = dstExisting else { return 412 }
                    let actualTag = "\"\(Folder.version(dstData))\""
                    if !Self.etagMatches(wantTag, current: actualTag) { return 412 }
                }
                if dstExisting != nil {
                    try folder.overwrite(srcData, at: dst)
                    try folder.remove(rel, version: Folder.version(srcData))
                    return 204
                } else {
                    try folder.move(rel, to: dst)
                    return 201
                }
            }
            return HTTPReply(status: status, headers: [:])
        } catch is Folder.Changed {
            return HTTPReply(status: 412, headers: [:])
        } catch {
            return HTTPReply(status: 500, headers: [:])
        }
    }

    // MARK: `/api/v1/changes` 实时变化流

    private func recordChange(path: String, actor: String) {
        let waiters = lock.withLock { () -> [@Sendable () -> Void] in
            changeSeq += 1
            recentChanges.append(ChangeEntry(seq: changeSeq, path: path, actor: actor))
            if recentChanges.count > 250 { recentChanges.removeFirst(recentChanges.count - 200) }
            let w = Array(changeWaiters.values)
            changeWaiters.removeAll()
            return w
        }
        for wake in waiters { wake() }
    }

    private func handleChanges(_ req: RawHTTP) async -> HTTPReply {
        let since = req.query["since"] ?? ""
        let waitSecs = min(max(req.query["wait"].flatMap(Int.init) ?? 0, 0), 50)
        let clientActor = req.headers["markio-client"] ?? ""

        func evaluate() -> (ready: Bool, body: String) {
            lock.withLock {
                let mark = "\(serverEpoch)-\(changeSeq)"
                if since.isEmpty {
                    return (true, "{\"mark\":\(CloudJSON.quote(mark)),\"all\":true,\"paths\":[]}")
                }
                let parts = since.split(separator: "-", maxSplits: 1)
                guard parts.count == 2, parts[0] == serverEpoch, let seenSeq = Int(parts[1]), seenSeq <= changeSeq else {
                    return (true, "{\"mark\":\(CloudJSON.quote(mark)),\"all\":true,\"paths\":[]}")
                }
                if let oldest = recentChanges.first, seenSeq < oldest.seq - 1 {
                    return (true, "{\"mark\":\(CloudJSON.quote(mark)),\"all\":true,\"paths\":[]}")
                }
                let fresh = recentChanges.filter { $0.seq > seenSeq && (clientActor.isEmpty || $0.actor != clientActor) }
                if fresh.isEmpty && waitSecs > 0 {
                    return (false, "{\"mark\":\(CloudJSON.quote(mark)),\"all\":false,\"paths\":[]}")
                }
                if fresh.contains(where: { $0.path.isEmpty }) || fresh.count > 200 {
                    return (true, "{\"mark\":\(CloudJSON.quote(mark)),\"all\":true,\"paths\":[]}")
                }
                let uniquePaths = Array(Set(fresh.map(\.path))).sorted()
                let pathsJSON = uniquePaths.map { CloudJSON.quote($0) }.joined(separator: ",")
                return (true, "{\"mark\":\(CloudJSON.quote(mark)),\"all\":false,\"paths\":[\(pathsJSON)]}")
            }
        }

        let first = evaluate()
        if first.ready || waitSecs == 0 {
            return jsonReply(200, first.body)
        }

        let waiterID = UUID()
        await withCheckedContinuation { (cont: CheckedContinuation<Void, Never>) in
            let gate = OnceGate()
            let resumeOnce: @Sendable () -> Void = {
                if gate.claim() { cont.resume() }
            }
            lock.withLock { changeWaiters[waiterID] = resumeOnce }
            queue.asyncAfter(deadline: .now() + .seconds(waitSecs)) { [weak self] in
                self?.lock.withLock { _ = self?.changeWaiters.removeValue(forKey: waiterID) }
                resumeOnce()
            }
        }
        return jsonReply(200, evaluate().body)
    }

    // MARK: XML / HTTP 辅助

    private static func etagMatches(_ rawHeader: String, current: String) -> Bool {
        let trimmed = rawHeader.trimmingCharacters(in: .whitespaces)
        if trimmed == "*" { return true }
        let normCurrent = current.trimmingCharacters(in: CharacterSet(charactersIn: "\" "))
        for part in trimmed.split(separator: ",") {
            var token = part.trimmingCharacters(in: .whitespaces)
            if token.hasPrefix("W/") { token = String(token.dropFirst(2)) }
            token = token.trimmingCharacters(in: CharacterSet(charactersIn: "\" "))
            if token == normCurrent { return true }
        }
        return false
    }

    private static func extractIfBracketTag(_ ifHeader: String?) -> String? {
        guard let ifHeader,
              let open = ifHeader.firstIndex(of: "["),
              let close = ifHeader[open...].firstIndex(of: "]"),
              close > ifHeader.index(after: open)
        else { return nil }
        return String(ifHeader[ifHeader.index(after: open)..<close])
    }

    private static func href(of rel: String, isFolder: Bool) -> String {
        if rel.isEmpty { return "/dav/" }
        return "/dav/\(encoded(rel))\(isFolder ? "/" : "")"
    }

    private static func xmlEscape(_ s: String) -> String {
        s.replacingOccurrences(of: "&", with: "&amp;")
            .replacingOccurrences(of: "<", with: "&lt;")
            .replacingOccurrences(of: ">", with: "&gt;")
            .replacingOccurrences(of: "\"", with: "&quot;")
    }

    private static func xmlFolderEntry(href: String) -> String {
        "<response><href>\(xmlEscape(href))</href><propstat><prop><resourcetype><collection/></resourcetype></prop><status>HTTP/1.1 200 OK</status></propstat></response>"
    }

    private static func xmlFileEntry(href: String, size: Int, modified: Date, etag: String) -> String {
        "<response><href>\(xmlEscape(href))</href><propstat><prop><resourcetype/><getcontentlength>\(size)</getcontentlength><getlastmodified>\(xmlEscape(HTTPDate.write(modified)))</getlastmodified><getetag>\(xmlEscape(etag))</getetag></prop><status>HTTP/1.1 200 OK</status></propstat></response>"
    }

    private static func wrapMultistatus(_ entries: [String]) -> String {
        "<?xml version=\"1.0\" encoding=\"utf-8\"?><multistatus xmlns=\"DAV:\">\(entries.joined())</multistatus>"
    }

    private func jsonReply(_ status: Int, _ body: String) -> HTTPReply {
        HTTPReply(status: status, headers: ["Content-Type": "application/json; charset=utf-8"], body: Data(body.utf8))
    }

    private static func reason(_ status: Int) -> String {
        switch status {
        case 200: "OK"
        case 201: "Created"
        case 204: "No Content"
        case 207: "Multi-Status"
        case 304: "Not Modified"
        case 400: "Bad Request"
        case 401: "Unauthorized"
        case 403: "Forbidden"
        case 404: "Not Found"
        case 405: "Method Not Allowed"
        case 409: "Conflict"
        case 410: "Gone"
        case 412: "Precondition Failed"
        case 423: "Locked"
        case 429: "Too Many Requests"
        default: "Server Error"
        }
    }

    // MARK: 持久化与本机局域网地址

    private static func peersFile(home: URL, placeID: Place.ID) -> URL {
        home.appending(path: "peer/peers-\(placeID.uuidString).json")
    }

    static func loadPeers(home: URL, placeID: Place.ID) -> [String: PairedPeer] {
        guard let data = try? Data(contentsOf: peersFile(home: home, placeID: placeID)),
              let list = try? JSONDecoder().decode([PairedPeer].self, from: data)
        else { return [:] }
        return Dictionary(uniqueKeysWithValues: list.map { ($0.spki.lowercased(), $0) })
    }

    private static func savePeers(_ peers: [String: PairedPeer], home: URL, placeID: Place.ID) {
        let url = peersFile(home: home, placeID: placeID)
        try? FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
        let list = peers.values.sorted { $0.spki < $1.spki }
        if let data = try? JSONEncoder().encode(list) {
            try? data.write(to: url, options: .atomic)
        }
    }

    static func localAddresses() -> [String] {
        var out = [String]()
        var ifaddr: UnsafeMutablePointer<ifaddrs>?
        guard getifaddrs(&ifaddr) == 0, let first = ifaddr else { return ["127.0.0.1"] }
        defer { freeifaddrs(first) }
        var ptr: UnsafeMutablePointer<ifaddrs>? = first
        while let cur = ptr {
            let flags = Int32(cur.pointee.ifa_flags)
            let isUp = (flags & IFF_UP) != 0 && (flags & IFF_LOOPBACK) == 0
            if isUp, let addr = cur.pointee.ifa_addr {
                let family = addr.pointee.sa_family
                if family == sa_family_t(AF_INET) {
                    var host = [UInt8](repeating: 0, count: Int(NI_MAXHOST))
                    let ok = host.withUnsafeMutableBytes { buf -> Bool in
                        guard let base = buf.baseAddress?.assumingMemoryBound(to: CChar.self) else { return false }
                        return getnameinfo(addr, socklen_t(MemoryLayout<sockaddr_in>.size), base, socklen_t(buf.count), nil, 0, NI_NUMERICHOST) == 0
                    }
                    if ok {
                        let slice = host.prefix { $0 != 0 }
                        let ip = String(decoding: slice, as: UTF8.self)
                        if !ip.hasPrefix("169.254."), !out.contains(ip) {
                            out.append(ip)
                        }
                    }
                }
            }
            ptr = cur.pointee.ifa_next
        }
        return out.isEmpty ? ["127.0.0.1"] : out
    }
}
#endif
