//! 发签过名的请求，看懂对方的拒绝。

use bytes::Bytes;
use markio_base::{Clock, Code, Error, RelPath, Result};
use reqwest::Method;
use reqwest::header::{ACCEPT_ENCODING, AUTHORIZATION, CONTENT_TYPE, HeaderMap, HeaderName, HeaderValue};
use url::Url;

use super::sign::{Draft, Keys, Stamp, authorize, encode_key, encode_query, sha256_hex};
use super::{Addressing, Place};
use crate::webdav::host::parse_address;
use crate::webdav::http::{Answer, Call, Limits, Wire};
use crate::webdav::pulse::Gate;
use crate::webdav::xml::{Node, each_child};

/// 键名最长这么多字节。
const LONGEST_KEY: usize = 1024;

pub(crate) struct Client {
    pub wire: Wire,
    /// 桶的网址，以 `/` 结尾。
    root: Url,
    region: String,
    keys: Keys,
    clock: Box<dyn Clock>,
    /// 空的，或者以 `/` 结尾。
    pub prefix: String,
}

/// 一个要签名的请求。
#[derive(Clone)]
pub(crate) struct Ask<'a> {
    pub method: Method,
    /// 空的表示桶本身。
    pub key: &'a str,
    pub query: &'a [(&'a str, &'a str)],
    pub headers: Vec<(HeaderName, &'a str)>,
    pub body: Option<Bytes>,
    pub most: u64,
    /// 探测时让上传在半路停一下。
    pub gate: Option<Gate>,
}

impl<'a> Ask<'a> {
    pub fn new(method: Method, key: &'a str) -> Self {
        Self { method, key, query: &[], headers: Vec::new(), body: None, most: 1024 * 1024, gate: None }
    }
}

impl Client {
    pub fn new(place: &Place, keys: Keys, limits: Limits, allow_insecure: bool, clock: Box<dyn Clock>) -> Result<Self> {
        if !is_name(&place.bucket) {
            return Err(Error::invalid("桶名只能有字母、数字、点和横线，两头要是字母或数字"));
        }
        if !is_name(&place.region) {
            return Err(Error::invalid("区域写得不对，例如 us-east-1；不分区域的服务可以填 auto"));
        }
        let secret = [Some(&keys.secret_key), keys.session_token.as_ref()];
        let shown = |text: &str| !text.is_empty() && text.bytes().all(|b| b.is_ascii_graphic());
        if !shown(&keys.access_key) || !secret.iter().flatten().all(|s| shown(s.expose())) {
            return Err(Error::invalid("访问密钥是空的，或者混进了空格和看不见的字符"));
        }
        let mut root = parse_address(&place.endpoint, allow_insecure)?;
        let mut path = root.path().trim_end_matches('/').to_owned();
        match place.addressing {
            Addressing::Path => path = format!("{path}/{}", place.bucket),
            Addressing::VirtualHost => {
                let host = format!("{}.{}", place.bucket, root.host_str().unwrap_or_default());
                root.set_host(Some(&host)).map_err(|_| Error::invalid("桶名和端点拼不成网址，请改用路径风格"))?;
            }
        }
        root.set_path(&format!("{path}/"));
        let prefix = match place.prefix.trim_matches('/') {
            "" => String::new(),
            text => format!("{}/", RelPath::parse(text).map_err(|e| e.context("桶里的文件夹"))?),
        };
        Ok(Self { wire: Wire::new(limits)?, root, region: place.region.clone(), keys, clock, prefix })
    }

    pub fn root(&self) -> &Url {
        &self.root
    }

    /// Unix 秒。
    pub fn now(&self) -> i64 {
        self.clock.now_ms().div_euclid(1000)
    }

    pub fn key(&self, path: &RelPath) -> Result<String> {
        let key = format!("{}{path}", self.prefix);
        if key.len() > LONGEST_KEY {
            return Err(Error::invalid(format!("{path} 的名字太长，对象存储放不下")));
        }
        Ok(key)
    }

