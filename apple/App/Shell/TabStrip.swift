import MarkioLibrary
import SwiftUI
import UniformTypeIdentifiers

extension UTType {
    /// 正拖着换位置的标签。
    static let markioTab = UTType(exportedAs: "com.welape.markio.tab")
}

/// 开着的几篇排成一排，最左边是书架。
struct TabStrip: View {
    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin
    @State private var dragging: DocID?
    /// 排不下了，末尾给一个列出全部的菜单。
    @State private var isTight = false
    @State private var isHomeHover = false

    #if os(macOS)
    static let height: CGFloat = 34
    #else
    static let height: CGFloat = 42
    #endif

    private var tabs: Tabs { model.tabs }

    var body: some View {
        // 同名的几篇，后面跟上在哪个文件夹。
        let notes = tabs.notes(model.rooms)
        HStack(spacing: 0) {
            home
            ScrollViewReader { reader in
                ScrollView(.horizontal) {
                    HStack(spacing: 0) {
                        ForEach(tabs.list) { tab in
                            TabCell(tab: tab, isOn: model.doc == tab.id, folder: notes[tab.id] ?? "")
                                .opacity(dragging == tab.id ? 0.4 : 1)
                                .onDrag {
                                    dragging = tab.id
                                    let provider = TabInHand { if dragging == tab.id { dragging = nil } }
                                    provider.registerDataRepresentation(forTypeIdentifier: UTType.markioTab.identifier, visibility: .ownProcess) { done in
                                        done(Data(), nil)
                                        return nil
                                    }
                                    return provider
                                }
                                .onDrop(of: [.markioTab], delegate: TabDrop(goal: tab.id, tabs: tabs, dragging: $dragging))
                        }
                    }
                }
                .scrollIndicators(.never)
                .onScrollGeometryChange(for: Bool.self) { $0.contentSize.width > $0.containerSize.width + 1 } action: { isTight = $1 }
                .onChange(of: model.doc, initial: true) {
                    guard let doc = model.doc else { return }
                    Motion.run(Motion.quick) { reader.scrollTo(doc) }
                }
            }
            if isTight { all(notes) }
        }
        .frame(height: Self.height)
        .background(alignment: .bottom) { skin.color(.line).frame(height: 1) }
        .background(skin.color(.sunk))
        .accessibilityElement(children: .contain)
        .accessibilityLabel("标签页")
    }

    private var home: some View {
        let isOn = model.doc == nil
        return Button { model.turn(to: nil) } label: {
            Image(systemName: "books.vertical").font(.system(size: 14, weight: isOn ? .semibold : .regular)).foregroundStyle(skin.color(isOn ? .ink : .ink2))
                .frame(width: 44, height: Self.height).tabGround(isOn, isHover: isHomeHover, skin).contentShape(.rect)
        }
        .buttonStyle(.plain)
        .onHover { over in Motion.run(Motion.hover) { isHomeHover = over } }
        .help("书架").accessibilityLabel("书架").accessibilityAddTraits(isOn ? .isSelected : [])
    }

    private func all(_ notes: [DocID: String]) -> some View {
        Menu {
            ForEach(tabs.list) { tab in
                Toggle(notes[tab.id].map { "\(tab.name)（\($0)）" } ?? tab.name, isOn: .init { model.doc == tab.id } set: { _ in model.turn(to: tab.id) })
            }
        } label: {
            Image(systemName: "chevron.down").font(.system(size: 11, weight: .semibold)).foregroundStyle(skin.color(.ink2)).frame(width: 34, height: Self.height).contentShape(.rect)
        }
        .menuStyle(.button).buttonStyle(.plain).menuIndicator(.hidden)
        .help("全部标签").accessibilityLabel("全部标签")
    }
}

/// 正拖着的那个标签。放在哪里都不算、半路不拖了，也要知道已经松手，不然它一直是淡的。
private final class TabInHand: NSItemProvider, @unchecked Sendable {
    private let end: @MainActor () -> Void

    init(end: @escaping @MainActor () -> Void) {
        self.end = end
        super.init()
    }

    deinit { Task { @MainActor [end] in end() } }
}

private struct TabDrop: DropDelegate {
    let goal: DocID
    let tabs: Tabs
    @Binding var dragging: DocID?

