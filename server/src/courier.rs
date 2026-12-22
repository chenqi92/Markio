//! 信使：把公开的内容送到外面，把访客说的话取回来。
//!
//! 永远是里面主动连外面。外面那台机器换了、断了、慢了，信使自己重试；里面的人照常
//! 用，回复排着队，连上以后按顺序送出去。

use std::sync::{Arc, Mutex, PoisonError};
use std::time::Duration;

use markio_base::{Clock, Code, Error, Result};
use reqwest::{Client, Method, StatusCode};
use rusqlite::OptionalExtension;
use serde::de::DeserializeOwned;
use serde::{Deserialize, Serialize};
use tokio::sync::watch;
use url::Url;

use crate::articles::Articles;
use crate::db::{Db, sql, wipe_log};
use crate::desk::{Desk, Parcel, Sent};
use crate::link::{Delivered, Event, Pushed, Site};

/// 没有新的事时，一次最多等这么久。
const WAIT_SECONDS: u64 = 45;
/// 连不上时隔多久再试，越来越久，最多五分钟。
const SHORTEST: Duration = Duration::from_secs(1);
const LONGEST: Duration = Duration::from_secs(300);

/// 外面在哪、凭什么进去。
#[derive(Clone, PartialEq, Eq, Serialize, Deserialize)]
struct Way {
    address: Url,
    code: String,
}

/// 设置页里看得到的状况。
#[derive(Debug, Clone, Default, PartialEq, Eq, Serialize)]
pub struct Status {
    /// 没连过就是空的。
    pub address: Option<String>,
    /// 上一次连上是什么时候。
    pub seen_ms: Option<i64>,
    /// 现在为什么连不上。
    pub trouble: Option<String>,
    /// 公开的内容外面是不是已经和这里一样。
    pub up_to_date: bool,
}

#[derive(Clone)]
pub struct Courier {
    db: Db,
    desk: Desk,
    articles: Articles,
    clock: Arc<dyn Clock>,
    http: Client,
    way: watch::Sender<Option<Way>>,
    status: Arc<Mutex<Status>>,
    /// 推到第几版了。
    pushed: watch::Sender<Option<u64>>,
}

#[derive(Deserialize)]
struct News {
    epoch: String,
    events: Vec<Event>,
}

impl Courier {
    pub async fn load(db: Db, desk: Desk, articles: Articles, clock: Arc<dyn Clock>) -> Result<Self> {
        let saved: Option<String> = db
            .call(|c| {
                c.query_row("SELECT value FROM meta WHERE key = 'outside'", [], |r| r.get(0)).optional().map_err(sql)
            })
            .await?;
        let way = saved.map(|s| serde_json::from_str::<Way>(&s).map_err(|_| Error::corrupt("外面的地址读不出来")));
        let way = way.transpose()?;
        let http = Client::builder()
            .connect_timeout(Duration::from_secs(10))
            .read_timeout(Duration::from_secs(WAIT_SECONDS + 15))
            // 跟着跳转走会把连接码交给别的地址。
            .redirect(reqwest::redirect::Policy::none())
            .build()
            .map_err(|e| Error::internal(e.to_string()))?;
        let status = Status { address: way.as_ref().map(|w| w.address.to_string()), ..Status::default() };
        let (way, status) = (watch::channel(way).0, Arc::new(Mutex::new(status)));
        Ok(Self { db, desk, articles, clock, http, way, status, pushed: watch::channel(None).0 })
    }

    pub fn status(&self) -> Status {
        let mut status = self.status.lock().unwrap_or_else(PoisonError::into_inner).clone();
        status.up_to_date = *self.pushed.borrow() == Some(*self.articles.watch().borrow());
        status
    }

    /// 换一个外面。先连一次，连不上就不换。
    pub async fn connect(&self, address: &str, code: &str) -> Result<()> {
        let mut address = Url::parse(address.trim()).map_err(|_| Error::invalid("地址写得不对"))?;
        if !matches!(address.scheme(), "http" | "https") || address.host_str().is_none() {
            return Err(Error::invalid("地址要以 http:// 或 https:// 开头"));
        }
        address.set_query(None);
        address.set_fragment(None);
        if !address.path().ends_with('/') {
            address.set_path(&format!("{}/", address.path()));
        }
        let way = Way { address, code: code.trim().to_owned() };
        self.call::<Site>(&way, Method::GET, "link/site", None).await?;
        self.set_way(Some(way)).await
    }

    /// 不再对外。先把外面那台机器上的内容清空，再忘掉它在哪。`force` 是那台机器已经
    /// 没了，不用等它。
    pub async fn disconnect(&self, force: bool) -> Result<()> {
        let Some(way) = self.way.borrow().clone() else { return Ok(()) };
        if !force {
            let empty = serde_json::to_value(Site::default()).map_err(|e| Error::internal(e.to_string()))?;
            self.call::<Pushed>(&way, Method::PUT, "link/site", Some(empty)).await?;
        }
        self.set_way(None).await
    }

