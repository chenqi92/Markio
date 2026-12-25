import Foundation
import MarkioText

public typealias DocID = UUID

/// 一处来源：一个文件夹，也许还和别处同步着。
public struct Place: Identifiable, Hashable, Codable, Sendable {
    public enum Origin: Hashable, Codable, Sendable {
        /// 就是这个文件夹：本机的、iCloud 云盘的、“文件”里别家网盘的。
        case folder
        case webdav(address: URL, user: String)
        case s3(endpoint: URL, region: String, bucket: String, prefix: String, keyID: String)
        case git(Git)
        case onedrive(OneDrive)
        case dropbox(Dropbox)
        case baidu(Baidu)
        case alipan(Alipan)
        case peer(Peer)

        /// 和别处同步着的，不只是这台设备上的一个文件夹。
        public var isRemote: Bool { self != .folder }

        /// 写的先攒着，停笔一会儿再一起推的。
        public var isBatched: Bool { if case .git = self { true } else { false } }

        /// 没有防覆盖写接口，只能收不能发。
        public var isAlwaysReadOnly: Bool {
            switch self {
            case .baidu, .alipan: true
            default: false
            }
        }

        /// 用不用得上登录换来的令牌。别的只会把它当成密码送出去。
        public var takesGrant: Bool {
            switch self {
            case .git, .onedrive, .dropbox, .baidu, .alipan: true
            case .folder, .webdav, .s3, .peer: false
            }
        }
    }

    /// 百度网盘里的一个文件夹（只读）。
    public struct Baidu: Hashable, Codable, Sendable {
        public var path: String
        public var account: String

        public init(path: String = "", account: String = "") {
            (self.path, self.account) = (path, account)
        }
    }

    /// 阿里云盘里的一个文件夹（只读）。
    public struct Alipan: Hashable, Codable, Sendable {
        public var id: String
        public var path: String
        public var drive: String

        public init(id: String = "", path: String = "", drive: String = "") {
            (self.id, self.path, self.drive) = (id, path, drive)
        }
    }

    /// 自己的另一台设备（双向 TLS + 六位码配对过的正本 WebDAV）。
    public struct Peer: Hashable, Codable, Sendable {
        public var address: URL
        /// 正本端设备公钥 SPKI 的 SHA-256（64 位小写十六进制）。换了局域网 IP 也还是同一处。
        public var spki: String
        public var device: String

        public init(address: URL, spki: String, device: String = "") {
            (self.address, self.spki, self.device) = (address, spki.lowercased(), device)
        }
    }

    /// OneDrive 里的一个文件夹。都空着的是整个盘，拿它去 `folders(in:secret:)` 往里挑。
    public struct OneDrive: Hashable, Codable, Sendable {
        /// 文件夹的编号，改了名、挪了地方也还是它。不给人看。
        public var id: String
        /// 在盘里的位置，给人看的。
        public var path: String
        /// 世纪互联的那一种，登录用 `Services.china`。
        public var isChina: Bool

        public init(id: String = "", path: String = "", isChina: Bool = false) {
            (self.id, self.path, self.isChina) = (id, path, isChina)
        }
    }

    /// Dropbox 里的一个文件夹。
    public struct Dropbox: Hashable, Codable, Sendable {
        /// 像 `/笔记`，空的是整个。
        public var path: String
        /// 是谁的，连上以后补上。
        public var account: String

        public init(path: String = "", account: String = "") {
            (self.path, self.account) = (path, account)
        }
    }

    /// Git 仓库里的一条分支。
    public struct Git: Hashable, Codable, Sendable {
        /// 怎么写都认：网页的地址、`git@` 开头的。连上以后换成走 https 的那一种。
        public var address: String
        /// 空的是默认的那一条，连上以后定下来。
        public var branch: String
        /// 只要仓库里的这个文件夹，空的是整个。
        public var folder: String
        /// 有的地方光有令牌不够，还要账号名。
        public var user: String
        /// 提交时写的名字和邮箱，空着就照账号名写一个。
        public var author: String
        public var mail: String

        public init(_ address: String, branch: String = "", folder: String = "", user: String = "", author: String = "", mail: String = "") {
            (self.address, self.branch, self.folder, self.user, self.author, self.mail) = (address, branch, folder, user, author, mail)
        }
    }

    public let id: UUID
    public var name: String
    public var origin: Origin
    /// 只看，不往原件写。
    public var isReadOnly: Bool
    /// 在这台设备上怎么同步。本机的文件夹用不上。
    public var habits: Habits

