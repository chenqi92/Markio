#if canImport(Darwin)
import Foundation

/// 和 iCloud、别的应用商量好再动同一个文件。没下载的会先下载下来。
enum Coordinated {
    static func reading<T>(_ url: URL, _ work: (URL) throws -> T) throws -> T {
        try waiting { failure, keep in
            NSFileCoordinator().coordinate(readingItemAt: url, options: .withoutChanges, error: failure) { url in
                keep(Result { try work(url) })
            }
        }
    }

    /// `moving` 是要挪走的那个，两处一次说好，免得和别人互相等。
    static func writing<T>(_ url: URL, moving: URL?, _ work: (URL) throws -> T) throws -> T {
        try waiting { failure, keep in
            let coordinator = NSFileCoordinator()
            guard let moving else {
                return coordinator.coordinate(writingItemAt: url, options: .forReplacing, error: failure) { url in
                    keep(Result { try work(url) })
                }
            }
            if moving == url {
                return coordinator.coordinate(writingItemAt: url, options: .forMoving, error: failure) { url in
                    keep(Result { try work(url) })
                }
            }
            coordinator.coordinate(
                writingItemAt: moving, options: .forMoving, writingItemAt: url, options: .forReplacing, error: failure
            ) { _, url in
                keep(Result { try work(url) })
            }
        }
    }

    private static func waiting<T>(_ start: (NSErrorPointer, (Result<T, any Error>) -> Void) -> Void) throws -> T {
        var failure: NSError?
        var result: Result<T, any Error>?
        start(&failure) { result = $0 }
        if let failure { throw failure }
        guard let result else { throw CocoaError(.userCancelled) }
        return try result.get()
    }
}

/// 文件夹里有动静就叫一声。不说是哪个文件，听到了自己去看一遍。
final class FolderWatch: NSObject, NSFilePresenter, @unchecked Sendable {
    let presentedItemURL: URL?
    let presentedItemOperationQueue = OperationQueue()
    private let root: URL
    private let isScoped: Bool
    private let changed: @Sendable () -> Void

    init(_ folder: Folder, changed: @escaping @Sendable () -> Void) {
        (root, presentedItemURL, self.changed) = (folder.root, folder.root, changed)
        // 看着的时候一直要有权限，`stop` 里还回去。
        isScoped = folder.isScoped && folder.root.startAccessingSecurityScopedResource()
        presentedItemOperationQueue.maxConcurrentOperationCount = 1
        super.init()
        NSFileCoordinator.addFilePresenter(self)
    }

    func stop() {
        NSFileCoordinator.removeFilePresenter(self)
        if isScoped { root.stopAccessingSecurityScopedResource() }
    }

    func presentedItemDidChange() { changed() }
    func presentedSubitemDidChange(at url: URL) { changed() }
    func presentedSubitemDidAppear(at url: URL) { changed() }
    func presentedSubitem(at oldURL: URL, didMoveTo newURL: URL) { changed() }
}
#endif
