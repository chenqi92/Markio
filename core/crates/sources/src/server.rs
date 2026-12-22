//! Markio 自己的服务端。
//!
//! 版本就是内容哈希，写入由对方在同一步里核对，所以同一次写入重发多少遍结果都
//! 一样。第一次取完整列表，之后只问“这个游标之后变了什么”。

use std::collections::BTreeMap;
use std::fmt;
use std::sync::Arc;
use std::time::Duration;

use async_trait::async_trait;
use bytes::Bytes;
use futures_util::StreamExt;
use markio_base::{Code, ContentHash, Error, PathKey, RelPath, Result};
use reqwest::header::{ETAG, IF_MATCH, IF_NONE_MATCH, RETRY_AFTER};
use reqwest::{Client, Method, RequestBuilder, Response, StatusCode};
use serde::de::DeserializeOwned;
use serde::{Deserialize, Serialize};
use url::Url;

use crate::{Capabilities, Entry, Expect, Listing, ListingBuilder, Object, Receipt, Source, Version, WriteSafety};

/// 列表再大也不该超过这个数，超过就是对方不对劲。
const MOST_JSON: usize = 256 * 1024 * 1024;

/// 登录着的一台服务端。
#[derive(Clone)]
pub struct Server {
    http: Client,
    base: Url,
    token: String,
    id: String,
}

impl fmt::Debug for Server {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.debug_struct("Server").field("base", &self.base.as_str()).field("id", &self.id).finish_non_exhaustive()
    }
}

/// 能看到的一个库。
#[derive(Debug, Clone, PartialEq, Eq, Deserialize)]
pub struct LibraryCard {
    pub id: String,
    pub name: String,
    pub private: bool,
    pub can_write: bool,
}

#[derive(Debug, Clone, Copy, Serialize)]
pub struct Credentials<'a> {
    /// 第一次加入时填邀请码，平时登录不用。
    #[serde(skip_serializing_if = "Option::is_none")]
    pub code: Option<&'a str>,
    pub name: &'a str,
    pub password: &'a str,
    /// 这台设备叫什么，在“已登录的设备”里认得出来。
    pub device: &'a str,
}

#[derive(Deserialize)]
struct About {
    app: String,
    api: u32,
    id: String,
}

#[derive(Deserialize)]
struct Welcome {
    token: String,
}

impl Server {
    /// 登录，或者用邀请码加入。返回的令牌由调用方放进系统钥匙串。
    pub async fn sign_in(address: &str, who: Credentials<'_>) -> Result<(Self, String)> {
        let mut server = Self::greet(address).await?;
        let place = if who.code.is_some() { "api/join" } else { "api/login" };
        let request = server.request(Method::POST, server.at(&[place])?).json(&who);
        server.token = json::<Welcome>(send(request).await?).await?.token;
        let token = server.token.clone();
        Ok((server, token))
    }

    /// 用之前存下的令牌。
    pub async fn resume(address: &str, token: &str) -> Result<Self> {
        let server = Self { token: token.to_owned(), ..Self::greet(address).await? };
        send(server.request(Method::GET, server.at(&["api/me"])?)).await?;
        Ok(server)
    }

    async fn greet(address: &str) -> Result<Self> {
        let mut base = Url::parse(address.trim()).map_err(|_| Error::invalid("地址写得不对"))?;
        if !matches!(base.scheme(), "http" | "https") || base.host_str().is_none() {
            return Err(Error::invalid("地址要以 http:// 或 https:// 开头"));
        }
        if !base.path().ends_with('/') {
            base.set_path(&format!("{}/", base.path()));
        }
        base.set_query(None);
        base.set_fragment(None);
        let http = Client::builder()
            .connect_timeout(Duration::from_secs(10))
            .read_timeout(Duration::from_secs(60))
            // 跟着跳转走会把令牌交给别的地址。
            .redirect(reqwest::redirect::Policy::none())
            .build()
            .map_err(|e| Error::internal(e.to_string()))?;
        let mut server = Self { http, base, token: String::new(), id: String::new() };
        let about: About = json(send(server.http.get(server.at(&["api/server"])?)).await?).await?;
        if about.app != "markio" {
            return Err(Error::invalid("这个地址不是 Markio 服务端"));
        }
        if about.api != 1 {
            return Err(Error::unsupported("服务端的版本太新，请先更新应用"));
        }
        server.id = about.id;
        Ok(server)
    }

    pub async fn libraries(&self) -> Result<Vec<LibraryCard>> {
        json(send(self.request(Method::GET, self.at(&["api/libraries"])?)).await?).await
    }

    pub fn library(&self, id: &str) -> ServerSource {
        ServerSource { server: self.clone(), library: id.to_owned(), cache: Arc::default() }
    }

    fn at(&self, parts: &[&str]) -> Result<Url> {
        self.base.join(&parts.join("/")).map_err(|_| Error::invalid("地址写得不对"))
    }

    fn request(&self, method: Method, url: Url) -> RequestBuilder {
        let request = self.http.request(method, url);
        if self.token.is_empty() { request } else { request.bearer_auth(&self.token) }
    }
}

