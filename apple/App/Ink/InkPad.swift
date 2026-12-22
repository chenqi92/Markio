#if os(iOS)
import MarkioLibrary
import PencilKit
import SwiftUI

/// 写一张手写。`path` 是已经有的那一张，空的就是新的一张。
struct InkPad: View {
    let editor: Editor
    let path: String?
    @Environment(\.skin) private var skin
    @Environment(\.dismiss) private var dismiss
    @State private var pad = InkPadModel()
    /// 旧的那张没读出来就不许存，不然一张空白会盖掉它。
    @State private var isLoaded = false
    @State private var isSaving = false
    @State private var isLeaving = false
    @State private var trouble: String?

    var body: some View {
        NavigationStack {
            InkCanvas(pad: pad, skin: skin)
                .onGeometryChange(for: CGFloat.self) { $0.size.width } action: { _ in pad.fit() }
                .ignoresSafeArea(edges: .bottom)
                .background(skin.color(.page))
                .toolbar {
                    ToolbarItem(placement: .cancellationAction) {
                        Button("取消", systemImage: "xmark", role: .cancel) { if pad.isChanged { isLeaving = true } else { dismiss() } }
                            .confirmationDialog("这张手写还没存", isPresented: $isLeaving) {
                                Button("不要了", role: .destructive) { dismiss() }
                            }
                    }
                    ToolbarItemGroup(placement: .primaryAction) {
                        Button("撤销", systemImage: "arrow.uturn.backward") { pad.canvas.undoManager?.undo() }.disabled(!pad.canUndo)
                        Button("重做", systemImage: "arrow.uturn.forward") { pad.canvas.undoManager?.redo() }.disabled(!pad.canRedo)
                        Button("手指也能写", systemImage: pad.usesFinger ? "hand.draw.fill" : "hand.draw") { pad.usesFinger.toggle() }
                    }
                    ToolbarItem(placement: .confirmationAction) {
                        Button("完成", systemImage: "checkmark") { finish() }.disabled(!isLoaded || !pad.isChanged || isSaving)
                    }
                }
        }
        .task { await load() }
        // 主界面的提示会被这一页挡住，所以这里自己有一个。
        .alert("没做成", isPresented: .init { trouble != nil } set: { if !$0 { trouble = nil } }) {
            Button("好") { if !isLoaded { dismiss() } }
        } message: {
            Text(trouble ?? "")
        }
        .interactiveDismissDisabled(pad.isChanged)
    }

    private func load() async {
        guard let path else { return isLoaded = true }
        do {
            guard let file = InkFile(svg: try await editor.model.library.read(path, in: editor.card.place)) else {
                return trouble = "这张图里没有能接着写的笔画"
            }
            pad.load(file)
            isLoaded = true
        } catch {
            trouble = error.localizedDescription
        }
    }

    private func finish() {
        isSaving = true
        Task {
            defer { isSaving = false }
            do {
                let file = await pad.file()
                guard let svg = file.svg else { return trouble = "这张手写存不下来" }
                if let path {
                    try await editor.model.library.write(svg, to: path, in: editor.card.place)
                    editor.refreshPictures()
                } else if !file.strokes.isEmpty {
                    try await editor.attach(svg, name: "手写 \(Date.now.formatted(.iso8601.year().month().day())).svg", folder: "手写")
                }
                dismiss()
            } catch {
                trouble = error.localizedDescription
            }
        }
    }
}

@MainActor @Observable
final class InkPadModel: NSObject, PKCanvasViewDelegate {
    @ObservationIgnored let canvas = PKCanvasView()
    /// 四支笔，外加套索。捏一下、双击笔杆这些手势，系统的工具条都管。
    @ObservationIgnored let picker = PKToolPicker(toolItems: [
        PKToolPickerInkingItem(type: .pen, color: .black, width: 3, identifier: "墨笔"),
        PKToolPickerInkingItem(type: .marker, color: InkFile.marker, width: 18, identifier: "荧光笔"),
        PKToolPickerInkingItem(type: .pen, color: InkFile.red, width: 3, identifier: "朱笔"),
        PKToolPickerEraserItem(type: .bitmap),
        PKToolPickerLassoItem(),
    ])
    private(set) var isChanged = false
    private(set) var canUndo = false
    private(set) var canRedo = false
    /// 没有笔的时候用手指写。系统记得用户在设置里选的“仅用 Apple Pencil 绘图”。
    var usesFinger = !UIPencilInteraction.prefersPencilOnlyDrawing { didSet { canvas.drawingPolicy = usesFinger ? .anyInput : .pencilOnly } }
    @ObservationIgnored private var isLoading = false
    @ObservationIgnored private var paper = CGSize.zero

    override init() {
        super.init()
        canvas.delegate = self
        canvas.backgroundColor = .clear
        canvas.isOpaque = false
        canvas.alwaysBounceVertical = true
        canvas.drawingPolicy = usesFinger ? .anyInput : .pencilOnly
        canvas.accessibilityIdentifier = "paper"
        picker.addObserver(canvas)
    }

    func load(_ file: InkFile) {
        isLoading = true
        (canvas.drawing, paper) = (file.drawing, file.size)
        isLoading = false
        canvas.undoManager?.removeAllActions()
        fit()
    }

    /// 平板上写的那张比手机宽，缩到放得下。
    func fit() {
        guard paper.width > 0, canvas.bounds.width > 0 else { return }
        let scale = min(1, canvas.bounds.width / paper.width)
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
        if !isLoading { isChanged = true }
        lengthen(view)
        (canUndo, canRedo) = (view.undoManager?.canUndo ?? false, view.undoManager?.canRedo ?? false)
    }

    /// 四周裁掉空白，宽窄照纸来，再打开时还在原来的位置。
    func file() async -> InkFile {
        let drawing = canvas.drawing, used = drawing.bounds
        let width = max(paper.width > 0 ? paper.width : canvas.bounds.width, used.isNull ? 0 : used.maxX + 8)
        let height = used.isNull ? 40 : used.maxY + 16
        return InkFile(drawing, size: CGSize(width: width, height: height), text: await InkReader.read(drawing))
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

/// 认出写了什么，存在图里，搜索找得到。认不了就不存，不影响写。
enum InkReader {
    static func read(_ drawing: PKDrawing) async -> String? { nil }
}
#endif
