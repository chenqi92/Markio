import Foundation
#if canImport(Security)
import Security
#endif

/// 服务器的一张证书，拿来给人看。
public struct ServerCertificate: Hashable, Codable, Sendable {
    /// 整张证书的 SHA-256，写成 `AB:CD:…`，NAS 的后台上显示的就是它。
    public var fingerprint: String
    public var from: Date
    public var until: Date
    public var name: String
    /// 写给哪几个主机名的。
    public var hosts: [String]
    /// 公钥的散列。续期多半换证书不换公钥。
    package var key: String = ""

    public init(fingerprint: String, from: Date, until: Date, name: String, hosts: [String], key: String = "") {
        (self.fingerprint, self.from, self.until, self.name, self.hosts, self.key) = (fingerprint, from, until, name, hosts, key)
    }

    private enum CodingKeys: String, CodingKey {
        case fingerprint, from, until, name, hosts, key
    }

    /// 从整张 DER 证书拆出来。
    package static func of(der: Data, summaryName: String? = nil) -> (certificate: ServerCertificate, isSelfSigned: Bool) {
        let bytes = Array(der)
        let fingerprint = marked(Digest.sha256(der))
        let parsed = X509DER.parse(bytes)
        return (
            ServerCertificate(
                fingerprint: fingerprint,
                from: parsed.from,
                until: parsed.until,
                name: parsed.name.isEmpty ? (summaryName ?? "") : parsed.name,
                hosts: parsed.hosts,
                key: parsed.spki.isEmpty ? "" : Digest.hex(Data(parsed.spki)).uppercased()
            ),
            parsed.isSelfSigned
        )
    }

    #if canImport(Security)
    package static func of(_ cert: SecCertificate) -> (certificate: ServerCertificate, isSelfSigned: Bool) {
        let der = SecCertificateCopyData(cert) as Data
        let summary = SecCertificateCopySubjectSummary(cert) as String?
        return of(der: der, summaryName: summary)
    }
    #endif

    private static func marked(_ hash: [UInt8]) -> String {
        hash.map { String(format: "%02X", $0) }.joined(separator: ":")
    }
}

/// 系统不信对面的证书，连接已经断开，账号密码都没有发出去。认不认由人定，认了用 `Library.trust`。
public struct CertificateQuestion: Hashable, Sendable {
    public var host: String
    public var port: Int
    public var now: ServerCertificate
    /// 以前认的那一张。有它就是换了证书，新旧要并排给人看。
    public var known: ServerCertificate?
    /// 系统为什么不信。
    public var reasons: [String]

    public init(host: String, port: Int, now: ServerCertificate, known: ServerCertificate?, reasons: [String]) {
        (self.host, self.port, self.now, self.known, self.reasons) = (host, port, now, known, reasons)
    }

    public var isChanged: Bool { known != nil }

    /// 主机加端口，默认的端口不写。
    public var address: String { port == 443 ? host : "\(host):\(port)" }
}

