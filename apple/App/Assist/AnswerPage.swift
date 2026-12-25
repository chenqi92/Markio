import MarkioText
import SwiftUI

/// 一段回答排好的样子。用的是正文那一套：样子从 `Draft` 来，`Styler` 来涂，`LineFragment` 来画。
///
/// 边来边添：只排新添的那几行，两万字的也不从头再来。
@MainActor @Observable
final class AnswerPage: NSObject {
    /// 排好以后有多高。
    private(set) var height: CGFloat = 0
    @ObservationIgnored private(set) var text = ""
    /// 能点的编号。
    @ObservationIgnored var numbers: Set<Int> = []
    /// 点了链接，或者点了编号：编号写成 `[3]`。
    @ObservationIgnored var follow: ((Goal) -> Void)?
    /// 编号出自哪一篇。
    @ObservationIgnored var source: (Int) -> String? = { _ in nil }
    @ObservationIgnored private var draft = Draft("")
    @ObservationIgnored private var ticket = 0
    /// 末尾的空行先不摆，不然一会儿高一会儿矮。
    @ObservationIgnored private var tail = ""
    @ObservationIgnored private(set) var page: PageStyle?
    @ObservationIgnored private var fonts = 0
    @ObservationIgnored private var redrawing: Task<Void, Never>?
    @ObservationIgnored private(set) lazy var sheet = AnswerSheet.make(self)

    init(_ text: String = "", numbers: Set<Int> = []) {
        super.init()
        self.numbers = numbers
        append(text)
    }

    private var words: NSTextStorage { sheet.storage }
    private var styler: Styler? {
        guard let page else { return nil }
        // 图不去取：里面写的地址是别人给的。
        return Styler(page: page) { .init(target: $0, label: "") } diagram: { [weak self] source, isOpen in
            Diagrams.shared.state(source, skin: page.skin, size: page.size, isOpen: isOpen) { self?.redraw() }
        }
    }

    /// 能点的几处，给读屏的转着选：叫什么，点了去哪里。点不动的一处都没有。
    var goals: [(name: String, act: () -> Void)] {
        guard let follow else { return [] }
        var (out, seen) = ([(name: String, act: () -> Void)](), Set<String>())
        words.enumerateAttribute(.goal, in: NSRange(location: 0, length: words.length)) { value, range, _ in
            guard let goal = value as? Goal, seen.insert(goal.target + "#" + (goal.anchor ?? "")).inserted else { return }
            let own = words.mutableString.substring(with: range), number = goal.target.hasPrefix("[") ? Int(goal.target.dropFirst().dropLast()) : nil
            out.append((number.map { "出处 \($0)" + (source($0).map { "：\($0)" } ?? "") } ?? Self.shown(own), { follow(goal) }))
        }
        return out
    }

