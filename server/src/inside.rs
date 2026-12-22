//! 里面这一半：成员用的接口。手里有全部文档，不对访客开放。

mod account;
mod articles;
mod events;
mod files;
mod site;
mod talks;

use std::net::SocketAddr;
use std::sync::Arc;

use axum::Router;
use axum::extract::{ConnectInfo, DefaultBodyLimit, FromRequestParts};
use axum::http::header;
use axum::http::request::Parts;
use markio_base::{Clock, Code, Error, Result, SystemClock};

use crate::articles::Articles;
use crate::config::Config;
use crate::courier::Courier;
use crate::db::Db;
use crate::desk::Desk;
use crate::http::{Failure, caller, harden};
use crate::libraries::Libraries;
use crate::members::{Member, Members};
use crate::publish::Publisher;
use crate::{desk, library, members, publish};

#[derive(Clone)]
pub struct Inside {
    pub members: Members,
    pub libraries: Libraries,
    pub desk: Desk,
    pub articles: Articles,
    pub publisher: Publisher,
    pub courier: Courier,
    /// 这台服务端的编号，客户端用它认出“还是不是原来那台”。
    pub id: Arc<str>,
    config: Arc<Config>,
}

impl Inside {
    pub async fn open(config: Config) -> Result<Self> {
        Self::open_with_clock(config, Arc::new(SystemClock)).await
    }

    pub async fn open_with_clock(config: Config, clock: Arc<dyn Clock>) -> Result<Self> {
        std::fs::create_dir_all(&config.data)?;
        let db = Db::open(&config.data.join("markio.db"), &STEPS)?;
        let id = db.call(server_id).await?;
        let members = Members::new(db.clone(), Arc::clone(&clock));
        let desk = Desk::new(db.clone(), Arc::clone(&clock));
        let articles = Articles::load(db.clone()).await?;
        let courier = Courier::load(db.clone(), desk.clone(), articles.clone(), Arc::clone(&clock)).await?;
        let (data, most) = (config.data.clone(), config.max_file);
        let libraries = Libraries::load(db.clone(), Arc::clone(&clock), data, most).await?;
        let publisher = Publisher::new(db, libraries.clone(), articles.clone(), clock);
        let (id, config) = (id.into(), Arc::new(config));
        Ok(Self { members, libraries, desk, articles, publisher, courier, id, config })
    }

    pub fn router(&self) -> Router {
        let most = usize::try_from(self.config.max_file).unwrap_or(usize::MAX);
        Router::new()
            .merge(account::routes())
            .merge(files::routes())
            .merge(events::routes())
            .merge(talks::routes())
            .merge(site::routes())
            .merge(articles::routes())
            .fallback(async || Failure(Error::not_found("没有这个接口")))
            .layer(DefaultBodyLimit::max(most))
            .layer(axum::middleware::from_fn(harden))
            .with_state(self.clone())
    }
}

const STEPS: [&str; 6] =
    [META, members::SCHEMA, library::SCHEMA, desk::SCHEMA, crate::articles::SCHEMA, publish::SCHEMA];

const META: &str = "CREATE TABLE meta(key TEXT PRIMARY KEY, value TEXT NOT NULL) WITHOUT ROWID;";

fn server_id(c: &mut rusqlite::Connection) -> Result<String> {
    c.query_row(
        "INSERT INTO meta(key, value) VALUES ('server', ?1) ON CONFLICT(key) DO UPDATE SET value = value RETURNING value",
        [ulid::Ulid::generate().to_string()],
        |r| r.get(0),
    )
    .map_err(crate::db::sql)
}

/// 已经登录的人。处理函数的参数里写上它，没登录的请求就进不来。
pub(crate) struct Signed {
    pub member: Member,
    pub session: i64,
}

impl FromRequestParts<Inside> for Signed {
    type Rejection = Failure;

    async fn from_request_parts(parts: &mut Parts, inside: &Inside) -> Result<Self, Failure> {
        let token = parts
            .headers
            .get(header::AUTHORIZATION)
            .and_then(|v| v.to_str().ok())
            .and_then(|v| v.strip_prefix("Bearer "));
        let token = token.ok_or_else(|| Error::new(Code::Unauthorized, "没有登录"))?;
        let (member, session) = inside.members.who(token).await?;
        Ok(Self { member, session })
    }
}

/// 请求从哪里来，用来限制猜密码。
pub(crate) struct From(pub std::net::IpAddr);

impl FromRequestParts<Inside> for From {
    type Rejection = std::convert::Infallible;

    async fn from_request_parts(parts: &mut Parts, inside: &Inside) -> Result<Self, Self::Rejection> {
        let peer = parts.extensions.get::<ConnectInfo<SocketAddr>>();
        Ok(Self(caller(&parts.headers, peer, inside.config.trust_proxy)))
    }
}