/// 人点过头的证书，照主机加端口记着，存成 `home` 里的一个小文件。只在系统不信的时候才用得上。
package final class Vouched: @unchecked Sendable {
    struct Voucher: Codable, Sendable {
        var fingerprint: String
        var key: String
        var from: Date
        var until: Date
        var name: String
        var hosts: [String]
        /// 人点过头的。不是的话，是系统信过的那一张：以后忽然不信了，才知道是换过的。
        var isAsked: Bool

        var shown: ServerCertificate {
            ServerCertificate(fingerprint: fingerprint, from: from, until: until, name: name, hosts: hosts, key: key)
        }
    }

    private static let book = "certificates.json"
    private let home: URL
    private let lock = NSLock()
    private var all: [String: Voucher]?

    package init(_ home: URL) { self.home = home }

    private func loaded() -> [String: Voucher] {
        if let all { return all }
        let file = home.appending(path: Self.book)
        if let data = try? Data(contentsOf: file),
           let decoded = try? JSONDecoder().decode([String: Voucher].self, from: data) {
            all = decoded
            return decoded
        }
        all = [:]
        return [:]
    }

    private static func at(_ host: String, _ port: Int) -> String {
        let clean = host.trimmingCharacters(in: CharacterSet(charactersIn: "[]")).lowercased()
        return "\(clean):\(port)"
    }

    private func put(_ at: String, _ one: ServerCertificate, isAsked: Bool) {
        var map = loaded()
        map[at] = Voucher(fingerprint: one.fingerprint, key: one.key, from: one.from, until: one.until, name: one.name, hosts: one.hosts, isAsked: isAsked)
        all = map
        save(map)
    }

    private func save(_ map: [String: Voucher]) {
        do {
            try FileManager.default.createDirectory(at: home, withIntermediateDirectories: true)
            let data = try JSONEncoder().encode(map)
            try Folder(home).overwrite(data, at: Self.book)
        } catch {
            // 写不进去的，这次打开期间还记得。
        }
    }

    #if canImport(Security)
    /// 这一张放不放行。放行的返回空的，不放行的返回要问人的。
    package func judge(host: String, port: Int, trust: SecTrust, anchors: [SecCertificate]? = nil) -> CertificateQuestion? {
        guard let chain = SecTrustCopyCertificateChain(trust) as? [SecCertificate], let leaf = chain.first else {
            return CertificateQuestion(
                host: host, port: port,
                now: ServerCertificate(fingerprint: "", from: .distantPast, until: .distantPast, name: host, hosts: []),
                known: nil, reasons: ["服务器的证书看不懂"]
            )
        }
        let sslPolicy = SecPolicyCreateSSL(true, host.trimmingCharacters(in: CharacterSet(charactersIn: "[]")) as CFString)
        SecTrustSetPolicies(trust, sslPolicy)
        if let anchors {
            SecTrustSetAnchorCertificates(trust, anchors as CFArray)
            SecTrustSetAnchorCertificatesOnly(trust, true)
        }
        var cfError: CFError?
        let isSystemTrusted = SecTrustEvaluateWithError(trust, &cfError)
        let (cert, isSelfSigned) = ServerCertificate.of(leaf)

        // 判断是不是链本身系统不认（去掉主机名检查再看一次基础 X509 链）。
        var isUntrustedChain = false
        if !isSystemTrusted, !isSelfSigned {
            var copyTrust: SecTrust?
            let basic = SecPolicyCreateBasicX509()
            if SecTrustCreateWithCertificates(chain as CFArray, basic, &copyTrust) == errSecSuccess, let copyTrust {
                if let anchors {
                    SecTrustSetAnchorCertificates(copyTrust, anchors as CFArray)
                    SecTrustSetAnchorCertificatesOnly(copyTrust, true)
                }
                var chainErr: CFError?
                let basicOK = SecTrustEvaluateWithError(copyTrust, &chainErr)
                let nowSec = Date.now.timeIntervalSinceReferenceDate
                let dateOK = nowSec > cert.from.timeIntervalSinceReferenceDate && nowSec < cert.until.timeIntervalSinceReferenceDate
                if !basicOK && dateOK { isUntrustedChain = true }
            }
        }
        let hasHostMismatch = !isSystemTrusted && !Self.matchesHost(host, certificate: cert)
        return judge(
            host: host, port: port, certificate: cert,
            isSystemTrusted: isSystemTrusted, isSelfSigned: isSelfSigned,
            hasHostMismatch: hasHostMismatch, isUntrustedChain: isUntrustedChain
        )
    }
    #endif

    package func judge(
        host: String, port: Int, certificate now: ServerCertificate,
        isSystemTrusted: Bool, isSelfSigned: Bool, hasHostMismatch: Bool, isUntrustedChain: Bool,
        atTime: Date = .now
    ) -> CertificateQuestion? {
        let key = Self.at(host, port)
        return lock.withLock {
            let known = loaded()[key]
            if isSystemTrusted {
                if known?.isAsked != false || known?.fingerprint != now.fingerprint {
                    put(key, now, isAsked: false)
                }
                return nil
            }
            if let known, known.isAsked {
                if known.fingerprint == now.fingerprint { return nil }
                if !known.key.isEmpty, known.key == now.key {
                    put(key, now, isAsked: true)
                    return nil
                }
            }
            // 系统信过的同一张，现在过期了，不算换。
            let old = known?.fingerprint == now.fingerprint ? nil : known?.shown
            let reasons = Self.why(
                now, atTime: atTime, isSelfSigned: isSelfSigned,
                hasHostMismatch: hasHostMismatch, isUntrustedChain: isUntrustedChain
            )
            return CertificateQuestion(host: host, port: port, now: now, known: old, reasons: reasons)
        }
    }

    private static func why(
        _ one: ServerCertificate, atTime: Date, isSelfSigned: Bool,
        hasHostMismatch: Bool, isUntrustedChain: Bool
    ) -> [String] {
        var out = [String]()
        let nowRef = atTime.timeIntervalSinceReferenceDate
        if nowRef > one.until.timeIntervalSinceReferenceDate {
            out.append("已经过期")
        } else if nowRef < one.from.timeIntervalSinceReferenceDate {
            out.append("还没到开始用的时候")
        }
        if hasHostMismatch { out.append("不是写给这个主机名的") }
        if isSelfSigned {
            out.append("是它自己签的")
        } else if isUntrustedChain {
            out.append("签发它的机构系统不认")
        }
        return out
    }

    static func matchesHost(_ rawHost: String, certificate: ServerCertificate) -> Bool {
        let host = rawHost.trimmingCharacters(in: CharacterSet(charactersIn: "[]")).lowercased()
        let candidates = certificate.hosts.isEmpty ? (certificate.name.isEmpty ? [] : [certificate.name]) : certificate.hosts
        let isIP = host.contains(":") || host.split(separator: ".").count == 4 && host.allSatisfy { $0.isNumber || $0 == "." }
        for entry in candidates {
            let pattern = entry.trimmingCharacters(in: CharacterSet(charactersIn: "[]")).lowercased()
            if pattern == host { return true }
            if !isIP, pattern.hasPrefix("*.") {
                let suffix = pattern.dropFirst(1) // ".example.com"
                if host.hasSuffix(suffix) {
                    let prefix = host.dropLast(suffix.count)
                    if !prefix.isEmpty, !prefix.contains(".") { return true }
                }
            }
        }
        return false
    }

    /// 就认这一张。
    package func accept(_ question: CertificateQuestion) {
        lock.withLock { put(Self.at(question.host, question.port), question.now, isAsked: true) }
    }

    /// 没有哪一处还连着它了。
    package func forget(host: String, port: Int) {
        lock.withLock {
            var map = loaded()
            if map.removeValue(forKey: Self.at(host, port)) != nil {
                all = map
                save(map)
            }
        }
    }

    /// 自己填地址的几种才让人认。几家固定的，证书不对就是真的有问题。
    package static func mayAsk(_ origin: Place.Origin) -> Bool {
        switch origin {
        case .webdav, .s3: true
        case let .git(git):
            if let read = GitAddress(git.address), !read.host.isEmpty {
                !GitHost.isPublic(read.host)
            } else {
                false
            }
        case .folder, .onedrive, .dropbox, .baidu, .alipan, .peer: false
        }
    }

    /// 这一处来源连的是哪台主机的哪个端口。
    package static func door(of origin: Place.Origin) -> (host: String, port: Int)? {
        let url: URL? = switch origin {
        case let .webdav(address, _): address
        case let .s3(endpoint, _, _, _, _): endpoint
        case let .git(git): GitAddress(git.address).flatMap { URL(string: $0.address) }
        case .folder, .onedrive, .dropbox, .baidu, .alipan, .peer: nil
        }
        guard let url, url.scheme?.lowercased() == "https", let host = url.host, !host.isEmpty else { return nil }
        return (host, url.port ?? 443)
    }
}

