import SwiftUI

/// 换标签时整层界面换掉重来，纸不跟着重做，铺在最后上屏的那一层里。
/// 系统会多造几层却不放上屏，所以要等真的进了窗口才拿。
final class Holder<Sheet: PlatformView>: PlatformView {
    private(set) var sheet: Sheet

    init(_ sheet: Sheet) {
        self.sheet = sheet
        super.init(frame: .zero)
    }

    @available(*, unavailable) required init?(coder: NSCoder) { fatalError() }

    /// 同一层里换一篇。
    func put(_ next: Sheet) {
        guard next !== sheet else { return }
        if sheet.superview === self { sheet.removeFromSuperview() }
        sheet = next
        take()
    }

    private func take() {
        guard window != nil, sheet.superview !== self else { return }
        addSubview(sheet)
        fill()
    }

    /// 旧的一层收得晚，纸也许已经搬走了。
    private func fill() {
        let own = (sheet as? any Framing)?.window(in: bounds) ?? bounds
        if sheet.superview === self, sheet.frame != own { sheet.frame = own }
    }

    #if os(macOS)
    override func viewDidMoveToWindow() {
        super.viewDidMoveToWindow()
        take()
    }

    override func layout() {
        super.layout()
        fill()
    }
    #else
    override func didMoveToWindow() {
        super.didMoveToWindow()
        take()
    }

    override func layoutSubviews() {
        super.layoutSubviews()
        fill()
    }
    #endif
}

/// 很高的一张纸只摆露出来的那一截。
@MainActor protocol Framing: PlatformView {
    func window(in room: CGRect) -> CGRect
}
