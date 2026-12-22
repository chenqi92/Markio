//! AWS 第四版签名（SigV4）。
//!
//! 签名就是把请求按固定写法排成一段文字，再用密钥算出摘要。两边排得差一个字节就
//! 通不过，所以路径和查询在这里编码好以后，原样拿去发送，不再经过别的加工。

use hmac::{Hmac, KeyInit, Mac};
use markio_base::{Error, Result};
use percent_encoding::utf8_percent_encode;
use sha2::{Digest, Sha256};

use crate::webdav::Secret;
use crate::webdav::http::STRICT;

const ALGORITHM: &str = "AWS4-HMAC-SHA256";

/// 访问密钥。
#[derive(Debug, Clone)]
pub struct Keys {
    pub access_key: String,
    pub secret_key: Secret,
    /// 临时凭证才有。
    pub session_token: Option<Secret>,
}

/// 准备签名的请求。`path` 和 `query` 都是编码好的。
pub(crate) struct Draft<'a> {
    pub method: &'a str,
    pub path: &'a str,
    pub query: &'a str,
    /// 要签进去的头，名字用小写。
    pub headers: Vec<(&'a str, &'a str)>,
    /// 内容的 SHA-256。
    pub payload: &'a str,
}

/// 签名用的时间，例如 `20130524` 和 `20130524T000000Z`。
pub(crate) struct Stamp {
    pub day: String,
    pub full: String,
}

impl Stamp {
    pub fn at(ms: i64) -> Self {
        let seconds = ms.div_euclid(1000);
        let (year, month, date) = civil(seconds.div_euclid(86_400));
        let rest = seconds.rem_euclid(86_400);
        let day = format!("{year:04}{month:02}{date:02}");
        let full = format!("{day}T{:02}{:02}{:02}Z", rest / 3600, rest / 60 % 60, rest % 60);
        Self { day, full }
    }
}

/// 从 1970-01-01 起第几天，换成年月日。以 3 月为一年的开头，闰日就总在年末。
fn civil(days: i64) -> (i64, i64, i64) {
    let z = days + 719_468;
    let era = z.div_euclid(146_097);
    let doe = z.rem_euclid(146_097);
    let yoe = (doe - doe / 1460 + doe / 36_524 - doe / 146_096) / 365;
    let doy = doe - (365 * yoe + yoe / 4 - yoe / 100);
    let mp = (5 * doy + 2) / 153;
    let month = if mp < 10 { mp + 3 } else { mp - 9 };
    (yoe + era * 400 + i64::from(month <= 2), month, doy - (153 * mp + 2) / 5 + 1)
}

fn days_since_1970(year: i64, month: i64, date: i64) -> i64 {
    let y = year - i64::from(month <= 2);
    let era = y.div_euclid(400);
    let yoe = y.rem_euclid(400);
    let mp = if month > 2 { month - 3 } else { month + 9 };
    let doy = (153 * mp + 2) / 5 + date - 1;
    era * 146_097 + yoe * 365 + yoe / 4 - yoe / 100 + doy - 719_468
}

/// `2026-12-22T08:00:00.123Z` 换成 Unix 毫秒。别的写法、离谱的年份一律当作没给。
pub(crate) fn parse_time(text: &str) -> Option<i64> {
    let (date, time) = text.trim().strip_suffix('Z')?.split_once('T')?;
    let mut date = date.splitn(3, '-').map(|n| n.parse::<i64>().ok());
    let (year, month, day) = (date.next()??, date.next()??, date.next()??);
    let (time, fraction) = time.split_once('.').unwrap_or((time, "0"));
    let mut time = time.splitn(3, ':').map(|n| n.parse::<i64>().ok());
    let (hour, minute, second) = (time.next()??, time.next()??, time.next()??);
    let ok =
        (1..=9999).contains(&year) && (1..=12).contains(&month) && (1..=31).contains(&day) && (0..24).contains(&hour);
    if !ok || !(0..60).contains(&minute) || !(0..=60).contains(&second) {
        return None;
    }
    let millis: i64 = format!("{fraction:0<3}").get(..3)?.parse().ok()?;
    let seconds = days_since_1970(year, month, day) * 86_400 + hour * 3600 + minute * 60 + second;
    Some(seconds * 1000 + millis)
}

