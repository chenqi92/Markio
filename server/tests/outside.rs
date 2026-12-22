//! 对外的那一半：真的走 HTTP。

#![allow(clippy::unwrap_used, clippy::expect_used, clippy::panic)]

use std::net::SocketAddr;
use std::time::{Duration, Instant};

use markio_base::ContentHash;
use markio_server::Outside;
use markio_server::link::{Card, Cite, Delivered, File, FileKind, Page, Passage, Pushed, Reply, Section, Site, What};
use reqwest::{Client, Method, StatusCode};
use serde_json::{Value, json};
use tempfile::TempDir;

struct Running {
    address: String,
    code: String,
    client: Client,
    stop: tokio::task::JoinHandle<()>,
    data: TempDir,
}

impl Running {
    async fn start(data: TempDir) -> Self {
        let outside = Outside::open(data.path(), false).await.unwrap();
        let code = outside.new_code().await.unwrap();
        let listener = tokio::net::TcpListener::bind("127.0.0.1:0").await.unwrap();
        let address = format!("http://{}", listener.local_addr().unwrap());
        let app = outside.router().into_make_service_with_connect_info::<SocketAddr>();
        let stop = tokio::spawn(async move { axum::serve(listener, app).await.unwrap() });
        Self { address, code, client: Client::new(), stop, data }
    }

    async fn call(&self, method: Method, path: &str, key: &str, body: Option<Value>) -> (StatusCode, Value) {
        let mut request = self.client.request(method, format!("{}{path}", self.address)).bearer_auth(key);
        if let Some(body) = body {
            request = request.json(&body);
        }
        let reply = request.send().await.unwrap();
        let status = reply.status();
        (status, reply.json().await.unwrap_or(Value::Null))
    }

    async fn visit(&self, path: &str, body: Value) -> (StatusCode, Value) {
        self.call(Method::POST, path, "", Some(body)).await
    }

    async fn inside(&self, method: Method, path: &str, body: Option<Value>) -> (StatusCode, Value) {
        self.call(method, path, &self.code, body).await
    }

    async fn put_blob(&self, body: Vec<u8>) -> ContentHash {
        let hash = ContentHash::of(&body);
        let url = format!("{}/link/blobs/{hash}", self.address);
        let reply = self.client.put(url).bearer_auth(&self.code).body(body).send().await.unwrap();
        assert_eq!(reply.status(), 200);
        hash
    }

    async fn push(&self, site: &Site) -> Pushed {
        let (status, reply) = self.inside(Method::PUT, "/link/site", Some(json!(site))).await;
        assert_eq!(status, 200, "{reply}");
        serde_json::from_value(reply).unwrap()
    }

    async fn events(&self, epoch: &str, after: i64) -> (String, Vec<(i64, What)>) {
        let (_, got) = self.inside(Method::GET, &format!("/link/events?epoch={epoch}&after={after}"), None).await;
        let events: Vec<markio_server::link::Event> = serde_json::from_value(got["events"].clone()).unwrap();
        (got["epoch"].as_str().unwrap().to_owned(), events.into_iter().map(|e| (e.seq, e.what)).collect())
    }
}

fn article(title: &str, text: &str, files: Vec<File>) -> Page {
    let images: String = files.iter().map(|f| format!("<img src=\"{}\">", f.address())).collect();
    let section = Some(Section { title: "为什么".into(), anchor: "为什么".into() });
    Page {
        html: format!("<p>{text}</p>{images}"),
        passages: vec![
            Passage { section: None, text: text.into() },
            Passage { section, text: format!("《{title}》里再说一遍原因。") },
        ],
        files,
    }
}

fn card(slug: &str, title: &str, page: ContentHash) -> Card {
    Card {
        slug: slug.into(),
        locale: "zh-Hans".into(),
        title: title.into(),
        group: Some("来源".into()),
        updated_ms: 1,
        page,
    }
}

const SYNC: &str = "第三方应用访问坚果云有次数限制，Markio 在后台每 15 分钟检查一次变化。";

async fn with_site(server: &Running) -> (Site, File) {
    let picture = File { hash: server.put_blob(b"<svg/>".to_vec()).await, kind: FileKind::Svg };
    let page = serde_json::to_vec(&article("坚果云多久同步一次", SYNC, vec![picture.clone()])).unwrap();
    let site = Site {
        name: "帮助中心".into(),
        theme: "native".into(),
        locale: "zh-Hans".into(),
        articles: vec![card("jianguoyun-sync", "坚果云多久同步一次", server.put_blob(page).await)],
        widget_on: vec![],
    };
    assert_eq!(server.push(&site).await, Pushed::default());
    (site, picture)
}