    /// 链接露在外面的那几个字，记号不念。
    private static func shown(_ words: String) -> String {
        let label = words.wholeMatch(of: /\[\[(?:[^\]|]*\|)?([^\]]*)\]\]/)?.1 ?? words.wholeMatch(of: /\[(.*?)\]\(.*\)/)?.1
        return label.map(String.init) ?? words
    }

    // MARK: 添

    func append(_ more: String) {
        guard !more.isEmpty else { return }
        text += more
        let all = tail + more, end = all.lastIndex { !$0.isWhitespace }.map(all.index(after:)) ?? all.startIndex
        tail = String(all[end...])
        let fresh = String(all[..<end])
        guard !fresh.isEmpty else { return }
        let at = draft.units.count
        draft.edit(at..<at, with: fresh)
        // 还没上屏、不知道多宽的，等知道了一起排。
        guard page != nil else { return }
        sheet.restyle { $0.replaceCharacters(in: NSRange(location: $0.length, length: 0), with: fresh) }
        lay()
    }

    /// 整个换掉。
    func replace(with new: String, numbers: Set<Int> = []) {
        guard new != text || numbers != self.numbers else { return }
        (text, tail, self.numbers, draft, ticket) = ("", "", numbers, Draft(""), 0)
        if page != nil { sheet.restyle { $0.setAttributedString(NSAttributedString()) } }
        height = 0
        append(new)
    }

    // MARK: 排

    /// 多宽、用哪套主题。变了就整个重排。
    func use(_ skin: Skin, width: CGFloat, scale: CGFloat, fonts: Int) {
        guard width >= 40 else { return }
        let next = PageStyle(skin: skin, room: width, isCompact: true, scale: scale, isBare: true)
        if let page, page == next, fonts == self.fonts { return }
        let isFirst = page == nil
        (page, self.fonts, ticket) = (next, fonts, 0)
        sheet.widen(to: next.width)
        if isFirst { sheet.restyle { $0.replaceCharacters(in: NSRange(location: 0, length: $0.length), with: draft.text) } }
        lay()
    }

    private static let nowhere = NSRange(location: NSNotFound, length: 0)

    private func lay() {
        guard let styler else { return }
        let isWhole = ticket == 0, paint = draft.paint(since: ticket, select: nil)
        ticket = paint.ticket
        sheet.restyle { text in
            styler.lay(paint.lines, into: text, caret: Self.nowhere)
            if !numbers.isEmpty { for line in paint.lines { mark(NSRange(line.range), in: text, styler.page) } }
        }
        if let first = paint.lines.first?.range.lowerBound, let last = paint.lines.last?.range.upperBound, first < last { words.ensureAttributesAreFixed(in: NSRange(first..<last)) }
        measure(from: isWhole ? 0 : paint.lines.first?.range.lowerBound ?? 0)
    }

    /// `place` 往后的是刚排的，别的早就排好了。
    private func measure(from place: Int) {
        let tall = draft.units.isEmpty ? 0 : sheet.tall(from: place).rounded(.up)
        if tall != height { height = tall }
    }

    /// 图表画好了，重排一次。
    private func redraw() {
        redrawing?.cancel()
        redrawing = Task {
            try? await Task.sleep(for: .milliseconds(60))
            guard !Task.isCancelled else { return }
            ticket = 0
            lay()
        }
    }

    /// `[3]` 变成一个能点的小号码，方括号收起来。代码里的不动。
    private func mark(_ range: NSRange, in text: NSTextStorage, _ page: PageStyle) {
        guard range.length > 2, let look = text.attribute(.look, at: range.location, effectiveRange: nil) as? LineLook, look.block != .code, !look.isFolded else { return }
        let line = text.mutableString.substring(with: range)
        guard line.contains("[") else { return }
        for match in line.matches(of: /\[(\d{1,3})\]/) {
            guard let number = Int(match.1), numbers.contains(number) else { continue }
            let own = NSRange(match.range, in: line), at = NSRange(location: range.location + own.location, length: own.length)
            guard text.attribute(.goal, at: at.location, effectiveRange: nil) == nil, text.attribute(.wash, at: at.location, effectiveRange: nil) == nil else { continue }
            let small = page.ui((page.size * 0.74 * 2).rounded() / 2, weight: 600), pad = PageStyle.washPad(page.size)
            text.addAttributes([.font: small, .foregroundColor: page.skin.platformColor(.washInk), .wash: Skin.Use.wash.rawValue, .goal: Goal(target: "[\(number)]", anchor: nil, isExternal: false), .kern: 0], range: at)
            for edge in [at.location, NSMaxRange(at) - 1] {
                text.addAttributes([.font: PlatformFont.systemFont(ofSize: 0.01), .foregroundColor: PlatformColor.clear, .kern: pad], range: NSRange(location: edge, length: 1))
                text.removeAttribute(.wash, range: NSRange(location: edge, length: 1))
            }
        }
    }
}

extension AnswerPage: @preconcurrency NSTextLayoutManagerDelegate {
    func textLayoutManager(_ manager: NSTextLayoutManager, textLayoutFragmentFor place: any NSTextLocation, in element: NSTextElement) -> NSTextLayoutFragment {
        guard let page, let words = (element as? NSTextParagraph)?.attributedString, words.length > 0, let look = words.attribute(.look, at: 0, effectiveRange: nil) as? LineLook else {
            return NSTextLayoutFragment(textElement: element, range: element.elementRange)
        }
        return LineFragment(element, look: look, page: page, sight: nil)
    }
}

extension NSTextLayoutManager {
    /// 排好的有多高。平常只有最后几行是新的，那几行要真的排过，不然是估的。
    fileprivate func tall(from place: Int) -> CGFloat {
        if let start = location(documentRange.location, offsetBy: place), let fresh = NSTextRange(location: start, end: documentRange.endLocation) { ensureLayout(for: fresh) }
        var end: CGFloat = 0
        enumerateTextLayoutFragments(from: documentRange.endLocation, options: [.reverse, .ensuresLayout]) { fragment in
            end = fragment.layoutFragmentFrame.maxY + fragment.bottomMargin
            return false
        }
        return end
    }
}

