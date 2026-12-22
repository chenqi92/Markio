//! 一直连着的那一条：该听到的马上听到，不该听到的一句没有，登录没了就断开。都是真的连上去听。

#![allow(clippy::unwrap_used, clippy::expect_used, clippy::panic)]

mod common;

use std::net::SocketAddr;
use std::sync::Arc;
use std::time::{Duration, Instant};

use common::ear::{Ear, comes_in, event, here, log_in, reply, says, soon};
use common::{In, inside, inside_with};
use markio_base::SystemClock;
use markio_server::link::{Event, What};
use markio_server::{Config, Inside, Role};
use reqwest::Method;
use serde_json::json;
use tokio::io::{AsyncReadExt, AsyncWriteExt};
use tokio::net::{TcpSocket, TcpStream};

fn asks(question: &str) -> What {
    What::Missed { question: question.into(), locale: "zh-Hans".into() }
}

async fn new_library(home: &In, key: &str, name: &str, private: bool) -> String {
    let made = home.host.post("/api/libraries", key, json!({"name": name, "private": private})).await;
    made["id"].as_str().unwrap().to_owned()
}

async fn new_file(home: &In, key: &str, library: &str, path: &str) {
    let at = format!("{}/api/libraries/{library}/files/{path}", home.host.address);
    let request = home.host.client.put(at).bearer_auth(key).header("if-none-match", "*").body("一行字\n");
    assert_eq!(request.send().await.unwrap().status(), 201);
}

/// 这个令牌对应的设备编号。
async fn device(home: &In, key: &str) -> i64 {
    let devices = home.host.get("/api/me/devices", key).await;
    let mine = devices.as_array().unwrap().iter().find(|d| d["current"] == true).unwrap();
    mine["id"].as_i64().unwrap()
}

#[tokio::test]
async fn 哪样变了就说哪样() {
    let data = tempfile::tempdir().unwrap();
    let home = inside(data.path()).await;
    let mut ear = Ear::open(&home.host, &home.admin).await;

    // 一次取回来好几件，同一段会话只说一遍。
    let both = vec![
        Event {
            seq: 1,
            at_ms: 1_000,
            what: What::Opened { talk: "t1".into(), locale: "zh-Hans".into(), about: None, contact: None },
        },
        Event { seq: 2, at_ms: 1_001, what: says("t1", 1, "怎么退款") },
        Event { seq: 3, at_ms: 1_002, what: asks("怎么退款") },
    ];
    home.inside.desk.absorb("外面".into(), both).await.unwrap();
    ear.hears(&["talk t1", "gaps *"]).await;

    assert_eq!(reply(&home, &home.admin, "t1", 1).await.0, 201);
    ear.hears(&["talk t1", "queued *"]).await;
    home.host.post("/api/talks/t1/notes", &home.admin, json!({"text": "上次也来过"})).await;
    ear.hears(&["talk t1"]).await;
    home.host.post("/api/talks/t1/done", &home.admin, json!({"done": true})).await;
    ear.hears(&["talk t1", "queued *"]).await;
    home.host.post("/api/gaps", &home.admin, json!({"question": "怎么开发票", "locale": "zh-Hans"})).await;
    ear.hears(&["gaps *"]).await;
    let library = new_library(&home, &home.admin, "笔记", false).await;
    let changed = format!("library {library}");
    ear.hears(&[&changed]).await;
    new_file(&home, &home.admin, &library, "a.md").await;
    ear.hears(&[&changed]).await;

    // 外面又给了一遍收过的，什么都没变，就不说。
    comes_in(&home, 2, says("t1", 1, "怎么退款")).await;
    comes_in(&home, 4, What::Forgotten { talk: "t1".into() }).await;
    ear.hears(&["talk t1", "gaps *", "queued *"]).await;
    assert_eq!(home.host.call(Method::GET, "/api/talks/t1", &home.admin, None).await.0, 404, "去取就知道没有了");
}

#[tokio::test]
async fn 送到了也说一声() {
    let (a, b) = (tempfile::tempdir().unwrap(), tempfile::tempdir().unwrap());
    let (home, out) = (inside(a.path()).await, common::outside(b.path()).await);
    home.connect(&out).await;
    let mut ear = Ear::open(&home.host, &home.admin).await;
    let talk = out.host.post("/api/talks", "", json!({"text": "在吗", "once": "first-line"})).await;
    let talk = talk["id"].as_str().unwrap();
    let changed = format!("talk {talk}");
    ear.hears(&[&changed]).await;
    assert_eq!(reply(&home, &home.admin, talk, 1).await.0, 201);
    // 发出去一次，送到访客那边又一次。
    ear.hears(&[&changed, "queued *", "queued *", &changed]).await;
    let (whole, site) = (
        home.host.get(&format!("/api/talks/{talk}"), &home.admin).await,
        home.host.get("/api/site", &home.admin).await,
    );
    assert_eq!((&whole["lines"][1]["sent"], &site["queued"]), (&json!("done"), &json!(0)));
}

