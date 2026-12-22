//! 一直连着的一条：哪样东西变了就说一声。
//!
//! 只说是什么变了，内容由客户端自己去取，所以漏掉一条也只是晚一点。刚连上、落下太多、角色
//! 变了，都说一次“全部重新取一遍”。

use std::convert::Infallible;

use axum::Router;
use axum::extract::State;
use axum::response::IntoResponse;
use axum::response::sse::{Event, Sse};
use axum::routing::get;
use futures_util::{StreamExt, stream};
use markio_base::Result;
use tokio::sync::broadcast::error::RecvError;
use tokio::sync::{broadcast, watch};
use tokio::time::{Instant, sleep_until};

use super::talks::staff;
use super::{Inside, Signed};
use crate::desk::News;
use crate::http::Reply;

/// 没有编号可说的事件拿它当内容。内容是空的事件，标准的客户端会直接丢掉。
const NO_ID: &str = "*";

pub fn routes() -> Router<Inside> {
    Router::new().route("/api/events", get(events))
}

async fn events(State(inside): State<Inside>, who: Signed) -> Reply<impl IntoResponse> {
    let feed = Feed::open(inside, who).await?;
    // 上一条断开以后漏掉的，靠开头这一句补上。
    let first = stream::iter([everything()]);
    let rest = stream::unfold(feed, async |mut feed| Some((feed.next().await?, feed)));
    let all = first.chain(rest).map(Ok::<_, Infallible>);
    // nginx 一类的代理默认要攒够几千字节才往下传，这一行让它来一点传一点。
    Ok(([("x-accel-buffering", "no")], Sse::new(all)))
}

/// 连着的一台设备。
struct Feed {
    inside: Inside,
    who: Signed,
    logins: watch::Receiver<u64>,
    desk: broadcast::Receiver<News>,
    libraries: broadcast::Receiver<(String, i64)>,
    next_beat: Instant,
}

impl Feed {
    async fn open(inside: Inside, who: Signed) -> Result<Self> {
        let mut feed = Self {
            logins: inside.members.changes(),
            desk: inside.desk.news(),
            libraries: inside.libraries.news(),
            next_beat: Instant::now() + inside.config.heartbeat,
            inside,
            who,
        };
        // 验过登录以后、开始听之前也可能正好被注销，听上了再看一眼。
        feed.look_again().await?;
        Ok(feed)
    }

    /// 下一句要说的。登录没了就到此为止，连接跟着断开。
    async fn next(&mut self) -> Option<Event> {
        loop {
            let heard = tokio::select! {
                // 按写的先后看。登录没了要最先知道，已经攒着的也不再给。
                biased;
                _ = self.logins.changed() => {
                    if self.look_again().await.ok()? {
                        return Some(self.start_over());
                    }
                    continue;
                }
                () = sleep_until(self.next_beat) => {
                    self.next_beat = Instant::now() + self.inside.config.heartbeat;
                    // 在服务器上用命令换密码，是另一个进程改的数据库，只能这样隔一会儿看一眼。
                    let changed = self.look_again().await.ok()?;
                    return Some(if changed { self.start_over() } else { Event::default().comment("") });
                }
                news = self.desk.recv() => news.map(|news| self.about_desk(news)),
                news = self.libraries.recv() => news.map(|(library, _)| self.about_library(&library)),
            };
            match heard {
                Ok(Some(event)) => return Some(event),
                Ok(None) => {}
                Err(RecvError::Lagged(_)) => return Some(self.start_over()),
                Err(RecvError::Closed) => return None,
            }
        }
    }

    /// 登录还在不在、现在是什么角色。返回角色变了没有：变了，看得到的东西就不一样了。
    async fn look_again(&mut self) -> Result<bool> {
        let now = self.inside.members.still_in(self.who.session).await?;
        let before = std::mem::replace(&mut self.who.member, now);
        Ok(before.role != self.who.member.role)
    }

    /// 落下太多，一条条说不清了。攒着的都不要，让他全部重新取一遍。
    fn start_over(&mut self) -> Event {
        self.desk = self.inside.desk.news();
        self.libraries = self.inside.libraries.news();
        everything()
    }

    /// 访客的事只说给能回复的人听。
    fn about_desk(&self, news: News) -> Option<Event> {
        staff(&self.who).ok()?;
        match news {
            News::Talk(talk) => Some(changed("talk", &talk)),
            // 是他自己开着、自己在写，不用告诉他。
            News::Here { by, .. } if by == self.who.member.id => None,
            News::Here { talk, .. } => Some(changed("here", &talk)),
            News::Gaps => Some(changed("gaps", NO_ID)),
            News::Queued => Some(changed("queued", NO_ID)),
        }
    }

    /// 看不到的库，连“它变了”也不说。
    fn about_library(&self, library: &str) -> Option<Event> {
        self.inside.libraries.for_reading(library, &self.who.member).ok()?;
        Some(changed("library", library))
    }
}

fn changed(what: &str, id: &str) -> Event {
    Event::default().event(what).data(id)
}

fn everything() -> Event {
    changed("everything", NO_ID)
}

#[cfg(test)]
mod tests {
    use markio_base::Code;

    use super::*;
    use crate::{Config, Role};

    #[tokio::test]
    async fn 验过登录以后开始听之前被注销了_也不让听() {
        let dir = tempfile::tempdir().unwrap();
        let inside = Inside::open(Config::new(dir.path())).await.unwrap();
        let code = inside.members.invite(Role::Editor).await.unwrap();
        let home = [127, 0, 0, 1].into();
        let (token, _) = inside.members.join(&code, "林", "一二三四五六七八九十", "电脑", home).await.unwrap();
        let (member, session) = inside.members.who(&token).await.unwrap();
        inside.members.end_session(member.id, session).await.unwrap();
        let refused = Feed::open(inside, Signed { member, session }).await;
        assert_eq!(refused.err().unwrap().code(), Code::Unauthorized);
    }
}