#if os(macOS)
/// 回答的那一片字。只能看、能选、能点，写不了。
final class AnswerSheet: NSTextView {
    private weak var owner: AnswerPage?
    private var ear: (any NSObjectProtocol)?

    static func make(_ owner: AnswerPage) -> AnswerSheet {
        let view = AnswerSheet(usingTextLayoutManager: true)
        view.owner = owner
        (view.isEditable, view.isSelectable, view.drawsBackground, view.isRichText) = (false, true, false, false)
        (view.isVerticallyResizable, view.isHorizontallyResizable) = (false, false)
        view.textContainerInset = .zero
        view.textContainer?.lineFragmentPadding = 0
        view.textContainer?.widthTracksTextView = false
        view.textLayoutManager?.delegate = owner
        view.setAccessibilityIdentifier("answer")
        return view
    }

    var storage: NSTextStorage { textStorage ?? NSTextStorage() }

    func widen(to width: CGFloat) { textContainer?.size = NSSize(width: width, height: 0) }
    fileprivate func tall(from place: Int) -> CGFloat { textLayoutManager?.tall(from: place) ?? 0 }

    func restyle(_ change: (NSTextStorage) -> Void) {
        textLayoutManager?.textContentManager?.performEditingTransaction {
            storage.beginEditing()
            change(storage)
            storage.endEditing()
        }
        needsLayout = true
    }

    /// 外面的那一层在滚，露出来的要跟着排。
    override func viewDidMoveToWindow() {
        super.viewDidMoveToWindow()
        ear.map(NotificationCenter.default.removeObserver)
        ear = nil
        guard window != nil, let clip = enclosingScrollView?.contentView else { return }
        clip.postsBoundsChangedNotifications = true
        ear = NotificationCenter.default.addObserver(forName: NSView.boundsDidChangeNotification, object: clip, queue: .main) { [weak self] _ in MainActor.assumeIsolated { self?.needsLayout = true } }
    }

    override func layout() {
        super.layout()
        textLayoutManager?.textViewportLayoutController.layoutViewport()
    }

    override func mouseDown(with event: NSEvent) {
        let point = convert(event.locationInWindow, from: nil)
        if event.clickCount == 1, let goal = textLayoutManager?.goal(at: point) { return owner?.follow?(goal) ?? () }
        super.mouseDown(with: event)
    }

    override func cursorUpdate(with event: NSEvent) {
        if textLayoutManager?.goal(at: convert(event.locationInWindow, from: nil)) != nil { NSCursor.pointingHand.set() } else { super.cursorUpdate(with: event) }
    }

    /// 整段是一个，里面的链接、编号转着选。
    override func accessibilityCustomActions() -> [NSAccessibilityCustomAction]? {
        owner?.goals.map { goal in
            NSAccessibilityCustomAction(name: goal.name) {
                goal.act()
                return true
            }
        }
    }

