//! 一次传输有没有在动，以及探测时怎么让它在半路停住。

use std::convert::Infallible;
use std::io;
use std::sync::{Arc, Mutex, PoisonError};
use std::time::Duration;

use bytes::Bytes;
use futures_util::StreamExt;
use futures_util::stream;
use tokio::sync::watch;
use tokio::time::{Instant, timeout_at};

const CHUNK: usize = 64 * 1024;
/// 传完以后对方可能还要转存到网盘才回话，按每秒这么多字节多等一会儿。
const RELAY_RATE: u64 = 256 * 1024;
/// 每秒至少要来这么多字节。再慢的网也比这快，更慢的就是在拖时间。
const TRICKLE: f64 = 1024.0;

/// 上传有没有在动。只看总时长的话，慢网传大文件会被误判成超时。
#[derive(Clone)]
pub(super) struct Pulse {
    idle: Duration,
    until: Arc<Mutex<Instant>>,
}

impl Pulse {
    pub fn new(idle: Duration) -> Self {
        Self { idle, until: Arc::new(Mutex::new(Instant::now() + idle)) }
    }

    fn until(&self) -> Instant {
        *self.until.lock().unwrap_or_else(PoisonError::into_inner)
    }

    pub fn feed(&self, mut rest: Bytes) -> reqwest::Body {
        let pulse = self.clone();
        let relay = Duration::from_secs(rest.len() as u64 / RELAY_RATE);
        let chunks = std::iter::from_fn(move || {
            let extra = if rest.len() <= CHUNK { relay } else { Duration::ZERO };
            *pulse.until.lock().unwrap_or_else(PoisonError::into_inner) = Instant::now() + pulse.idle + extra;
            (!rest.is_empty()).then(|| Ok::<_, Infallible>(rest.split_to(rest.len().min(CHUNK))))
        });
        reqwest::Body::wrap_stream(stream::iter(chunks))
    }

    /// 停住不动时返回 `None`。
    pub async fn watch<T>(&self, work: impl Future<Output = T>) -> Option<T> {
        let mut work = std::pin::pin!(work);
        loop {
            let until = self.until();
            match timeout_at(until, work.as_mut()).await {
                Ok(done) => return Some(done),
                Err(_) if self.until() > until => {}
                Err(_) => return None,
            }
        }
    }
}

/// 下载有没有在动。只看隔多久来一点的话，一秒来一个字节就能拖上几年，所以一段时间里
/// 总共来了多少也要算。
pub(super) struct Flow {
    window: Duration,
    until: Instant,
    got: usize,
}

impl Flow {
    pub fn new(window: Duration) -> Self {
        Self { window, until: Instant::now() + window, got: 0 }
    }

    pub fn note(&mut self, bytes: usize) {
        self.got = self.got.saturating_add(bytes);
    }

    /// 停住不动，或者慢得不像话时返回 `None`。
    pub async fn watch<T>(&mut self, next: impl Future<Output = T>) -> Option<T> {
        let mut next = std::pin::pin!(next);
        loop {
            // 先看时间到了没有：内容一直接得上的话，下面那一句不会超时。
            if Instant::now() < self.until
                && let Ok(done) = timeout_at(self.until, next.as_mut()).await
            {
                return Some(done);
            }
            if (self.got as f64) < self.window.as_secs_f64() * TRICKLE {
                return None;
            }
            (self.got, self.until) = (0, Instant::now() + self.window);
        }
    }
}

#[derive(Debug, Clone, Copy, PartialEq)]
enum Order {
    Wait,
    Go,
    Cut,
}

/// 让一次上传在半路停住，等发令再传完，或者就地掐断。只有探测用得到。
#[derive(Clone)]
pub(crate) struct Gate {
    /// 停在第几个字节。
    at: usize,
    /// 停过几次。登录过期、整个重发的，会停两次。
    stops: Arc<watch::Sender<usize>>,
    order: Arc<watch::Sender<Order>>,
}

impl Gate {
    pub fn new(at: usize) -> Self {
        Self { at, stops: Arc::new(watch::Sender::new(0)), order: Arc::new(watch::Sender::new(Order::Wait)) }
    }

    pub fn open(&self) {
        self.order.send_replace(Order::Go);
    }

    pub fn cut(&self) {
        self.order.send_replace(Order::Cut);
    }

    pub fn stops(&self) -> usize {
        *self.stops.borrow()
    }

    /// 等到前半截交了出去。
    pub async fn reached(&self) {
        // 两头都在自己手里，不会等不到人。
        let _ = self.stops.subscribe().wait_for(|n| *n > 0).await;
    }

    pub(super) fn feed(&self, bytes: &Bytes) -> reqwest::Body {
        let at = self.at.min(bytes.len());
        let (front, rest) = (bytes.slice(..at), bytes.slice(at..));
        let gate = self.clone();
        let rest = async move {
            gate.stops.send_modify(|n| *n += 1);
            let told = gate.order.subscribe().wait_for(|o| *o != Order::Wait).await.map(|o| *o);
            match told {
                Ok(Order::Go) => Ok(rest),
                _ => Err(io::Error::other("探测时故意断开")),
            }
        };
        let front = stream::once(std::future::ready(Ok::<_, io::Error>(front)));
        reqwest::Body::wrap_stream(front.chain(stream::once(rest)))
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use tokio::time::{sleep, timeout};

    const WINDOW: Duration = Duration::from_millis(100);

    #[tokio::test]
    async fn 来得慢但一直够量的不算断() {
        let mut flow = Flow::new(WINDOW);
        for _ in 0..6 {
            assert!(flow.watch(sleep(WINDOW / 4)).await.is_some());
            flow.note(100);
        }
    }

    #[tokio::test]
    async fn 一点一点挤牙膏的和一声不吭的都要放弃() {
        let mut flow = Flow::new(WINDOW);
        let drip = async {
            while flow.watch(sleep(WINDOW / 10)).await.is_some() {
                flow.note(1);
            }
        };
        assert!(timeout(WINDOW * 5, drip).await.is_ok());
        assert!(Flow::new(WINDOW).watch(std::future::pending::<()>()).await.is_none());
    }

    #[tokio::test]
    async fn 内容一直接得上也要算总量() {
        let mut flow = Flow::new(WINDOW);
        sleep(WINDOW * 2).await;
        assert!(flow.watch(std::future::ready(())).await.is_none(), "时间到了，一个字节都没来");
    }
}