    public init(id: UUID = UUID(), name: String, origin: Origin, isReadOnly: Bool = false, habits: Habits = Habits()) {
        (self.id, self.name, self.origin, self.isReadOnly, self.habits) = (id, name, origin, isReadOnly, habits)
    }

    private enum CodingKeys: String, CodingKey {
        case id, name, origin, isReadOnly, habits
    }

    public init(from decoder: any Decoder) throws {
        let box = try decoder.container(keyedBy: CodingKeys.self)
        id = try box.decode(UUID.self, forKey: .id)
        name = try box.decode(String.self, forKey: .name)
        origin = try box.decode(Origin.self, forKey: .origin)
        isReadOnly = try box.decodeIfPresent(Bool.self, forKey: .isReadOnly) ?? false
        habits = try box.decodeIfPresent(Habits.self, forKey: .habits) ?? Habits()
    }
}

/// 一处来源这会儿怎么样。
public struct PlaceStatus: Hashable, Sendable {
    public var isSyncing = false
    public var isIndexing = false
    public var lastSynced: Date?
    /// 没同步成的原因。
    public var trouble: Trouble?
    /// 这一趟要做的不少，做到第几件了。几件小事一眨眼就完，不说。
    public var work: Work?
    /// 这台设备上还有几个文件没传出去：上次没同步成的，和攒着还没到推的时候的。
    public var unsent = 0
    /// 对面少了一大批，等人确认是不是真删了：确认之前两边都不删。
    public var held: [String] = []
    /// 对面不让写了（受保护的分支这类），它的原话。这时只收不发，点了再试才接着发。
    public var refused: String?
    /// 对面让歇一会儿（`busy`），到这个时候自己再试。
    public var until: Date?
    /// 还要歇几秒，一秒跳一次。不在歇着的是空的。
    public var left: Int?
    /// 系统不信对面的证书，等人看一眼。认了用 `Library.trust`。
    public var certificate: CertificateQuestion?
    /// 说好了只发的时候，对面多出来、改过、删掉的，都没有跟，和各自的原因。
    public var unfollowed: [Untouched] = []
    /// 还有几个附件没取到这台设备上。
    public var later = 0
    /// 对面有、这里不碰的，不算没同步成。
    public var untouched: [Untouched] = []

    /// 对面的一样东西，和为什么不碰它。
    public struct Untouched: Hashable, Sendable {
        public var path: String
        public var why: String

        public init(path: String, why: String) {
            (self.path, self.why) = (path, why)
        }
    }

    public struct Work: Hashable, Sendable {
        public var done: Int
        public var total: Int
    }

    public init() {}

    /// 还要歇几秒，不在歇着的是空的。到点了、还没开始试的那一下是零。
    public func seconds(_ now: Date = .now) -> Int? {
        guard let until else { return nil }
        let gap = ceil(until.timeIntervalSince(now))
        if gap < 0 { return 0 }
        if gap > Double(Int.max) { return Int.max }
        return Int(gap)
    }

    /// 没同步成的原因，照这一刻说：还要歇几秒是一直在变的。
    public func why(_ now: Date = .now) -> String? {
        switch seconds(now) {
        case nil: trouble?.message
        case 0?: "正要再试"
        case let left?: "过 \(left) 秒再试"
        }
    }

    /// 要不要人来管。密码不对、文件夹没了，等多久都好不了；连不上的多半过一会儿自己就好，一整天都没好才说。
    public func needsYou(_ now: Date = .now) -> Bool {
        switch trouble?.code {
        case .badCredentials, .notFound, .noPermission, .untrusted: true
        case .offline, .slow, .badServer: lastSynced.map { now.timeIntervalSince($0) > 86_400 } ?? true
        case .busy: lastSynced.map { now.timeIntervalSince($0) > 86_400 } ?? false
        default: false
        }
    }
}

/// 取附件取到了多少字节。`all` 是一共多少，对面没说的是空的。
public struct Fetched: Hashable, Sendable {
    public var done: Int
    public var all: Int?

    public init(done: Int, all: Int?) {
        (self.done, self.all) = (done, all)
    }
}

/// 换了地址以后，那里是不是还是原来那一处。
public struct Likeness: Hashable, Sendable {
    /// 就是它：以前说好的都还算。
    public var isSame: Bool
    /// 原来的 `known` 个文件里，那里找得到几个，`equal` 是连版本都一样的。
    public var found: Int
    public var known: Int
    public var equal: Int

