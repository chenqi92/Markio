import MarkioLibrary
import MarkioText
import SwiftUI

// MARK: - 1. 最多 8×8 拖选插表网格

struct TableGridPicker: View {
    let onPick: (Int, Int) -> Void
    @Environment(\.skin) private var skin
    @State private var hoverRows = 2
    @State private var hoverCols = 3

    var body: some View {
        VStack(spacing: 10) {
            Text("\(hoverRows) × \(hoverCols)").font(skin.digits(13)).foregroundStyle(skin.color(.ink2))
            VStack(spacing: 4) {
                ForEach(1...8, id: \.self) { r in
                    HStack(spacing: 4) {
                        ForEach(1...8, id: \.self) { c in
                            let active = r <= hoverRows && c <= hoverCols
                            RoundedRectangle(cornerRadius: 3)
                                .fill(active ? skin.color(.accent).opacity(0.24) : skin.color(.sunk))
                                .overlay {
                                    RoundedRectangle(cornerRadius: 3)
                                        .strokeBorder(active ? skin.color(.accent) : skin.color(.line), lineWidth: 1)
                                }
                                .frame(width: 20, height: 20)
                                .onHover { over in
                                    if over {
                                        hoverRows = r
                                        hoverCols = c
                                    }
                                }
                                .onTapGesture {
                                    onPick(r, c)
                                }
                        }
                    }
                }
            }
            .gesture(
                DragGesture(minimumDistance: 0)
                    .onChanged { value in
                        let c = min(8, max(1, Int(value.location.x / 24) + 1))
                        let r = min(8, max(1, Int(value.location.y / 24) + 1))
                        hoverRows = r
                        hoverCols = c
                    }
                    .onEnded { _ in
                        onPick(hoverRows, hoverCols)
                    }
            )
        }
        .padding(12)
        .background(skin.color(.raised))
    }
}

// MARK: - 2. 表格专用操作条（手机键盘上方，及桌面表格侧边/底边小加号）

struct TableActionStrip: View {
    let editor: Editor
    @Environment(\.skin) private var skin

    var body: some View {
        ScrollView(.horizontal) {
            HStack(spacing: 2) {
                item("arrow.backward", "上一格") { _ = editor.stepTableCell(forward: false) }
                item("arrow.forward", "下一格") { _ = editor.stepTableCell(forward: true) }
                Divider().frame(height: 20).padding(.horizontal, 3)
                item("plus.rectangle.on.rectangle", "下加一行") { _ = editor.applyTable(.insertRow(.below)) }
                item("rectangle.badge.plus", "右加一列") { _ = editor.applyTable(.insertColumn(.right)) }
                Menu {
                    Button("左对齐", systemImage: "text.alignleft") { _ = editor.applyTable(.align(.left)) }
                    Button("居中", systemImage: "text.aligncenter") { _ = editor.applyTable(.align(.center)) }
                    Button("右对齐", systemImage: "text.alignright") { _ = editor.applyTable(.align(.right)) }
                    Button("不对齐", systemImage: "minus") { _ = editor.applyTable(.align(.none)) }
                } label: { icon("text.aligncenter", "对齐") }
                Menu {
                    Button("上移一行", systemImage: "arrow.up") { _ = editor.applyTable(.moveRow(.up)) }
                    Button("下移一行", systemImage: "arrow.down") { _ = editor.applyTable(.moveRow(.down)) }
                    Button("左移一列", systemImage: "arrow.left") { _ = editor.applyTable(.moveColumn(.left)) }
                    Button("右移一列", systemImage: "arrow.right") { _ = editor.applyTable(.moveColumn(.right)) }
                } label: { icon("arrow.up.arrow.down.and.arrow.left.and.right", "挪动") }
                Menu {
                    Button("上面加一行", systemImage: "arrow.up.to.line") { _ = editor.applyTable(.insertRow(.above)) }
                    Button("左边加一列", systemImage: "arrow.left.to.line") { _ = editor.applyTable(.insertColumn(.left)) }
                    Divider()
                    Button("删掉这一行", systemImage: "trash", role: .destructive) { _ = editor.applyTable(.removeRow) }
                    Button("删掉这一列", systemImage: "trash", role: .destructive) { _ = editor.applyTable(.removeColumn) }
                } label: { icon("trash", "增删") }
                Button { editor.undoManager.undo() } label: { icon("arrow.uturn.backward", "撤销") }.disabled(!editor.canUndo)
            }
            .padding(.horizontal, 6)
        }
        .scrollIndicators(.hidden)
        .foregroundStyle(skin.color(.ink))
        .frame(height: 48)
        .floating(in: .capsule, skin: skin)
        .padding(.horizontal, 12)
        .padding(.bottom, 8)
    }