#[tokio::test]
async fn 盘接回来了也说一声() {
    let data = tempfile::tempdir().unwrap();
    let home = inside(data.path()).await;
    let library = new_library(&home, &home.admin, "笔记", false).await;
    new_file(&home, &home.admin, &library, "a.md").await;
    home.stop();
    // 重新起来的时候，放库的那块盘没有挂上。
    let (place, away) = (data.path().join("libraries"), data.path().join("拔掉的盘"));
    std::fs::rename(&place, &away).unwrap();
    let home = inside(data.path()).await;
    let mut ear = Ear::open(&home.host, &home.admin).await;
    let entries = format!("/api/libraries/{library}/entries");
    assert_eq!(home.host.call(Method::GET, &entries, &home.admin, None).await.0, 503);
    std::fs::rename(&away, &place).unwrap();
    tokio::spawn(home.inside.libraries.clone().keep_scanning(Duration::from_millis(50)));
    ear.hears(&[&format!("library {library}")]).await;
    assert_eq!(home.host.get(&entries, &home.admin).await["changes"][0]["path"], "a.md");
}

#[tokio::test]
async fn 普通成员听不到访客的事_看不到的库也不提() {
    let data = tempfile::tempdir().unwrap();
    let home = inside(data.path()).await;
    let (reader, editor) = (home.join("读者", Role::Reader).await, home.join("林", Role::Editor).await);
    let shared = new_library(&home, &home.admin, "大家的", false).await;
    let secret = new_library(&home, &home.admin, "陈自己的", true).await;
    let mut low = Ear::open(&home.host, &reader).await;
    let mut high = Ear::open(&home.host, &editor).await;
    let mut owner = Ear::open(&home.host, &home.admin).await;

    comes_in(&home, 1, says("t1", 1, "怎么退款")).await;
    comes_in(&home, 2, asks("怎么退款")).await;
    here(&home, &home.admin, "t1", true).await;
    assert_eq!(reply(&home, &home.admin, "t1", 1).await.0, 201);
    new_file(&home, &home.admin, &secret, "日记.md").await;
    // 最后来一件谁都听得到的。前面的要是漏给了他，会先冒出来。
    new_file(&home, &home.admin, &shared, "通知.md").await;
    let (shared, secret) = (format!("library {shared}"), format!("library {secret}"));
    low.hears(&[&shared]).await;
    high.hears(&["talk t1", "gaps *", "here t1", "talk t1", "queued *", &shared]).await;
    owner.hears(&["talk t1", "gaps *", "talk t1", "queued *", &secret, &shared]).await;

    // 编号猜对了也一样进不去。
    for method in [Method::PUT, Method::DELETE] {
        let body = Some(json!({"writing": true}));
        assert_eq!(home.host.call(method, "/api/talks/t1/here", &reader, body).await.0, 403);
    }
    let stranger = home.host.client.get(format!("{}/api/events", home.host.address));
    assert_eq!(stranger.bearer_auth("mt_made-up").send().await.unwrap().status(), 401);
}

#[tokio::test]
async fn 注销以后马上断开_别的设备不受影响() {
    let data = tempfile::tempdir().unwrap();
    let home = inside(data.path()).await;
    let editor = home.join("林", Role::Editor).await;
    let phone = log_in(&home, "林", "另外测试用的一串够长的密码").await;
    let mut lost = Ear::open(&home.host, &phone).await;
    let mut kept = Ear::open(&home.host, &editor).await;

    // 手机丢了，在电脑上把它注销。
    let path = format!("/api/me/devices/{}", device(&home, &phone).await);
    assert_eq!(home.host.call(Method::DELETE, &path, &editor, None).await.0, 204);
    lost.is_cut_off().await;
    let again = home.host.client.get(format!("{}/api/events", home.host.address)).bearer_auth(&phone);
    assert_eq!(again.send().await.unwrap().status(), 401, "再连也连不上");
    comes_in(&home, 1, says("t1", 1, "怎么退款")).await;
    kept.hears(&["talk t1"]).await;
}

