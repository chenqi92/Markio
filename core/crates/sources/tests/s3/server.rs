//! 测试用的对象存储。签名按 AWS 的说明在这里另算一遍，不用来源里的那份代码。

use std::collections::BTreeMap;
use std::sync::{Arc, Mutex, MutexGuard};
use std::time::{Duration, UNIX_EPOCH};

use base64::Engine as _;
use base64::engine::general_purpose::STANDARD;
use hmac::{Hmac, KeyInit as _, Mac as _};
use markio_base::{Clock, ManualClock};
use markio_sources::s3::{Addressing, Keys, Place, S3, S3Options, Secret};
use percent_encoding::{AsciiSet, NON_ALPHANUMERIC, percent_decode_str, utf8_percent_encode};
use sha2::{Digest as _, Sha256};

use crate::http::{Request, Response, Server};

const BUCKET: &str = "my-notes";
pub const REGION: &str = "cn-north-1";
pub const ACCESS: &str = "EXAMPLEACCESSKEY";
pub const SECRET: &str = "example/secret+key";
/// 2026-12-22 08:00:00 UTC。
const START_MS: i64 = 1_797_926_400_000;

#[derive(Debug, Clone, Copy, PartialEq)]
pub enum Conditions {
    Honor,
    /// 当没看见，直接覆盖。
    Ignore,
    /// 见到条件就说没实现。
    Unsupported,
}

#[derive(Debug, Clone)]
pub struct Manner {
    pub conditions: Conditions,
    pub delete_conditions: Conditions,
    pub page: usize,
    /// 肯把键名编码了再放进 XML。
    pub encodes: bool,
    /// 写完在回应里给出新标记。
    pub put_tag: bool,
    pub session_token: Option<&'static str>,
    pub prefix: &'static str,
    /// 一收到请求头就核对条件，等正文收完直接落盘，不再看一眼。
    pub checks_early: bool,
}

impl Default for Manner {
    fn default() -> Self {
        Self {
            conditions: Conditions::Honor,
            delete_conditions: Conditions::Ignore,
            page: 1000,
            encodes: true,
            put_tag: true,
            session_token: None,
            prefix: "",
            checks_early: false,
        }
    }
}

#[derive(Clone)]
struct Thing {
    bytes: Vec<u8>,
    at_ms: i64,
    class: &'static str,
}

impl Thing {
    fn tag(&self) -> String {
        format!("\"{}\"", hex(&md5::Md5::digest(&self.bytes)))
    }
}

type Fault = Box<dyn Fn(&Request, &str) -> Option<Response> + Send + Sync>;

pub struct State {
    manner: Manner,
    things: Mutex<BTreeMap<String, Thing>>,
    pub clock: ManualClock,
    fault: Mutex<Option<Fault>>,
}

pub struct Bucket {
    pub server: Server,
    pub state: Arc<State>,
}

impl Bucket {
    pub async fn start(manner: Manner) -> Self {
        let clock = ManualClock::at(START_MS);
        let state = Arc::new(State { manner, things: Mutex::default(), clock, fault: Mutex::default() });
        let (inner, early) = (state.clone(), state.clone());
        let answer = move |request: &Request| inner.answer(request);
        let server = match state.manner.checks_early {
            true => Server::start_with(answer, move |request| early.check_early(request), |_| ()).await,
            false => Server::start(answer).await,
        };
        Self { server, state }
    }

    pub fn place(&self) -> Place {
        Place {
            endpoint: self.server.origin(),
            region: REGION.into(),
            bucket: BUCKET.into(),
            prefix: self.state.manner.prefix.into(),
            addressing: Addressing::Path,
        }
    }

    pub fn keys(&self) -> Keys {
        Keys {
            access_key: ACCESS.into(),
            secret_key: Secret::new(SECRET),
            session_token: self.state.manner.session_token.map(Secret::new),
        }
    }

    pub fn open(&self) -> S3 {
        self.open_with(S3Options::default())
    }

    pub fn open_with(&self, options: S3Options) -> S3 {
        S3::open_with_clock(self.place(), self.keys(), options, Box::new(self.state.clock.clone())).unwrap()
    }

    /// 每个请求先问它，第二个参数是键名。返回 `None` 就照常回答。
    pub fn fault(&self, fault: impl Fn(&Request, &str) -> Option<Response> + Send + Sync + 'static) {
        *self.state.fault.lock().unwrap() = Some(Box::new(fault));
    }