    private func item(_ symbol: String, _ label: String, action: @escaping () -> Void) -> some View {
        Button(action: action) { icon(symbol, label) }
    }

    private func icon(_ symbol: String, _ name: String) -> some View {
        Image(systemName: symbol).font(.system(size: 16.5, weight: .medium)).frame(width: 42, height: 44).contentShape(.rect).accessibilityLabel(name)
    }
}

// MARK: - 3. 桌面悬浮气泡工具条（选中文字停一下冒出；手机用系统编辑菜单）

#if os(macOS)
struct SelectionBubbleOverlay: View {
    let editor: Editor
    let room: CGSize
    @AppStorage("showsBubbleBar") private var showsBubbleBar = true
    @Environment(\.skin) private var skin
    @State private var anchorBox: CGRect?
    @State private var settleTask: Task<Void, Never>?

    var body: some View {
        Group {
            if showsBubbleBar, !editor.isLocked, editor.isDoc, editor.mode != .code,
               let box = anchorBox, editor.caret.picked > 0 {
                bubbleContent
                    .position(
                        x: min(max(180, box.midX), max(180, room.width - 180)),
                        y: box.minY > 56 ? box.minY - 26 : min(room.height - 32, box.maxY + 26)
                    )
                    .transition(.opacity)
            }
        }
        .onChange(of: editor.caret) { refreshBubble() }
    }

    private var bubbleContent: some View {
        HStack(spacing: 2) {
            Menu {
                ForEach(1...6, id: \.self) { lv in
                    Button("\(lv) 级标题") { editor.press(.heading(level: lv)) }
                }
                Button("正文") { editor.press(.body) }
            } label: {
                HStack(spacing: 2) {
                    Image(systemName: "textformat.size").font(.system(size: 12.5, weight: .semibold))
                    Image(systemName: "chevron.down").font(.system(size: 8.5, weight: .bold)).foregroundStyle(skin.color(.ink2))
                }
                .padding(.horizontal, 7)
                .frame(height: 24)
                .background(skin.color(.sunk), in: .capsule)
            }
            .menuStyle(.borderlessButton)
            .menuIndicator(.hidden)
            .fixedSize()
            .padding(.trailing, 3)

            bubbleButton("bold", "加粗") { editor.press(.strong) }
            bubbleButton("italic", "斜体") { editor.press(.emphasis) }
            bubbleButton("highlighter", "标记") { editor.press(.highlight) }
            bubbleButton("underline", "下划线") { editor.toggleUnderlineTag() }
            bubbleButton("strikethrough", "删除线") { editor.press(.strike) }

            Divider().frame(height: 14).padding(.horizontal, 3)

            bubbleButton("chevron.left.forwardslash.chevron.right", "代码") { editor.press(.code) }
            bubbleButton("link", "链接") { editor.press(.link) }
            bubbleButton("textformat.abc.dottedunderline", "中英文加空格") { editor.applyCjkSpacing() }

            if editor.model.store.mind.isReady, let rewriteJob = Mind.catalogue.jobs.first {
                Divider().frame(height: 14).padding(.horizontal, 3)
                Menu {
                    ForEach(Mind.catalogue.jobs.filter { $0.on == .selection }) { job in
                        Button(job.name) { editor.start(job) }
                    }
                } label: {
                    HStack(spacing: 3) {
                        Image(systemName: "sparkles").font(.system(size: 11.5, weight: .semibold))
                        Text("润色").font(skin.font(.ui, 11.5, weight: 600))
                    }
                    .foregroundStyle(skin.color(.accent))
                    .padding(.horizontal, 8)
                    .frame(height: 24)
                    .background(skin.color(.wash), in: .capsule)
                }
                .menuStyle(.borderlessButton)
                .menuIndicator(.hidden)
                .fixedSize()
                .help(rewriteJob.name)
            }
        }
        .buttonStyle(.plain)
        .foregroundStyle(skin.color(.ink))
        .padding(.horizontal, 8)
        .padding(.vertical, 4)
        .background(skin.color(.raised), in: RoundedRectangle(cornerRadius: min(10, max(5, skin.shape.radius))))
        .overlay {
            RoundedRectangle(cornerRadius: min(10, max(5, skin.shape.radius)))
                .strokeBorder(skin.color(.line), lineWidth: 1)
        }
        .shadow(color: .black.opacity(0.14), radius: 10, y: 4)
    }

