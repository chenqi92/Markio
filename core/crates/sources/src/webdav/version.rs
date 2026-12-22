//! 一个文件“是哪一版”。
//!
//! 有强 ETag 就用它。没有的话只剩修改时间和大小，而 WebDAV 的时间只精确到秒：同
//! 一秒里改两次、长度又一样，两版看上去一模一样。对付它的办法和 git 的索引一样，
//! 看时间离“现在”有多近：
//!
//! - 已经过去几秒的，之后再改时间必定会变，标记写成 `秒-大小`；
//! - 刚改过的还说不准，标记写成 `秒-大小~内容哈希`；不知道内容时哈希留空。
//!
//! 等它落定，标记会从后一种变成前一种，引擎因此多读一遍，那一秒里被别人改过也就
//! 看出来了。“现在”以服务器回应里的 Date 为准，不用本机的钟。

use std::sync::{Mutex, PoisonError};

use markio_base::{ContentHash, Error};

use super::http::Answer;
use crate::Version;

/// 时间只精确到秒，FAT 是两秒，再留一秒余量。
const SETTLE_SECONDS: i64 = 3;
/// 对方不报时间就只能用本机的钟，两边的钟可能差不少，隔了一天才算数。
const SETTLE_WITHOUT_DATE: i64 = 24 * 60 * 60;

/// ETag 原文，带引号。
#[derive(Debug, Clone, PartialEq, Eq)]
pub(crate) enum Tag {
    Strong(String),
    Weak(String),
}

impl Tag {
    pub fn parse(text: &str) -> Option<Self> {
        let text = text.trim();
        let (weak, body) = match text.strip_prefix("W/").or_else(|| text.strip_prefix("w/")) {
            Some(rest) => (true, rest),
            None => (false, text),
        };
        // 有的服务器忘了加引号。
        let core = body.strip_prefix('"').and_then(|b| b.strip_suffix('"')).unwrap_or(body);
        if core.is_empty() || !core.bytes().all(|b| b.is_ascii_graphic() && b != b'"') {
            return None;
        }
        Some(if weak { Tag::Weak(format!("W/\"{core}\"")) } else { Tag::Strong(format!("\"{core}\"")) })
    }
}

/// 从一次回应里能知道的时间关系。
#[derive(Debug, Clone, Copy)]
pub(crate) struct Moment {
    now: i64,
    margin: i64,
}

impl Moment {
    /// `ours` 是本机的钟。`lag` 是实测出来的：对方的文件时间比它的 Date 慢多少秒。代理和
    /// 存储不在同一台机器时，两边的钟对不上。
    pub fn of(answer: &Answer, ours: i64, lag: i64) -> Self {
        let took = i64::try_from(answer.took.as_secs()).unwrap_or(i64::MAX);
        let (now, margin) = match answer.date() {
            Some(date) => (date, SETTLE_SECONDS),
            None => (ours, SETTLE_WITHOUT_DATE),
        };
        // Date 可能是回应写完才盖上的，文件却是一开始就看过的，所以把耗时减掉。
        Self { now: now.saturating_sub(took).saturating_sub(lag), margin }
    }

    /// 刚写完的文件，它的时间比回应的时间慢多少。差一两秒是正常的，不算。
    pub fn lag_behind(self, modified: i64) -> i64 {
        let lag = self.now.saturating_sub(modified);
        if (-1..=SETTLE_SECONDS).contains(&lag) { 0 } else { lag }
    }

    fn is_past(self, modified: i64) -> bool {
        self.age(modified) >= self.margin
    }

    /// 改完以后过了多少秒。
    pub fn age(self, modified: i64) -> i64 {
        self.now.saturating_sub(modified)
    }
}

/// 差这么几秒看不出来，也可能只是路上花掉的。
const CLOSE_ENOUGH: i64 = 5;

/// 本机的钟比服务器快多少秒。
///
/// 引擎拿修改时间和本机的“现在”比，判断一篇是不是别的设备刚传上去、还没传完。家里的
/// NAS 时间差几分钟、甚至差一个时区都很常见，不换算过来就会比错。
#[derive(Default)]
pub(crate) struct Skew(Mutex<(i64, i64)>);

impl Skew {
    /// `gap` 是刚量到的。
    pub fn note(&self, gap: i64) {
        let mut both = self.0.lock().unwrap_or_else(PoisonError::into_inner);
        both.0 = gap;
        // 每次量到的都会差一点。跟着变的话，没动过的文件看上去也在变。
        if gap.abs_diff(both.1) > CLOSE_ENOUGH.unsigned_abs() {
            both.1 = gap;
        }
    }

    /// 最近一次量到的。
    pub fn latest(&self) -> i64 {
        self.0.lock().unwrap_or_else(PoisonError::into_inner).0
    }

    /// 不会一点一点来回变的那个。
    pub fn steady(&self) -> i64 {
        self.0.lock().unwrap_or_else(PoisonError::into_inner).1
    }
}