    async fn set_way(&self, way: Option<Way>) -> Result<()> {
        let saved = way.as_ref().map(serde_json::to_string).transpose().map_err(|e| Error::internal(e.to_string()))?;
        self.db
            .call(move |c| {
                match saved {
                    Some(saved) => c.execute("INSERT OR REPLACE INTO meta(key, value) VALUES ('outside', ?1)", [saved]),
                    None => c.execute("DELETE FROM meta WHERE key = 'outside'", []),
                }
                .map_err(sql)?;
                wipe_log(c)
            })
            .await?;
        *self.status.lock().unwrap_or_else(PoisonError::into_inner) =
            Status { address: way.as_ref().map(|w| w.address.to_string()), ..Status::default() };
        self.pushed.send_replace(None);
        self.way.send_replace(way);
        Ok(())
    }

    /// 等外面换成和这里一样，最多等这么久。返回换成了没有。
    pub async fn settled(&self, longest: Duration) -> bool {
        if self.way.borrow().is_none() {
            return false;
        }
        let mut pushed = self.pushed.subscribe();
        let wanted = *self.articles.watch().borrow();
        let done = pushed.wait_for(|p| p.is_some_and(|p| p >= wanted));
        tokio::time::timeout(longest, done).await.is_ok_and(|r| r.is_ok())
    }

    /// 一直跑到服务端停下。
    pub async fn run(self) {
        tokio::join!(self.keep_pushing(), self.keep_sending(), self.keep_fetching());
    }

    async fn keep_pushing(&self) {
        let (mut changed, mut way) = (self.articles.watch(), self.way.subscribe());
        // 外面的数据库换过的话，取事件的那一边会发现，把“推到第几版”清掉。
        let mut pushed = self.pushed.subscribe();
        let mut pause = SHORTEST;
        loop {
            let to = way.borrow_and_update().clone();
            let wanted = *changed.borrow_and_update();
            let behind = *pushed.borrow_and_update() != Some(wanted);
            if let Some(to) = to.filter(|_| behind) {
                match self.push(&to).await {
                    Ok(()) => {
                        self.pushed.send_replace(Some(wanted));
                        self.well();
                        pause = SHORTEST;
                    }
                    Err(e) => {
                        self.trouble(&e);
                        tokio::select! {
                            () = tokio::time::sleep(pause) => {}
                            _ = way.changed() => {}
                        }
                        pause = (pause * 2).min(LONGEST);
                    }
                }
                continue;
            }
            tokio::select! {
                _ = changed.changed() => {}
                _ = way.changed() => {}
                _ = pushed.changed() => {}
            }
        }
    }

    /// 先问缺什么，缺什么传什么，最后一次换上。
    async fn push(&self, to: &Way) -> Result<()> {
        let site = self.articles.shelf().site.clone();
        let body = serde_json::to_value(&site).map_err(|e| Error::internal(e.to_string()))?;
        // 先缺正文，正文到了才知道缺哪些图片。
        for _ in 0..4 {
            let Pushed { missing } = self.call(to, Method::PUT, "link/site", Some(body.clone())).await?;
            if missing.is_empty() {
                return Ok(());
            }
            for hash in missing {
                // 推到一半又撤下了一篇，这里就没有了。从头再来。
                let blob = self.articles.blob(hash).await?.ok_or_else(|| Error::offline("内容刚刚又变了"))?;
                let at = to.address.join(&format!("link/blobs/{hash}")).map_err(|e| Error::internal(e.to_string()))?;
                let request = self.http.put(at).bearer_auth(&to.code).body(blob);
                answer::<()>(request.send().await.map_err(offline)?).await?;
            }
        }
        Err(Error::offline("外面一直说缺内容"))
    }

    async fn keep_sending(&self) {
        let mut way = self.way.subscribe();
        let mut pause = SHORTEST;
        loop {
            // 先登记再看，中间来的不会错过。
            let ready = self.desk.ready.notified();
            let to = way.borrow_and_update().clone();
            let sent = match to {
                Some(to) => self.send_one(&to).await,
                None => Ok(false),
            };
            match sent {
                Ok(true) => pause = SHORTEST,
                Ok(false) => {
                    tokio::select! {
                        () = ready => {}
                        _ = way.changed() => {}
                    }
                }
                Err(e) => {
                    self.trouble(&e);
                    tokio::select! {
                        () = tokio::time::sleep(pause) => {}
                        _ = way.changed() => {}
                    }
                    pause = (pause * 2).min(LONGEST);
                }
            }
        }
    }

