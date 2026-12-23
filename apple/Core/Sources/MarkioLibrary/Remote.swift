import Foundation

/// 对面某个文件的一版。
struct RemoteVersion: Equatable, Sendable {
    /// 去掉引号外面 `W/` 的 ETag。
    var tag: String?
    var isWeak = false
    var size = -1
    var modified: Date?
    /// 内容再变，标记一定跟着变。只有时间和大小、又是十秒内写的，不敢这么说。
    var isSettled = false

    /// 说不清是哪一版，下次一定要读出来比。
    static let unknown = RemoteVersion()

    func same(as other: RemoteVersion) -> Bool {
        if let tag, let that = other.tag { return tag == that && (size < 0 || other.size < 0 || size == other.size) }
        return tag == other.tag && size >= 0 && size == other.size && modified != nil && modified == other.modified
    }

    /// 能放进 If-Match 的。
    var condition: String? { isWeak ? nil : tag }
}

struct RemoteFile: Sendable {
    var path: String
    var version: RemoteVersion
}

struct RemoteListing: Sendable {
    var files: [RemoteFile] = []
    /// 没列成的文件夹、说不清的文件。那里面的不能当成没有了。
    var unseen: [String: String] = [:]

    func why(_ path: String) -> String? { unseen.first { path == $0.key || path.hasPrefix($0.key + "/") }?.value }
}

/// 对面会什么，连接时实测出来的。
struct RemoteTraits: Codable, Equatable, Sendable {
    /// 写的时候认版本条件，两台设备同时写也只有一台写得进去。
    var guardsWrites = false
    var guardsRemoval = false
    var canMove = false
    /// 换名字时，新名字上已经有东西就不动。
    var guardsNewMove = false
    /// 换名字时，认得“新名字上还是这一版才换”。
    var guardsMove = false
    /// 写完给的标记和列目录时的一样，不用再问一遍。
    var tellsTag = false
    /// 有时要直接往原来的位置写，断了可能只剩前半截。
    var mayTear = false
    /// S3 的桶名要放在主机名里。
    var isHostStyle = false

    /// 能先写到旁边，再在对面核对过版本以后换上去。
    func canSwap(_ old: RemoteVersion?) -> Bool { canMove && (old == nil ? guardsNewMove : guardsMove && old?.condition != nil) }

    /// 盖掉 `old` 这一版的时候，别人插不进来。
    func guards(_ old: RemoteVersion?) -> Bool { canSwap(old) || guardsWrites && (old == nil || old?.condition != nil) }

    /// 写好的这一版，没看过它的人盖不掉、也删不掉。不然过一会儿还得回头看。
    func protects(_ version: RemoteVersion) -> Bool { version.condition != nil && guards(version) && guardsRemoval }
}

/// 写、删没成的原因里，引擎要分别对待的两种。其余的都是 `Trouble`。
enum Refused: Error {
    /// 那里已经不是说好的那一版了。
    case changed
    /// 对面说清楚了不收，东西肯定没写进去。
    case no(Trouble)
}

/// 同步的另一头。
protocol Remote: Sendable {
    /// 服务器、位置、账号拼在一起。变了就不能拿以前的记录来对。
    var identity: String { get }

    /// 连上试一遍。`writing` 是要不要连写也试。
    func probe(writing: Bool) async throws -> RemoteTraits
    /// 以前试出来的，这次直接用。
    func recall(_ traits: RemoteTraits)
    /// 拿不到、看不懂都要报错，绝不能给一份空的。
    func list() async throws -> RemoteListing
    /// `listed` 是列目录时看到的那一版，对得上就不用再问。
    func read(_ path: String, listed: RemoteVersion?) async throws -> (Data, RemoteVersion)
    /// 单独问一个。没有就是空的。
    func look(_ path: String) async throws -> RemoteVersion?
    /// `over` 是要盖掉的那一版，空的是新建。报 `Refused` 以外的错时，写成没写成都有可能。
    func write(_ data: Data, to path: String, over old: RemoteVersion?, _ traits: RemoteTraits) async throws -> RemoteVersion
    func remove(_ path: String, _ version: RemoteVersion, _ traits: RemoteTraits) async throws
    func move(_ from: String, to: String, _ version: RemoteVersion, _ traits: RemoteTraits) async throws
}

extension Remote {
    func recall(_: RemoteTraits) {}
}

extension Place.Origin {
    /// 本机的、“文件”里的没有另一头。
    var server: URL? {
        switch self {
        case .folder: nil
        case let .webdav(address, _): address
        case let .s3(endpoint, _, _, _, _): endpoint
        }
    }

    func remote(secret: String, transport: any Transport) -> (any Remote)? {
        switch self {
        case .folder: nil
        case let .webdav(address, user): WebDAV(address: address, user: user, password: secret, transport: transport)
        case let .s3(endpoint, region, bucket, prefix, keyID):
            S3(endpoint: endpoint, region: region, bucket: bucket, prefix: prefix, keyID: keyID, secret: secret, transport: transport)
        }
    }
}
