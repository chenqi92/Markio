import Foundation

/// 模型要做的一件事。
public struct Call: Hashable, Sendable, Codable {
    public var id: String
    public var name: String
    public var input: JSON
    /// 有的家在上面挂了自己的东西，要原样带回去。
    var extra: [String: JSON]?

    public init(id: String, name: String, input: JSON) { (self.id, self.name, self.input) = (id, name, input) }
}

/// 做完了给回去的。
public struct Outcome: Hashable, Sendable, Codable {
    public var id: String
    public var said: Cleaned
    public var isError: Bool

    public init(id: String, said: Cleaned, isError: Bool = false) { (self.id, self.said, self.isError) = (id, said, isError) }
}

/// 模型说的一段。造它的只有收话的那一边，和从本机存着的对话里读回来。
public struct Reply: Hashable, Sendable, Codable {
    /// 是哪一家哪个模型说的。思考只带回给同一个。
    var provider: String
    var model: String
    public internal(set) var text = ""
    public internal(set) var thinking = ""
    public internal(set) var calls: [Call] = []
    /// 整段原样，一种说话方式才有。
    var content: [JSON]?
    /// 另一种说话方式里要原样带回去的。
    var keep: [String: JSON]?
    /// 说这一段的时候，前面都是什么。前面变了，思考就不能再带回去，对面会不认。
    var stamp: String?

    init(provider: String, model: String) { (self.provider, self.model) = (provider, model) }

    public var isEmpty: Bool { text.isEmpty && calls.isEmpty }
}

/// 一串话里的一句。
public enum Message: Hashable, Sendable, Codable {
    case user(Cleaned)
    case assistant(Reply)
    case outcomes([Outcome])
}

/// 一次要问的全部。人写的、笔记里的，都得先洗过才放得进来。
public struct Ask: Sendable {
    public var provider: Provider
    public var model: String
    public var system: Cleaned?
    public var tools: [Tool]
    /// 前面用过、这次不许再用的，单子照样给，不然对面认不得前面那些。
    public var mayCall = true
    public var messages: [Message]

    public init(_ provider: Provider, model: String, system: Cleaned? = nil, tools: [Tool] = [], messages: [Message]) {
        (self.provider, self.model, self.system, self.tools, self.messages) = (provider, model, system, tools, messages)
    }

    /// 一次最多写这么长。
    static let limit = 16_000
}

/// 说到哪里停的。
public enum End: String, Hashable, Sendable, Codable {
    case done
    /// 太长，到这里断了。
    case long
    case tool
    case refused
    case failed
    /// 没说完连接就断了。
    case cut
    /// 对面要歇一下，原样接着发一次。
    case pause
    /// 人叫停的。
    case stopped
}

/// 读进去多少，写出来多少。
public struct Usage: Hashable, Sendable, Codable {
    public var read = 0
    public var wrote = 0

    public init(read: Int = 0, wrote: Int = 0) { (self.read, self.wrote) = (read, wrote) }
    public static func + (a: Usage, b: Usage) -> Usage { Usage(read: a.read + b.read, wrote: a.wrote + b.wrote) }
}

/// 回答来的时候一件一件的事。
public enum Event: Hashable, Sendable {
    case text(String)
    /// 空的也算：有的家只说在想，不给看想了什么。
    case thinking(String)
    /// 参数攒齐了才给。
    case tool(Call)
    case usage(Usage)
    case end(End, Fault?)
}
