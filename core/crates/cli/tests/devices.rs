//! 真的多台设备。
//!
//! 每台设备是一个独立的 `markio` 进程，各有各的文件夹；服务端也是独立进程。中间
//! 的网络随时会断，设备和服务端都会被强行结束再起来，还有人绕过服务端直接改它
//! 磁盘上的文件。最后所有文件夹要逐字节一样，没有被人删掉的字一个都不能少。
//!
//! 对面还可以换成一台只会 WebDAV 的 NAS：写入时不核对版本，上传断了会留下前半截。
//!
//! 先 `cargo build -p markio-server`。更久：`MARKIO_DEVICE_ROUNDS=200 cargo test -p markio-cli --test devices`

#![allow(clippy::unwrap_used, clippy::expect_used, clippy::panic)]

use std::collections::{BTreeMap, BTreeSet};
use std::fs;
use std::path::{Path, PathBuf};
use std::process::Stdio;
use std::sync::Arc;
use std::sync::atomic::{AtomicU32, Ordering};
use std::time::{Duration, Instant};

use markio_ink::{Color, Drawing, Point, Stroke, StrokeId, Tool};
use rand::rngs::StdRng;
use rand::{RngExt, SeedableRng};
use tokio::io::{AsyncBufReadExt, AsyncReadExt, AsyncWriteExt, BufReader};
use tokio::net::{TcpListener, TcpStream};
use tokio::process::{Child, Command};

#[allow(dead_code)]
#[path = "../../sources/tests/webdav/server.rs"]
mod dav;
#[allow(dead_code)]
#[path = "../../sources/tests/support/http.rs"]
mod http;

const PASSWORD: &str = "correct horse battery";
const NAMES: &[&str] =
    &["茶.md", "读书/水经注.md", "网络/旁路由.md", "日记/12-22.md", "a b/c+d#e%20f.md", "图/草图.svg", "清单.md"];
/// 几台设备会同时在这一张上写。
const INK: &str = "手写/一张.svg";

fn server_program() -> PathBuf {
    let program = Path::new(env!("CARGO_BIN_EXE_markio")).with_file_name("markio-server");
    assert!(program.exists(), "先运行 cargo build -p markio-server");
    program
}

struct Server {
    data: PathBuf,
    port: u16,
    child: Child,
    invite: Option<String>,
}

impl Server {
    async fn start(data: PathBuf, port: u16) -> Self {
        let mut child = Command::new(server_program())
            .args(["serve", "--scan-seconds", "5", "--listen", &format!("127.0.0.1:{port}"), "--data"])
            .arg(&data)
            .env("MARKIO_LOG", "error")
            .stdout(Stdio::piped())
            .kill_on_drop(true)
            .spawn()
            .unwrap();
        let mut lines = BufReader::new(child.stdout.take().unwrap()).lines();
        let ready = lines.next_line().await.unwrap().expect("服务端没起来");
        let port = ready.rsplit(':').next().unwrap().parse().unwrap();
        let line = tokio::time::timeout(Duration::from_millis(500), lines.next_line()).await;
        let invite = line.ok().and_then(|l| l.unwrap()).and_then(|l| l.rsplit('：').next().map(str::to_owned));
        Self { data, port, child, invite }
    }

    /// 像断电那样停掉，再从同一份数据起来。
    async fn crash_and_restart(&mut self) {
        self.child.kill().await.unwrap();
        *self = Self::start(self.data.clone(), self.port).await;
    }
}

