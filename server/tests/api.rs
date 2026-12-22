//! 真的起一个服务端，走真的 HTTP。

#![allow(clippy::unwrap_used, clippy::expect_used, clippy::panic)]

use std::fs;
use std::net::SocketAddr;
use std::path::PathBuf;
use std::time::Duration;

use bytes::Bytes;
use markio_base::{Code, RelPath};
use markio_server::{Config, Inside};
use markio_sources::server::{Credentials, Server, ServerSource};
use markio_sources::{Expect, Source, Version, WriteSafety, testing::contract};
use serde_json::{Value, json};

struct Running {
    dir: tempfile::TempDir,
    inside: Inside,
    address: String,
    task: tokio::task::JoinHandle<()>,
}

impl Drop for Running {
    fn drop(&mut self) {
        self.task.abort();
    }
}

const PASSWORD: &str = "correct horse battery";

impl Running {
    async fn start() -> Self {
        Self::start_in(tempfile::tempdir().unwrap()).await
    }

    async fn start_in(dir: tempfile::TempDir) -> Self {
        let inside = Inside::open(Config::new(dir.path().join("数据"))).await.unwrap();
        let listener = tokio::net::TcpListener::bind("127.0.0.1:0").await.unwrap();
        let address = format!("http://{}", listener.local_addr().unwrap());
        let service = inside.router().into_make_service_with_connect_info::<SocketAddr>();
        let task = tokio::spawn(async move { axum::serve(listener, service).await.unwrap() });
        Self { dir, inside, address, task }
    }

    async fn join(&self, name: &str, role: markio_server::Role) -> Server {
        let code = self.inside.members.invite(role).await.unwrap();
        let who = Credentials { code: Some(&code), name, password: PASSWORD, device: "测试机" };
        Server::sign_in(&self.address, who).await.unwrap().0
    }

    /// 建一个大家都能写的库，返回它在磁盘上的位置。
    async fn library(&self, name: &str) -> (String, PathBuf) {
        let folder = self.dir.path().join(name);
        let card = self.inside.libraries.add(name, &folder, None).await.unwrap();
        (card.id, folder)
    }
}

fn p(path: &str) -> RelPath {
    path.parse().unwrap()
}

async fn paths(source: &ServerSource) -> Vec<String> {
    let listing = source.list().await.unwrap();
    assert!(listing.complete().is_some());
    listing.entries().iter().map(|e| e.path.to_string()).collect()
}

fn code<T: std::fmt::Debug>(result: Result<T, markio_base::Error>) -> Code {
    result.unwrap_err().code()
}

#[tokio::test(flavor = "multi_thread")]
async fn 服务端过得了来源契约() {
    let server = Running::start().await;
    let (id, folder) = server.library("笔记").await;
    let source = server.join("陈", markio_server::Role::Editor).await.library(&id);
    contract::run(&source).await;
    assert_eq!(fs::read_to_string(folder.join("改名/新 位置/新.md")).unwrap(), "搬家", "磁盘上就是普通文件");
}

#[tokio::test]
async fn 直接改磁盘上的文件也会变成新版本() {
    let server = Running::start().await;
    let (id, folder) = server.library("笔记").await;
    let source = server.join("陈", markio_server::Role::Editor).await.library(&id);
    let made = source.write(&p("茶.md"), "一\n".into(), Expect::Absent).await.unwrap();
    let doc = source.list().await.unwrap().entries()[0].id.clone();

    fs::write(folder.join("茶.md"), "在外面改的\n").unwrap();
    let stale = source.write(&p("茶.md"), "覆盖\n".into(), Expect::Version(&made.version)).await;
    assert_eq!(code(stale), Code::Conflict, "没扫描之前也不会盖掉外面的修改");
    assert_eq!(&source.read(&p("茶.md")).await.unwrap().bytes[..], "在外面改的\n".as_bytes());

    // 外面改名、新建、删除，扫一遍以后都认得。
    fs::create_dir(folder.join("读书")).unwrap();
    fs::rename(folder.join("茶.md"), folder.join("读书/茶经.md")).unwrap();
    fs::write(folder.join("新.md"), "新\n").unwrap();
    let library = &server.inside.libraries.all()[0];
    library.scan().await.unwrap();
    assert_eq!(paths(&source).await, ["新.md", "读书/茶经.md"]);
    let listing = source.list().await.unwrap();
    assert_eq!(listing.entries()[1].id, doc, "改名以后还是同一篇");
    let history = library.history(doc.unwrap().parse().unwrap()).await.unwrap();
    let kept: Vec<_> = history.iter().map(|r| (r.path.as_str(), r.by.as_deref())).collect();
    assert_eq!(kept, [("读书/茶经.md", None), ("茶.md", None), ("茶.md", None), ("茶.md", Some("陈"))]);

    let before = library.since("0-0", 100).await.unwrap().unwrap().cursor;
    library.scan().await.unwrap();
    assert_eq!(library.since("0-0", 100).await.unwrap().unwrap().cursor, before, "没有变化就不多记一条");
}