    pub async fn send(&self, ask: Ask<'_>) -> Result<Answer> {
        self.wire.send(&self.prepare(ask)?).await
    }

    /// 编码、签名，得到可以直接发出去的请求。
    fn prepare(&self, ask: Ask<'_>) -> Result<Call> {
        let mut url = self.root.clone();
        // 路径风格下，问桶本身时不带结尾的斜杠。
        match ask.key {
            "" if url.path().len() > 1 => url.set_path(self.root.path().trim_end_matches('/')),
            key => url.set_path(&format!("{}{}", self.root.path(), encode_key(key))),
        }
        let query = encode_query(ask.query);
        url.set_query((!query.is_empty()).then_some(query.as_str()));

        let payload = sha256_hex(ask.body.as_deref().unwrap_or_default());
        let stamp = Stamp::at(self.clock.now_ms());
        let host = match (url.host_str().unwrap_or_default(), url.port()) {
            (host, Some(port)) => format!("{host}:{port}"),
            (host, None) => host.to_owned(),
        };
        let token = self.keys.session_token.as_ref().map(|t| t.expose());
        let mut signed: Vec<(&str, &str)> = ask.headers.iter().map(|(name, value)| (name.as_str(), *value)).collect();
        signed.extend([("x-amz-content-sha256", payload.as_str()), ("x-amz-date", stamp.full.as_str())]);
        signed.extend(token.map(|t| ("x-amz-security-token", t)));

        let mut headers = HeaderMap::new();
        for (name, value) in &signed {
            let name = HeaderName::from_bytes(name.as_bytes()).map_err(|_| Error::internal("请求头的名字写错了"))?;
            let mut value = HeaderValue::from_str(value).map_err(|_| Error::invalid("请求头里有不能用的字符"))?;
            value.set_sensitive(name == "x-amz-security-token");
            headers.insert(name, value);
        }
        signed.push(("host", &host));
        let draft =
            Draft { method: ask.method.as_str(), path: url.path(), query: &query, headers: signed, payload: &payload };
        let text = authorize(&draft, &stamp, &self.region, &self.keys)?;
        let mut value = HeaderValue::from_str(&text).map_err(|_| Error::invalid("访问密钥里有不能用的字符"))?;
        value.set_sensitive(true);
        headers.insert(AUTHORIZATION, value);
        // 不签它：有的代理会改这个头，签了反而通不过。
        headers.insert(ACCEPT_ENCODING, HeaderValue::from_static("identity"));
        Ok(Call { method: ask.method, url, headers, body: ask.body, most: ask.most, gate: ask.gate })
    }

