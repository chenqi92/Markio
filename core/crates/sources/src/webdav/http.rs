//! 远端来源共用的传输层：超时、大小上限、并发上限、出错归类。S3 也走这里。
//!
//! 一次 [`Wire::send`] 就是一问一答，整个回应收完才返回，名额随之放掉。这样上层
//! 怎么组合请求都不会互相等名额等死。跳转一概不自动跟，由上层决定，免得把密码
//! 带到别的主机去。

use std::convert::Infallible;
use std::fmt;
use std::net::{Ipv4Addr, Ipv6Addr};
use std::sync::{Arc, Mutex, PoisonError};
use std::time::{Duration, SystemTime, UNIX_EPOCH};

use bytes::{Bytes, BytesMut};
use markio_base::{Code, Error, Result};
use percent_encoding::{AsciiSet, NON_ALPHANUMERIC};
use reqwest::header::{CONTENT_ENCODING, CONTENT_LENGTH, DATE, HeaderMap, HeaderName, RETRY_AFTER, TRANSFER_ENCODING};
use reqwest::{Client, Method, StatusCode};
use tokio::sync::Semaphore;
use tokio::time::Instant;
use url::{Host, Url};

/// 除了字母、数字和 `-_.~` 全部编码。`+`、`;`、`&` 放在路径里虽然合法，但有的
/// 服务器会另作解释；S3 的签名也要求这样写。
pub(crate) const STRICT: &AsciiSet = &NON_ALPHANUMERIC.remove(b'-').remove(b'_').remove(b'.').remove(b'~');

/// 出错时的回应只看个开头，够认出错误码就行。
const MOST_REFUSAL: u64 = 64 * 1024;
const CHUNK: usize = 64 * 1024;
/// 传完以后对方可能还要转存到网盘才回话，按每秒这么多字节多等一会儿。
const RELAY_RATE: u64 = 256 * 1024;
const DAY: Duration = Duration::from_secs(24 * 60 * 60);

/// 密码和令牌。打印、报错时都看不到内容。
#[derive(Clone)]
pub struct Secret(String);

impl Secret {
    pub fn new(text: impl Into<String>) -> Self {
        Self(text.into())
    }

    pub(crate) fn expose(&self) -> &str {
        &self.0
    }
}

impl fmt::Debug for Secret {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.write_str("（已隐藏）")
    }
}

/// 网络上的各种上限。默认值照顾家里的 NAS 和手机网络。
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct Limits {
    pub connect_timeout: Duration,
    /// 多久没有动静算断线。大文件传得久没关系，停住不动才算。
    pub idle_timeout: Duration,
    /// 单个文件的上限，超过的跳过并说明，不会当成已删除。
    pub max_file: u64,
    /// 一次列目录回应的上限。
    pub max_listing: u64,
    /// 同时在途的请求数。限制严的网盘要调到 1。
    pub concurrency: usize,
}

impl Default for Limits {
    fn default() -> Self {
        Self {
            connect_timeout: Duration::from_secs(10),
            idle_timeout: Duration::from_secs(60),
            max_file: 512 * 1024 * 1024,
            max_listing: 32 * 1024 * 1024,
            concurrency: 4,
        }
    }
}

/// 要发出去的一个请求。
#[derive(Clone)]
pub(crate) struct Call {
    pub method: Method,
    pub url: Url,
    pub headers: HeaderMap,
    pub body: Option<Bytes>,
    /// 回应最大收多少。
    pub most: u64,
}

/// 收完整的回应。
#[derive(Debug)]
pub(crate) struct Answer {
    pub status: StatusCode,
    pub headers: HeaderMap,
    pub body: Bytes,
    /// 从发出到收到响应头用了多久。
    pub took: Duration,
}

pub(crate) struct Wire {
    client: Client,
    limits: Limits,
    slots: Semaphore,
}

