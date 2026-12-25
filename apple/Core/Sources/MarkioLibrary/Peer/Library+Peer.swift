import Foundation
#if canImport(Network) && canImport(Security)
import Network
import Security

/// 自己设备之间直连的正本开关、六位码配对与局域网发现。
extension Library {
    /// 打开这一处来源的正本直连服务。
    public func startPeerHost(for place: Place.ID, port: UInt16 = 0, advertiseBonjour: Bool = true) async throws -> PeerHostSnapshot {
        guard let about = places.first(where: { $0.id == place }) else { throw Self.unknown }
        if let running = peerServers[place] {
            running.updatePlaceName(about.name)
            return running.snapshot()
        }
        let identity = try wires.deviceIdentity()
        let targetFolder = try folder(place)
        let server = PeerServer(
            home: home,
            placeID: place,
            placeName: about.name,
            deviceName: device,
            folder: targetFolder,
            identity: identity,
            onChanged: { [weak self] in
                Task { try? await self?.survey(place) }
            }
        )
        try await server.start(preferredPort: port, advertiseBonjour: advertiseBonjour)
        peerServers[place] = server
        return server.snapshot()
    }

    public func stopPeerHost(for place: Place.ID) -> PeerHostSnapshot {
        peerServers.removeValue(forKey: place)?.stop()
        let saved = Array(PeerServer.loadPeers(home: home, placeID: place).values)
            .sorted { $0.added.timeIntervalSinceReferenceDate > $1.added.timeIntervalSinceReferenceDate }
        let spki = (try? wires.deviceIdentity().spkiHex) ?? ""
        return PeerHostSnapshot(isRunning: false, spki: spki, peers: saved)
    }

    public func peerHostStatus(for place: Place.ID) -> PeerHostSnapshot {
        if let running = peerServers[place] { return running.snapshot() }
        let saved = Array(PeerServer.loadPeers(home: home, placeID: place).values)
            .sorted { $0.added.timeIntervalSinceReferenceDate > $1.added.timeIntervalSinceReferenceDate }
        let spki = (try? wires.deviceIdentity().spkiHex) ?? ""
        return PeerHostSnapshot(isRunning: false, spki: spki, peers: saved)
    }

    public func openPeerPairing(for place: Place.ID, port: UInt16 = 0, advertiseBonjour: Bool = true) async throws -> PeerHostSnapshot {
        _ = try await startPeerHost(for: place, port: port, advertiseBonjour: advertiseBonjour)
        guard let server = peerServers[place] else { throw Self.unknown }
        return server.openPairing()
    }

    public func closePeerPairing(for place: Place.ID) -> PeerHostSnapshot {
        guard let server = peerServers[place] else { return peerHostStatus(for: place) }
        return server.closePairing()
    }

    public func approvePeerPairing(for place: Place.ID, session: String, matched: Bool) throws -> PeerHostSnapshot {
        guard let server = peerServers[place] else { throw Trouble(.notFound, "正本直连服务没有打开") }
        return try server.approvePairing(sessionID: session, matched: matched)
    }

    public func removePairedPeer(_ spki: String, for place: Place.ID) -> PeerHostSnapshot {
        if let server = peerServers[place] { return server.removePeer(spki: spki) }
        var map = PeerServer.loadPeers(home: home, placeID: place)
        map.removeValue(forKey: spki.lowercased())
        let url = home.appending(path: "peer/peers-\(place.uuidString).json")
        try? FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
        if let data = try? JSONEncoder().encode(Array(map.values)) {
            try? data.write(to: url, options: .atomic)
        }
        return peerHostStatus(for: place)
    }