/// 服务端上的一个库。复制出来的共用同一份“上次看到的样子”。
#[derive(Debug, Clone)]
pub struct ServerSource {
    server: Server,
    library: String,
    cache: Arc<tokio::sync::Mutex<Option<Known>>>,
}

/// 上次看到的样子，和它对应的游标。
#[derive(Debug, Default)]
struct Known {
    cursor: String,
    entries: BTreeMap<PathKey, Entry>,
}

#[derive(Deserialize)]
struct Page {
    complete: bool,
    skipped: Vec<(String, String)>,
    changes: Vec<Change>,
    cursor: String,
    more: bool,
}

#[derive(Deserialize)]
struct Change {
    path: RelPath,
    doc: String,
    hash: Option<ContentHash>,
    size: u64,
    modified_ms: Option<i64>,
}

#[derive(Serialize)]
struct Rename<'a> {
    from: &'a RelPath,
    to: &'a RelPath,
    hash: &'a str,
}

impl Known {
    fn apply(&mut self, page: &mut Page) {
        for change in page.changes.drain(..) {
            let key = change.path.key();
            match change.hash {
                Some(hash) => drop(self.entries.insert(key, change.into_entry(hash))),
                None => drop(self.entries.remove(&key)),
            }
        }
        self.cursor = std::mem::take(&mut page.cursor);
    }
}

impl Change {
    fn into_entry(self, hash: ContentHash) -> Entry {
        Entry {
            path: self.path,
            size: self.size,
            modified_ms: self.modified_ms,
            version: Version::Strong(hash.to_string()),
            id: Some(self.doc),
            hash: Some(hash),
        }
    }

    fn into_receipt(self) -> Result<Receipt> {
        let hash = self.hash.ok_or_else(|| Error::corrupt("服务端的回执里没有版本"))?;
        Ok(Receipt { version: Version::Strong(hash.to_string()), modified_ms: self.modified_ms, id: Some(self.doc) })
    }
}

impl ServerSource {
    /// 等到这个库有变化，或者等够了时间。用来代替一遍遍地问。还没列过一次时没有
    /// 比较的起点，马上返回。
    pub async fn wait(&self, longest: Duration) -> Result<()> {
        let cursor = self.cache.lock().await.as_ref().map(|known| known.cursor.clone());
        let Some(cursor) = cursor else { return Ok(()) };
        let seconds = longest.as_secs().clamp(1, 50).to_string();
        self.page("changes", &[("since", &cursor), ("wait", &seconds)]).await.map(drop)
    }

    fn at(&self, rest: &str) -> Result<Url> {
        self.server.at(&["api/libraries", &self.library, rest])
    }

    fn file(&self, path: &RelPath) -> Result<Url> {
        let mut url = self.at("files")?;
        // 按段编码，名字里的 # ? % 才不会被当成地址的一部分。
        url.path_segments_mut().map_err(|()| Error::invalid("地址写得不对"))?.extend(path.segments());
        Ok(url)
    }

    async fn page(&self, what: &str, query: &[(&str, &str)]) -> Result<Page> {
        let mut url = self.at(what)?;
        if !query.is_empty() {
            url.query_pairs_mut().extend_pairs(query);
        }
        json(send(self.server.request(Method::GET, url)).await?).await
    }
}

#[async_trait]
impl Source for ServerSource {
    fn fingerprint(&self) -> String {
        format!("markio:{}:{}", self.server.id, self.library)
    }

    async fn capabilities(&self) -> Result<Capabilities> {
        let all = self.server.libraries().await?;
        let card = all.iter().find(|c| c.id == self.library).ok_or_else(|| Error::not_found("没有这个库"))?;
        let write = if card.can_write { WriteSafety::Atomic } else { WriteSafety::ReadOnly };
        Ok(Capabilities { write, torn_writes: false, rename: true, trash: true, max_file: None, folds_case: true })
    }

    async fn list(&self) -> Result<Listing> {
        let mut cache = self.cache.lock().await;
        let mut page = match &*cache {
            Some(known) => match self.page("changes", &[("since", &known.cursor)]).await {
                // 游标太旧，或者服务端从备份恢复过。
                Err(e) if e.is(Code::NotFound) => {
                    *cache = None;
                    self.page("entries", &[]).await?
                }
                other => other?,
            },
            None => self.page("entries", &[]).await?,
        };
        let known = cache.get_or_insert_default();
        known.apply(&mut page);
        while page.more {
            page = self.page("changes", &[("since", &known.cursor)]).await?;
            known.apply(&mut page);
        }
        let mut out = ListingBuilder::new();
        known.entries.values().cloned().for_each(|entry| out.push(entry));
        page.skipped.into_iter().for_each(|(name, reason)| out.skip(name, reason));
        if !page.complete {
            out.fail("/", Error::offline("服务端那边的文件夹没有列全"));
        }
        Ok(out.finish())
    }