impl Wire {
    pub fn new(limits: Limits) -> Result<Self> {
        let client = Client::builder()
            .connect_timeout(limits.connect_timeout)
            .redirect(reqwest::redirect::Policy::none())
            // 有些网关把没有自报家门的请求当成爬虫拒掉。
            .user_agent(concat!("Markio/", env!("CARGO_PKG_VERSION")))
            .build()
            .map_err(|e| Error::internal(format!("网络组件启动失败：{}", root_cause(&e))))?;
        let slots = Semaphore::new(limits.concurrency.clamp(1, 64));
        Ok(Self { client, limits, slots })
    }

    pub fn limits(&self) -> &Limits {
        &self.limits
    }

    pub async fn send(&self, call: &Call) -> Result<Answer> {
        let _slot = self.slots.acquire().await.map_err(|_| Error::internal("来源已经关闭"))?;
        let asked = Instant::now();
        let pulse = Pulse::new(self.limits.idle_timeout);
        let mut request = self.client.request(call.method.clone(), call.url.clone()).headers(call.headers.clone());
        if let Some(body) = &call.body {
            // 不写长度就会变成分块上传，不少 NAS 收不了。
            request = request.header(CONTENT_LENGTH, body.len()).body(pulse.feed(body.clone()));
        }
        let reply = pulse.watch(request.send()).await?.map_err(|e| broken(&e))?;
        let took = asked.elapsed();
        self.receive(call, reply, took).await
    }

    async fn receive(&self, call: &Call, mut reply: reqwest::Response, took: Duration) -> Result<Answer> {
        let (status, headers) = (reply.status(), reply.headers().clone());
        let good = status.is_success();
        let most = if good { call.most } else { call.most.min(MOST_REFUSAL) };
        let too_large = || Error::new(Code::TooLarge, format!("对方要给的内容超过上限（{} MB）", most / 1024 / 1024));
        if good && reply.content_length().is_some_and(|len| len > most) {
            return Err(too_large());
        }
        let mut body = BytesMut::new();
        loop {
            let chunk = match tokio::time::timeout(self.limits.idle_timeout, reply.chunk()).await {
                Ok(Ok(Some(chunk))) => chunk,
                Ok(Ok(None)) => break,
                // 已经知道是拒绝了，说明文字收不全也不影响判断。
                _ if !good => break,
                Ok(Err(e)) => return Err(broken(&e)),
                Err(_) => return Err(stalled()),
            };
            if body.len() as u64 + chunk.len() as u64 > most {
                if good {
                    return Err(too_large());
                }
                break;
            }
            body.extend_from_slice(&chunk);
        }
        Ok(Answer { status, headers, body: body.freeze(), took })
    }
}

impl Answer {
    pub fn header(&self, name: &HeaderName) -> Option<&str> {
        self.headers.get(name)?.to_str().ok()
    }

    /// 对方有没有说清楚内容到哪里为止。没说的话，断在一半也看不出来。
    pub fn is_framed(&self) -> bool {
        self.headers.contains_key(CONTENT_LENGTH) || self.headers.contains_key(TRANSFER_ENCODING)
    }

    /// 请求里说过不要压缩。硬要压缩的，原样写进文档就是乱码。
    pub fn check_plain(&self) -> Result<()> {
        match self.header(&CONTENT_ENCODING) {
            None | Some("" | "identity") => Ok(()),
            Some(how) => Err(Error::corrupt(format!("对方给的内容是压缩过的（{how}），没法核对"))),
        }
    }

    /// 对方发出回应时它自己的钟，Unix 秒。
    pub fn date(&self) -> Option<i64> {
        self.header(&DATE).and_then(http_date)
    }

    /// 要它做的事做成了没有。登录过期以后，不少服务器对什么请求都回 200 加一张登录页，
    /// 那不算做成。
    pub fn is_done(&self) -> bool {
        self.status.is_success() && !(self.status == 200 && self.is_web_page())
    }

    /// 服务器自己出错了。可能是碰巧，也可能是它碰到不认识的请求就这样。
    pub fn is_hiccup(&self) -> bool {
        matches!(self.status.as_u16(), 500 | 502)
    }

