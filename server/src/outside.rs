//! 外面这一半：所有人能连到的。
//!
//! 单独的进程、单独的数据库，可以放在另一台机器上。手里只有发布出去的网页和访客的
//! 会话；没有内部文档，没有成员，也不知道里面在哪。就算整台机器丢了，丢的也只是
//! 这些。

mod relay;
mod store;
mod visitor;

use std::path::Path;
use std::sync::{Arc, PoisonError, RwLock};
use std::time::Duration;

use axum::Router;
use axum::extract::DefaultBodyLimit;
use base64::Engine as _;
use base64::engine::general_purpose::URL_SAFE_NO_PAD;
use markio_base::{Clock, Error, Result, SystemClock};
use rand::RngExt;
use tokio::sync::{broadcast, watch};

use crate::http::{Failure, harden};
use crate::limits::Limits;
use crate::shelf::Shelf;
use store::Store;

/// 会话在外面留这么久。里面有自己的一份，不靠这里保存。
const KEEP_TALKS_MS: i64 = 30 * 24 * 60 * 60 * 1000;
/// 里面这么久没来取过，就算不在线。
const ONLINE_MS: i64 = 2 * 60 * 1000;

#[derive(Clone)]
pub struct Outside {
    store: Store,
    shelf: Arc<RwLock<Arc<Shelf>>>,
    limits: Arc<Limits>,
    clock: Arc<dyn Clock>,
    trust_proxy: bool,
    /// 有新的事要告诉里面。
    pending: watch::Sender<i64>,
    /// 哪一段会话有了新回复。
    replied: broadcast::Sender<String>,
    /// 里面上一次来是什么时候。
    seen: Arc<std::sync::atomic::AtomicI64>,
}

impl Outside {
    pub async fn open(data: &Path, trust_proxy: bool) -> Result<Self> {
        Self::open_with_clock(data, trust_proxy, Arc::new(SystemClock)).await
    }

    pub async fn open_with_clock(data: &Path, trust_proxy: bool, clock: Arc<dyn Clock>) -> Result<Self> {
        std::fs::create_dir_all(data)?;
        let store = Store::open(&data.join("outside.db")).await?;
        let shelf = match store.site().await? {
            Some(site) => store.shelf(site).await?,
            None => Shelf::default(),
        };
        let last = store.last_event().await?;
        Ok(Self {
            store,
            shelf: Arc::new(RwLock::new(Arc::new(shelf))),
            limits: Arc::default(),
            clock,
            trust_proxy,
            pending: watch::channel(last).0,
            replied: broadcast::channel(256).0,
            seen: Arc::default(),
        })
    }

    /// 换一个新的连接码，旧的马上失效。里面拿着它才能连进来。
    pub async fn new_code(&self) -> Result<String> {
        let code = format!("ml_{}", secret());
        self.store.set_code(&code).await?;
        Ok(code)
    }

    /// 还没有连接码时给一个。
    pub async fn first_code(&self) -> Result<Option<String>> {
        if self.store.has_code().await? { Ok(None) } else { self.new_code().await.map(Some) }
    }

    pub async fn use_code(&self, code: &str) -> Result<()> {
        if code.trim().len() < 20 {
            return Err(Error::invalid("连接码太短"));
        }
        self.store.set_code(code.trim()).await
    }

    pub fn router(&self) -> Router {
        Router::new()
            .merge(relay::routes())
            .merge(visitor::routes().layer(DefaultBodyLimit::max(64 * 1024)))
            .fallback(async || Failure(Error::not_found("没有这个页面")))
            .layer(axum::middleware::from_fn(harden))
            .with_state(self.clone())
    }

    /// 到期的会话按时删掉。
    pub async fn keep_tidy(self) {
        loop {
            let before = self.clock.now_ms() - KEEP_TALKS_MS;
            if let Err(e) = self.store.forget_older(before).await {
                tracing::warn!("清理到期会话：{e}");
            }
            tokio::time::sleep(Duration::from_secs(3600)).await;
        }
    }

    fn shelf(&self) -> Arc<Shelf> {
        Arc::clone(&self.shelf.read().unwrap_or_else(PoisonError::into_inner))
    }

    fn is_online(&self) -> bool {
        self.clock.now_ms() - self.seen.load(std::sync::atomic::Ordering::Relaxed) < ONLINE_MS
    }
}

/// 猜不出来的一串，192 位。
fn secret() -> String {
    URL_SAFE_NO_PAD.encode(rand::rng().random::<[u8; 24]>())
}
