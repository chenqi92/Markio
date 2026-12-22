//! 一直连着听事件的那只耳朵，和几件会引起动静的事。

use std::time::{Duration, Instant};

use markio_server::link::{Event, What};
use reqwest::{Method, Response};
use serde_json::{Value, json};

use super::{Host, In};

/// 连着听的一台设备。
pub struct Ear {
    pub reply: Response,
    /// 收到了、还没拆开的。
    rest: String,
}

impl Ear {
    pub async fn open(host: &Host, key: &str) -> Self {
        let mut ear = Self::raw(host, key).await;
        assert_eq!(ear.next().await.as_deref(), Some("everything *"), "刚连上先让他全部取一遍");
        ear
    }

    pub async fn raw(host: &Host, key: &str) -> Self {
        let reply = host.client.get(format!("{}/api/events", host.address)).bearer_auth(key).send().await.unwrap();
        assert_eq!(reply.status(), 200);
        Self { reply, rest: String::new() }
    }

    /// 空行隔开的下一段。对方断开了就是 `None`。
    pub async fn block(&mut self) -> Option<String> {
        loop {
            if let Some(end) = self.rest.find("\n\n") {
                let block = self.rest[..end].to_owned();
                self.rest.drain(..end + 2);
                return Some(block);
            }
            self.rest.push_str(std::str::from_utf8(&self.reply.chunk().await.unwrap()?).unwrap());
        }
    }

    /// 下一件事，写成“什么 哪个”。和浏览器一样：注释跳过，没有内容的事件也当没收到。
    pub async fn next(&mut self) -> Option<String> {
        let read = async {
            loop {
                if let Some(event) = event(&self.block().await?) {
                    return Some(event);
                }
            }
        };
        // 只有心跳、没有事，也算没等到。
        soon(read).await
    }

    pub async fn hears(&mut self, expected: &[&str]) {
        for (i, one) in expected.iter().enumerate() {
            assert_eq!(self.next().await.as_deref(), Some(*one), "第 {} 件，应该是 {expected:?}", i + 1);
        }
    }

    /// 已经断开了。远远不到下一次心跳，说明是马上断的。
    pub async fn is_cut_off(&mut self) {
        let started = Instant::now();
        assert_eq!(self.next().await, None);
        assert!(started.elapsed() < Duration::from_secs(3), "过了 {:?} 才断", started.elapsed());
    }
}

pub async fn soon<T>(what: impl Future<Output = T>) -> T {
    tokio::time::timeout(Duration::from_secs(10), what).await.expect("等了十秒没有等到")
}

pub fn event(block: &str) -> Option<String> {
    let field = |name: &str| block.lines().find_map(|l| l.strip_prefix(name)).map(str::trim_start);
    let data = field("data:").filter(|d| !d.is_empty())?;
    Some(format!("{} {data}", field("event:").unwrap_or("message")))
}

/// 访客那边来的一件事，跳过网络，像信使取回来以后那样记下。
pub async fn comes_in(home: &In, seq: i64, what: What) {
    home.inside.desk.absorb("外面".into(), vec![Event { seq, at_ms: 1_000 + seq, what }]).await.unwrap();
}

pub fn says(talk: &str, n: i64, text: &str) -> What {
    What::Said { talk: talk.into(), n, text: text.into() }
}

pub async fn reply(home: &In, key: &str, talk: &str, after: i64) -> (u16, Value) {
    let form = json!({"text": "在看了", "after": after});
    let (status, got) = home.host.call(Method::POST, &format!("/api/talks/{talk}/replies"), key, Some(form)).await;
    (status.as_u16(), got)
}

pub async fn here(home: &In, key: &str, talk: &str, writing: bool) -> Value {
    let (status, got) =
        home.host.call(Method::PUT, &format!("/api/talks/{talk}/here"), key, Some(json!({"writing": writing}))).await;
    assert_eq!(status, 200, "{got}");
    got
}

pub async fn log_in(home: &In, name: &str, password: &str) -> String {
    let form = json!({"name": name, "password": password, "device": "另一台"});
    home.host.post("/api/login", "", form).await["token"].as_str().unwrap().to_owned()
}