    /// 是不是网页。登录页、运营商的拦截页都长这样。
    pub fn is_web_page(&self) -> bool {
        let head = &self.body[..self.body.len().min(256)];
        let head = String::from_utf8_lossy(head).trim_start_matches('\u{feff}').trim_start().to_ascii_lowercase();
        head.starts_with("<!doctype html") || head.starts_with("<html")
    }

    /// 把不成功的回应归到错误码上。`doing` 是正在做的事。
    pub fn refusal(&self, doing: &str) -> Error {
        let status = self.status.as_u16();
        let (code, why) = match status {
            401 => (Code::Unauthorized, "登录失败，账号或密码不对"),
            402 | 403 | 451 => (Code::Forbidden, "没有权限"),
            404 | 410 => (Code::NotFound, "不存在"),
            405 | 501 => (Code::Unsupported, "服务器不支持这个操作"),
            409 | 412 => (Code::Conflict, "已经有别的改动"),
            423 => (Code::Conflict, "正被别的程序锁住"),
            413 => (Code::TooLarge, "文件太大，服务器不收"),
            507 => (Code::TooLarge, "服务器空间不够"),
            429 | 503 => (Code::RateLimited, "服务器要求慢一点"),
            408 | 425 | 500..=599 => (Code::Offline, "服务器暂时出错"),
            200..=399 => (Code::Corrupt, "服务器的回应不对"),
            _ => (Code::Invalid, "服务器不接受这个请求"),
        };
        let error = Error::new(code, format!("{doing}：{why}（{status}）"));
        match self.retry_after() {
            Some(wait) if code == Code::RateLimited => error.with_retry_after(wait),
            _ => error,
        }
    }

    /// 让等多久。可以是秒数，也可以是一个时刻。
    fn retry_after(&self) -> Option<Duration> {
        let text = self.header(&RETRY_AFTER)?.trim();
        if let Ok(seconds) = text.parse() {
            return Some(Duration::from_secs(seconds).min(DAY));
        }
        let now = self.date().unwrap_or_else(|| unix_seconds(SystemTime::now()));
        let wait = http_date(text)?.saturating_sub(now).max(0);
        Some(Duration::from_secs(wait.unsigned_abs()).min(DAY))
    }
}

/// 上传有没有在动。只看总时长的话，慢网传大文件会被误判成超时。
#[derive(Clone)]
struct Pulse {
    idle: Duration,
    until: Arc<Mutex<Instant>>,
}

impl Pulse {
    fn new(idle: Duration) -> Self {
        Self { idle, until: Arc::new(Mutex::new(Instant::now() + idle)) }
    }

    fn until(&self) -> Instant {
        *self.until.lock().unwrap_or_else(PoisonError::into_inner)
    }

    fn feed(&self, mut rest: Bytes) -> reqwest::Body {
        let pulse = self.clone();
        let relay = Duration::from_secs(rest.len() as u64 / RELAY_RATE);
        let chunks = std::iter::from_fn(move || {
            let extra = if rest.len() <= CHUNK { relay } else { Duration::ZERO };
            *pulse.until.lock().unwrap_or_else(PoisonError::into_inner) = Instant::now() + pulse.idle + extra;
            (!rest.is_empty()).then(|| Ok::<_, Infallible>(rest.split_to(rest.len().min(CHUNK))))
        });
        reqwest::Body::wrap_stream(futures_util::stream::iter(chunks))
    }

    async fn watch<T>(&self, work: impl Future<Output = T>) -> Result<T> {
        let mut work = std::pin::pin!(work);
        loop {
            let until = self.until();
            match tokio::time::timeout_at(until, work.as_mut()).await {
                Ok(done) => return Ok(done),
                Err(_) if self.until() > until => {}
                Err(_) => return Err(stalled()),
            }
        }
    }
}

fn stalled() -> Error {
    Error::offline("对方很久没有动静，当作断线")
}

/// 最里层的原因最具体，也不含地址。
fn root_cause(e: &reqwest::Error) -> String {
    let mut cause: &dyn std::error::Error = e;
    while let Some(next) = cause.source() {
        cause = next;
    }
    if cause.is::<reqwest::Error>() { "网络出错".to_owned() } else { cause.to_string() }
}