    private func bubbleButton(_ symbol: String, _ tip: String, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Image(systemName: symbol).font(.system(size: 13, weight: .medium)).frame(width: 28, height: 28).contentShape(.rect)
        }
        .pointerHover(cornerRadius: 5, wash: skin.color(.wash))
        .help(tip)
    }

    private func refreshBubble() {
        settleTask?.cancel()
        guard showsBubbleBar, !editor.isLocked, editor.caret.picked > 0 else {
            if anchorBox != nil { Motion.run(Motion.hover) { anchorBox = nil } }
            return
        }
        settleTask = Task {
            try? await Task.sleep(for: .milliseconds(180))
            guard !Task.isCancelled,
                  let sel = editor.selection, sel.length > 0,
                  let range = Range(sel),
                  let box = editor.surface?.box(of: range)
            else { return }
            Motion.run(Motion.hover) { anchorBox = box }
        }
    }
}
#endif

// MARK: - 4. 段落左边块把手、代码块右上角（拷贝/换语言）与表格右侧/下侧加号

struct PageBlockChromeOverlay: View {
    let editor: Editor
    let room: CGSize
    @Environment(\.skin) private var skin
    @State private var currentBlockBox: CGRect?
    @State private var currentBlockKind: Block.Kind?
    @State private var currentBlockOffset: Int?
    @State private var currentTableBox: CGRect?
    @State private var isDraggingBlock = false

    private static let commonLanguages = ["swift", "kotlin", "csharp", "go", "python", "javascript", "typescript", "bash", "json", "sql", "html", "css", "markdown", ""]

    var body: some View {
        ZStack(alignment: .topLeading) {
            // 1) 段落左侧块操作组（随鼠标悬停或当前光标浮出：+ 就地插入块，≡ 转换/拖拽/移动段）
            if !editor.isLocked, editor.isDoc, editor.mode == .page,
               let box = currentBlockBox, let offset = currentBlockOffset,
               box.minY >= 24, box.minY <= room.height - 28 {
                blockGutterControls(offset: offset)
                    .position(x: max(24, box.minX - 24), y: box.minY + 13)
            }

            // 2) 代码块右上角：拷贝 + 换语言
            if editor.isDoc, editor.mode == .page, currentBlockKind == .code,
               let box = currentBlockBox, let offset = currentBlockOffset,
               box.minY >= 24, box.minY <= room.height - 32 {
                codeBlockCorner(offset: offset)
                    .position(x: min(room.width - 68, box.maxX - 58), y: box.minY + 16)
            }

            // 3) 表格右边加一列、下边加一行的小加号
            if !editor.isLocked, editor.isDoc, editor.mode == .page,
               let tBox = currentTableBox,
               tBox.maxY >= 40, tBox.minY <= room.height - 40 {
                Button { _ = editor.applyTable(.insertColumn(.right)) } label: {
                    Image(systemName: "plus").font(.system(size: 11, weight: .semibold))
                        .foregroundStyle(skin.color(.ink2))
                        .frame(width: 20, height: 20)
                        .background(skin.color(.raised), in: Circle())
                        .overlay { Circle().strokeBorder(skin.color(.line), lineWidth: 1) }
                }
                .buttonStyle(.plain)
                .help("右边加一列")
                .position(x: min(room.width - 14, tBox.maxX + 12), y: tBox.midY)

                Button { _ = editor.applyTable(.insertRow(.below)) } label: {
                    Image(systemName: "plus").font(.system(size: 11, weight: .semibold))
                        .foregroundStyle(skin.color(.ink2))
                        .frame(width: 20, height: 20)
                        .background(skin.color(.raised), in: Circle())
                        .overlay { Circle().strokeBorder(skin.color(.line), lineWidth: 1) }
                }
                .buttonStyle(.plain)
                .help("下面加一行")
                .position(x: tBox.midX, y: min(room.height - 14, tBox.maxY + 11))
            }
        }
        .onChange(of: editor.caret) { refreshBoxes() }
        .onChange(of: editor.hoveredBlockCharIndex) { refreshBoxes() }
    }

