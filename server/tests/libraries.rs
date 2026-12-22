//! 库里丢东西的几种情形：一大批文件不见了由谁说了算，覆盖和删除以后旧的还找不找得回。

#![allow(clippy::unwrap_used, clippy::expect_used, clippy::panic)]

mod common;

use std::fs;
use std::path::{Path, PathBuf};
use std::sync::Arc;

use common::{In, inside, inside_at};
use markio_base::ManualClock;
use markio_server::Role;
use reqwest::{Method, StatusCode};
use serde_json::{Value, json};

const DAY: i64 = 24 * 60 * 60 * 1000;

/// 不是文字的内容，历史里不留。
fn picture(n: u8) -> Vec<u8> {
    let mut bytes = b"\x89PNG\r\n\x1a\n\xff\xfe".to_vec();
    bytes.extend([n; 100]);
    bytes
}

/// 开着一个库的一位成员。
struct Shelf<'a> {
    home: &'a In,
    key: String,
    id: String,
    /// 它在磁盘上的位置。
    folder: PathBuf,
}

impl<'a> Shelf<'a> {
    async fn new(home: &'a In, data: &Path, key: &str, private: bool) -> Self {
        let form = json!({"name": "资料", "private": private});
        let id = home.host.post("/api/libraries", key, form).await["id"].as_str().unwrap().to_owned();
        // 新建的库都在这里，每个测试只有一个。
        let folder = fs::read_dir(data.join("libraries")).unwrap().next().unwrap().unwrap().path();
        Self { home, key: key.to_owned(), id, folder }
    }

    async fn call(&self, method: Method, rest: &str, key: &str) -> (u16, Value) {
        let path = format!("/api/libraries/{}/{rest}", self.id);
        let (status, got) = self.home.host.call(method, &path, key, None).await;
        (status.as_u16(), got)
    }

    /// 写入。`over` 是手里那一版的哈希，没有就是新建。
    async fn put(&self, path: &str, bytes: Vec<u8>, over: Option<&str>) -> (StatusCode, Value) {
        let at = format!("{}/api/libraries/{}/files/{path}", self.home.host.address, self.id);
        let request = self.home.host.client.put(at).bearer_auth(&self.key).body(bytes);
        let request = match over {
            Some(hash) => request.header("if-match", format!("\"{hash}\"")),
            None => request.header("if-none-match", "*"),
        };
        let reply = request.send().await.unwrap();
        (reply.status(), reply.json().await.unwrap())
    }

    async fn put_well(&self, path: &str, bytes: Vec<u8>, over: Option<&str>) -> String {
        let (status, got) = self.put(path, bytes, over).await;
        assert!(status.is_success(), "{path}：{status} {got}");
        got["hash"].as_str().unwrap().to_owned()
    }

    async fn get(&self, path: &str) -> Vec<u8> {
        let at = format!("{}/api/libraries/{}/files/{path}", self.home.host.address, self.id);
        let reply = self.home.host.client.get(at).bearer_auth(&self.key).send().await.unwrap();
        assert_eq!(reply.status(), 200);
        reply.bytes().await.unwrap().to_vec()
    }

    async fn delete(&self, path: &str, hash: &str) -> StatusCode {
        let at = format!("{}/api/libraries/{}/files/{path}", self.home.host.address, self.id);
        let request = self.home.host.client.delete(at).bearer_auth(&self.key);
        request.header("if-match", format!("\"{hash}\"")).send().await.unwrap().status()
    }
}

/// 回收站里现在有什么：去掉按时间分的那一格，剩下原来的路径和内容。
fn in_trash(data: &Path, library: &str) -> Vec<(String, Vec<u8>)> {
    let slots = fs::read_dir(data.join("trash").join(library)).into_iter().flatten().map(|s| s.unwrap().path());
    let mut found = vec![];
    for slot in slots {
        let mut folders = vec![slot.clone()];
        while let Some(folder) = folders.pop() {
            for item in fs::read_dir(folder).unwrap().map(|i| i.unwrap().path()) {
                if item.is_dir() {
                    folders.push(item);
                } else {
                    let path = item.strip_prefix(&slot).unwrap().to_str().unwrap().to_owned();
                    found.push((path, fs::read(&item).unwrap()));
                }
            }
        }
    }
    found.sort();
    found
}

