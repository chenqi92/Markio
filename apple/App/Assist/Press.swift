import SwiftUI

/// 按键的事。
@MainActor enum Press {
    /// 按住不放，系统会一下一下接着给。做一件事只认头一下，不然刚点了头又替人换上了。
    static var isHeld: Bool {
        #if os(macOS)
        NSApp.currentEvent.map { $0.type == .keyDown && $0.isARepeat } ?? false
        #else
        false
        #endif
    }

    static func once(_ work: () -> Void) { if !isHeld { work() } }
}

/// 说给用读屏的人听。写了好一会儿的，写完了要说一声。
@MainActor enum Spoken {
    /// 念出去的那一下。测试里换成自己的，听听说了什么。
    static var out: (String) -> Void = { AccessibilityNotification.Announcement($0).post() }

    static func say(_ words: String) { if !words.isEmpty { out(words) } }
}

/// 最要紧的那个按钮。按场合分门面大钮、主行动钮与紧凑主钮三档，字色始终贴合主题强调底色。
struct StrongButton: View {
    enum Scale {
        case hero
        case lead
        case compact

        var fontSize: CGFloat {
            switch self {
            case .hero: 15
            case .lead: 13.5
            case .compact: 12.5
            }
        }

        var hPad: CGFloat {
            switch self {
            case .hero: 20
            case .lead: 14
            case .compact: 11
            }
        }

        var minHeight: CGFloat {
            #if os(macOS)
            switch self {
            case .hero: 38
            case .lead: 31
            case .compact: 26
            }
            #else
            switch self {
            case .hero: 44
            case .lead: 36
            case .compact: 30
            }
            #endif
        }
    }

    let name: String
    var symbol: String? = nil
    var scale: Scale = .lead
    var fillsWidth = false
    let action: () -> Void
    @Environment(\.skin) private var skin
    #if os(macOS)
    /// 窗口退到后面，底会变成灰的，字也跟着系统。
    @Environment(\.controlActiveState) private var active
    private var isDimmed: Bool { active == .inactive }
    #else
    private var isDimmed: Bool { false }
    #endif

    init(_ name: String, symbol: String? = nil, scale: Scale = .lead, fillsWidth: Bool = false, action: @escaping () -> Void) {
        (self.name, self.symbol, self.scale, self.fillsWidth, self.action) = (name, symbol, scale, fillsWidth, action)
    }

    var body: some View {
        Button(action: action) {
            HStack(spacing: 5) {
                if let symbol {
                    Image(systemName: symbol)
                        .font(.system(size: scale.fontSize - 1.5, weight: .semibold))
                }
                Text(name)
                    .font(skin.font(.ui, scale.fontSize, weight: 620))
            }
            .foregroundStyle(isDimmed ? skin.color(.ink) : skin.color(.onAccent))
            .padding(.horizontal, scale.hPad)
            .frame(maxWidth: fillsWidth ? .infinity : nil, minHeight: scale.minHeight)
            .background(
                isDimmed ? skin.color(.sunk) : skin.color(.accent),
                in: RoundedRectangle(cornerRadius: scale == .compact ? 999 : min(max(skin.shape.radius, 7), 11))
            )
            .contentShape(.rect)
        }
        .buttonStyle(TactilePressStyle())
    }
}

/// 次一级按钮：比主按钮矮一档、细一圈，有清晰边界但不抢主视觉。
struct SecondaryButton: View {
    let name: String
    var symbol: String? = nil
    let action: () -> Void
    @Environment(\.skin) private var skin

    #if os(macOS)
    private static let height: CGFloat = 27
    #else
    private static let height: CGFloat = 32
    #endif

    init(_ name: String, symbol: String? = nil, action: @escaping () -> Void) {
        (self.name, self.symbol, self.action) = (name, symbol, action)
    }

