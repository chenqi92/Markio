//! 几个测试文件共用的：起一个里面、起一个外面，像客户端那样调。

#![allow(dead_code, clippy::unwrap_used, clippy::expect_used, clippy::panic)]

pub mod ear;
pub mod place;

use std::net::SocketAddr;
use std::path::Path;
use std::sync::Arc;
use std::time::Duration;

use markio_base::{Clock, SystemClock};
use markio_server::{Config, Inside, Outside, Role};
use reqwest::{Client, Method, StatusCode};
use serde_json::{Value, json};
use tokio::task::JoinHandle;

pub struct Host {
    pub address: String,
    pub client: Client,
    pub task: JoinHandle<()>,
}

impl Host {
    pub async fn call(&self, method: Method, path: &str, key: &str, body: Option<Value>) -> (StatusCode, Value) {
        let mut request = self.client.request(method, format!("{}{path}", self.address)).bearer_auth(key);
        if let Some(body) = body {
            request = request.json(&body);
        }
        let reply = request.send().await.unwrap();
        let status = reply.status();
        (status, reply.json().await.unwrap_or(Value::Null))
    }

    pub async fn get(&self, path: &str, key: &str) -> Value {
        let (status, body) = self.call(Method::GET, path, key, None).await;
        assert_eq!(status, 200, "{path}：{body}");
        body
    }

    pub async fn post(&self, path: &str, key: &str, body: Value) -> Value {
        let (status, reply) = self.call(Method::POST, path, key, Some(body)).await;
        assert!(status.is_success(), "{path}：{status} {reply}");
        reply
    }
}

async fn host(router: axum::Router, at: &str) -> Host {
    let listener = tokio::net::TcpListener::bind(at).await.unwrap();
    let address = format!("http://{}", listener.local_addr().unwrap());
    let app = router.into_make_service_with_connect_info::<SocketAddr>();
    let task = tokio::spawn(async move { axum::serve(listener, app).await.unwrap() });
    Host { address, client: Client::new(), task }
}

pub struct In {
    pub host: Host,
    pub inside: Inside,
    /// 管理员的令牌。
    pub admin: String,
    courier: JoinHandle<()>,
    publisher: JoinHandle<()>,
}

pub async fn inside(data: &Path) -> In {
    inside_at(data, Arc::new(SystemClock)).await
}

pub async fn inside_at(data: &Path, clock: Arc<dyn Clock>) -> In {
    inside_with(Config::new(data), clock).await
}

pub async fn inside_with(config: Config, clock: Arc<dyn Clock>) -> In {
    let inside = Inside::open_with_clock(config, clock).await.unwrap();
    let host = host(inside.router(), "127.0.0.1:0").await;
    let courier = tokio::spawn(inside.courier.clone().run());
    let publisher = tokio::spawn(inside.publisher.clone().run());
    let admin = match inside.members.first_invite().await.unwrap() {
        Some(code) => {
            let form = json!({"code": code, "name": "陈", "password": "测试用的一串够长的密码", "device": "测试"});
            host.post("/api/join", "", form).await["token"].as_str().unwrap().to_owned()
        }
        None => {
            let form = json!({"name": "陈", "password": "测试用的一串够长的密码", "device": "测试"});
            host.post("/api/login", "", form).await["token"].as_str().unwrap().to_owned()
        }
    };
    In { host, inside, admin, courier, publisher }
}

impl In {
    pub async fn join(&self, name: &str, role: Role) -> String {
        let code = self.inside.members.invite(role).await.unwrap();
        let form = json!({"code": code, "name": name, "password": "另外测试用的一串够长的密码", "device": "测试"});
        self.host.post("/api/join", "", form).await["token"].as_str().unwrap().to_owned()
    }

    /// 停下来，连同后台一直跑着的两个。
    pub fn stop(self) {
        self.host.task.abort();
        self.courier.abort();
        self.publisher.abort();
    }

    pub async fn connect(&self, out: &Out) {
        let form = json!({"address": out.host.address, "code": out.code});
        let (status, got) = self.host.call(Method::PUT, "/api/site/outside", &self.admin, Some(form)).await;
        assert_eq!(status, 200, "{got}");
        assert_eq!(got["up_to_date"], true, "{got}");
    }
}

pub struct Out {
    pub host: Host,
    pub code: String,
    pub outside: Outside,
}

pub async fn outside(data: &Path) -> Out {
    outside_on(data, "127.0.0.1:0").await
}

/// 在指定的地址上起，用来演“断了又回来”。
pub async fn outside_on(data: &Path, at: &str) -> Out {
    let outside = Outside::open(data, false).await.unwrap();
    let code = outside.new_code().await.unwrap();
    Out { host: host(outside.router(), at).await, code, outside }
}

/// 反复看，直到成立。等的是真的网络来回，不是固定睡多久。
pub async fn until<T, F: Future<Output = Option<T>>>(what: &str, look: impl Fn() -> F) -> T {
    for _ in 0..400 {
        if let Some(found) = look().await {
            return found;
        }
        tokio::time::sleep(Duration::from_millis(25)).await;
    }
    panic!("等了十秒还没有：{what}");
}