#[tokio::test]
async fn 站点缺内容时不换上去齐了才整份换() {
    let server = Running::start(tempfile::tempdir().unwrap()).await;
    let (old, picture) = with_site(&server).await;

    let photo = b"\x89PNG....".to_vec();
    let new_file = File { hash: ContentHash::of(&photo), kind: FileKind::Png };
    let body = serde_json::to_vec(&article("新的", "全新的一篇。", vec![new_file.clone()])).unwrap();
    let next = Site { articles: vec![card("new", "新的", ContentHash::of(&body))], ..old.clone() };
    assert_eq!(server.push(&next).await.missing, [ContentHash::of(&body)], "先说缺正文");
    server.put_blob(body).await;
    assert_eq!(server.push(&next).await.missing, [new_file.hash], "再说缺图片");
    assert_eq!(server.call(Method::GET, "/api/articles/jianguoyun-sync", "", None).await.0, 200, "没齐之前还是旧的");
    server.put_blob(photo).await;
    assert_eq!(server.push(&next).await, Pushed::default());

    assert_eq!(server.call(Method::GET, "/api/articles/new", "", None).await.0, 200);
    assert_eq!(
        server.call(Method::GET, "/api/articles/jianguoyun-sync", "", None).await.0,
        404,
        "撤下的文章马上打不开"
    );
    assert_eq!(server.call(Method::GET, &picture.address(), "", None).await.0, 404, "它的图片也一样");
    let (_, found) = server.visit("/api/ask", json!({"question": "坚果云多久同步一次"})).await;
    assert_eq!(found["hits"], json!([]), "也搜不到了");

    // 不只是不给看，机器上也真的没有了。
    assert!(on_disk(&server, "全新的一篇"));
    assert!(!on_disk(&server, "第三方应用访问坚果云"));
}

/// 直接翻数据库文件，看有没有这几个字。
fn on_disk(server: &Running, text: &str) -> bool {
    let files = std::fs::read_dir(server.data.path()).unwrap().map(|f| std::fs::read(f.unwrap().path()).unwrap());
    files.into_iter().any(|bytes| bytes.windows(text.len()).any(|w| w == text.as_bytes()))
}

#[tokio::test]
async fn 问了给原文没写过就告诉里面() {
    let server = Running::start(tempfile::tempdir().unwrap()).await;
    with_site(&server).await;
    let (_, got) = server.visit("/api/ask", json!({"question": "坚果云多久检查一次变化？"})).await;
    assert_eq!((&got["match"], &got["hits"][0]["slug"]), (&json!("clear"), &json!("jianguoyun-sync")));
    assert_eq!(got["hits"][0]["text"], SYNC, "给的是原文，不是自己写的话");
    assert_eq!(server.events("", 0).await.1, [], "答得上来的不用惊动人");

    let (_, none) = server.visit("/api/ask", json!({"question": "怎么退款？我的手机 13812345678"})).await;
    assert_eq!((&none["match"], &none["hits"]), (&json!("nothing"), &json!([])));
    let (_, events) = server.events("", 0).await;
    let [(_, What::Missed { question, .. })] = &events[..] else { panic!("{events:?}") };
    assert_eq!(question, "怎么退款？我的手机 〔手机号〕");
    for bad in [json!({"question": "  "}), json!({"question": "问".repeat(501)})] {
        assert_eq!(server.visit("/api/ask", bad).await.0, 400);
    }
}

