import MarkioLibrary
import SwiftUI

enum SettingsCategory: String, CaseIterable, Identifiable {
    case all = "全部"
    case appearance = "外观"
    case writing = "写作"
    case places = "来源与同步"
    case ai = "AI 与连接"

    var id: Self { self }

    var symbol: String {
        switch self {
        case .all: "square.grid.2x2"
        case .appearance: "paintbrush"
        case .writing: "pencil.and.outline"
        case .places: "externaldrive"
        case .ai: "sparkles"
        }
    }
}

struct SettingsScreen: View {
    @Environment(AppModel.self) private var model
    @Environment(\.skin) private var skin
    @Environment(\.themeTransitioner) private var themeTransitioner
    @Environment(\.dismiss) private var dismiss
    @AppStorage("skin") private var chosen = Skin.first
    @AppStorage("shade") private var shade = Shade.auto
    @AppStorage("opensIn") private var opensIn = ViewMode.page
    @AppStorage("savesItself") private var savesItself = true
    @AppStorage("isWrapped") private var isWrapped = true
    @AppStorage("showsBlanks") private var showsBlanks = false
    @AppStorage("smartQuotes") private var smartQuotes = false
    @AppStorage("showsBubbleBar") private var showsBubbleBar = true
    @AppStorage("showsTopFormatBar") private var showsTopFormatBar = false
    @AppStorage("dailyFolder") private var dailyFolder = "日记"
    @AppStorage("dailyFormat") private var dailyFormat = "YYYY-MM-DD"
    @AppStorage("dailyTemplate") private var dailyTemplate = "日记.md"
    #if os(macOS)
    @AppStorage("showsMenuBarExtra") private var showsMenuBarExtra = false
    @AppStorage("globalQuickNoteHotKey") private var globalQuickNoteHotKey = ""
    #endif
    @State private var category: SettingsCategory = .all
    @State private var allowedDomainsCount = RemoteImageGate.allowedDomains.count

    private func shows(_ target: SettingsCategory) -> Bool {
        category == .all || category == target
    }

    var body: some View {
        VStack(spacing: 0) {
            categoryBar
            Hairline()
            Form {
                if shows(.appearance) {
                    Section {
                        LazyVGrid(columns: [GridItem(.adaptive(minimum: 132), spacing: 14)], spacing: 16) {
                            ForEach(Skin.all) { own in
                                SkinCard(own: own, isOn: chosen == own.id)
                                    .onTapGesture(coordinateSpace: .global) { point in
                                        guard chosen != own.id else { return }
                                        if let themeTransitioner {
                                            themeTransitioner.switchTheme(at: point) { chosen = own.id }
                                        } else {
                                            chosen = own.id
                                        }
                                    }
                                    .accessibilityAddTraits(chosen == own.id ? [.isButton, .isSelected] : .isButton)
                            }
                        }
                        .padding(.vertical, 6)
                        Picker("明暗", selection: .init(
                            get: { shade },
                            set: { next in
                                guard shade != next else { return }
                                if let themeTransitioner {
                                    themeTransitioner.switchTheme(at: nil) { shade = next }
                                } else {
                                    shade = next
                                }
                            }
                        )) { ForEach(Shade.allCases) { Text($0.name).tag($0) } }.pickerStyle(.segmented).labelsHidden()
                    } header: { Text("主题") }.listRowBackground(skin.color(.page))
                }

                if shows(.writing) {
                    Section {
                        Picker("新打开的用", selection: $opensIn) { ForEach(ViewMode.allCases, id: \.self) { Text($0.name).tag($0) } }
                        Toggle("自动保存", isOn: $savesItself)
                        Toggle("弯引号", isOn: $smartQuotes)
                        #if os(macOS)
                        Toggle("选中文字浮出格式条", isOn: $showsBubbleBar)
                        Toggle("显示顶部格式工具栏", isOn: $showsTopFormatBar)
                        #endif
                        Toggle("源码自动换行", isOn: $isWrapped)
                        Toggle("源码里看得见空格和制表符", isOn: $showsBlanks)
                        if allowedDomainsCount > 0 {
                            ChipButton("清除已允许加载图片的网站（\(allowedDomainsCount)）", symbol: "xmark.circle") {
                                RemoteImageGate.clearAll()
                                allowedDomainsCount = 0
                            }
                        }
                    } header: { Text("写") }.listRowBackground(skin.color(.page))

                    Section {
                        LabeledContent("文件夹") {
                            TextField("日记", text: $dailyFolder).multilineTextAlignment(.trailing)
                        }
                        LabeledContent("文件名格式") {
                            TextField("YYYY-MM-DD", text: $dailyFormat).multilineTextAlignment(.trailing)
                        }
                        LabeledContent("模板") {
                            TextField("日记.md", text: $dailyTemplate).multilineTextAlignment(.trailing)
                        }
                    } header: { Text("日记") }.listRowBackground(skin.color(.page))

                    #if os(macOS)
                    Section {
                        Toggle("菜单栏图标", isOn: $showsMenuBarExtra)
                        LabeledContent("随手记全局快捷键") {
                            TextField("如 ⌃⌥M", text: $globalQuickNoteHotKey)
                                .multilineTextAlignment(.trailing)
                                .frame(width: 140)
                                .onSubmit { MacSystemCaptureBridge.shared.applySavedGlobalHotKey() }
                                .onChange(of: globalQuickNoteHotKey) { MacSystemCaptureBridge.shared.applySavedGlobalHotKey() }
                        }
                    } header: { Text("桌面") }.listRowBackground(skin.color(.page))
                    #endif
                }

                if shows(.places) {
                    Section {
                        ForEach(model.places) { place in
                            Menu { PlaceMenu(place: place) } label: { PlaceRow(place: place).contentShape(.rect) }.buttonStyle(.plain)
                        }
                        AddPlaceMenu { Label("添加来源", systemImage: "plus").frame(maxWidth: .infinity, alignment: .leading).contentShape(.rect) }
                    } header: { Text("来源") }.listRowBackground(skin.color(.page))
                }

                if shows(.ai) {
                    MindSection(mind: model.store.mind, near: model.store.near)
                    #if os(macOS)
                    ClipLoopbackSettingsSection()
                    HallSection(hall: model.store.hall)
                    #endif
                }
            }
            .formStyle(.grouped)
            .listPaper(skin)
        }
        .background(skin.color(.page))
        .placing(model)
        .tellingTrouble(model)
        .navigationTitle("设置")
        .onAppear {
            allowedDomainsCount = RemoteImageGate.allowedDomains.count
            if let preferred = model.preferredSettingsTab {
                category = preferred
                model.preferredSettingsTab = nil
            }
        }
        #if os(macOS)
        .frame(minWidth: 540, minHeight: 500)
        #else
        .navigationBarTitleDisplayMode(.inline)
        .toolbar { ToolbarItem(placement: .confirmationAction) { Button("完成") { dismiss() } } }
        #endif
    }