    /// 把拒绝归到错误码上。对方在正文里写了具体原因，比状态码准。
    pub fn refusal(&self, answer: &Answer, doing: &str) -> Error {
        let reason = Reason::read(answer);
        let say = |code, why: String| Error::new(code, format!("{doing}：{why}"));
        match reason.code.as_str() {
            "NoSuchKey" => say(Code::NotFound, "不在了".into()),
            "NoSuchBucket" => say(Code::NotFound, "没有这个桶".into()),
            "InvalidAccessKeyId"
            | "SignatureDoesNotMatch"
            | "ExpiredToken"
            | "InvalidToken"
            | "TokenRefreshRequired" => say(Code::Unauthorized, format!("访问密钥不对或者已经过期（{}）", reason.code)),
            "AccessDenied" | "AllAccessDisabled" | "AccountProblem" => {
                say(Code::Forbidden, format!("没有权限（{}）", reason.code))
            }
            "RequestTimeTooSkewed" => {
                let gap = answer.date().map_or(0, |theirs| self.now().saturating_sub(theirs));
                let side = if gap < 0 { "慢" } else { "快" };
                let about = if gap == 0 {
                    String::new()
                } else {
                    format!("，大约{side}了 {} 分钟", (gap.abs() + 30) / 60)
                };
                say(Code::Invalid, format!("这台设备的时间和服务器对不上{about}，请先校准时间"))
            }
            "AuthorizationHeaderMalformed"
            | "PermanentRedirect"
            | "TemporaryRedirect"
            | "IllegalLocationConstraintException" => {
                let hint = reason.region.map_or_else(String::new, |r| format!("，应该是 {r}"));
                say(Code::Invalid, format!("区域或端点填得不对{hint}（{}）", reason.code))
            }
            "PreconditionFailed" | "ConditionalRequestConflict" | "OperationAborted" => {
                say(Code::Conflict, "已经有别的改动".into())
            }
            "InvalidObjectState" => say(Code::Unsupported, "对象在归档存储里，要先在控制台取回".into()),
            "EntityTooLarge" => say(Code::TooLarge, "文件太大，服务器不收".into()),
            "QuotaExceeded" | "XMinioStorageFull" | "InsufficientStorage" => {
                say(Code::TooLarge, "服务器空间不够".into())
            }
            "SlowDown" | "ServiceUnavailable" | "TooManyRequests" | "RequestLimitExceeded" => {
                // 有的服务用 400 或 403 说限流，等多久仍以响应头为准。
                let plain = answer.refusal(doing);
                let error = say(Code::RateLimited, "服务器要求慢一点".into());
                plain.retry_after().map_or(error.clone(), |wait| error.with_retry_after(wait))
            }
            "InternalError" | "RequestTimeout" => say(Code::Offline, "服务器暂时出错".into()),
            "" => answer.refusal(doing),
            other => {
                let plain = answer.refusal(doing);
                let error = Error::new(plain.code(), format!("{}：{other}", plain.message()));
                plain.retry_after().map_or(error.clone(), |wait| error.with_retry_after(wait))
            }
        }
    }
}

fn is_name(text: &str) -> bool {
    let plain = |c: char| c.is_ascii_alphanumeric();
    text.starts_with(plain) && text.ends_with(plain) && text.chars().all(|c| plain(c) || "-._".contains(c))
}

/// 正文里的出错原因。只取错误码：其余字段会带着签名细节和密钥编号。
#[derive(Default)]
struct Reason {
    code: String,
    region: Option<String>,
}

impl Reason {
    fn read(answer: &Answer) -> Self {
        let mut out = Self {
            region: answer.header(&HeaderName::from_static("x-amz-bucket-region")).map(str::to_owned),
            ..Self::default()
        };
        // 读到一半认不出来也没关系，用已经认出的部分。
        let _ = each_child(
            &answer.body,
            |_, name| name == "Error",
            |node: Node| {
                let text = node.text.trim();
                match node.name {
                    "Code" if text.bytes().all(|b| b.is_ascii_alphanumeric() || b == b'.') => {
                        out.code = text.to_owned()
                    }
                    "Region" if !text.is_empty() => out.region = Some(text.to_owned()),
                    _ => {}
                }
                Ok(())
            },
        );
        // 问 HEAD 时没有正文，只能看状态码。
        if out.code.is_empty() && matches!(answer.status.as_u16(), 301 | 307 | 308) {
            out.code = "PermanentRedirect".to_owned();
        }
        out
    }
}