/// 设备和服务端之间的网络。`trouble` 是每条连接出事的百分比。
async fn bad_network(server: u16, trouble: Arc<AtomicU32>, mut rng: StdRng) -> u16 {
    let listener = TcpListener::bind("127.0.0.1:0").await.unwrap();
    let port = listener.local_addr().unwrap().port();
    tokio::spawn(async move {
        while let Ok((device, _)) = listener.accept().await {
            let broken = rng.random_ratio(trouble.load(Ordering::Relaxed).min(100), 100);
            // 断在请求途中，或者请求到了、回应没到。
            let (up, down) = match (broken, rng.random_ratio(1, 2)) {
                (false, _) => (usize::MAX, usize::MAX),
                (true, true) => (rng.random_range(0..600), usize::MAX),
                (true, false) => (usize::MAX, rng.random_range(0..400)),
            };
            tokio::spawn(async move {
                let Ok(server) = TcpStream::connect(("127.0.0.1", server)).await else { return };
                let ((device_in, device_out), (server_in, server_out)) = (device.into_split(), server.into_split());
                tokio::select! {
                    () = carry(device_in, server_out, up) => {}
                    () = carry(server_in, device_out, down) => {}
                }
            });
        }
    });
    port
}

/// 搬够了就断。正常读完时不算断，继续等另一个方向。
async fn carry(mut from: impl AsyncReadExt + Unpin, mut to: impl AsyncWriteExt + Unpin, mut allow: usize) {
    let mut chunk = [0; 4096];
    loop {
        match from.read(&mut chunk).await {
            Ok(0) => {
                let _ = to.shutdown().await;
                return std::future::pending().await;
            }
            Ok(n) if n <= allow && to.write_all(&chunk[..n]).await.is_ok() => allow -= n,
            Ok(n) => {
                let _ = to.write_all(&chunk[..n.min(allow)]).await;
                return;
            }
            Err(_) => return,
        }
    }
}

struct Device {
    name: String,
    folder: PathBuf,
    home: PathBuf,
}

impl Device {
    fn command(&self, what: &str) -> Command {
        let mut command = Command::new(env!("CARGO_BIN_EXE_markio"));
        command.arg(what).arg(&self.folder).arg("--home").arg(&self.home);
        command.stdin(Stdio::null()).stdout(Stdio::piped()).stderr(Stdio::piped()).kill_on_drop(true);
        command
    }

    async fn connect(&self, port: u16, code: Option<&str>, name: &str) {
        let server = format!("http://127.0.0.1:{port}");
        let mut args = vec!["--server", &server, "--name", name];
        args.extend(code.map(|c| ["--code", c]).into_iter().flatten());
        self.connect_to(&args, PASSWORD).await;
    }

    async fn connect_to(&self, args: &[&str], password: &str) {
        let mut command = self.command("connect");
        command.args(["--device", &self.name]).args(args);
        let mut child = command.stdin(Stdio::piped()).spawn().unwrap();
        child.stdin.take().unwrap().write_all(format!("{password}\n").as_bytes()).await.unwrap();
        let output = child.wait_with_output().await.unwrap();
        assert!(output.status.success(), "{}", String::from_utf8_lossy(&output.stderr));
    }

    /// 同步一次。给了时限就到点强行结束，相当于应用被系统杀掉。
    async fn sync(&self, kill_after: Option<Duration>) -> Option<(i32, String)> {
        let run = self.command("sync").output();
        let output = match kill_after {
            Some(limit) => tokio::time::timeout(limit, run).await.ok()?.unwrap(),
            None => run.await.unwrap(),
        };
        let said = String::from_utf8_lossy(&output.stdout).into_owned() + &String::from_utf8_lossy(&output.stderr);
        Some((output.status.code().unwrap_or(-1), said))
    }

    async fn approve(&self) {
        self.command("approve").output().await.unwrap();
    }
}

struct World {
    rng: StdRng,
    alive: BTreeSet<String>,
    next: usize,
}

impl World {
    fn token(&mut self) -> String {
        self.next += 1;
        let token = format!("〔{}〕", self.next);
        self.alive.insert(token.clone());
        token
    }

    fn forget(&mut self, before: &str, after: &str) {
        for gone in tokens(before).difference(&tokens(after)) {
            self.alive.remove(gone);
        }
    }