/// 放四篇进去，再绕过服务端拿走三篇。
async fn lose_most(shelf: &Shelf<'_>) {
    for i in 0..4 {
        shelf.put_well(&format!("{i}.md"), format!("第 {i} 篇\n").into(), None).await;
    }
    for i in 1..4 {
        fs::remove_file(shelf.folder.join(format!("{i}.md"))).unwrap();
    }
    let (_, health) = shelf.call(Method::POST, "scan", &shelf.key).await;
    assert_eq!((&health["complete"], health["missing"].as_array().unwrap().len()), (&json!(false), 3), "{health}");
}

#[tokio::test]
async fn 共用的库少了一大批_只有管理员能确认() {
    let data = tempfile::tempdir().unwrap();
    let home = inside(data.path()).await;
    let (editor, reader) = (home.join("林", Role::Editor).await, home.join("读者", Role::Reader).await);
    let shelf = Shelf::new(&home, data.path(), &home.admin, false).await;
    lose_most(&shelf).await;
    let shelf = Shelf { key: editor.clone(), ..shelf };
    let (status, got) = shelf.put("新.md", "新\n".into(), None).await;
    let message = got["error"]["message"].as_str().unwrap();
    assert!(status == 503 && message.contains("等管理员确认"), "{status} {message}");

    for key in [&editor, &reader] {
        let (status, got) = shelf.call(Method::POST, "missing/accept", key).await;
        assert_eq!((status, &got["error"]["message"]), (403, &json!("共用的库要由管理员确认")));
    }
    assert_eq!(shelf.call(Method::POST, "missing/accept", "mt_made-up").await.0, 401);
    let (_, health) = shelf.call(Method::GET, "health", &reader).await;
    assert_eq!(health["missing"].as_array().unwrap().len(), 3, "不够格的人点了不算");

    assert_eq!(shelf.call(Method::POST, "missing/accept", &home.admin).await, (200, json!({"removed": 3})));
    let (_, all) = shelf.call(Method::GET, "entries", &reader).await;
    let paths: Vec<&str> = all["changes"].as_array().unwrap().iter().map(|c| c["path"].as_str().unwrap()).collect();
    assert_eq!((&all["complete"], paths), (&json!(true), vec!["0.md"]));
    assert_eq!(shelf.call(Method::POST, "missing/accept", &home.admin).await, (200, json!({"removed": 0})));
    shelf.put_well("新.md", "新\n".into(), None).await;
}

#[tokio::test]
async fn 私人的库少了一大批_由主人自己确认() {
    let data = tempfile::tempdir().unwrap();
    let home = inside(data.path()).await;
    // 他在共用的库里只能看，自己的库还是自己说了算。
    let owner = home.join("林", Role::Reader).await;
    let shelf = Shelf::new(&home, data.path(), &owner, true).await;
    lose_most(&shelf).await;
    let (status, got) = shelf.put("新.md", "新\n".into(), None).await;
    let message = got["error"]["message"].as_str().unwrap();
    assert!(status == 503 && message.contains("等你确认"), "{status} {message}");

    let (status, got) = shelf.call(Method::POST, "missing/accept", &home.admin).await;
    assert_eq!((status, &got["error"]["message"]), (404, &json!("没有这个库")), "管理员也不该知道有这个库");
    assert_eq!(shelf.call(Method::POST, "missing/accept", &owner).await, (200, json!({"removed": 3})));
}