/// 上传时写明类型，控制台和别的软件才能直接预览。
pub(crate) fn content_type(path: &RelPath) -> (HeaderName, &'static str) {
    (CONTENT_TYPE, crate::webdav::media_type(path))
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::webdav::Secret;
    use markio_base::ManualClock;
    use reqwest::header::RANGE;

    fn place(endpoint: &str, addressing: Addressing) -> Place {
        let text = |t: &str| t.to_owned();
        Place {
            endpoint: text(endpoint),
            region: text("us-east-1"),
            bucket: text("examplebucket"),
            prefix: String::new(),
            addressing,
        }
    }

    fn client(place: &Place, token: Option<&str>) -> Result<Client> {
        let keys = Keys {
            access_key: "AKIAIOSFODNN7EXAMPLE".into(),
            secret_key: Secret::new("wJalrXUtnFEMI/K7MDENG/bPxRfiCYEXAMPLEKEY"),
            session_token: token.map(Secret::new),
        };
        Client::new(place, keys, Limits::default(), false, Box::new(ManualClock::at(1_369_353_600_000)))
    }

    fn header(call: &Call, name: &str) -> String {
        call.headers[name].to_str().unwrap().to_owned()
    }

    #[test]
    fn 整个请求和官方示例一致() {
        let at = client(&place("https://s3.amazonaws.com", Addressing::VirtualHost), None).unwrap();
        let read = Ask { headers: vec![(RANGE, "bytes=0-9")], ..Ask::new(Method::GET, "test.txt") };
        let call = at.prepare(read).unwrap();
        assert_eq!(call.url.as_str(), "https://examplebucket.s3.amazonaws.com/test.txt");
        assert!(header(&call, "authorization").ends_with(
            "SignedHeaders=host;range;x-amz-content-sha256;x-amz-date,\
             Signature=f0e8bdb87c964420e857bd35b5d6ed310bd44f0170aba48dd91039c6036bdb41"
        ));
        let list = Ask { query: &[("prefix", "J"), ("max-keys", "2")], ..Ask::new(Method::GET, "") };
        let call = at.prepare(list).unwrap();
        assert_eq!(call.url.as_str(), "https://examplebucket.s3.amazonaws.com/?max-keys=2&prefix=J");
        assert!(
            header(&call, "authorization")
                .ends_with("34b48302e7b5fa45bde8084f4b7868a86f0a534bc59db6670ed5711ef69dc6f7")
        );
    }

    #[test]
    fn 两种寻址风格都拼得对() {
        let url = |endpoint, addressing, key| {
            client(&place(endpoint, addressing), None)
                .unwrap()
                .prepare(Ask::new(Method::GET, key))
                .unwrap()
                .url
                .to_string()
        };
        assert_eq!(
            url("https://s3.example.com", Addressing::Path, "a b/茶.md"),
            "https://s3.example.com/examplebucket/a%20b/%E8%8C%B6.md"
        );
        assert_eq!(url("https://s3.example.com/", Addressing::Path, ""), "https://s3.example.com/examplebucket");
        assert_eq!(
            url("https://gw.example.com:9000/s3/", Addressing::Path, "a"),
            "https://gw.example.com:9000/s3/examplebucket/a"
        );
        assert_eq!(
            url("https://s3.example.com:9000", Addressing::VirtualHost, "a"),
            "https://examplebucket.s3.example.com:9000/a"
        );
    }

    #[test]
    fn 临时凭证要签进去() {
        let call = client(&place("https://s3.example.com", Addressing::Path), Some("tok+en=")).unwrap();
        let call = call.prepare(Ask::new(Method::HEAD, "a")).unwrap();
        assert_eq!(header(&call, "x-amz-security-token"), "tok+en=");
        assert!(
            header(&call, "authorization")
                .contains("SignedHeaders=host;x-amz-content-sha256;x-amz-date;x-amz-security-token,")
        );
        assert!(!format!("{:?}", call.headers).contains("tok+en"));
    }

    #[test]
    fn 写错的设置当场指出来() {
        let good = place("https://s3.example.com", Addressing::Path);
        assert!(client(&good, None).is_ok());
        let bad = [
            Place { bucket: String::new(), ..good.clone() },
            Place { bucket: "a/b".into(), ..good.clone() },
            Place { region: "华东".into(), ..good.clone() },
            Place { region: String::new(), ..good.clone() },
            Place { endpoint: "http://s3.example.com".into(), ..good.clone() },
            Place { endpoint: "s3.example.com".into(), ..good.clone() },
            Place { prefix: "a/../b".into(), ..good.clone() },
            Place { endpoint: "https://127.0.0.1".into(), addressing: Addressing::VirtualHost, ..good.clone() },
        ];
        for place in bad {
            assert_eq!(client(&place, None).err().map(|e| e.code()), Some(Code::Invalid), "{place:?}");
        }
        assert_eq!(client(&good, Some("a b")).err().map(|e| e.code()), Some(Code::Invalid));
        assert_eq!(client(&Place { prefix: "/笔记/".into(), ..good }, None).unwrap().prefix, "笔记/");
    }
}
