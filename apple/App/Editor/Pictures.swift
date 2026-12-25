import ImageIO
import MarkioLibrary

#if os(macOS)
import AppKit
#else
import UIKit
#endif

/// 一篇文档里用到的图。先占好地方，取来了再画上去。
@MainActor
final class Pictures {
    /// 取来了是什么样子。
    enum Sight {
        case photo(PlatformImage)
        case ink(InkPicture)

        var size: CGSize {
            switch self {
            case let .photo(image): image.size
            case let .ink(picture): picture.size
            }
        }
    }

    private static let low: CGFloat = 64

    private enum Slot {
        case loading
        case missing
        case later(String)
        case ready(Sight)
    }

    private let library: Library
    private let card: DocCard
    private var slots: [String: Slot] = [:]
    private var fetching: [String: (got: Fetched, id: UUID, task: Task<Void, Never>)] = [:]
    /// 图来了，用到它的几行要重新排。
    var onArrive: (String) -> Void = { _ in }

    init(library: Library, card: DocCard) { (self.library, self.card) = (library, card) }

    func sight(_ target: String) -> Sight? {
        if case let .ready(sight) = slots[target] { sight } else { nil }
    }

    func later(_ target: String) -> String? {
        if case let .later(path) = slots[target] { path } else { nil }
    }

    private func percent(_ target: String) -> Int? {
        guard let got = fetching[target]?.got else { return nil }
        guard let all = got.all, all > 0 else { return 0 }
        return min(99, max(0, got.done * 100 / all))
    }

    /// 别处取来了一个附件，用到它的重新看。
    func came(_ path: String) {
        let matched = slots.compactMap { key, slot -> String? in
            if case let .later(p) = slot, p == path, fetching[key] == nil { key } else { nil }
        }
        for target in matched { load(target) }
    }

    /// 一行里放得下多大就多大。原图比一行窄的不放大。
    func picture(_ target: String, width: CGFloat) -> LineLook.Picture {
        switch slots[target] {
        case let .ready(sight):
            let scale = min(1, width / max(1, sight.size.width))
            let size = CGSize(width: (sight.size.width * scale).rounded(), height: (sight.size.height * scale).rounded())
            let isInk = if case .ink = sight { true } else { false }
            return .init(target: target, label: "", size: size, isInk: isInk)
        case let .later(path):
            let name = path.split(separator: "/").last.map(String.init) ?? path
            return .init(target: target, label: "", size: CGSize(width: width, height: Self.low), isLater: true, laterName: name, percent: percent(target))
        case .missing:
            return .init(target: target, label: "")
        case .loading, nil:
            if slots[target] == nil { load(target) }
            return .init(target: target, label: "", size: CGSize(width: width, height: (width * 0.5).rounded()))
        }
    }

    /// 文件在别处换过了，下次用到时重新取。
    func forget() {
        slots = slots.filter { key, value in
            if case .loading = value { true } else { fetching[key] != nil }
        }
    }

    /// 点开了才取的，现在就取，再点一次就不取了。
    func toggleFetch(_ target: String, in model: AppModel) {
        if let running = fetching[target] {
            running.task.cancel()
            return
        }
        guard let path = later(target) else { return }
        let id = UUID()
        let task = Task { @MainActor [weak self] in
            guard let self else { return }
            do {
                try await library.fetch(path, in: card.place) { [weak self] got in
                    Task { @MainActor [weak self] in
                        guard let self, self.fetching[target]?.id == id else { return }
                        self.fetching[target]?.got = got
                        self.onArrive(target)
                    }
                }
            } catch is CancellationError {
            } catch let trouble as Trouble where trouble.code == .cancelled {
            } catch {
                model.trouble = error.localizedDescription
            }
            if self.fetching[target]?.id == id {
                self.fetching.removeValue(forKey: target)
            }
            self.slots[target] = await self.find(target)
            self.onArrive(target)
        }
        fetching[target] = (Fetched(done: 0, all: nil), id, task)
        onArrive(target)
    }

    private func load(_ target: String) {
        slots[target] = .loading
        Task {
            slots[target] = await find(target)
            onArrive(target)
        }
    }

    /// 图的文件，和它放在哪里。没取到这台设备上的不去取，当成没有。
    func bytes(_ target: String) async -> (path: String, bytes: Data)? {
        // 站外的图不去取：打开一篇文档不该让别人的网站知道。
        guard !target.contains("://"), let path = try? await library.locate(target, from: card.id),
              let bytes = try? await library.read(path, in: card.place) else { return nil }
        return (path, bytes)
    }

    private func find(_ target: String) async -> Slot {
        guard !target.contains("://"), let path = try? await library.locate(target, from: card.id) else { return .missing }
        do {
            let bytes = try await library.read(path, in: card.place)
            if path.lowercased().hasSuffix(".svg") {
                return InkFile(svg: bytes).map { .ready(.ink(InkPicture($0))) } ?? .missing
            }
            return await Self.decode(bytes).map { .ready(.photo($0)) } ?? .missing
        } catch let trouble as Trouble where trouble.code == .away {
            return .later(path)
        } catch {
            return .missing
        }
    }

    /// 照片缩到屏幕用得上的大小再解码，几千万像素的原图不整张放进内存。
    nonisolated static func decode(_ bytes: Data) async -> PlatformImage? {
        guard let source = CGImageSourceCreateWithData(bytes as CFData, nil) else { return nil }
        let options: [CFString: Any] = [
            kCGImageSourceCreateThumbnailFromImageAlways: true, kCGImageSourceCreateThumbnailWithTransform: true,
            kCGImageSourceThumbnailMaxPixelSize: 2400, kCGImageSourceShouldCacheImmediately: true,
        ]
        guard let image = CGImageSourceCreateThumbnailAtIndex(source, 0, options as CFDictionary) else { return nil }
        #if os(macOS)
        return NSImage(cgImage: image, size: NSSize(width: image.width / 2, height: image.height / 2))
        #else
        return UIImage(cgImage: image, scale: 2, orientation: .up)
        #endif
    }
}

extension PlatformImage {
    /// 贴进来的图存成什么文件。照片存 HEIC 别的软件不一定认，一律 PNG 或 JPEG。
    var file: (name: String, bytes: Data)? {
        let time = Date.now.formatted(.verbatim(
            "\(year: .defaultDigits)-\(month: .twoDigits)-\(day: .twoDigits) \(hour: .twoDigits(clock: .twentyFourHour, hourCycle: .zeroBased))\(minute: .twoDigits)\(second: .twoDigits)",
            timeZone: .current, calendar: .init(identifier: .gregorian)
        ))
        #if os(macOS)
        guard let tiff = tiffRepresentation, let map = NSBitmapImageRep(data: tiff) else { return nil }
        if map.hasAlpha { return map.representation(using: .png, properties: [:]).map { ("图片 \(time).png", $0) } }
        return map.representation(using: .jpeg, properties: [.compressionFactor: 0.9]).map { ("图片 \(time).jpg", $0) }
        #else
        let isOpaque = switch cgImage?.alphaInfo { case .none?, .noneSkipFirst?, .noneSkipLast?: true; default: false }
        if isOpaque { return jpegData(compressionQuality: 0.9).map { ("图片 \(time).jpg", $0) } }
        return pngData().map { ("图片 \(time).png", $0) }
        #endif
    }
}