    /// 送一件，返回还有没有可能有下一件。
    async fn send_one(&self, to: &Way) -> Result<bool> {
        let Some((seq, parcel)) = self.desk.next_parcel().await? else { return Ok(false) };
        let json = |v| serde_json::to_value(v).map_err(|e| Error::internal(e.to_string()));
        let outcome = match &parcel {
            Parcel::Reply(reply) => {
                self.call::<Delivered>(to, Method::POST, "link/replies", Some(json(reply)?)).await.map(|d| match d {
                    Delivered::Done => Sent::Done,
                    Delivered::Gone => Sent::Gone,
                })
            }
            Parcel::Close { talk, closed } => {
                let (path, body) = (format!("link/talks/{talk}/close"), serde_json::json!({ "closed": closed }));
                self.call::<()>(to, Method::POST, &path, Some(body)).await.map(|()| Sent::Done)
            }
        };
        let sent = match outcome {
            Ok(sent) => sent,
            // 对方看懂了但是不收，再发多少遍也一样，不能让它堵住后面的。
            Err(e) if matches!(e.code(), Code::Invalid | Code::TooLarge | Code::NotFound) => {
                tracing::error!("有一条回复外面不收：{e}");
                Sent::Refused
            }
            Err(e) => return Err(e),
        };
        self.desk.delivered(seq, parcel, sent).await?;
        self.well();
        Ok(true)
    }

    async fn keep_fetching(&self) {
        let mut way = self.way.subscribe();
        let mut pause = SHORTEST;
        loop {
            let Some(to) = way.borrow_and_update().clone() else {
                if way.changed().await.is_err() {
                    return;
                }
                continue;
            };
            let fetched = tokio::select! {
                fetched = self.fetch(&to) => fetched,
                _ = way.changed() => continue,
            };
            match fetched {
                Ok(()) => {
                    self.well();
                    pause = SHORTEST;
                }
                Err(e) => {
                    self.trouble(&e);
                    tokio::select! {
                        () = tokio::time::sleep(pause) => {}
                        _ = way.changed() => {}
                    }
                    pause = (pause * 2).min(LONGEST);
                }
            }
        }
    }

    async fn fetch(&self, to: &Way) -> Result<()> {
        let (epoch, after) = self.desk.cursor().await?;
        let path = format!("link/events?epoch={epoch}&after={after}&wait={WAIT_SECONDS}");
        let news: News = self.call(to, Method::GET, &path, None).await?;
        if !epoch.is_empty() && epoch != news.epoch {
            // 外面是一个新的数据库，公开的内容也要重新推。
            self.pushed.send_replace(None);
        }
        if epoch != news.epoch || !news.events.is_empty() {
            self.desk.absorb(news.epoch, news.events).await?;
        }
        Ok(())
    }

    async fn call<T: DeserializeOwned>(
        &self,
        to: &Way,
        method: Method,
        path: &str,
        body: Option<serde_json::Value>,
    ) -> Result<T> {
        let at = to.address.join(path).map_err(|_| Error::invalid("地址写得不对"))?;
        let mut request = self.http.request(method, at).bearer_auth(&to.code);
        if let Some(body) = body {
            request = request.json(&body);
        }
        answer(request.send().await.map_err(offline)?).await
    }

    fn well(&self) {
        let mut status = self.status.lock().unwrap_or_else(PoisonError::into_inner);
        status.seen_ms = Some(self.clock.now_ms());
        status.trouble = None;
    }

    fn trouble(&self, e: &Error) {
        let mut status = self.status.lock().unwrap_or_else(PoisonError::into_inner);
        if status.trouble.as_deref() != Some(e.message()) {
            tracing::warn!("外面那一半：{e}");
            status.trouble = Some(e.message().to_owned());
        }
    }
}

fn offline(e: reqwest::Error) -> Error {
    // 地址里没有连接码，但还是只说原因。
    Error::offline(if e.is_timeout() { "等了太久没有回应" } else { "连不上外面那一半" })
}

#[derive(Deserialize)]
struct Refusal {
    error: Reason,
}

#[derive(Deserialize)]
struct Reason {
    message: String,
}

async fn answer<T: DeserializeOwned>(reply: reqwest::Response) -> Result<T> {
    let status = reply.status();
    let body = reply.bytes().await.map_err(offline)?;
    if status.is_success() {
        return serde_json::from_slice(&body).map_err(|_| Error::offline("那个地址不是 Markio 对外的服务"));
    }
    let said = serde_json::from_slice::<Refusal>(&body).map(|r| r.error.message);
    let message = said.unwrap_or_else(|_| format!("外面回了 {status}"));
    let code = match status {
        StatusCode::UNAUTHORIZED | StatusCode::FORBIDDEN => Code::Unauthorized,
        StatusCode::BAD_REQUEST | StatusCode::UNPROCESSABLE_ENTITY => Code::Invalid,
        StatusCode::PAYLOAD_TOO_LARGE => Code::TooLarge,
        StatusCode::NOT_FOUND => Code::NotFound,
        _ => Code::Offline,
    };
    Err(Error::new(code, message))
}
