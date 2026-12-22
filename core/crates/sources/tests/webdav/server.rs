//! 测试用的 WebDAV 服务器。文件放在内存里，钟可以拨，脾气可以调。

use std::collections::{BTreeMap, BTreeSet};
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, Mutex, MutexGuard, OnceLock};
use std::time::{Duration, Instant, UNIX_EPOCH};

use base64::Engine as _;
use markio_base::{Clock, ManualClock};
use markio_sources::webdav::{Auth, Limits, Secret, WebDav, WebDavOptions};
use percent_encoding::{AsciiSet, NON_ALPHANUMERIC, percent_decode_str, utf8_percent_encode};
use sha2::Digest as _;

use crate::http::{Request, Response, Server};

/// 路径里带中文和空格，地址拼错一点就对不上。
const BASE: &str = "/dav/我的 笔记";
pub const USER: &str = "chen";
pub const PASSWORD: &str = "mi ma:茶";
const TOKEN: &str = "tok-cha";
/// 2026-12-22 08:00:00 UTC。
pub const START_MS: i64 = 1_797_926_400_000;

#[derive(Debug, Clone, Copy, PartialEq)]
pub enum Conditions {
    /// 严格检查。
    Honor,
    /// 当没看见，直接覆盖。
    Ignore,
    /// 带了条件就拒绝，对的也拒绝。有的反向代理会造成这种情况。
    RefuseAll,
}

#[derive(Debug, Clone, Copy, PartialEq)]
pub enum Tags {
    Strong,
    Weak,
    None,
    /// 写成强的，其实只是秒加大小（nginx 的写法）。
    Seconds,
    /// 同样只精确到秒，但揉成了看不出来历的样子。
    Blurred,
    /// 改过一秒之内是弱的，之后转强（Apache 的写法）。
    WarmsUp,
}

/// 回应里怎么写 href。
#[derive(Debug, Clone, Copy, PartialEq)]
pub enum Href {
    Plain,
    /// 带协议和主机名。
    Full,
    /// 除了百分号什么都不编码。
    Raw,
    /// 编码用小写，文件夹结尾不带斜杠。
    Lower,
    /// 前面的代理改过路径，回应里还是后面那套。
    Behind,
}

#[derive(Debug, Clone, Copy, PartialEq)]
pub enum Login {
    Open,
    Basic,
    Md5,
    Sha256,
    Bearer,
}

#[derive(Debug, Clone)]
pub struct Manner {
    pub conditions: Conditions,
    pub tags: Tags,
    /// 写完在回应里给出新标记。
    pub put_tag: bool,
    pub folds_case: bool,
    pub moves: bool,
    pub honors_overwrite: bool,
    pub href: Href,
    /// 每页最多列几个。
    pub page: Option<usize>,
    pub login: Login,
    /// 每个登录口令能用几次。
    pub nonce_uses: u32,
    /// 下载转去另一台机器。
    pub detour: Option<String>,
    /// 不许写。
    pub read_only: bool,
    /// 点开头的名字不让建。
    pub no_dots: bool,
    /// 边收边写，上传断在半路就留下半截。
    pub tears: bool,
    /// 一收到请求头就核对条件，等正文收完直接落盘，不再看一眼。
    pub checks_early: bool,
}

impl Default for Manner {
    fn default() -> Self {
        Self {
            conditions: Conditions::Honor,
            tags: Tags::Strong,
            put_tag: true,
            folds_case: false,
            moves: true,
            honors_overwrite: true,
            href: Href::Plain,
            page: None,
            login: Login::Open,
            nonce_uses: u32::MAX,
            detour: None,
            read_only: false,
            no_dots: false,
            tears: false,
            checks_early: false,
        }
    }
}

#[derive(Clone)]
struct File {
    bytes: Vec<u8>,
    at_ms: i64,
    serial: u64,
}

#[derive(Default)]
struct Disk {
    files: BTreeMap<String, File>,
    folders: BTreeSet<String>,
    serial: u64,
    nonce: u32,
    used: u32,
}

type Fault = Box<dyn Fn(&Request, &str) -> Option<Response> + Send + Sync>;