fn broken(e: &reqwest::Error) -> Error {
    let cause = root_cause(e);
    Error::offline(match () {
        () if cause.contains("certificate") => format!("对方的安全证书不受信任：{cause}"),
        () if e.is_timeout() => "连接超时".to_owned(),
        () if e.is_connect() => format!("连不上：{cause}"),
        () => format!("连接中断：{cause}"),
    })
}

/// HTTP 头里的日期，Unix 秒。
pub(crate) fn http_date(text: &str) -> Option<i64> {
    httpdate::parse_http_date(text.trim()).ok().map(unix_seconds)
}

pub(crate) fn unix_seconds(at: SystemTime) -> i64 {
    at.duration_since(UNIX_EPOCH).map_or(0, |d| i64::try_from(d.as_secs()).unwrap_or(i64::MAX))
}

/// 检查用户填的地址：只收 http 和 https，不收夹在地址里的密码。
///
/// 明文传输会把密码和文档都露在路上，只有连本机时默认允许。
pub(crate) fn parse_address(text: &str, allow_insecure: bool) -> Result<Url> {
    let url = Url::parse(text.trim()).map_err(|_| Error::invalid("地址写得不对，要以 https:// 开头"))?;
    if !matches!(url.scheme(), "http" | "https") || url.host().is_none() {
        return Err(Error::invalid("地址要以 https:// 或 http:// 开头"));
    }
    if !url.username().is_empty() || url.password().is_some() {
        return Err(Error::invalid("不要把账号和密码写在地址里，请填到专门的地方"));
    }
    if url.query().is_some() || url.fragment().is_some() {
        return Err(Error::invalid("地址里不能有 ? 和 # 后面的部分"));
    }
    if url.scheme() == "http" && !allow_insecure && !is_loopback(&url) {
        return Err(Error::invalid("http:// 会明文传输密码和文档，请改用 https://，或者明确允许明文"));
    }
    Ok(url)
}

pub(crate) fn same_origin(a: &Url, b: &Url) -> bool {
    a.scheme() == b.scheme() && a.host() == b.host() && a.port_or_known_default() == b.port_or_known_default()
}

fn is_loopback(url: &Url) -> bool {
    match url.host() {
        Some(Host::Domain(name)) => name.eq_ignore_ascii_case("localhost"),
        Some(Host::Ipv4(ip)) => ip.is_loopback(),
        Some(Host::Ipv6(ip)) => ip.is_loopback(),
        None => false,
    }
}

/// 只在内网有意义的地址。服务器让我们从外面跳到这里，多半是想借我们探测内网。
pub(crate) fn is_private(url: &Url) -> bool {
    match url.host() {
        Some(Host::Domain(name)) => {
            let name = name.to_ascii_lowercase();
            name == "localhost" || [".localhost", ".local", ".lan", ".internal"].iter().any(|end| name.ends_with(end))
        }
        Some(Host::Ipv4(ip)) => is_private_v4(ip),
        Some(Host::Ipv6(ip)) => is_private_v6(ip),
        None => true,
    }
}

fn is_private_v4(ip: Ipv4Addr) -> bool {
    // 100.64/10 是运营商内网，不少组网工具也用它。
    let carrier = ip.octets()[0] == 100 && ip.octets()[1] & 0xc0 == 64;
    ip.is_private() || ip.is_loopback() || ip.is_link_local() || ip.is_unspecified() || ip.is_broadcast() || carrier
}

fn is_private_v6(ip: Ipv6Addr) -> bool {
    if let Some(inner) = ip.to_ipv4_mapped() {
        return is_private_v4(inner);
    }
    ip.is_loopback() || ip.is_unspecified() || ip.is_unique_local() || ip.is_unicast_link_local()
}

#[cfg(test)]
mod tests {
    use super::*;
    use reqwest::header::HeaderValue;

    fn answer(status: u16, headers: &[(&'static str, &'static str)]) -> Answer {
        let headers = headers.iter().map(|(k, v)| (HeaderName::from_static(k), HeaderValue::from_static(v))).collect();
        Answer { status: StatusCode::from_u16(status).unwrap(), headers, body: Bytes::new(), took: Duration::ZERO }
    }