    /// 有人在某个文件夹里随手改点什么。
    fn edit(&mut self, folder: &Path) {
        if self.rng.random_ratio(1, 5) {
            return self.draw(&folder.join(INK));
        }
        let name = NAMES[self.rng.random_range(0..NAMES.len())];
        let file = folder.join(name);
        let roll = self.rng.random_range(0..100);
        let Ok(old) = fs::read_to_string(&file) else {
            let have: Vec<_> = tree(folder).into_keys().filter(|name| !name.starts_with("手写/")).collect();
            fs::create_dir_all(file.parent().unwrap()).unwrap();
            if roll < 30 && !have.is_empty() {
                fs::rename(folder.join(&have[self.rng.random_range(0..have.len())]), &file).unwrap();
            } else {
                let body: String =
                    (0..self.rng.random_range(1..5)).map(|_| format!("\n第 {} 段\n", self.token())).collect();
                fs::write(&file, format!("# 标题\n{body}")).unwrap();
            }
            return;
        };
        if roll < 7 {
            fs::remove_file(&file).unwrap();
            return self.forget(&old, "");
        }
        let mut lines: Vec<String> = old.split_inclusive('\n').map(str::to_owned).collect();
        let at = self.rng.random_range(0..=lines.len());
        match roll {
            7..65 => {
                let line = format!("新行 {}\n", self.token());
                lines.insert(at, line);
            }
            65..88 if at < lines.len() => lines[at] = format!("改行 {}\n", self.token()),
            _ if at < lines.len() => drop(lines.remove(at)),
            _ => lines.push(format!("末尾 {}\n", self.token())),
        }
        let new = lines.concat();
        self.forget(&old, &new);
        save(&file, &new);
    }

    /// 在手写块上添一笔，或者擦掉一笔，偶尔整张删掉。
    fn draw(&mut self, file: &Path) {
        let old = fs::read_to_string(file).unwrap_or_default();
        let mut drawing = Drawing::from_svg(old.as_bytes()).unwrap_or_else(|_| Drawing::new(300.0, 200.0, 153.0));
        let roll = self.rng.random_range(0..100);
        if roll < 5 && !old.is_empty() {
            fs::remove_file(file).unwrap();
            return self.forget(&old, "");
        }
        if roll < 25 && !drawing.strokes.is_empty() {
            let id = drawing.strokes[self.rng.random_range(0..drawing.strokes.len())].id;
            drawing.remove(id).unwrap();
        } else {
            let (x, y) = (self.rng.random_range(0.0..200.0), self.rng.random_range(0.0..150.0));
            let points = (0..12).map(|i| Point::at(x + i as f32 * 7.0, y + (i % 3) as f32 * 9.0, i * 8)).collect();
            let id = StrokeId::generate();
            drawing.add(Stroke { id, tool: Tool::Pen, color: Color::Ink, width: 2.0, points });
            self.next += 1;
            self.alive.insert(id.to_string());
        }
        let new = drawing.to_svg().unwrap();
        self.forget(&old, &new);
        fs::create_dir_all(file.parent().unwrap()).unwrap();
        save(file, &new);
    }
}

/// 和真的编辑器一样，先写临时文件再换上去。
fn save(file: &Path, text: &str) {
    let temp = file.with_extension("tmp~");
    fs::write(&temp, text).unwrap();
    fs::rename(&temp, file).unwrap();
}

/// 一篇里写过的每一处，手写块是每一笔的编号。
fn tokens(text: &str) -> BTreeSet<String> {
    if let Ok(drawing) = Drawing::from_svg(text.as_bytes()) {
        return drawing.strokes.iter().map(|stroke| stroke.id.to_string()).collect();
    }
    text.split('〔').skip(1).filter_map(|s| s.split_once('〕').map(|(n, _)| format!("〔{n}〕"))).collect()
}

