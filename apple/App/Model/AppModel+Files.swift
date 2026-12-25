import MarkioLibrary
import MarkioText
import SwiftUI
import UniformTypeIdentifiers

/// 文件树里能做的事。文件和文件夹都行，不只是文档。
extension AppModel {
    /// 这一个是文件还是文件夹。侧栏没开着文件那一栏的时候也问得到。
    func node(_ own: Where) -> FileNode? { store.trees[own.place]?.node(at: own.path) ?? side.tree.node(own) }

    /// 打开一个。文档、文字文件、图片在标签里看，别的交给系统。
    func open(_ own: Where, at spot: Spot? = nil, isPassing: Bool = false) async {
        let kind = node(own)?.kind ?? .of(own.name)
        if kind == .folder { return side.tree.toggle(own) }
        // 附件还没取到这台设备上的，点开就是要取。
        if await attempt({ try await library.fetch(own.path, in: own.place) }) == nil { return }
        switch kind {
        case .folder: return
        // 不认识的扩展名，里面是字的也照样能看能写。
        case .other: if await !isWords(own) { return hand(own) }
        case .doc, .text, .picture: break
        }
        await head(for: own, spot, isPassing) { try await library.id(of: own.path, in: own.place) }
    }

    /// 另开一个窗口看这一篇。不是文字和图片的仍交给系统。
    func docForWindow(_ own: Where) async -> DocID? {
        let kind = node(own)?.kind ?? .of(own.name)
        if kind == .folder { return nil }
        if await attempt({ try await library.fetch(own.path, in: own.place) }) == nil { return nil }
        if kind == .other, await !isWords(own) {
            hand(own)
            return nil
        }
        return await attempt { try await library.id(of: own.path, in: own.place) }
    }

    /// 看一眼开头是不是字。大的不整个读进来。
    private func isWords(_ own: Where) async -> Bool {
        guard let url = await url(own) else { return false }
        return await Task.detached {
            guard let file = try? FileHandle(forReadingFrom: url) else { return false }
            defer { try? file.close() }
            guard let head = try? file.read(upToCount: 8192) else { return true }
            return !head.contains(0) || head.starts(with: [0xFF, 0xFE]) || head.starts(with: [0xFE, 0xFF])
        }.value
    }

    func url(_ own: Where) async -> URL? { await library.folder(of: own.place)?.appending(path: own.path) }

    /// 自己打不开的，请系统打开。
    private func hand(_ own: Where) {
        Task {
            guard let url = await url(own) else { return }
            #if os(macOS)
            if !NSWorkspace.shared.open(url) { trouble = "没有能打开“\(own.name)”的软件" }
            #else
            previewing = url
            #endif
        }
    }

    func isStarred(_ own: Where) -> Bool { store.stars.contains { $0.place == own.place && $0.path == own.path } }

    func star(_ own: Where, _ isOn: Bool) async {
        await attempt { try await library.setStar(isOn, path: own.path, in: own.place) }
        await store.loadMarks()
    }

    func forgetRecent(_ id: DocID) async {
        await library.forgetRecent(id)
        await store.loadMarks()
    }

    // MARK: 起名字

    /// 名字框里先放什么。文档不带 `.md`，免得误删。
    func nameToEdit(_ own: Where) -> String { node(own)?.name ?? own.name }

    /// 树里那一行露出来，选中它。正只看着别的来源，就换过去。
    func showInTree(_ own: Where) {
        side.show(.files)
        if let above = own.above { side.tree.expose(above) }
        side.tree.reveal(own)
    }

    /// 在树里就地改名。从“最近”、标签页上来的，那一行先露出来。
    func startRenaming(_ own: Where) {
        showInTree(own)
        side.tree.naming = .old(own)
    }

    /// 键盘停在树里哪一行，就改哪一行。
    func renamePicked() { if case let .file(own) = side.tree.lead, !own.path.isEmpty, isWritable(own.place) { startRenaming(own) } }

    /// 从最外面到这个标签，经过的每一层。来源里的头一层是来源的名字，单独打开的是磁盘上的位置。
    func rooms(_ tab: Tabs.Tab) -> [String] {
        let isLoose = tab.isLoose, path = isLoose ? store.recents.first { $0.id == tab.id }?.path ?? tab.path : tab.path
        let folders = path.split(separator: "/", omittingEmptySubsequences: false).dropLast().map(String.init)
        return isLoose ? folders : [place(tab.place)?.name ?? ""] + folders
    }

    /// 起的名字里有斜杠，不当成放进另一个文件夹。
    private static func single(_ name: String) -> String { name.replacingOccurrences(of: "/", with: " ").trimmingCharacters(in: .whitespacesAndNewlines) }

    /// 文档没写扩展名的还用原来的，别的文件写什么是什么。
    func rename(_ own: Where, to name: String) async {
        let name = Self.single(name)
        guard !name.isEmpty, name != nameToEdit(own), let above = own.above else { return }
        let new = await move(own, to: above.appending(name))
        await attempt { try await refresh() }
        if let new { side.tree.reveal(new) }
    }

    /// 起好了名字，真的建出来。撞了名就编号，不动原来的。
    func make(_ name: String, in folder: Where, isFolder: Bool) async {
        let name = Self.single(name), kind = FileNode.Kind.of(name)
        guard !name.isEmpty else { return }
        if isFolder {
            guard let path = await attempt({ try await library.makeFolder(path: folder.appending(name).path, in: folder.place) }) else { return }
            await attempt { try await refresh() }
            side.tree.reveal(Where(place: folder.place, path: path))
        } else if name.lowercased().hasSuffix(".md") {
            await create(in: folder.place, folder: folder.path, name: String(name.dropLast(3)), text: "")
        } else if kind == .text || kind == .doc, name.contains(".") {
            guard let path = await attempt({ try await library.attach(Data(), name: name, folder: folder.path, in: folder.place) }) else { return }
            await attempt { try await refresh() }
            await open(Where(place: folder.place, path: path))
        } else {
            await create(in: folder.place, folder: folder.path, name: name, text: "")
        }
    }

