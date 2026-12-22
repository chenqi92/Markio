//! 和服务器说话：登录、跳转。
//!
//! 账号密码只发给用户填的那个地址。协议、主机、端口有一样不同就是别人，跟过去时
//! 一律不带身份。

use markio_base::{Error, Result};
use reqwest::Method;
use reqwest::header::{ACCEPT_ENCODING, AUTHORIZATION, CONTENT_TYPE, HeaderMap, HeaderValue, LOCATION};
use tokio::sync::Mutex;
use url::Url;

use super::address::Address;
use super::auth::{Auth, Scheme, authorization, choose};
use super::host::is_private;
use super::http::{Answer, Call, Wire};

const MOST_HOPS: usize = 5;

pub(crate) struct Session {
    pub address: Address,
    pub wire: Wire,
    auth: Auth,
    allow_insecure: bool,
    /// 还没问过对方要什么登录方式时是空的。
    scheme: Mutex<Option<Scheme>>,
}

/// 一次请求的最终结果，跳转已经跟完。
#[derive(Debug)]
pub(crate) struct Reply {
    pub answer: Answer,
    /// 没有跳转过。绕去别处取的内容，附带的标记和时间不能信：可能是网盘的下载机，也
    /// 可能是登录页。
    pub direct: bool,
    /// 最后是谁答的。
    pub at: Url,
}

impl AsRef<Answer> for Reply {
    fn as_ref(&self) -> &Answer {
        &self.answer
    }
}

impl Reply {
    /// 做成了，而且就是在我们说的那个地方做成的。
    pub fn is_done(&self) -> bool {
        self.direct && self.answer.is_done()
    }

    /// 说是成了，但是不能就这么信，要再去看一眼。
    pub fn is_doubtful(&self) -> bool {
        self.answer.status.is_success() && !self.is_done()
    }
}

pub(crate) fn verb(name: &'static str) -> Result<Method> {
    Method::from_bytes(name.as_bytes()).map_err(|_| Error::internal("请求方法写错了"))
}

pub(crate) fn header(text: &str) -> Result<HeaderValue> {
    HeaderValue::from_str(text).map_err(|_| Error::internal("请求头里有不能用的字符"))
}

impl Session {
    pub fn new(address: Address, auth: Auth, wire: Wire, allow_insecure: bool) -> Self {
        let scheme = match auth {
            Auth::Password { .. } => None,
            _ => Some(Scheme::Fixed),
        };
        Self { address, wire, auth, allow_insecure, scheme: Mutex::new(scheme) }
    }

    pub fn account(&self) -> &str {
        self.auth.account()
    }

    pub fn call(&self, method: Method, url: Url) -> Call {
        let mut headers = HeaderMap::new();
        headers.insert(ACCEPT_ENCODING, HeaderValue::from_static("identity"));
        Call { method, url, headers, body: None, most: self.wire.limits().max_listing, gate: None }
    }

    pub async fn send(&self, mut call: Call) -> Result<Reply> {
        let mut direct = true;
        for _ in 0..=MOST_HOPS {
            let ours = self.address.owns(&call.url);
            let answer = if ours { self.send_signed(&call).await? } else { self.wire.send(&call).await? };
            let Some(next) = self.next_hop(&call, &answer)? else {
                return Ok(Reply { answer, direct, at: call.url });
            };
            (call.url, direct) = (next, false);
        }
        Err(Error::corrupt("服务器来回跳转，没有尽头"))
    }

    async fn send_signed(&self, call: &Call) -> Result<Answer> {
        let mut scheme = self.scheme().await?;
        for last in [false, true] {
            let mut signed = call.clone();
            let uri = &call.url[url::Position::BeforePath..url::Position::AfterQuery];
            if let Some(value) = authorization(&self.auth, &scheme, call.method.as_str(), uri)? {
                signed.headers.insert(AUTHORIZATION, value);
            }
            let answer = self.wire.send(&signed).await?;
            if answer.status != 401 {
                if let Scheme::Digest(challenge) = &scheme {
                    challenge.note_accepted();
                }
                return Ok(answer);
            }
            match self.reconsider(&scheme, &answer).await? {
                Some(next) if !last => scheme = next,
                _ => return Ok(answer),
            }
        }
        Err(Error::internal("登录重试没有结束"))
    }

