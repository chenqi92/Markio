//! 原件在 WebDAV、对象存储里：几台设备各写各的，最后都一样，一个字不少。

#![allow(clippy::unwrap_used, clippy::expect_used, clippy::panic)]

use std::path::PathBuf;
use std::sync::Arc;
use std::time::{Duration, Instant};

use markio_app::{App, Bucket, Origin, Place, SecretFile};
use markio_base::{Clock, Code, RelPath, SystemClock};

// 对面用来源那边测试用的小服务器，脾气可以调。
#[allow(dead_code)]
#[path = "../../sources/tests/webdav/server.rs"]
mod dav;
#[allow(dead_code)]
#[path = "../../sources/tests/support/http.rs"]
mod http;
#[allow(dead_code)]
#[path = "../../sources/tests/s3/server.rs"]
mod s3;

fn p(path: &str) -> RelPath {
    path.parse().unwrap()
}

struct Device {
    _dir: tempfile::TempDir,
    home: PathBuf,
    app: App,
    place: String,
}

fn open(name: &str) -> (tempfile::TempDir, PathBuf, App) {
    let dir = tempfile::tempdir().unwrap();
    let home = dir.path().join("数据");
    let app = App::open(&home, name, Arc::new(SecretFile::open(&home).unwrap())).unwrap();
    (dir, home, app)
}

impl Device {
    async fn on(name: &str, origin: &Origin, secret: &str) -> Self {
        let (dir, home, app) = open(name);
        let place = app.add_remote("笔记", origin.clone(), secret, None).await.unwrap().id;
        Self { _dir: dir, home, app, place }
    }

    async fn sync(&self) {
        let report = self.app.sync(&self.place).await.unwrap().unwrap();
        assert!(report.is_clean(), "{report:?}");
    }

    async fn text(&self, path: &str) -> String {
        String::from_utf8(self.app.read(&self.place, &p(path)).await.unwrap().to_vec()).unwrap()
    }

    /// 打开、写、存，和界面里一样。
    async fn append(&self, path: &str, words: &str) {
        let card = self.app.docs(None).unwrap().into_iter().find(|card| card.path == p(path)).unwrap();
        let doc = self.app.open_doc(card.id).await.unwrap();
        let (revision, text) = doc.text();
        let end = u32::try_from(text.encode_utf16().count()).unwrap();
        doc.edit(revision, end, end, words).unwrap();
        self.app.save(&doc).await.unwrap();
    }

    fn is_written_back(&self, path: &str) -> bool {
        let card = self.app.docs(None).unwrap().into_iter().find(|card| card.path == p(path)).unwrap();
        self.app.is_written_back(card.id).unwrap()
    }
}

fn webdav(at: &dav::Dav) -> Origin {
    Origin::Webdav { address: at.address(), user: dav::USER.into(), insecure: false }
}

/// 大多数 NAS 的样子：要登录，标记说不清强弱，写入时不核对版本。
fn plain_nas() -> dav::Manner {
    dav::Manner {
        conditions: dav::Conditions::Ignore,
        tags: dav::Tags::Weak,
        login: dav::Login::Md5,
        ..Default::default()
    }
}

#[tokio::test]
async fn 几台设备连同一个网盘文件夹各写各的() {
    let nas = dav::Dav::start(plain_nas()).await;
    nas.state.put("茶.md", "# 茶\n\n明前\n");
    let origin = webdav(&nas);
    let mac = Device::on("电脑", &origin, dav::PASSWORD).await;
    let phone = Device::on("手机", &origin, dav::PASSWORD).await;
    mac.sync().await;
    phone.sync().await;
    assert_eq!(phone.text("茶.md").await, "# 茶\n\n明前\n");

    mac.append("茶.md", "雨前\n").await;
    assert!(!mac.is_written_back("茶.md"));
    phone.app.create(&phone.place, None, "水", "山泉\n").await.unwrap();
    mac.sync().await;
    assert!(mac.is_written_back("茶.md"));
    phone.sync().await;
    mac.sync().await;
    for device in [&mac, &phone] {
        assert_eq!(device.text("茶.md").await, "# 茶\n\n明前\n雨前\n");
        assert_eq!(device.text("水.md").await, "山泉\n");
    }
    assert_eq!(nas.state.get("水.md").unwrap(), "山泉\n".as_bytes());
    let left: Vec<_> = nas.state.names().into_iter().filter(|name| !name.ends_with(".md")).collect();
    assert_eq!(left, Vec::<String>::new(), "试探写入用的临时文件都收拾干净了");
}

#[tokio::test]
async fn 对象存储也一样() {
    let store = s3::Bucket::start(s3::Manner::default()).await;
    let place = store.place();
    let origin = Origin::S3(Bucket {
        endpoint: place.endpoint,
        region: place.region,
        bucket: place.bucket,
        folder: place.prefix,
        access_key: s3::ACCESS.into(),
        ..Bucket::default()
    });
    // 签名里的时间要和对面的钟对得上，这一台的钟是真的。
    store.state.clock.advance(SystemClock.now_ms() - store.state.clock.now_ms());
    let mac = Device::on("电脑", &origin, s3::SECRET).await;
    let phone = Device::on("手机", &origin, s3::SECRET).await;
    mac.app.create(&mac.place, Some(&p("网络")), "旁路由", "网关 192.0.2.2\n").await.unwrap();
    mac.sync().await;
    phone.sync().await;
    phone.append("网络/旁路由.md", "DNS 192.0.2.3\n").await;
    phone.sync().await;
    mac.sync().await;
    assert_eq!(mac.text("网络/旁路由.md").await, "网关 192.0.2.2\nDNS 192.0.2.3\n");
}

