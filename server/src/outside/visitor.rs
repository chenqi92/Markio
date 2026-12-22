//! 访客用的接口：看文章、搜、问人。不登录，不用 Cookie。

use std::convert::Infallible;
use std::net::{IpAddr, SocketAddr};
use std::time::Duration;

use axum::Router;
use axum::body::Body;
use axum::extract::{ConnectInfo, FromRequestParts, Path, Query, State};
use axum::http::request::Parts;
use axum::http::{HeaderValue, Response, StatusCode, header};
use axum::response::{IntoResponse, Json};
use axum::routing::{get, post};
use markio_base::{ContentHash, Error};
use markio_desk::{Match, redact};
use serde::{Deserialize, Serialize};
use tokio::sync::broadcast::error::RecvError;

use super::store::{Line, Opening};
use super::{Outside, secret};
use crate::http::{Reply, caller};
use crate::limits::Rate;
use crate::link::{Card, File, FileKind, What};
use crate::shelf::Hit;

const LONGEST_QUESTION: usize = 500;
const LONGEST_MESSAGE: usize = 4_000;
const HITS: usize = 4;
const LONGEST_WAIT: Duration = Duration::from_secs(50);

/// 正常人够用，刷不动。
const ASK: Rate = Rate { burst: 30, every_ms: 2_000 };
const TALK: Rate = Rate { burst: 5, every_ms: 10 * 60 * 1000 };
const SAY: Rate = Rate { burst: 20, every_ms: 5_000 };
/// 全站一小时最多这么多新会话，挡住换着地址刷的。
const TALKS: Rate = Rate { burst: 200, every_ms: 18_000 };
const MISSES: Rate = Rate { burst: 200, every_ms: 18_000 };

pub fn routes() -> Router<Outside> {
    Router::new()
        .route("/api/site", get(site))
        .route("/api/articles/{slug}", get(article))
        .route("/api/articles/{slug}/rate", post(rate))
        .route("/api/ask", post(ask))
        .route("/api/talks", post(open))
        .route("/api/talks/{id}", get(read).post(say).delete(forget))
        .route("/api/talks/{id}/solved", post(solved))
        .route("/files/{name}", get(file))
}

/// 请求从哪来。
struct From(IpAddr);

impl FromRequestParts<Outside> for From {
    type Rejection = Infallible;

    async fn from_request_parts(parts: &mut Parts, outside: &Outside) -> Result<Self, Infallible> {
        let peer = parts.extensions.get::<ConnectInfo<SocketAddr>>();
        Ok(Self(caller(&parts.headers, peer, outside.trust_proxy)))
    }
}

/// 开会话时给的钥匙，只有访客自己有。
struct Key(String);

impl<S: Send + Sync> FromRequestParts<S> for Key {
    type Rejection = Infallible;

    async fn from_request_parts(parts: &mut Parts, _: &S) -> Result<Self, Infallible> {
        let given = parts.headers.get(header::AUTHORIZATION).and_then(|v| v.to_str().ok());
        Ok(Self(given.and_then(|v| v.strip_prefix("Bearer ")).unwrap_or_default().to_owned()))
    }
}

#[derive(Serialize)]
struct SiteView {
    name: String,
    theme: String,
    locale: String,
    /// 现在有没有人能接。没有时界面请访客留个邮箱。
    online: bool,
    articles: Vec<Card>,
}

async fn site(State(outside): State<Outside>) -> Json<SiteView> {
    let site = outside.shelf().site.clone();
    let online = outside.is_online();
    Json(SiteView { name: site.name, theme: site.theme, locale: site.locale, online, articles: site.articles })
}

#[derive(Deserialize)]
struct Tongue {
    locale: Option<String>,
}

#[derive(Serialize)]
struct ArticleView {
    #[serde(flatten)]
    card: Card,
    html: String,
}

async fn article(
    State(outside): State<Outside>,
    Path(slug): Path<String>,
    Query(q): Query<Tongue>,
) -> Reply<Json<ArticleView>> {
    let shelf = outside.shelf();
    let card = shelf.article(&slug, q.locale.as_deref()).ok_or_else(|| Error::not_found("没有这篇文章"))?.clone();
    let html = outside.store.page(card.page).await?.html;
    Ok(Json(ArticleView { card, html }))
}

