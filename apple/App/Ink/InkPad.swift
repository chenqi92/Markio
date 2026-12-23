#if os(iOS)
import MarkioLibrary
import PencilKit
import SwiftUI

/// 写一张手写。停一会儿就自己存，切走、关掉都不丢。
struct InkPad: View {
    let pad: InkPadModel
    @Environment(\.skin) private var skin
    @Environment(\.dismiss) private var dismiss
    @Environment(\.scenePhase) private var phase
    @State private var isLeaving = false

    var body: some View {
        @Bindable var pad = pad
        NavigationStack {
            InkCanvas(pad: pad, skin: skin)
                .ignoresSafeArea(edges: .bottom)
                .background(skin.color(.page))
                .toolbar {
                    ToolbarItemGroup(placement: .primaryAction) {
                        Button("撤销", systemImage: "arrow.uturn.backward") { pad.canvas.undoManager?.undo() }.disabled(!pad.canUndo)
                        Button("重做", systemImage: "arrow.uturn.forward") { pad.canvas.undoManager?.redo() }.disabled(!pad.canRedo)
                        Button("手指也能写", systemImage: pad.usesFinger ? "hand.draw.fill" : "hand.draw") { pad.usesFinger.toggle() }
                    }
                    ToolbarItem(placement: .confirmationAction) {
                        Button("完成", systemImage: "checkmark") { finish() }.disabled(isLeaving)
                    }
                }
        }
        .task { await pad.load() }
        .onChange(of: phase) { if phase != .active { Task { await pad.save() } } }
        // 主界面的提示会被这一页挡住，所以这里自己有一个。
        .alert("没做成", isPresented: .init { pad.trouble != nil } set: { if !$0 { pad.trouble = nil } }) {
            if pad.isLoaded {
                Button("接着写", role: .cancel) {}
                Button("不要了", role: .destructive) { dismiss() }
            } else {
                Button("好") { dismiss() }
            }
        } message: {
            Text(pad.trouble ?? "")
        }
    }

    private func finish() {
        isLeaving = true
        Task {
            await pad.save()
            isLeaving = false
            guard pad.trouble == nil else { return }
            dismiss()
            await pad.read()
        }
    }
}

@MainActor @Observable
final class InkPadModel: NSObject, Identifiable, PKCanvasViewDelegate, Unfinished {
    @ObservationIgnored private let editor: Editor
    /// 已经放在哪里，空的就是还没存过的新的一张。
    @ObservationIgnored private var path: String?
    /// 旧的那张没读出来就不许存，不然一张空白会盖掉它。
    private(set) var isLoaded = false
    var trouble: String?
    /// 改到第几笔，存到第几笔。
    @ObservationIgnored private var now = 0
    @ObservationIgnored private var saved = 0
    /// 上回认出来的字。
    @ObservationIgnored private var words: String?
    @ObservationIgnored private var waiting: Task<Void, Never>?
    @ObservationIgnored private var writing: Task<Void, Never>?

    @ObservationIgnored let canvas = InkPaper()
    /// 四支笔，外加套索。捏一下、双击笔杆这些手势，系统的工具条都管。
    @ObservationIgnored let picker = PKToolPicker(toolItems: [
        PKToolPickerInkingItem(type: .pen, color: .black, width: 3, identifier: "墨笔"),
        PKToolPickerInkingItem(type: .marker, color: InkFile.marker, width: 18, identifier: "荧光笔"),
        PKToolPickerInkingItem(type: .pen, color: InkFile.red, width: 3, identifier: "朱笔"),
        PKToolPickerEraserItem(type: .bitmap),
        PKToolPickerLassoItem(),
    ])
    private(set) var canUndo = false
    private(set) var canRedo = false
    /// 没有笔的时候用手指写。系统记得用户在设置里选的“仅用 Apple Pencil 绘图”。
    var usesFinger = !UIPencilInteraction.prefersPencilOnlyDrawing { didSet { canvas.drawingPolicy = usesFinger ? .anyInput : .pencilOnly } }
    @ObservationIgnored private var isLoading = false
    @ObservationIgnored private var paper = CGSize.zero

    init(_ editor: Editor, path: String? = nil) {
        (self.editor, self.path) = (editor, path)
        super.init()
        canvas.onTurn = { [weak self] in self?.fit() }
        canvas.delegate = self
        canvas.backgroundColor = .clear
        canvas.isOpaque = false
        canvas.alwaysBounceVertical = true
        canvas.drawingPolicy = usesFinger ? .anyInput : .pencilOnly
        canvas.accessibilityIdentifier = "paper"
        editor.model.store.join(self)
        picker.addObserver(canvas)
    }

