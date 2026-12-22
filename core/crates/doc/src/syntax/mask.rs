//! 遮盖：把解析器认错的几个字换成等长的占位字符再解析一遍。
//!
//! 有几处规则改不了解析器，只能事后发现。例如 `https://a.com，**重点**` 会整段当成
//! 网址，后面的加粗、标签、双链就都丢了。在原文上把认错的那几个字遮住再解析，
//! 其余部分自然按正常规则来；因为占位字符等长，所有位置都不变。

use std::borrow::Cow;

use crate::Span;

#[derive(Debug, Clone, Copy, PartialEq, Eq, PartialOrd, Ord)]
pub(crate) enum MaskKind {
    /// 这几个字只是普通文字，不起标记作用。
    Literal,
    /// 这一段是裸网址。
    Url,
}

/// 位置按被解析的那段正文算，不含属性块。
#[derive(Debug, Clone, Copy)]
pub(crate) struct Mask {
    pub span: Span,
    pub kind: MaskKind,
}

/// 占位以后的文字还原成的一段。
#[derive(Debug, PartialEq)]
pub(crate) enum Piece<'a> {
    Text(Cow<'a, str>),
    /// 被遮住的裸网址，位置按正文算。
    Url(Span),
}

/// 会被遮住的标记字符，每种对应一个占位字符。
const MARKERS: &[u8] = b"$~=[| \t";
/// 占位的网址里用几个字母写编号。最短的裸网址（`www.a.b`）也放得下。
const SERIAL_LETTERS: usize = 4;
const MAX_URLS: usize = 26usize.pow(SERIAL_LETTERS as u32);

pub(crate) struct Masks<'a> {
    text: &'a str,
    /// 按位置排好，互不重叠。
    spans: Vec<Mask>,
    urls: Vec<Span>,
    signs: Option<Signs>,
}

/// 原文里没有出现过的字符，拿来占位。
#[derive(Clone, Copy)]
struct Signs {
    markers: [u8; MARKERS.len()],
    url: char,
}

impl Signs {
    /// 原文把控制字符或私用区都用满了就放弃遮盖，那不是正常的文档。
    fn pick(text: &str) -> Option<Self> {
        let mut used = [false; 0x20];
        for byte in text.bytes().filter(|&b| b < 0x20) {
            used[usize::from(byte)] = true;
        }
        let mut free = (0x01u8..0x20).filter(|&b| !used[usize::from(b)] && !(0x09..=0x0D).contains(&b));
        let mut markers = [0; MARKERS.len()];
        for slot in &mut markers {
            *slot = free.next()?;
        }
        let url = ('\u{E000}'..='\u{F8FF}').find(|&c| !text.contains(c))?;
        Some(Self { markers, url })
    }
}

impl<'a> Masks<'a> {
    pub fn new(text: &'a str) -> Self {
        Self { text, spans: Vec::new(), urls: Vec::new(), signs: None }
    }

    /// 加上新发现的，返回有没有真的多出来。没有就不必再解析。
    ///
    /// 已经遮住的不动：网址的编号按位置排，少一个就全错位了。
    pub fn add(&mut self, mut found: Vec<Mask>) -> bool {
        if found.is_empty() {
            return false;
        }
        if self.signs.is_none() {
            self.signs = Signs::pick(self.text);
        }
        if self.signs.is_none() {
            return false;
        }
        found.sort_by_key(|m| (m.span.start, m.span.end));
        found.retain(|m| self.can_hide(m) && !self.overlaps(m.span));
        found.dedup_by(|next, kept| next.span.start < kept.span.end);
        if found.is_empty() {
            return false;
        }
        self.spans.append(&mut found);
        self.spans.sort_by_key(|m| m.span.start);
        self.urls = self.spans.iter().filter(|m| m.kind == MaskKind::Url).map(|m| m.span).take(MAX_URLS).collect();
        true
    }

    fn overlaps(&self, span: Span) -> bool {
        let next = self.spans.partition_point(|m| m.span.end <= span.start);
        self.spans.get(next).is_some_and(|m| m.span.start < span.end)
    }

    fn can_hide(&self, mask: &Mask) -> bool {
        match mask.kind {
            MaskKind::Literal => !mask.span.is_empty() && mask.span.of(self.text).bytes().all(|b| MARKERS.contains(&b)),
            MaskKind::Url => mask.span.len() >= self.url_head_len(),
        }
    }

    fn url_head_len(&self) -> usize {
        self.signs.map_or(0, |s| s.url.len_utf8()) + SERIAL_LETTERS
    }