/// 服务器某一刻对一个文件的描述。
#[derive(Debug, Clone, PartialEq, Eq)]
pub(crate) struct Look {
    /// 信得过的强标记：内容一变它就变。
    pub strong: Option<String>,
    /// 强标记的原文，哪怕信不过。写入时带上它，总比什么条件都不带强。
    pub condition: Option<String>,
    /// Unix 秒。
    pub modified: Option<i64>,
    pub size: u64,
    /// 那一刻离最后一次修改已经够久，之后再改，时间一定会变。
    pub settled: bool,
    pub id: Option<String>,
}

impl Look {
    pub fn new(tag: Option<Tag>, modified: Option<i64>, size: u64, at: Moment, trust_tags: bool) -> Self {
        let condition = tag.and_then(|t| match t {
            Tag::Strong(text) => Some(text),
            Tag::Weak(_) => None,
        });
        let hollow = |text: &String| modified.is_some_and(|at| is_time_in_seconds(text, at, size));
        let strong = condition.clone().filter(|text| trust_tags && !hollow(text));
        let settled = modified.is_some_and(|m| at.is_past(m));
        Self { strong, condition, modified, size, settled, id: None }
    }

    /// 既没有强标记也没有时间，变没变都看不出来，这时返回 `None`。
    pub fn version(&self, hash: Option<ContentHash>) -> Option<Version> {
        if let Some(tag) = &self.strong {
            return Some(Version::Strong(tag.clone()));
        }
        let stamp = format!("{}-{}", self.modified?, self.size);
        Some(Version::Weak(match hash {
            _ if self.settled => stamp,
            Some(hash) => format!("{stamp}~{hash}"),
            None => format!("{stamp}~"),
        }))
    }

    /// 两次看到的是不是同一版。
    pub fn same(&self, other: &Look) -> bool {
        match (&self.strong, &other.strong) {
            (Some(a), Some(b)) => a == b,
            (None, None) => self.modified.is_some() && (self.modified, self.size) == (other.modified, other.size),
            _ => false,
        }
    }
}

/// `expect` 说的是不是眼前这一版。`hash` 是眼前内容的哈希，没读过就是 `None`。
pub(crate) fn matches(expect: &Version, look: &Look, hash: Option<ContentHash>) -> bool {
    let token = match expect {
        // 后来才测出标记信不过的，以前记下的强标记还得认，但要等那一秒过去。
        Version::Strong(tag) if look.strong.is_none() => return look.settled && look.condition.as_ref() == Some(tag),
        Version::Strong(tag) => return look.strong.as_ref() == Some(tag),
        Version::Weak(token) => token,
    };
    let Some(modified) = look.modified.filter(|_| look.strong.is_none()) else {
        // 刚写完只给弱标记、过一会儿转强的服务器：内容对得上就是同一版。
        return token.split_once('~').is_some_and(|(_, h)| hash.is_some_and(|now| now.to_string() == h));
    };
    let stamp = format!("{modified}-{}", look.size);
    match token.split_once('~') {
        None => *token == stamp,
        Some((then, h)) => then == stamp && hash.is_some_and(|now| now.to_string() == h),
    }
}

/// 只比时间和大小，不管内容。给太大、不值得整篇读回来的文件用：几十兆的文件在同一秒
/// 里被等长地改两次，实际碰不到。
pub(crate) fn same_stamp(expect: &Version, look: &Look) -> bool {
    let stamp = |v: &Version| v.token().split('~').next().map(str::to_owned);
    look.version(None).is_some_and(|now| now.is_strong() == expect.is_strong() && stamp(&now) == stamp(expect))
}

/// 有些“强”标记只是修改时间加大小，而且时间只精确到秒，例如 nginx 的
/// `十六进制秒-十六进制大小`。同一秒里等长地改两次，标记不会变，不能当强的用。
///
/// 各家用的单位、进制、分隔符都不同，所以逐段看有没有哪段正好是那个整秒。
fn is_time_in_seconds(tag: &str, modified: i64, size: u64) -> bool {
    let Ok(seconds) = u128::try_from(modified) else { return false };
    let tag = tag.to_ascii_lowercase();
    [1, 1_000, 1_000_000, 10_000_000, 1_000_000_000].iter().any(|unit| {
        let at = seconds * unit;
        // 最后一种是 Go 标准的写法：纳秒和大小直接连在一起。
        let forms = [format!("{at}"), format!("{at:x}"), format!("{at:x}{size:x}")];
        tag.split(|c: char| !c.is_ascii_alphanumeric()).any(|part| forms.iter().any(|f| f == part))
    })
}

pub(crate) fn unclear(what: impl std::fmt::Display) -> Error {
    Error::unsupported(format!("{what}：服务器既不给版本标记也不给修改时间，没法判断有没有变化"))
}

#[cfg(test)]
mod tests {
    use super::*;

    const T: i64 = 1_703_232_000;

    fn look(tag: Option<&str>, modified: i64, now: i64) -> Look {
        let at = Moment { now, margin: SETTLE_SECONDS };
        Look::new(tag.and_then(Tag::parse), Some(modified), 5, at, true)
    }