#[derive(Deserialize)]
struct Rating {
    #[serde(default)]
    locale: String,
    solved: bool,
}

async fn rate(
    State(outside): State<Outside>,
    From(ip): From,
    Path(slug): Path<String>,
    Json(form): Json<Rating>,
) -> Reply<StatusCode> {
    outside.limits.check("rate", ip, ASK, outside.clock.now_ms())?;
    let shelf = outside.shelf();
    let card = shelf.article(&slug, Some(&form.locale)).ok_or_else(|| Error::not_found("没有这篇文章"))?;
    let what = What::Rated { slug: card.slug.clone(), locale: card.locale.clone(), solved: form.solved };
    outside.tell(what).await?;
    Ok(StatusCode::NO_CONTENT)
}

#[derive(Deserialize)]
struct Question {
    question: String,
    #[serde(default)]
    locale: String,
}

#[derive(Serialize)]
struct Answer {
    #[serde(rename = "match")]
    how: Match,
    hits: Vec<Hit>,
}

/// 给出对得上的原文，不替人写答案。
async fn ask(State(outside): State<Outside>, From(ip): From, Json(form): Json<Question>) -> Reply<Json<Answer>> {
    let now = outside.clock.now_ms();
    outside.limits.check("ask", ip, ASK, now)?;
    let question = clean(&form.question, LONGEST_QUESTION, "问题")?;
    let shelf = outside.shelf();
    let locale = shelf.locale(&form.locale).to_owned();
    let (how, hits) = shelf.find(&question, &locale, HITS);
    // 一个字都对不上才算没写过。记的是遮掉隐私以后的问题。
    if how == Match::Nothing && outside.limits.check_all("miss", MISSES, now).is_ok() {
        outside.tell(What::Missed { question: redact(&question).0, locale }).await?;
    }
    Ok(Json(Answer { how, hits }))
}

#[derive(Deserialize)]
struct NewTalk {
    text: String,
    /// 访客那边给这句话起的编号，网络断了重发时用同一个。
    once: String,
    #[serde(default)]
    locale: String,
    /// 从哪一页、哪个版本的 App 来的，由界面带上，访客看得见。
    about: Option<String>,
    contact: Option<String>,
}

#[derive(Serialize)]
struct Opened {
    id: String,
    key: String,
}

async fn open(State(outside): State<Outside>, From(ip): From, Json(form): Json<NewTalk>) -> Reply<impl IntoResponse> {
    let now = outside.clock.now_ms();
    let text = clean(&form.text, LONGEST_MESSAGE, "内容")?;
    let once = once(&form.once)?;
    outside.limits.check("talk", ip, TALK, now)?;
    outside.limits.check_all("talk", TALKS, now)?;
    let locale = outside.shelf().locale(&form.locale).to_owned();
    let extra = |text: Option<String>| text.and_then(|t| clean(&t, 300, "").ok());
    let (id, key) = (ulid::Ulid::generate().to_string(), secret());
    let (about, contact) = (extra(form.about), extra(form.contact));
    let opening = Opening { id: id.clone(), key: key.clone(), locale, about, contact, text, once };
    let last = outside.store.open_talk(opening, now).await?;
    outside.wake(last);
    Ok((StatusCode::CREATED, Json(Opened { id, key })))
}

#[derive(Deserialize)]
struct NewLine {
    text: String,
    once: String,
}

#[derive(Serialize)]
struct Said {
    n: i64,
}

async fn say(
    State(outside): State<Outside>,
    From(ip): From,
    Path(id): Path<String>,
    Key(key): Key,
    Json(form): Json<NewLine>,
) -> Reply<Json<Said>> {
    outside.store.admit(&id, &key).await?;
    let now = outside.clock.now_ms();
    outside.limits.check("say", ip, SAY, now)?;
    let text = clean(&form.text, LONGEST_MESSAGE, "内容")?;
    let (n, last) = outside.store.say(&id, text, once(&form.once)?, now).await?;
    outside.wake(last);
    Ok(Json(Said { n }))
}

#[derive(Deserialize)]
struct Since {
    #[serde(default)]
    after: i64,
    #[serde(default)]
    wait: u64,
}

#[derive(Serialize)]
struct Lines {
    lines: Vec<Line>,
    closed: bool,
}