// MARK: - X.509 ASN.1 DER 解析

private enum X509DER {
    struct Parsed {
        var from: Date = .distantPast
        var until: Date = .distantPast
        var name: String = ""
        var hosts: [String] = []
        var spki: [UInt8] = []
        var isSelfSigned = false
    }

    private struct Node {
        var tag: UInt8
        var fullRange: Range<Int>
        var valueRange: Range<Int>
    }

    private static func readNode(_ bytes: [UInt8], at index: inout Int, end: Int) -> Node? {
        guard index + 2 <= end else { return nil }
        let start = index
        let tag = bytes[index]
        index += 1
        let firstLen = Int(bytes[index])
        index += 1
        var length = 0
        if firstLen & 0x80 == 0 {
            length = firstLen
        } else {
            let count = firstLen & 0x7F
            guard count > 0, count <= 4, index + count <= end else { return nil }
            for _ in 0..<count {
                length = (length << 8) | Int(bytes[index])
                index += 1
            }
        }
        guard length >= 0, index + length <= end else { return nil }
        let valStart = index
        index += length
        return Node(tag: tag, fullRange: start..<index, valueRange: valStart..<index)
    }

    static func parse(_ bytes: [UInt8]) -> Parsed {
        var out = Parsed()
        var topIdx = 0
        guard let certSeq = readNode(bytes, at: &topIdx, end: bytes.count), certSeq.tag == 0x30 else { return out }
        var certIdx = certSeq.valueRange.lowerBound
        guard let tbs = readNode(bytes, at: &certIdx, end: certSeq.valueRange.upperBound), tbs.tag == 0x30 else { return out }

        var idx = tbs.valueRange.lowerBound
        let tbsEnd = tbs.valueRange.upperBound
        guard var node = readNode(bytes, at: &idx, end: tbsEnd) else { return out }
        // Optional [0] EXPLICIT version
        if node.tag == 0xA0 {
            guard let serial = readNode(bytes, at: &idx, end: tbsEnd) else { return out }
            node = serial
        }
        // signatureAlgorithm
        guard readNode(bytes, at: &idx, end: tbsEnd) != nil else { return out }
        // issuer
        guard let issuer = readNode(bytes, at: &idx, end: tbsEnd) else { return out }
        // validity
        guard let validity = readNode(bytes, at: &idx, end: tbsEnd), validity.tag == 0x30 else { return out }
        var valIdx = validity.valueRange.lowerBound
        if let nb = readNode(bytes, at: &valIdx, end: validity.valueRange.upperBound),
           let from = parseTime(bytes, nb) {
            out.from = from
        }
        if let na = readNode(bytes, at: &valIdx, end: validity.valueRange.upperBound),
           let until = parseTime(bytes, na) {
            out.until = until
        }
        // subject
        guard let subject = readNode(bytes, at: &idx, end: tbsEnd) else { return out }
        out.isSelfSigned = Array(bytes[issuer.fullRange]) == Array(bytes[subject.fullRange])
        out.name = parseCommonName(bytes, subject.valueRange)

        // subjectPublicKeyInfo
        guard let spki = readNode(bytes, at: &idx, end: tbsEnd), spki.tag == 0x30 else { return out }
        out.spki = Array(bytes[spki.fullRange])

        // Optional issuerUniqueID [1], subjectUniqueID [2], extensions [3]
        while idx < tbsEnd, let extra = readNode(bytes, at: &idx, end: tbsEnd) {
            if extra.tag == 0xA3 {
                out.hosts = parseSAN(bytes, extra.valueRange)
            }
        }
        return out
    }