    // MARK: 读和存

    func load() async {
        guard !isLoaded else { return }
        guard let path else { return isLoaded = true }
        do {
            guard let file = InkFile(svg: try await editor.model.library.read(path, in: editor.card.place)) else {
                return trouble = "这张图里没有能接着写的笔画"
            }
            show(file)
            isLoaded = true
        } catch {
            trouble = error.localizedDescription
        }
    }

    /// 一次只存一份，存的时候又写了就接着再存。
    func save() async {
        waiting?.cancel()
        while let writing { await writing.value }
        guard isLoaded, now != saved else { return }
        let work = Task {
            await write()
            writing = nil
        }
        writing = work
        await work.value
    }

    /// 手写没有底稿可留，再存一次试试。
    func keepAside() async { await save() }

    private func write() async {
        let mark = now, file = file
        // 新的一张，写了又全擦掉了，就当没写过。
        if path == nil, file.strokes.isEmpty { return saved = mark }
        do {
            guard let svg = file.svg else { return trouble = "这张手写存不下来" }
            if let path {
                try await editor.model.library.write(svg, to: path, in: editor.card.place)
                editor.refreshPictures()
            } else {
                path = try await editor.attach(svg, name: "手写 \(Date.now.formatted(.iso8601.year().month().day())).svg", folder: "手写")
            }
            saved = mark
        } catch {
            trouble = error.localizedDescription
        }
    }

    /// 写完了，认一认写的是什么，存进图里和引用它的说明里。认不出来不影响写。
    func read() async {
        guard let path, let fresh = await InkReader.read(canvas.drawing), fresh != words ?? "" else { return }
        let last = words ?? ""
        words = fresh.isEmpty ? nil : fresh
        guard let svg = file.svg, (try? await editor.model.library.write(svg, to: path, in: editor.card.place)) != nil else { return }
        await editor.describe(path, as: fresh, was: last)
    }

    private func show(_ file: InkFile) {
        isLoading = true
        words = file.text
        (canvas.drawing, paper) = (file.drawing, file.size)
        isLoading = false
        canvas.undoManager?.removeAllActions()
        fit()
    }

    /// 平板上写的那张比手机宽，展开写的合上以后也是，缩到放得下。
    func fit() {
        let used = canvas.drawing.bounds, width = max(paper.width, used.isNull ? 0 : used.maxX + 8)
        guard width > 0, canvas.bounds.width > 0 else { return }
        let scale = min(1, canvas.bounds.width / width)
        (canvas.minimumZoomScale, canvas.maximumZoomScale) = (scale, scale)
        canvas.zoomScale = scale
        lengthen(canvas)
    }

    /// 写到底了就把纸接长。
    private func lengthen(_ view: PKCanvasView) {
        let need = max(view.bounds.height, view.drawing.bounds.maxY * view.zoomScale + view.bounds.height * 0.6)
        if view.contentSize.height < need { view.contentSize = CGSize(width: view.bounds.width, height: need) }
    }

    func canvasViewDrawingDidChange(_ view: PKCanvasView) {
        if !isLoading {
            now += 1
            waiting?.cancel()
            waiting = Task {
                try? await Task.sleep(for: .seconds(1.5))
                if !Task.isCancelled { Task { await save() } }
            }
        }
        lengthen(view)
        (canUndo, canRedo) = (view.undoManager?.canUndo ?? false, view.undoManager?.canRedo ?? false)
    }

    /// 四周裁掉空白，宽窄照纸来，再打开时还在原来的位置。
    private var file: InkFile {
        let drawing = canvas.drawing, used = drawing.bounds
        let width = max(paper.width > 0 ? paper.width : canvas.bounds.width, used.isNull ? 0 : used.maxX + 8)
        let height = used.isNull ? 40 : used.maxY + 16
        return InkFile(drawing, size: CGSize(width: width, height: height), text: words)
    }
}

/// 画布自己知道什么时候换了宽窄。
final class InkPaper: PKCanvasView {
    var onTurn: () -> Void = {}
    private var wide: CGFloat = 0

    override func layoutSubviews() {
        super.layoutSubviews()
        guard wide != bounds.width else { return }
        wide = bounds.width
        onTurn()
    }
}

private struct InkCanvas: UIViewRepresentable {
    let pad: InkPadModel
    let skin: Skin

    func makeUIView(context: Context) -> PKCanvasView { pad.canvas }

    func updateUIView(_ view: PKCanvasView, context: Context) {
        // 进了窗口才接得住工具条。
        Task {
            pad.picker.setVisible(true, forFirstResponder: view)
            view.becomeFirstResponder()
        }
    }
}

#endif
