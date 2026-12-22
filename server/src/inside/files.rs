//! 库和文件：同步用的就是这几条。
//!
//! 写入一定要带前提：`If-None-Match: *` 表示新建，`If-Match` 带上自己手里那一版的
//! 标记。标记就是内容哈希，所以同一次写入重发多少遍，结果都一样。

use std::time::Duration;

use axum::Router;
use axum::body::Body;
use axum::extract::{Path, Query, State};
use axum::http::{HeaderMap, HeaderValue, Response, StatusCode, header};
use axum::response::{IntoResponse, Json};
use axum::routing::{get, post};
use bytes::Bytes;
use markio_base::{Code, ContentHash, DocId, Error, RelPath};
use serde::{Deserialize, Serialize};

use super::account::admin;
use super::{Inside, Signed};
use crate::http::Reply;
use crate::libraries::Card;
use crate::library::{Change, Health, Need, Page, Revision, Who};

/// 一页最多给多少条变更。
const PAGE: usize = 2_000;
const LONGEST_WAIT: Duration = Duration::from_secs(50);

pub fn routes() -> Router<Inside> {
    Router::new()
        .route("/api/libraries", get(libraries).post(add_library))
        .route("/api/libraries/{id}/health", get(health))
        .route("/api/libraries/{id}/scan", post(scan))
        .route("/api/libraries/{id}/missing/accept", post(accept_missing))
        .route("/api/libraries/{id}/entries", get(entries))
        .route("/api/libraries/{id}/changes", get(changes))
        .route("/api/libraries/{id}/files/{*path}", get(read).put(write).delete(remove))
        .route("/api/libraries/{id}/rename", post(rename))
        .route("/api/libraries/{id}/docs/{doc}/history", get(history))
        .route("/api/libraries/{id}/revisions/{rev}", get(revision))
}

impl Signed {
    pub(super) fn who(&self) -> Who {
        Who { member: Some(self.member.id), session: Some(self.session) }
    }
}

async fn libraries(State(inside): State<Inside>, who: Signed) -> Json<Vec<Card>> {
    Json(inside.libraries.list(&who.member))
}

#[derive(Deserialize)]
struct NewLibrary {
    name: String,
    /// 服务器上已有的文件夹。不给就新建一个。
    folder: Option<std::path::PathBuf>,
    #[serde(default)]
    private: bool,
}

async fn add_library(
    State(inside): State<Inside>,
    who: Signed,
    Json(form): Json<NewLibrary>,
) -> Reply<impl IntoResponse> {
    // 指定服务器上的任意文件夹等于能读那里的文件，只给管理员。
    if form.folder.is_some() || !form.private {
        admin(&who)?;
    }
    let folder = form.folder.unwrap_or_else(|| inside.libraries.default_folder());
    let owner = form.private.then_some(who.member.id);
    let card = inside.libraries.add(&form.name, &folder, owner).await?;
    Ok((StatusCode::CREATED, Json(card)))
}

async fn health(State(inside): State<Inside>, who: Signed, Path(id): Path<String>) -> Reply<Json<Health>> {
    Ok(Json(inside.libraries.for_reading(&id, &who.member)?.health()))
}

async fn scan(State(inside): State<Inside>, who: Signed, Path(id): Path<String>) -> Reply<Json<Health>> {
    let library = inside.libraries.for_reading(&id, &who.member)?;
    library.scan().await?;
    Ok(Json(library.health()))
}

async fn accept_missing(
    State(inside): State<Inside>,
    who: Signed,
    Path(id): Path<String>,
) -> Reply<Json<serde_json::Value>> {
    let library = inside.libraries.for_deciding(&id, &who.member)?;
    let removed = library.accept_missing(who.who()).await?;
    Ok(Json(serde_json::json!({ "removed": removed })))
}

/// 完整的一份。`complete` 为假时，不能把“这里没有”当成删除。
#[derive(Serialize)]
struct Everything {
    complete: bool,
    skipped: Vec<(String, String)>,
    #[serde(flatten)]
    page: Page,
}

async fn entries(State(inside): State<Inside>, who: Signed, Path(id): Path<String>) -> Reply<Json<Everything>> {
    let library = inside.libraries.for_reading(&id, &who.member)?;
    let Health { complete, skipped, .. } = library.health();
    Ok(Json(Everything { complete, skipped, page: library.everything().await? }))
}

#[derive(Deserialize)]
struct Since {
    since: String,
    /// 没有新变化时最多等几秒。
    #[serde(default)]
    wait: u64,
}

async fn changes(
    State(inside): State<Inside>,
    who: Signed,
    Path(id): Path<String>,
    Query(ask): Query<Since>,
) -> Reply<Json<Everything>> {
    let library = inside.libraries.for_reading(&id, &who.member)?;
    if ask.wait > 0 {
        library.wait(&ask.since, LONGEST_WAIT.min(Duration::from_secs(ask.wait))).await;
        // 等的这段时间里，这次登录可能已经被注销了。
        inside.members.still_in(who.session).await?;
    }
    let page = library.since(&ask.since, PAGE).await?;
    let page = page.ok_or_else(|| Error::not_found("记录对不上了，请重新取完整列表"))?;
    let Health { complete, skipped, .. } = library.health();
    Ok(Json(Everything { complete, skipped, page }))
}

