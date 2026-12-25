import MarkioAssist
import MarkioLibrary
import Observation
import SwiftUI

/// 意思相近的也找得到：每一段先请对面换算好，存在本机。默认不开，开了就要把整个库的字发出去，所以先问一句。
@MainActor @Observable
final class Near {
    enum State: Equatable { case off, idle(Int), working(Int, Int), stopped, failed(String) }

    private(set) var state = State.off
    @ObservationIgnored private let own: Nearness
    @ObservationIgnored private let library: Library
    @ObservationIgnored private let mind: Mind
    @ObservationIgnored private var work: Task<Void, Never>?
    /// 正在算，这中间又变过。
    @ObservationIgnored private var isAtWork = false
    @ObservationIgnored private var isStale = false
    @ObservationIgnored private var turn = 0
    /// 上一趟没算完是因为什么：过一会儿自己会好的，还是密钥、余额、存不下这些要人来的。
    private enum Halt { case passing, stuck }
    @ObservationIgnored private var halt: Halt?
    /// 变了以后等多久没动静再跟。
    @ObservationIgnored var calm = Duration.seconds(20)

    init(home: URL, _ library: Library, _ mind: Mind) {
        (own, self.library, self.mind) = (Nearness(home: Den.open(home)), library, mind)
        if isOn { state = isLapsed ? .failed(Self.gone) : mind.saved.isNearHeld ? .stopped : .off }
        mind.moved = { [weak self] in self?.check() }
    }

    var isOn: Bool { mind.saved.nearness != nil }
    /// 开着，可是换过一家，答应过的不算了。
    var isLapsed: Bool { isOn && mind.saved.nearAt == nil }
    /// 是哪一家换算的。
    var maker: String? { mind.catalogue.provider(mind.saved.nearBy)?.name }

    /// 现在这一家还是不是当初换算的那一家。换了家就不能接着用，也不能不问一声就全发过去。
    private var target: (provider: Provider, model: String)? {
        guard mind.isReady, let provider = mind.provider, provider.canMeasure, let model = mind.saved.nearness, provider.origin != nil, mind.saved.nearAt == provider.origin else { return nil }
        return (provider, model)
    }

    static func warning(_ provider: Provider) -> String { "整个库的文字会发到 \(provider.host ?? provider.name)" }

    func turnOn(_ model: String) {
        guard let provider = mind.provider else { return }
        mind.change { ($0.nearness, $0.nearAt, $0.nearBy, $0.isNearHeld) = (model, provider.origin, provider.id, false) }
        run(after: .zero)
    }

    /// 停下了，接着算。
    func resume() {
        mind.change { $0.isNearHeld = false }
        run(after: .zero)
    }

    /// 网回来了、切回应用了：停在连不上、对面忙的，接着算。
    func wake() { if halt == .passing, isOn, !isLapsed, !mind.saved.isNearHeld, !isAtWork { run(after: .zero) } }

    func turnOff() {
        work?.cancel()
        mind.change { ($0.nearness, $0.nearAt, $0.nearBy, $0.isNearHeld) = (nil, nil, nil, false) }
        state = .off
        Task { await own.clear() }
    }

    /// 不用了、换了一家、换了地址，正发着的马上停。换回来也要重新问过才接着算，算好的留着。
    private func check() {
        guard isOn, !isLapsed else { return }
        guard target == nil else {
            // 密钥换过了，再试一次。
            if halt == .stuck {
                halt = nil
                follow()
            }
            return
        }
        work?.cancel()
        mind.change { $0.nearAt = nil }
        state = .failed(Self.gone)
    }

    private static let gone = "换了一家，要重新打开"

    /// 笔记变了，过一会儿跟上。一直在写就一直等；已经在算的不打断，算完再跟一次，不然一直在写的人等不到头一遍。
    func follow() {
        guard isOn, !isLapsed, !mind.saved.isNearHeld, halt != .stuck else { return }
        if isAtWork { isStale = true } else { run(after: calm) }
    }