#[tokio::test]
async fn 注销的时候还攒着的也不给了() {
    let data = tempfile::tempdir().unwrap();
    let home = inside(data.path()).await;
    let editor = home.join("林", Role::Editor).await;
    let mut ear = Ear::open(&home.host, &editor).await;
    let session = device(&home, &editor).await;
    let member = home.host.get("/api/me", &editor).await["id"].as_i64().unwrap();
    comes_in(&home, 1, says("t1", 1, "怎么退款")).await;
    ear.hears(&["talk t1"]).await;

    // 新消息先来，紧接着被注销，服务端还没来得及发。这两件在另一个线程里做完，这边先不动，
    // 才能保证是一起等着的。
    let (desk, members) = (home.inside.desk.clone(), home.inside.members.clone());
    let both = async move {
        let late = Event { seq: 2, at_ms: 1_002, what: says("t1", 2, "人呢") };
        desk.absorb("外面".into(), vec![late]).await.unwrap();
        members.end_session(member, session).await.unwrap();
    };
    std::thread::spawn(|| tokio::runtime::Runtime::new().unwrap().block_on(both)).join().unwrap();
    ear.is_cut_off().await;
}

#[tokio::test]
async fn 停用以后马上断开() {
    let data = tempfile::tempdir().unwrap();
    let home = inside(data.path()).await;
    let editor = home.join("林", Role::Editor).await;
    let id = home.host.get("/api/me", &editor).await["id"].as_i64().unwrap();
    let (mut gone, mut kept) = (Ear::open(&home.host, &editor).await, Ear::open(&home.host, &home.admin).await);
    assert_eq!(home.host.call(Method::DELETE, &format!("/api/members/{id}"), &home.admin, None).await.0, 204);
    gone.is_cut_off().await;
    let again = home.host.client.get(format!("{}/api/events", home.host.address)).bearer_auth(&editor);
    assert_eq!(again.send().await.unwrap().status(), 401);
    comes_in(&home, 1, says("t1", 1, "怎么退款")).await;
    kept.hears(&["talk t1"]).await;
}

#[tokio::test]
async fn 换了角色马上按新的来() {
    let data = tempfile::tempdir().unwrap();
    let home = inside(data.path()).await;
    let editor = home.join("林", Role::Editor).await;
    let library = new_library(&home, &home.admin, "笔记", false).await;
    let member = format!("/api/members/{}", home.host.get("/api/me", &editor).await["id"]);
    let mut ear = Ear::open(&home.host, &editor).await;
    comes_in(&home, 1, says("t1", 1, "怎么退款")).await;
    ear.hears(&["talk t1"]).await;

    let turn = |role: &'static str| home.host.call(Method::PATCH, &member, &home.admin, Some(json!({"role": role})));
    assert_eq!(turn("reader").await.0, 204);
    ear.hears(&["everything *"]).await;
    comes_in(&home, 2, says("t1", 2, "人呢")).await;
    new_file(&home, &home.admin, &library, "a.md").await;
    ear.hears(&[&format!("library {library}")]).await;
    assert_eq!(turn("editor").await.0, 204);
    ear.hears(&["everything *"]).await;
    comes_in(&home, 3, says("t1", 3, "还在吗")).await;
    ear.hears(&["talk t1"]).await;
}

#[tokio::test]
async fn 在服务器上用命令换了密码_到下一次心跳也会断开() {
    let data = tempfile::tempdir().unwrap();
    let config = Config { heartbeat: Duration::from_millis(300), ..Config::new(data.path()) };
    let home = inside_with(config, Arc::new(SystemClock)).await;
    let editor = home.join("林", Role::Editor).await;
    let mut ear = Ear::open(&home.host, &editor).await;
    // 那条命令是另一个进程，改的是同一个数据库，这里收不到消息。
    let command = Inside::open(Config::new(data.path())).await.unwrap();
    command.members.reset_password("林", "换了一串够长的新密码").await.unwrap();
    ear.is_cut_off().await;
}

#[tokio::test]
async fn 没有事的时候也有心跳() {
    let data = tempfile::tempdir().unwrap();
    let config = Config { heartbeat: Duration::from_millis(100), ..Config::new(data.path()) };
    let home = inside_with(config, Arc::new(SystemClock)).await;
    let started = Instant::now();
    let mut ear = Ear::raw(&home.host, &home.admin).await;
    let headers = ear.reply.headers();
    assert_eq!(headers["content-type"], "text/event-stream");
    assert_eq!(headers["x-accel-buffering"], "no", "不然反向代理会攒着不给");
    assert_eq!(ear.next().await.as_deref(), Some("everything *"));
    for _ in 0..3 {
        let beat = soon(ear.block()).await.unwrap();
        assert!(beat.starts_with(':'), "{beat:?} 不是注释，会被当成事件");
    }
    assert!(started.elapsed() >= Duration::from_millis(300), "{:?} 就来了三次，太密了", started.elapsed());
    assert_eq!(Config::new(data.path()).heartbeat, Duration::from_secs(20));
}