pub(crate) fn sha256_hex(bytes: &[u8]) -> String {
    hex(&Sha256::digest(bytes))
}

fn hex(bytes: &[u8]) -> String {
    bytes.iter().map(|b| format!("{b:02x}")).collect()
}

fn mac(key: &[u8], text: &str) -> Result<Vec<u8>> {
    let mut mac = Hmac::<Sha256>::new_from_slice(key).map_err(|_| Error::internal("签名密钥的长度不对"))?;
    mac.update(text.as_bytes());
    Ok(mac.finalize().into_bytes().to_vec())
}

/// 键名编码：每一段单独编，`/` 留着。
pub(crate) fn encode_key(key: &str) -> String {
    key.split('/').map(|part| utf8_percent_encode(part, STRICT).to_string()).collect::<Vec<_>>().join("/")
}

/// 查询参数编码并按名字排好。
pub(crate) fn encode_query(pairs: &[(&str, &str)]) -> String {
    let encode = |text| utf8_percent_encode(text, STRICT).to_string();
    let mut all: Vec<(String, String)> = pairs.iter().map(|(k, v)| (encode(k), encode(v))).collect();
    all.sort();
    all.iter().map(|(k, v)| format!("{k}={v}")).collect::<Vec<_>>().join("&")
}

/// 规范写法的请求，以及签了哪些头。
fn canonical(draft: &Draft<'_>) -> (String, String) {
    let mut headers: Vec<(&str, String)> = draft
        .headers
        .iter()
        .map(|(name, value)| (*name, value.split_whitespace().collect::<Vec<_>>().join(" ")))
        .collect();
    headers.sort();
    let names = headers.iter().map(|(name, _)| *name).collect::<Vec<_>>().join(";");
    let lines: String = headers.iter().map(|(name, value)| format!("{name}:{value}\n")).collect();
    let text = [draft.method, draft.path, draft.query, &lines, &names, draft.payload].join("\n");
    (text, names)
}

/// `Authorization` 头的内容。
pub(crate) fn authorize(draft: &Draft<'_>, stamp: &Stamp, region: &str, keys: &Keys) -> Result<String> {
    let (text, names) = canonical(draft);
    let scope = format!("{}/{region}/s3/aws4_request", stamp.day);
    let to_sign = [ALGORITHM, &stamp.full, &scope, &sha256_hex(text.as_bytes())].join("\n");
    let mut key = format!("AWS4{}", keys.secret_key.expose()).into_bytes();
    for part in [&stamp.day, region, "s3", "aws4_request"] {
        key = mac(&key, part)?;
    }
    let signature = hex(&mac(&key, &to_sign)?);
    Ok(format!("{ALGORITHM} Credential={}/{scope},SignedHeaders={names},Signature={signature}", keys.access_key))
}

#[cfg(test)]
mod tests {
    use super::*;

    // AWS 文档《Authenticating Requests: Using the Authorization Header》里的公开示例，
    // 密钥是文档专用的假密钥。
    const HOST: (&str, &str) = ("host", "examplebucket.s3.amazonaws.com");
    const DATE: (&str, &str) = ("x-amz-date", "20130524T000000Z");
    const EMPTY: &str = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";

    fn check(draft: &Draft<'_>, digest: &str, signature: &str) {
        let keys = Keys {
            access_key: "AKIAIOSFODNN7EXAMPLE".into(),
            secret_key: Secret::new("wJalrXUtnFEMI/K7MDENG/bPxRfiCYEXAMPLEKEY"),
            session_token: None,
        };
        assert_eq!(sha256_hex(canonical(draft).0.as_bytes()), digest);
        let text = authorize(draft, &Stamp::at(1_369_353_600_000), "us-east-1", &keys).unwrap();
        assert!(
            text.starts_with("AWS4-HMAC-SHA256 Credential=AKIAIOSFODNN7EXAMPLE/20130524/us-east-1/s3/aws4_request,")
        );
        assert!(text.ends_with(&format!(",Signature={signature}")), "{text}");
    }

    #[test]
    fn 签名和官方示例一致_读对象() {
        let draft = Draft {
            method: "GET",
            path: "/test.txt",
            query: "",
            headers: vec![HOST, ("range", "bytes=0-9"), ("x-amz-content-sha256", EMPTY), DATE],
            payload: EMPTY,
        };
        check(
            &draft,
            "7344ae5b7ee6c3e7e6b0fe0640412a37625d1fbfff95c48bbb2dc43964946972",
            "f0e8bdb87c964420e857bd35b5d6ed310bd44f0170aba48dd91039c6036bdb41",
        );
    }