#[tokio::test]
async fn 确认的时候盘又不见了_就还是等着确认() {
    let data = tempfile::tempdir().unwrap();
    let home = inside(data.path()).await;
    let shelf = Shelf::new(&home, data.path(), &home.admin, false).await;
    lose_most(&shelf).await;
    let away = data.path().join("拔掉的盘");
    fs::rename(&shelf.folder, &away).unwrap();
    assert_eq!(shelf.call(Method::POST, "missing/accept", &home.admin).await.0, 503);
    let (_, health) = shelf.call(Method::GET, "health", &home.admin).await;
    assert_eq!((&health["complete"], health["missing"].as_array().unwrap().len()), (&json!(false), 3));

    // 接回来的时候，有一篇其实还在。
    fs::rename(&away, &shelf.folder).unwrap();
    fs::write(shelf.folder.join("1.md"), "第 1 篇\n").unwrap();
    assert_eq!(shelf.call(Method::POST, "missing/accept", &home.admin).await, (200, json!({"removed": 2})));
    assert_eq!(shelf.get("1.md").await, "第 1 篇\n".as_bytes());
}

#[tokio::test]
async fn 覆盖和删掉的附件都在回收站里() {
    let data = tempfile::tempdir().unwrap();
    let home = inside(data.path()).await;
    let shelf = Shelf::new(&home, data.path(), &home.admin, false).await;
    let one = shelf.put_well("图/封面.png", picture(1), None).await;
    let two = shelf.put_well("图/封面.png", picture(2), Some(&one)).await;
    let three = shelf.put_well("图/封面.png", picture(3), Some(&two)).await;
    let place = "图/封面.png".to_owned();
    let expected = vec![(place.clone(), picture(1)), (place.clone(), picture(2))];
    assert_eq!(in_trash(data.path(), &shelf.id), expected, "两次覆盖，两份旧的");
    assert_eq!(shelf.get("图/封面.png").await, picture(3));

    // 上次写成了但对方没收到回应，又发了一遍，不会多留一份。手里那一版不对的也写不进来。
    shelf.put_well("图/封面.png", picture(3), Some(&two)).await;
    assert_eq!(shelf.put("图/封面.png", picture(4), Some(&one)).await.0, 409);
    assert_eq!(in_trash(data.path(), &shelf.id), expected);

    assert_eq!(shelf.delete("图/封面.png", &three).await, 204);
    let all = vec![(place.clone(), picture(1)), (place.clone(), picture(2)), (place, picture(3))];
    assert_eq!(in_trash(data.path(), &shelf.id), all);
}

#[tokio::test]
async fn 文字的旧版本在历史里_太长的才进回收站() {
    let data = tempfile::tempdir().unwrap();
    let home = inside(data.path()).await;
    let shelf = Shelf::new(&home, data.path(), &home.admin, false).await;
    let old = shelf.put_well("a.md", "旧的\n".into(), None).await;
    let (_, change) = shelf.put("a.md", "新的\n".into(), Some(&old)).await;
    assert_eq!(in_trash(data.path(), &shelf.id), vec![]);
    let (_, history) =
        shelf.call(Method::GET, &format!("docs/{}/history", change["doc"].as_str().unwrap()), &home.admin).await;
    let kept: Vec<&Value> = history.as_array().unwrap().iter().map(|r| &r["kept"]).collect();
    assert_eq!(kept, [&json!(true), &json!(true)]);

    let long = "很长的一篇。".repeat(300_000);
    assert!(long.len() > 4 * 1024 * 1024);
    let hash = shelf.put_well("长.md", long.clone().into(), None).await;
    shelf.put_well("长.md", "改短了\n".into(), Some(&hash)).await;
    assert_eq!(in_trash(data.path(), &shelf.id), vec![("长.md".to_owned(), long.into_bytes())]);
}