    /// 第一次先不带密码去问，看对方要什么。对方肯用摘要的话，密码就从头到尾不上路。
    async fn scheme(&self) -> Result<Scheme> {
        let mut slot = self.scheme.lock().await;
        if let Some(known) = &*slot {
            return Ok(known.clone());
        }
        let mut call = self.call(verb("PROPFIND")?, self.address.root().clone());
        call.headers.insert("Depth", HeaderValue::from_static("0"));
        call.headers.insert(CONTENT_TYPE, HeaderValue::from_static("application/xml; charset=utf-8"));
        let answer = self.wire.send(&call).await?;
        // 要求换地址的，在带上密码之前就停下。
        self.next_hop(&call, &answer)?;
        let found = match answer.status.as_u16() {
            401 => choose(&answer.headers)?,
            // 出错了，或者被登录页截住了，说不清对方要什么。连接没加密时不能贸然把密码交
            // 出去。
            200..=206 | 429 | 500.. if self.address.root().scheme() == "http" => return Err(answer.refusal("登录")),
            // 不登录也让看的服务器，看到的可能是公开的那一份，所以还是要带上身份。
            _ => Scheme::Basic,
        };
        Ok(slot.insert(found).clone())
    }

    /// 被拒以后值不值得换个方式再来一次。
    async fn reconsider(&self, tried: &Scheme, answer: &Answer) -> Result<Option<Scheme>> {
        let next = match (tried, choose(&answer.headers)) {
            (Scheme::Basic, Ok(Scheme::Digest(new))) => Scheme::Digest(new),
            (Scheme::Digest(old), Ok(Scheme::Digest(new))) if new.is_fresher_than(old) => Scheme::Digest(new),
            // 从摘要退回明文密码，可能是有人在中间做手脚，只在加密连接上答应。
            (Scheme::Digest(_), Ok(Scheme::Basic)) if self.address.root().scheme() == "https" => Scheme::Basic,
            _ => return Ok(None),
        };
        *self.scheme.lock().await = Some(next.clone());
        Ok(Some(next))
    }

    fn next_hop(&self, call: &Call, answer: &Answer) -> Result<Option<Url>> {
        let status = answer.status.as_u16();
        if !matches!(status, 301 | 302 | 303 | 307 | 308) {
            return Ok(None);
        }
        let Some(to) = answer.header(&LOCATION).and_then(|l| call.url.join(l).ok()) else { return Ok(None) };
        let reading = matches!(call.method.as_str(), "GET" | "HEAD" | "PROPFIND");
        if self.address.owns(&to) {
            // 其余几种跳转会把写入变成读取，跟过去等于没写，还以为写成了。
            if reading || matches!(status, 307 | 308) {
                return Ok(Some(to));
            }
            return Err(Error::corrupt("服务器把写入转到了别的地方，没有照做"));
        }
        if call.method != Method::GET {
            let place = to[..url::Position::BeforePath].to_owned();
            return Err(Error::invalid(format!("服务器要求改用 {place}，请检查地址，或者先在浏览器里登录看看")));
        }
        self.check_detour(&call.url, &to)?;
        Ok(Some(to))
    }

