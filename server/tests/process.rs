//! 真的起进程：里面带起外面，外面倒了会扶起来，里面停了外面跟着停，外面被关在自己的
//! 数据目录里。

#![allow(clippy::unwrap_used, clippy::expect_used, clippy::panic)]
#![cfg(unix)]

use std::io::{BufRead, BufReader};
use std::path::Path;
use std::process::{Child, ChildStdout, Command, Stdio};
use std::time::{Duration, Instant};

use reqwest::Client;
use serde_json::{Value, json};

struct Running {
    child: Child,
    out: BufReader<ChildStdout>,
}

impl Drop for Running {
    fn drop(&mut self) {
        let _ = self.child.kill();
        let _ = self.child.wait();
    }
}

impl Running {
    fn start(args: &[&str], data: &Path) -> Self {
        let mut child = Command::new(env!("CARGO_BIN_EXE_markio-server"))
            .args(args)
            .arg("--data")
            .arg(data)
            .stdout(Stdio::piped())
            .stderr(Stdio::null())
            .spawn()
            .unwrap();
        let out = BufReader::new(child.stdout.take().unwrap());
        Self { child, out }
    }

    /// 下一行里冒号后面或者 `在 ` 后面的那一段。
    fn line(&mut self) -> String {
        let mut line = String::new();
        self.out.read_line(&mut line).unwrap();
        line.trim().rsplit([' ', '：']).next().unwrap().to_owned()
    }
}

fn free_port() -> u16 {
    std::net::TcpListener::bind("127.0.0.1:0").unwrap().local_addr().unwrap().port()
}

/// 子进程里正在跑的那一个。
fn child_of(parent: u32) -> Option<u32> {
    let text = std::fs::read_to_string(format!("/proc/{parent}/task/{parent}/children")).ok();
    // 起它的可能是任何一个线程，全部看一遍。
    let tasks = std::fs::read_dir(format!("/proc/{parent}/task")).ok()?;
    let all = tasks.flatten().filter_map(|t| std::fs::read_to_string(t.path().join("children")).ok());
    text.into_iter()
        .chain(all)
        .flat_map(|t| t.split_whitespace().map(str::to_owned).collect::<Vec<_>>())
        .next()?
        .parse()
        .ok()
}

async fn until<T, F: Future<Output = Option<T>>>(what: &str, look: impl Fn() -> F) -> T {
    let started = Instant::now();
    while started.elapsed() < Duration::from_secs(20) {
        if let Some(found) = look().await {
            return found;
        }
        tokio::time::sleep(Duration::from_millis(50)).await;
    }
    panic!("等了二十秒还没有：{what}");
}

async fn site(client: &Client, port: u16) -> Option<Value> {
    client.get(format!("http://127.0.0.1:{port}/api/site")).send().await.ok()?.json().await.ok()
}

#[tokio::test]
#[cfg(target_os = "linux")]
async fn 一条命令两个进程倒了扶起来停了一起停() {
    let (data, port, client) = (tempfile::tempdir().unwrap(), free_port(), Client::new());
    let at = format!("127.0.0.1:{port}");
    let mut inside = Running::start(&["serve", "--listen", "127.0.0.1:0", "--outside", &at], data.path());
    let (home, code) = (inside.line(), inside.line());
    let form = json!({"code": code, "name": "陈", "password": "测试用的一串够长的密码", "device": "测试"});
    let welcome: Value =
        client.post(format!("{home}/api/join")).json(&form).send().await.unwrap().json().await.unwrap();
    let token = welcome["token"].as_str().unwrap();

    let rename = json!({"name": "帮我看看", "theme": "blueprint", "locale": "zh-Hans", "widget_on": []});
    let changed = client.put(format!("{home}/api/site")).bearer_auth(token).json(&rename).send().await.unwrap();
    assert_eq!(changed.status(), 204);
    let renamed = || async { site(&client, port).await.filter(|s| s["name"] == "帮我看看").map(drop) };
    until("外面起来了而且接上了", renamed).await;

    let first = child_of(inside.child.id()).unwrap();
    let kill = Command::new("kill").args(["-9", &first.to_string()]).status().unwrap();
    assert!(kill.success());
    until("倒了以后换了一个新的进程", || async {
        child_of(inside.child.id()).filter(|p| *p != first).map(drop)
    })
    .await;
    until("还是原来的内容", renamed).await;

    // 正常停掉里面，外面不能变成没人管的进程。
    let second = child_of(inside.child.id()).unwrap();
    Command::new("kill").arg(inside.child.id().to_string()).status().unwrap();
    let started = Instant::now();
    while inside.child.try_wait().unwrap().is_none() {
        assert!(started.elapsed() < Duration::from_secs(15), "里面停不下来");
        std::thread::sleep(Duration::from_millis(50));
    }
    until("外面也停了", || async { (!Path::new(&format!("/proc/{second}")).exists()).then_some(()) }).await;
}

#[tokio::test]
#[cfg(target_os = "linux")]
async fn 里面被强行杀掉外面也不会留下() {
    let (data, port) = (tempfile::tempdir().unwrap(), free_port());
    let at = format!("127.0.0.1:{port}");
    let mut inside = Running::start(&["serve", "--listen", "127.0.0.1:0", "--outside", &at], data.path());
    inside.line();
    let client = Client::new();
    until("外面起来了", || async { site(&client, port).await.map(drop) }).await;
    let child = child_of(inside.child.id()).unwrap();
    inside.child.kill().unwrap();
    inside.child.wait().unwrap();
    until("外面也停了", || async { (!Path::new(&format!("/proc/{child}")).exists()).then_some(()) }).await;
}

