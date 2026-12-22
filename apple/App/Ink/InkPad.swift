import MarkioCore
import SwiftUI

#if os(iOS)
/// 手里拿的是什么。
enum PenTool: String, CaseIterable, Identifiable {
    case pen, marker, red, eraser
    var id: Self { self }

    var name: String {
        switch self {
        case .pen: "墨笔"
        case .marker: "荧光笔"
        case .red: "朱笔"
        case .eraser: "橡皮"
        }
    }

    var symbol: String {
        switch self {
        case .pen: "pencil.tip"
        case .marker: "highlighter"
        case .red: "pencil.and.scribble"
        case .eraser: "eraser"
        }
    }

    var canvas: InkCanvasView.Tool {
        switch self {
        case .pen: .draw(.pen, .ink, width: 2.4)
        case .marker: .draw(.marker, .ink, width: 18)
        case .red: .draw(.pen, .alert, width: 2.2)
        case .eraser: .erase(whole: false, radius: 9)
        }
    }
}

@MainActor @Observable
final class InkSheet {
    let canvas: InkCanvasView
    var tool: PenTool = .pen { didSet { canvas.tool = tool.canvas } }
    private(set) var canUndo = false

    init(paper: InkPaper) {
        canvas = InkCanvasView(paper: paper)
        canvas.tool = tool.canvas
        canvas.onChange = { [weak self] in self?.canUndo = true }
        // 模拟器里没有笔，手指也能写。
        #if targetEnvironment(simulator)
        canvas.acceptsFinger = true
        #endif
    }
}

struct InkPadScreen: View {
    let sheet: InkSheet
    @Environment(\.skin) private var skin

    var body: some View {
        NavigationStack {
            InkCanvas(sheet: sheet)
                .background(skin.color(.page))
                .toolbar {
                    ToolbarItemGroup(placement: .bottomBar) {
                        ForEach(PenTool.allCases) { tool in
                            Button(tool.name, systemImage: tool.symbol) { sheet.tool = tool }
                                .tint(sheet.tool == tool ? skin.color(.accent) : skin.color(.ink2))
                                .accessibilityAddTraits(sheet.tool == tool ? .isSelected : [])
                        }
                        Button("撤销", systemImage: "arrow.uturn.backward") { sheet.canvas.undo() }
                            .disabled(!sheet.canUndo)
                    }
                }
        }
    }
}

private struct InkCanvas: UIViewRepresentable {
    let sheet: InkSheet
    func makeUIView(context: Context) -> InkCanvasView { sheet.canvas }
    func updateUIView(_ view: InkCanvasView, context: Context) {}
}
#endif