async fn read(
    State(inside): State<Inside>,
    who: Signed,
    Path((id, path)): Path<(String, String)>,
    headers: HeaderMap,
) -> Reply<Response<Body>> {
    let library = inside.libraries.for_reading(&id, &who.member)?;
    let (change, bytes) = library.read(&RelPath::parse(&path)?).await?;
    let hash = change.hash.ok_or_else(|| Error::not_found(format!("没有 {path}")))?;
    let same = headers.get(header::IF_NONE_MATCH).and_then(|v| v.to_str().ok()).is_some_and(|v| v == tag(hash));
    let mut reply = if same { StatusCode::NOT_MODIFIED.into_response() } else { content(&change.path, bytes) };
    describe(reply.headers_mut(), &change, hash);
    Ok(reply)
}

async fn write(
    State(inside): State<Inside>,
    who: Signed,
    Path((id, path)): Path<(String, String)>,
    headers: HeaderMap,
    bytes: Bytes,
) -> Reply<impl IntoResponse> {
    let library = inside.libraries.for_writing(&id, &who.member)?;
    let need = match (read_tag(&headers, header::IF_NONE_MATCH)?, read_tag(&headers, header::IF_MATCH)?) {
        (Some(Tag::Any), None) => Need::Absent,
        (None, Some(Tag::Hash(hash))) => Need::Exactly(hash),
        _ => {
            return Err(Error::invalid("写入要说明前提：If-None-Match: * 或者 If-Match"))?;
        }
    };
    let (change, made) = library.write(&RelPath::parse(&path)?, bytes, need, who.who()).await?;
    let status = if made { StatusCode::CREATED } else { StatusCode::OK };
    Ok((status, Json(change)))
}

async fn remove(
    State(inside): State<Inside>,
    who: Signed,
    Path((id, path)): Path<(String, String)>,
    headers: HeaderMap,
) -> Reply<StatusCode> {
    let library = inside.libraries.for_writing(&id, &who.member)?;
    let Some(Tag::Hash(hash)) = read_tag(&headers, header::IF_MATCH)? else {
        return Err(Error::invalid("删除要带上手里那一版的 If-Match"))?;
    };
    library.remove(&RelPath::parse(&path)?, hash, who.who()).await?;
    Ok(StatusCode::NO_CONTENT)
}

#[derive(Deserialize)]
struct Rename {
    from: RelPath,
    to: RelPath,
    hash: ContentHash,
}

async fn rename(
    State(inside): State<Inside>,
    who: Signed,
    Path(id): Path<String>,
    Json(form): Json<Rename>,
) -> Reply<Json<Change>> {
    let library = inside.libraries.for_writing(&id, &who.member)?;
    Ok(Json(library.rename(&form.from, &form.to, form.hash, who.who()).await?))
}

async fn history(
    State(inside): State<Inside>,
    who: Signed,
    Path((id, doc)): Path<(String, DocId)>,
) -> Reply<Json<Vec<Revision>>> {
    Ok(Json(inside.libraries.for_reading(&id, &who.member)?.history(doc).await?))
}

async fn revision(
    State(inside): State<Inside>,
    who: Signed,
    Path((id, rev)): Path<(String, i64)>,
) -> Reply<Response<Body>> {
    let (path, bytes) = inside.libraries.for_reading(&id, &who.member)?.revision(rev).await?;
    Ok(content(&path, bytes))
}

enum Tag {
    Any,
    Hash(ContentHash),
}

fn read_tag(headers: &HeaderMap, name: header::HeaderName) -> Reply<Option<Tag>> {
    let Some(value) = headers.get(&name) else {
        return Ok(None);
    };
    let text = value.to_str().map_err(|_| Error::invalid("版本标记看不懂"))?;
    if text == "*" {
        return Ok(Some(Tag::Any));
    }
    let hash = text.strip_prefix('"').and_then(|t| t.strip_suffix('"')).and_then(|t| t.parse().ok());
    // 不认识的标记当作对不上，而不是当成没带。
    Ok(Some(Tag::Hash(hash.ok_or_else(|| Error::new(Code::Conflict, "版本标记对不上"))?)))
}

fn tag(hash: ContentHash) -> String {
    format!("\"{hash}\"")
}

fn describe(headers: &mut HeaderMap, change: &Change, hash: ContentHash) {
    let mut put = |name: &'static str, value: String| {
        if let Ok(value) = HeaderValue::from_str(&value) {
            headers.insert(name, value);
        }
    };
    put("etag", tag(hash));
    put("x-markio-doc", change.doc.to_string());
    if let Some(at) = change.modified_ms {
        put("x-markio-modified", at.to_string());
    }
}

/// 文件内容。类型只认几种图片，其余一律当成不会被执行的数据。
fn content(path: &RelPath, bytes: Bytes) -> Response<Body> {
    let kind = match path.extension().as_deref() {
        Some("md" | "markdown" | "txt") => "text/plain; charset=utf-8",
        Some("png") => "image/png",
        Some("jpg" | "jpeg") => "image/jpeg",
        Some("gif") => "image/gif",
        Some("webp") => "image/webp",
        Some("svg") => "image/svg+xml",
        _ => "application/octet-stream",
    };
    ([(header::CONTENT_TYPE, kind)], bytes).into_response()
}
