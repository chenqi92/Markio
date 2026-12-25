import Foundation
import MarkioLibrary

/// 名单里的一个。
public struct ModelInfo: Identifiable, Hashable, Sendable, Codable {
    public var id: String
    public var name: String
    /// 一共装得下多少，没说的是空的。
    public var context: Int?

    public init(id: String, name: String? = nil, context: Int? = nil) { (self.id, self.name, self.context) = (id, name ?? id, context) }
}

/// 名单从对方拉，不写死任何名字。
enum Roll {
    static func url(_ provider: Provider) throws -> URL {
        switch provider.wire {
        case .anthropic: try provider.open("/v1/models?limit=1000")
        case .openai: try provider.open("/models")
        }
    }

    /// 一页。`next` 是还有下一页，接着要的地址。
    static func read(_ body: JSON, _ provider: Provider, hides: [String]) -> (models: [ModelInfo], next: URL?) {
        let rows = body.list ?? body["data"]?.list ?? body["models"]?.list ?? []
        let found = rows.compactMap { row -> (made: Int, model: ModelInfo)? in
            guard var id = row["id"]?.string, !id.isEmpty else { return nil }
            if id.hasPrefix("models/") { id = String(id.dropFirst(7)) }
            let about = [id, row["type"]?.string ?? ""].map { $0.lowercased() }
            if hides.contains(where: { word in about.contains { $0.contains(word) } }) { return nil }
            let context = ["max_input_tokens", "context_length", "context_window", "max_context_length", "max_model_len"].lazy.compactMap { row[$0]?.int }.first { $0 > 0 }
            return (row["created"]?.int ?? 0, ModelInfo(id: id, name: row["display_name"]?.string ?? row["name"]?.string, context: context))
        }
        // 新的在前。没说哪天的照对面给的先后。
        let sorted = found.enumerated().sorted { ($1.element.made, $0.offset) < ($0.element.made, $1.offset) }.map(\.element.model)
        var next: URL?
        if body["has_more"]?.flag == true, let last = body["last_id"]?.string, let first = try? url(provider), var parts = URLComponents(url: first, resolvingAgainstBaseURL: false) {
            parts.queryItems = (parts.queryItems ?? []) + [URLQueryItem(name: "after_id", value: last)]
            next = parts.url
        }
        return (sorted, next)
    }
}