    func dropEntered(info: DropInfo) {
        guard let dragging, dragging != goal, let at = tabs.list.firstIndex(where: { $0.id == goal }) else { return }
        Motion.run(Motion.quick) { tabs.move(dragging, to: at) }
    }

    func dropUpdated(info: DropInfo) -> DropProposal? { DropProposal(operation: .move) }

    func performDrop(info: DropInfo) -> Bool {
        dragging = nil
        return true
    }
}

private struct TabCell: View {
    let tab: Tabs.Tab
    let isOn: Bool
    /// 有同名的才说在哪个文件夹里。
    let folder: String
    @Environment(AppModel.self) private var model
    @Environment(Seat.self) private var seat
    @Environment(\.skin) private var skin
    @State private var isHover = false

    #if os(macOS)
    private static let size: CGFloat = 13
    #else
    private static let size: CGFloat = 14.5
    #endif

    private var editor: Editor? { seat.editor(tab.id) }

    var body: some View {
        HStack(spacing: 4) {
            if tab.isPinned { Image(systemName: "pin.fill").font(.system(size: 9.5)).foregroundStyle(skin.color(.ink3)).accessibilityLabel("固定着") }
            Text(tab.name).italic(tab.isPassing).themed(.ui, Self.size, weight: isOn ? 550 : 400, isOn ? .ink : .ink2).lineLimit(1).truncationMode(.middle)
            if !folder.isEmpty { Text(folder).themed(.ui, Self.size - 1.5, .ink3).lineLimit(1) }
            mark.frame(width: 18, height: 18)
        }
        .padding(.leading, 14).padding(.trailing, 6)
        .frame(minWidth: 96, maxWidth: 230, maxHeight: .infinity)
        .fixedSize(horizontal: true, vertical: false)
        .tabGround(isOn, isHover: isHover, skin)
        .contentShape(.rect)
        .onTapGesture { model.turn(to: tab.id) }
        .simultaneousGesture(TapGesture(count: 2).onEnded { model.tabs.keep(tab.id) })
        .onHover { over in Motion.run(Motion.hover) { isHover = over } }
        #if os(macOS)
        .overlay { MiddleClick { close([tab.id]) } }
        #endif
        .contextMenu { TabMenu(tab: tab) }
        .help((model.rooms(tab) + [tab.file]).joined(separator: "/"))
        .accessibilityElement(children: .combine)
        .accessibilityAddTraits(isOn ? [.isButton, .isSelected] : .isButton)
        .accessibilityAction(named: "关掉") { close([tab.id]) }
    }

    /// 没存进去的是红点，没存的是圆点；鼠标放上去、或者正看着的，是叉。
    @ViewBuilder private var mark: some View {
        let isWaiting = editor?.isWaiting == true
        if isHover || isOn && !isWaiting && editor?.trouble == nil {
            Button("关掉", systemImage: "xmark") { close([tab.id]) }
                .labelStyle(.iconOnly).buttonStyle(.plain).font(.system(size: 9.5, weight: .bold)).foregroundStyle(skin.color(.ink2))
                .frame(width: 18, height: 18)
                .background(isHover ? skin.color(.line) : .clear, in: .rect(cornerRadius: 5))
                .contentShape(.rect)
        } else if editor?.trouble != nil {
            Image(systemName: "exclamationmark.circle.fill").font(.system(size: 11)).foregroundStyle(skin.color(.bad)).accessibilityLabel("没存进去")
        } else if isWaiting {
            Circle().fill(skin.color(.ink2)).frame(width: 7, height: 7).accessibilityLabel("还没存")
        }
    }

    private func close(_ ids: Set<DocID>) { Task { await model.closeTabs(ids) } }
}

private struct TabMenu: View {
    let tab: Tabs.Tab
    @Environment(AppModel.self) private var model
    @Environment(Seat.self) private var seat
    @Environment(\.openWindow) private var openWindow
    @Environment(\.supportsMultipleWindows) private var hasWindows

    private var own: Where { Where(place: tab.place, path: tab.path) }