#[tokio::test]
async fn 磁盘突然空了不会告诉大家都删了() {
    let server = Running::start().await;
    let (id, folder) = server.library("笔记").await;
    let source = server.join("陈", markio_server::Role::Editor).await.library(&id);
    for i in 0..4 {
        source.write(&p(&format!("{i}.md")), format!("第 {i} 篇\n").into(), Expect::Absent).await.unwrap();
    }
    source.list().await.unwrap();
    let away = server.dir.path().join("挪走");
    fs::create_dir(&away).unwrap();
    for i in 0..4 {
        fs::rename(folder.join(format!("{i}.md")), away.join(format!("{i}.md"))).unwrap();
    }
    assert_eq!(code(source.read(&p("0.md")).await), Code::Offline, "单看一篇也不下结论");
    assert_eq!(code(source.write(&p("新.md"), "新\n".into(), Expect::Absent).await), Code::Offline, "也不往空目录里写");
    let listing = source.list().await.unwrap();
    assert!(listing.complete().is_none() && listing.entries().len() == 4);

    fs::rename(away.join("0.md"), folder.join("0.md")).unwrap();
    let library = &server.inside.libraries.all()[0];
    library.scan().await.unwrap();
    assert_eq!(library.health().missing.len(), 3);
    assert_eq!(library.accept_missing(markio_server::Who::default()).await.unwrap(), 3);
    assert_eq!(paths(&source).await, ["0.md"]);
}

#[tokio::test]
async fn 增量游标跟得上改名和删除() {
    let server = Running::start().await;
    let (id, _) = server.library("笔记").await;
    let writer = server.join("陈", markio_server::Role::Editor).await.library(&id);
    let reader = server.join("林", markio_server::Role::Reader).await.library(&id);
    let a = writer.write(&p("a.md"), "a\n".into(), Expect::Absent).await.unwrap().version;
    let b = writer.write(&p("b.md"), "b\n".into(), Expect::Absent).await.unwrap().version;
    assert_eq!(paths(&reader).await, ["a.md", "b.md"]);
    writer.rename(&p("a.md"), &p("c/a.md"), &a).await.unwrap();
    writer.remove(&p("b.md"), &b).await.unwrap();
    assert_eq!(paths(&reader).await, ["c/a.md"]);
    assert_eq!(reader.capabilities().await.unwrap().write, WriteSafety::ReadOnly);
    assert_eq!(code(reader.write(&p("x.md"), "x".into(), Expect::Absent).await), Code::Forbidden);

    // 数据库从备份恢复过：编号倒退，客户端手里的游标作废，重新取完整的。
    let library = &server.inside.libraries.all()[0];
    assert!(library.since("999-1", 10).await.unwrap().is_none());
    assert!(library.since("1-ffffffff1", 10).await.unwrap().is_none());
    assert!(library.since("乱写", 10).await.unwrap().is_none());
}

#[tokio::test]
async fn 有变化马上知道() {
    let server = Running::start().await;
    let (id, _) = server.library("笔记").await;
    let (writer, reader) = {
        let who = server.join("陈", markio_server::Role::Editor).await;
        (who.library(&id), who.library(&id))
    };
    reader.list().await.unwrap();
    let waiting = tokio::spawn(async move {
        let start = std::time::Instant::now();
        reader.wait(Duration::from_secs(20)).await.unwrap();
        (start.elapsed(), paths(&reader).await)
    });
    tokio::time::sleep(Duration::from_millis(200)).await;
    writer.write(&p("a.md"), "a\n".into(), Expect::Absent).await.unwrap();
    let (took, seen) = waiting.await.unwrap();
    assert!(took < Duration::from_secs(5), "等了 {took:?}");
    assert_eq!(seen, ["a.md"]);
}

