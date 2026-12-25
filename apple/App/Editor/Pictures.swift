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
        case sized(CGSize)
        case missing
        case later(String)
        case ready(Sight, arrivedAt: TimeInterval)
    }

    private let library: Library
    private let card: DocCard
    private var slots: [String: Slot] = [:]
    private var fetching: [String: (got: Fetched, id: UUID, task: Task<Void, Never>)] = [:]
    private var fading: [String: Task<Void, Never>] = [:]
    private var loadedRemoteTargets: Set<String> = []
    /// 图来了（或读出头部尺寸了），用到它的几行要重新排。
    var onArrive: (String) -> Void = { _ in }
    /// 淡入过程中只需重绘片段，不动排版。
    var onFadeTick: () -> Void = {}

    init(library: Library, card: DocCard) { (self.library, self.card) = (library, card) }

    func sight(_ target: String) -> Sight? {
        if case let .ready(sight, _) = slots[target] { sight } else { nil }
    }

    func alpha(_ target: String, now: TimeInterval = ProcessInfo.processInfo.systemUptime) -> CGFloat {
        guard case let .ready(_, arrivedAt) = slots[target] else { return 0 }
        let duration = Motion.isReduced ? Motion.fade : Motion.image
        guard duration > 0 else { return 1 }
        let elapsed = now - arrivedAt
        if elapsed >= duration { return 1 }
        return CGFloat(max(0, min(1, elapsed / duration)))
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
        case let .ready(sight, _):
            let scale = min(1, width / max(1, sight.size.width))
            let size = CGSize(width: (sight.size.width * scale).rounded(), height: (sight.size.height * scale).rounded())
            let isInk = if case .ink = sight { true } else { false }
            return .init(target: target, label: "", size: size, isInk: isInk)
        case let .sized(natural):
            let scale = min(1, width / max(1, natural.width))
            let size = CGSize(width: (natural.width * scale).rounded(), height: (natural.height * scale).rounded())
            return .init(target: target, label: "", size: size)
        case let .later(path):
            let remote = RemoteImageGate.isRemote(target)
            let name = remote ? path : (path.split(separator: "/").last.map(String.init) ?? path)
            return .init(target: target, label: "", size: CGSize(width: remote ? min(width, 320) : width, height: Self.low), isLater: true, isRemote: remote, laterName: name, percent: percent(target))
        case .missing:
            return .init(target: target, label: "")
        case .loading, nil:
            if slots[target] == nil {
                if RemoteImageGate.isRemote(target), !RemoteImageGate.isAllowed(target), !loadedRemoteTargets.contains(target) {
                    let host = RemoteImageGate.domain(of: target) ?? target
                    slots[target] = .later(host)
                    return .init(target: target, label: "", size: CGSize(width: min(width, 320), height: Self.low), isLater: true, isRemote: true, laterName: host)
                }
                load(target)
            }
            return .init(target: target, label: "", size: CGSize(width: width, height: (width * 0.5).rounded()))
        }
    }

    /// 文件在别处换过了，下次用到时重新取。
    func forget() {
        for task in fading.values { task.cancel() }
        fading.removeAll()
        slots = slots.filter { key, value in
            switch value {
            case .loading, .sized: true
            default: fetching[key] != nil
            }
        }
    }

    /// 点开了才取的，现在就取，再点一次就不取了。网上的图点一下只取这一张。
    func toggleFetch(_ target: String, in model: AppModel) {
        if let running = fetching[target] {
            running.task.cancel()
            return
        }
        if RemoteImageGate.isRemote(target) {
            loadedRemoteTargets.insert(target)
            let id = UUID()
            let task = Task { @MainActor [weak self] in
                guard let self else { return }
                let next = await self.find(target)
                if self.fetching[target]?.id == id {
                    self.fetching.removeValue(forKey: target)
                }
                self.install(next, for: target)
            }
            fetching[target] = (Fetched(done: 0, all: nil), id, task)
            onArrive(target)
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
            let next = await self.find(target)
            self.install(next, for: target)
        }
        fetching[target] = (Fetched(done: 0, all: nil), id, task)
        onArrive(target)
    }

    private func load(_ target: String) {
        slots[target] = .loading
        Task {
            let next = await find(target)
            install(next, for: target)
        }
    }

    private func install(_ slot: Slot, for target: String) {
        slots[target] = slot
        onArrive(target)
        guard case .ready = slot else { return }
        fading[target]?.cancel()
        let duration = Motion.isReduced ? Motion.fade : Motion.image
        fading[target] = Task { @MainActor [weak self] in
            let end = ProcessInfo.processInfo.systemUptime + duration
            while !Task.isCancelled, ProcessInfo.processInfo.systemUptime < end {
                try? await Task.sleep(for: .milliseconds(16))
                if Task.isCancelled { return }
                self?.onFadeTick()
            }
            if !Task.isCancelled {
                self?.onFadeTick()
                self?.fading.removeValue(forKey: target)
            }
        }
    }

    /// 图的文件，和它放在哪里。没取到这台设备上的不去取，当成没有。
    func bytes(_ target: String) async -> (path: String, bytes: Data)? {
        // 站外的图不去取：打开一篇文档不该让别人的网站知道。
        guard !target.contains("://"), let path = try? await library.locate(target, from: card.id),
              let bytes = try? await library.read(path, in: card.place) else { return nil }
        return (path, bytes)
    }

    /// 点开看大图时解码更清晰的像素（最多 4096）。
    func fullImage(_ target: String) async -> PlatformImage? {
        if case let .photo(img) = sight(target), max(img.size.width, img.size.height) >= 1600 {
            return img
        }
        guard let (_, bytes) = await bytes(target) else {
            if case let .photo(img) = sight(target) { return img }
            return nil
        }
        return await Self.decode(bytes, maxPixelSize: 4096)
    }

    func allowRemoteDomain(of target: String) {
        guard let host = RemoteImageGate.domain(of: target) else { return }
        RemoteImageGate.allowDomain(of: target)
        let matching = slots.keys.filter { RemoteImageGate.domain(of: $0) == host }
        for key in matching {
            loadedRemoteTargets.insert(key)
            load(key)
        }
    }

    private func find(_ target: String) async -> Slot {
        if RemoteImageGate.isRemote(target) {
            guard RemoteImageGate.isAllowed(target) || loadedRemoteTargets.contains(target) else {
                return .later(RemoteImageGate.domain(of: target) ?? target)
            }
            guard let url = URL(string: target),
                  let (bytes, response) = try? await URLSession.shared.data(from: url),
                  (response as? HTTPURLResponse).map({ (200..<300).contains($0.statusCode) }) ?? true
            else { return .missing }
            let isSVG = url.pathExtension.lowercased() == "svg"
            if let (pxW, pxH) = ImageSize.of(bytes) {
                let natural = Self.naturalPointSize(pxW: pxW, pxH: pxH, isSVG: isSVG)
                slots[target] = .sized(natural)
                onArrive(target)
            }
            if isSVG {
                let now = ProcessInfo.processInfo.systemUptime
                return InkFile(svg: bytes).map { .ready(.ink(InkPicture($0)), arrivedAt: now) } ?? .missing
            }
            guard let decoded = await Self.decode(bytes) else { return .missing }
            return .ready(.photo(decoded), arrivedAt: ProcessInfo.processInfo.systemUptime)
        }
        guard !target.contains("://"), let path = try? await library.locate(target, from: card.id) else { return .missing }
        do {
            let bytes = try await library.read(path, in: card.place)
            let isSVG = path.lowercased().hasSuffix(".svg")
            // 先按图片头部占准最终高度，解码完成时文字零跳动。
            if let (pxW, pxH) = ImageSize.of(bytes) {
                let natural = Self.naturalPointSize(pxW: pxW, pxH: pxH, isSVG: isSVG)
                slots[target] = .sized(natural)
                onArrive(target)
            }
            if isSVG {
                let now = ProcessInfo.processInfo.systemUptime
                return InkFile(svg: bytes).map { .ready(.ink(InkPicture($0)), arrivedAt: now) } ?? .missing
            }
            guard let decoded = await Self.decode(bytes) else { return .missing }
            return .ready(.photo(decoded), arrivedAt: ProcessInfo.processInfo.systemUptime)
        } catch let trouble as Trouble where trouble.code == .away {
            return .later(path)
        } catch {
            return .missing
        }
    }

    private static func naturalPointSize(pxW: Int, pxH: Int, isSVG: Bool, maxPixelSize: Int = 2400) -> CGSize {
        if isSVG { return CGSize(width: pxW, height: pxH) }
        let longest = max(pxW, pxH)
        if longest > maxPixelSize {
            let ratio = CGFloat(maxPixelSize) / CGFloat(longest)
            let tw = (CGFloat(pxW) * ratio).rounded()
            let th = (CGFloat(pxH) * ratio).rounded()
            return CGSize(width: tw / 2, height: th / 2)
        }
        return CGSize(width: CGFloat(pxW) / 2, height: CGFloat(pxH) / 2)
    }

    /// 照片缩到屏幕用得上的大小再解码，几千万像素的原图不整张放进内存。
    nonisolated static func decode(_ bytes: Data, maxPixelSize: Int = 2400) async -> PlatformImage? {
        guard let source = CGImageSourceCreateWithData(bytes as CFData, nil) else { return nil }
        let options: [CFString: Any] = [
            kCGImageSourceCreateThumbnailFromImageAlways: true, kCGImageSourceCreateThumbnailWithTransform: true,
            kCGImageSourceThumbnailMaxPixelSize: maxPixelSize, kCGImageSourceShouldCacheImmediately: true,
        ]
        guard let image = CGImageSourceCreateThumbnailAtIndex(source, 0, options as CFDictionary) else { return nil }
        #if os(macOS)
        return NSImage(cgImage: image, size: NSSize(width: CGFloat(image.width) / 2, height: CGFloat(image.height) / 2))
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