    var body: some View {
        let radius = min(max(skin.shape.radius, 6), 9)
        Button(action: action) {
            HStack(spacing: 4) {
                if let symbol {
                    Image(systemName: symbol).font(.system(size: 11.5, weight: .medium))
                }
                Text(name).font(skin.font(.ui, 12.5, weight: 520))
            }
            .foregroundStyle(skin.color(.ink))
            .padding(.horizontal, 11)
            .frame(minHeight: Self.height)
            .background(skin.color(.raised), in: RoundedRectangle(cornerRadius: radius))
            .overlay {
                RoundedRectangle(cornerRadius: radius)
                    .strokeBorder(skin.color(.edge), lineWidth: max(0.75, skin.lineWidth))
            }
            .contentShape(.rect)
        }
        .buttonStyle(TactilePressStyle())
    }
}

/// 行内、卡片内的小胶囊钮：轻巧紧凑，与主按钮拉开体量差。
struct ChipButton: View {
    let name: String
    var symbol: String? = nil
    var trailingSymbol: String? = nil
    let action: () -> Void
    @Environment(\.skin) private var skin

    #if os(macOS)
    private static let height: CGFloat = 24
    #else
    private static let height: CGFloat = 28
    #endif

    init(_ name: String, symbol: String? = nil, trailingSymbol: String? = nil, action: @escaping () -> Void) {
        (self.name, self.symbol, self.trailingSymbol, self.action) = (name, symbol, trailingSymbol, action)
    }

    var body: some View {
        Button(action: action) {
            HStack(spacing: 4) {
                if let symbol {
                    Image(systemName: symbol).font(.system(size: 10.5, weight: .semibold))
                }
                Text(name).font(skin.font(.ui, 12, weight: 540))
                if let trailingSymbol {
                    Image(systemName: trailingSymbol).font(.system(size: 9.5, weight: .semibold))
                }
            }
            .foregroundStyle(skin.color(.ink2))
            .padding(.horizontal, 9.5)
            .frame(minHeight: Self.height)
            .background(skin.color(.sunk), in: .capsule)
            .overlay { Capsule().strokeBorder(skin.color(.line), lineWidth: 0.75) }
            .contentShape(.capsule)
        }
        .buttonStyle(TactilePressStyle())
    }
}

/// 退让型无框轻钮：否定、取消、重试或低频破坏动作平时不画方框，仅悬停或按下时浮现浅底。
struct QuietButton: View {
    let name: String
    var symbol: String? = nil
    var isRisk = false
    let action: () -> Void
    @Environment(\.skin) private var skin
    @State private var isHovered = false

    #if os(macOS)
    private static let height: CGFloat = 24
    #else
    private static let height: CGFloat = 28
    #endif

    init(_ name: String, symbol: String? = nil, isRisk: Bool = false, action: @escaping () -> Void) {
        (self.name, self.symbol, self.isRisk, self.action) = (name, symbol, isRisk, action)
    }

    var body: some View {
        Button(action: action) {
            HStack(spacing: 3.5) {
                if let symbol {
                    Image(systemName: symbol).font(.system(size: 11, weight: .medium))
                }
                Text(name).font(skin.font(.ui, 12, weight: 500))
            }
            .foregroundStyle(skin.color(isRisk ? .bad : (isHovered ? .ink : .ink2)))
            .padding(.horizontal, 7.5)
            .frame(minHeight: Self.height)
            .background(
                isHovered ? skin.color(isRisk ? .bad : .wash).opacity(isRisk ? 0.12 : 0.7) : .clear,
                in: RoundedRectangle(cornerRadius: 6)
            )
            .contentShape(.rect)
        }
        .buttonStyle(TactilePressStyle())
        .onHover { over in Motion.run(Motion.hover) { isHovered = over } }
    }
}

private struct TactilePressStyle: ButtonStyle {
    @Environment(\.isEnabled) private var isEnabled

    func makeBody(configuration: Configuration) -> some View {
        configuration.label
            .opacity(!isEnabled ? 0.42 : (configuration.isPressed ? 0.78 : 1.0))
            .scaleEffect(configuration.isPressed ? 0.98 : 1.0)
            .motion(Motion.hover, value: configuration.isPressed)
    }
}
