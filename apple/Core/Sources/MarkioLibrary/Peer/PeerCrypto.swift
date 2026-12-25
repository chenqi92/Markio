import Foundation
#if canImport(Security)
import Security
#endif

/// 双向 TLS 六位数字短认证码（先承诺、后亮牌）与指纹计算。
public enum PeerSAS {
    /// 客户端先承诺：`SHA256("pair-v1" || spkiB || spkiA || Nb)`（小写十六进制）。
    public static func commit(clientSpki: Data, serverSpki: Data, clientNonce: Data) -> String {
        var input = Data("pair-v1".utf8)
        input.append(clientSpki)
        input.append(serverSpki)
        input.append(clientNonce)
        return hex(Digest.sha256(input))
    }

    /// 两边算同一个六位数字：`uint64_be(SHA256("pair-v1-code" || spkiA || spkiB || Na || Nb)[0..<8]) mod 1_000_000`。
    public static func code(serverSpki: Data, clientSpki: Data, serverNonce: Data, clientNonce: Data) -> String {
        var input = Data("pair-v1-code".utf8)
        input.append(serverSpki)
        input.append(clientSpki)
        input.append(serverNonce)
        input.append(clientNonce)
        let hash = Digest.sha256(input)
        var value: UInt64 = 0
        for i in 0..<8 { value = (value << 8) | UInt64(hash[i]) }
        return String(format: "%06llu", value % 1_000_000)
    }

    /// 公钥 SPKI 的 SHA-256（64 位小写十六进制）。
    public static func spkiFingerprint(_ spki: Data) -> String {
        hex(Digest.sha256(spki))
    }

    /// 给人看的分组六位码，如 `042 819`。
    public static func grouped(_ code: String) -> String {
        guard code.count == 6 else { return code }
        let mid = code.index(code.startIndex, offsetBy: 3)
        return "\(code[..<mid]) \(code[mid...])"
    }

    /// 常量时间比对两串十六进制承诺，避免按字节早退。
    public static func constantTimeEquals(_ a: String, _ b: String) -> Bool {
        let ab = Array(a.lowercased().utf8), bb = Array(b.lowercased().utf8)
        guard ab.count == bb.count, !ab.isEmpty else { return false }
        var diff: UInt8 = 0
        for i in 0..<ab.count { diff |= ab[i] ^ bb[i] }
        return diff == 0
    }

    public static func randomNonce() -> Data {
        var gen = SystemRandomNumberGenerator()
        return Data((0..<32).map { _ in UInt8.random(in: .min ... .max, using: &gen) })
    }

    public static func hex(_ bytes: [UInt8]) -> String {
        let digits = Array("0123456789abcdef".utf8)
        var out = [UInt8]()
        out.reserveCapacity(bytes.count * 2)
        for b in bytes {
            out.append(digits[Int(b >> 4)])
            out.append(digits[Int(b & 0x0F)])
        }
        return String(decoding: out, as: UTF8.self)
    }

    public static func fromHex(_ text: String) -> Data? {
        let clean = text.trimmingCharacters(in: .whitespacesAndNewlines)
        guard clean.count % 2 == 0 else { return nil }
        let bytes = Array(clean.utf8)
        var out = [UInt8]()
        out.reserveCapacity(bytes.count / 2)
        func nibble(_ u: UInt8) -> UInt8? {
            switch u {
            case 0x30...0x39: u - 0x30
            case 0x41...0x46: u - 0x41 + 10
            case 0x61...0x66: u - 0x61 + 10
            default: nil
            }
        }
        for i in stride(from: 0, to: bytes.count, by: 2) {
            guard let hi = nibble(bytes[i]), let lo = nibble(bytes[i + 1]) else { return nil }
            out.append((hi << 4) | lo)
        }
        return Data(out)
    }
}

/// 扫码或粘链接连接：`com.welape.markio://connect?kind=…`。
public enum ConnectLink: Sendable, Equatable {
    case peer(host: String, spki: String, ticket: String)
    case webdav(address: String, user: String)

    public static let scheme = "com.welape.markio"

    public var urlString: String {
        switch self {
        case let .peer(host, spki, ticket):
            var fields = [("kind", "peer"), ("host", host), ("spki", spki.lowercased())]
            if !ticket.isEmpty { fields.append(("ticket", ticket)) }
            return "\(Self.scheme)://connect?\(Tokens.form(fields))"
        case let .webdav(address, user):
            var fields = [("kind", "webdav"), ("url", address)]
            if !user.isEmpty { fields.append(("user", user)) }
            return "\(Self.scheme)://connect?\(Tokens.form(fields))"
        }
    }

