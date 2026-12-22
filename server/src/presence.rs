//! 谁正开着哪一段会话、是不是正在写，免得两个人重复回复同一位访客。
//!
//! 只放内存，重启就清空：客户端十来秒报一次，很快又都有了。

use std::collections::BTreeMap;
use std::sync::{Arc, Mutex, PoisonError};
use std::time::Duration;

use markio_base::Clock;
use serde::Serialize;
use tokio::sync::broadcast;

use crate::desk::News;
use crate::members::Member;

/// 这么久没报就算离开了：断网、合上电脑的时候不会专门来说一声。
const GONE_MS: i64 = 30_000;
/// 有人在的时候，隔这么久看一眼谁没动静了。
const LOOK: Duration = Duration::from_secs(1);

/// 同一段会话里看得到的一位同事。
#[derive(Debug, Clone, PartialEq, Eq, Serialize)]
pub struct Present {
    pub name: String,
    pub writing: bool,
}

#[derive(Clone)]
pub struct Presence {
    clock: Arc<dyn Clock>,
    news: broadcast::Sender<News>,
    room: Arc<Mutex<Room>>,
}

#[derive(Default)]
struct Room {
    seats: Vec<Seat>,
    /// 正有一个任务在看谁没动静了。
    watched: bool,
}

/// 一台设备开着一段会话。同一个人可以在两台设备上开着同一段。
struct Seat {
    talk: String,
    session: i64,
    member: i64,
    name: String,
    writing: bool,
    seen_ms: i64,
}

impl Presence {
    pub fn new(clock: Arc<dyn Clock>, news: broadcast::Sender<News>) -> Self {
        Self { clock, news, room: Arc::default() }
    }

    /// 报一声还在。
    pub fn here(&self, talk: &str, member: &Member, session: i64, writing: bool) {
        let unwatched = self.visit(|room, now| {
            room.seats.retain(|s| s.session != session || s.talk != talk);
            room.seats.push(Seat {
                talk: talk.to_owned(),
                session,
                member: member.id,
                name: member.name.clone(),
                writing,
                seen_ms: now,
            });
            !std::mem::replace(&mut room.watched, true)
        });
        if unwatched {
            tokio::spawn(self.clone().keep_watch());
        }
    }

    pub fn leave(&self, talk: &str, session: i64) {
        self.visit(|room, _| room.seats.retain(|s| s.session != session || s.talk != talk));
    }

    /// 除了自己还有谁。一个人开着几台设备只算一个，有一台在写就算在写。
    pub fn others(&self, talk: &str, me: i64) -> Vec<Present> {
        let mut names = BTreeMap::new();
        self.visit(|room, _| {
            for seat in room.seats.iter().filter(|s| s.talk == talk && s.member != me) {
                *names.entry(seat.name.clone()).or_default() |= seat.writing;
            }
        });
        names.into_iter().map(|(name, writing)| Present { name, writing }).collect()
    }

    /// 每次进来都先请走没动静的，再做要做的事，最后把看得出的变化说出去。看和改都走这里，
    /// 别人取到的才和听到的对得上。
    fn visit<T>(&self, act: impl FnOnce(&mut Room, i64) -> T) -> T {
        let now = self.clock.now_ms();
        let mut room = self.room.lock().unwrap_or_else(PoisonError::into_inner);
        let before = room.view();
        room.seats.retain(|s| now - s.seen_ms < GONE_MS);
        let done = act(&mut room, now);
        let after = room.view();
        let changed = before.iter().filter(|(seat, writing)| after.get(seat) != Some(writing));
        let came = after.keys().filter(|seat| !before.contains_key(seat));
        for (talk, by) in changed.map(|(seat, _)| seat).chain(came) {
            let _ = self.news.send(News::Here { talk: talk.clone(), by: *by });
        }
        done
    }

    /// 有人在才跑着，都走了就停下。
    async fn keep_watch(self) {
        loop {
            tokio::time::sleep(LOOK).await;
            let empty = self.visit(|room, _| {
                room.watched = !room.seats.is_empty();
                !room.watched
            });
            if empty {
                return;
            }
        }
    }
}

impl Room {
    /// 别人看得出来的样子：哪段会话里有谁、在不在写。
    fn view(&self) -> BTreeMap<(String, i64), bool> {
        let mut view = BTreeMap::new();
        for seat in &self.seats {
            *view.entry((seat.talk.clone(), seat.member)).or_default() |= seat.writing;
        }
        view
    }
}