    private func blockGutterControls(offset: Int) -> some View {
        HStack(spacing: 1) {
            Menu {
                ForEach(FormatItem.commands) { item in
                    Button(item.name, systemImage: item.symbol) {
                        let clamped = min(max(0, offset), (editor.draft.text as NSString).length)
                        editor.surface?.rewrite(select: NSRange(location: clamped, length: 0)) { _ in }
                        if item.name == "表格" {
                            editor.showsTableGrid = true
                        } else {
                            editor.tap(item)
                        }
                    }
                }
            } label: {
                Image(systemName: "plus")
                    .font(.system(size: 10.5, weight: .semibold))
                    .foregroundStyle(skin.color(.ink3))
                    .frame(width: 19, height: 22)
                    .contentShape(.rect)
                    .pointerHover(cornerRadius: 4, wash: skin.color(.wash))
            }
            .menuStyle(.borderlessButton)
            .menuIndicator(.hidden)
            .help("插入块（也可在行首输入 /）")

            blockHandle(offset: offset)
        }
    }

    private func blockHandle(offset: Int) -> some View {
        Menu {
            Button("上移", systemImage: "arrow.up") { editor.moveParagraphBlock(at: offset, up: true) }
            Button("下移", systemImage: "arrow.down") { editor.moveParagraphBlock(at: offset, up: false) }
            Button("再来一份", systemImage: "plus.square.on.square") { editor.duplicateParagraphBlock(at: offset) }
            Menu("换成", systemImage: "arrow.triangle.2.circlepath") {
                ForEach(Editor.BlockConversion.allCases) { target in
                    Button(target.rawValue) { editor.convertParagraphBlock(at: offset, to: target) }
                }
            }
            Button("拷贝这一段的链接", systemImage: "link") { editor.copyBlockLink(at: offset) }
            Divider()
            Button("删除", systemImage: "trash", role: .destructive) { editor.deleteParagraphBlock(at: offset) }
        } label: {
            Image(systemName: "line.3.horizontal")
                .font(.system(size: 11, weight: .medium))
                .foregroundStyle(skin.color(.ink3))
                .frame(width: 22, height: 22)
                .contentShape(.rect)
                .pointerHover(cornerRadius: 5, wash: skin.color(.wash))
        }
        .menuStyle(.borderlessButton)
        .menuIndicator(.hidden)
        .simultaneousGesture(
            DragGesture(minimumDistance: 18)
                .onEnded { value in
                    if value.translation.height < -22 {
                        editor.moveParagraphBlock(at: offset, up: true)
                    } else if value.translation.height > 22 {
                        editor.moveParagraphBlock(at: offset, up: false)
                    }
                }
        )
    }

    private func codeBlockCorner(offset: Int) -> some View {
        HStack(spacing: 4) {
            Button {
                editor.copyCodeBlock(at: offset)
            } label: {
                Image(systemName: "doc.on.doc").font(.system(size: 11.5))
                    .frame(width: 24, height: 22)
                    .contentShape(.rect)
            }
            .buttonStyle(.plain)
            .help("拷贝代码")

            if !editor.isLocked {
                Menu {
                    ForEach(Self.commonLanguages, id: \.self) { lang in
                        Button(lang.isEmpty ? "纯文本" : lang) {
                            editor.changeCodeBlockLanguage(at: offset, to: lang)
                        }
                    }
                    Divider()
                    Button("删除整块代码", role: .destructive) {
                        editor.deleteParagraphBlock(at: offset)
                    }
                } label: {
                    Image(systemName: "chevron.left.forwardslash.chevron.right").font(.system(size: 11))
                        .frame(width: 24, height: 22)
                        .contentShape(.rect)
                }
                .menuStyle(.borderlessButton)
                .menuIndicator(.hidden)
                .help("换语言")
            }
        }
        .foregroundStyle(skin.color(.ink2))
        .padding(.horizontal, 4)
        .background(skin.color(.raised).opacity(0.92), in: RoundedRectangle(cornerRadius: 6))
        .overlay { RoundedRectangle(cornerRadius: 6).strokeBorder(skin.color(.line), lineWidth: 0.8) }
    }

