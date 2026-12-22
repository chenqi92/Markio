//! 一个库连着外面，像编辑那样写文档、看预览、点头。

use std::path::PathBuf;

use base64::Engine as _;
use base64::engine::general_purpose::STANDARD;
use reqwest::Method;
use serde_json::{Value, json};
use tempfile::TempDir;

use super::{In, Out, inside, outside, until};

/// 一个库，和连着的外面。
pub struct Place {
    pub home: In,
    pub out: Out,
    pub library: String,
    /// 库在磁盘上的位置。
    pub folder: PathBuf,
    /// 里面的数据、外面的数据、库的上一级。
    pub data: [TempDir; 3],
}

/// 写进去的一篇。
#[derive(Clone, Debug)]
pub struct Doc {
    pub id: String,
    pub hash: String,
}

pub fn wants(more: &str, body: &str) -> String {
    format!("---\npublish: true\n{more}---\n\n{body}")
}

impl Place {
    pub async fn new() -> Self {
        let data = [(); 3].map(|()| tempfile::tempdir().unwrap());
        let (home, out) = (inside(data[0].path()).await, outside(data[1].path()).await);
        home.connect(&out).await;
        let folder = data[2].path().join("资料");
        let form = json!({"name": "资料", "folder": folder});
        let library = home.host.post("/api/libraries", &home.admin, form).await["id"].as_str().unwrap().to_owned();
        Self { home, out, library, folder, data }
    }

    /// 写一篇。`over` 是要换掉的那一版，没有就是新建。
    pub async fn put(&self, path: &str, bytes: impl Into<Vec<u8>>, over: Option<&Doc>) -> Doc {
        let at = format!("{}/api/libraries/{}/files/{path}", self.home.host.address, self.library);
        let request = self.home.host.client.put(at).bearer_auth(&self.home.admin).body(bytes.into());
        let request = match over {
            Some(old) => request.header("if-match", format!("\"{}\"", old.hash)),
            None => request.header("if-none-match", "*"),
        };
        let reply = request.send().await.unwrap();
        assert!(reply.status().is_success(), "{path}：{}", reply.status());
        let got: Value = reply.json().await.unwrap();
        Doc { id: got["doc"].as_str().unwrap().into(), hash: got["hash"].as_str().unwrap().into() }
    }

    pub async fn list(&self) -> Vec<Value> {
        self.home.host.get("/api/articles", &self.home.admin).await.as_array().unwrap().clone()
    }

    pub async fn entry(&self, doc: &Doc) -> Option<Value> {
        self.list().await.into_iter().find(|entry| entry["doc"] == json!(doc.id))
    }

    /// 等后台看过，变成这个状态。
    pub async fn becomes(&self, doc: &Doc, state: &str) -> Value {
        until(&format!("变成 {state}"), || async {
            self.entry(doc).await.filter(|entry| entry["state"] == json!(state))
        })
        .await
    }

    pub fn at(&self, doc: &Doc, what: &str) -> String {
        format!("/api/articles/{}/{}/{what}", self.library, doc.id)
    }

    pub async fn preview(&self, doc: &Doc) -> Value {
        self.home.host.get(&self.at(doc, "preview"), &self.home.admin).await
    }

    pub async fn call(&self, doc: &Doc, what: &str, form: Value) -> (u16, Value) {
        let (method, form) = if what == "preview" { (Method::GET, None) } else { (Method::POST, Some(form)) };
        let (status, got) = self.home.host.call(method, &self.at(doc, what), &self.home.admin, form).await;
        (status.as_u16(), got)
    }

    /// 看过预览，点头。
    pub async fn nod(&self, doc: &Doc) -> Value {
        let seen = self.preview(doc).await;
        assert_eq!(seen["blocked"], json!([]), "{seen}");
        let form = json!({"source": seen["source"], "attachments": seen["attachments"]});
        let (status, got) = self.call(doc, "publish", form).await;
        assert_eq!(status, 200, "{got}");
        assert_eq!(got["outside"]["up_to_date"], true, "外面跟上了才算完：{got}");
        got
    }

    pub async fn rename(&self, from: &str, to: &str, doc: &Doc) {
        let form = json!({"from": from, "to": to, "hash": doc.hash});
        self.home.host.post(&format!("/api/libraries/{}/rename", self.library), &self.home.admin, form).await;
    }