fn tree(folder: &Path) -> BTreeMap<String, String> {
    fn walk(root: &Path, at: &Path, out: &mut BTreeMap<String, String>) {
        for item in fs::read_dir(at).into_iter().flatten().flatten() {
            let path = item.path();
            if path.is_dir() {
                walk(root, &path, out);
            } else if !item.file_name().to_string_lossy().starts_with('.') {
                let name = path.strip_prefix(root).unwrap().to_string_lossy().into_owned();
                out.insert(name, fs::read_to_string(&path).unwrap());
            }
        }
    }
    let mut out = BTreeMap::new();
    walk(folder, folder, &mut out);
    out
}

fn setting(name: &str, default: u64) -> u64 {
    std::env::var(name).ok().and_then(|v| v.parse().ok()).unwrap_or(default)
}

/// 原件所在的那一头。
enum Far {
    Server { server: Box<Server>, disk: PathBuf },
    Nas(dav::Dav),
}

impl Far {
    fn tree(&self) -> BTreeMap<String, String> {
        match self {
            Self::Server { disk, .. } => tree(disk),
            Self::Nas(nas) => {
                // 上传断在半个字上的，读出来会多一个问号。没人改它就不会写回去。
                let text = |bytes: Vec<u8>| String::from_utf8_lossy(&bytes).into_owned();
                let read = |name: String| nas.state.get(&name).map(|bytes| (name, text(bytes)));
                nas.state.names().into_iter().filter_map(read).collect()
            }
        }
    }

    /// 有人不通过我们，直接在那一头改。
    fn edit(&self, world: &mut World, spare: &Path) {
        let nas = match self {
            Self::Server { disk, .. } => return world.edit(disk),
            Self::Nas(nas) => nas,
        };
        let before = self.tree();
        let _ = fs::remove_dir_all(spare);
        for (name, text) in &before {
            fs::create_dir_all(spare.join(name).parent().unwrap()).unwrap();
            fs::write(spare.join(name), text).unwrap();
        }
        world.edit(spare);
        let after = tree(spare);
        for name in before.keys().filter(|name| !after.contains_key(*name)) {
            let delete =
                http::Request { method: "DELETE".into(), target: String::new(), headers: vec![], body: vec![] };
            assert_eq!(nas.state.dispatch(&delete, name).status, 204);
        }
        after.iter().filter(|(name, text)| before.get(*name) != Some(text)).for_each(|(name, text)| {
            nas.state.put(name, text.as_bytes());
        });
    }
}

fn devices(root: &Path) -> Vec<Device> {
    let device = |name: &&str| Device {
        name: (*name).to_owned(),
        folder: root.join(name),
        home: root.join(format!("{name}的数据")),
    };
    ["手机", "电脑", "平板", "公司"].iter().map(device).collect()
}

#[tokio::test(flavor = "multi_thread", worker_threads = 2)]
async fn 四台设备乱改乱断乱崩以后完全一致() {
    let seed = setting("MARKIO_DEVICE_SEED", 1);
    let root = tempfile::tempdir().unwrap();
    let mut server = Server::start(root.path().join("服务端"), 0).await;
    let trouble = Arc::new(AtomicU32::new(0));
    let port = bad_network(server.port, Arc::clone(&trouble), StdRng::seed_from_u64(seed + 1)).await;
    let devices = devices(root.path());
    let disk = set_up(&mut server, port, &devices).await;
    wreck(seed, &trouble, &devices, Far::Server { server: Box::new(server), disk }).await;
}