    pub fn heal(&self) {
        *self.state.fault.lock().unwrap() = None;
    }
}

/// 出错的回应。真的服务器还会附上签名细节和密钥编号，这里也照给，看会不会漏进错误里。
pub fn refuse(status: u16, code: &str) -> Response {
    refuse_with(status, code, "")
}

fn refuse_with(status: u16, code: &str, extra: &str) -> Response {
    Response::new(status).header("content-type", "application/xml").body(format!(
        "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<Error><Code>{code}</Code><Message>细节</Message>\
         <AWSAccessKeyId>{ACCESS}</AWSAccessKeyId>{extra}<RequestId>0A1B</RequestId></Error>"
    ))
}

impl State {
    fn things(&self) -> MutexGuard<'_, BTreeMap<String, Thing>> {
        self.things.lock().unwrap()
    }

    pub fn put(&self, key: &str, bytes: impl Into<Vec<u8>>) {
        self.put_as(key, bytes, "STANDARD");
    }

    pub fn put_as(&self, key: &str, bytes: impl Into<Vec<u8>>, class: &'static str) {
        let thing = Thing { bytes: bytes.into(), at_ms: self.clock.now_ms(), class };
        self.things().insert(key.to_owned(), thing);
    }

    pub fn get(&self, key: &str) -> Option<Vec<u8>> {
        self.things().get(key).map(|t| t.bytes.clone())
    }

    pub fn keys(&self) -> Vec<String> {
        self.things().keys().cloned().collect()
    }

    fn answer(&self, request: &Request) -> Response {
        self.clock.advance(1);
        let path = decode(request.path());
        let mut parts = path.trim_start_matches('/').splitn(2, '/');
        let (bucket, key) = (parts.next().unwrap(), parts.next().unwrap_or_default());
        let fault = self.fault.lock().unwrap().as_ref().and_then(|f| f(request, key));
        let answer = match fault.or_else(|| self.check(request)) {
            Some(answer) => answer,
            None if bucket != BUCKET => refuse(404, "NoSuchBucket"),
            None => self.dispatch(request, key),
        };
        answer.header("date", http_date(self.clock.now_ms()))
    }

    fn check_early(&self, request: &mut Request) -> Option<Response> {
        if request.method != "PUT" {
            return None;
        }
        let path = decode(request.path());
        let key = path.trim_start_matches('/').split_once('/').unwrap().1;
        let refused = self.refuses(request, key);
        // 签过名的头不能拿掉，做个记号，落盘时就不再看。
        request.headers.push(("checked".into(), "yes".into()));
        refused
    }

    /// 照常处理一个请求，不管签名，也不作怪。
    pub fn dispatch(&self, request: &Request, key: &str) -> Response {
        match (request.method.as_str(), key) {
            ("GET", "") => self.list(request),
            ("GET" | "HEAD", _) => self.download(request, key),
            ("PUT", _) => self.upload(request, key),
            ("DELETE", _) => self.delete(request, key),
            _ => refuse(405, "MethodNotAllowed"),
        }
    }

    fn list(&self, request: &Request) -> Response {
        let query = parse_query(request.query());
        let get = |name: &str| query.iter().find(|(k, _)| k == name).map(|(_, v)| v.as_str());
        assert_eq!(get("list-type"), Some("2"));
        let prefix = get("prefix").unwrap_or_default();
        let most = self.manner.page.min(get("max-keys").unwrap().parse().unwrap());
        let after = get("continuation-token").map(|t| String::from_utf8(STANDARD.decode(t).unwrap()).unwrap());
        let encodes = self.manner.encodes && get("encoding-type") == Some("url");
        let show = |key: &str| if encodes { encode(key).replace("%20", "+") } else { escape(key) };

        let things = self.things();
        let mut rest = things.iter().filter(|(k, _)| k.starts_with(prefix) && after.as_ref().is_none_or(|a| *k > a));
        let page: Vec<_> = rest.by_ref().take(most).collect();
        let more = rest.next().is_some();
        let mut body = String::from("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n");
        body += "<ListBucketResult xmlns=\"http://s3.amazonaws.com/doc/2006-03-01/\">";
        body += &format!("<Name>{BUCKET}</Name><Prefix>{}</Prefix><KeyCount>{}</KeyCount>", show(prefix), page.len());
        body += &format!("<MaxKeys>{most}</MaxKeys><IsTruncated>{more}</IsTruncated>");
        if encodes {
            body += "<EncodingType>url</EncodingType>";
        }
        if more {
            body +=
                &format!("<NextContinuationToken>{}</NextContinuationToken>", STANDARD.encode(page.last().unwrap().0));
        }
        for (key, thing) in page {
            body += &format!(
                "<Contents><Key>{}</Key><LastModified>{}</LastModified><ETag>{}</ETag><Size>{}</Size>\
                 <StorageClass>{}</StorageClass></Contents>",
                show(key),
                iso_date(thing.at_ms),
                escape(&thing.tag()),
                thing.bytes.len(),
                thing.class,
            );
        }
        Response::new(200).header("content-type", "application/xml").body(body + "</ListBucketResult>")
    }

    fn download(&self, request: &Request, key: &str) -> Response {
        let Some(thing) = self.things().get(key).cloned() else { return refuse(404, "NoSuchKey") };
        if thing.class == "GLACIER" && request.method == "GET" {
            return refuse(403, "InvalidObjectState");
        }
        let answer = Response::new(200).header("etag", thing.tag()).header("last-modified", http_date(thing.at_ms));
        answer.body(thing.bytes)
    }

    /// 前提不成立时给出拒绝。
    fn refuses(&self, request: &Request, key: &str) -> Option<Response> {
        let (is, is_new) = (request.header("if-match"), request.header("if-none-match") == Some("*"));
        let tag = self.things().get(key).map(Thing::tag);
        match self.manner.conditions {
            Conditions::Ignore => None,
            Conditions::Unsupported if is.is_some() || is_new => Some(refuse(501, "NotImplemented")),
            Conditions::Honor if is_new && tag.is_some() => Some(refuse(412, "PreconditionFailed")),
            Conditions::Honor if is.is_some() && tag.is_none() => Some(refuse(404, "NoSuchKey")),
            Conditions::Honor if is.is_some() && is != tag.as_deref() => Some(refuse(412, "PreconditionFailed")),
            _ => None,
        }
    }

    fn upload(&self, request: &Request, key: &str) -> Response {
        if request.header("checked").is_none()
            && let Some(refusal) = self.refuses(request, key)
        {
            return refusal;
        }
        let mut things = self.things();
        let thing = Thing { bytes: request.body.clone(), at_ms: self.clock.now_ms(), class: "STANDARD" };
        let answer = Response::new(200);
        let answer = if self.manner.put_tag { answer.header("etag", thing.tag()) } else { answer };
        things.insert(key.to_owned(), thing);
        answer
    }

    fn delete(&self, request: &Request, key: &str) -> Response {
        let is = request.header("if-match");
        let mut things = self.things();
        let tag = things.get(key).map(Thing::tag);
        match self.manner.delete_conditions {
            Conditions::Unsupported if is.is_some() => return refuse(501, "NotImplemented"),
            Conditions::Honor if is.is_some() && is != tag.as_deref() => return refuse(412, "PreconditionFailed"),
            _ => {}
        }
        things.remove(key);
        Response::new(204)
    }

    /// 签名对不对。对了返回 `None`。
    fn check(&self, request: &Request) -> Option<Response> {
        let field = |name: &str| {
            let text = request.header("authorization")?.strip_prefix("AWS4-HMAC-SHA256 ")?;
            text.split(',').find_map(|part| part.trim().strip_prefix(name)?.strip_prefix('=')).map(str::to_owned)
        };
        let (Some(credential), Some(names), Some(signature)) =
            (field("Credential"), field("SignedHeaders"), field("Signature"))
        else {
            return Some(refuse(403, "AccessDenied"));
        };
        let [key, day, region, "s3", "aws4_request"] = credential.split('/').collect::<Vec<_>>()[..] else {
            return Some(refuse(400, "AuthorizationHeaderMalformed"));
        };
        if key != ACCESS {
            return Some(refuse(403, "InvalidAccessKeyId"));
        }
        if region != REGION {
            return Some(refuse_with(400, "AuthorizationHeaderMalformed", &format!("<Region>{REGION}</Region>")));
        }
        if request.header("x-amz-security-token") != self.manner.session_token {
            return Some(refuse(400, "InvalidToken"));
        }
        let at = request.header("x-amz-date").unwrap();
        assert!(at.starts_with(day), "日期要和凭证范围里的一致");
        if (seconds(at) - self.clock.now_ms() / 1000).abs() > 15 * 60 {
            return Some(refuse(403, "RequestTimeTooSkewed"));
        }
        let payload = hex(&Sha256::digest(&request.body));
        if request.header("x-amz-content-sha256") != Some(&payload) {
            return Some(refuse(400, "XAmzContentSHA256Mismatch"));
        }
        let signed: Vec<&str> = names.split(';').collect();
        let must = |k: &str| k == "host" || k == "content-type" || k.starts_with("x-amz-") || k.starts_with("if-");
        assert!(request.headers.iter().filter(|(k, _)| must(k)).all(|(k, _)| signed.contains(&k.as_str())), "{names}");
        assert!(signed.is_sorted(), "{names}");

        let headers: String = signed.iter().map(|k| format!("{k}:{}\n", request.header(k).unwrap())).collect();
        let query = canonical_query(request.query());
        let path = encode(&decode(request.path()));
        let whole = format!("{}\n{path}\n{query}\n{headers}\n{names}\n{payload}", request.method);
        let scope = format!("{day}/{REGION}/s3/aws4_request");
        let text = format!("AWS4-HMAC-SHA256\n{at}\n{scope}\n{}", hex(&Sha256::digest(whole)));
        let secret = format!("AWS4{SECRET}").into_bytes();
        let secret = [day, REGION, "s3", "aws4_request"].iter().fold(secret, |key, part| sign(&key, part));
        (hex(&sign(&secret, &text)) != signature).then(|| refuse(403, "SignatureDoesNotMatch"))
    }
}

