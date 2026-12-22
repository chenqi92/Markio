//! 登录方式：Basic、Digest（MD5 和 SHA-256）、Bearer。

use std::sync::Arc;
use std::sync::atomic::{AtomicBool, AtomicU32, Ordering};

use base64::Engine as _;
use base64::engine::general_purpose::STANDARD;
use markio_base::{Error, Result};
use md5::Md5;
use percent_encoding::utf8_percent_encode;
use reqwest::header::{HeaderMap, HeaderValue, WWW_AUTHENTICATE};
use sha2::{Digest as _, Sha256};

use super::http::{STRICT, Secret};

/// 用什么身份访问。
#[derive(Debug, Clone)]
pub enum Auth {
    Anonymous,
    /// 开了两步验证的账号，要去服务器那边生成一个应用专用密码填在这里。
    Password {
        user: String,
        password: Secret,
    },
    /// 令牌会换，所以另给一个稳定的账号名，用来认出“是不是同一个地方”。
    Bearer {
        account: String,
        token: Secret,
    },
}

impl Auth {
    /// 混进换行就能往请求里塞别的头，冒号会让 Basic 把密码切错。
    pub(crate) fn check(&self) -> Result<()> {
        let (name, secret) = match self {
            Auth::Anonymous => return Ok(()),
            Auth::Password { user, password } => (user, password),
            Auth::Bearer { account, token } => (account, token),
        };
        if name.chars().chain(secret.expose().chars()).any(char::is_control) {
            return Err(Error::invalid("账号或密码里有看不见的控制字符"));
        }
        if matches!(self, Auth::Password { user, .. } if user.is_empty() || user.contains(':')) {
            return Err(Error::invalid("账号不能是空的，也不能带冒号"));
        }
        Ok(())
    }

    /// 写进指纹的账号，不含密码和令牌。
    pub(crate) fn account(&self) -> &str {
        match self {
            Auth::Anonymous => "",
            Auth::Password { user, .. } => user,
            Auth::Bearer { account, .. } => account,
        }
    }
}

/// 对方要求怎么登录。
#[derive(Debug, Clone)]
pub(crate) enum Scheme {
    /// 不带身份，或者令牌。
    Fixed,
    Basic,
    Digest(Arc<Challenge>),
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, PartialOrd, Ord)]
enum Algorithm {
    Md5,
    Sha256,
}

impl Algorithm {
    fn hash(self, text: &str) -> String {
        match self {
            Algorithm::Md5 => hex(&Md5::digest(text.as_bytes())),
            Algorithm::Sha256 => hex(&Sha256::digest(text.as_bytes())),
        }
    }
}

pub(crate) fn hex(bytes: &[u8]) -> String {
    bytes.iter().map(|b| format!("{b:02x}")).collect()
}

/// 摘要登录的一次性口令，以及用过它多少次。
#[derive(Debug)]
pub(crate) struct Challenge {
    algorithm: Algorithm,
    /// 原样回填的算法名，没写就不回填。
    algorithm_name: Option<String>,
    session: bool,
    realm: String,
    nonce: String,
    opaque: Option<String>,
    /// 新式的算法带次数和随机串，老式的不带。
    with_count: bool,
    utf8: bool,
    stale: bool,
    used: AtomicU32,
    accepted: AtomicBool,
}

impl Challenge {
    /// 对方认过这个口令，说明密码是对的。
    pub fn note_accepted(&self) {
        self.accepted.store(true, Ordering::Relaxed);
    }

    /// 旧口令被拒是因为到期，而不是密码不对，换上新的值得再试一次。
    pub fn is_fresher_than(&self, old: &Challenge) -> bool {
        self.stale || (self.nonce != old.nonce && old.accepted.load(Ordering::Relaxed))
    }

