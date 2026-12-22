import Foundation
import MarkioText

/// 全部来源的文档。原件永远是文件夹里的 Markdown，这里的目录和索引都能从文件重新算出来。
public actor Library {
    /// `home` 放目录、索引、历史和同步记录；没有指定文件夹的来源，文件也放在它下面。
    public init(home: URL, device: String, secrets: any SecretStore) throws { fatalError("待写") }

    /// 发生了什么，界面据此重新取。可以有好几个人听。
    public nonisolated func events() -> AsyncStream<LibraryEvent> { fatalError("待写") }

    // MARK: 来源

    public var places: [Place] { fatalError("待写") }
    public func status(of place: Place.ID) -> PlaceStatus { fatalError("待写") }
    /// 应用自己管的文件夹。
    public func addOwn(name: String) async throws -> Place { fatalError("待写") }
    /// 用户选的文件夹。记下书签，下次打开还能用。
    public func addFolder(_ url: URL, name: String?) async throws -> Place { fatalError("待写") }
    /// 先连上试一遍（能列、能写、认得版本），不行就说清楚哪里不行。
    public func addRemote(name: String, origin: Place.Origin, secret: String) async throws -> Place { fatalError("待写") }
    public func rename(place: Place.ID, to name: String) async throws { fatalError("待写") }
    public func setReadOnly(_ readOnly: Bool, place: Place.ID) async throws { fatalError("待写") }
    /// 只断开，原件和本地文件都不删。
    public func remove(place: Place.ID) async throws { fatalError("待写") }
    public func folder(of place: Place.ID) -> URL? { fatalError("待写") }

    // MARK: 文档

    /// 最近改的在前。
    public func docs(in place: Place.ID? = nil) async throws -> [DocCard] { fatalError("待写") }
    public func card(_ id: DocID) async throws -> DocCard { fatalError("待写") }
    /// 名字撞了自动加编号。`folder` 不在就建。
    public func create(in place: Place.ID, folder: String, name: String, text: String) async throws -> DocCard { fatalError("待写") }
    public func open(_ id: DocID) async throws -> OpenedDoc { fatalError("待写") }
    /// `version` 是打开或上次存完时的那一版，磁盘上已经不是它就不写。
    public func save(_ id: DocID, text: String, from version: String) async throws -> SaveResult { fatalError("待写") }
    /// 改名或挪地方，别处指过来的链接一起改。返回改了几篇。
    public func move(_ id: DocID, to path: String) async throws -> Int { fatalError("待写") }
    /// 进这个来源的回收站，能还原。
    public func trash(_ id: DocID) async throws { fatalError("待写") }
    public func trashed(in place: Place.ID) async throws -> [(path: String, date: Date)] { fatalError("待写") }
    public func restore(_ path: String, in place: Place.ID) async throws { fatalError("待写") }
    public func history(of id: DocID) async throws -> [OldVersion] { fatalError("待写") }
    /// 两份合不上的：留下 `keep` 的文字作原件，另一份进回收站。
    public func settle(copy: DocID, keepCopy: Bool) async throws { fatalError("待写") }

    // MARK: 附件

    /// 放进去，返回在来源里的位置。名字撞了自动加编号。
    public func attach(_ data: Data, name: String, folder: String, in place: Place.ID) async throws -> String { fatalError("待写") }
    public func write(_ data: Data, to path: String, in place: Place.ID) async throws { fatalError("待写") }
    public func read(_ path: String, in place: Place.ID) async throws -> Data { fatalError("待写") }
    /// 正文里写的目标对应哪个文件。
    public func locate(_ target: String, from id: DocID) async throws -> String? { fatalError("待写") }
    /// 正文里写的链接指向哪几篇，近的在前。
    public func follow(_ target: String, from id: DocID) async throws -> [DocCard] { fatalError("待写") }

    // MARK: 查

    public func search(_ query: String, in place: Place.ID? = nil, limit: Int = 50) async throws -> [Found] { fatalError("待写") }
    public func backlinks(to id: DocID) async throws -> [Found] { fatalError("待写") }
    public func tags() async throws -> [TagCount] { fatalError("待写") }
    public func docs(tagged tag: String) async throws -> [DocCard] { fatalError("待写") }
    public func todos(limit: Int = 200) async throws -> [Todo] { fatalError("待写") }

    // MARK: 跟上外面的变化

    /// 开始看着文件夹、定时同步。
    public func start() { fatalError("待写") }
    public func stop() async { fatalError("待写") }
    /// 看一遍磁盘，远端的再同步一次。
    public func refresh(_ place: Place.ID) async throws { fatalError("待写") }
    /// 确认那一批是真删了，还是要从还有的那一边补回来。
    public func answerHeld(_ place: Place.ID, reallyGone: Bool) async throws { fatalError("待写") }
}