    public static func parse(_ raw: String) -> ConnectLink? {
        let trimmed = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        guard let comps = URLComponents(string: trimmed),
              comps.scheme?.lowercased() == scheme,
              comps.host?.lowercased() == "connect"
        else { return nil }
        var map = [String: String]()
        for item in comps.queryItems ?? [] {
            if let value = item.value { map[item.name] = value }
        }
        switch map["kind"] {
        case "peer":
            guard let host = map["host"]?.trimmingCharacters(in: .whitespacesAndNewlines),
                  isValidHostPort(host),
                  let spki = map["spki"]?.trimmingCharacters(in: .whitespacesAndNewlines).lowercased(),
                  spki.count == 64,
                  PeerSAS.fromHex(spki)?.count == 32
            else { return nil }
            return .peer(host: host, spki: spki, ticket: map["ticket"] ?? "")
        case "webdav":
            guard let addr = map["url"]?.trimmingCharacters(in: .whitespacesAndNewlines),
                  let url = URL(string: addr),
                  let urlScheme = url.scheme?.lowercased(),
                  urlScheme == "http" || urlScheme == "https",
                  let urlHost = url.host(percentEncoded: false), !urlHost.isEmpty,
                  url.user(percentEncoded: true) == nil,
                  url.password(percentEncoded: true) == nil
            else { return nil }
            return .webdav(address: addr, user: map["user"] ?? "")
        default:
            return nil
        }
    }

    public static func isValidHostPort(_ text: String) -> Bool {
        guard let probe = URL(string: "https://\(text)"),
              let host = probe.host(percentEncoded: false), !host.isEmpty,
              let port = probe.port, 1...65535 ~= port,
              probe.path.isEmpty, probe.user() == nil, probe.password() == nil
        else { return false }
        return true
    }
}