fn sign(key: &[u8], text: &str) -> Vec<u8> {
    let mut mac = Hmac::<Sha256>::new_from_slice(key).unwrap();
    mac.update(text.as_bytes());
    mac.finalize().into_bytes().to_vec()
}

fn hex(bytes: &[u8]) -> String {
    bytes.iter().map(|b| format!("{b:02x}")).collect()
}

fn decode(text: &str) -> String {
    percent_decode_str(text).decode_utf8().unwrap().into_owned()
}

fn encode(text: &str) -> String {
    const KEY: &AsciiSet = &NON_ALPHANUMERIC.remove(b'/').remove(b'-').remove(b'_').remove(b'.').remove(b'~');
    utf8_percent_encode(text, KEY).to_string()
}

fn escape(text: &str) -> String {
    text.replace('&', "&amp;").replace('<', "&lt;").replace('"', "&quot;")
}

fn parse_query(text: &str) -> Vec<(String, String)> {
    let pairs = text.split('&').filter(|p| !p.is_empty());
    pairs.map(|p| p.split_once('=').unwrap_or((p, ""))).map(|(k, v)| (decode(k), decode(v))).collect()
}

fn canonical_query(text: &str) -> String {
    let strict = |t: &str| encode(t).replace('/', "%2F");
    let mut pairs: Vec<_> = parse_query(text).iter().map(|(k, v)| format!("{}={}", strict(k), strict(v))).collect();
    pairs.sort();
    pairs.join("&")
}

