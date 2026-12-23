import SwiftUI

extension Skin {
    enum Voice { case text, heading, ui, mono }

    @MainActor
    func font(_ voice: Voice, _ size: CGFloat, weight: CGFloat = 400) -> Font {
        let names = switch voice {
        case .text: fonts.text
        case .heading: fonts.heading
        case .ui: fonts.ui
        case .mono: fonts.mono
        }
        return Font(Typeface.font(names, size: size, weight: weight, mono: voice == .mono) as CTFont)
    }

    /// 篇数、时间这些数字。
    @MainActor
    func digits(_ size: CGFloat) -> Font { font(slots.digits == "mono" ? .mono : .ui, size).monospacedDigit() }
}

/// 用主题的字体写，跟着系统里设的字号放大。
private struct ThemedText: ViewModifier {
    let voice: Skin.Voice
    let size: CGFloat
    let weight: CGFloat
    let use: Skin.Use
    @ScaledMetric(relativeTo: .body) private var unit = 1.0
    @Environment(\.skin) private var skin

    func body(content: Content) -> some View {
        content.font(skin.font(voice, size * unit, weight: weight)).foregroundStyle(skin.color(use))
    }
}

extension View {
    func themed(_ voice: Skin.Voice, _ size: CGFloat, weight: CGFloat = 400, _ use: Skin.Use = .ink) -> some View {
        modifier(ThemedText(voice: voice, size: size, weight: weight, use: use))
    }

    /// 系统的列表和表单换成主题的底色。每一组自己再垫 `.page`。
    func listPaper(_ skin: Skin) -> some View { scrollContentBackground(.hidden).background(skin.color(.list).ignoresSafeArea()) }

    /// 这一屏叫什么。和按钮同一行，用主题的标题字体，不另占一行。
    func screenTitle(_ title: String) -> some View { modifier(ScreenTitle(title: title)) }

    /// 小节的标题：最近、需要你。
    func sectionTitle(_ skin: Skin) -> some View {
        themed(.heading, 18, weight: skin.type.headingWeight, .heading).frame(maxWidth: .infinity, alignment: .leading)
    }
}

private struct ScreenTitle: ViewModifier {
    let title: String
    @Environment(\.skin) private var skin

    func body(content: Content) -> some View {
        #if os(iOS)
        content.navigationTitle(title).navigationBarTitleDisplayMode(.inline).toolbar {
            if #available(iOS 26, *) {
                ToolbarItem(placement: .topBarLeading) { words }.sharedBackgroundVisibility(.hidden)
            } else {
                ToolbarItem(placement: .topBarLeading) { words }
            }
            // 系统居中的那一份不要。
            ToolbarItem(placement: .principal) { Color.clear.frame(width: 1, height: 1).accessibilityHidden(true) }
        }
        #else
        content.navigationTitle(title)
        #endif
    }

    private var words: some View {
        Text(title).themed(.heading, 24, weight: max(500, skin.type.headingWeight), .heading).lineLimit(1).fixedSize().accessibilityAddTraits(.isHeader)
    }
}

/// 行和行之间的线，粗细颜色跟着主题。
struct Hairline: View {
    var use: Skin.Use = .line
    @Environment(\.skin) private var skin

    var body: some View { skin.color(use).frame(height: skin.lineWidth) }
}

extension Date {
    /// 近的说多久以前，远的说哪天。
    var short: String {
        let past = Date.now.timeIntervalSinceReferenceDate - timeIntervalSinceReferenceDate
        let calendar = Calendar.current, chinese = Locale(identifier: "zh-Hans")
        if past < 60 { return "刚刚" }
        if past < 3600 { return "\(Int(past / 60)) 分钟前" }
        if calendar.isDateInToday(self) { return "今天 " + formatted(.dateTime.hour(.twoDigits(amPM: .omitted)).minute(.twoDigits)) }
        if calendar.isDateInYesterday(self) { return "昨天" }
        if past < 6 * 86400 { return formatted(.dateTime.locale(chinese).weekday(.abbreviated)) }
        let isThisYear = calendar.component(.year, from: self) == calendar.component(.year, from: .now)
        return formatted(isThisYear ? .dateTime.locale(chinese).month().day() : .dateTime.locale(chinese).year().month().day())
    }
}