#[tokio::test]
async fn 连不上的当场就说不留下用不了的来源() {
    let nas = dav::Dav::start(plain_nas()).await;
    let origin = webdav(&nas);
    let (_dir, _home, app) = open("电脑");
    let e = app.add_remote("笔记", origin.clone(), "不是这个密码", None).await.unwrap_err();
    assert_eq!(e.code(), Code::Unauthorized);
    let Origin::Webdav { address, user, .. } = origin else { unreachable!() };
    let missing = Origin::Webdav { address: format!("{address}还没有/"), user, insecure: false };
    let e = app.add_remote("笔记", missing.clone(), dav::PASSWORD, None).await.unwrap_err();
    assert_eq!(e.code(), Code::NotFound);
    assert!(app.places().is_empty());

    app.make_remote(&missing, dav::PASSWORD).await.unwrap();
    let place = app.add_remote("笔记", missing, dav::PASSWORD, None).await.unwrap();
    app.create(&place.id, None, "茶", "明前\n").await.unwrap();
    app.sync(&place.id).await.unwrap();
    assert_eq!(nas.state.get("还没有/茶.md").unwrap(), "明前\n".as_bytes());
}

#[tokio::test]
async fn 说好只看的不写回去换了设置记得同步到哪里() {
    let nas = dav::Dav::start(plain_nas()).await;
    nas.state.put("茶.md", "明前\n");
    let mac = Device::on("电脑", &webdav(&nas), dav::PASSWORD).await;
    mac.sync().await;
    mac.app.look_only(&mac.place, true).unwrap();
    mac.app.name_place(&mac.place, "家里的 NAS").unwrap();
    mac.append("茶.md", "雨前\n").await;
    let report = mac.app.sync(&mac.place).await.unwrap().unwrap();
    assert_eq!(report.waiting, [p("茶.md")]);
    assert_eq!(nas.state.get("茶.md").unwrap(), "明前\n".as_bytes());
    let place: Vec<Place> = mac.app.places().into_iter().map(|(place, _)| place).collect();
    assert_eq!((place[0].name.as_str(), place[0].look_only), ("家里的 NAS", true));

    mac.app.look_only(&mac.place, false).unwrap();
    mac.sync().await;
    assert_eq!(nas.state.get("茶.md").unwrap(), "明前\n雨前\n".as_bytes());
    assert_eq!(mac.app.change_secret(&mac.place, "不对").await.unwrap_err().code(), Code::Unauthorized);
    mac.app.change_secret(&mac.place, dav::PASSWORD).await.unwrap();
    mac.sync().await;

    mac.app.remove_place(&mac.place).unwrap();
    assert_eq!(nas.state.get("茶.md").unwrap(), "明前\n雨前\n".as_bytes(), "移除来源不动原件");
    let left = std::fs::read_dir(&mac.home).unwrap().map(|entry| entry.unwrap().file_name().into_string().unwrap());
    assert!(left.into_iter().all(|name| !name.contains(&mac.place)));
}

/// 后台开着，边写边存：每次只写那一篇，不把整个目录又问一遍。
#[tokio::test]
async fn 边写边存时不反复列目录() {
    let nas = dav::Dav::start(plain_nas()).await;
    for n in 0..40 {
        nas.state.put(&format!("第{}册/第{n}篇.md", n % 20), format!("第 {n} 篇\n"));
    }
    let mac = Device::on("电脑", &webdav(&nas), dav::PASSWORD).await;
    let app = mac.app.clone();
    let running = tokio::spawn(async move { app.run().await });
    let until = |what: &'static str, done: Box<dyn Fn() -> bool>| async move {
        let started = Instant::now();
        while !done() {
            assert!(started.elapsed() < Duration::from_secs(20), "等不到：{what}");
            tokio::time::sleep(Duration::from_millis(50)).await;
        }
    };
    let status = || mac.app.places()[0].1.clone();
    until("第一次同步", Box::new(|| status().last_ok_ms.is_some())).await;

    let lists = |dav: &dav::Dav| {
        dav.server.log().iter().filter(|r| r.method == "PROPFIND" && r.header("depth") == Some("1")).count()
    };
    let before = lists(&nas);
    for n in 0..5 {
        mac.append("第3册/第3篇.md", &format!("又写了第 {n} 句\n")).await;
        tokio::time::sleep(Duration::from_millis(300)).await;
    }
    until("写回去", Box::new(|| mac.is_written_back("第3册/第3篇.md"))).await;
    let there = String::from_utf8(nas.state.get("第3册/第3篇.md").unwrap()).unwrap();
    assert!(there.ends_with("又写了第 4 句\n"), "{there}");
    let asked = lists(&nas) - before;
    assert!(asked < 20, "写了 5 次，又列了 {asked} 次目录");
    running.abort();
}