    pub async fn remove(&self, path: &str, doc: &Doc) {
        let at = format!("{}/api/libraries/{}/files/{path}", self.home.host.address, self.library);
        let request = self.home.host.client.delete(at).bearer_auth(&self.home.admin);
        assert_eq!(request.header("if-match", format!("\"{}\"", doc.hash)).send().await.unwrap().status(), 204);
    }

    /// 等到访客看不到了。
    pub async fn disappears(&self, slug: &str) {
        until(&format!("外面没有 {slug} 了"), || async { self.seen(slug).await.is_none().then_some(()) }).await;
    }

    /// 访客看到的那一篇。
    pub async fn seen(&self, slug: &str) -> Option<Value> {
        self.seen_in(slug, "zh-Hans").await
    }

    /// 没有了，是外面的清单里也不列了。换新的那一瞬间，旧的内容先删掉，会打不开一下，那不算没有。
    pub async fn seen_in(&self, slug: &str, locale: &str) -> Option<Value> {
        let path = format!("/api/articles/{slug}?locale={locale}");
        until(&format!("打开 {slug}"), || async {
            let site = self.out.host.get("/api/site", "").await;
            let mut cards = site["articles"].as_array().unwrap().iter();
            let is_listed = cards.any(|card| card["slug"] == slug && card["locale"] == locale);
            let (status, got) = self.out.host.call(Method::GET, &path, "", None).await;
            match (is_listed, status.as_u16()) {
                (true, 200) => Some(Some(got)),
                (false, 404) => Some(None),
                _ => None,
            }
        })
        .await
    }

    /// 访客下载到的文件。
    pub async fn file(&self, address: &str) -> Option<Vec<u8>> {
        let reply = self.out.host.client.get(format!("{}{address}", self.out.host.address)).send().await.unwrap();
        match reply.status().as_u16() {
            200 => Some(reply.bytes().await.unwrap().to_vec()),
            _ => None,
        }
    }

    pub async fn scan(&self) -> Value {
        self.home.host.post(&format!("/api/libraries/{}/scan", self.library), &self.home.admin, json!({})).await
    }

    /// 停掉里面那一半，数据还在。
    pub fn stop(self) -> (Out, String, PathBuf, [TempDir; 3]) {
        self.home.stop();
        (self.out, self.library, self.folder, self.data)
    }

    pub async fn start((out, library, folder, data): (Out, String, PathBuf, [TempDir; 3])) -> Self {
        Self { home: inside(data[0].path()).await, out, library, folder, data }
    }
}

pub fn html(article: &Value) -> &str {
    article["html"].as_str().unwrap()
}

/// 一个像素的动图，注释里写着字。
pub fn gif(comment: &str) -> Vec<u8> {
    let length = [u8::try_from(comment.len()).unwrap()];
    // 颜色跟着注释变，去掉注释以后还是两张不一样的图。
    let color = comment.bytes().fold(0, u8::wrapping_add);
    [
        &b"GIF89a\x01\0\x01\0\x80\0\0"[..],
        &[color; 3],
        b"\xFF\xFF\xFF\x21\xFE",
        &length,
        comment.as_bytes(),
        b"\0\x2C\0\0\0\0\x01\0\x01\0\0\x02\x02\x44\x01\0\x3B",
    ]
    .concat()
}

/// 一个灰点，是能打开的最小的 JPEG。
pub const DOT: &str = "/9j/2wBDAAEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQEBAQH/wAALCAABAAEBAREA/8QAFAABAAAAAAAAAAAAAAAAAAAAAP/EABQQAQAAAAAAAAAAAAAAAAAAAAD/2gAIAQEAAD8AP//Z";

/// 手机拍的：要转九十度，记着厂商和经纬度。
pub fn photo() -> Vec<u8> {
    let mut exif = b"Exif\0\0MM\0*\0\0\0\x08\0\x03".to_vec();
    exif.extend(b"\x01\x0F\0\x02\0\0\0\x09\0\0\0\x32\x01\x12\0\x03\0\0\0\x01\0\x06\0\0\x88\x25\0\x04\0\0\0\x01\0\0\0\x3B\0\0\0\0");
    exif.extend(b"Canon EOS\0GPSLatitude 31.2304");
    let mut photo = STANDARD.decode(DOT).unwrap();
    let segment = [&b"\xFF\xE1"[..], &u16::try_from(exif.len() + 2).unwrap().to_be_bytes(), &exif].concat();
    photo.splice(2..2, segment);
    photo
}

pub fn has(bytes: &[u8], what: &[u8]) -> bool {
    bytes.windows(what.len()).any(|window| window == what)
}
