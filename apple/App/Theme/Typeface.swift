import CoreText
import os
import SwiftUI

/// 主题里写的是一串候选字体，挑这台机器上有的；西文用第一个有的，中文缺的字往后找。
@MainActor
enum Typeface {
    private struct Key: Hashable {
        var names: [String]
        var size, weight: CGFloat
        var isMono = false, isItalic = false
    }

    private static var made: [Key: PlatformFont] = [:]
    private static var keys: [ObjectIdentifier: Key] = [:]

    static func font(_ names: [String], size: CGFloat, weight: CGFloat = 400, mono: Bool = false, italic: Bool = false) -> PlatformFont {
        font(Key(names: names, size: size, weight: weight, isMono: mono, isItalic: italic))
    }

    /// 同一种字体，换个粗细，或者斜过来。
    static func variant(of font: PlatformFont, weight: CGFloat? = nil, italic: Bool? = nil) -> PlatformFont {
        guard var key = keys[ObjectIdentifier(font)] else { return font }
        key.weight = max(key.weight, weight ?? 0)
        key.isItalic = italic ?? key.isItalic
        return self.font(key)
    }

    /// 楷体、宋体、仿宋在 iPhone 和 iPad 上要用时才下载，由系统来下。返回有没有新到的。
    static func fetch(for skin: Skin) async -> Bool {
        let known = ["Songti SC": "STSongti-SC-Regular", "Kaiti SC": "STKaitiSC-Regular", "STFangsong": "STFangsong"]
        let missing = Set([skin.fonts.text, skin.fonts.heading, skin.fonts.ui].compactMap { names in
            let first = names.first { isInstalled($0) || known[$0] != nil }
            return first.flatMap { isInstalled($0) ? nil : known[$0] }
        })
        guard !missing.isEmpty else { return false }
        let wanted = missing.map { CTFontDescriptorCreateWithAttributes([kCTFontNameAttribute: $0] as CFDictionary) }
        let isDone = await withCheckedContinuation { (done: CheckedContinuation<Bool, Never>) in
            download(wanted, done)
        }
        if isDone { (made, keys) = ([:], [:]) }
        return isDone
    }

    nonisolated private static func download(_ wanted: [CTFontDescriptor], _ done: CheckedContinuation<Bool, Never>) {
        let isOver = OSAllocatedUnfairLock(initialState: false)
        CTFontDescriptorMatchFontDescriptorsWithProgressHandler(wanted as CFArray, nil) { state, _ in
            guard state == .didFinish || state == .didFailWithError else { return true }
            let isFirst = isOver.withLock { over in defer { over = true }; return !over }
            if isFirst { done.resume(returning: state == .didFinish) }
            return state == .didFinish
        }
    }

    private static func font(_ key: Key) -> PlatformFont {
        if let font = made[key] { return font }
        let font = make(key)
        made[key] = font
        keys[ObjectIdentifier(font)] = key
        return font
    }

    private static func make(_ key: Key) -> PlatformFont {
        let weight = weight(key.weight)
        let system = key.isMono
            ? PlatformFont.monospacedSystemFont(ofSize: key.size, weight: weight)
            : PlatformFont.systemFont(ofSize: key.size, weight: weight)
        // 排在系统字体前面的才算数，后面那些是给别的系统写的。
        let own = key.names.prefix { !["-apple-system", "system-ui", "ui-monospace"].contains($0) }.filter { isInstalled($0) && (!key.isMono || isFixed($0)) }
        guard let first = own.first else { return key.isItalic ? slanted(system) : system }
        // 仿宋、楷体没有粗的，硬描粗很难看，换成黑体。
        if key.weight >= 600, !hasBold(first) { return PlatformFont.systemFont(ofSize: key.size * 0.94, weight: .semibold) }
        let rest = own.dropFirst().map { PlatformFontDescriptor(fontAttributes: [.family: $0]) } + [system.fontDescriptor]
        var traits: [PlatformFontDescriptor.TraitKey: Any] = [.weight: weight.rawValue]
        if key.isItalic { traits[.slant] = 0.2 }
        let descriptor = PlatformFontDescriptor(fontAttributes: [.family: first, .traits: traits, .cascadeList: rest])
        return PlatformFont(descriptor: descriptor, size: key.size) as PlatformFont? ?? system
    }

    private static func slanted(_ font: PlatformFont) -> PlatformFont {
        #if os(macOS)
        NSFontManager.shared.convert(font, toHaveTrait: .italicFontMask)
        #else
        font.fontDescriptor.withSymbolicTraits(font.fontDescriptor.symbolicTraits.union(.traitItalic))
            .map { UIFont(descriptor: $0, size: font.pointSize) } ?? font
        #endif
    }

    private static func isInstalled(_ family: String) -> Bool {
        #if os(macOS)
        NSFontManager.shared.availableMembers(ofFontFamily: family) != nil
        #else
        !UIFont.fontNames(forFamilyName: family).isEmpty
        #endif
    }

    /// 每个字母一样宽。代码里不能拿平常的字体顶上，列会对不齐。
    private static func isFixed(_ family: String) -> Bool {
        let font = CTFontCreateWithFontDescriptor(CTFontDescriptorCreateWithAttributes([kCTFontFamilyNameAttribute: family] as CFDictionary), 12, nil)
        return CTFontGetSymbolicTraits(font).contains(.traitMonoSpace)
    }

    private static func hasBold(_ family: String) -> Bool {
        let bold = CTFontDescriptorCreateWithAttributes([
            kCTFontFamilyNameAttribute: family, kCTFontTraitsAttribute: [kCTFontWeightTrait: 0.4],
        ] as CFDictionary)
        let traits = CTFontCopyTraits(CTFontCreateWithFontDescriptor(bold, 12, nil)) as NSDictionary
        return (traits[kCTFontWeightTrait] as? CGFloat ?? 0) >= 0.2
    }

    private static func weight(_ css: CGFloat) -> PlatformFont.Weight {
        switch css {
        case ..<450: .regular
        case ..<550: .medium
        case ..<650: .semibold
        case ..<750: .bold
        default: .heavy
        }
    }
}

extension PlatformFont {
    /// 数字一样宽，表格里上下对得齐。
    var withTabularDigits: PlatformFont {
        let feature: [PlatformFontDescriptor.FeatureKey: Int]
        #if os(macOS)
        feature = [.typeIdentifier: kNumberSpacingType, .selectorIdentifier: kMonospacedNumbersSelector]
        #else
        feature = [.type: kNumberSpacingType, .selector: kMonospacedNumbersSelector]
        #endif
        let descriptor = fontDescriptor.addingAttributes([.featureSettings: [feature]])
        return PlatformFont(descriptor: descriptor, size: pointSize) as PlatformFont? ?? self
    }
}

#if os(macOS)
typealias PlatformFontDescriptor = NSFontDescriptor
#else
typealias PlatformFontDescriptor = UIFontDescriptor
#endif