    /// 连上另一台正本设备发起六位码承诺与亮牌，返回六位短码给用户核对。
    public func beginPeerPairing(host: String, expectedSpki: String? = nil, ticket: String = "") async throws -> PeerPairingSession {
        let cleanHost = host.trimmingCharacters(in: .whitespacesAndNewlines)
        guard ConnectLink.isValidHostPort(cleanHost),
              let commitURL = URL(string: "https://\(cleanHost)/pair/commit"),
              let revealURL = URL(string: "https://\(cleanHost)/pair/reveal")
        else {
            throw Trouble(.badServer, "要填对面的地址和端口，如 192.168.1.18:48721")
        }
        final class SpkiBox: @unchecked Sendable {
            private let lock = NSLock()
            private var data: Data?
            func set(_ d: Data) { lock.withLock { data = d } }
            func get() -> Data? { lock.withLock { data } }
        }
        let myIdentity = try wires.deviceIdentity()
        let spkiBox = SpkiBox()
        let web = Web(timeout: 15)
        web.peerClient = myIdentity
        web.serverSpkiRecorder = { spkiBox.set($0) }
        defer { web.close() }

        // 先发起一次 TLS 探针拿到对面握手证书的真实 SPKI，再把该 SPKI 算进承诺 C。
        _ = try? await web.send(HTTPRequest(method: "GET", url: URL(string: "https://\(cleanHost)/pair/status?session=probe")!))
        guard let serverSpki = spkiBox.get() else {
            throw Trouble(.offline, "连不上对面设备，确认两台在同一个局域网且正本已打开配对")
        }
        let serverSpkiHex = PeerSAS.spkiFingerprint(serverSpki)
        if let expected = expectedSpki, !expected.isEmpty, !PeerSAS.constantTimeEquals(serverSpkiHex, expected) {
            throw Trouble(.badServer, "对面的设备指纹和二维码里的不一致，已断开")
        }

        let nb = PeerSAS.randomNonce()
        let commit = PeerSAS.commit(clientSpki: myIdentity.spki, serverSpki: serverSpki, clientNonce: nb)
        var commitFields = [
            "\"commitment\":\(CloudJSON.quote(commit))",
            "\"device\":\(CloudJSON.quote(device))",
        ]
        if !ticket.isEmpty { commitFields.append("\"ticket\":\(CloudJSON.quote(ticket))") }
        let commitReply = try await web.send(HTTPRequest(
            method: "POST", url: commitURL,
            headers: ["Content-Type": "application/json", "Accept": "application/json"],
            body: Data("{\(commitFields.joined(separator: ","))}".utf8)
        ))
        if commitReply.status == 429 {
            let secs = CloudJSON.maybe(commitReply.body)?.number("retry_after") ?? 60
            throw Trouble(.busy, "配对核对失败次数太多，过 \(secs) 秒再试", wait: TimeInterval(secs))
        }
        if commitReply.status == 423 || commitReply.status == 410 || commitReply.status == 403 {
            let err = CloudJSON.maybe(commitReply.body)?.text("error") ?? ""
            throw Trouble(.noPermission, err == "ticket_expired" ? "二维码口令已过期，请在对面重新打开配对" : "对面还没有打开配对页")
        }
        guard commitReply.isDone else {
            throw Trouble(.badServer, "发起配对失败（\(commitReply.status)）")
        }
        let commitJSON = try CloudJSON.read(commitReply.body)
        guard let sessionID = commitJSON.text("session"), !sessionID.isEmpty,
              let naHex = commitJSON.text("nonce"),
              let na = PeerSAS.fromHex(naHex), na.count == 32
        else { throw CloudJSON.broken }

        let revealBody = "{\"session\":\(CloudJSON.quote(sessionID)),\"nonce\":\(CloudJSON.quote(PeerSAS.hex(Array(nb))))}"
        let revealReply = try await web.send(HTTPRequest(
            method: "POST", url: revealURL,
            headers: ["Content-Type": "application/json", "Accept": "application/json"],
            body: Data(revealBody.utf8)
        ))
        guard revealReply.isDone else {
            throw Trouble(.badServer, "亮牌核对未通过（\(revealReply.status)）")
        }

        let code = PeerSAS.code(serverSpki: serverSpki, clientSpki: myIdentity.spki, serverNonce: na, clientNonce: nb)
        return PeerPairingSession(
            host: cleanHost,
            session: sessionID,
            code: code,
            serverSpki: serverSpkiHex,
            remoteDevice: commitJSON.text("device") ?? "另一台设备",
            remotePlace: commitJSON.text("place") ?? ""
        )
    }

    /// 用户在客户端点“两边数字一样”（或“不一样”）。若一样，等正本端也点确认（最多 90 秒），返回可用来 `addRemote` 的 `Place.Peer`。
    public func confirmPeerPairing(_ pairing: PeerPairingSession, matched: Bool) async throws -> Place.Peer? {
        guard let confirmURL = URL(string: "https://\(pairing.host)/pair/confirm"),
              let statusURL = URL(string: "https://\(pairing.host)/pair/status?session=\(encoded(pairing.session))"),
              let davURL = URL(string: "https://\(pairing.host)/dav/")
        else { throw Trouble(.badServer, "配对地址无效") }

        let myIdentity = try wires.deviceIdentity()
        let web = Web(timeout: 15)
        web.peerClient = myIdentity
        web.pinnedServerSpki = pairing.serverSpki
        defer { web.close() }

        let body = "{\"session\":\(CloudJSON.quote(pairing.session)),\"matched\":\(matched ? "true" : "false")}"
        let reply = try await web.send(HTTPRequest(
            method: "POST", url: confirmURL,
            headers: ["Content-Type": "application/json", "Accept": "application/json"],
            body: Data(body.utf8)
        ))
        if !matched { return nil }
        guard reply.isDone else {
            throw Trouble(.badServer, "确认配对失败（\(reply.status)）")
        }
        var state = CloudJSON.maybe(reply.body)?.text("state") ?? "waiting"
        let deadline = ContinuousClock.now + .seconds(90)
        while state == "waiting" {
            try Task.checkCancellation()
            if (deadline - ContinuousClock.now).seconds <= 0 {
                throw Trouble(.slow, "等了太久，对面还没有点“两边数字一样”")
            }
            try await Task.sleep(for: .milliseconds(350))
            let poll = try await web.send(HTTPRequest(method: "GET", url: statusURL, headers: ["Accept": "application/json"]))
            guard poll.isDone else { throw Trouble(.badServer, "配对已中断") }
            state = CloudJSON.maybe(poll.body)?.text("state") ?? "rejected"
        }
        if state != "paired" {
            throw Trouble(.noPermission, "对面取消了配对")
        }
        return Place.Peer(address: davURL, spki: pairing.serverSpki, device: pairing.remoteDevice)
    }
}
#endif