    private static func parseTime(_ bytes: [UInt8], _ node: Node) -> Date? {
        guard let text = String(bytes: bytes[node.valueRange], encoding: .ascii) else { return nil }
        let digits = Array(text)
        if node.tag == 0x17, digits.count >= 12 {
            // UTCTime: YYMMDDHHMMSSZ
            guard let yy = Int(String(digits[0..<2])),
                  let mm = Int(String(digits[2..<4])),
                  let dd = Int(String(digits[4..<6])),
                  let hh = Int(String(digits[6..<8])),
                  let mi = Int(String(digits[8..<10])),
                  let ss = Int(String(digits[10..<12]))
            else { return nil }
            let year = yy >= 50 ? 1900 + yy : 2000 + yy
            return DateComponents(calendar: .utc, year: year, month: mm, day: dd, hour: hh, minute: mi, second: ss).date
        } else if node.tag == 0x18, digits.count >= 14 {
            // GeneralizedTime: YYYYMMDDHHMMSSZ
            guard let year = Int(String(digits[0..<4])),
                  let mm = Int(String(digits[4..<6])),
                  let dd = Int(String(digits[6..<8])),
                  let hh = Int(String(digits[8..<10])),
                  let mi = Int(String(digits[10..<12])),
                  let ss = Int(String(digits[12..<14]))
            else { return nil }
            return DateComponents(calendar: .utc, year: year, month: mm, day: dd, hour: hh, minute: mi, second: ss).date
        }
        return nil
    }

    /// OID 2.5.4.3 (CommonName) = [0x55, 0x04, 0x03]
    private static let cnOID: [UInt8] = [0x55, 0x04, 0x03]
    /// OID 2.5.29.17 (SubjectAltName) = [0x55, 0x1D, 0x11]
    private static let sanOID: [UInt8] = [0x55, 0x1D, 0x11]