#[tokio::test]
async fn 重启以后令牌和版本都还在() {
    let server = Running::start().await;
    let (id, _) = server.library("笔记").await;
    let code = server.inside.members.invite(markio_server::Role::Admin).await.unwrap();
    let who = Credentials { code: Some(&code), name: "陈", password: PASSWORD, device: "电脑" };
    let (first, token) = Server::sign_in(&server.address, who).await.unwrap();
    let source = first.library(&id);
    let version = source.write(&p("a.md"), "一\n".into(), Expect::Absent).await.unwrap().version;
    let print = source.fingerprint();

    let dir = tempfile::tempdir().unwrap();
    // 换一个目录启动就是另一台服务端，令牌不通用。
    let other = Running::start_in(dir).await;
    assert_eq!(code_of(Server::resume(&other.address, &token).await), Code::Unauthorized);

    let again = Inside::open(Config::new(server.dir.path().join("数据"))).await.unwrap();
    assert_eq!(again.id, server.inside.id);
    let source = Server::resume(&server.address, &token).await.unwrap().library(&id);
    assert_eq!(source.fingerprint(), print);
    assert!(source.write(&p("a.md"), "二\n".into(), Expect::Version(&version)).await.is_ok());
    assert_eq!(code_of(Server::resume(&server.address, "mk_乱写").await), Code::Offline);
    assert_eq!(code_of(Server::resume(&server.address, "mk_wrong").await), Code::Unauthorized);
}

fn code_of<T>(result: Result<T, markio_base::Error>) -> Code {
    match result {
        Ok(_) => panic!("不该成功"),
        Err(e) => e.code(),
    }
}

#[tokio::test]
async fn 私人的库别人连有没有都不知道() {
    let server = Running::start().await;
    let http = reqwest::Client::new();
    let sign = async |name: &str| {
        let code = server.inside.members.invite(markio_server::Role::Admin).await.unwrap();
        let form = json!({ "code": code, "name": name, "password": PASSWORD });
        let reply = http.post(format!("{}/api/join", server.address)).json(&form).send().await.unwrap();
        reply.json::<Value>().await.unwrap()["token"].as_str().unwrap().to_owned()
    };
    let (mine, other) = (sign("陈").await, sign("林").await);
    let made: Value = http
        .post(format!("{}/api/libraries", server.address))
        .bearer_auth(&mine)
        .json(&json!({ "name": "日记", "private": true }))
        .send()
        .await
        .unwrap()
        .json()
        .await
        .unwrap();
    let id = made["id"].as_str().unwrap();
    for (token, want) in [(&mine, 200), (&other, 404)] {
        for what in ["entries", "health", "changes?since=0-0"] {
            let reply = http
                .get(format!("{}/api/libraries/{id}/{what}", server.address))
                .bearer_auth(token)
                .send()
                .await
                .unwrap();
            assert_eq!(reply.status(), want, "{what}");
        }
    }
    let missing =
        http.get(format!("{}/api/libraries/没有/entries", server.address)).bearer_auth(&other).send().await.unwrap();
    assert_eq!(missing.status(), 404);
    assert_eq!(http.get(format!("{}/api/libraries", server.address)).send().await.unwrap().status(), 401);
}