#[tokio::test]
async fn 一段会话从开始到删掉() {
    let server = Running::start(tempfile::tempdir().unwrap()).await;
    let first = json!({"text": "电脑上改的，手机里还是旧的\u{202e}", "once": "aaaaaaaa", "about": "iPhone，2.0", "contact": "a@example.com"});
    let (status, talk) = server.visit("/api/talks", first).await;
    assert_eq!(status, 201);
    let (id, key) = (talk["id"].as_str().unwrap(), talk["key"].as_str().unwrap());
    let path = format!("/api/talks/{id}");
    for _ in 0..3 {
        let (_, said) =
            server.call(Method::POST, &path, key, Some(json!({"text": "下拉也没反应", "once": "bbbbbbbb"}))).await;
        assert_eq!(said["n"], 2, "网络断了重发，还是同一句");
    }
    assert_eq!(server.call(Method::GET, &path, "guess", None).await.0, 404);
    assert_eq!(server.call(Method::GET, &path, &server.code, None).await.0, 404);

    let (epoch, events) = server.events("", 0).await;
    let said: Vec<_> = events
        .iter()
        .filter_map(|(_, w)| if let What::Said { text, n, .. } = w { Some((*n, text.as_str())) } else { None })
        .collect();
    assert_eq!(said, [(1, "电脑上改的，手机里还是旧的"), (2, "下拉也没反应")]);
    let last = events.last().unwrap().0;
    assert_eq!(server.events(&epoch, last).await.1, []);
    assert_eq!(server.events("别的数据库", last).await.1, [], "取走并且确认过的，外面不再留");

    // 里面回复，正在等的访客马上看到；重发不会变成两条。
    let cites = vec![Cite {
        slug: "jianguoyun-sync".into(),
        locale: "zh-Hans".into(),
        title: "坚果云多久同步一次".into(),
        anchor: None,
    }];
    let reply =
        Reply {
            id: "r1".into(), talk: id.into(), text: "每 15 分钟检查一次。".into(), by: "沈一".into(), cites
        };
    let waiting = async {
        let started = Instant::now();
        let (_, got) = server.call(Method::GET, &format!("{path}?after=2&wait=20"), key, None).await;
        (started.elapsed(), got)
    };
    let sending = async {
        tokio::time::sleep(Duration::from_millis(300)).await;
        for _ in 0..2 {
            let (_, done) = server.inside(Method::POST, "/link/replies", Some(json!(reply))).await;
            assert_eq!(done, json!(Delivered::Done));
        }
    };
    let ((took, got), ()) = tokio::join!(waiting, sending);
    assert!(took < Duration::from_secs(5), "等了 {took:?}");
    assert_eq!(got["lines"].as_array().unwrap().len(), 1);
    assert_eq!(
        (&got["lines"][0]["by"], &got["lines"][0]["cites"][0]["slug"]),
        (&json!("沈一"), &json!("jianguoyun-sync"))
    );

    // 访客删掉：外面一个字不留，也告诉里面删。
    server.call(Method::POST, &path, key, Some(json!({"text": "这句还没被取走", "once": "cccccccc"}))).await;
    assert_eq!(server.call(Method::DELETE, &path, key, None).await.0, 204);
    assert_eq!(server.call(Method::GET, &path, key, None).await.0, 404);
    for gone in ["手机里还是旧的", "这句还没被取走", "a@example.com", "每 15 分钟检查一次"] {
        assert!(!on_disk(&server, gone), "数据库文件里还有：{gone}");
    }
    let (_, left) = server.events(&epoch, last).await;
    assert!(matches!(&left[..], [(_, What::Forgotten { talk })] if talk == id), "{left:?}");
    let (_, gone) = server.inside(Method::POST, "/link/replies", Some(json!(reply))).await;
    assert_eq!(gone, json!(Delivered::Gone));
}

#[tokio::test]
async fn 没有连接码什么都做不了() {
    let server = Running::start(tempfile::tempdir().unwrap()).await;
    for (method, path) in [
        (Method::GET, "/link/site"),
        (Method::PUT, "/link/site"),
        (Method::GET, "/link/events"),
        (Method::POST, "/link/replies"),
        (Method::POST, "/link/talks/x/close"),
        (Method::PUT, "/link/blobs/00"),
    ] {
        for code in ["", "ml_guess", "x"] {
            let status = server.call(method.clone(), path, code, Some(json!({}))).await.0;
            assert!(status == 401 || status == 400 && path.ends_with("00"), "{method} {path} {code} → {status}");
        }
    }
    let wrong = format!("{}/link/blobs/{}", server.address, ContentHash::of(b"a"));
    let reply = server.client.put(wrong).bearer_auth(&server.code).body("b").send().await.unwrap();
    assert_eq!(reply.status(), 400, "内容和编号对不上的不收");
    let bad = Site { articles: vec![card("../etc", "坏", ContentHash::of(b""))], ..Site::default() };
    assert_eq!(server.inside(Method::PUT, "/link/site", Some(json!(bad))).await.0, 400);
}

#[tokio::test]
async fn 刷得太快会被拦住但不影响别人() {
    let server = Running::start(tempfile::tempdir().unwrap()).await;
    let mut codes = vec![];
    for i in 0..8 {
        codes.push(server.visit("/api/talks", json!({"text": "刷", "once": format!("aaaaaaa{i}")})).await.0);
    }
    assert_eq!(codes.iter().filter(|c| **c == 201).count(), 5);
    assert_eq!(codes[7], 429);
    assert_eq!(server.visit("/api/ask", json!({"question": "还能搜"})).await.0, 200);
}

#[tokio::test]
async fn 重启以后都还在而且页面不能执行脚本() {
    let data = tempfile::tempdir().unwrap();
    let server = Running::start(data).await;
    let (_, picture) = with_site(&server).await;
    let (_, talk) = server.visit("/api/talks", json!({"text": "在吗", "once": "aaaaaaaa"})).await;
    server.stop.abort();
    let server = Running::start(server.data).await;
    let path = format!("/api/talks/{}", talk["id"].as_str().unwrap());
    let (_, lines) = server.call(Method::GET, &path, talk["key"].as_str().unwrap(), None).await;
    assert_eq!(lines["lines"][0]["text"], "在吗");
    assert_eq!(server.events("", 0).await.1.len(), 2);
    let reply = server.client.get(format!("{}{}", server.address, picture.address())).send().await.unwrap();
    let policy = reply.headers()["content-security-policy"].to_str().unwrap().to_owned();
    assert!(policy.contains("default-src 'none'") && policy.contains("sandbox"), "{policy}");
    assert_eq!(reply.headers()["x-content-type-options"], "nosniff");
    assert_eq!(server.call(Method::GET, "/api/site", "", None).await.1["online"], true, "刚取过事件，算在线");
}