    func run(after wait: Duration) {
        let last = work
        last?.cancel()
        turn += 1
        (isAtWork, isStale) = (wait == .zero, false)
        work = Task { [turn] in
            defer { if turn == self.turn { isAtWork = false } }
            await last?.value
            if wait > .zero { try? await Task.sleep(for: wait) }
            guard !Task.isCancelled, isOn else { return }
            isAtWork = true
            await build()
            if isStale, turn == self.turn, !Task.isCancelled, isOn, halt != .stuck { run(after: calm) }
        }
    }

    private func build() async {
        guard let target else { return state = .failed(isLapsed ? Self.gone : mind.complaint ?? Self.gone) }
        halt = nil
        do {
            try await own.build(library, mind.phone, target.provider, model: target.model, key: mind.key(for: target.provider)) { [weak self, turn] now, all in
                // 晚到的一声不算：也许已经停了、换了一趟。
                Task { @MainActor in if let self, turn == self.turn, self.isAtWork, self.isOn, !self.isLapsed, !self.mind.saved.isNearHeld, now < all { self.state = .working(now, all) } }
            }
            let count = await own.count()
            if !Task.isCancelled, isOn { state = .idle(count) }
        } catch {
            guard !Task.isCancelled, isOn else { return }
            let isPassing = (error as? Fault)?.isPassing ?? ![.unsaved, .noPermission].contains((error as? Trouble)?.code)
            (halt, state) = (isPassing ? .passing : .stuck, .failed(error.localizedDescription))
        }
    }

    func stop() {
        work?.cancel()
        mind.change { $0.isNearHeld = true }
        state = .stopped
    }

    /// 问的时候连意思相近的一起找。对面没答上来，就照字面找。
    var finder: (@Sendable (String, Scope, String?, Int) async throws -> [Cited])? {
        guard let target else { return nil }
        let (own, library, phone, mind) = (own, library, mind.phone, mind)
        return { [weak self] words, scope, tag, most in
            do {
                // 备料的这一小会儿里也许换走了。
                guard await self?.target?.provider.origin == target.provider.origin else { return try await library.answers(words, in: scope, tagged: tag, most: most).found }
                let key = try await mind.key(for: target.provider)
                return try await own.answers(words, in: scope, tagged: tag, most: most, library, phone, target.provider, model: target.model, key: key)
            } catch let error as CancellationError { throw error } catch { return try await library.answers(words, in: scope, tagged: tag, most: most).found }
        }
    }
}

/// 设置里的那一行。
struct NearRow: View {
    let near: Near
    /// 现在选的这一家能算才有。没有的时候只能关掉。
    let provider: Provider?
    let mind: Mind
    @Environment(\.skin) private var skin
    @State private var isAsking = false
    @State private var isPicking = false

    var body: some View {
        Toggle("意思相近的也找得到", isOn: .init { near.isOn } set: { if $0 { isAsking = true } else { near.turnOff() } }).accessibilityIdentifier("near")
            .confirmationDialog(provider.map(Near.warning) ?? "", isPresented: $isAsking, titleVisibility: .visible) { Button("挑一个模型…") { isPicking = true } }
            .sheet(isPresented: $isPicking) { if let provider { ModelPicker(provider: provider, mind: mind, near: near) } }
        switch near.state {
        case .failed where provider == nil: Text("停下了" + (near.maker.map { "，之前用的是 \($0)" } ?? "")).foregroundStyle(skin.color(.ink2)).fixedSize(horizontal: false, vertical: true)
        case .off: EmptyView()
        case let .idle(count): Text("\(count) 篇都好了").foregroundStyle(skin.color(.ink2))
        case let .working(now, all):
            HStack(spacing: 10) {
                ProgressView(value: Double(now), total: Double(max(all, 1)))
                Text("\(now) / \(all)").monospacedDigit().foregroundStyle(skin.color(.ink2))
                Button("停", action: near.stop).buttonStyle(.borderless)
            }
        case .stopped: again("停下了", .ink2)
        case let .failed(why): again(why, .bad)
        }
    }

    private func again(_ words: String, _ use: Skin.Use) -> some View {
        HStack(spacing: 10) {
            Text(words).foregroundStyle(skin.color(use)).fixedSize(horizontal: false, vertical: true)
            Spacer(minLength: 0)
            if near.isLapsed { Button("重新打开") { isAsking = true }.buttonStyle(.borderless) } else { Button("接着算") { near.resume() }.buttonStyle(.borderless) }
        }
    }
}
