//! 只给里面用的接口。拿着连接码才进得来。

use std::sync::Arc;
use std::sync::PoisonError;
use std::time::Duration;

use axum::Router;
use axum::extract::{DefaultBodyLimit, FromRequestParts, Path, Query, State};
use axum::http::header;
use axum::http::request::Parts;
use axum::response::Json;
use axum::routing::{get, post, put};
use bytes::Bytes;
use markio_base::{Code, ContentHash, Error};
use serde::{Deserialize, Serialize};

use super::Outside;
use crate::http::{Failure, Reply as Answer};
use crate::link::{Delivered, Event, Pushed, Reply, Site};

const LARGEST_FILE: usize = 50 * 1024 * 1024;
const PAGE: usize = 500;
const LONGEST_WAIT: Duration = Duration::from_secs(50);

pub fn routes() -> Router<Outside> {
    Router::new()
        .route("/link/blobs/{hash}", put(keep).layer(DefaultBodyLimit::max(LARGEST_FILE)))
        .route("/link/site", get(site).put(replace).layer(DefaultBodyLimit::max(16 * 1024 * 1024)))
        .route("/link/events", get(events))
        .route("/link/replies", post(deliver))
        .route("/link/talks/{id}/close", post(close))
}

/// 证明是里面来的。
struct Inside;

impl FromRequestParts<Outside> for Inside {
    type Rejection = Failure;

    async fn from_request_parts(parts: &mut Parts, outside: &Outside) -> Result<Self, Failure> {
        let given = parts.headers.get(header::AUTHORIZATION).and_then(|v| v.to_str().ok());
        let code = given.and_then(|v| v.strip_prefix("Bearer ")).unwrap_or_default();
        if !outside.store.is_code(code).await? {
            return Err(Error::new(Code::Unauthorized, "连接码不对").into());
        }
        outside.seen.store(outside.clock.now_ms(), std::sync::atomic::Ordering::Relaxed);
        Ok(Self)
    }
}

async fn keep(
    State(outside): State<Outside>,
    _: Inside,
    Path(hash): Path<ContentHash>,
    body: Bytes,
) -> Answer<Json<()>> {
    if ContentHash::of(&body) != hash {
        return Err(Error::invalid("内容和它的编号对不上").into());
    }
    outside.store.keep(hash, body).await?;
    Ok(Json(()))
}

async fn site(State(outside): State<Outside>, _: Inside) -> Json<Site> {
    Json(outside.shelf().site.clone())
}

/// 先看缺哪些内容，缺就列出来、什么都不换；齐了再一次换上。
async fn replace(State(outside): State<Outside>, _: Inside, Json(site): Json<Site>) -> Answer<Json<Pushed>> {
    check(&site)?;
    let mut missing = outside.store.missing(site.articles.iter().map(|c| c.page).collect()).await?;
    if missing.is_empty() {
        let mut files = vec![];
        for card in &site.articles {
            files.extend(outside.store.page(card.page).await?.files.iter().map(|f| f.hash));
        }
        missing = outside.store.missing(files).await?;
    }
    missing.sort_unstable();
    missing.dedup();
    if missing.is_empty() {
        let shelf = outside.store.shelf(site.clone()).await?;
        outside.store.replace_site(&site, shelf.used()).await?;
        *outside.shelf.write().unwrap_or_else(PoisonError::into_inner) = Arc::new(shelf);
    }
    Ok(Json(Pushed { missing }))
}

fn check(site: &Site) -> Result<(), Error> {
    let mut seen = std::collections::HashSet::new();
    for card in &site.articles {
        if !is_slug(&card.slug) {
            return Err(Error::invalid(format!("网址不能用：{}", card.slug)));
        }
        if !seen.insert((&card.slug, &card.locale)) {
            return Err(Error::invalid(format!("两篇文章用了同一个网址：{}", card.slug)));
        }
    }
    Ok(())
}

/// 小写字母、数字、连字符和汉字。
pub(crate) fn is_slug(text: &str) -> bool {
    let good =
        |c: char| c.is_ascii_lowercase() || c.is_ascii_digit() || c == '-' || (!c.is_ascii() && c.is_alphanumeric());
    !text.is_empty()
        && text.chars().count() <= 100
        && text.chars().all(good)
        && !text.starts_with('-')
        && !text.ends_with('-')
}

#[derive(Deserialize)]
struct After {
    #[serde(default)]
    epoch: String,
    #[serde(default)]
    after: i64,
    #[serde(default)]
    wait: u64,
}

#[derive(Serialize)]
struct News {
    epoch: String,
    events: Vec<Event>,
}

async fn events(State(outside): State<Outside>, _: Inside, Query(q): Query<After>) -> Answer<Json<News>> {
    let epoch = outside.store.epoch().await?;
    // 外面的数据库换过，对方手里的编号就不作数了，从头给。
    let after = if q.epoch == epoch { q.after } else { 0 };
    let mut pending = outside.pending.subscribe();
    let waiting = Duration::from_secs(q.wait).min(LONGEST_WAIT);
    let _ = tokio::time::timeout(waiting, pending.wait_for(|last| *last > after)).await;
    Ok(Json(News { epoch, events: outside.store.events(after, PAGE).await? }))
}

async fn deliver(State(outside): State<Outside>, _: Inside, Json(reply): Json<Reply>) -> Answer<Json<Delivered>> {
    let talk = reply.talk.clone();
    let there = outside.store.deliver(reply, outside.clock.now_ms()).await?;
    let _ = outside.replied.send(talk);
    Ok(Json(if there { Delivered::Done } else { Delivered::Gone }))
}

#[derive(Deserialize)]
struct Close {
    closed: bool,
}

async fn close(
    State(outside): State<Outside>,
    _: Inside,
    Path(id): Path<String>,
    Json(form): Json<Close>,
) -> Answer<Json<()>> {
    outside.store.close(&id, form.closed).await?;
    let _ = outside.replied.send(id);
    Ok(Json(()))
}