    /// 遮盖以后交给解析器的文字，和原文等长。
    pub fn apply(&self) -> Cow<'a, str> {
        let Some(signs) = self.signs else { return Cow::Borrowed(self.text) };
        let mut out = String::with_capacity(self.text.len());
        let (mut from, mut serial) = (0, 0);
        for mask in &self.spans {
            out.push_str(self.text.get(from..mask.span.start).unwrap_or_default());
            from = mask.span.end;
            let hidden = mask.span.of(self.text);
            match mask.kind {
                MaskKind::Url if serial < self.urls.len() => {
                    out.push(signs.url);
                    push_serial(&mut out, serial);
                    out.extend(std::iter::repeat_n('x', hidden.len().saturating_sub(self.url_head_len())));
                    serial += 1;
                }
                MaskKind::Url => out.push_str(hidden),
                MaskKind::Literal => out.extend(hidden.bytes().map(|b| char::from(signs.cover(b)))),
            }
        }
        out.push_str(self.text.get(from..).unwrap_or_default());
        Cow::Owned(out)
    }

    /// 把占位字符换回原来的字。
    pub fn restore<'t>(&self, text: &'t str) -> Cow<'t, str> {
        if !self.touches(text) {
            return Cow::Borrowed(text);
        }
        let mut out = String::with_capacity(text.len());
        for piece in self.pieces(text) {
            match piece {
                Piece::Text(plain) => out.push_str(&plain),
                Piece::Url(span) => out.push_str(span.of(self.text)),
            }
        }
        Cow::Owned(out)
    }

    /// 还原，并且把遮住的网址单独分出来。
    pub fn pieces<'t>(&self, text: &'t str) -> Vec<Piece<'t>> {
        let Some(signs) = self.signs.filter(|_| self.touches(text)) else {
            return vec![Piece::Text(Cow::Borrowed(text))];
        };
        let mut pieces = Vec::new();
        let mut rest = text;
        while let Some(at) = rest.find(signs.url) {
            let Some(span) = self.url_at(&rest[at + signs.url.len_utf8()..]) else {
                // 原文里用实体写出来的同一个字符，不是我们放的。
                let keep = at + signs.url.len_utf8();
                pieces.push(Piece::Text(signs.uncover(&rest[..keep])));
                rest = &rest[keep..];
                continue;
            };
            if at > 0 {
                pieces.push(Piece::Text(signs.uncover(&rest[..at])));
            }
            pieces.push(Piece::Url(span));
            rest = rest.get(at + span.len()..).unwrap_or_default();
        }
        if !rest.is_empty() {
            pieces.push(Piece::Text(signs.uncover(rest)));
        }
        pieces
    }

    fn touches(&self, text: &str) -> bool {
        self.signs.is_some_and(|s| text.contains(s.url) || text.bytes().any(|b| b < 0x20 && s.markers.contains(&b)))
    }

    fn url_at(&self, serial: &str) -> Option<Span> {
        let letters = serial.as_bytes().get(..SERIAL_LETTERS)?;
        let mut index = 0;
        for &letter in letters {
            index = index * 26 + usize::from(letter.checked_sub(b'a').filter(|&n| n < 26)?);
        }
        self.urls.get(index).copied()
    }
}

impl Signs {
    fn cover(&self, marker: u8) -> u8 {
        MARKERS.iter().position(|&m| m == marker).map_or(marker, |at| self.markers[at])
    }

    fn uncover<'t>(&self, text: &'t str) -> Cow<'t, str> {
        if !text.bytes().any(|b| self.markers.contains(&b)) {
            return Cow::Borrowed(text);
        }
        let shown = |c: char| {
            let at = u8::try_from(c).ok().and_then(|b| self.markers.iter().position(|&m| m == b));
            at.map_or(c, |at| char::from(MARKERS[at]))
        };
        Cow::Owned(text.chars().map(shown).collect())
    }
}

fn push_serial(out: &mut String, mut serial: usize) {
    let mut letters = [b'a'; SERIAL_LETTERS];
    for slot in letters.iter_mut().rev() {
        *slot = b'a' + (serial % 26) as u8;
        serial /= 26;
    }
    out.extend(letters.map(char::from));
}

#[cfg(test)]
mod tests {
    use super::*;

    fn at(text: &str, part: &str, kind: MaskKind) -> Mask {
        let start = text.find(part).unwrap();
        Mask { span: Span::new(start, start + part.len()), kind }
    }

    #[test]
    fn 遮盖以后等长并且能还原() {
        let text = "见 https://a.com/x，价格 $5 和 [[甲|乙|丙]]";
        let mut masks = Masks::new(text);
        assert!(masks.add(vec![
            at(text, "$", MaskKind::Literal),
            at(text, "https://a.com/x", MaskKind::Url),
            at(text, "[[", MaskKind::Literal),
        ]));
        let hidden = masks.apply();
        assert_eq!(hidden.len(), text.len());
        assert!(!hidden.contains('$') && !hidden.contains("://") && !hidden.contains("[["));
        assert_eq!(masks.restore(&hidden), text);
        assert_eq!(masks.pieces(&hidden).len(), 3);
    }

    #[test]
    fn 重复发现的不再算新的() {
        let text = "$5 和 $6";
        let mut masks = Masks::new(text);
        let found = vec![at(text, "$", MaskKind::Literal)];
        assert!(masks.add(found.clone()));
        assert!(!masks.add(found));
        assert!(!masks.add(Vec::new()));
    }

    #[test]
    fn 编号很大也对得上() {
        let text = "http://a，".repeat(30_000);
        let step = "http://a，".len();
        let found = (0..30_000).map(|i| Mask { span: Span::new(i * step, i * step + 8), kind: MaskKind::Url });
        let mut masks = Masks::new(&text);
        assert!(masks.add(found.collect()));
        assert_eq!(masks.restore(&masks.apply()), text);
    }

    #[test]
    fn 原文自带的控制字符不会被误认() {
        let text = "\u{1}\u{2}\u{3}\u{E000} $";
        let mut masks = Masks::new(text);
        assert!(masks.add(vec![at(text, "$", MaskKind::Literal)]));
        assert_eq!(masks.restore(&masks.apply()), text);
        // 控制字符用满了就放弃，不去动原文。
        let full: String = (1u8..0x20).map(char::from).chain("$".chars()).collect();
        let mut masks = Masks::new(&full);
        assert!(!masks.add(vec![at(&full, "$", MaskKind::Literal)]));
        assert_eq!(masks.apply(), full);
    }
}