    // MARK: 挪

    /// 能不能放进这个文件夹。同一个来源里才行，也不能放进自己里面。
    func canMove(_ files: [Where], into goal: Where) -> Bool {
        isWritable(goal.place) && !files.isEmpty && files.allSatisfy { $0.place == goal.place && $0 != goal && !goal.isInside($0) } && files.contains { $0.above != goal }
    }

    func move(_ files: [Where], into goal: Where) async {
        guard canMove(files, into: goal) else { return }
        var last: Where?
        for own in files where own.above != goal { last = await move(own, to: goal.appending(own.name)) ?? last }
        await attempt { try await refresh() }
        if let last { side.tree.reveal(last) }
    }

    /// 返回真正挪到了哪里，没挪成就是空的。
    private func move(_ own: Where, to new: Where) async -> Where? {
        let isFolder = node(own)?.kind == .folder
        let path = await attempt {
            isFolder ? try await library.moveFolder(own.path, to: new.path, in: own.place) : try await library.move(path: own.path, to: new.path, in: own.place).path
        }
        guard let path else { return nil }
        let now = Where(place: own.place, path: path)
        side.tree.follow(own, to: now)
        return now
    }

    func duplicate(_ own: Where) async {
        guard let path = await attempt({ try await library.duplicate(path: own.path, in: own.place) }) else { return }
        await attempt { try await refresh() }
        await open(Where(place: own.place, path: path))
    }

    // MARK: 扔

    /// 装着东西的文件夹，先问一句。
    func trash(_ files: [Where], isSure: Bool = false) async {
        let files = files.filter { isWritable($0.place) && !$0.path.isEmpty }
        guard !files.isEmpty else { return }
        if !isSure, files.contains(where: { count(in: $0) > 0 }) { return throwing = files }
        // 最后几个字先存好，回收站里的才是全的。别的窗口里开着的也一样。
        for window in store.windows.allObjects {
            await window.clear { tab in files.contains { $0.place == tab.place && ($0.path == tab.path || Where(place: tab.place, path: tab.path).isInside($0)) } }
        }
        for own in files {
            await attempt {
                if node(own)?.kind == .folder { try await library.trashFolder(own.path, in: own.place) } else { try await library.trash(path: own.path, in: own.place) }
            }
        }
        await attempt { try await refresh() }
    }

    /// 文件夹里面一共有几个文件。
    func count(in own: Where) -> Int { node(own)?.kind == .folder ? store.trees[own.place]?.files(under: own.path).count ?? 0 : 0 }

    // MARK: 另存

    #if os(macOS)
    /// 挑一个新地方，照现在的样子写过去再打开它。原来的那一个不动，不挑就什么都不写。
    func saveAs(_ editor: Editor) {
        let panel = NSSavePanel()
        (panel.nameFieldStringValue, panel.canCreateDirectories, panel.isExtensionHidden) = (editor.card.file, true, false)
        Task {
            panel.directoryURL = try? await library.url(of: editor.doc).deletingLastPathComponent()
            guard panel.runModal() == .OK, let url = panel.url else { return }
            await save(editor, as: url)
        }
    }

    func save(_ editor: Editor, as url: URL) async {
        // 挑的就是它自己，和按一下存没有两样。
        if let own = try? await library.url(of: editor.doc), own.standardizedFileURL == url.standardizedFileURL { return await editor.saveNow() }
        let data = Copying(editor).data
        let isWritten = await attempt {
            if let spot = await library.spot(of: url) { try await library.write(data, to: spot.path, in: spot.place) } else {
                try data.write(to: url)
                // 也许正开着它，跟上新的字。
                await library.lookAgain()
            }
        }
        guard isWritten != nil else { return }
        await attempt { try await refresh() }
        if let id = await open(url) { await head(for: id, nil, false) { id } }
    }
    #else
    func saveAs(_ editor: Editor) { copying = Copying(editor) }
    #endif

    #if os(macOS)
    func reveal(_ own: Where) async {
        if let url = await url(own) { NSWorkspace.shared.activateFileViewerSelecting([url]) }
    }
    #endif

    /// 拷贝给别人用的位置：电脑上是整个路径，手机上只有来源里面的那一截。
    func copyPath(_ files: [Where]) async {
        var lines: [String] = []
        for own in files {
            #if os(macOS)
            if let url = await url(own) { lines.append(url.path(percentEncoded: false)) }
            #else
            lines.append(own.path)
            #endif
        }
        Clipboard.put(lines.joined(separator: "\n"))
    }
}

/// 要另存的一份：现在的字，照原来的编码和换行。原来的编码存不下的，用 UTF-8。
struct Copying: FileDocument {
    static let readableContentTypes = [UTType.data]
    let name: String
    let data: Data

    @MainActor init(_ editor: Editor) {
        editor.settle()
        let text = editor.draft.text, coding = editor.coding
        (name, data) = (editor.card.file, (try? TextCodec.encode(coding.unify(text), as: coding.encoding)) ?? Data(text.utf8))
    }

    init(configuration: ReadConfiguration) throws { (name, data) = ("", configuration.file.regularFileContents ?? Data()) }

    func fileWrapper(configuration: WriteConfiguration) throws -> FileWrapper { FileWrapper(regularFileWithContents: data) }
}
