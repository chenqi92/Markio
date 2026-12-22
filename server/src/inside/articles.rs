//! 把库里的文档公开到帮助中心：有哪些等着点头，公开以后是什么样，点头，撤下。

use std::collections::HashSet;
use std::time::Duration;

use axum::Router;
use axum::extract::{Path, State};
use axum::response::Json;
use axum::routing::{get, post};
use markio_base::{Code, DocId, Error, Result};
use serde::Serialize;

use super::talks::staff;
use super::{Inside, Signed};
use crate::courier::Status;
use crate::http::Reply;
use crate::publish::{Entry, Nod, Preview};

/// 点完以后等外面换成新的，最多这么久。没跟上就照实说，信使会接着推。
const PATIENCE: Duration = Duration::from_secs(10);

pub fn routes() -> Router<Inside> {
    Router::new()
        .route("/api/articles", get(articles))
        .route("/api/articles/{library}/{doc}/preview", get(preview))
        .route("/api/articles/{library}/{doc}/publish", post(publish))
        .route("/api/articles/{library}/{doc}/withdraw", post(withdraw))
}

/// 想公开的和公开着的。盘没接上的库也列，文章还公开着。
async fn articles(State(inside): State<Inside>, who: Signed) -> Reply<Json<Vec<Entry>>> {
    staff(&who)?;
    let libraries: HashSet<String> = inside.libraries.list(&who.member).into_iter().map(|card| card.id).collect();
    Ok(Json(inside.publisher.list(&libraries).await?))
}

async fn preview(
    State(inside): State<Inside>,
    who: Signed,
    Path((library, doc)): Path<(String, DocId)>,
) -> Reply<Json<Preview>> {
    staff(&who)?;
    let library = inside.libraries.for_reading(&library, &who.member)?;
    Ok(Json(inside.publisher.preview(&library, doc).await?))
}

#[derive(Serialize)]
struct Published {
    slug: String,
    locale: String,
    address: String,
    updated_ms: i64,
    /// 外面跟上了没有。`up_to_date` 为假时看 `trouble`。
    outside: Status,
    /// 因为这一篇关掉的缺口，和问过这些、会话还在的有几位。
    gaps: Vec<String>,
    waiting: usize,
}

async fn publish(
    State(inside): State<Inside>,
    who: Signed,
    Path((library, doc)): Path<(String, DocId)>,
    Json(nod): Json<Nod>,
) -> Reply<Json<Published>> {
    staff(&who)?;
    let place = inside.libraries.for_writing(&library, &who.member)?;
    let me = inside.clone();
    let (card, gaps, waiting) = to_the_end(async move {
        let card = me.publisher.publish(&place, doc, nod, who.member.id).await?;
        let gaps = me.desk.close_gaps_for(&library, doc).await?;
        let mut waiting = HashSet::new();
        for gap in &gaps {
            waiting.extend(me.desk.askers(gap).await?);
        }
        Ok((card, gaps, waiting.len()))
    })
    .await?;
    let (address, updated_ms) = (format!("/a/{}", card.slug), card.updated_ms);
    let outside = settled(&inside).await;
    Ok(Json(Published { slug: card.slug, locale: card.locale, address, updated_ms, outside, gaps, waiting }))
}

#[derive(Serialize)]
struct Withdrawn {
    /// 原来是不是公开着。
    withdrawn: bool,
    outside: Status,
}

/// 盘没接上也能撤，所以不去打开那个库。
async fn withdraw(
    State(inside): State<Inside>,
    who: Signed,
    Path((library, doc)): Path<(String, DocId)>,
) -> Reply<Json<Withdrawn>> {
    staff(&who)?;
    let place = inside.libraries.list(&who.member).into_iter().find(|card| card.id == library);
    let place = place.ok_or_else(|| Error::not_found("没有这个库"))?;
    if !place.can_write {
        return Err(Error::new(Code::Forbidden, "你在这个库里只能看").into());
    }
    let me = inside.clone();
    let withdrawn = to_the_end(async move { me.publisher.withdraw(&library, doc).await }).await?;
    Ok(Json(Withdrawn { withdrawn, outside: settled(&inside).await }))
}

/// 点了就算数：请求半路断开，正在做的事也不能停在一半，所以另起一个任务。
async fn to_the_end<T: Send + 'static>(work: impl Future<Output = Result<T>> + Send + 'static) -> Result<T> {
    tokio::spawn(work).await.map_err(|e| Error::internal(format!("后台任务中断：{e}")))?
}

async fn settled(inside: &Inside) -> Status {
    let done = inside.courier.settled(PATIENCE).await;
    let mut status = inside.courier.status();
    // 问的是自己这一次。跟上以后别人又改了什么，不算没跟上。
    status.up_to_date |= done;
    status
}

#[cfg(test)]
mod tests {
    use super::*;

    #[tokio::test]
    async fn 请求断开了也会做完() {
        let (tell, told) = tokio::sync::oneshot::channel();
        let work = to_the_end(async move {
            tokio::time::sleep(Duration::from_millis(50)).await;
            tell.send(()).map_err(|()| Error::internal("没有人听"))
        });
        assert!(tokio::time::timeout(Duration::from_millis(5), work).await.is_err(), "还没做完就断开了");
        told.await.unwrap();
    }
}