    #[test]
    fn 状态码归到该去的错误码() {
        let cases = [
            (401, Code::Unauthorized),
            (403, Code::Forbidden),
            (404, Code::NotFound),
            (405, Code::Unsupported),
            (409, Code::Conflict),
            (412, Code::Conflict),
            (413, Code::TooLarge),
            (423, Code::Conflict),
            (429, Code::RateLimited),
            (500, Code::Offline),
            (502, Code::Offline),
            (503, Code::RateLimited),
            (507, Code::TooLarge),
            (400, Code::Invalid),
            (302, Code::Corrupt),
        ];
        for (status, code) in cases {
            assert_eq!(answer(status, &[]).refusal("试").code(), code, "{status}");
        }
    }

    #[test]
    fn 等多久可以是秒数也可以是时刻() {
        let wait = |headers| answer(503, headers).refusal("试").retry_after();
        assert_eq!(wait(&[("retry-after", "120")]), Some(Duration::from_secs(120)));
        let at = [("date", "Tue, 22 Dec 2026 08:00:00 GMT"), ("retry-after", "Tue, 22 Dec 2026 08:01:30 GMT")];
        assert_eq!(wait(&at), Some(Duration::from_secs(90)));
        assert_eq!(wait(&[("retry-after", "soon")]), None);
        assert_eq!(wait(&[]), None);
        assert_eq!(answer(500, &[("retry-after", "120")]).refusal("试").retry_after(), None);
    }

    #[test]
    fn 地址里的坑都挡在外面() {
        let bad = [
            "",
            "nas.example.com/dav",
            "ftp://nas.example.com/",
            "https://u:p@nas.example.com/",
            "https://u@nas.example.com/",
            "https://nas.example.com/?a=1",
            "https://nas.example.com/#x",
            "http://nas.example.com/dav",
            "http://192.168.1.2/dav",
        ];
        for text in bad {
            let error = parse_address(text, false).unwrap_err();
            assert_eq!(error.code(), Code::Invalid, "{text}");
            assert!(!error.message().contains("u:p"));
        }
        for text in
            ["https://nas.example.com/dav", " http://127.0.0.1:8080/ ", "http://localhost/", "http://[::1]:5005/"]
        {
            assert!(parse_address(text, false).is_ok(), "{text}");
        }
        assert!(parse_address("http://192.168.1.2/dav", true).is_ok());
    }

    #[test]
    fn 认得出内网地址() {
        let inside = [
            "http://localhost/",
            "http://a.localhost/",
            "http://nas.local/",
            "http://10.1.2.3/",
            "http://172.16.0.1/",
            "http://192.168.0.1/",
            "http://169.254.169.254/",
            "http://100.64.0.1/",
            "http://127.0.0.2/",
            "http://0.0.0.0/",
            "http://[::1]/",
            "http://[fd00::1]/",
            "http://[fe80::1]/",
            "http://[::ffff:10.0.0.1]/",
            "http://[::ffff:127.0.0.1]/",
        ];
        for text in inside {
            assert!(is_private(&Url::parse(text).unwrap()), "{text}");
        }
        for text in [
            "https://example.com/",
            "http://8.8.8.8/",
            "http://100.128.0.1/",
            "http://172.32.0.1/",
            "http://[2606:4700::1]/",
        ] {
            assert!(!is_private(&Url::parse(text).unwrap()), "{text}");
        }
    }

    #[test]
    fn 同源要协议主机端口都一样() {
        let same = |a: &str, b: &str| same_origin(&Url::parse(a).unwrap(), &Url::parse(b).unwrap());
        assert!(same("https://a.example/x", "https://A.example:443/y"));
        assert!(!same("https://a.example/", "http://a.example/"));
        assert!(!same("https://a.example/", "https://b.example/"));
        assert!(!same("https://a.example/", "https://a.example:8443/"));
    }

    #[test]
    fn 密码打印不出来() {
        assert!(!format!("{:?}", Secret::new("茶与水")).contains('茶'));
    }
}