    /// 网盘常把下载转给另一台机器。只跟安全的，而且不带身份。
    fn check_detour(&self, from: &Url, to: &Url) -> Result<()> {
        if !matches!(to.scheme(), "http" | "https") {
            return Err(Error::unsupported("服务器让去一个打不开的地址下载"));
        }
        if to.scheme() == "http" && from.scheme() == "https" && !self.allow_insecure {
            return Err(Error::unsupported("服务器让改走明文 http 下载，不安全，没有照做"));
        }
        if is_private(to) && !is_private(from) {
            return Err(Error::unsupported("服务器让去内网地址下载，不安全，没有照做"));
        }
        Ok(())
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::webdav::http::Limits;
    use bytes::Bytes;
    use markio_base::Code;
    use reqwest::StatusCode;
    use std::time::Duration;

    const HOME: &str = "https://nas.example.com/dav/";

    fn hop(address: &str, allow_insecure: bool, method: &str, status: u16, to: &str) -> Result<Option<String>> {
        let place = Address::parse(address, true).unwrap();
        let wire = Wire::new(Limits::default()).unwrap();
        let session = Session::new(place, Auth::Anonymous, wire, allow_insecure);
        let call = session.call(Method::from_bytes(method.as_bytes()).unwrap(), session.address.root().clone());
        let mut headers = HeaderMap::new();
        if !to.is_empty() {
            headers.insert(LOCATION, HeaderValue::from_str(to).unwrap());
        }
        let status = StatusCode::from_u16(status).unwrap();
        let answer = Answer { status, headers, body: Bytes::new(), took: Duration::ZERO, lasted: Duration::ZERO };
        session.next_hop(&call, &answer).map(|next| next.map(String::from))
    }

    fn refused(result: Result<Option<String>>) -> Code {
        result.unwrap_err().code()
    }

    #[test]
    fn 同一个地址里的跳转() {
        let home = |method, status, to| hop(HOME, false, method, status, to);
        assert_eq!(home("PROPFIND", 301, "/dav/a/").unwrap().as_deref(), Some("https://nas.example.com/dav/a/"));
        assert_eq!(home("GET", 302, "b.md").unwrap().as_deref(), Some("https://nas.example.com/dav/b.md"));
        assert_eq!(home("PUT", 307, "/x").unwrap().as_deref(), Some("https://nas.example.com/x"));
        for method in ["PUT", "DELETE", "MOVE", "MKCOL"] {
            assert_eq!(refused(home(method, 302, "/x")), Code::Corrupt, "{method} 会被变成读取，等于没做");
        }
        assert_eq!(home("GET", 200, "/x").unwrap(), None);
        assert_eq!(home("GET", 302, "").unwrap(), None, "没说去哪里");
    }

    #[test]
    fn 换了主机的只有下载才跟() {
        let to = "https://cdn.example.org/x";
        assert_eq!(hop(HOME, false, "GET", 302, to).unwrap().as_deref(), Some(to));
        for method in ["PROPFIND", "PUT", "DELETE", "MOVE", "MKCOL"] {
            for status in [301, 302, 307, 308] {
                assert_eq!(refused(hop(HOME, false, method, status, to)), Code::Invalid, "{method} {status}");
            }
        }
        // 同一台机器换了端口或者协议，也算别人。
        assert_eq!(refused(hop(HOME, false, "PUT", 307, "https://nas.example.com:8443/dav/")), Code::Invalid);
        let upgraded = hop("http://nas.example.com/dav/", true, "PROPFIND", 301, HOME).unwrap_err();
        assert!(upgraded.message().contains("https://nas.example.com"), "要提示改用 https：{upgraded}");
    }

    #[test]
    fn 不安全的下载地址不去() {
        let plain = "http://cdn.example.org/x";
        assert_eq!(refused(hop(HOME, false, "GET", 302, plain)), Code::Unsupported);
        assert!(hop(HOME, true, "GET", 302, plain).is_ok(), "用户答应过明文的可以");
        for inside in ["https://192.168.1.1/x", "https://localhost/x", "https://[::1]/x", "https://router.lan/x"] {
            assert_eq!(refused(hop(HOME, false, "GET", 302, inside)), Code::Unsupported, "{inside}");
        }
        assert!(hop("https://192.168.1.2/dav/", false, "GET", 302, "https://192.168.1.3/x").is_ok(), "本来就在内网");
        for strange in ["ftp://cdn.example.org/x", "file:///etc/passwd", "data:text/plain,x"] {
            assert_eq!(refused(hop(HOME, false, "GET", 302, strange)), Code::Unsupported, "{strange}");
        }
    }
}