#if canImport(Security)
/// 这台设备自己的 ECDSA P-256 密钥与自签名 X.509v3 证书，全在内存拼成 `SecIdentity`，不弹系统钥匙串提示。
package final class DeviceIdentity: @unchecked Sendable {
    /// P-256 非压缩公钥的标准 ASN.1 SubjectPublicKeyInfo 头（26 字节）+ 65 字节 `04 || X || Y` = 91 字节。
    package static let p256SpkiHeader: [UInt8] = [
        0x30, 0x59, 0x30, 0x13,
        0x06, 0x07, 0x2A, 0x86, 0x48, 0xCE, 0x3D, 0x02, 0x01,
        0x06, 0x08, 0x2A, 0x86, 0x48, 0xCE, 0x3D, 0x03, 0x01, 0x07,
        0x03, 0x42, 0x00,
    ]

    package let privateKey: SecKey
    package let certificate: SecCertificate
    package let identity: SecIdentity
    package let certificateDER: Data
    package let spki: Data
    package let spkiHex: String

    private init(privateKey: SecKey, certificate: SecCertificate, identity: SecIdentity, certificateDER: Data, spki: Data) {
        self.privateKey = privateKey
        self.certificate = certificate
        self.identity = identity
        self.certificateDER = certificateDER
        self.spki = spki
        self.spkiHex = PeerSAS.spkiFingerprint(spki)
    }

    package static func loadOrCreate(in home: URL) throws -> DeviceIdentity {
        let dir = home.appending(path: "peer", directoryHint: .isDirectory)
        let keyURL = dir.appending(path: "device-key.raw")
        let certURL = dir.appending(path: "device-cert.der")
        if let rawKey = try? Data(contentsOf: keyURL),
           let certDER = try? Data(contentsOf: certURL),
           let loaded = try? restore(rawKey: rawKey, certDER: certDER) {
            return loaded
        }
        let created = try generate()
        try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        if let rawKey = SecKeyCopyExternalRepresentation(created.privateKey, nil) as Data? {
            try rawKey.write(to: keyURL, options: .atomic)
            try? FileManager.default.setAttributes([.posixPermissions: 0o600], ofItemAtPath: keyURL.path(percentEncoded: false))
        }
        try created.certificateDER.write(to: certURL, options: .atomic)
        return created
    }

    package static func generate(commonName: String = "Markio Device") throws -> DeviceIdentity {
        let attrs: [String: Any] = [
            kSecAttrKeyType as String: kSecAttrKeyTypeECSECPrimeRandom,
            kSecAttrKeySizeInBits as String: 256,
        ]
        var error: Unmanaged<CFError>?
        guard let priv = SecKeyCreateRandomKey(attrs as CFDictionary, &error) else {
            throw Trouble(.other, "生成设备密钥失败")
        }
        guard let pub = SecKeyCopyPublicKey(priv),
              let rawPub = SecKeyCopyExternalRepresentation(pub, nil) as Data?,
              rawPub.count == 65
        else {
            throw Trouble(.other, "导出设备公钥失败")
        }
        let spkiBytes = p256SpkiHeader + Array(rawPub)
        let alg = der(0x30, [0x06, 0x08, 0x2A, 0x86, 0x48, 0xCE, 0x3D, 0x04, 0x03, 0x02])
        let dn = der(0x30, der(0x31, der(0x30, [0x06, 0x03, 0x55, 0x04, 0x03] + der(0x0C, Array(commonName.utf8)))))
        let validity = der(0x30, der(0x17, Array("250101000000Z".utf8)) + der(0x17, Array("361231235959Z".utf8)))
        var serial = Array(PeerSAS.randomNonce().prefix(16))
        serial[0] &= 0x7F
        if serial[0] == 0 { serial[0] = 0x01 }
        let bc = der(0x30, [0x06, 0x03, 0x55, 0x1D, 0x13, 0x04, 0x02, 0x30, 0x00])
        let ku = der(0x30, [0x06, 0x03, 0x55, 0x1D, 0x0F, 0x01, 0x01, 0xFF, 0x04, 0x04, 0x03, 0x02, 0x07, 0x80])
        let eku = der(0x30, [
            0x06, 0x03, 0x55, 0x1D, 0x25, 0x04, 0x16, 0x30, 0x14,
            0x06, 0x08, 0x2B, 0x06, 0x01, 0x05, 0x05, 0x07, 0x03, 0x01,
            0x06, 0x08, 0x2B, 0x06, 0x01, 0x05, 0x05, 0x07, 0x03, 0x02,
        ])
        let exts = der(0xA3, der(0x30, bc + ku + eku))
        let tbs = der(0x30, der(0xA0, [0x02, 0x01, 0x02]) + der(0x02, serial) + alg + dn + validity + dn + spkiBytes + exts)
        guard let sig = SecKeyCreateSignature(priv, .ecdsaSignatureMessageX962SHA256, Data(tbs) as CFData, &error) as Data? else {
            throw Trouble(.other, "签发设备证书失败")
        }
        let certDER = Data(der(0x30, tbs + alg + der(0x03, [0x00] + Array(sig))))
        guard let cert = SecCertificateCreateWithData(nil, certDER as CFData),
              let id = SecIdentityCreate(nil, cert, priv)
        else {
            throw Trouble(.other, "构造设备证书身份失败")
        }
        return DeviceIdentity(privateKey: priv, certificate: cert, identity: id, certificateDER: certDER, spki: Data(spkiBytes))
    }

    private static func restore(rawKey: Data, certDER: Data) throws -> DeviceIdentity {
        let attrs: [String: Any] = [
            kSecAttrKeyType as String: kSecAttrKeyTypeECSECPrimeRandom,
            kSecAttrKeyClass as String: kSecAttrKeyClassPrivate,
            kSecAttrKeySizeInBits as String: 256,
        ]
        guard let priv = SecKeyCreateWithData(rawKey as CFData, attrs as CFDictionary, nil),
              let cert = SecCertificateCreateWithData(nil, certDER as CFData),
              let spki = spkiFromCertificate(cert),
              let id = SecIdentityCreate(nil, cert, priv)
        else {
            throw Trouble(.other, "读取设备证书失败")
        }
        return DeviceIdentity(privateKey: priv, certificate: cert, identity: id, certificateDER: certDER, spki: spki)
    }

    package static func spkiFromCertificate(_ cert: SecCertificate) -> Data? {
        guard let key = SecCertificateCopyKey(cert),
              let raw = SecKeyCopyExternalRepresentation(key, nil) as Data?,
              raw.count == 65
        else { return nil }
        return Data(p256SpkiHeader) + raw
    }

    private static func der(_ tag: UInt8, _ body: [UInt8]) -> [UInt8] {
        let n = body.count
        if n < 128 { return [tag, UInt8(n)] + body }
        if n < 256 { return [tag, 0x81, UInt8(n)] + body }
        return [tag, 0x82, UInt8((n >> 8) & 0xFF), UInt8(n & 0xFF)] + body
    }
}
#endif