/// 一直收到 `enough` 为止。返回假是等了这么久都没有新的。
async fn read_until(
    from: &mut TcpStream,
    got: &mut Vec<u8>,
    patience: Duration,
    enough: impl Fn(&str) -> bool,
) -> bool {
    while !enough(&String::from_utf8_lossy(got)) {
        match tokio::time::timeout(patience, from.read_buf(got)).await {
            Ok(read) => assert_ne!(read.unwrap(), 0, "不该断开"),
            Err(_) => return false,
        }
    }
    true
}

/// 客户端一直不收。服务端只替他留最近的一些，再多就让他全部重新取，不会越攒越多。
#[tokio::test]
async fn 收得慢的人落下太多就全部重新取一遍() {
    const MANY: usize = 3_000;
    let data = tempfile::tempdir().unwrap();
    let home = inside(data.path()).await;
    let editor = home.join("林", Role::Editor).await;
    comes_in(&home, 1, says("t1", 1, "怎么退款")).await;

    // 两头的缓冲都压到最小，不然系统自己就替他存下了。
    let socket = TcpSocket::new_v4().unwrap();
    socket.set_send_buffer_size(4_096).unwrap();
    socket.bind("127.0.0.1:0".parse().unwrap()).unwrap();
    let listener = socket.listen(8).unwrap();
    let address = listener.local_addr().unwrap();
    let app = home.inside.router().into_make_service_with_connect_info::<SocketAddr>();
    tokio::spawn(async move { axum::serve(listener, app).await.unwrap() });
    let slow = TcpSocket::new_v4().unwrap();
    slow.set_recv_buffer_size(4_096).unwrap();
    let mut slow = slow.connect(address).await.unwrap();
    // 用 1.0 就不会分块，收到的就是原文。
    let request = format!("GET /api/events HTTP/1.0\r\nAuthorization: Bearer {editor}\r\n\r\n");
    slow.write_all(request.as_bytes()).await.unwrap();
    let mut got = Vec::with_capacity(4_096);
    let long = Duration::from_secs(10);
    assert!(read_until(&mut slow, &mut got, long, |text| text.contains("everything")).await);

    let chen = home.inside.members.who(&home.admin).await.unwrap();
    let news = |i: usize| home.inside.desk.presence.here("t1", &chen.0, chen.1, i.is_multiple_of(2));
    for i in 0..MANY {
        news(i);
        tokio::task::yield_now().await;
    }
    // 系统替他存了多少、服务端中途又送出去几件，每次跑都不一样。最后一口气再来一批，不让服务端
    // 插手，他就一定是落下的。
    (0..MANY).for_each(news);
    // 现在才开始收，收到安静下来为止。
    let (started, quiet) = (Instant::now(), Duration::from_secs(1));
    loop {
        assert!(!read_until(&mut slow, &mut got, quiet, |_| false).await);
        if got.ends_with(b"event: everything\ndata: *\n\n") {
            break;
        }
        assert!(started.elapsed() < long, "没有告诉他落下了");
    }
    comes_in(&home, 2, says("t2", 1, "怎么开发票")).await;
    assert!(read_until(&mut slow, &mut got, long, |text| text.contains("t2\n\n")).await);
    let text = String::from_utf8(got).unwrap();
    let events: Vec<String> = text.split_once("\r\n\r\n").unwrap().1.split("\n\n").filter_map(event).collect();
    assert!(events.contains(&"here t1".to_owned()), "没落下之前是照常收的");
    assert!(events.len() < MANY / 2, "替他存了 {} 件", events.len());
    let last = &events[events.len() - 2..];
    assert_eq!(last, ["everything *", "talk t2"], "攒着的旧的都不要了，后面接着听新的");
}

#[tokio::test]
async fn 等变化的时候被注销了就不再给() {
    let data = tempfile::tempdir().unwrap();
    let home = inside(data.path()).await;
    let library = new_library(&home, &home.admin, "笔记", false).await;
    let editor = home.join("林", Role::Editor).await;
    let at = format!("{}/api/libraries/{library}/changes?since=0-0&wait=30", home.host.address);
    let waiting = tokio::spawn(home.host.client.get(at).bearer_auth(&editor).send());
    tokio::time::sleep(Duration::from_millis(300)).await;
    let path = format!("/api/me/devices/{}", device(&home, &editor).await);
    assert_eq!(home.host.call(Method::DELETE, &path, &editor, None).await.0, 204);
    new_file(&home, &home.admin, &library, "a.md").await;
    assert_eq!(waiting.await.unwrap().unwrap().status(), 401);
}