    /// 自己不滚，交给外面的那一层。
    override func scrollWheel(with event: NSEvent) { nextResponder?.scrollWheel(with: event) }
}
#else
/// 回答的那一片字。只能看、能选、能点，写不了。
final class AnswerSheet: UITextView {
    private weak var owner: AnswerPage?
    private lazy var tap = UITapGestureRecognizer(target: self, action: #selector(tapped))

    static func make(_ owner: AnswerPage) -> AnswerSheet {
        let view = AnswerSheet(frame: .zero, textContainer: nil)
        view.owner = owner
        (view.isEditable, view.isSelectable, view.backgroundColor) = (false, true, .clear)
        // 滚归外面那一层。关掉 `isScrollEnabled` 的话，它按自己现在的高矮去排，刚写一行就只排得下一行。
        (view.showsVerticalScrollIndicator, view.showsHorizontalScrollIndicator, view.scrollsToTop, view.contentInsetAdjustmentBehavior) = (false, false, false, .never)
        view.panGestureRecognizer.isEnabled = false
        view.textContainerInset = .zero
        view.textContainer.lineFragmentPadding = 0
        view.textLayoutManager?.delegate = owner
        view.accessibilityIdentifier = "answer"
        view.tap.delegate = view
        view.addGestureRecognizer(view.tap)
        return view
    }

    var storage: NSTextStorage { textStorage }

    func widen(to width: CGFloat) {
        textContainer.widthTracksTextView = false
        textContainer.size = CGSize(width: width, height: 0)
    }

    fileprivate func tall(from place: Int) -> CGFloat { textLayoutManager?.tall(from: place) ?? 0 }

    /// 露出来的是哪一截。它有多高就摆多少，两万字全露着的话，每添几个字都要整片重摆一遍。
    fileprivate var sight: Range<CGFloat>? { didSet { if sight != oldValue { superview?.setNeedsLayout() } } }

    func window(in room: CGRect) -> CGRect {
        guard let sight else { return room }
        let top = min(max(0, sight.lowerBound), max(0, room.height - 1)), end = min(max(top + 1, sight.upperBound), max(top + 1, room.height))
        return CGRect(x: 0, y: top, width: room.width, height: end - top)
    }

    /// 摆在哪里就露哪里的字，它自己不许滚。
    override var frame: CGRect { didSet { if contentOffset.y != frame.minY { contentOffset = frame.origin } } }
    override var contentOffset: CGPoint {
        get { super.contentOffset }
        set { super.contentOffset = CGPoint(x: 0, y: frame.minY) }
    }

    func restyle(_ change: (NSTextStorage) -> Void) {
        textLayoutManager?.textContentManager?.performEditingTransaction {
            textStorage.beginEditing()
            change(textStorage)
            textStorage.endEditing()
        }
        setNeedsLayout()
    }

    @objc private func tapped() { if let goal = textLayoutManager?.goal(at: tap.location(in: self)) { owner?.follow?(goal) } }

    /// 整段是一个，里面的链接、编号转着选。
    override var accessibilityCustomActions: [UIAccessibilityCustomAction]? {
        get {
            owner?.goals.map { goal in
                UIAccessibilityCustomAction(name: goal.name) { _ in
                    goal.act()
                    return true
                }
            }
        }
        set {}
    }

    override func gestureRecognizerShouldBegin(_ gesture: UIGestureRecognizer) -> Bool {
        gesture === tap ? textLayoutManager?.goal(at: tap.location(in: self)) != nil : super.gestureRecognizerShouldBegin(gesture)
    }
}

extension AnswerSheet: Framing {}

extension AnswerSheet: UIGestureRecognizerDelegate {
    func gestureRecognizer(_ gesture: UIGestureRecognizer, shouldBeRequiredToFailBy other: UIGestureRecognizer) -> Bool { gesture === tap && other.view === self && other is UITapGestureRecognizer }
}
#endif

/// 摆一段回答。多宽由外面定，多高它自己量。
struct AnswerView: View {
    let page: AnswerPage
    @Environment(\.skin) private var skin
    @Environment(\.fontsArrived) private var fonts
    @ScaledMetric(relativeTo: .body) private var unit = 1.0

    #if os(macOS)
    private static let share = 0.84
    #else
    private static let share = 0.94
    #endif

    var body: some View {
        // 高度变了只有这一层重算。
        let height = page.height
        Sheet(sheet: page.sheet).frame(maxWidth: .infinity).frame(height: max(1, height), alignment: .topLeading)
            .onGeometryChange(for: CGFloat.self) { $0.size.width } action: { page.use(skin, width: $0, scale: Self.share * unit, fonts: fonts) }
            #if os(iOS)
            .onGeometryChange(for: Range<CGFloat>?.self) { Self.sight($0.bounds(of: .scrollView)) } action: { page.sheet.sight = $0 }
            #endif
            .onChange(of: Dress(skin: skin.id, unit: unit, fonts: fonts)) { if let width = page.page?.width { page.use(skin, width: width, scale: Self.share * unit, fonts: fonts) } }
    }

    #if os(iOS)
    /// 上下多留一截，翻过一截才算变了。
    nonisolated private static func sight(_ seen: CGRect?) -> Range<CGFloat>? {
        guard let seen else { return nil }
        let step: CGFloat = 240, top = (seen.minY / step).rounded(.down) * step - step
        return top..<max(top, (seen.maxY / step).rounded(.up) * step + step)
    }
    #endif

    private struct Dress: Equatable { var skin: String, unit: Double, fonts: Int }

    #if os(macOS)
    private struct Sheet: NSViewRepresentable {
        let sheet: AnswerSheet
        func makeNSView(context: Context) -> Holder<AnswerSheet> { Holder(sheet) }
        func updateNSView(_ holder: Holder<AnswerSheet>, context: Context) { holder.put(sheet) }
    }
    #else
    private struct Sheet: UIViewRepresentable {
        let sheet: AnswerSheet
        func makeUIView(context: Context) -> Holder<AnswerSheet> { Holder(sheet) }
        func updateUIView(_ holder: Holder<AnswerSheet>, context: Context) { holder.put(sheet) }
    }
    #endif
}