/// 多数家用 NAS 的样子：标记不可靠，写入时不核对版本，上传断了还会留下前半截。
#[tokio::test(flavor = "multi_thread", worker_threads = 2)]
async fn 四台设备连一台只会_webdav_的_nas_也一样() {
    let seed = setting("MARKIO_DEVICE_SEED", 1);
    let root = tempfile::tempdir().unwrap();
    let manner = dav::Manner {
        conditions: dav::Conditions::Ignore,
        tags: dav::Tags::Weak,
        login: dav::Login::Basic,
        ..Default::default()
    };
    let nas = dav::Dav::start(manner).await;
    let trouble = Arc::new(AtomicU32::new(0));
    let (address, port) = (nas.address(), nas.server.origin().rsplit(':').next().unwrap().parse().unwrap());
    let front = bad_network(port, Arc::clone(&trouble), StdRng::seed_from_u64(seed + 1)).await;
    let address = address.replace(&format!(":{port}/"), &format!(":{front}/"));
    let devices = devices(root.path());
    for device in &devices {
        device.connect_to(&["--webdav", &address, "--name", dav::USER], dav::PASSWORD).await;
    }
    let (state, cuts, rng) =
        (nas.state.clone(), Arc::clone(&trouble), std::sync::Mutex::new(StdRng::seed_from_u64(seed + 2)));
    nas.fault(move |request, path| {
        let mut rng = rng.lock().unwrap();
        if request.method != "PUT" || !rng.random_ratio(cuts.load(Ordering::Relaxed).min(100), 200) {
            return None;
        }
        state.put(path, &request.body[..rng.random_range(0..=request.body.len())]);
        Some(http::Response::hang_up())
    });
    wreck(seed, &trouble, &devices, Far::Nas(nas)).await;
}

async fn wreck(seed: u64, trouble: &AtomicU32, devices: &[Device], mut far: Far) {
    let rounds = setting("MARKIO_DEVICE_ROUNDS", 25);
    let mut world = World { rng: StdRng::seed_from_u64(seed), alive: BTreeSet::new(), next: 0 };
    let spare = devices[0].folder.with_file_name("那一头");
    for round in 0..rounds {
        for _ in 0..world.rng.random_range(1..6) {
            // 偶尔有人直接在那一头改。
            let who = world.rng.random_range(0..devices.len() * 4 + 1);
            match devices.get(who / 4) {
                Some(device) => world.edit(&device.folder),
                None => far.edit(&mut world, &spare),
            }
        }
        trouble.store(if world.rng.random_ratio(1, 2) { 25 } else { 0 }, Ordering::Relaxed);
        let mut jobs = vec![];
        for device in devices {
            if world.rng.random_ratio(3, 4) {
                let kill = world.rng.random_ratio(1, 4).then(|| Duration::from_millis(world.rng.random_range(5..250)));
                jobs.push(device.sync(kill));
            }
        }
        futures(jobs).await;
        if let Far::Server { server, .. } = &mut far
            && round % 6 == 5
        {
            server.crash_and_restart().await;
        }
    }

    trouble.store(0, Ordering::Relaxed);
    // 直接改磁盘的那些，等服务端自己看一遍；写到 NAS 上的，隔十秒才放心。
    tokio::time::sleep(Duration::from_secs(6)).await;
    let mut calm = 0;
    for _ in 0..60 {
        let mut quiet = true;
        for device in devices {
            let (code, said) = device.sync(None).await.unwrap();
            assert_ne!(code, 1, "网络好的时候不该失败：{said}");
            if code == 2 {
                device.approve().await;
            }
            quiet &= code == 0 && said.is_empty();
        }
        calm = if quiet { calm + 1 } else { 0 };
        if calm == 1 && matches!(far, Far::Nas(_)) {
            tokio::time::sleep(Duration::from_secs(10)).await;
        }
        if calm == 2 {
            break;
        }
    }
    assert_eq!(calm, 2, "停不下来");

    let truth = far.tree();
    for device in devices {
        assert_eq!(tree(&device.folder), truth, "{} 和那一头的不一样", device.name);
    }
    let found: BTreeSet<String> = truth.values().flat_map(|text| tokens(text)).collect();
    let lost: Vec<_> = world.alive.difference(&found).collect();
    assert!(lost.is_empty(), "丢了 {lost:?}（种子 {seed}）");
    let copies = truth.keys().filter(|n| n.contains("冲突")).count();
    let strokes = truth.iter().filter(|(name, _)| name.starts_with("手写/")).map(|(_, text)| tokens(text).len());
    let strokes: Vec<_> = strokes.collect();
    eprintln!(
        "{rounds} 轮，写过 {} 处，最后 {} 篇，其中冲突副本 {copies} 份，手写 {strokes:?} 笔",
        world.next,
        truth.len()
    );
}

