import Foundation

public typealias DocID = UUID

/// 一处来源：一个文件夹，也许还和别处同步着。
public struct Place: Identifiable, Hashable, Codable, Sendable {
    public enum Origin: Hashable, Codable, Sendable {
        /// 就是这个文件夹：本机的、iCloud 云盘的、“文件”里别家网盘的。
        case folder
        case webdav(address: URL, user: String)
        case s3(endpoint: URL, region: String, bucket: String, prefix: String, keyID: String)
        case git(Git)

        /// 写的先攒着，停笔一会儿再一起推的。
        public var isBatched: Bool { if case .git = self { true } else { false } }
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

    public init(id: UUID = UUID(), name: String, origin: Origin, isReadOnly: Bool = false) {
        (self.id, self.name, self.origin, self.isReadOnly) = (id, name, origin, isReadOnly)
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
    /// 对面有、这里不碰的，不算没同步成。
    public var untouched: [Untouched] = []

    /// 对面的一样东西，和为什么不碰它。
    public struct Untouched: Hashable, Sendable {
        public var path: String
        public var why: String
    }

    public struct Work: Hashable, Sendable {
        public var done: Int
        public var total: Int
    }

    public init() {}

    /// 要不要人来管。密码不对、文件夹没了，等多久都好不了；连不上的多半过一会儿自己就好，一整天都没好才说。
    public func needsYou(_ now: Date = .now) -> Bool {
        switch trouble?.code {
        case .badCredentials, .notFound, .noPermission: true
        case .offline, .slow, .badServer: lastSynced.map { now.timeIntervalSince($0) > 86_400 } ?? true
        default: false
        }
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

    public init(
        id: DocID, place: Place.ID, path: String, name: String, excerpt: String, modified: Date, opened: Date? = nil,
        words: Int = 0, original: DocID? = nil
    ) {
        (self.id, self.place, self.path, self.name, self.excerpt) = (id, place, path, name, excerpt)
        (self.modified, self.opened, self.words, self.original) = (modified, opened, words, original)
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

    public var id: String { "\(card.id)#\(range?.lowerBound ?? -1)" }

    public init(card: DocCard, snippet: String, marks: [Range<Int>], range: Range<Int>?) {
        (self.card, self.snippet, self.marks, self.range) = (card, snippet, marks, range)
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
    /// 这一篇在别处被改过，正开着的要并进来。
    case incoming(doc: DocID)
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
        /// 有字存不进这种编码。
        case unencodable
        /// 人自己不要了。
        case cancelled
        /// 这台设备上存不下。
        case unsaved
    }

    public var code: Code
    public var message: String
    public var errorDescription: String? { message }

    public init(_ code: Code, _ message: String) { (self.code, self.message) = (code, message) }

    /// 对面够不着，不是哪个文件的事。
    var isAway: Bool { code == .offline || code == .slow }
}

/// 放密码的地方。苹果端是钥匙串。
public protocol SecretStore: Sendable {
    func secret(for name: String) throws -> String?
    /// 空的就是删掉。
    func set(_ secret: String?, for name: String) throws
}