pub struct State {
    manner: Manner,
    disk: Mutex<Disk>,
    clock: ManualClock,
    /// 上一个请求是什么时候来的。
    last: Mutex<Instant>,
    fault: Mutex<Option<Fault>>,
}

pub struct Dav {
    pub server: Server,
    pub state: Arc<State>,
}

impl Dav {
    pub async fn start(manner: Manner) -> Self {
        let state = Arc::new(State {
            manner,
            disk: Mutex::default(),
            clock: ManualClock::at(START_MS),
            last: Mutex::new(Instant::now()),
            fault: Mutex::default(),
        });
        let (inner, early, cut) = (state.clone(), state.clone(), state.clone());
        let server = Server::start_with(
            move |request| inner.answer(request),
            move |request| early.check_early(request),
            move |request| cut.keep_half(request),
        );
        Self { server: server.await, state }
    }

    pub fn address(&self) -> String {
        format!("{}{}/", self.server.origin(), encode(BASE))
    }

    pub fn auth(&self) -> Auth {
        match self.state.manner.login {
            Login::Open => Auth::Anonymous,
            Login::Bearer => Auth::Bearer { account: USER.into(), token: Secret::new(TOKEN) },
            _ => Auth::Password { user: USER.into(), password: Secret::new(PASSWORD) },
        }
    }

    /// 内容放在另一台机器上的服务器：下载时先让人去那边取。
    pub async fn start_with_depot(manner: Manner) -> (Self, Server) {
        let shelf = Arc::new(OnceLock::<Arc<State>>::new());
        let there = shelf.clone();
        let depot = Server::start(move |request| {
            let serial = request.path().trim_start_matches('/');
            match there.get().and_then(|state| state.by_serial(serial)) {
                Some(bytes) => Response::new(200).body(bytes),
                None => Response::new(404),
            }
        })
        .await;
        let dav = Self::start(Manner { detour: Some(depot.origin()), ..manner }).await;
        assert!(shelf.set(dav.state.clone()).is_ok());
        (dav, depot)
    }

    pub fn open(&self) -> WebDav {
        self.open_with(WebDavOptions::default())
    }

    pub fn open_with(&self, options: WebDavOptions) -> WebDav {
        WebDav::open(&self.address(), self.auth(), options).unwrap()
    }

    /// 本机的钟由测试拨。
    pub fn open_at(&self, options: WebDavOptions, clock: &ManualClock) -> WebDav {
        WebDav::open_with_clock(&self.address(), self.auth(), options, Box::new(clock.clone())).unwrap()
    }

    pub fn open_limited(&self, limits: Limits) -> WebDav {
        self.open_with(WebDavOptions { limits, ..WebDavOptions::default() })
    }

    /// 每个请求先问它。返回 `None` 就照常回答。
    pub fn fault(&self, fault: impl Fn(&Request, &str) -> Option<Response> + Send + Sync + 'static) {
        *self.state.fault.lock().unwrap() = Some(Box::new(fault));
    }

    /// 只作怪一次。
    pub fn fault_once(&self, fault: impl Fn(&Request, &str) -> Option<Response> + Send + Sync + 'static) {
        let spent = AtomicBool::new(false);
        self.fault(move |request, path| {
            let answer = if spent.load(Ordering::SeqCst) { None } else { fault(request, path) };
            spent.fetch_or(answer.is_some(), Ordering::SeqCst);
            answer
        });
    }

    pub fn heal(&self) {
        *self.state.fault.lock().unwrap() = None;
    }
}