    private static func parseCommonName(_ bytes: [UInt8], _ range: Range<Int>) -> String {
        var idx = range.lowerBound
        var fallback = ""
        while idx < range.upperBound, let rdnSet = readNode(bytes, at: &idx, end: range.upperBound) {
            var setIdx = rdnSet.valueRange.lowerBound
            while setIdx < rdnSet.valueRange.upperBound, let attrSeq = readNode(bytes, at: &setIdx, end: rdnSet.valueRange.upperBound) {
                var aIdx = attrSeq.valueRange.lowerBound
                guard let oid = readNode(bytes, at: &aIdx, end: attrSeq.valueRange.upperBound), oid.tag == 0x06,
                      let val = readNode(bytes, at: &aIdx, end: attrSeq.valueRange.upperBound)
                else { continue }
                let str = decodeASN1String(bytes, val)
                if Array(bytes[oid.valueRange]) == cnOID, !str.isEmpty { return str }
                if fallback.isEmpty, !str.isEmpty { fallback = str }
            }
        }
        return fallback
    }

    private static func decodeASN1String(_ bytes: [UInt8], _ node: Node) -> String {
        let slice = Array(bytes[node.valueRange])
        if node.tag == 0x1E {
            // BMPString (UTF-16BE)
            var units = [UInt16]()
            var i = 0
            while i + 1 < slice.count {
                units.append((UInt16(slice[i]) << 8) | UInt16(slice[i + 1]))
                i += 2
            }
            return String(utf16CodeUnits: units, count: units.count)
        }
        return String(decoding: slice, as: UTF8.self)
    }

    private static func parseSAN(_ bytes: [UInt8], _ extContainer: Range<Int>) -> [String] {
        var cIdx = extContainer.lowerBound
        guard let extSeq = readNode(bytes, at: &cIdx, end: extContainer.upperBound), extSeq.tag == 0x30 else { return [] }
        var idx = extSeq.valueRange.lowerBound
        var hosts = [String]()
        var seen = Set<String>()
        while idx < extSeq.valueRange.upperBound, let ext = readNode(bytes, at: &idx, end: extSeq.valueRange.upperBound), ext.tag == 0x30 {
            var eIdx = ext.valueRange.lowerBound
            guard let oid = readNode(bytes, at: &eIdx, end: ext.valueRange.upperBound), oid.tag == 0x06 else { continue }
            guard Array(bytes[oid.valueRange]) == sanOID else { continue }
            var next = readNode(bytes, at: &eIdx, end: ext.valueRange.upperBound)
            if next?.tag == 0x01 { next = readNode(bytes, at: &eIdx, end: ext.valueRange.upperBound) }
            guard let octet = next, octet.tag == 0x04 else { continue }
            var oIdx = octet.valueRange.lowerBound
            guard let namesSeq = readNode(bytes, at: &oIdx, end: octet.valueRange.upperBound), namesSeq.tag == 0x30 else { continue }
            var nIdx = namesSeq.valueRange.lowerBound
            while nIdx < namesSeq.valueRange.upperBound, let gn = readNode(bytes, at: &nIdx, end: namesSeq.valueRange.upperBound) {
                if gn.tag == 0x82 {
                    // dNSName [2]
                    let dns = String(decoding: bytes[gn.valueRange], as: UTF8.self)
                    if !dns.isEmpty, seen.insert(dns).inserted { hosts.append(dns) }
                } else if gn.tag == 0x87 {
                    // iPAddress [7]
                    let raw = Array(bytes[gn.valueRange])
                    if raw.count == 4 {
                        let ip = "\(raw[0]).\(raw[1]).\(raw[2]).\(raw[3])"
                        if seen.insert(ip).inserted { hosts.append(ip) }
                    } else if raw.count == 16 {
                        var groups = [String]()
                        for g in 0..<8 {
                            let v = (UInt16(raw[g * 2]) << 8) | UInt16(raw[g * 2 + 1])
                            groups.append(String(v, radix: 16))
                        }
                        let ip = groups.joined(separator: ":")
                        if seen.insert(ip).inserted { hosts.append(ip) }
                    }
                }
            }
        }
        return hosts
    }
}
