//! 里外两半共用的 HTTP 约定：错误的样子、安全响应头、访客地址。

use std::net::{IpAddr, SocketAddr};

use axum::extract::{ConnectInfo, Request};
use axum::http::{HeaderMap, HeaderValue, StatusCode, header};
use axum::middleware::Next;
use axum::response::{IntoResponse, Json, Response};
use markio_base::{Code, Error};
use serde_json::json;

/// 接口里出的错。对外是 `{"error":{"code","message"}}`，客户端只认 `code`。
#[derive(Debug)]
pub(crate) struct Failure(pub Error);

pub(crate) type Reply<T> = Result<T, Failure>;

impl From<Error> for Failure {
    fn from(e: Error) -> Self {
        Self(e)
    }
}

impl IntoResponse for Failure {
    fn into_response(self) -> Response {
        let Failure(e) = self;
        let status = match e.code() {
            Code::NotFound => StatusCode::NOT_FOUND,
            Code::Conflict => StatusCode::CONFLICT,
            Code::Unauthorized => StatusCode::UNAUTHORIZED,
            Code::Forbidden => StatusCode::FORBIDDEN,
            Code::RateLimited => StatusCode::TOO_MANY_REQUESTS,
            Code::Offline => StatusCode::SERVICE_UNAVAILABLE,
            Code::Unsupported => StatusCode::NOT_IMPLEMENTED,
            Code::Invalid => StatusCode::BAD_REQUEST,
            Code::TooLarge => StatusCode::PAYLOAD_TOO_LARGE,
            _ => StatusCode::INTERNAL_SERVER_ERROR,
        };
        // 内部错误的细节里可能有磁盘路径，只写日志，不给对方。
        let message = if status.is_server_error() && e.code() != Code::Offline && e.code() != Code::Unsupported {
            tracing::error!("{e}");
            "服务器出了问题，详情在它的日志里".to_owned()
        } else {
            e.message().to_owned()
        };
        let mut reply = (status, Json(json!({ "error": { "code": e.code(), "message": message } }))).into_response();
        if let Some(wait) = e.retry_after() {
            reply.headers_mut().insert(header::RETRY_AFTER, HeaderValue::from(wait.as_secs().max(1)));
        }
        reply
    }
}

/// 浏览器直接打开任何一个地址，都不该执行里面的内容、不该被别的网站嵌进去。
pub(crate) async fn harden(request: Request, next: Next) -> Response {
    let mut reply = next.run(request).await;
    let headers = reply.headers_mut();
    headers.insert(header::X_CONTENT_TYPE_OPTIONS, HeaderValue::from_static("nosniff"));
    headers.insert(header::REFERRER_POLICY, HeaderValue::from_static("no-referrer"));
    headers
        .entry(header::CONTENT_SECURITY_POLICY)
        .or_insert(HeaderValue::from_static("default-src 'none'; frame-ancestors 'none'; sandbox"));
    headers.entry(header::CACHE_CONTROL).or_insert(HeaderValue::from_static("no-store"));
    reply
}

/// 对方的地址。前面有反向代理时，直接连过来的是代理，要看它加的那一段。
pub(crate) fn caller(headers: &HeaderMap, peer: Option<&ConnectInfo<SocketAddr>>, trust_proxy: bool) -> IpAddr {
    let forwarded = headers.get("x-forwarded-for").and_then(|v| v.to_str().ok());
    // 最右边那个是离我们最近的代理写的，左边的都可能是对方自己编的。
    let last = forwarded.and_then(|v| v.rsplit(',').next()).and_then(|v| v.trim().parse().ok());
    match last {
        Some(ip) if trust_proxy => ip,
        _ => peer.map_or(IpAddr::from([0, 0, 0, 0]), |p| p.0.ip()),
    }
}
