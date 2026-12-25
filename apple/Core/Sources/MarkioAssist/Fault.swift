import Foundation

/// 没成是因为什么，一句给人看的话。对照在 `ai/cases/errors.json`。
public struct Fault: Error, Hashable, Sendable {
    public var say: String
    /// 对面的原话，说得出是哪里不对的才摆出来。
    public var more: String?
    /// 等几秒自己再试一次。空的是不试。
    var wait: Double?
    /// 等一会儿自己会好的：连不上、对面忙。密钥、余额、太长的不算，要人来。
    public internal(set) var isPassing = false
    /// 是嫌这一份不好，换短一点的也许就收。账户的毛病不算。
    var isPicky = false

    init(_ say: String, more: String? = nil, wait: Double? = nil) { (self.say, self.more, self.wait) = (say, more, wait) }

    /// 自己最多再试几次，最多等几秒。
    static let tries = 2, longest = 20.0

    private static let auth = "密钥不对，或者没有权限", poor = "账户里的余额不够了", lost = "没有这个模型，或者地址不对", big = "太长了，它装不下"
    private static let fast = "问得太快了，等一会儿再试", busy = "对面太忙了，等一会儿再试", broken = "对面出错了，等一会儿再试"

    /// `status` 是 HTTP 状态，0 是连不上。`tries` 是已经试过几次。
    init(status: Int, body: Data = Data(), after: String? = nil, tries: Int = 0) {
        let error = JSON(body).flatMap { $0["error"] ?? ($0.list?.first?["error"]) }
        let message = (error?["message"]?.string ?? error?.string).flatMap(Self.brief), code = (error?["code"]?.plain ?? "") + " " + (error?["type"]?.string ?? "")
        var wait: Double?
        switch status {
        case 0: (say, wait) = ("连不上，看看网络和地址", 0)
        case 401: say = Self.auth
        case 403: (say, more) = (Self.auth, message)
        case 402: say = Self.poor
        case 404, 405: say = Self.lost
        case 413: say = Self.big
        case 429 where Self.isPoor(code, message): say = Self.poor
        case 429: (say, wait) = (Self.fast, 0)
        case 502, 503, 504, 529: (say, wait) = (Self.busy, 0)
        case 408: say = Self.busy
        case 500: (say, wait) = (Self.broken, 0)
        case 501, 505...: say = Self.broken
        case 300..<400: say = Self.lost
        case _ where Self.isLong(code, message): say = Self.big
        case _ where Self.isPoor(code, message): say = Self.poor
        default: (say, more) = ("它不认这个请求", message)
        }
        isPicky = [400, 413, 422].contains(status) && say != Self.poor && !Self.isLocked(code, message)
        isPassing = wait != nil || [408, 501].contains(status) || status > 504
        guard wait != nil, tries < Self.tries else { return }
        let asked = after.flatMap(Self.seconds) ?? [1, 3][tries]
        if asked <= Self.longest { self.wait = asked }
    }

    /// 已经回了 200，说着说着来的错。这时候都不自己再试：对面也许已经算了钱。
    init(code: String, message: String) {
        switch code {
        case "overloaded_error", "529", "503": self.init(Self.busy)
        case "rate_limit_error", "rate_limit_exceeded", "429": self.init(Self.fast)
        case "": self.init(message.isEmpty ? Self.lost : Self.broken, more: Self.brief(message))
        default: self.init(Self.broken, more: Self.brief(message))
        }
    }

    /// 等太久了。请求已经送到，再发一遍多半还是等，还要多算一次。
    static let slow = passing("等了很久，它没有回应"), cut = passing("连接断了")
    /// 地址少写了一截，对面拿首页来答。
    static let page = Fault("这个地址回的是网页，不是接口")

    private static func passing(_ say: String) -> Fault {
        var out = Fault(say)
        out.isPassing = true
        return out
    }

    private static func isPoor(_ code: String, _ message: String?) -> Bool {
        ["insufficient_quota", "billing", "arrear"].contains(where: code.lowercased().contains) || ["insufficient balance", "credit balance", "arrear", "余额", "欠费"].contains { message?.lowercased().contains($0) == true }
    }

    /// 有的家密钥不对、欠了费也用 400 说。
    private static func isLocked(_ code: String, _ message: String?) -> Bool {
        let words = (code + " " + (message ?? "")).lowercased()
        return ["api key", "api_key", "apikey", "authentication", "unauthorized", "permission", "arrear", "account", "密钥", "权限"].contains { words.contains($0) }
    }

    private static func isLong(_ code: String, _ message: String?) -> Bool {
        if code.contains("context_length_exceeded") { return true }
        guard let message = message?.lowercased() else { return false }
        return ["context length", "context window", "prompt is too long", "too many tokens", "maximum context", "上下文长度"].contains { message.contains($0) }
    }

    /// 太长的原话只留一截，摆得下。
    private static func brief(_ message: String) -> String? {
        let line = message.split(whereSeparator: \.isWhitespace).joined(separator: " ")
        return line.isEmpty ? nil : line.count > 200 ? line.prefix(200) + "…" : line
    }

    /// 说的是几秒，或者哪一刻。
    private static func seconds(_ text: String) -> Double? {
        if let seconds = Double(text.trimmingCharacters(in: .whitespaces)) { return max(0, seconds) }
        let format = DateFormatter()
        (format.locale, format.timeZone, format.dateFormat) = (Locale(identifier: "en_US_POSIX"), .gmt, "EEE, dd MMM yyyy HH:mm:ss zzz")
        return format.date(from: text).map { max(0, $0.timeIntervalSinceNow) }
    }
}

extension Fault: LocalizedError {
    public var errorDescription: String? { more.map { "\(say)：\($0)" } ?? say }
}
