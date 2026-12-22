//! 远端来源共用的传输层：超时、大小上限、并发上限、出错归类。S3 也走这里。
//!
//! 一次 [`Wire::send`] 就是一问一答，整个回应收完才返回，名额随之放掉。这样上层
//! 怎么组合请求都不会互相等名额等死。跳转一概不自动跟，由上层决定，免得把密码
//! 带到别的主机去。

use std::fmt;
use std::time::{Duration, SystemTime, UNIX_EPOCH};

use bytes::{Bytes, BytesMut};
use markio_base::{Code, Error, Result};
use percent_encoding::{AsciiSet, NON_ALPHANUMERIC};
use reqwest::header::{
    CONTENT_ENCODING, CONTENT_LENGTH, CONTENT_TYPE, DATE, HeaderMap, HeaderName, RETRY_AFTER, TRANSFER_ENCODING,
};
use reqwest::{Client, Method, StatusCode};
use tokio::sync::Semaphore;
use tokio::time::Instant;
use url::Url;

use super::host::is_loopback;
use super::pulse::{Flow, Gate, Pulse};

/// 除了字母、数字和 `-_.~` 全部编码。`+`、`;`、`&` 放在路径里虽然合法，但有的
/// 服务器会另作解释；S3 的签名也要求这样写。
pub(crate) const STRICT: &AsciiSet = &NON_ALPHANUMERIC.remove(b'-').remove(b'_').remove(b'.').remove(b'~');

/// 出错时的回应只看个开头，够认出错误码就行。
const MOST_REFUSAL: u64 = 64 * 1024;
/// 停在半路的上传最多停这么久，这段时间不算它没动静。
const LONGEST_PAUSE: Duration = Duration::from_secs(30);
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
    /// 多久没有动静算断线。大文件传得久没关系，停住不动，或者每秒来不了一千字节才算。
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
    /// 探测时让上传在半路停一下。平时没有。
    pub gate: Option<Gate>,
}

/// 收完整的回应。
#[derive(Debug)]
pub(crate) struct Answer {
    pub status: StatusCode,
    pub headers: HeaderMap,
    pub body: Bytes,
    /// 从发出到收到响应头用了多久。
    pub took: Duration,
    /// 收正文又用了多久。
    pub lasted: Duration,
}

pub(crate) struct Wire {
    client: Client,
    /// 连本机用的，不理会环境变量里配的代理。连本机允许不加密，理由就是不出这台机器，
    /// 交给代理就不成立了。
    nearby: Client,
    limits: Limits,
    slots: Semaphore,
}

impl Wire {
    pub fn new(limits: Limits) -> Result<Self> {
        let plain = || {
            Client::builder()
                .connect_timeout(limits.connect_timeout)
                .redirect(reqwest::redirect::Policy::none())
                // 有些网关把没有自报家门的请求当成爬虫拒掉。
                .user_agent(concat!("Markio/", env!("CARGO_PKG_VERSION")))
        };
        let failed = |e: reqwest::Error| Error::internal(format!("网络组件启动失败：{}", root_cause(&e)));
        let client = plain().build().map_err(failed)?;
        let nearby = plain().no_proxy().build().map_err(failed)?;
        let slots = Semaphore::new(limits.concurrency.clamp(1, 64));
        Ok(Self { client, nearby, limits, slots })
    }

    pub fn limits(&self) -> &Limits {
        &self.limits
    }

    pub async fn send(&self, call: &Call) -> Result<Answer> {
        // 停在半路的那一个不占名额：它等的就是后面那一个，占着就等死了。
        let _slot = match call.gate {
            Some(_) => None,
            None => Some(self.slots.acquire().await.map_err(|_| Error::internal("来源已经关闭"))?),
        };
        let asked = Instant::now();
        let paused = if call.gate.is_some() { LONGEST_PAUSE } else { Duration::ZERO };
        let pulse = Pulse::new(self.limits.idle_timeout + paused);
        let client = if is_loopback(&call.url) { &self.nearby } else { &self.client };
        let mut request = client.request(call.method.clone(), call.url.clone()).headers(call.headers.clone());
        if let Some(body) = &call.body {
            let feed = call.gate.as_ref().map_or_else(|| pulse.feed(body.clone()), |gate| gate.feed(body));
            // 不写长度就会变成分块上传，不少 NAS 收不了。
            request = request.header(CONTENT_LENGTH, body.len()).body(feed);
        }
        let reply = pulse.watch(request.send()).await.ok_or_else(stalled)?.map_err(|e| broken(&e))?;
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
        let began = Instant::now();
        let mut body = BytesMut::new();
        let mut flow = Flow::new(self.limits.idle_timeout);
        loop {
            let chunk = match flow.watch(reply.chunk()).await {
                Some(Ok(Some(chunk))) => chunk,
                Some(Ok(None)) => break,
                // 已经知道是拒绝了，说明文字收不全也不影响判断。
                _ if !good => break,
                Some(Err(e)) => return Err(broken(&e)),
                None => return Err(stalled()),
            };
            flow.note(chunk.len());
            if body.len() as u64 + chunk.len() as u64 > most {
                if good {
                    return Err(too_large());
                }
                break;
            }
            body.extend_from_slice(&chunk);
        }
        Ok(Answer { status, headers, body: body.freeze(), took, lasted: began.elapsed() })
    }
}