impl State {
    fn disk(&self) -> MutexGuard<'_, Disk> {
        self.disk.lock().unwrap()
    }

    pub fn tick(&self, ms: i64) {
        self.clock.advance(ms);
    }

    /// 每个请求走一毫秒，所以一串操作都落在同一秒里。只有“过一秒转强”的那种，客户端
    /// 会真的停下来等，才把等的时间也算上。
    fn pass_time(&self) {
        let mut last = self.last.lock().unwrap();
        let gap = last.elapsed().as_millis() as i64;
        *last = Instant::now();
        self.tick(if self.manner.tags == Tags::WarmsUp && gap >= 1000 { gap } else { 1 });
    }

    /// 别的程序绕过我们，直接改了服务器上的文件。
    pub fn put(&self, path: &str, bytes: impl Into<Vec<u8>>) {
        let (now, mut disk) = (self.clock.now_ms(), self.disk());
        for (at, _) in path.match_indices('/') {
            disk.folders.insert(path[..at].to_owned());
        }
        disk.serial += 1;
        let serial = disk.serial;
        disk.files.insert(path.to_owned(), File { bytes: bytes.into(), at_ms: now, serial });
    }

    pub fn get(&self, path: &str) -> Option<Vec<u8>> {
        self.disk().files.get(path).map(|f| f.bytes.clone())
    }

    pub fn drop_folder(&self, path: &str) {
        let inside = format!("{path}/");
        let mut disk = self.disk();
        disk.files.retain(|name, _| !name.starts_with(&inside));
        disk.folders.retain(|name| name != path && !name.starts_with(&inside));
    }

    pub fn names(&self) -> Vec<String> {
        self.disk().files.keys().cloned().collect()
    }

    fn tag(&self, file: &File) -> Option<String> {
        let (seconds, size) = (file.at_ms.div_euclid(1000), file.bytes.len());
        match self.manner.tags {
            Tags::Strong => Some(format!("\"rev-{:x}\"", file.serial)),
            Tags::Weak => Some(format!("W/\"rev-{:x}\"", file.serial)),
            Tags::None => None,
            Tags::Seconds => Some(format!("\"{seconds:x}-{size:x}\"")),
            Tags::Blurred => Some(format!("\"b{:x}\"", (seconds as u64).wrapping_mul(1_000_003) ^ (size as u64) << 40)),
            Tags::WarmsUp => {
                let weak = if self.clock.now_ms() - file.at_ms < 1000 { "W/" } else { "" };
                Some(format!("{weak}\"{size:x}-{:x}\"", file.at_ms * 1000 + file.serial as i64 % 1000))
            }
        }
    }

    fn path_of(request: &Request) -> Option<String> {
        let decoded = percent_decode_str(request.path()).decode_utf8().unwrap().into_owned();
        decoded.strip_prefix(BASE).map(|p| p.trim_matches('/').to_owned())
    }

    fn check_early(&self, request: &mut Request) -> Option<Response> {
        let path = Self::path_of(request).filter(|_| self.manner.checks_early && request.method == "PUT")?;
        let refused = self.refuses(request, self.disk().files.get(&path));
        request.headers.retain(|(name, _)| !name.starts_with("if-"));
        refused.then(|| Response::new(412).header("date", when(self.clock.now_ms())))
    }

    fn keep_half(&self, request: &Request) {
        let path = Self::path_of(request).filter(|_| self.manner.tears && request.method == "PUT");
        if let Some(path) = path.filter(|p| !self.refuses(request, self.disk().files.get(p))) {
            self.put(&path, request.body.clone());
        }
    }

    pub fn answer(&self, request: &Request) -> Response {
        self.pass_time();
        let date = when(self.clock.now_ms());
        let path = Self::path_of(request);
        let fault = self.fault.lock().unwrap().as_ref().and_then(|f| f(request, path.as_deref().unwrap_or_default()));
        let answer = match (fault, path) {
            (Some(answer), _) => answer,
            (None, None) => Response::new(404),
            (None, Some(path)) => match self.check_login(request) {
                Some(refusal) => refusal,
                None => self.dispatch(request, &path),
            },
        };
        answer.header("date", date)
    }

    /// 照常处理一个请求，不管登录，也不作怪。
    pub fn dispatch(&self, request: &Request, path: &str) -> Response {
        let writing = !matches!(request.method.as_str(), "PROPFIND" | "GET");
        if writing && self.manner.read_only {
            return Response::new(403);
        }
        match request.method.as_str() {
            "PROPFIND" => self.propfind(request, path),
            "GET" => self.download(path),
            "PUT" => self.upload(request, path),
            "MKCOL" => self.mkcol(path),
            "DELETE" => self.delete(request, path),
            "MOVE" => self.rename(request, path),
            _ => Response::new(405),
        }
    }

    /// 磁盘上真正的名字。不分大小写时，写法不同也找得到。
    fn real(&self, disk: &Disk, path: &str) -> Option<String> {
        let all = disk.files.keys().chain(&disk.folders);
        let same =
            |name: &&String| *name == path || self.manner.folds_case && name.to_lowercase() == path.to_lowercase();
        all.into_iter().find(same).cloned()
    }

    fn propfind(&self, request: &Request, path: &str) -> Response {
        let disk = self.disk();
        let real = if path.is_empty() { Some(String::new()) } else { self.real(&disk, path) };
        let Some(path) = real else { return Response::new(404) };
        let folder = path.is_empty() || disk.folders.contains(&path);
        let children: Vec<String> = match request.header("depth") {
            Some("0") => vec![],
            Some("1") if !folder => vec![],
            Some("1") => {
                let prefix = if path.is_empty() { String::new() } else { format!("{path}/") };
                let all = disk.folders.iter().chain(disk.files.keys());
                all.filter(|n| n.strip_prefix(&prefix).is_some_and(|rest| !rest.is_empty() && !rest.contains('/')))
                    .cloned()
                    .collect()
            }
            _ => return Response::new(403),
        };
        let from: usize = request.query().strip_prefix("from=").map_or(0, |n| n.parse().unwrap());
        let page = self.manner.page.unwrap_or(usize::MAX);
        let shown = children.iter().skip(from).take(page);
        let items: String = std::iter::once(&path).chain(shown).map(|name| self.item(&disk, request, name)).collect();
        // 前缀怎么写都合法，换着来。
        let (open, close) = match self.manner.href {
            Href::Raw => ("<multistatus xmlns=\"DAV:\">".to_owned(), "</multistatus>"),
            _ => ("<D:multistatus xmlns:D=\"DAV:\" xmlns:lp1=\"DAV:\">".to_owned(), "</D:multistatus>"),
        };
        let mut answer = Response::new(207)
            .header("content-type", "application/xml; charset=utf-8")
            .body(format!("<?xml version=\"1.0\" encoding=\"utf-8\"?>\n{open}{items}{close}\n"));
        if children.len() > from.saturating_add(page) {
            let next = format!("http://{}{}?from={}", request.header("host").unwrap(), request.path(), from + page);
            answer = answer.header("link", format!("<{next}>; rel=\"next\""));
        }
        answer
    }

    fn item(&self, disk: &Disk, request: &Request, path: &str) -> String {
        let file = disk.files.get(path);
        let slash = if file.is_none() && self.manner.href != Href::Lower { "/" } else { "" };
        let base = if self.manner.href == Href::Behind { "/volume1/web" } else { BASE };
        let full = if path.is_empty() { format!("{base}{slash}") } else { format!("{base}/{path}{slash}") };
        let href = match self.manner.href {
            Href::Raw => full.replace('%', "%25").replace('&', "&amp;").replace('<', "&lt;"),
            Href::Full => format!("http://{}{}", request.header("host").unwrap(), encode(&full)),
            Href::Lower => lower_hex(&encode(&full)),
            Href::Plain | Href::Behind => encode(&full),
        };
        let p = if self.manner.href == Href::Raw { "" } else { "D:" };
        let (found, missing) = match file {
            Some(file) => {
                let tag = self.tag(file).map(|t| format!("<{p}getetag>{}</{p}getetag>", t.replace('"', "&quot;")));
                let found = format!(
                    "<{p}resourcetype/><{p}getcontentlength>{}</{p}getcontentlength><{p}getlastmodified>{}</{p}getlastmodified>{}",
                    file.bytes.len(),
                    when(file.at_ms),
                    tag.clone().unwrap_or_default(),
                );
                (found, if tag.is_none() { format!("<{p}getetag/>") } else { String::new() })
            }
            None => (
                format!("<{p}resourcetype><{p}collection/></{p}resourcetype>"),
                format!("<{p}getcontentlength/><{p}getetag/>"),
            ),
        };
        let stat = |props: &str, status: &str| {
            format!("<{p}propstat><{p}prop>{props}</{p}prop><{p}status>HTTP/1.1 {status}</{p}status></{p}propstat>")
        };
        let missing = if missing.is_empty() { missing } else { stat(&missing, "404 Not Found") };
        format!("<{p}response><{p}href>{href}</{p}href>{}{missing}</{p}response>", stat(&found, "200 OK"))
    }

    fn download(&self, path: &str) -> Response {
        let disk = self.disk();
        let Some(name) = self.real(&disk, path) else { return Response::new(404) };
        let Some(file) = disk.files.get(&name) else {
            return Response::new(200).body("<html><body>目录索引</body></html>");
        };
        if let Some(other) = &self.manner.detour {
            return Response::new(302).header("location", format!("{other}/{:x}", file.serial));
        }
        let answer = Response::new(200).header("last-modified", when(file.at_ms)).body(file.bytes.clone());
        match self.tag(file) {
            Some(tag) => answer.header("etag", tag),
            None => answer,
        }
    }

    /// 下载转去的那台机器用编号取内容。
    fn by_serial(&self, serial: &str) -> Option<Vec<u8>> {
        let serial = u64::from_str_radix(serial, 16).ok()?;
        self.disk().files.values().find(|f| f.serial == serial).map(|f| f.bytes.clone())
    }

    /// 前提不成立时给出拒绝。
    fn refuses(&self, request: &Request, current: Option<&File>) -> bool {
        let (is, is_not) = (request.header("if-match"), request.header("if-none-match"));
        match self.manner.conditions {
            Conditions::Ignore => false,
            Conditions::RefuseAll => is.is_some() || is_not.is_some(),
            Conditions::Honor => {
                let tag = current.and_then(|f| self.tag(f)).filter(|t| !t.starts_with("W/"));
                is_not == Some("*") && current.is_some() || is.is_some_and(|want| tag.as_deref() != Some(want))
            }
        }
    }

    fn upload(&self, request: &Request, path: &str) -> Response {
        let (now, mut disk) = (self.clock.now_ms(), self.disk());
        if self.manner.no_dots && path.rsplit('/').next().unwrap().starts_with('.') {
            return Response::new(403);
        }
        if disk.folders.contains(path) {
            return Response::new(405);
        }
        if path.rsplit_once('/').is_some_and(|(parent, _)| !disk.folders.contains(parent)) {
            return Response::new(409);
        }
        let name = self.real(&disk, path);
        let old = name.as_ref().and_then(|n| disk.files.get(n)).cloned();
        if self.refuses(request, old.as_ref()) {
            return Response::new(412);
        }
        disk.serial += 1;
        let file = File { bytes: request.body.clone(), at_ms: now, serial: disk.serial };
        let tag = self.tag(&file).filter(|_| self.manner.put_tag);
        disk.files.insert(name.unwrap_or_else(|| path.to_owned()), file);
        let answer = Response::new(if old.is_some() { 204 } else { 201 });
        match tag {
            Some(tag) => answer.header("etag", tag),
            None => answer,
        }
    }

    fn mkcol(&self, path: &str) -> Response {
        let mut disk = self.disk();
        if path.is_empty() || self.real(&disk, path).is_some() {
            return Response::new(405);
        }
        if path.rsplit_once('/').is_some_and(|(parent, _)| !disk.folders.contains(parent)) {
            return Response::new(409);
        }
        disk.folders.insert(path.to_owned());
        Response::new(201)
    }

    fn delete(&self, request: &Request, path: &str) -> Response {
        let mut disk = self.disk();
        let Some(name) = self.real(&disk, path) else { return Response::new(404) };
        if self.refuses(request, disk.files.get(&name)) {
            return Response::new(412);
        }
        let inside = format!("{name}/");
        disk.files.retain(|n, _| *n != name && !n.starts_with(&inside));
        disk.folders.retain(|n| *n != name && !n.starts_with(&inside));
        Response::new(204)
    }

    fn rename(&self, request: &Request, path: &str) -> Response {
        if !self.manner.moves {
            return Response::new(502);
        }
        let host = format!("http://{}", request.header("host").unwrap());
        let Some(to) = request.header("destination").and_then(|d| d.strip_prefix(&host)) else {
            return Response::new(502);
        };
        let to = percent_decode_str(to).decode_utf8().unwrap().into_owned();
        let Some(to) = to.strip_prefix(BASE).map(|p| p.trim_matches('/').to_owned()) else { return Response::new(502) };
        let mut disk = self.disk();
        let Some(from) = self.real(&disk, path) else { return Response::new(404) };
        if self.refuses(request, disk.files.get(&from)) {
            return Response::new(412);
        }
        let taken = self.real(&disk, &to);
        if taken.is_some() && self.manner.honors_overwrite && request.header("overwrite") == Some("F") {
            return Response::new(412);
        }
        if to.rsplit_once('/').is_some_and(|(parent, _)| !disk.folders.contains(parent)) {
            return Response::new(409);
        }
        taken.iter().for_each(|name| drop(disk.files.remove(name)));
        let file = disk.files.remove(&from).unwrap();
        disk.files.insert(to, file);
        Response::new(201)
    }

    fn check_login(&self, request: &Request) -> Option<Response> {
        let given = request.header("authorization").unwrap_or_default();
        let refusal = |ask: String| Some(Response::new(401).header("www-authenticate", ask));
        match self.manner.login {
            Login::Open => None,
            Login::Bearer if given == format!("Bearer {TOKEN}") => None,
            Login::Bearer => refusal("Bearer realm=\"dav\"".into()),
            Login::Basic => {
                let right = base64::engine::general_purpose::STANDARD.encode(format!("{USER}:{PASSWORD}"));
                if given == format!("Basic {right}") { None } else { refusal("Basic realm=\"dav\"".into()) }
            }
            Login::Md5 | Login::Sha256 => {
                let mut disk = self.disk();
                let asked = |disk: &Disk, stale: &str| {
                    let nonce = format!("nonce-{}", disk.nonce);
                    let algorithm = if self.manner.login == Login::Md5 { "MD5" } else { "SHA-256" };
                    // 明文方式也一并提供，客户端不该选它。
                    let basic = "Basic realm=\"dav\", ";
                    format!(
                        "{basic}Digest realm=\"dav\", qop=\"auth\", algorithm={algorithm}, nonce=\"{nonce}\", opaque=\"o=1,2\"{stale}"
                    )
                };
                if !self.digest_is_right(request, given, &format!("nonce-{}", disk.nonce)) {
                    let expired = given.starts_with("Digest") && !given.contains(&format!("\"nonce-{}\"", disk.nonce));
                    return refusal(asked(&disk, if expired { ", stale=true" } else { "" }));
                }
                disk.used += 1;
                if disk.used > self.manner.nonce_uses {
                    (disk.used, disk.nonce) = (0, disk.nonce + 1);
                    return refusal(asked(&disk, ", stale=true"));
                }
                None
            }
        }
    }

    fn digest_is_right(&self, request: &Request, given: &str, nonce: &str) -> bool {
        let field = |name: &str| {
            let at = given.find(&format!(" {name}="))? + name.len() + 2;
            let rest = &given[at..];
            Some(match rest.strip_prefix('"') {
                Some(quoted) => quoted.split('"').next().unwrap().to_owned(),
                None => rest.split(',').next().unwrap().trim().to_owned(),
            })
        };
        let hash = |text: String| match self.manner.login {
            Login::Md5 => md5::Md5::digest(text).iter().map(|b| format!("{b:02x}")).collect::<String>(),
            _ => sha2::Sha256::digest(text).iter().map(|b| format!("{b:02x}")).collect::<String>(),
        };
        let (Some(uri), Some(nc), Some(cnonce)) = (field("uri"), field("nc"), field("cnonce")) else { return false };
        let who = hash(format!("{USER}:dav:{PASSWORD}"));
        let what = hash(format!("{}:{uri}", request.method));
        let right = hash(format!("{who}:{nonce}:{nc}:{cnonce}:auth:{what}"));
        uri == request.target && field("nonce").as_deref() == Some(nonce) && field("response") == Some(right)
    }
}

fn when(ms: i64) -> String {
    httpdate::fmt_http_date(UNIX_EPOCH + Duration::from_millis(ms as u64))
}

fn encode(path: &str) -> String {
    const PATH: &AsciiSet = &NON_ALPHANUMERIC.remove(b'/').remove(b'-').remove(b'_').remove(b'.').remove(b'~');
    utf8_percent_encode(path, PATH).to_string()
}

fn lower_hex(text: &str) -> String {
    let mut out = String::new();
    let mut parts = text.split('%');
    out.push_str(parts.next().unwrap());
    for part in parts {
        out.push('%');
        out.push_str(&part[..2].to_lowercase());
        out.push_str(&part[2..]);
    }
    out
}
