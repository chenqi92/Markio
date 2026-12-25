import MarkioAssist
import SwiftUI

/// 设置里的“模型”：接哪一家，密钥，用哪个。
struct MindSection: View {
    let mind: Mind
    let near: Near
    @Environment(\.skin) private var skin
    @Environment(\.openURL) private var openURL
    @State private var key = ""
    @State private var base = ""
    @State private var isChanging = false
    @State private var isPicking = false
    @State private var isDropping = false
    /// 刚才那件事怎么样了。
    @State private var trying: Task<Void, Never>?
    @State private var outcome: (text: String, isBad: Bool)?
    @FocusState private var focus: Field?

    private enum Field { case key, base }

    private var provider: Provider? { mind.provider }
    /// 选好了、又会换算的那一家。
    private var ruler: Provider? { mind.isReady && provider?.canMeasure == true ? provider : nil }

    var body: some View {
        Section {
            Picker("接哪一家", selection: .init { mind.saved.provider } set: { mind.choose(provider: $0) }) {
                Text("不用").tag(String?.none)
                ForEach(mind.catalogue.providers) { Text($0.name).tag(String?.some($0.id)) }
            }
            .accessibilityIdentifier("provider")
            if let provider {
                if provider.isLocal { address(provider) }
                if !provider.isKeyless || mind.takesKey(provider) { secret(provider) }
                if provider.complaint == nil, provider.isKeyless || mind.hasKey(provider) {
                    // 挂在整节上会每一行弹一次，把设置自己也顶掉。
                    LabeledContent("模型") {
                        Button(mind.model?.name ?? "选一个…") { isPicking = true }.accessibilityIdentifier("pick-model")
                    }
                    .sheet(isPresented: $isPicking) { ModelPicker(provider: provider, mind: mind) }
                    if let model = mind.model {
                        test(provider, model)
                        said
                    }
                }
                // 紧挨着刚按过的那一行。
                if mind.model == nil || !mind.isReady { said }
            }
            // 开着的总摆在这里：换到不会算的那一家、不用模型了，也关得掉、清得掉。
            if near.isOn || ruler != nil { NearRow(near: near, provider: ruler, mind: mind) }
        } header: { Text("模型") }
        .listRowBackground(skin.color(.page))
        .onChange(of: mind.saved.provider, initial: true) { reset() }
        .onChange(of: mind.saved.models) { outcome = nil }
    }

    @ViewBuilder private var said: some View {
        if let outcome { Text(outcome.text).foregroundStyle(skin.color(outcome.isBad ? .bad : .ok)).fixedSize(horizontal: false, vertical: true).textSelection(.enabled).accessibilityIdentifier("outcome") }
    }

    private func reset() {
        trying?.cancel()
        (key, isChanging, outcome, trying) = ("", false, nil, nil)
        base = provider?.base ?? ""
    }

    // MARK: 地址和密钥

    @ViewBuilder private func address(_ provider: Provider) -> some View {
        TextField("地址", text: $base, prompt: Text(verbatim: "http://127.0.0.1:11434/v1")).focused($focus, equals: .base).autocorrectionDisabled()
            #if os(iOS)
            .textInputAutocapitalization(.never).keyboardType(.URL)
            #endif
            .onSubmit { mind.setBase(base, for: provider.id) }
            .onChange(of: focus) { old, _ in if old == .base { mind.setBase(base, for: provider.id) } }
            .accessibilityIdentifier("base")
        if let complaint = provider.complaint, !provider.base.isEmpty { Text(complaint).foregroundStyle(skin.color(.bad)) }
    }

    @ViewBuilder private func secret(_ provider: Provider) -> some View {
        if mind.hasKey(provider), !isChanging {
            LabeledContent("密钥") {
                HStack(spacing: 12) {
                    Text("存着")
                    Button("换一个") { (isChanging, focus) = (true, .key) }
                    Button("去掉", role: .destructive) { isDropping = true }
                }
                .buttonStyle(.borderless)
            }
            .confirmationDialog("去掉 \(provider.name) 的密钥", isPresented: $isDropping, titleVisibility: .visible) { Button("去掉", role: .destructive) { store(nil, provider) } }
        } else {
            LabeledContent("密钥") {
                HStack(spacing: 12) {
                    SecureField("密钥", text: $key).labelsHidden().focused($focus, equals: .key).onSubmit { store(key, provider) }.accessibilityIdentifier("key")
                    Button("存") { store(key, provider) }.disabled(key.trimmingCharacters(in: .whitespaces).isEmpty)
                    if isChanging { Button("取消") { (isChanging, key) = (false, "") } }
                }
                .buttonStyle(.borderless)
            }
            if let page = provider.keys { Button("去 \(provider.name) 拿密钥") { openURL(page) }.buttonStyle(.borderless) }
        }
    }

