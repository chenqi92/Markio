#if canImport(AuthenticationServices)
import AuthenticationServices

/// 系统自带的登录窗口。登录的网页在另一个进程里，应用看不见人填的密码。
@MainActor
public final class SystemDoor: NSObject, WebDoor, ASWebAuthenticationPresentationContextProviding {
    private let anchor: ASPresentationAnchor
    private var session: ASWebAuthenticationSession?

    /// `anchor` 是窗口要靠着哪一个。
    public init(anchor: ASPresentationAnchor) { self.anchor = anchor }

    public func presentationAnchor(for _: ASWebAuthenticationSession) -> ASPresentationAnchor { anchor }

    public func open(_ page: URL, backTo scheme: String) async throws -> URL {
        let (answers, tell) = AsyncThrowingStream.makeStream(of: URL.self)
        // 系统在哪个线程上回来说不准，也可能说两遍，只认头一遍。
        let heard: @Sendable (URL?, (any Error)?) -> Void = { url, error in
            if let url {
                tell.yield(url)
                tell.finish()
            } else if (error as? ASWebAuthenticationSessionError)?.code == .canceledLogin { tell.finish(throwing: Tokens.cancelled) } else {
                tell.finish(throwing: Trouble(.other, "登录的网页打不开"))
            }
        }
        let session = ASWebAuthenticationSession(url: page, callback: .customScheme(scheme), completionHandler: heard)
        session.presentationContextProvider = self
        self.session = session
        defer {
            session.cancel()
            self.session = nil
        }
        guard session.start() else { throw Trouble(.other, "登录的网页打不开") }
        for try await url in answers { return url }
        throw CancellationError()
    }
}
#endif
