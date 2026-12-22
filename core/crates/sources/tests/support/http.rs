//! 测试用的小服务端：只听本机的随机端口，请求怎么答由每个测试决定。

use std::net::SocketAddr;
use std::sync::atomic::{AtomicUsize, Ordering};
use std::sync::{Arc, Mutex};
use std::time::Duration;

use tokio::io::{AsyncReadExt, AsyncWriteExt};
use tokio::net::{TcpListener, TcpStream};
use tokio::task::JoinHandle;

#[derive(Debug, Clone)]
pub struct Request {
    pub method: String,
    /// 请求行里的原文，没有解码。
    pub target: String,
    pub headers: Vec<(String, String)>,
    pub body: Vec<u8>,
}

impl Request {
    pub fn header(&self, name: &str) -> Option<&str> {
        self.headers.iter().find(|(k, _)| k == name).map(|(_, v)| v.as_str())
    }

    pub fn path(&self) -> &str {
        self.target.split('?').next().unwrap()
    }

    pub fn query(&self) -> &str {
        self.target.split_once('?').map_or("", |(_, q)| q)
    }
}

#[derive(Debug, Clone, Default)]
pub struct Response {
    pub status: u16,
    pub headers: Vec<(String, String)>,
    pub body: Vec<u8>,
    /// 发到一半断开：连同响应头一共只发这么多字节。
    pub cut: Option<usize>,
    /// 隔这么久才回答。
    pub wait: Duration,
}

impl Response {
    pub fn new(status: u16) -> Self {
        Self { status, ..Self::default() }
    }

    /// 什么都不答就断开。
    pub fn hang_up() -> Self {
        Self { cut: Some(0), ..Self::default() }
    }

    /// 登录过期以后，不少服务器对什么请求都回这个。
    pub fn login_page() -> Self {
        Self::new(200).header("etag", "\"5f2a9c\"").body("<!DOCTYPE html>\n<html><body>请先登录</body></html>")
    }

    /// 一声不吭，直到对方放弃。
    pub fn silence() -> Self {
        Self { wait: Duration::from_secs(60), ..Self::hang_up() }
    }

    pub fn header(mut self, name: &str, value: impl Into<String>) -> Self {
        self.headers.push((name.to_owned(), value.into()));
        self
    }

    pub fn body(mut self, body: impl Into<Vec<u8>>) -> Self {
        self.body = body.into();
        self
    }
}

/// 请求头到了、正文还没收完时先看一眼。可以拿掉几个头，也可以当场定下怎么答。
type OnHead = Box<dyn Fn(&mut Request) -> Option<Response> + Send + Sync>;
/// 正文收到一半，对方断开了。
type OnCut = Box<dyn Fn(&Request) + Send + Sync>;

struct Desk {
    handler: Box<dyn Fn(&Request) -> Response + Send + Sync>,
    on_head: OnHead,
    on_cut: OnCut,
    log: Mutex<Vec<Request>>,
    busy: AtomicUsize,
    busiest: AtomicUsize,
}

pub struct Server {
    pub address: SocketAddr,
    desk: Arc<Desk>,
    task: JoinHandle<()>,
}

impl Server {
    pub async fn start(handler: impl Fn(&Request) -> Response + Send + Sync + 'static) -> Self {
        Self::start_with(handler, |_| None, |_| ()).await
    }

    pub async fn start_with(
        handler: impl Fn(&Request) -> Response + Send + Sync + 'static,
        on_head: impl Fn(&mut Request) -> Option<Response> + Send + Sync + 'static,
        on_cut: impl Fn(&Request) + Send + Sync + 'static,
    ) -> Self {
        let listener = TcpListener::bind("127.0.0.1:0").await.unwrap();
        let address = listener.local_addr().unwrap();
        let desk = Arc::new(Desk {
            handler: Box::new(handler),
            on_head: Box::new(on_head),
            on_cut: Box::new(on_cut),
            log: Mutex::default(),
            busy: AtomicUsize::new(0),
            busiest: AtomicUsize::new(0),
        });
        let shared = desk.clone();
        let task = tokio::spawn(async move {
            while let Ok((stream, _)) = listener.accept().await {
                tokio::spawn(serve(stream, shared.clone()));
            }
        });
        Self { address, desk, task }
    }

