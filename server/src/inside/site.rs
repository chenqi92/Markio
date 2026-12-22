//! 对外的帮助中心：叫什么、什么样子、放在哪。

use std::time::Duration;

use axum::Router;
use axum::extract::{Query, State};
use axum::http::StatusCode;
use axum::response::Json;
use axum::routing::{get, put};
use markio_base::Error;
use serde::{Deserialize, Serialize};

use super::account::admin;
use super::talks::staff;
use super::{Inside, Signed};
use crate::articles::Settings;
use crate::courier::Status;
use crate::http::Reply;

pub fn routes() -> Router<Inside> {
    Router::new().route("/api/site", get(site).put(change)).route("/api/site/outside", put(connect).delete(disconnect))
}

#[derive(Serialize)]
struct SiteView {
    #[serde(flatten)]
    settings: Settings,
    outside: Status,
    /// 还有几条没送出去。
    queued: i64,
}

async fn site(State(inside): State<Inside>, who: Signed) -> Reply<Json<SiteView>> {
    staff(&who)?;
    let settings = inside.articles.settings().await?;
    Ok(Json(SiteView { settings, outside: inside.courier.status(), queued: inside.desk.queued().await? }))
}

async fn change(State(inside): State<Inside>, who: Signed, Json(form): Json<Settings>) -> Reply<StatusCode> {
    admin(&who)?;
    inside.articles.set_settings(form).await?;
    Ok(StatusCode::NO_CONTENT)
}

#[derive(Deserialize)]
struct Way {
    address: String,
    code: String,
}

async fn connect(State(inside): State<Inside>, who: Signed, Json(form): Json<Way>) -> Reply<Json<Status>> {
    admin(&who)?;
    inside.courier.connect(&form.address, &form.code).await?;
    inside.courier.settled(Duration::from_secs(10)).await;
    Ok(Json(inside.courier.status()))
}

#[derive(Deserialize)]
struct Leaving {
    /// 那台机器已经没了，不用等它清空。
    #[serde(default)]
    force: bool,
}

async fn disconnect(State(inside): State<Inside>, who: Signed, Query(q): Query<Leaving>) -> Reply<StatusCode> {
    admin(&who)?;
    match inside.courier.disconnect(q.force).await {
        Ok(()) => Ok(StatusCode::NO_CONTENT),
        Err(e) => Err(Error::new(e.code(), format!("{}。那边公开的内容还在", e.message())))?,
    }
}