    public init(isSame: Bool, found: Int, known: Int, equal: Int) {
        (self.isSame, self.found, self.known, self.equal) = (isSame, found, known, equal)
    }

    /// 多半指错了地方，先问一句。真换过去，两边会合到一起，谁也不删。
    public var isDoubtful: Bool { !isSame && found * 2 < known }
}

/// 文档颜色标记（写在属性 `color: red | orange | yellow | green | blue | gray` 里）。
public enum DocColor: String, Codable, CaseIterable, Hashable, Sendable {
    case red, orange, yellow, green, blue, gray

    public init?(tag: String?) {
        guard let raw = tag?.trimmingCharacters(in: .whitespacesAndNewlines).lowercased(), !raw.isEmpty else { return nil }
        self.init(rawValue: raw)
    }
}

/// 列表和书架上的一篇。
public struct DocCard: Identifiable, Hashable, Sendable {
    public var id: DocID
    public var place: Place.ID
    /// 在来源里的位置，用 `/` 隔开。
    public var path: String
    /// 标题，没有就是文件名。
    public var name: String
    /// 去掉标记的开头。
    public var excerpt: String
    public var modified: Date
    public var opened: Date?
    /// 去掉空白的字数。
    public var words: Int
    /// 合不上时留下的另一份，`original` 是原来那一篇。
    public var original: DocID?
    /// 属性里的 `order`，自己排先后时用。
    public var order: Int?
    /// 属性里 `pinned: true` 的钉在最前。
    public var isPinned: Bool
    /// 属性里的 `color`。
    public var color: DocColor?
    /// 全部 YAML 属性（供按属性查和属性表使用）。
    public var props: [String: FrontMatter.Value]

    public init(
        id: DocID, place: Place.ID, path: String, name: String, excerpt: String, modified: Date, opened: Date? = nil,
        words: Int = 0, original: DocID? = nil, order: Int? = nil, isPinned: Bool = false, color: DocColor? = nil,
        props: [String: FrontMatter.Value] = [:]
    ) {
        (self.id, self.place, self.path, self.name, self.excerpt) = (id, place, path, name, excerpt)
        (self.modified, self.opened, self.words, self.original) = (modified, opened, words, original)
        (self.order, self.isPinned, self.color, self.props) = (order, isPinned, color, props)
    }

    /// 是 Markdown。别的文字文件只有源码可看。
    public var isDoc: Bool { Paths.isDoc(path) }

    /// 直接打开的一个文件，不在哪个来源里。
    public var isLoose: Bool { place == id }

    /// 题目以外的开头。拿第一句当题目的，不说两遍。
    public var lead: String {
        guard excerpt.hasPrefix(name) else { return excerpt }
        return String(excerpt.dropFirst(name.count).drop { $0.isWhitespace || $0.isPunctuation })
    }

    /// 文件名，不带扩展名。
    public var stem: String { Paths.stem(path) }

    /// 文件名，带扩展名。
    public var file: String { path.split(separator: "/").last.map(String.init) ?? path }

    /// 所在的文件夹，最外面是空的。
    public var folder: String { path.split(separator: "/").dropLast().joined(separator: "/") }
}

/// 搜到、引用到的一处。
public struct Found: Identifiable, Hashable, Sendable {
    public var card: DocCard
    /// 命中的那一段，`marks` 是要标出来的地方（`snippet` 里的 UTF-16 位置）。
    public var snippet: String
    public var marks: [Range<Int>]
    /// 这一段在原文的哪里，跳过去用。只有题目对得上时没有。
    public var range: Range<Int>?
    /// 命中的具体词在原文里的精确 UTF-16 范围，跳过去闪亮这一处词而不是整段。
    public var wordRange: Range<Int>?

    public var jumpRange: Range<Int>? { wordRange ?? range }

    public var id: String { "\(card.id)#\(range?.lowerBound ?? -1)" }

    public init(card: DocCard, snippet: String, marks: [Range<Int>], range: Range<Int>?, wordRange: Range<Int>? = nil) {
        (self.card, self.snippet, self.marks, self.range, self.wordRange) = (card, snippet, marks, range, wordRange)
    }
}

public struct TagCount: Identifiable, Hashable, Sendable {
    public var name: String
    public var count: Int
    public var id: String { name }

    public init(name: String, count: Int) { (self.name, self.count) = (name, count) }
}

public struct Todo: Identifiable, Hashable, Sendable {
    public var card: DocCard
    public var text: String
    /// 方括号里那个字的位置。
    public var mark: Int
    public var id: String { "\(card.id)#\(mark)" }