    #[test]
    fn 签名和官方示例一致_写对象() {
        let payload = sha256_hex(b"Welcome to Amazon S3.");
        let path = format!("/{}", encode_key("test$file.text"));
        let draft = Draft {
            method: "PUT",
            path: &path,
            query: "",
            headers: vec![
                ("date", "Fri, 24 May 2013 00:00:00 GMT"),
                HOST,
                ("x-amz-content-sha256", &payload),
                DATE,
                ("x-amz-storage-class", "REDUCED_REDUNDANCY"),
            ],
            payload: &payload,
        };
        check(
            &draft,
            "9e0e90d9c76de8fa5b200d8c849cd5b8dc7a3be3951ddb7f6a76b4158342019d",
            "98ad721746da40c64f1a55b78f14c238d841ea1380cd77a1b5971af0ece108bd",
        );
    }

    #[test]
    fn 签名和官方示例一致_查询参数() {
        let headers = vec![HOST, ("x-amz-content-sha256", EMPTY), DATE];
        let lifecycle = encode_query(&[("lifecycle", "")]);
        let draft = Draft { method: "GET", path: "/", query: &lifecycle, headers: headers.clone(), payload: EMPTY };
        check(
            &draft,
            "9766c798316ff2757b517bc739a67f6213b4ab36dd5da2f94eaebf79c77395ca",
            "fea454ca298b7da1c68078a5d1bdbfbbe0d65c699e0f91ac7a200a0136783543",
        );
        let list = encode_query(&[("prefix", "J"), ("max-keys", "2")]);
        assert_eq!(list, "max-keys=2&prefix=J", "参数要按名字排序");
        let draft = Draft { method: "GET", path: "/", query: &list, headers, payload: EMPTY };
        check(
            &draft,
            "df57d21db20da04d7fa30298dd4488ba3a2b47ca3a489c74750e0f1e7df1b9b7",
            "34b48302e7b5fa45bde8084f4b7868a86f0a534bc59db6670ed5711ef69dc6f7",
        );
    }

    #[test]
    fn 时间两头换算都对() {
        for (ms, full) in [
            (0, "19700101T000000Z"),
            (951_782_400_000, "20000229T000000Z"),
            (1_369_353_600_000, "20130524T000000Z"),
            (1_703_980_799_999, "20231230T235959Z"),
            (1_735_689_599_000, "20241231T235959Z"),
            (1_797_926_400_000, "20261222T080000Z"),
            (4_107_542_400_000, "21000301T000000Z"),
        ] {
            assert_eq!(Stamp::at(ms).full, full);
            let text = format!(
                "{}-{}-{}T{}:{}:{}Z",
                &full[..4],
                &full[4..6],
                &full[6..8],
                &full[9..11],
                &full[11..13],
                &full[13..15]
            );
            assert_eq!(parse_time(&text), Some(ms.div_euclid(1000) * 1000), "{text}");
        }
        assert_eq!(parse_time("2026-12-22T08:00:00.12Z"), Some(1_797_926_400_120));
        assert_eq!(parse_time("2026-12-22T08:00:00.123456Z"), Some(1_797_926_400_123));
        for bad in [
            "",
            "2026-12-22",
            "2026-12-22T08:00:00",
            "2026-13-01T00:00:00Z",
            "0-12-22T00:00:00Z",
            "10000-12-22T00:00:00Z",
            "292277026596-12-04T15:30:07Z",
            "9223372036854775807-12-31T23:59:59Z",
            "2026-12-22T25:00:00Z",
            "x-y-zT1:2:3Z",
            "2026-12-22T08:00:00.茶Z",
        ] {
            assert_eq!(parse_time(bad), None, "{bad}");
        }
    }

    #[test]
    fn 键名逐段编码() {
        assert_eq!(encode_key("a b/c+d#e%20f'g&h;i=j@k!.md"), "a%20b/c%2Bd%23e%2520f%27g%26h%3Bi%3Dj%40k%21.md");
        assert_eq!(encode_key("茶/-_.~"), "%E8%8C%B6/-_.~");
    }
}