async fn read(
    State(outside): State<Outside>,
    Path(id): Path<String>,
    Key(key): Key,
    Query(q): Query<Since>,
) -> Reply<Json<Lines>> {
    outside.store.admit(&id, &key).await?;
    let mut replied = outside.replied.subscribe();
    let (mut lines, mut closed) = outside.store.lines(&id, q.after).await?;
    if lines.is_empty() && q.wait > 0 {
        let news = async {
            loop {
                match replied.recv().await {
                    Ok(talk) if talk != id => {}
                    // 落下太多条时也去看一眼，不会漏。
                    Ok(_) | Err(RecvError::Lagged(_)) => break,
                    Err(RecvError::Closed) => std::future::pending().await,
                }
            }
        };
        let _ = tokio::time::timeout(Duration::from_secs(q.wait).min(LONGEST_WAIT), news).await;
        (lines, closed) = outside.store.lines(&id, q.after).await?;
    }
    Ok(Json(Lines { lines, closed }))
}

async fn solved(State(outside): State<Outside>, Path(id): Path<String>, Key(key): Key) -> Reply<StatusCode> {
    outside.store.admit(&id, &key).await?;
    outside.store.close(&id, true).await?;
    outside.tell(What::Solved { talk: id }).await?;
    Ok(StatusCode::NO_CONTENT)
}

async fn forget(State(outside): State<Outside>, Path(id): Path<String>, Key(key): Key) -> Reply<StatusCode> {
    outside.store.admit(&id, &key).await?;
    let last = outside.store.forget(&id, outside.clock.now_ms()).await?;
    outside.wake(last);
    Ok(StatusCode::NO_CONTENT)
}

/// 只给正在用的附件。地址里就是内容哈希，内容永远不变，可以一直缓存。
async fn file(State(outside): State<Outside>, Path(name): Path<String>) -> Reply<Response<Body>> {
    let gone = || Error::not_found("没有这个文件");
    let (hash, extension) = name.split_once('.').ok_or_else(gone)?;
    let hash: ContentHash = hash.parse().map_err(|_| gone())?;
    let file = File { hash, kind: FileKind::of_extension(extension).ok_or_else(gone)? };
    if !outside.shelf().has_file(&file) {
        return Err(gone().into());
    }
    let body = outside.store.blob(hash).await?.ok_or_else(gone)?;
    let mut reply = Response::new(Body::from(body));
    let headers = reply.headers_mut();
    headers.insert(header::CONTENT_TYPE, HeaderValue::from_static(file.kind.mime()));
    // 撤下以后浏览器里也不该留太久。
    headers.insert(header::CACHE_CONTROL, HeaderValue::from_static("public, max-age=86400"));
    // 手写和图标的 SVG 自带一小段样式，别的一概不让执行。
    headers.insert(
        header::CONTENT_SECURITY_POLICY,
        HeaderValue::from_static("default-src 'none'; style-src 'unsafe-inline'; sandbox"),
    );
    Ok(reply)
}

impl Outside {
    async fn tell(&self, what: What) -> Result<(), Error> {
        let last = self.store.tell(what, self.clock.now_ms()).await?;
        self.wake(last);
        Ok(())
    }

    fn wake(&self, last: i64) {
        self.pending.send_if_modified(|known| std::mem::replace(known, last.max(*known)) < last);
    }
}

/// 去掉看不见的字符：它们能让坐席看到的和实际写的不一样。
fn clean(text: &str, longest: usize, what: &str) -> Result<String, Error> {
    let hidden = |c: char| {
        (c.is_control() && c != '\n' && c != '\t')
            || matches!(c, '\u{202a}'..='\u{202e}' | '\u{2066}'..='\u{2069}' | '\u{200b}' | '\u{feff}')
    };
    let text: String = text.chars().filter(|c| !hidden(*c)).collect();
    let text = text.trim();
    match text.chars().count() {
        0 => Err(Error::invalid(format!("{what}不能是空的"))),
        n if n > longest => Err(Error::invalid(format!("{what}最多 {longest} 个字"))),
        _ => Ok(text.to_owned()),
    }
}

fn once(text: &str) -> Result<String, Error> {
    let fine = (8..=64).contains(&text.len()) && text.bytes().all(|b| b.is_ascii_alphanumeric() || b == b'-');
    if fine { Ok(text.to_owned()) } else { Err(Error::invalid("缺少这句话的编号")) }
}