impl AsRef<Answer> for Answer {
    fn as_ref(&self) -> &Answer {
        self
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
        let odd = |name: &HeaderName, fine: &[&str]| {
            let told =
                self.headers.get_all(name).iter().map(|v| String::from_utf8_lossy(v.as_bytes()).to_ascii_lowercase());
            let all: Vec<String> =
                told.flat_map(|v| v.split(',').map(|p| p.trim().to_owned()).collect::<Vec<_>>()).collect();
            all.into_iter().find(|part| !part.is_empty() && !fine.contains(&part.as_str()))
        };
        match odd(&CONTENT_ENCODING, &["identity"]).or_else(|| odd(&TRANSFER_ENCODING, &["chunked", "identity"])) {
            None => Ok(()),
            Some(how) => Err(Error::corrupt(format!("对方给的内容是压缩过的（{how}），没法核对"))),
        }
    }

    /// 对方发出回应时它自己的钟，Unix 秒。
    pub fn date(&self) -> Option<i64> {
        self.header(&DATE).and_then(http_date)
    }

    /// 要它做的事确实做成了。
    ///
    /// 光看 200 不行：登录过期、连着要认证的无线网时，不少地方对什么请求都回 200，再附上
    /// 一张网页、一段脚本或者一句 JSON。真写成了、删掉了的，很少在 200 里带正文。
    pub fn is_done(&self) -> bool {
        match self.status.as_u16() {
            201 | 204 => true,
            200..=299 => self.body.is_empty() && !self.is_labelled(&["html", "json"]),
            _ => false,
        }
    }

    /// 嘴上说成了，可又不像。到底成没成，要再去看一眼才知道。
    pub fn is_doubtful(&self) -> bool {
        self.status.is_success() && !self.is_done()
    }

    fn is_labelled(&self, kinds: &[&str]) -> bool {
        let kind = self.header(&CONTENT_TYPE).unwrap_or_default().to_ascii_lowercase();
        kinds.iter().any(|k| kind.contains(k))
    }

    /// 服务器自己出错了。可能是碰巧，也可能是它碰到不认识的请求就这样。
    pub fn is_hiccup(&self) -> bool {
        matches!(self.status.as_u16(), 500 | 502)
    }

    /// 是不是网页。登录页、运营商的拦截页都长这样。前面可能还垫着 XML 声明和注释。
    ///
    /// 只用来把话说清楚。靠它分真假不行，写法太多，认不全。
    pub fn is_web_page(&self) -> bool {
        if self.body.is_empty() {
            // 问 HEAD 时没有正文，只能看它说的类型。
            return self.is_labelled(&["html"]);
        }
        let head = String::from_utf8_lossy(&self.body[..self.body.len().min(1024)]).to_ascii_lowercase();
        let mut rest = head.trim_start_matches('\u{feff}').trim_start();
        for (open, close) in [("<?xml", "?>"), ("<!--", "-->")] {
            let after = rest.strip_prefix(open).and_then(|r| r.split_once(close));
            rest = after.map_or(rest, |(_, after)| after.trim_start());
        }
        rest.starts_with("<!doctype html") || rest.starts_with("<html")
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

#[cfg(test)]
mod tests {
    use super::*;
    use reqwest::header::HeaderValue;

    fn answer(status: u16, headers: &[(&'static str, &'static str)]) -> Answer {
        let headers = headers.iter().map(|(k, v)| (HeaderName::from_static(k), HeaderValue::from_static(v))).collect();
        let status = StatusCode::from_u16(status).unwrap();
        Answer { status, headers, body: Bytes::new(), took: Duration::ZERO, lasted: Duration::ZERO }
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
    fn 说成了却带着别的东西的不当真() {
        let html = [("content-type", "text/html; charset=utf-8")];
        let with = |status, headers: &[(&'static str, &'static str)], body: &'static str| {
            let answer = Answer { body: Bytes::from_static(body.as_bytes()), ..answer(status, headers) };
            (answer.is_done(), answer.is_doubtful())
        };
        for page in ["<!DOCTYPE html>", "<script>x</script>", "{\"code\":401}", "Please login first."] {
            assert_eq!(with(200, &[], page), (false, true), "{page}");
            assert_eq!(with(201, &html, page), (true, false), "正经新建成功的也会附一句说明");
        }
        assert_eq!(with(200, &html, ""), (false, true));
        assert_eq!(with(200, &[], ""), (true, false));
        assert_eq!(with(204, &[], ""), (true, false));
        assert_eq!(with(403, &html, "<html>"), (false, false));
    }

    #[test]
    fn 网页前面垫着东西也认得出() {
        let page = |body: &'static str| Answer { body: Bytes::from_static(body.as_bytes()), ..answer(200, &[]) };
        for body in [
            "\u{feff} <!DOCTYPE HTML>",
            "<html>",
            "<!-- v3 -->\n<html>",
            "<?xml version=\"1.0\"?>\n<!DOCTYPE html PUBLIC \"-//W3C//DTD XHTML 1.0\">",
        ] {
            assert!(page(body).is_web_page(), "{body}");
        }
        assert!(!page("<?xml version=\"1.0\"?><multistatus/>").is_web_page());
        assert!(!page("# 标题").is_web_page());
    }

    #[test]
    fn 压缩过的不收() {
        for headers in [
            [("content-encoding", "gzip")],
            [("content-encoding", "identity, br")],
            [("transfer-encoding", "gzip, chunked")],
        ] {
            assert_eq!(answer(200, &headers).check_plain().unwrap_err().code(), Code::Corrupt, "{headers:?}");
        }
        for headers in
            [[("content-encoding", "identity")], [("content-encoding", "")], [("transfer-encoding", "Chunked")]]
        {
            assert!(answer(200, &headers).check_plain().is_ok(), "{headers:?}");
        }
    }

    #[test]
    fn 密码打印不出来() {
        assert!(!format!("{:?}", Secret::new("茶与水")).contains('茶'));
    }
}