    fn from_params(params: &[(String, String)]) -> Option<Self> {
        let get = |name: &str| params.iter().find(|(k, _)| k == name).map(|(_, v)| v.clone());
        let algorithm_name = get("algorithm");
        let (algorithm, session) = match algorithm_name.as_deref().map(str::to_ascii_lowercase).as_deref() {
            None | Some("md5") => (Algorithm::Md5, false),
            Some("md5-sess") => (Algorithm::Md5, true),
            Some("sha-256") => (Algorithm::Sha256, false),
            Some("sha-256-sess") => (Algorithm::Sha256, true),
            _ => return None,
        };
        let qop = get("qop");
        let with_count = match &qop {
            None => false,
            Some(list) if list.split(',').any(|q| q.trim().eq_ignore_ascii_case("auth")) => true,
            Some(_) => return None,
        };
        Some(Self {
            algorithm,
            algorithm_name,
            session,
            realm: get("realm")?,
            nonce: get("nonce")?,
            opaque: get("opaque"),
            with_count,
            utf8: get("charset").is_some_and(|c| c.eq_ignore_ascii_case("utf-8")),
            stale: get("stale").is_some_and(|s| s.eq_ignore_ascii_case("true")),
            used: AtomicU32::new(0),
            accepted: AtomicBool::new(false),
        })
    }

    fn answer(&self, user: &str, password: &str, method: &str, uri: &str, cnonce: &str) -> String {
        let count = self.used.fetch_add(1, Ordering::Relaxed).wrapping_add(1);
        let h = |text: &str| self.algorithm.hash(text);
        let mut key = h(&format!("{user}:{}:{password}", self.realm));
        if self.session {
            key = h(&format!("{key}:{}:{cnonce}", self.nonce));
        }
        let what = h(&format!("{method}:{uri}"));
        let proof = if self.with_count {
            h(&format!("{key}:{}:{count:08x}:{cnonce}:auth:{what}", self.nonce))
        } else {
            h(&format!("{key}:{}:{what}", self.nonce))
        };
        let mut out = format!("Digest {}", self.name_field(user));
        out += &format!(", realm={}, nonce={}, uri={}", quoted(&self.realm), quoted(&self.nonce), quoted(uri));
        out += &format!(", response=\"{proof}\"");
        if let Some(name) = &self.algorithm_name {
            out += &format!(", algorithm={name}");
        }
        if let Some(opaque) = &self.opaque {
            out += &format!(", opaque={}", quoted(opaque));
        }
        if self.with_count || self.session {
            out += &format!(", cnonce=\"{cnonce}\"");
        }
        if self.with_count {
            out += &format!(", qop=auth, nc={count:08x}");
        }
        out
    }

    fn name_field(&self, user: &str) -> String {
        if user.is_ascii() || !self.utf8 {
            return format!("username={}", quoted(user));
        }
        format!("username*=UTF-8''{}", utf8_percent_encode(user, STRICT))
    }
}

fn quoted(text: &str) -> String {
    format!("\"{}\"", text.replace('\\', "\\\\").replace('"', "\\\""))
}

/// 请求要带的 `Authorization`。匿名访问没有。
pub(crate) fn authorization(auth: &Auth, scheme: &Scheme, method: &str, uri: &str) -> Result<Option<HeaderValue>> {
    let text = match (auth, scheme) {
        (Auth::Anonymous, _) => return Ok(None),
        (Auth::Bearer { token, .. }, _) => format!("Bearer {}", token.expose()),
        (Auth::Password { user, password }, Scheme::Digest(challenge)) => {
            let cnonce = hex(&rand::random::<[u8; 16]>());
            challenge.answer(user, password.expose(), method, uri, &cnonce)
        }
        (Auth::Password { user, password }, _) => {
            format!("Basic {}", STANDARD.encode(format!("{user}:{}", password.expose())))
        }
    };
    let mut value =
        HeaderValue::from_bytes(text.as_bytes()).map_err(|_| Error::invalid("账号或密码里有不能用的字符"))?;
    value.set_sensitive(true);
    Ok(Some(value))
}

/// 从 401 回应里挑最稳妥的登录方式：SHA-256 摘要、MD5 摘要、Basic。
pub(crate) fn choose(headers: &HeaderMap) -> Result<Scheme> {
    let mut offered = Vec::new();
    let mut digests: Vec<Challenge> = Vec::new();
    let mut basic = false;
    for value in headers.get_all(WWW_AUTHENTICATE) {
        for (name, params) in challenges(&String::from_utf8_lossy(value.as_bytes())) {
            match name.to_ascii_lowercase().as_str() {
                "basic" => basic = true,
                "digest" => digests.extend(Challenge::from_params(&params)),
                _ => {}
            }
            offered.push(name);
        }
    }
    if let Some(best) = digests.into_iter().max_by_key(|c| c.algorithm) {
        return Ok(Scheme::Digest(Arc::new(best)));
    }
    // 没说要什么的也按 Basic 试，网盘一类的服务常常忘了说。
    if basic || offered.is_empty() {
        return Ok(Scheme::Basic);
    }
    Err(Error::unsupported(format!("服务器要求的登录方式（{}）还不支持", offered.join("、"))))
}

