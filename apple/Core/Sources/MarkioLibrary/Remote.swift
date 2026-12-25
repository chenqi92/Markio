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
    /// 对面算好的内容散列，信得过的才给：和 `Remote.hash(of:)` 算的一样就不用取。只在这一趟里用，不进账本。
    var hash: String? = nil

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
    /// 没列成的文件夹。
    var closed: Set<String> = []
    /// 该看的都看到了，`unseen` 里只有说好不碰的：链接、快捷方式、名字放不下的。
    var isWhole = false
    /// 名字只差大小写的是同一个。
    var isCaseBlind = false

    func why(_ path: String) -> String? {
        if !isCaseBlind {
            return unseen.first { $0.key.isEmpty || path == $0.key || path.hasPrefix($0.key + "/") }?.value
        }
        let target = path.precomposedStringWithCanonicalMapping.uppercased()
        return unseen.first { key, _ in
            if key.isEmpty { return true }
            let hidden = key.precomposedStringWithCanonicalMapping.uppercased()
            return target == hidden || target.hasPrefix(hidden + "/")
        }?.value
    }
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
    /// 连上以后才知道的、补全了的来源，名单里记这一份。
    var settled: Place.Origin? { get }
    /// 拿不到、看不懂都要报错，绝不能给一份空的。
    func list() async throws -> RemoteListing
    /// `listed` 是列目录时看到的那一版，对得上就不用再问。
    func read(_ path: String, listed: RemoteVersion?) async throws -> (Data, RemoteVersion)
    /// 单独问一个。没有就是空的。
    func look(_ path: String) async throws -> RemoteVersion?
    /// `over` 是要盖掉的那一版，空的是新建。报 `Refused` 以外的错时，写成没写成都有可能。
    func write(_ data: Data, to path: String, over old: RemoteVersion?, _ traits: RemoteTraits) async throws -> RemoteVersion
    func remove(_ path: String, _ version: RemoteVersion, _ traits: RemoteTraits) async throws
    @discardableResult
    func move(_ from: String, to: String, _ version: RemoteVersion, _ traits: RemoteTraits) async throws -> RemoteVersion
    /// 目录、问到了哪里这些记在账本里，下次不用从头问。
    func use(_ ledger: Ledger, isWriting: Bool) throws
    /// 文件要么整个在，要么不在，取来的也核对过：不会有只传了一半的。
    var isExact: Bool { get }
    /// 两个位置上的标记一样，就是同一份内容：挪过地方的不用取也认得出。
    var hasOwnTags: Bool { get }
    /// 名字只差大小写的，放不下两个。
    var isCaseBlind: Bool { get }
    /// 文件夹那一段照对面已经有的大小写写。
    func spell(_ path: String) -> String
    /// 这个文件不能传的原因，不用读内容就知道。
    func objection(_ path: String, _ size: Int) -> Trouble?
    /// 照对面的办法算出来的散列。不会算的是空的。
    func hash(of data: Data) -> String?
}

extension Remote {
    func recall(_: RemoteTraits) {}
    var settled: Place.Origin? { nil }
    func use(_: Ledger, isWriting _: Bool) throws {}
    var isExact: Bool { false }
    var hasOwnTags: Bool { false }
    var isCaseBlind: Bool { false }
    func spell(_ path: String) -> String { path }
    func objection(_: String, _: Int) -> Trouble? { nil }
    func hash(of _: Data) -> String? { nil }
}

/// 攒着的那一种。`write`、`remove`、`move` 只放进篮子，版本当场就知道；`submit` 才真的写过去，要么全成，要么一样都没动。
///
/// 版本的标记是照内容算的：内容一样，标记就一样。
protocol Batching: Remote {
    /// 目录、规矩这些记在账本里，下次不用再问。
    func use(_ ledger: Ledger) throws
    /// 这一趟看到的是哪一次写完以后的样子。
    var head: String? { get }
    func tag(of data: Data) -> String
    /// 对面写明了不要的。已经在对面的照常同步。
    func ignores(_ path: String) -> Bool
    /// 这个文件不能推的原因，不用读内容就知道。
    func objection(_ path: String, _ size: Int) -> Trouble?
    /// 接下来要取哪些、照什么先后，好合在一起要。
    func expect(_ files: [RemoteFile])
    /// 篮子里攒了多少字节，和其中这个位置上的有多少。内容对面已经有的是零。
    var load: Int { get }
    func weight(_ path: String) -> Int
    func drop()
    /// 推过去。真要送出去的前一刻叫 `sending`，告诉它是哪个提交，它报错就不送了。对面明说整个不收的（没有权限、太大）报 `Refused`。
    func submit(_ sending: (_ id: String) throws -> Void) async throws -> GitVerdict
    /// `ids` 是以前推过、没听到回音的，都接在 `since` 后面。返回里面哪几个在对面现在的历史里，也就是其实推成了的。说不上来的是空值。
    func landed(_ ids: Set<String>, since: String?) async throws -> Set<String>?
    /// 推成了，从现在起照新的样子算。和记账放在一个事务里。
    func accept() throws
}

extension Batching {
    var isExact: Bool { true }
    var hasOwnTags: Bool { true }
    func use(_ ledger: Ledger, isWriting _: Bool) throws { try use(ledger) }
}

extension Place.Origin {
    /// 本机的、“文件”里的没有另一头。
    var server: URL? {
        switch self {
        case .folder, .onedrive, .dropbox, .baidu, .alipan: nil
        case let .webdav(address, _): address
        case let .peer(peer): peer.address
        case let .s3(endpoint, _, _, _, _): endpoint
        case let .git(repo): URL(string: repo.address)
        }
    }

    /// 是不是同一种来源。不是的，原来的密码不能跟过去。
    func isLike(_ other: Place.Origin) -> Bool {
        switch (self, other) {
        case (.folder, .folder), (.webdav, .webdav), (.s3, .s3), (.git, .git),
             (.onedrive, .onedrive), (.dropbox, .dropbox), (.baidu, .baidu), (.alipan, .alipan), (.peer, .peer):
            true
        default: false
        }
    }

    /// `key` 是令牌要换的，同一次登录得一直用同一个。
    func remote(secret: String, transport: any Transport, key: Key? = nil) throws -> (any Remote)? {
        switch self {
        case .folder: return nil
        case let .git(repo): return GitRemote(repo, key ?? Key(secret, SignIn(transport: transport)), transport)
        case let .onedrive(one): return OneDrive(one, key ?? Key(secret, SignIn(transport: transport)), transport)
        case let .dropbox(box): return Dropbox(box, key ?? Key(secret, SignIn(transport: transport)), transport)
        case let .baidu(bd): return BaiduRemote(bd, key ?? Key(secret, SignIn(transport: transport)), transport)
        case let .alipan(ali): return AlipanRemote(ali, key ?? Key(secret, SignIn(transport: transport)), transport)
        case let .peer(peer):
            if Grant(secret: secret) != nil { throw Tokens.elsewhere }
            return WebDAV(
                address: peer.address, user: "", password: "", transport: transport,
                customIdentity: "peer://\(peer.spki.lowercased())",
                peerTemplate: peer
            )
        case let .webdav(address, user):
            if Grant(secret: secret) != nil { throw Tokens.elsewhere }
            return WebDAV(address: address, user: user, password: secret, transport: transport)
        case let .s3(endpoint, region, bucket, prefix, keyID):
            if Grant(secret: secret) != nil { throw Tokens.elsewhere }
            return S3(endpoint: endpoint, region: region, bucket: bucket, prefix: prefix, keyID: keyID, secret: secret, transport: transport)
        }
    }
}