    pub fn origin(&self) -> String {
        format!("http://{}", self.address)
    }

    /// 收到过的全部请求。
    pub fn log(&self) -> Vec<Request> {
        self.desk.log.lock().unwrap().clone()
    }

    pub fn forget(&self) {
        self.desk.log.lock().unwrap().clear();
    }

    pub fn count(&self, method: &str) -> usize {
        self.log().iter().filter(|r| r.method == method).count()
    }

    /// 最忙的时候同时有几个请求在等回答。
    pub fn busiest(&self) -> usize {
        self.desk.busiest.load(Ordering::SeqCst)
    }
}

impl Drop for Server {
    fn drop(&mut self) {
        self.task.abort();
    }
}

async fn serve(mut stream: TcpStream, desk: Arc<Desk>) {
    let mut pending = Vec::new();
    while let Some((request, early)) = receive(&mut stream, &mut pending, &desk).await {
        let busy = desk.busy.fetch_add(1, Ordering::SeqCst) + 1;
        desk.busiest.fetch_max(busy, Ordering::SeqCst);
        let response = early.unwrap_or_else(|| (desk.handler)(&request));
        if !response.wait.is_zero() {
            tokio::time::sleep(response.wait).await;
        }
        desk.busy.fetch_sub(1, Ordering::SeqCst);
        let mut out = format!("HTTP/1.1 {} X\r\n", response.status);
        for (name, value) in &response.headers {
            out += &format!("{name}: {value}\r\n");
        }
        let framed = response.headers.iter().any(|(k, _)| matches!(k.as_str(), "content-length" | "connection"));
        if !framed && response.status != 204 {
            out += &format!("content-length: {}\r\n", response.body.len());
        }
        let mut out = (out + "\r\n").into_bytes();
        if request.method != "HEAD" {
            out.extend_from_slice(&response.body);
        }
        let end = response.cut.unwrap_or(out.len()).min(out.len());
        let sent = stream.write_all(&out[..end]).await.is_ok() && stream.flush().await.is_ok();
        let closing = response.headers.iter().any(|(k, _)| k == "connection");
        if !sent || response.cut.is_some() || closing {
            return;
        }
    }
}

async fn receive(stream: &mut TcpStream, pending: &mut Vec<u8>, desk: &Desk) -> Option<(Request, Option<Response>)> {
    let mut chunk = vec![0; 64 * 1024];
    let head = loop {
        if let Some(at) = pending.windows(4).position(|w| w == b"\r\n\r\n") {
            break at;
        }
        match stream.read(&mut chunk).await {
            Ok(n) if n > 0 => pending.extend_from_slice(&chunk[..n]),
            _ => return None,
        }
    };
    let text = String::from_utf8_lossy(&pending[..head]).into_owned();
    let mut lines = text.split("\r\n");
    let mut first = lines.next().unwrap().split(' ');
    let (method, target) = (first.next().unwrap().to_owned(), first.next().unwrap().to_owned());
    let headers: Vec<(String, String)> = lines
        .filter_map(|line| line.split_once(':'))
        .map(|(k, v)| (k.to_ascii_lowercase(), v.trim().to_owned()))
        .collect();
    assert!(!headers.iter().any(|(k, _)| k == "transfer-encoding"), "不少服务器收不了分块上传，不能这样发");
    let length = headers.iter().find(|(k, _)| k == "content-length").map_or(0, |(_, v)| v.parse().unwrap());
    let whole = Request { method, target, headers, body: vec![] };
    let mut request = whole.clone();
    let early = (desk.on_head)(&mut request);
    let total = head + 4 + length;
    while pending.len() < total {
        match stream.read(&mut chunk).await {
            Ok(n) if n > 0 => pending.extend_from_slice(&chunk[..n]),
            _ => {
                request.body = pending[head + 4..].to_vec();
                (desk.on_cut)(&request);
                return None;
            }
        }
    }
    request.body = pending[head + 4..total].to_vec();
    pending.drain(..total);
    desk.log.lock().unwrap().push(Request { body: request.body.clone(), ..whole });
    Some((request, early))
}