/// 拆开 `WWW-Authenticate`。一个头里可以有好几种方式，参数之间和方式之间用的都是
/// 逗号，只能看逗号后面跟的是 `名字=` 还是另起一个方式名。
fn challenges(text: &str) -> Vec<(String, Vec<(String, String)>)> {
    let mut out: Vec<(String, Vec<(String, String)>)> = Vec::new();
    let mut rest = text;
    loop {
        rest = rest.trim_start_matches(|c: char| c == ',' || c.is_whitespace());
        let end = rest.find(|c: char| c == ',' || c == '=' || c.is_whitespace()).unwrap_or(rest.len());
        let (word, after) = rest.split_at(end);
        if word.is_empty() {
            if after.is_empty() {
                return out;
            }
            // 多出来的等号之类，跳过去接着看。
            rest = after.trim_start_matches('=');
            continue;
        }
        let Some(value) = after.trim_start().strip_prefix('=') else {
            out.push((word.to_owned(), Vec::new()));
            rest = after;
            continue;
        };
        let (value, after) = param_value(value.trim_start());
        if let Some((_, params)) = out.last_mut() {
            params.push((word.to_ascii_lowercase(), value));
        }
        rest = after;
    }
}

fn param_value(text: &str) -> (String, &str) {
    let Some(inner) = text.strip_prefix('"') else {
        let end = text.find(|c: char| c == ',' || c.is_whitespace()).unwrap_or(text.len());
        return (text[..end].to_owned(), &text[end..]);
    };
    let mut value = String::new();
    let mut chars = inner.char_indices();
    while let Some((at, c)) = chars.next() {
        match c {
            '"' => return (value, &inner[at + 1..]),
            '\\' => value.extend(chars.next().map(|(_, next)| next)),
            _ => value.push(c),
        }
    }
    (value, "")
}

#[cfg(test)]
mod tests {
    use super::*;
    use markio_base::Code;

    fn headers(values: &[&str]) -> HeaderMap {
        let mut out = HeaderMap::new();
        for value in values {
            out.append(WWW_AUTHENTICATE, HeaderValue::from_bytes(value.as_bytes()).unwrap());
        }
        out
    }

    fn digest(values: &[&str]) -> Arc<Challenge> {
        match choose(&headers(values)).unwrap() {
            Scheme::Digest(challenge) => challenge,
            other => panic!("应该选中摘要登录，却是 {other:?}"),
        }
    }

    // RFC 7616 第 3.9.1 节的公开示例。
    const REALM: &str = r#"realm="http-auth@example.org", qop="auth, auth-int", nonce="7ypf/xlj9XXwfDPEoM4URrv/xwf94BcCAzFZH4GiTo0v", opaque="FQhe/qaU925kfnzjCev0ciny7QMkPqMAFRtzCUYo5tdS""#;
    const CNONCE: &str = "f2/wE4q74E6zIJEtWaHKaf5wv/H5QzzpXusqGemxURZJ";

    #[test]
    fn 摘要登录和标准里的示例一致() {
        for (algorithm, proof) in [
            ("MD5", "8ca523f5e9506fed4657c9700eebdbec"),
            ("SHA-256", "753927fa0e85d155564e2e272a28d1802ca10daf4496794697cf8db5856cb6c1"),
        ] {
            let challenge = digest(&[&format!("Digest {REALM}, algorithm={algorithm}")]);
            let text = challenge.answer("Mufasa", "Circle of Life", "GET", "/dir/index.html", CNONCE);
            assert!(text.contains(&format!("response=\"{proof}\"")), "{text}");
            assert!(text.contains(", qop=auth, nc=00000001"), "{text}");
            assert!(text.contains(&format!("algorithm={algorithm}")) && text.contains("opaque=\"FQhe/"), "{text}");
            let next = challenge.answer("Mufasa", "Circle of Life", "GET", "/dir/index.html", CNONCE);
            assert!(next.contains("nc=00000002") && !next.contains(proof), "同一个口令每用一次，次数加一");
        }
    }