    private func refreshBoxes() {
        let probePlace = editor.hoveredBlockCharIndex ?? editor.caret.place
        guard editor.isDoc, editor.mode == .page, let place = probePlace else {
            currentBlockBox = nil
            currentTableBox = nil
            return
        }
        let text = editor.draft.text
        let ns = text as NSString
        let totalLen = ns.length
        guard place >= 0, place <= totalLen else {
            currentBlockBox = nil
            currentTableBox = nil
            return
        }
        // 大文档只截取光标附近的局部段落窗口分析，绝不在每次按键时扫整兆正文。
        let windowStart: Int
        let sliceText: String
        if totalLen <= 32_768 {
            windowStart = 0
            sliceText = text
        } else {
            var from = max(0, place - 8_192)
            if from > 0 {
                let backSearch = ns.range(of: "\n\n", options: .backwards, range: NSRange(location: from, length: place - from))
                if backSearch.location != NSNotFound {
                    from = backSearch.location + backSearch.length
                } else {
                    from = ns.lineRange(for: NSRange(location: from, length: 0)).location
                }
            }
            var to = min(totalLen, place + 8_192)
            if to < totalLen {
                let fwdSearch = ns.range(of: "\n\n", options: [], range: NSRange(location: place, length: to - place))
                if fwdSearch.location != NSNotFound {
                    to = fwdSearch.location
                } else {
                    let lr = ns.lineRange(for: NSRange(location: to, length: 0))
                    to = lr.location + lr.length
                }
            }
            if from > place { from = place }
            if to < place { to = place }
            windowStart = from
            sliceText = ns.substring(with: NSRange(location: from, length: to - from))
        }
        let localPlace = place - windowStart
        let blocks = analyze(sliceText).blocks
        if let block = blocks.first(where: { localPlace >= $0.range.lowerBound && localPlace <= $0.range.upperBound }) {
            let globalRange = (windowStart + block.range.lowerBound)..<(windowStart + block.range.upperBound)
            currentBlockOffset = globalRange.lowerBound
            currentBlockKind = block.kind
            currentBlockBox = editor.surface?.box(of: globalRange)
            currentTableBox = block.kind == .table ? currentBlockBox : nil
        } else {
            currentBlockOffset = place
            currentBlockKind = nil
            currentBlockBox = editor.surface?.box(of: place..<min(totalLen, place + 1))
            currentTableBox = nil
        }
    }
}

// MARK: - 5. 链接就地编辑小框与双链 0.4s 悬停看一眼小卡片

struct LinkEditSheet: View {
    let editor: Editor
    let link: MarkioText.Link
    @Environment(\.dismiss) private var dismiss
    @Environment(\.skin) private var skin
    @State private var labelText: String
    @State private var targetText: String

    init(editor: Editor, link: MarkioText.Link) {
        self.editor = editor
        self.link = link
        _labelText = State(initialValue: link.label ?? "")
        let fullTarget = if let anchor = link.anchor, !anchor.isEmpty { "\(link.target)#\(anchor)" } else { link.target }
        _targetText = State(initialValue: fullTarget)
    }

    var body: some View {
        NavigationStack {
            Form {
                TextField("文字", text: $labelText)
                TextField("地址", text: $targetText)
                    #if os(iOS)
                    .textInputAutocapitalization(.never)
                    .autocorrectionDisabled()
                    #endif
                if !editor.isLocked {
                    Button("去掉链接", role: .destructive) {
                        editor.removeLinkShell(link)
                        dismiss()
                    }
                }
            }
            .formStyle(.grouped)
            .listPaper(skin)
            .navigationTitle("改链接")
            #if os(iOS)
            .navigationBarTitleDisplayMode(.inline)
            #endif
            .toolbar {
                ToolbarItem(placement: .cancellationAction) { Button("取消") { dismiss() } }
                ToolbarItem(placement: .confirmationAction) {
                    Button("好") {
                        editor.updateLink(link, newLabel: labelText.trimmingCharacters(in: .whitespaces), newTarget: targetText.trimmingCharacters(in: .whitespaces))
                        dismiss()
                    }
                    .disabled(targetText.trimmingCharacters(in: .whitespaces).isEmpty)
                }
            }
        }
        #if os(macOS)
        .frame(width: 360, height: 220)
        #endif
    }
}

struct WikiPreviewCard: View {
    let title: String
    let content: String
    let onOpen: () -> Void
    @Environment(\.skin) private var skin

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            HStack {
                Text(title).themed(.heading, 14.5, weight: 600, .heading).lineLimit(1)
                Spacer()
                Button("打开", action: onOpen).font(.caption).buttonStyle(.plain).foregroundStyle(skin.color(.accent))
            }
            ScrollView {
                Text(content.isEmpty ? "（空）" : content)
                    .themed(.text, 13, .ink2)
                    .frame(maxWidth: .infinity, alignment: .leading)
            }
            .frame(maxHeight: 160)
        }
        .padding(12)
        .frame(width: 280)
        .background(skin.color(.raised), in: RoundedRectangle(cornerRadius: min(10, skin.shape.radius)))
        .overlay {
            RoundedRectangle(cornerRadius: min(10, skin.shape.radius))
                .strokeBorder(skin.color(.line), lineWidth: 1)
        }
        .shadow(color: .black.opacity(0.14), radius: 12, y: 4)
    }
}
