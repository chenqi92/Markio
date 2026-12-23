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

    private enum Slot {
        case loading
        case missing
        case ready(Sight)
    }

    private let library: Library
    private let card: DocCard
    private var slots: [String: Slot] = [:]
    /// 图来了，用到它的几行要重新排。
    var onArrive: (String) -> Void = { _ in }

    init(library: Library, card: DocCard) { (self.library, self.card) = (library, card) }

    func sight(_ target: String) -> Sight? {
        if case let .ready(sight) = slots[target] { sight } else { nil }
    }

    /// 一行里放得下多大就多大。原图比一行窄的不放大。
    func picture(_ target: String, width: CGFloat) -> LineLook.Picture {
        switch slots[target] {
        case let .ready(sight):
            let scale = min(1, width / max(1, sight.size.width))
            let size = CGSize(width: (sight.size.width * scale).rounded(), height: (sight.size.height * scale).rounded())
            let isInk = if case .ink = sight { true } else { false }
            return .init(target: target, label: "", size: size, isInk: isInk)
        case .missing:
            return .init(target: target, label: "")
        case .loading, nil:
            if slots[target] == nil { load(target) }
            return .init(target: target, label: "", size: CGSize(width: width, height: (width * 0.5).rounded()))
        }
    }

    /// 文件在别处换过了，下次用到时重新取。
    func forget() {
        slots = slots.filter { if case .loading = $0.value { true } else { false } }
    }

    private func load(_ target: String) {
        slots[target] = .loading
        Task {
            slots[target] = await find(target) ?? .missing
            onArrive(target)
        }
    }

    /// 图的文件，和它放在哪里。
    func bytes(_ target: String) async -> (path: String, bytes: Data)? {
        // 站外的图不去取：打开一篇文档不该让别人的网站知道。
        guard !target.contains("://"), let path = try? await library.locate(target, from: card.id),
              let bytes = try? await library.read(path, in: card.place) else { return nil }
        return (path, bytes)
    }

    private func find(_ target: String) async -> Slot? {
        guard let (path, bytes) = await bytes(target) else { return nil }
        if path.lowercased().hasSuffix(".svg") {
            return InkFile(svg: bytes).map { .ready(.ink(InkPicture($0))) }
        }
        return await Self.decode(bytes).map { .ready(.photo($0)) }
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