    var body: some View {
        Button("关掉", systemImage: "xmark") { close([tab.id]) }
        Button("关掉别的") { close(model.tabs.ids(.rest, of: tab.id)) }.disabled(model.tabs.ids(.rest, of: tab.id).isEmpty)
        Button("关掉左边的") { close(model.tabs.ids(.left, of: tab.id)) }.disabled(model.tabs.ids(.left, of: tab.id).isEmpty)
        Button("关掉右边的") { close(model.tabs.ids(.right, of: tab.id)) }.disabled(model.tabs.ids(.right, of: tab.id).isEmpty)
        Button("关掉没改过的") { close(model.tabs.ids(.all).filter { seat.editor($0)?.canUndo != true }) }
        Button("全部关掉") { close(model.tabs.ids(.all)) }
        Divider()
        Button(tab.isPinned ? "不再固定" : "固定在最前", systemImage: tab.isPinned ? "pin.slash" : "pin") { model.tabs.pin(tab.id, !tab.isPinned) }
        if hasWindows { Button("在新窗口打开", systemImage: "macwindow.badge.plus") { openWindow(id: "doc", value: tab.id) } }
        Divider()
        // 单独打开的文件不在哪个来源里，树里没有它。
        if !tab.isLoose {
            let starred = model.isStarred(own)
            Button(starred ? "不再收藏" : "收藏", systemImage: starred ? "star.slash" : "star") {
                Task { await model.star(own, !starred) }
            }
            if let docCard = model.card(tab.id) {
                if model.isWritable(tab.place) {
                    Button(docCard.isPinned ? "取消置顶" : "置顶", systemImage: docCard.isPinned ? "pin.slash" : "pin") {
                        Task { await model.toggleDocPinned(docCard) }
                    }
                }
                if docCard.isDoc {
                    Button("拷贝双链", systemImage: "link") { Clipboard.put(model.store.link(to: own)) }
                    if model.serverSite(for: tab.place) != nil {
                        Button("公开到网站…", systemImage: "globe") { model.serverNotePublishDoc = docCard.id }
                    }
                    Button("发布预览…", systemImage: "paperplane") { model.publishingDoc = docCard.id }
                    Button("这一篇附近的关系图…", systemImage: "point.3.connected.trianglepath.dotted") {
                        model.graphScope = .neighborhood(docCard.id)
                    }
                }
            }
            Button("在树里显示", systemImage: "sidebar.leading") { model.showInTree(own) }
            if model.isWritable(tab.place) { Button("改名", systemImage: "pencil") { model.startRenaming(own) } }
            Button("以前的版本", systemImage: "clock.arrow.circlepath") { Task { await model.showHistory(own) } }
            Button("拷贝路径", systemImage: "doc.on.clipboard") { Task { await model.copyPath([own]) } }
        } else {
            Button("拷贝路径", systemImage: "doc.on.clipboard") { Clipboard.put((model.rooms(tab) + [tab.file]).joined(separator: "/")) }
        }
        #if os(macOS)
        Button("在访达中显示", systemImage: "arrow.up.forward.app") { Task { await model.reveal(tab.id) } }
        #endif
    }

    private func close(_ ids: Set<DocID>) { Task { await model.closeTabs(ids) } }
}

private extension View {
    /// 正看着的那一个和底下的纸连成一片。
    func tabGround(_ isOn: Bool, isHover: Bool = false, _ skin: Skin) -> some View {
        background {
            if isOn {
                skin.color(.page)
            } else if isHover {
                skin.color(.page).opacity(0.45)
            }
        }
            .overlay(alignment: .trailing) { skin.color(.line).frame(width: 1).padding(.vertical, isOn ? 0 : 9) }
    }
}

#if os(macOS)
/// 中键点一下。别的点击照样落到底下。
private struct MiddleClick: NSViewRepresentable {
    let act: () -> Void

    final class Catcher: NSView {
        var act: () -> Void = {}
        override func hitTest(_ point: NSPoint) -> NSView? {
            switch NSApp.currentEvent?.type {
            case .otherMouseDown, .otherMouseUp: super.hitTest(point)
            default: nil
            }
        }
        override func otherMouseUp(with event: NSEvent) { if event.buttonNumber == 2, bounds.contains(convert(event.locationInWindow, from: nil)) { act() } }
    }

    func makeNSView(context: Context) -> Catcher { Catcher() }
    func updateNSView(_ view: Catcher, context: Context) { view.act = act }
}
#endif