    private func store(_ key: String?, _ provider: Provider) {
        if key?.trimmingCharacters(in: .whitespaces).isEmpty == true { return }
        Task {
            do {
                try await mind.setKey(key, for: provider)
                (self.key, isChanging, outcome) = ("", false, nil)
                if key != nil, mind.model == nil { isPicking = true }
            } catch { outcome = (error.localizedDescription, true) }
        }
    }

    // MARK: 试一下

    private func test(_ provider: Provider, _ model: ModelInfo) -> some View {
        HStack(spacing: 10) {
            Button("试一下") {
                outcome = nil
                trying = Task {
                    do {
                        let seconds = try await mind.test(provider, model)
                        outcome = ("通了，\(seconds.formatted(.number.precision(.fractionLength(1)))) 秒", false)
                    } catch { if !Task.isCancelled { outcome = (error.localizedDescription, true) } }
                    if let outcome { Spoken.say(outcome.text) }
                    trying = nil
                }
            }
            .buttonStyle(.borderless).disabled(trying != nil).accessibilityIdentifier("try")
            if trying != nil { ProgressView().controlSize(.small) }
        }
    }
}

/// 从名单里挑一个，名单里没有的自己写。
struct ModelPicker: View {
    let provider: Provider
    let mind: Mind
    /// 挑的是换算用的那种。
    var near: Near?
    @Environment(\.skin) private var skin
    @Environment(\.dismiss) private var dismiss
    @State private var words = ""
    @State private var all: [ModelInfo]?
    @State private var trouble: String?
    @State private var turn = 0

    private var trimmed: String { words.trimmingCharacters(in: .whitespacesAndNewlines) }
    private var found: [ModelInfo] { Self.found(all ?? [], trimmed) }

    /// 名字打全了的那个排第一。
    static func found(_ all: [ModelInfo], _ words: String) -> [ModelInfo] {
        func isExact(_ model: ModelInfo) -> Bool { [model.id, model.name].contains { $0.caseInsensitiveCompare(words) == .orderedSame } }
        let some = all.filter { words.isEmpty || $0.id.localizedStandardContains(words) || $0.name.localizedStandardContains(words) }
        return some.filter(isExact) + some.filter { !isExact($0) }
    }

    /// 回车选哪个：打全了的；名单里没有的照写的来；只剩一个的就是它。还有好几个像的，不替人挑。
    static func entered(_ all: [ModelInfo], _ words: String) -> ModelInfo? {
        let some = found(all, words)
        guard !words.isEmpty else { return nil }
        guard let first = some.first else { return ModelInfo(id: words) }
        return some.count == 1 || [first.id, first.name].contains { $0.caseInsensitiveCompare(words) == .orderedSame } ? first : nil
    }

    var body: some View {
        NavigationStack {
            List {
                if let trouble {
                    HStack(spacing: 10) {
                        Text(trouble).foregroundStyle(skin.color(.bad)).fixedSize(horizontal: false, vertical: true)
                        Spacer(minLength: 0)
                        Button("再试") { turn += 1 }.buttonStyle(.bordered)
                    }
                    .listRowBackground(skin.color(.page))
                }
                ForEach(found) { model in row(model) }
                if !trimmed.isEmpty, !(all ?? []).contains(where: { $0.id == trimmed }) { row(ModelInfo(id: trimmed), "就用“\(trimmed)”") }
            }
            .listPaper(skin)
            .overlay { if all == nil, trouble == nil { ProgressView() } }
            .searchable(text: $words, prompt: "搜，或者写上名字")
            .onSubmit(of: .search) { if all != nil, let one = Self.entered(all ?? [], trimmed) { pick(one) } }
            #if os(iOS)
            .textInputAutocapitalization(.never).autocorrectionDisabled().navigationBarTitleDisplayMode(.inline)
            #endif
            .navigationTitle(provider.name)
            .toolbar { ToolbarItem(placement: .cancellationAction) { Button("取消") { dismiss() } } }
        }
        .task(id: turn) {
            trouble = nil
            do { all = try await near == nil ? mind.roll(provider, isAgain: turn > 0) : mind.rulers(provider) } catch { if !Task.isCancelled { (all, trouble) = ([], error.localizedDescription) } }
        }
        #if os(macOS)
        .frame(width: 460, height: 480)
        #endif
    }

    private func pick(_ model: ModelInfo) {
        if let near { near.turnOn(model.id) } else { mind.choose(model) }
        dismiss()
    }

    private func row(_ model: ModelInfo, _ name: String? = nil) -> some View {
        Button { pick(model) } label: {
            HStack {
                VStack(alignment: .leading, spacing: 2) {
                    Text(name ?? model.name)
                    if name == nil, model.name != model.id { Text(model.id).font(.footnote).foregroundStyle(skin.color(.ink2)) }
                }
                Spacer(minLength: 0)
                if model.id == (near == nil ? mind.model?.id : mind.saved.nearness) { Image(systemName: "checkmark").foregroundStyle(skin.color(.accent)) }
            }
            .contentShape(.rect)
        }
        .buttonStyle(.plain).listRowBackground(skin.color(.page)).accessibilityIdentifier("model-row")
    }
}