/// 开着网页的人一直连着等消息，不会自己断开。
#[tokio::test]
async fn 有人连着听的时候也停得下来() {
    let data = tempfile::tempdir().unwrap();
    let mut inside = Running::start(&["serve", "--listen", "127.0.0.1:0"], data.path());
    let (home, code) = (inside.line(), inside.line());
    let client = Client::new();
    let form = json!({"code": code, "name": "陈", "password": "测试用的一串够长的密码", "device": "测试"});
    let welcome: Value =
        client.post(format!("{home}/api/join")).json(&form).send().await.unwrap().json().await.unwrap();
    let token = welcome["token"].as_str().unwrap();
    let mut events = client.get(format!("{home}/api/events")).bearer_auth(token).send().await.unwrap();
    assert!(events.chunk().await.unwrap().is_some(), "连上了");

    Command::new("kill").arg(inside.child.id().to_string()).status().unwrap();
    let started = Instant::now();
    while inside.child.try_wait().unwrap().is_none() {
        assert!(started.elapsed() < Duration::from_secs(9), "停不下来，最后只能被强行杀掉");
        tokio::time::sleep(Duration::from_millis(50)).await;
    }
    assert!(inside.child.wait().unwrap().success(), "是自己停下的");
}

/// 别的测试自己起后台任务，这里看真的启动时有没有起。
#[tokio::test]
async fn 启动以后就在看哪些文档想公开() {
    let data = tempfile::tempdir().unwrap();
    let mut inside = Running::start(&["serve", "--listen", "127.0.0.1:0"], data.path());
    let (home, code) = (inside.line(), inside.line());
    let client = Client::new();
    let form = json!({"code": code, "name": "陈", "password": "测试用的一串够长的密码", "device": "测试"});
    let welcome: Value =
        client.post(format!("{home}/api/join")).json(&form).send().await.unwrap().json().await.unwrap();
    let token = welcome["token"].as_str().unwrap();
    let request = client.post(format!("{home}/api/libraries")).bearer_auth(token).json(&json!({"name": "资料"}));
    let library: Value = request.send().await.unwrap().json().await.unwrap();
    let path = format!("{home}/api/libraries/{}/files/a.md", library["id"].as_str().unwrap());
    let request = client.put(path).bearer_auth(token).header("if-none-match", "*");
    let put = request.body("---\npublish: true\nslug: hello\n---\n你好\n").send().await.unwrap();
    assert!(put.status().is_success());
    let list = async || -> Value {
        client.get(format!("{home}/api/articles")).bearer_auth(token).send().await.unwrap().json().await.unwrap()
    };
    until("清单里有了", || async { (list().await[0]["slug"] == "hello").then_some(()) }).await;
}

#[tokio::test]
async fn 单独起外面第一次给连接码以后不再给() {
    let data = tempfile::tempdir().unwrap();
    let mut outside = Running::start(&["outside", "--listen", "127.0.0.1:0"], data.path());
    let (address, code) = (outside.line(), outside.line());
    assert!(code.starts_with("ml_"), "{code}");
    let client = Client::new();
    let ask = |address: String, code: String| {
        let request = client.get(format!("{address}/link/site")).bearer_auth(code);
        async move { request.send().await.unwrap().status().as_u16() }
    };
    assert_eq!(ask(address.clone(), code.clone()).await, 200);
    drop(outside);

    let mut outside = Running::start(&["outside", "--listen", "127.0.0.1:0", "--new-code"], data.path());
    let (address, new) = (outside.line(), outside.line());
    assert_eq!(ask(address.clone(), code).await, 401, "旧的马上失效");
    assert_eq!(ask(address, new).await, 200);
}

/// 规则只管调用它的线程，所以放在单独的线程里试。
#[test]
#[cfg(target_os = "linux")]
fn 关起来以后碰不到别处也连不出去() {
    let (own, other) = (tempfile::tempdir().unwrap(), tempfile::tempdir().unwrap());
    std::fs::write(other.path().join("内部.md"), "金丝雀").unwrap();
    let listener = std::net::TcpListener::bind("127.0.0.1:0").unwrap();
    let at = listener.local_addr().unwrap();
    let (mine, secret) = (own.path().to_owned(), other.path().join("内部.md"));
    std::thread::spawn(move || {
        assert_eq!(std::fs::read_to_string(&secret).unwrap(), "金丝雀");
        std::net::TcpStream::connect(at).unwrap();
        let full = markio_server::confine(&mine).unwrap();
        assert!(std::fs::read(&secret).is_err(), "还读得到内部文档");
        assert!(std::fs::read_dir(secret.parent().unwrap()).is_err());
        std::fs::write(mine.join("a"), "自己的照常能写").unwrap();
        assert_eq!(std::fs::read_to_string(mine.join("a")).unwrap(), "自己的照常能写");
        if full {
            assert!(std::net::TcpStream::connect(at).is_err(), "还连得出去");
        }
    })
    .join()
    .unwrap();
}