    #[test]
    fn 标记的几种写法() {
        assert_eq!(Tag::parse(" \"abc\" "), Some(Tag::Strong("\"abc\"".into())));
        assert_eq!(Tag::parse("abc"), Some(Tag::Strong("\"abc\"".into())));
        assert_eq!(Tag::parse("W/\"abc\""), Some(Tag::Weak("W/\"abc\"".into())));
        assert_eq!(Tag::parse("w/\"abc\""), Some(Tag::Weak("W/\"abc\"".into())));
        for bad in ["", "\"\"", "W/", "W/\"\"", "\"a b\"", "\"a\"b\"", "\"茶\"", "\"a\nb\""] {
            assert_eq!(Tag::parse(bad), None, "{bad:?}");
        }
    }

    #[test]
    fn 只由整秒和大小拼成的标记不当强的用() {
        let hollow = [
            format!("\"{T:x}-5\""),                              // nginx
            format!("\"{:x}5\"", i128::from(T) * 1_000_000_000), // Go，文件系统只给到秒
            format!("\"5-{:x}\"", i128::from(T) * 1_000_000),    // Apache
            format!("\"4a2b-5-{:X}\"", i128::from(T) * 1_000_000),
            format!("\"812-{T}.0-5\""), // Python
            format!("\"{}-5\"", T * 1000),
        ];
        for tag in hollow {
            assert!(!look(Some(&tag), T, T + 60).version(None).unwrap().is_strong(), "{tag}");
        }
        let solid = [
            "\"5f2a9c\"".to_owned(),
            format!("\"{:x}5\"", i128::from(T) * 1_000_000_000 + 123_456_789),
            format!("\"5-{:x}\"", i128::from(T) * 1_000_000 + 7),
            format!("\"{}-5\"", T * 1000 + 250),
        ];
        for tag in solid {
            assert!(look(Some(&tag), T, T + 60).version(None).unwrap().is_strong(), "{tag}");
        }
    }

    #[test]
    fn 刚改过的标记带着内容落定以后不带() {
        let hash = ContentHash::of(b"tea");
        assert_eq!(look(None, T, T + 3).version(Some(hash)), Some(Version::Weak(format!("{T}-5"))));
        assert_eq!(look(None, T, T + 2).version(Some(hash)), Some(Version::Weak(format!("{T}-5~{hash}"))));
        assert_eq!(look(None, T, T + 2).version(None), Some(Version::Weak(format!("{T}-5~"))));
        assert_eq!(look(None, T + 100, T).version(None), Some(Version::Weak(format!("{}-5~", T + 100))), "时间在将来");
        let nothing = Look::new(None, None, 5, Moment { now: T, margin: 3 }, true);
        assert_eq!(nothing.version(Some(hash)), None);
    }

    #[test]
    fn 钟差得不多就当一样变了才跟着变() {
        let skew = Skew::default();
        for (gap, steady) in [(3, 0), (-5, 0), (480, 480), (483, 480), (476, 480), (490, 490), (-3600, -3600), (1, 1)] {
            skew.note(gap);
            assert_eq!((skew.latest(), skew.steady()), (gap, steady));
        }
    }

    #[test]
    fn 测出标记信不过以前记下的也认() {
        let was = Version::Strong("\"a\"".into());
        let now = |tag: &str, settled| {
            let condition = Some(format!("\"{tag}\""));
            Look { strong: None, condition, modified: Some(1), size: 1, settled, id: None }
        };
        assert!(matches(&was, &now("a", true), None));
        assert!(!matches(&was, &now("a", false), None), "同一秒里可能又改过");
        assert!(!matches(&was, &now("b", true), None));
    }

    #[test]
    fn 弱标记要连内容一起核对() {
        let (a, b) = (ContentHash::of(b"tea"), ContentHash::of(b"cha"));
        let now = look(None, T, T + 1);
        let fresh = Version::Weak(format!("{T}-5~{a}"));
        assert!(matches(&fresh, &now, Some(a)));
        assert!(!matches(&fresh, &now, Some(b)), "同一秒里被改成等长的别的内容");
        assert!(!matches(&fresh, &now, None));
        assert!(!matches(&Version::Weak(format!("{T}-5~")), &now, Some(a)), "没读过内容就动手，要先读");
        assert!(matches(&Version::Weak(format!("{T}-5")), &now, None));
        assert!(!matches(&Version::Weak(format!("{T}-6")), &now, None));
        assert!(!matches(&Version::Strong("\"x\"".into()), &now, Some(a)));
        // 写完时还是弱的，过一秒转强。
        let turned = look(Some("\"5f2a9c\""), T, T + 60);
        assert!(matches(&fresh, &turned, Some(a)) && !matches(&fresh, &turned, Some(b)));
        assert!(!matches(&Version::Weak(format!("{T}-5")), &turned, Some(a)));
    }

    #[test]
    fn 不可信的强标记只拿来当条件() {
        let at = Moment { now: T + 60, margin: 3 };
        let look = Look::new(Tag::parse("\"abc\""), Some(T), 5, at, false);
        assert_eq!((look.strong.as_deref(), look.condition.as_deref()), (None, Some("\"abc\"")));
        assert!(!look.version(None).unwrap().is_strong());
    }
}