#[tokio::test]
async fn 坏请求得到明白的回答() {
    let server = Running::start().await;
    let (id, _) = server.library("笔记").await;
    let code = server.inside.members.invite(markio_server::Role::Editor).await.unwrap();
    let who = Credentials { code: Some(&code), name: "陈", password: PASSWORD, device: "" };
    let (_, token) = Server::sign_in(&server.address, who).await.unwrap();
    let http = reqwest::Client::new();
    let put = |path: &str| {
        http.put(format!("{}/api/libraries/{id}/files/{path}", server.address)).bearer_auth(&token).body("x")
    };
    let status = async |request: reqwest::RequestBuilder| {
        let reply = request.send().await.unwrap();
        (reply.status().as_u16(), reply.json::<Value>().await.unwrap()["error"]["code"].as_str().unwrap().to_owned())
    };
    assert_eq!(status(put("a.md")).await, (400, "invalid".into()), "没说前提就不写");
    assert_eq!(status(put("a.md").header("if-match", "\"old\"")).await.0, 409);
    assert_eq!(status(put("a.md").header("if-match", "*")).await.0, 400);
    for bad in ["..%2F..%2Fetc%2Fpasswd", "a%00.md", "a%2F%2Fb.md", ".git/config", "%FF.md"] {
        let reply = put(bad).header("if-none-match", "*").send().await.unwrap();
        assert_eq!(reply.status(), 400, "{bad}");
    }
    // 正经的客户端会先把 `..` 化简掉，坏人不会，所以直接发原始请求。
    for bad in ["../../../x.md", "a/../../x.md", "%2e%2e/x.md", "./x.md"] {
        let line = raw(
            &server.address,
            &format!(
                "PUT /api/libraries/{id}/files/{bad} HTTP/1.1\r\nhost: x\r\nauthorization: Bearer {token}\r\n\
             if-none-match: *\r\ncontent-length: 1\r\nconnection: close\r\n\r\nx"
            ),
        )
        .await;
        assert!(line.starts_with("HTTP/1.1 400"), "{bad}：{line}");
    }
    let reply = http.get(format!("{}/api/没有这个", server.address)).send().await.unwrap();
    assert_eq!(
        (reply.status().as_u16(), reply.headers()["x-content-type-options"].to_str().unwrap()),
        (404, "nosniff")
    );
}

async fn raw(address: &str, request: &str) -> String {
    use tokio::io::{AsyncReadExt, AsyncWriteExt};
    let mut stream = tokio::net::TcpStream::connect(address.strip_prefix("http://").unwrap()).await.unwrap();
    stream.write_all(request.as_bytes()).await.unwrap();
    let mut reply = String::new();
    stream.read_to_string(&mut reply).await.unwrap();
    reply.lines().next().unwrap_or_default().to_owned()
}

#[tokio::test]
async fn 只差大小写的名字不让新建() {
    let server = Running::start().await;
    let (id, _) = server.library("笔记").await;
    let source = server.join("陈", markio_server::Role::Editor).await.library(&id);
    let version = source.write(&p("README.md"), "大\n".into(), Expect::Absent).await.unwrap().version;
    assert_eq!(code(source.write(&p("readme.md"), "小\n".into(), Expect::Absent).await), Code::Conflict);
    let moved = source.rename(&p("README.md"), &p("Readme.md"), &version).await.unwrap();
    assert_eq!(moved.version, version);
    assert_eq!(paths(&source).await, ["Readme.md"]);
}

#[tokio::test]
async fn 同一次写入重发几遍都一样() {
    let server = Running::start().await;
    let (id, _) = server.library("笔记").await;
    let source = server.join("陈", markio_server::Role::Editor).await.library(&id);
    let first = source.write(&p("a.md"), "一\n".into(), Expect::Absent).await.unwrap();
    assert_eq!(source.write(&p("a.md"), "一\n".into(), Expect::Absent).await.unwrap(), first);
    let next = source.write(&p("a.md"), "二\n".into(), Expect::Version(&first.version)).await.unwrap();
    assert_eq!(source.write(&p("a.md"), "二\n".into(), Expect::Version(&first.version)).await.unwrap(), next);
    source.rename(&p("a.md"), &p("b.md"), &next.version).await.unwrap();
    assert!(source.rename(&p("a.md"), &p("b.md"), &next.version).await.is_ok());
    let history = {
        let library = &server.inside.libraries.all()[0];
        let doc = first.id.clone().unwrap().parse().unwrap();
        library.history(doc).await.unwrap()
    };
    assert_eq!(history.len(), 4, "新建、修改、改名的一删一增，没有多余的");
    let _: (Bytes, Version) = {
        let got = source.read(&p("b.md")).await.unwrap();
        (got.bytes, got.version)
    };
}