    public init(card: DocCard, text: String, mark: Int) { (self.card, self.text, self.mark) = (card, text, mark) }
}

public struct OldVersion: Identifiable, Hashable, Sendable {
    public var id: Int
    public var date: Date
    public var text: String

    public init(id: Int, date: Date, text: String) { (self.id, self.date, self.text) = (id, date, text) }
}

/// 扔进回收站的一个文件。
public struct Binned: Identifiable, Hashable, Sendable {
    public var place: Place.ID
    /// 原来的位置。
    public var path: String
    public var date: Date
    /// 文档里写的标题。
    public var title: String?
    public var id: Self { self }

    public init(place: Place.ID, path: String, date: Date, title: String? = nil) {
        (self.place, self.path, self.date, self.title) = (place, path, date, title)
    }

    public var isDoc: Bool { Paths.isDoc(path) }
    /// 文档叫标题，没写就叫文件名，不带扩展名。图片这些带着。
    public var name: String { title ?? (isDoc ? Paths.stem(path) : Paths.name(path)) }
    public var folder: String { Paths.folder(path) }
}

/// 打开的一篇：文字，和它对应磁盘上的哪一版。
public struct OpenedDoc: Sendable {
    public var card: DocCard
    public var text: String
    public var version: String
    /// 上次没存进去的，要接着它写。
    public var rescue: Rescue?
    /// 磁盘上是什么编码、怎么换行。
    public var coding: Coding

    public init(card: DocCard, text: String, version: String, rescue: Rescue? = nil, coding: Coding = Coding()) {
        (self.card, self.text, self.version, self.rescue, self.coding) = (card, text, version, rescue, coding)
    }
}

public enum SaveResult: Sendable, Equatable {
    case written(version: String)
    /// 磁盘上已经是别处来的新内容。合好再存，绝不盖掉。
    case changedOnDisk(text: String, version: String)
}

public enum LibraryEvent: Sendable, Equatable {
    /// 列表变了。
    case docs(place: Place.ID)
    case status(place: Place.ID)
    /// 没取的附件取来了，用到它的地方可以重新画。
    case arrived(place: Place.ID, path: String)
    /// 这一篇在别处被改过，正开着的要并进来。
    case incoming(doc: DocID)
}

/// 网盘里的一级文件夹，挑好了拿 `origin` 去 `addRemote`。
public struct CloudFolder: Hashable, Sendable {
    public var name: String
    public var origin: Place.Origin

    public init(name: String, origin: Place.Origin) {
        (self.name, self.origin) = (name, origin)
    }
}

/// 连接之前看一眼的仓库。
public struct GitRepo: Sendable, Equatable {
    /// 补全了的：没写分支的，写上了默认的那一条。
    public var origin: Place.Git
    public var branches: [String]
    /// 这条分支上有哪些文件夹。空值是这会儿列不出来，由人自己写。
    public var folders: [String]?
}

/// 说得清楚的错误，`message` 直接给人看。
public struct Trouble: LocalizedError, Hashable, Sendable {
    public enum Code: String, Hashable, Sendable {
        case notFound, exists, invalidName, noPermission, readOnly, offline, slow, badCredentials, badServer, tooLarge, unreadable, other
        /// 对面让歇一会儿，到点自己再试。
        case busy
        /// 对面没有空间了。
        case full
        /// 系统不信对面的证书。
        case untrusted
        /// 附件还没取到这台设备上。
        case away
        /// 有字存不进这种编码。
        case unencodable
        /// 人自己不要了。
        case cancelled
        /// 这台设备上存不下。
        case unsaved
    }

    public var code: Code
    public var message: String
    /// 对面说还要歇多久。
    public var wait: TimeInterval?
    /// 要人看一眼的证书，`.untrusted` 才有。
    public var certificate: CertificateQuestion?
    public var errorDescription: String? { message }

    public init(_ code: Code, _ message: String, wait: TimeInterval? = nil, certificate: CertificateQuestion? = nil) {
        (self.code, self.message, self.wait, self.certificate) = (code, message, wait, certificate)
    }

    /// 对面够不着，不是哪个文件的事。
    var isAway: Bool { code == .offline || code == .slow }
}

/// 放密码的地方。苹果端是钥匙串。
public protocol SecretStore: Sendable {
    func secret(for name: String) throws -> String?
    /// 空的就是删掉。
    func set(_ secret: String?, for name: String) throws
}