#[tokio::test]
async fn 旧的放不进回收站就不覆盖() {
    let data = tempfile::tempdir().unwrap();
    let home = inside(data.path()).await;
    let shelf = Shelf::new(&home, data.path(), &home.admin, false).await;
    let old = shelf.put_well("封面.png", picture(1), None).await;
    // 回收站的位置上有个文件，什么都放不进去。
    fs::create_dir_all(data.path().join("trash")).unwrap();
    let blocked = data.path().join("trash").join(&shelf.id);
    fs::write(&blocked, "占着").unwrap();
    let (status, got) = shelf.put("封面.png", picture(2), Some(&old)).await;
    assert_eq!((status.as_u16(), &got["error"]["code"]), (500, &json!("io")), "{got}");
    assert!(!got.to_string().contains(data.path().to_str().unwrap()), "说明里不带服务器上的路径");
    assert_eq!(shelf.get("封面.png").await, picture(1), "旧的还在原处");

    // 腾出位置以后，同一次写入再发一遍就成了。
    fs::remove_file(&blocked).unwrap();
    shelf.put_well("封面.png", picture(2), Some(&old)).await;
    assert_eq!(in_trash(data.path(), &shelf.id), vec![("封面.png".to_owned(), picture(1))]);
}

#[tokio::test]
#[cfg(unix)]
async fn 新的没写成_旧的不动也不多留() {
    use std::os::unix::fs::PermissionsExt;
    let data = tempfile::tempdir().unwrap();
    let home = inside(data.path()).await;
    let shelf = Shelf::new(&home, data.path(), &home.admin, false).await;
    let old = shelf.put_well("图/封面.png", picture(1), None).await;
    let folder = shelf.folder.join("图");
    let allow = |mode| fs::set_permissions(&folder, fs::Permissions::from_mode(mode)).unwrap();
    allow(0o555);
    // 用系统管理员的身份跑测试时权限拦不住，这一段试不出来，跳过。
    if fs::write(folder.join("试"), "").is_err() {
        for _ in 0..3 {
            assert!(!shelf.put("图/封面.png", picture(2), Some(&old)).await.0.is_success());
        }
        assert_eq!(in_trash(data.path(), &shelf.id), vec![], "旧的好好地在原处，反复重试不该越留越多");
        assert_eq!(shelf.get("图/封面.png").await, picture(1));
    }
    allow(0o755);
    shelf.put_well("图/封面.png", picture(2), Some(&old)).await;
    assert_eq!(in_trash(data.path(), &shelf.id), vec![("图/封面.png".to_owned(), picture(1))]);
}

#[tokio::test]
async fn 历史从被换下来那天算起留一年() {
    let (data, clock) = (tempfile::tempdir().unwrap(), ManualClock::at(1_800_000_000_000));
    let home = inside_at(data.path(), Arc::new(clock.clone())).await;
    let shelf = Shelf::new(&home, data.path(), &home.admin, false).await;
    let (_, first) = shelf.put("a.md", "三年前写的\n".into(), None).await;
    clock.advance(3 * 365 * DAY);
    // 闲置太久，要重新登录。
    let form = json!({"name": "陈", "password": "测试用的一串够长的密码", "device": "测试"});
    let key = home.host.post("/api/login", "", form).await["token"].as_str().unwrap().to_owned();
    let shelf = Shelf { key, ..shelf };
    shelf.put_well("a.md", "改坏了\n".into(), first["hash"].as_str()).await;

    let library = &home.inside.libraries.all()[0];
    let now = || markio_base::Clock::now_ms(&clock);
    let old = format!("revisions/{}", first["rev"]);
    library.sweep(now() - 365 * DAY).await.unwrap();
    assert_eq!(shelf.call(Method::GET, &old, &shelf.key).await.0, 200, "今天才被换下来，不能马上就清掉");
    clock.advance(365 * DAY);
    library.sweep(now() - 365 * DAY).await.unwrap();
    assert_eq!(library.history(first["doc"].as_str().unwrap().parse().unwrap()).await.unwrap().len(), 2);
    clock.advance(1);
    library.sweep(now() - 365 * DAY).await.unwrap();
    let left = library.history(first["doc"].as_str().unwrap().parse().unwrap()).await.unwrap();
    assert_eq!(left.len(), 1, "满一年就清掉，现在的这一版一直留着");
}