    #[test]
    fn 更老的摘要写法也算得对() {
        // RFC 2617 第 3.5 节的公开示例。
        let text = r#"Digest realm="testrealm@host.com", qop="auth,auth-int", nonce="dcd98b7102dd2f0e8b11d0f600bfb0c093", opaque="5ccc069c403ebaf9f0171e9517f40e41""#;
        let answer = digest(&[text]).answer("Mufasa", "Circle Of Life", "GET", "/dir/index.html", "0a4f113b");
        assert!(answer.contains("response=\"6629fae49393a05397450978507c4ef1\""), "{answer}");
        assert!(!answer.contains("algorithm="), "对方没写算法名就不回填");
        // 连 qop 都没有的，不带次数和随机串。
        let answer = digest(&[r#"Digest realm="r", nonce="n""#]).answer("u", "p", "GET", "/", "c");
        assert!(!answer.contains("nc=") && !answer.contains("cnonce="), "{answer}");
    }

    #[test]
    fn 几种方式都给时挑最稳妥的() {
        let both = format!("Basic realm=\"a, b=c\", Digest {REALM}, algorithm=MD5, Digest {REALM}, algorithm=SHA-256");
        assert_eq!(digest(&[&both]).algorithm, Algorithm::Sha256);
        assert_eq!(digest(&["Basic realm=\"x\"", &format!("digest {REALM}")]).algorithm, Algorithm::Md5);
        assert!(matches!(choose(&headers(&["Basic realm=\"茶\""])), Ok(Scheme::Basic)));
        assert!(matches!(choose(&headers(&["Negotiate", "Basic realm=x"])), Ok(Scheme::Basic)));
        assert!(matches!(choose(&headers(&[])), Ok(Scheme::Basic)));
        let error = choose(&headers(&["Negotiate", "NTLM"])).unwrap_err();
        assert_eq!(error.code(), Code::Unsupported);
        assert!(error.message().contains("NTLM"));
        assert!(choose(&headers(&["Digest realm=\"r\", nonce=\"n\", algorithm=SHA-512-256"])).is_err());
    }

    #[test]
    fn 写坏的登录要求不会卡住() {
        for text in
            ["", ",,,", "=", "Digest", "Digest realm=\"没有收尾", "Digest realm=, nonce", "Digest a==b,=c", "\"x\" y"]
        {
            let _ = challenges(text);
        }
        let list = challenges(r#"Digest realm="a\"b\\c",nonce=abc , stale=TRUE,Basic realm="x""#);
        assert_eq!(list.len(), 2);
        assert_eq!(list[0].1[0], ("realm".into(), "a\"b\\c".into()));
        assert_eq!(list[0].1[2], ("stale".into(), "TRUE".into()));
    }

    #[test]
    fn 只有口令过期才值得原样再试() {
        let old = digest(&[r#"Digest realm="r", nonce="1", qop="auth""#]);
        let new = digest(&[r#"Digest realm="r", nonce="2", qop="auth""#]);
        let stale = digest(&[r#"Digest realm="r", nonce="2", qop="auth", stale=true"#]);
        assert!(!new.is_fresher_than(&old), "从没被认过，是密码不对");
        assert!(stale.is_fresher_than(&old), "对方明说了是到期");
        old.note_accepted();
        assert!(new.is_fresher_than(&old), "之前还认的，多半是到期了");
    }

    #[test]
    fn 中文账号和危险字符() {
        let password =
            |user: &str, password: &str| Auth::Password { user: user.into(), password: Secret::new(password) };
        assert!(password("陈", "茶 水:1").check().is_ok());
        for (user, secret) in [("", "x"), ("a:b", "x"), ("a\r\nX: 1", "x"), ("a", "x\n")] {
            assert_eq!(password(user, secret).check().unwrap_err().code(), Code::Invalid);
        }
        let value = authorization(&password("陈", "茶"), &Scheme::Basic, "GET", "/").unwrap().unwrap();
        assert!(value.is_sensitive());
        assert_eq!(value.to_str().unwrap(), format!("Basic {}", STANDARD.encode("陈:茶")));
        let modern = digest(&[r#"Digest realm="r", nonce="1", qop="auth", charset=UTF-8"#]);
        assert!(modern.answer("陈", "茶", "GET", "/", "c").contains("username*=UTF-8''%E9%99%88"));
        assert!(!format!("{:?}", password("陈", "茶与水")).contains('水'));
    }
}