/// 两台一直开着的设备：这边存盘，那边几秒内就能看到；服务端断了又回来，自己接着同步。
#[tokio::test(flavor = "multi_thread", worker_threads = 2)]
async fn 一直开着的设备很快看到对方写的() {
    let root = tempfile::tempdir().unwrap();
    let mut server = Server::start(root.path().join("服务端"), 0).await;
    let devices = ["书房", "公司"].map(|name| Device {
        name: name.to_owned(),
        folder: root.path().join(name),
        home: root.path().join(format!("{name}的数据")),
    });
    let port = server.port;
    let shared = set_up(&mut server, port, &devices).await;
    let _watching = devices.each_ref().map(|device| device.command("sync").arg("--watch").spawn().unwrap());
    let [here, there] = devices.each_ref().map(|device| &device.folder);

    fs::write(here.join("茶.md"), "第一句\n").unwrap();
    arrives(there, "茶.md", Some("第一句\n")).await;
    fs::write(shared.join("服务器上放的.md"), "x\n").unwrap();
    arrives(here, "服务器上放的.md", Some("x\n")).await;
    fs::remove_file(there.join("服务器上放的.md")).unwrap();
    arrives(here, "服务器上放的.md", None).await;

    server.crash_and_restart().await;
    save(&there.join("茶.md"), "第一句\n第二句\n");
    arrives(here, "茶.md", Some("第一句\n第二句\n")).await;
}

/// 等到某个文件变成这样，`None` 是等它消失。
async fn arrives(folder: &Path, name: &str, wanted: Option<&str>) {
    let begun = Instant::now();
    while fs::read_to_string(folder.join(name)).ok().as_deref() != wanted {
        assert!(begun.elapsed() < Duration::from_secs(40), "{} 等了四十秒还不对", folder.join(name).display());
        tokio::time::sleep(Duration::from_millis(50)).await;
    }
}

async fn futures<F: Future<Output = Option<(i32, String)>>>(jobs: Vec<F>) {
    let mut jobs: Vec<_> = jobs.into_iter().map(Box::pin).collect();
    std::future::poll_fn(|cx| {
        jobs.retain_mut(|job| job.as_mut().poll(cx).is_pending());
        if jobs.is_empty() { std::task::Poll::Ready(()) } else { std::task::Poll::Pending }
    })
    .await;
}

/// 第一位管理员建好库，其余设备登录同一个账号。返回库在服务器磁盘上的位置。
async fn set_up(server: &mut Server, port: u16, devices: &[Device]) -> PathBuf {
    let code = server.invite.clone().expect("第一次启动应当给出邀请码");
    let shared = server.data.parent().unwrap().join("共享的笔记");
    fs::create_dir_all(&shared).unwrap();
    let add = Command::new(server_program())
        .args(["add-library", "笔记"])
        .arg(&shared)
        .arg("--data")
        .arg(&server.data)
        .env("MARKIO_LOG", "error")
        .output();
    let output = add.await.unwrap();
    assert!(output.status.success(), "{}", String::from_utf8_lossy(&output.stderr));
    server.crash_and_restart().await;
    // 换过一次进程，邀请码也换了新的。
    let code = server.invite.clone().unwrap_or(code);
    devices[0].connect(port, Some(&code), "陈").await;
    for device in &devices[1..] {
        device.connect(port, None, "陈").await;
    }
    shared
}