    private var categoryBar: some View {
        ScrollView(.horizontal) {
            HStack(spacing: 5) {
                ForEach(SettingsCategory.allCases) { tab in
                    let isOn = category == tab
                    Button {
                        Motion.run(Motion.hover) { category = tab }
                    } label: {
                        HStack(spacing: 4.5) {
                            Image(systemName: tab.symbol)
                                .font(.system(size: 11.5, weight: isOn ? .semibold : .regular))
                            Text(tab.rawValue)
                                .font(skin.font(.ui, 12.5, weight: isOn ? 600 : 480))
                        }
                        .foregroundStyle(skin.color(isOn ? .washInk : .ink2))
                        .padding(.horizontal, 11)
                        .frame(height: 28)
                        .background(isOn ? skin.color(.wash) : skin.color(.sunk).opacity(0.65), in: .capsule)
                        .contentShape(.capsule)
                    }
                    .buttonStyle(.plain)
                }
            }
            .padding(.horizontal, 16)
            .padding(.vertical, 9)
        }
        .scrollIndicators(.hidden)
        .background(skin.color(.bar))
    }
}

/// 一套主题的小样：它自己的纸、字和封面。
private struct SkinCard: View {
    let own: Skin
    let isOn: Bool
    @Environment(\.skin) private var skin

    private static let book = Book(id: "样", place: UUID(), folder: "", name: "茶与水", count: 28, color: 0)

    var body: some View {
        VStack(spacing: 8) {
            HStack(alignment: .top, spacing: 10) {
                Cover(book: Self.book).frame(width: 46)
                VStack(alignment: .leading, spacing: 6) {
                    Text("茶").font(own.font(.heading, 21, weight: own.type.headingWeight)).foregroundStyle(own.color(.heading))
                    ForEach([1.0, 0.86, 0.6], id: \.self) { share in
                        Capsule().fill(own.color(.ink3).opacity(0.55)).frame(height: 2).scaleEffect(x: share, anchor: .leading)
                    }
                }
            }
            .padding(12)
            .background(own.color(.page), in: .rect(cornerRadius: 10))
            .overlay { RoundedRectangle(cornerRadius: 10).strokeBorder(isOn ? skin.color(.accent) : skin.color(.line), lineWidth: isOn ? 2.5 : 1) }
            Text(own.name).font(.subheadline.weight(isOn ? .semibold : .regular))
        }
        .environment(\.skin, own)
        .contentShape(.rect)
    }
}