fn http_date(ms: i64) -> String {
    httpdate::fmt_http_date(UNIX_EPOCH + Duration::from_millis(ms as u64))
}

/// `20261222T080000Z` 是 Unix 第几秒。
fn seconds(text: &str) -> i64 {
    const MONTHS: [&str; 12] = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];
    let month = MONTHS[text[4..6].parse::<usize>().unwrap() - 1];
    // 星期几不影响换算，随便写一个再逐个试。
    ["Mon", "Tue", "Wed", "Thu", "Fri", "Sat", "Sun"]
        .iter()
        .find_map(|week| {
            let (day, year) = (&text[6..8], &text[..4]);
            let time = format!("{}:{}:{}", &text[9..11], &text[11..13], &text[13..15]);
            httpdate::parse_http_date(&format!("{week}, {day} {month} {year} {time} GMT")).ok()
        })
        .map(|at| at.duration_since(UNIX_EPOCH).unwrap().as_secs() as i64)
        .unwrap()
}

/// `2026-12-22T08:00:00.123Z`
fn iso_date(ms: i64) -> String {
    let text = http_date(ms);
    let [_, day, month, year, time, _] = text.split(' ').collect::<Vec<_>>()[..] else { panic!("{text}") };
    let month = "JanFebMarAprMayJunJulAugSepOctNovDec".find(month).unwrap() / 3 + 1;
    format!("{year}-{month:02}-{day}T{time}.{:03}Z", ms % 1000)
}