    async fn read(&self, path: &RelPath) -> Result<Object> {
        let reply = send(self.server.request(Method::GET, self.file(path)?)).await?;
        let header = |name: &str| reply.headers().get(name).and_then(|v| v.to_str().ok()).map(str::to_owned);
        let tag = header(ETAG.as_str()).map(|t| t.trim_matches('"').to_owned());
        let (doc, modified) = (header("x-markio-doc"), header("x-markio-modified"));
        let bytes = reply.bytes().await.map_err(network)?;
        // 标记就是内容哈希，传坏了、被中间的代理改过都看得出来。
        let hash = ContentHash::of(&bytes).to_string();
        if tag.as_deref() != Some(&hash) {
            return Err(Error::offline(format!("{path} 没有完整收到")));
        }
        Ok(Object {
            bytes,
            version: Version::Strong(hash),
            modified_ms: modified.and_then(|m| m.parse().ok()),
            id: doc,
        })
    }

    async fn exists(&self, path: &RelPath) -> Result<bool> {
        match send(self.server.request(Method::HEAD, self.file(path)?)).await {
            Ok(_) => Ok(true),
            Err(e) if e.is(Code::NotFound) => Ok(false),
            Err(e) => Err(e),
        }
    }

    async fn write(&self, path: &RelPath, bytes: Bytes, expect: Expect<'_>) -> Result<Receipt> {
        let request = self.server.request(Method::PUT, self.file(path)?).body(bytes);
        let request = match expect {
            Expect::Absent => request.header(IF_NONE_MATCH, "*"),
            Expect::Version(v) => request.header(IF_MATCH, format!("\"{}\"", v.token())),
        };
        json::<Change>(send(request).await?).await?.into_receipt()
    }

    async fn remove(&self, path: &RelPath, expect: &Version) -> Result<()> {
        let request = self.server.request(Method::DELETE, self.file(path)?);
        send(request.header(IF_MATCH, format!("\"{}\"", expect.token()))).await.map(drop)
    }

    async fn rename(&self, from: &RelPath, to: &RelPath, expect: &Version) -> Result<Receipt> {
        let form = Rename { from, to, hash: expect.token() };
        let request = self.server.request(Method::POST, self.at("rename")?).json(&form);
        json::<Change>(send(request).await?).await?.into_receipt()
    }
}

#[derive(Deserialize)]
struct Refusal {
    error: Reason,
}

#[derive(Deserialize)]
struct Reason {
    code: Code,
    message: String,
}

/// 发出请求，把不成功的回应换成统一的错误。
async fn send(request: RequestBuilder) -> Result<Response> {
    let reply = request.send().await.map_err(network)?;
    let status = reply.status();
    if status.is_success() {
        return Ok(reply);
    }
    let wait = reply.headers().get(RETRY_AFTER).and_then(|v| v.to_str().ok()).and_then(|v| v.parse().ok());
    let refusal: Option<Refusal> = body(reply, 64 * 1024).await.ok().and_then(|b| serde_json::from_slice(&b).ok());
    let error = match refusal {
        Some(Refusal { error }) => Error::new(error.code, error.message),
        // 没有正文（例如 HEAD），或者回话的是中间的代理。
        None => Error::new(code_for(status), format!("服务端回答 {}", status.as_u16())),
    };
    Err(match wait {
        Some(seconds) => error.with_retry_after(Duration::from_secs(seconds)),
        None => error,
    })
}

fn code_for(status: StatusCode) -> Code {
    match status {
        StatusCode::UNAUTHORIZED => Code::Unauthorized,
        StatusCode::FORBIDDEN => Code::Forbidden,
        StatusCode::NOT_FOUND => Code::NotFound,
        StatusCode::CONFLICT | StatusCode::PRECONDITION_FAILED => Code::Conflict,
        StatusCode::PAYLOAD_TOO_LARGE => Code::TooLarge,
        StatusCode::TOO_MANY_REQUESTS => Code::RateLimited,
        s if s.is_server_error() => Code::Offline,
        s if s.is_redirection() => Code::Invalid,
        _ => Code::Corrupt,
    }
}

async fn json<T: DeserializeOwned>(reply: Response) -> Result<T> {
    let bytes = body(reply, MOST_JSON).await?;
    serde_json::from_slice(&bytes).map_err(|_| Error::corrupt("服务端的回应看不懂"))
}

async fn body(reply: Response, most: usize) -> Result<Vec<u8>> {
    let (mut stream, mut out) = (reply.bytes_stream(), vec![]);
    while let Some(chunk) = stream.next().await {
        let chunk = chunk.map_err(network)?;
        if out.len() + chunk.len() > most {
            return Err(Error::new(Code::TooLarge, "服务端的回应太大"));
        }
        out.extend_from_slice(&chunk);
    }
    Ok(out)
}

/// 网络错误里可能带着完整地址，只留下类别。
fn network(e: reqwest::Error) -> Error {
    if e.is_timeout() {
        return Error::offline("服务端太久没有回应");
    }
    Error::offline(if e.is_connect() { "连不上服务端" } else { "和服务端的连接断了" })
}
